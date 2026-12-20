using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.Library;
using BackstagePass.VenueBuilder.Game;
using BackstagePass.VenueBuilder.Model;
using UnityEngine;
using Key = UnityEngine.InputSystem.Key;
using Keyboard = UnityEngine.InputSystem.Keyboard;

namespace BackstagePass.VenueBuilder.UI;

/// <summary>The in-game builder: an IMGUI panel along the bottom of the screen during a custom song.</summary>
public class Overlay : MonoBehaviour
{
    public Overlay(IntPtr ptr) : base(ptr) { _instance = this; }

    static Overlay _instance;

    /// <summary>Opens the builder (called from the Backstage menu on the main thread).</summary>
    public static void OpenFromHub() { var o = _instance; if (o == null || o._visible) return; o._lastToggle = -10f; o.Toggle(); }

    // ---------------------------------------------------------------- state
    bool _visible;
    readonly Dictionary<string, SongSession> _sessions = new();
    SongSession _s;
    VenueRig _rig;
    readonly LivePlayer _live = new();
    string _activeId;
    float _nextPoll;

    // menu mode: editing a custom song from the menus (no venue scene, no audio)
    bool _menuMode;
    long _cursorMs;
    SongSession _menuSession;          // song menu mode returns to (last picked or last played)
    readonly SongPicker _picker = new();
    bool _confirmChange;
    string _failedSwitchId;
    string _note = "";
    readonly List<UnityEngine.EventSystems.EventSystem> _disabledEs = new();

    Lane _lane = Lane.Lighting;
    VenueEvent _sel;
    Lane _selLane;
    readonly Dictionary<Lane, List<string>> _current = new();

    double _viewStart, _viewLen = 30000;
    bool _follow = true, _snap = true, _help;
    bool _wePaused;
    bool _prevCursorVisible; CursorLockMode _prevLock;
    string _freeText = "";
    int _everyN = 4;
    int _pickTop;
    string _toast; float _toastUntil;
    float _lastToggle = -10f;
    GUIStyle _wrap;

    // drag
    bool _dragging, _dragMoved;
    long _dragOrig;
    float _dragX0;
    bool _rulerDrag;

    // layout (virtual pixels)
    float _scale = 1, _W, _H, _panelY, _panelH;
    Rect _tl;            // lanes area (time axis)
    Rect _ruler;
    const float LabelW = 128, LaneH = 22, RulerH = 22;

    static readonly string[] LaneNames = { "Lighting", "Mood", "Camera", "Spotlight", "Sing-along", "Focus", "Avoid", "Triggers" };
    static readonly Color[] LaneColors =
    {
        new(1f, 0.75f, 0.2f), new(0.9f, 0.45f, 0.9f), new(0.35f, 0.8f, 1f), new(1f, 1f, 0.6f),
        new(0.6f, 1f, 0.6f), new(0.4f, 1f, 0.8f), new(1f, 0.5f, 0.45f), new(1f, 0.4f, 0.2f),
    };

    const string NoLiveNote = "live preview: start the song";

    static bool IsCustom(string id) => id != null && id.StartsWith("cs_", StringComparison.Ordinal);

    /// <summary>Playhead: the song's time in song mode, the free edit cursor in menu mode.</summary>
    long Now => _menuMode ? _cursorMs : GameBridge.TimeMs;

    void SeekTo(long ms)
    {
        if (_menuMode) _cursorMs = Math.Clamp(ms, 0, Math.Max(0, _s?.LengthMs ?? 0));
        else GameBridge.Seek(ms);
    }

    /// <summary>Status-bar message (the venue rig's preview line in song mode).</summary>
    void Note(string msg) { _note = msg; if (_rig != null) _rig.LastPreview = msg; }

    // ---------------------------------------------------------------- Unity messages

    void Update()
    {
        try
        {
            if (HotkeyPressed()) Toggle();

            if (!_visible && !_live.Active) return;   // inert unless opened

            if (Time.unscaledTime >= _nextPoll)
            {
                _nextPoll = Time.unscaledTime + 0.5f;
                var id = GameBridge.SongId;
                if (_menuMode)
                {
                    if (!_visible) return;
                    if (IsCustom(id) && id != _failedSwitchId)
                    {
                        // a custom song started while the overlay is open in the menus: follow it
                        Plugin.L.LogInfo($"Custom song {id} started: switching to song mode");
                        if (!OpenSong(id, pause: false)) _failedSwitchId = id;
                        return;
                    }
                    BlockMouse(true);   // a menu scene change may bring a new EventSystem
                }
                else if (!IsCustom(id) || id != _activeId)
                {
                    LeaveSong(toMenu: !IsCustom(id));
                    return;
                }
                else if (_rig != null && _rig.Stale)   // song restarted / venue reloaded
                {
                    Plugin.L.LogInfo("Venue objects changed; rediscovering");
                    bool live = _live.Active;
                    _live.SetActive(false, null, 0);
                    _rig = VenueRig.Discover();
                    if (live) _live.SetActive(true, _rig, GameBridge.TimeMs);
                }
            }

            _s?.ResolveLength();
            if (_visible)
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible) Cursor.visible = true;
                if (_wePaused && Plugin.KeepAnimatingWhilePaused.Value && GameBridge.Paused && Time.timeScale == 0f) Time.timeScale = 1f;
            }
            if (!_menuMode && _s != null && _rig != null) _live.Tick(_s.Doc, _rig, GameBridge.TimeMs);
        }
        catch (Exception e) { Plugin.L.LogError("Overlay.Update: " + e); }
    }

    bool HotkeyPressed()
    {
        try
        {
            var kb = Keyboard.current;
            if (kb == null) return false;
            if (!Enum.TryParse<Key>(Plugin.Hotkey.Value, true, out var k)) k = Key.F9;
            return kb[k].wasPressedThisFrame;
        }
        catch { return false; }
    }

    void Toggle()
    {
        // Update (Input System) and OnGUI (IMGUI key event) can both see the same key press.
        if (Time.unscaledTime - _lastToggle < 0.25f) return;
        _lastToggle = Time.unscaledTime;
        if (_visible) { Hide(); return; }
        var id = GameBridge.SongId;
        if (IsCustom(id)) OpenSong(id, pause: true);
        else OpenMenu(_menuSession);
    }

    /// <summary>Song mode: the overlay on the custom song being played (also used to switch from menu mode).</summary>
    bool OpenSong(string id, bool pause)
    {
        if (!_sessions.TryGetValue(id, out var s))
        {
            var song = SongLocator.Find(id);
            if (song == null)
            {
                Toast(SongLocator.Scanning ? "Venue builder: locating the song folder, try again in a moment" : $"Venue builder: no song folder known for {id}");
                return false;
            }
            s = SongSession.Open(id, song, GameBridge.LengthMs);
            _sessions[id] = s;
        }
        if (_menuMode) { BlockMouse(false); _menuMode = false; _confirmChange = false; }
        if (_activeId != id || _rig == null || _rig.Stale) { _rig = VenueRig.Discover(); _activeId = id; _sel = null; InitCurrentValues(); }
        _s = s;
        _menuSession = s;
        _failedSwitchId = null;
        _s.SetGameLength(GameBridge.LengthMs);
        try { var ch = GameBridge.Gm?.Chart; if (ch != null) _s.GameSections = GameChartReader.Sections(ch); } catch { }
        ShowPanel();
        if (pause && Plugin.PauseOnOpen.Value && !GameBridge.Paused) _wePaused = GameBridge.Pause(Plugin.KeepAnimatingWhilePaused.Value);
        if (Plugin.LivePreview.Value) _live.SetActive(true, _rig, GameBridge.TimeMs);
        if (_viewStart == 0) CenterOn(GameBridge.TimeMs);
        return true;
    }

    /// <summary>Menu mode: no custom song is playing. Opens on <paramref name="s"/>, or on the song picker when null.</summary>
    void OpenMenu(SongSession s)
    {
        _menuMode = true;
        _confirmChange = false;
        _live.SetActive(false, null, 0);
        _rig = null;
        _activeId = null;
        _wePaused = false;
        _picker.Begin();
        if (s != null) SelectMenuSong(s); else _s = null;
        ShowPanel();
        BlockMouse(true);
        Plugin.L.LogInfo("Venue builder opened in menu mode" + (s != null ? $" on '{s.Title}'" : " (song picker)"));
    }

    void SelectMenuSong(SongSession s)
    {
        if (s != _menuSession) { _cursorMs = 0; _viewStart = 0; CenterOn(0); }
        _s = s;
        _menuSession = s;
        _sel = null;
        _dragging = false;
        InitCurrentValues();
    }

    void PickSong(CustomSong song)
    {
        if (!_sessions.TryGetValue(song.Id, out var s))
        {
            s = SongSession.Open(song.Id, song, 0);
            _sessions[song.Id] = s;
        }
        SelectMenuSong(s);
        Note($"menu mode: editing '{s.Title}' ({NoLiveNote})");
        Plugin.L.LogInfo($"Menu mode: editing {s.Title} ({s.SongId}) in {s.Folder}");
    }

    /// <summary>Back to the song list (menu mode). The session stays cached, so its draft is kept.</summary>
    void ShowPicker()
    {
        if (_s != null) _picker.RefreshSidecar(_s.Song);
        _confirmChange = false;
        _s = null;
        _sel = null;
        _dragging = _rulerDrag = false;
        _help = false;
    }

    void ShowPanel()
    {
        if (!_visible) { _prevCursorVisible = Cursor.visible; _prevLock = Cursor.lockState; }
        _visible = true;
        Patches.BlockMenuInput = true;
    }

    /// <summary>Menu mode: disable the game's UI EventSystem so mouse clicks don't reach the menus behind the overlay.</summary>
    void BlockMouse(bool on)
    {
        try
        {
            if (on)
            {
                if (!Plugin.BlockGameMouse.Value) return;
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null && es.enabled)
                {
                    es.enabled = false;
                    _disabledEs.Add(es);
                    Plugin.L.LogInfo("Menu mode: game UI mouse input paused");
                }
            }
            else if (_disabledEs.Count > 0)
            {
                foreach (var es in _disabledEs)
                    try { if (es != null) es.enabled = true; } catch { }
                _disabledEs.Clear();
                Plugin.L.LogInfo("Menu mode: game UI mouse input restored");
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("Menu mode mouse block: " + e.Message); }
    }

    void Hide()
    {
        _visible = false;
        _help = false;
        _dragging = false;
        _rulerDrag = false;
        _confirmChange = false;
        Patches.BlockMenuInput = false;
        BlockMouse(false);
        try { Cursor.visible = _prevCursorVisible; Cursor.lockState = _prevLock; } catch { }
        if (_wePaused) { GameBridge.Resume(); _wePaused = false; }
        if (!_menuMode && !Plugin.LivePreviewWhenHidden.Value) _live.SetActive(false, _rig, GameBridge.TimeMs);
    }

    /// <param name="toMenu">Back in the menus: if the overlay was open, continue in menu mode on the same song.</param>
    void LeaveSong(bool toMenu)
    {
        var last = _s;
        bool wasVisible = _visible;
        if (last != null && last.Dirty && !(toMenu && wasVisible))
            Toast($"Venue builder: unsaved show edits for '{last.Title}' are kept until the game closes - press {Plugin.Hotkey.Value} in the menus to save");
        if (_visible) Hide();
        _live.SetActive(false, null, 0);   // components are gone with the scene; nothing to reset
        Patches.BlockMenuInput = false;
        _rig = null;
        _s = null;
        _activeId = null;
        _wePaused = false;
        if (last != null) _menuSession = last;
        if (toMenu && wasVisible)
        {
            Plugin.L.LogInfo("Song left: continuing in menu mode");
            _cursorMs = 0;
            OpenMenu(last);
        }
    }

    void OnDestroy() { Patches.ReleaseGameShow(); Patches.BlockMenuInput = false; BlockMouse(false); }

    void Toast(string msg) { _toast = msg; _toastUntil = Time.unscaledTime + 4f; Plugin.L.LogInfo(msg); }

    void InitCurrentValues()
    {
        _current.Clear();
        _current[Lane.Lighting] = _rig != null && _rig.Palettes.Count > 0 ? new List<string> { _rig.Palettes[0] } : new List<string>();
        _current[Lane.Mood] = new List<string> { "Neutral" };
        _current[Lane.Camera] = new List<string>();
        _current[Lane.Spotlight] = new List<string> { "StageFront" };
        _current[Lane.SingAlong] = new List<string> { "StageFront" };
        _current[Lane.Focus] = new List<string> { "Guitarist" };
        _current[Lane.Avoid] = new List<string> { "Drummer" };
        _current[Lane.Trigger] = new List<string> { VenueRig.TriggerSpecialEffect };
    }

    // ---------------------------------------------------------------- OnGUI

    void OnGUI()
    {
        try
        {
            if (_toast != null && Time.unscaledTime < _toastUntil)
            {
                Draw.EnsureStyles(1);
                var r = new Rect(Screen.width / 2f - 260, 40, 520, 30);
                Draw.Fill(r, new Color(0, 0, 0, 0.8f));
                Draw.Text(r, _toast, Draw.Center);
            }
            if (!_visible || (_s == null && !_menuMode))
            {
                var ev = Event.current;
                if (ev != null && ev.type == EventType.KeyDown && Enum.TryParse<KeyCode>(Plugin.Hotkey.Value, true, out var hk) && ev.keyCode == hk) Toggle();
                return;
            }

            _scale = Plugin.UiScale.Value > 0 ? Plugin.UiScale.Value : Mathf.Max(0.75f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(_scale, _scale, 1));
            _W = Screen.width / _scale;
            _H = Screen.height / _scale;
            _panelH = Mathf.Min(Plugin.PanelHeight.Value, _H - 40);
            _panelY = _H - _panelH;
            Draw.EnsureStyles(_scale);

            if (_s == null) { DrawSongPicker(); return; }
            if (_confirmChange) { DrawConfirmChange(); return; }

            long now = Now;
            long len = Math.Max(_s.LengthMs, 1000);
            _ruler = new Rect(LabelW + 8, _panelY + 34, _W - LabelW - 16, RulerH);
            _tl = new Rect(_ruler.x, _ruler.yMax, _ruler.width, LaneH * VenueDoc.AllLanes.Length);
            ClampView(len);
            if (_follow && !_dragging && !_rulerDrag && (now < _viewStart || now > _viewStart + _viewLen * 0.85)) CenterOn(now);

            var e = Event.current;
            HandleInput(e, now, len);

            Draw.Fill(new Rect(0, _panelY, _W, _panelH), new Color(0.06f, 0.06f, 0.08f, 0.92f));
            Draw.Fill(new Rect(0, _panelY, _W, 1), new Color(1f, 0.8f, 0.3f, 0.8f));
            DrawHeader(now, len);
            DrawTimeline(now, len);
            DrawScrollbar(len);
            float by = _tl.yMax + 22;
            DrawPicker(new Rect(8, by, _W * 0.58f - 12, _H - by - 26));
            DrawSide(new Rect(_W * 0.58f + 4, by, _W * 0.42f - 12, _H - by - 26), now, len);
            DrawStatus(new Rect(8, _H - 22, _W - 16, 20));
            if (_help) DrawHelp();
        }
        catch (Exception ex)
        {
            Plugin.L.LogError("Overlay.OnGUI: " + ex);
            try { Hide(); } catch { _visible = false; Patches.BlockMenuInput = false; BlockMouse(false); }
            Toast("Venue builder hit an error and closed (see BepInEx log). Press F9 to reopen.");
        }
        finally { GUI.matrix = Matrix4x4.identity; }
    }

    // ---------------------------------------------------------------- input

    bool TextFocused
    {
        get
        {
            var n = GUI.GetNameOfFocusedControl();
            return n == "vb_free" || n == "vb_n" || n == SongPicker.SearchControl;
        }
    }

    // ---------------------------------------------------------------- menu mode screens

    void DrawPanelBackground()
    {
        Draw.Fill(new Rect(0, _panelY, _W, _panelH), new Color(0.06f, 0.06f, 0.08f, 0.95f));
        Draw.Fill(new Rect(0, _panelY, _W, 1), new Color(1f, 0.8f, 0.3f, 0.8f));
    }

    bool HotkeyEvent(Event e) =>
        e.type == EventType.KeyDown && Enum.TryParse<KeyCode>(Plugin.Hotkey.Value, true, out var hk) && e.keyCode == hk;

    void DrawSongPicker()
    {
        var e = Event.current;
        if (HotkeyEvent(e)) { Toggle(); Use(e); return; }
        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
        {
            if (TextFocused) GUI.FocusControl(null);
            else if (_menuSession != null) SelectMenuSong(_menuSession);
            Use(e);
            if (_s != null) return;
        }
        DrawPanelBackground();
        float y = _panelY + 6;
        Draw.Text(new Rect(10, y, 700, 22), "Venue Builder (menu mode) - pick a custom song", Draw.Header);
        float x = _W - 8;
        Rect B(float w) { x -= w + 4; return new Rect(x, y, w, 22); }
        if (Draw.Button(B(60), "Close")) { Hide(); return; }
        if (_menuSession != null && Draw.Button(B(Math.Min(320, 70 + _menuSession.Title.Length * 7)), "Back to " + _menuSession.Title)) { SelectMenuSong(_menuSession); return; }
        var picked = _picker.DrawList(new Rect(8, _panelY + 34, _W - 16, _panelH - 62),
            id => _sessions.TryGetValue(id, out var ss) && ss.Dirty, _menuSession?.SongId);
        Draw.Text(new Rect(12, _H - 22, _W - 24, 20),
            "Edit the venue show here, save, then play the song. Live preview of lights/cameras needs the song running (" + Plugin.Hotkey.Value + " in the song).", Draw.Small, new Color(0.7f, 0.7f, 0.75f));
        if (picked != null) PickSong(picked);
    }

    void DrawConfirmChange()
    {
        var e = Event.current;
        if (HotkeyEvent(e)) { Toggle(); Use(e); return; }
        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { _confirmChange = false; Use(e); return; }
        DrawPanelBackground();
        var r = new Rect(_W / 2 - 260, _panelY + 60, 520, 120);
        Draw.Fill(r, new Color(0.04f, 0.04f, 0.06f, 0.98f));
        Draw.Frame(r, new Color(1f, 0.8f, 0.3f, 0.8f));
        Draw.Text(new Rect(r.x + 12, r.y + 10, r.width - 24, 22), "Unsaved changes", Draw.Header);
        Draw.Text(new Rect(r.x + 12, r.y + 38, r.width - 24, 20), $"'{_s.Title}' has unsaved venue edits. Save them before changing song?", Draw.Label);
        float bx = r.x + 12, by = r.yMax - 34;
        if (Draw.Button(new Rect(bx, by, 110, 24), "Save")) { if (_s.Save()) ShowPicker(); else _confirmChange = false; return; }
        if (Draw.Button(new Rect(bx + 118, by, 110, 24), "Discard")) { _s.ReloadFromDisk(); Plugin.L.LogInfo($"[{_s.Title}] unsaved edits discarded"); ShowPicker(); return; }
        if (Draw.Button(new Rect(bx + 236, by, 110, 24), "Cancel")) _confirmChange = false;
    }

    void ChangeSong()
    {
        if (_s != null && _s.Dirty) _confirmChange = true;
        else ShowPicker();
    }

    void HandleInput(Event e, long now, long len)
    {
        var type = e.type;
        if (type == EventType.KeyDown) { if (HandleKey(e, now, len)) Use(e); return; }

        var mp = e.mousePosition;
        if (type == EventType.ScrollWheel && (_tl.Contains(mp) || _ruler.Contains(mp)))
        {
            float d = e.delta.y != 0 ? e.delta.y : e.delta.x;
            if (e.shift) _viewStart += Math.Sign(d) * _viewLen * 0.15;
            else
            {
                double at = XToMs(mp.x);
                double f = d > 0 ? 1.25 : 0.8;
                _viewLen = Math.Clamp(_viewLen * f, 2000, Math.Max(4000, len));
                _viewStart = at - (mp.x - _tl.x) / _tl.width * _viewLen;
                _follow = false;
            }
            ClampView(len);
            Use(e);
            return;
        }

        if (type == EventType.MouseDown)
        {
            if (TextFocused && !(new Rect(0, _panelY, _W, _panelH).Contains(mp) && !_tl.Contains(mp) && !_ruler.Contains(mp))) GUI.FocusControl(null);
            if (_ruler.Contains(mp) && e.button == 0)
            {
                _rulerDrag = true;
                if (_menuMode) SeekTo((long)XToMs(mp.x));
                Use(e);
                return;
            }
            if (_tl.Contains(mp))
            {
                var lane = VenueDoc.AllLanes[Mathf.Clamp((int)((mp.y - _tl.y) / LaneH), 0, VenueDoc.AllLanes.Length - 1)];
                var hit = HitEvent(lane, mp.x);
                if (e.button == 1)
                {
                    if (hit != null) DeleteEvent(lane, hit);
                }
                else if (e.button == 0)
                {
                    _lane = lane;
                    if (hit != null)
                    {
                        _sel = hit; _selLane = lane;
                        _dragging = true; _dragMoved = false; _dragOrig = hit.TimeMs; _dragX0 = mp.x;
                        PreviewEvent(lane, hit);
                    }
                    else
                    {
                        _sel = null;
                        if (e.clickCount >= 2) AddEvent(lane, Snap(XToMs(mp.x), e.alt), CurrentValues(lane));
                    }
                }
                Use(e);
            }
            return;
        }
        if (type == EventType.MouseDrag)
        {
            if (_dragging && _sel != null)
            {
                long t = Snap(_dragOrig + (long)((mp.x - _dragX0) / _tl.width * _viewLen), e.alt);
                t = Math.Clamp(t, 0, len);
                if (t != _sel.TimeMs)
                {
                    if (!_dragMoved) { _s.History.Record(_s.Doc, "move event"); _dragMoved = true; }
                    _sel.TimeMs = t;
                }
                Use(e);
            }
            else if (_rulerDrag)
            {
                if (_menuMode) SeekTo(Math.Clamp((long)XToMs(mp.x), 0, len));   // free scrubbing (no audio to seek)
                Use(e);
            }
            return;
        }
        if (type == EventType.MouseUp)
        {
            if (_dragging) { _dragging = false; if (_dragMoved) _s.Doc.SortAll(); Use(e); }
            if (_rulerDrag)
            {
                _rulerDrag = false;
                SeekTo(Math.Clamp((long)XToMs(mp.x), 0, len));
                Use(e);
            }
        }
    }

    static void Use(Event e) { try { e.Use(); } catch { } }

    bool HandleKey(Event e, long now, long len)
    {
        var k = e.keyCode;
        if (k == KeyCode.None) return false;
        if (Enum.TryParse<KeyCode>(Plugin.Hotkey.Value, true, out var hk) && k == hk) { Toggle(); return true; } // debounced against Update
        if (TextFocused)
        {
            if (k == KeyCode.Return || k == KeyCode.KeypadEnter) { ApplyFreeText(); GUI.FocusControl(null); return true; }
            if (k == KeyCode.Escape) { GUI.FocusControl(null); return true; }
            return false;
        }
        bool ctrl = e.control || e.command;
        switch (k)
        {
            case KeyCode.Space: TogglePlay(); return true;
            case KeyCode.Alpha1: case KeyCode.Alpha2: case KeyCode.Alpha3: case KeyCode.Alpha4:
            case KeyCode.Alpha5: case KeyCode.Alpha6: case KeyCode.Alpha7: case KeyCode.Alpha8:
                _lane = VenueDoc.AllLanes[k - KeyCode.Alpha1]; return true;
            case KeyCode.UpArrow: _lane = VenueDoc.AllLanes[Math.Max(0, (int)_lane - 1)]; return true;
            case KeyCode.DownArrow: _lane = VenueDoc.AllLanes[Math.Min(VenueDoc.AllLanes.Length - 1, (int)_lane + 1)]; return true;
            case KeyCode.Return: case KeyCode.KeypadEnter: case KeyCode.Insert: case KeyCode.I:
                AddEvent(_lane, Snap(now, e.alt), CurrentValues(_lane)); return true;
            case KeyCode.Delete: case KeyCode.Backspace:
                if (_sel != null) DeleteEvent(_selLane, _sel); return true;
            case KeyCode.Z when ctrl: if (e.shift) Redo(); else Undo(); return true;
            case KeyCode.Y when ctrl: Redo(); return true;
            case KeyCode.S when ctrl: _s.Save(); return true;
            case KeyCode.LeftArrow: case KeyCode.RightArrow:
            {
                int dir = k == KeyCode.LeftArrow ? -1 : 1;
                if (_sel != null) Nudge(dir, e.shift);
                else SeekTo(Math.Max(0, now + dir * (e.shift ? 1000 : 5000)));
                return true;
            }
            case KeyCode.LeftBracket: SelectNeighbour(-1, now); return true;
            case KeyCode.RightBracket: SelectNeighbour(1, now); return true;
            case KeyCode.P when _menuMode: Note(NoLiveNote); return true;
            case KeyCode.P: if (_sel != null) PreviewEvent(_selLane, _sel); else PreviewValues(_lane, CurrentValues(_lane), now); return true;
            case KeyCode.L: SetLive(!_live.Active); return true;
            case KeyCode.F: _follow = !_follow; if (_follow) CenterOn(now); return true;
            case KeyCode.G: _snap = !_snap; return true;
            case KeyCode.Equals: case KeyCode.KeypadPlus: Zoom(0.8, now, len); return true;
            case KeyCode.Minus: case KeyCode.KeypadMinus: Zoom(1.25, now, len); return true;
            case KeyCode.Home: SeekTo(0); return true;
            case KeyCode.End when _menuMode: SeekTo(len); return true;
            case KeyCode.H: case KeyCode.F1: _help = !_help; return true;
            case KeyCode.Escape: if (_help) _help = false; else _sel = null; return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- edit operations

    List<string> CurrentValues(Lane l) => _current.TryGetValue(l, out var v) ? v : new List<string>();

    void AddEvent(Lane lane, long t, List<string> values)
    {
        if (VenueDoc.RequiresValue(lane) && VenueDoc.Normalize(lane, values).Count == 0)
        {
            Toast(lane == Lane.Lighting ? "Pick a palette first (the lighting event needs a cue)" : "Pick a value first");
            return;
        }
        t = Math.Clamp(t, 0, Math.Max(_s.LengthMs, 0));
        var ev = new VenueEvent { TimeMs = t, Values = VenueDoc.Normalize(lane, values) };
        _s.Edit($"add {LaneNames[(int)lane]}", d =>
        {
            d[lane].RemoveAll(x => x.TimeMs == t);   // one event per lane per instant
            d[lane].Add(ev);
        });
        _sel = ev; _selLane = lane; _lane = lane;
        PreviewEvent(lane, ev);
    }

    void DeleteEvent(Lane lane, VenueEvent ev)
    {
        _s.Edit($"delete {LaneNames[(int)lane]}", d => d[lane].Remove(ev));
        if (_sel == ev) _sel = null;
    }

    void SetValue(Lane lane, List<string> values, string label)
    {
        values = VenueDoc.Normalize(lane, values);
        _current[lane] = values;
        if (_sel != null && _selLane == lane)
        {
            var ev = _sel;
            if (!ev.Values.SequenceEqual(values) && !(VenueDoc.RequiresValue(lane) && values.Count == 0))
                _s.Edit($"set {LaneNames[(int)lane]} {label}", _ => ev.Values = new List<string>(values));
            PreviewEvent(lane, ev);
        }
        else PreviewValues(lane, values, Now);
    }

    void Nudge(int dir, bool fine)
    {
        var ev = _sel;
        long step = fine ? 10 : BeatStep(ev.TimeMs, dir);
        long t = Math.Clamp(ev.TimeMs + dir * step, 0, _s.LengthMs);
        if (_snap && !fine) t = Snap(t, false);
        if (t == ev.TimeMs) return;
        _s.Edit("nudge", _ => ev.TimeMs = t);
    }

    void SelectNeighbour(int dir, long now)
    {
        var list = _s.Doc[_lane];
        if (list.Count == 0) return;
        long from = _sel != null && _selLane == _lane ? _sel.TimeMs : now;
        var next = dir > 0 ? list.FirstOrDefault(x => x.TimeMs > from) : list.LastOrDefault(x => x.TimeMs < from);
        if (next == null) return;
        _sel = next; _selLane = _lane;
        if (next.TimeMs < _viewStart || next.TimeMs > _viewStart + _viewLen) { _follow = false; CenterOn(next.TimeMs); }
        PreviewEvent(_lane, next);
    }

    void Undo()
    {
        if (!_s.History.CanUndo) return;
        _s.Doc = _s.History.Undo(_s.Doc, out var l);
        _sel = null;
        Note("undo: " + l);
    }

    void Redo()
    {
        if (!_s.History.CanRedo) return;
        _s.Doc = _s.History.Redo(_s.Doc, out var l);
        _sel = null;
        Note("redo: " + l);
    }

    void TogglePlay()
    {
        if (_menuMode) { Note("menu mode has no audio: click/drag the ruler or use Left/Right/Home/End to move the cursor"); return; }
        if (GameBridge.Paused) { GameBridge.Resume(); _wePaused = false; }
        else _wePaused = GameBridge.Pause(Plugin.KeepAnimatingWhilePaused.Value);
    }

    void SetLive(bool on)
    {
        if (_menuMode || _rig == null) { Note(NoLiveNote); return; }
        _live.SetActive(on, _rig, GameBridge.TimeMs);
        if (on) _live.Resync(_s.Doc, _rig, GameBridge.TimeMs);
        _rig.LastPreview = on ? "live preview ON (game's own show paused)" : "live preview OFF (game show resumed)";
    }

    void ApplyFreeText()
    {
        var t = (_freeText ?? "").Trim();
        if (t.Length == 0) return;
        var vals = t.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
        SetValue(_lane, vals, t);
    }

    // ---------------------------------------------------------------- previews

    void PreviewEvent(Lane lane, VenueEvent ev)
    {
        if (_rig == null) return;
        if (lane == Lane.Camera) { LivePlayer.CameraCut(_s.Doc, _rig, ev); return; }
        PreviewValues(lane, ev.Values, ev.TimeMs);
    }

    void PreviewValues(Lane lane, List<string> values, long atMs)
    {
        if (_rig == null) return;
        switch (lane)
        {
            case Lane.Lighting: _rig.PreviewLighting(values); break;
            case Lane.Mood: if (values.Count > 0) _rig.PreviewMood(values[0]); break;
            case Lane.Camera:
                if (values.Count > 0) _rig.LastPreview = "camera: cuts with cue strings are ignored by the game";
                else _rig.PreviewCameraCut(LivePlayer.At(_s.Doc[Lane.Focus], atMs)?.Values, LivePlayer.At(_s.Doc[Lane.Avoid], atMs)?.Values);
                break;
            case Lane.Focus: _rig.PreviewCameraCut(values, LivePlayer.At(_s.Doc[Lane.Avoid], atMs)?.Values); break;
            case Lane.Avoid: _rig.PreviewCameraCut(LivePlayer.At(_s.Doc[Lane.Focus], atMs)?.Values, values); break;
            case Lane.Trigger: _rig.PreviewTrigger(values); break;
            default: _rig.LastPreview = $"{LaneNames[(int)lane]}: no visible consumer in the current game build (stored for the loader)"; break;
        }
    }

    // ---------------------------------------------------------------- time axis helpers

    double XToMs(float x) => _viewStart + (x - _tl.x) / _tl.width * _viewLen;
    float MsToX(double ms) => (float)(_tl.x + (ms - _viewStart) / _viewLen * _tl.width);

    void CenterOn(long ms) => _viewStart = ms - _viewLen * 0.25;

    void ClampView(long len)
    {
        _viewLen = Math.Clamp(_viewLen, 2000, Math.Max(4000, len + 2000));
        _viewStart = Math.Clamp(_viewStart, -1000, Math.Max(-1000, len + 1000 - _viewLen));
    }

    void Zoom(double f, long now, long len)
    {
        double center = _follow ? now : _viewStart + _viewLen / 2;
        _viewLen = Math.Clamp(_viewLen * f, 2000, Math.Max(4000, len));
        _viewStart = center - _viewLen / 2;
        ClampView(len);
    }

    List<long> Beats => _s.Chart?.Beats;

    long Snap(double ms, bool disable)
    {
        long t = (long)Math.Round(ms);
        if (!_snap || disable) return Math.Max(0, t);
        var b = Beats;
        if (b == null || b.Count == 0) return Math.Max(0, t);
        int i = b.BinarySearch(t);
        if (i >= 0) return b[i];
        i = ~i;
        long best = i < b.Count ? b[i] : b[^1];
        if (i > 0 && Math.Abs(b[i - 1] - t) < Math.Abs(best - t)) best = b[i - 1];
        // only snap when within half a beat-ish of the pointer
        return Math.Abs(best - t) < 400 ? best : Math.Max(0, t);
    }

    long BeatStep(long at, int dir)
    {
        var b = Beats;
        if (b == null || b.Count < 2) return 500;
        int i = b.BinarySearch(at);
        if (i < 0) i = ~i;
        i = Math.Clamp(i, 1, b.Count - 1);
        return Math.Max(10, b[i] - b[i - 1]);
    }

    VenueEvent HitEvent(Lane lane, float x)
    {
        VenueEvent best = null; float bestD = 7;
        foreach (var ev in _s.Doc[lane])
        {
            float d = Math.Abs(MsToX(ev.TimeMs) - x);
            if (d < bestD) { bestD = d; best = ev; }
        }
        return best;
    }

    // ---------------------------------------------------------------- drawing

    void DrawHeader(long now, long len)
    {
        float y = _panelY + 6;
        Draw.Text(new Rect(10, y, 520, 22), $"Venue Builder{(_menuMode ? " (menu mode)" : "")} - {_s.Title}{(_s.Dirty ? "  *unsaved*" : "")}", Draw.Header);
        float x = _W - 8;
        Rect B(float w) { x -= w + 4; return new Rect(x, y, w, 22); }
        if (Draw.Button(B(60), "Close")) Hide();
        if (Draw.Button(B(50), "Help", _help)) _help = !_help;
        if (_menuMode) { if (Draw.Button(B(100), "Change song")) ChangeSong(); }
        else if (Draw.Button(B(90), _live.Active ? "Live: ON" : "Live: off", _live.Active)) SetLive(!_live.Active);
        if (Draw.Button(B(60), "Snap", _snap)) _snap = !_snap;
        if (Draw.Button(B(64), "Follow", _follow)) { _follow = !_follow; if (_follow) CenterOn(now); }
        if (!_menuMode && Draw.Button(B(70), GameBridge.Paused ? "Play" : "Pause")) TogglePlay();
        if (Draw.Button(B(56), "Redo", false, _s.History.CanRedo)) Redo();
        if (Draw.Button(B(56), "Undo", false, _s.History.CanUndo)) Undo();
        if (Draw.Button(B(70), "Reload")) { _s.ReloadFromDisk(undoable: true); _sel = null; }
        if (Draw.Button(B(60), "Save", _s.Dirty)) _s.Save();
        string info = _menuMode
            ? $"{Draw.Time(now)} / {Draw.TimeShort(len)}   {NoLiveNote}" + (_s.LengthSource is "game" or "audio" or "loader" ? "" : "   (" + SongLength.Describe(_s.LengthSource) + ")")
            : $"{Draw.Time(now)} / {Draw.TimeShort(len)}   venue: {_rig?.VenueName}   {(GameBridge.Paused ? "[paused]" : "")}";
        Draw.Text(new Rect(540, y + 2, Math.Max(10, x - 548), 20), info, Draw.Small, _menuMode && _s.LengthSource == "default" ? new Color(1f, 0.7f, 0.5f) : null);
    }

    void DrawTimeline(long now, long len)
    {
        // ruler
        Draw.Fill(_ruler, new Color(0.14f, 0.14f, 0.18f));
        var chart = _s.Chart;
        double pxPerMs = _tl.width / _viewLen;
        if (chart != null)
        {
            var beats = chart.Beats;
            bool showBeats = beats.Count > 1 && pxPerMs * (beats.Count > 1 ? beats[1] - beats[0] : 500) > 6;
            if (showBeats)
                foreach (var b in beats)
                {
                    if (b < _viewStart) continue;
                    if (b > _viewStart + _viewLen) break;
                    Draw.Fill(new Rect(MsToX(b), _tl.y, 1, _tl.height), new Color(1, 1, 1, 0.05f));
                }
            int mi = 0;
            foreach (var m in chart.Measures)
            {
                mi++;
                if (m < _viewStart) continue;
                if (m > _viewStart + _viewLen) break;
                float x = MsToX(m);
                Draw.Fill(new Rect(x, _ruler.y + 12, 1, _ruler.height - 12 + _tl.height), new Color(1, 1, 1, 0.12f));
            }
            foreach (var (t, name) in _s.Sections)
            {
                if (t < _viewStart - 5000) continue;
                if (t > _viewStart + _viewLen) break;
                float x = MsToX(t);
                if (x >= _ruler.x - 1) Draw.Fill(new Rect(x, _ruler.y, 2, _ruler.height), new Color(1f, 0.85f, 0.3f, 0.9f));
                if (x + 4 < _ruler.xMax) Draw.Text(new Rect(Math.Max(x + 3, _ruler.x), _ruler.y, Math.Min(160, _ruler.xMax - x - 4), 14), name, Draw.Small, new Color(1f, 0.85f, 0.3f));
            }
        }
        // time labels
        double step = NiceStep(_viewLen / Math.Max(1, _tl.width / 90));
        for (double t = Math.Ceiling(_viewStart / step) * step; t < _viewStart + _viewLen; t += step)
        {
            if (t < 0) continue;
            float x = MsToX(t);
            Draw.Fill(new Rect(x, _ruler.yMax - 5, 1, 5), new Color(1, 1, 1, 0.5f));
            Draw.Text(new Rect(x + 2, _ruler.y + 9, 60, 14), Draw.TimeShort((long)t), Draw.Small, new Color(0.7f, 0.7f, 0.75f));
        }
        Draw.Text(new Rect(8, _ruler.y + 3, LabelW, 18), "click ruler = seek", Draw.Small, new Color(0.6f, 0.6f, 0.6f));

        // lanes
        foreach (var lane in VenueDoc.AllLanes)
        {
            int li = (int)lane;
            var row = new Rect(_tl.x, _tl.y + li * LaneH, _tl.width, LaneH);
            Draw.Fill(row, li % 2 == 0 ? new Color(1, 1, 1, 0.035f) : new Color(0, 0, 0, 0.0f));
            var lab = new Rect(8, row.y, LabelW, LaneH);
            if (lane == _lane) Draw.Fill(new Rect(0, row.y, _W, LaneH), new Color(0.3f, 0.6f, 1f, 0.12f));
            Draw.Fill(new Rect(lab.x, lab.y + 4, 4, LaneH - 8), LaneColors[li]);
            Draw.Text(new Rect(lab.x + 8, lab.y + 2, LabelW - 8, LaneH), $"{li + 1} {LaneNames[li]} ({_s.Doc[lane].Count})", lane == _lane ? Draw.Bold : Draw.Label);

            var list = _s.Doc[lane];
            for (int i = 0; i < list.Count; i++)
            {
                var ev = list[i];
                if (ev.TimeMs > _viewStart + _viewLen) break;
                long nextT = i + 1 < list.Count ? list[i + 1].TimeMs : long.MaxValue;
                if (nextT < _viewStart && i + 1 < list.Count) continue;
                float x = MsToX(ev.TimeMs);
                float nx = nextT == long.MaxValue ? _tl.xMax : Math.Min(_tl.xMax, MsToX(nextT));
                bool sel = ev == _sel;
                var c = LaneColors[li];
                if (x >= _tl.x - 6)
                {
                    Draw.Fill(new Rect(x - 3, row.y + 3, 6, LaneH - 6), sel ? Color.white : c);
                    if (sel) Draw.Frame(new Rect(x - 5, row.y + 1, 10, LaneH - 2), Color.white);
                }
                float lx = Math.Max(x + 5, _tl.x + 2);
                float w = nx - lx - 3;
                if (w > 14) Draw.Text(new Rect(lx, row.y + 3, w, LaneH - 4), Short(lane, ev), Draw.Small, sel ? Color.white : new Color(c.r, c.g, c.b, 0.9f));
            }
        }
        Draw.Frame(new Rect(_ruler.x - 1, _ruler.y - 1, _ruler.width + 2, _ruler.height + _tl.height + 2), new Color(1, 1, 1, 0.15f));

        // playhead
        if (now >= _viewStart && now <= _viewStart + _viewLen)
        {
            float px = MsToX(now);
            Draw.Fill(new Rect(px - 1, _ruler.y, 2, _ruler.height + _tl.height), new Color(1f, 0.2f, 0.2f, 0.95f));
        }
        if (_rulerDrag)
        {
            float mx = Mathf.Clamp(Event.current.mousePosition.x, _tl.x, _tl.xMax);
            Draw.Fill(new Rect(mx, _ruler.y, 1, _ruler.height + _tl.height), new Color(1f, 1f, 1f, 0.6f));
            Draw.Text(new Rect(mx + 4, _ruler.y - 16, 90, 16), Draw.Time((long)XToMs(mx)), Draw.Small);
        }
    }

    static double NiceStep(double raw)
    {
        double[] steps = { 500, 1000, 2000, 5000, 10000, 15000, 30000, 60000, 120000, 300000 };
        foreach (var s in steps) if (s >= raw) return s;
        return 600000;
    }

    static string Short(Lane lane, VenueEvent ev)
    {
        var v = ev.Values;
        switch (lane)
        {
            case Lane.Camera: return v.Count == 0 ? "cut" : "cue: " + string.Join("|", v);
            case Lane.Spotlight: case Lane.SingAlong:
                return v.Count == 0 ? "off" : string.Join(" ", v.Select(x => x.Replace("Stage", "")));
            case Lane.Focus: case Lane.Avoid:
                return v.Count == 0 ? "none" : string.Join(" ", v.Select(x => x.Length > 4 ? x.Substring(0, 4) : x));
            default: return v.Count == 0 ? "(empty)" : string.Join(" | ", v);
        }
    }

    void DrawScrollbar(long len)
    {
        var r = new Rect(_tl.x, _tl.yMax + 3, _tl.width, 14);
        double total = Math.Max(len + 2000, _viewLen);
        float v = GUI.HorizontalScrollbar(r, (float)(_viewStart + 1000), (float)_viewLen, 0f, (float)total);
        double nv = v - 1000;
        if (Math.Abs(nv - _viewStart) > 1) { _viewStart = nv; _follow = false; }
    }

    void DrawPicker(Rect area)
    {
        Draw.Fill(area, new Color(1, 1, 1, 0.03f));
        var cur = CurrentValues(_lane);
        string target = _sel != null && _selLane == _lane ? $"selected event @ {Draw.Time(_sel.TimeMs)}" : "new events (Enter = add at playhead, double-click lane = add there)";
        Draw.Text(new Rect(area.x + 6, area.y + 2, area.width - 12, 18), $"{LaneNames[(int)_lane]} value for {target}:  [{string.Join(", ", (_sel != null && _selLane == _lane ? _sel.Values : cur))}]", Draw.Bold);

        var options = Options(_lane);
        var allowed = VenueDoc.AllowedValues(_lane);
        bool multiToggle = allowed != null && !VenueDoc.IsSingleValue(_lane);
        var active = _sel != null && _selLane == _lane ? _sel.Values : cur;

        // free text row
        float fy = area.yMax - 24;
        Draw.Text(new Rect(area.x + 6, fy + 2, 70, 20), "custom:", Draw.Small);
        GUI.SetNextControlName("vb_free");
        _freeText = GUI.TextField(new Rect(area.x + 60, fy, area.width - 200, 22), _freeText ?? "");
        if (Draw.Button(new Rect(area.xMax - 136, fy, 64, 22), "Use")) ApplyFreeText();
        if (Draw.Button(new Rect(area.xMax - 68, fy, 62, 22), "Add")) { ApplyFreeText(); AddEvent(_lane, Snap(Now, false), CurrentValues(_lane)); }

        var view = new Rect(area.x, area.y + 22, area.width, fy - area.y - 26);
        const float bw = 170, bh = 22;
        int cols = Math.Max(1, (int)((view.width - 20) / (bw + 4)));
        int rows = (options.Count + cols - 1) / cols;
        int visRows = Math.Max(1, (int)((view.height - 2) / (bh + 4)));
        _pickTop = Draw.ScrollRows(view, _pickTop, rows, visRows, 1);
        for (int i = _pickTop * cols; i < Math.Min(options.Count, (_pickTop + visRows) * cols); i++)
        {
            var (label, values, hint) = options[i];
            var r = new Rect(view.x + 4 + i % cols * (bw + 4), view.y + 2 + (i / cols - _pickTop) * (bh + 4), bw, bh);
            bool on = multiToggle ? values.Count == 1 && active.Contains(values[0]) || values.Count == 0 && active.Count == 0
                                  : active.SequenceEqual(values);
            var oldC = GUI.contentColor;
            if (hint == "vocab") GUI.contentColor = new Color(0.75f, 0.85f, 1f);
            else if (hint == "warn") GUI.contentColor = new Color(1f, 0.7f, 0.5f);
            if (Draw.Button(r, label, on))
            {
                if (hint == "camera" && values.Count == 1 && _rig != null)
                {
                    var cam = _rig.Cameras.FirstOrDefault(c => $"{c.Type}:{c.Name}" == values[0]);
                    if (cam.Cam != null) _rig.ActivateCamera(cam.Cam, values[0]);
                }
                else if (hint == "cutfocus") CutWithFocus(values);
                else if (multiToggle && values.Count == 1)
                {
                    var nv = new List<string>(active);
                    if (nv.Contains(values[0])) nv.Remove(values[0]); else nv.Add(values[0]);
                    SetValue(_lane, nv, values[0]);
                }
                else if (Event.current.shift && !VenueDoc.IsSingleValue(_lane) && values.Count == 1)
                {
                    var nv = new List<string>(active);
                    if (!nv.Contains(values[0])) nv.Add(values[0]);
                    SetValue(_lane, nv, "+" + values[0]);
                }
                else SetValue(_lane, new List<string>(values), label);
            }
            GUI.contentColor = oldC;
        }
    }

    /// <summary>Picker entries for a lane: (button label, values, hint) — hint: null, "vocab", "warn", "camera", "cutfocus".</summary>
    List<(string Label, List<string> Values, string Hint)> Options(Lane lane)
    {
        var o = new List<(string, List<string>, string)>();
        var vocab = Vocab.Get();
        switch (lane)
        {
            case Lane.Lighting:
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in _rig?.Palettes ?? new List<string>()) if (seen.Add(p)) o.Add((p, new List<string> { p }, null));
                if (_rig != null && vocab.PalettesByVenue.TryGetValue(_rig.VenueName, out var vp))
                    foreach (var p in vp) if (seen.Add(p)) o.Add((p + " *", new List<string> { p }, "vocab"));
                if (_rig == null)   // menu mode: the venue is unknown, offer every recorded palette
                    foreach (var p in vocab.AllPalettes()) if (seen.Add(p)) o.Add((p + " *", new List<string> { p }, "vocab"));
                foreach (var p in vocab.LightingCues) if (seen.Add(p)) o.Add((p + " *", new List<string> { p }, "vocab"));
                break;
            }
            case Lane.Mood:
                foreach (var m in VenueDoc.Moods) o.Add((m, new List<string> { m }, null));
                break;
            case Lane.Camera:
                o.Add(("Auto cut", new List<string>(), null));
                foreach (var p in new[] { "Guitarist", "Bassist", "Drummer", "Vocalist", "All" })
                    o.Add(($"Cut + focus {p}", new List<string> { p }, "cutfocus"));
                if (_rig != null)
                    foreach (var c in _rig.Cameras) o.Add(($"view {c.Type}:{c.Name}", new List<string> { $"{c.Type}:{c.Name}" }, "camera"));
                foreach (var p in vocab.CameraCutCues) o.Add(($"cue {p} (ignored!)", new List<string> { p }, "warn"));
                break;
            case Lane.Spotlight: case Lane.SingAlong:
                o.Add(("Off (None)", new List<string>(), null));
                foreach (var l in VenueDoc.Locations) o.Add((l, new List<string> { l }, null));
                break;
            case Lane.Focus: case Lane.Avoid:
                o.Add(("None", new List<string>(), null));
                foreach (var p in VenueDoc.Performers) o.Add((p, new List<string> { p }, null));
                break;
            case Lane.Trigger:
            {
                var seen = new HashSet<string> { VenueRig.TriggerSpecialEffect };
                o.Add((VenueRig.TriggerSpecialEffect, new List<string> { VenueRig.TriggerSpecialEffect }, null));
                foreach (var p in vocab.TriggerCues) if (seen.Add(p)) o.Add((p + " *", new List<string> { p }, "vocab"));
                break;
            }
        }
        return o;
    }

    void CutWithFocus(List<string> performer)
    {
        long t = _sel != null && _selLane == Lane.Camera ? _sel.TimeMs : Snap(Now, false);
        var cut = _sel != null && _selLane == Lane.Camera ? _sel : null;
        var focus = new VenueEvent { TimeMs = t, Values = VenueDoc.Normalize(Lane.Focus, performer) };
        _s.Edit("cut + focus", d =>
        {
            if (cut == null)
            {
                d[Lane.Camera].RemoveAll(x => x.TimeMs == t);
                d[Lane.Camera].Add(cut = new VenueEvent(t));
            }
            else cut.Values.Clear();
            d[Lane.Focus].RemoveAll(x => x.TimeMs == t);
            d[Lane.Focus].Add(focus);
        });
        _sel = cut; _selLane = Lane.Camera;
        _rig?.PreviewCameraCut(focus.Values, LivePlayer.At(_s.Doc[Lane.Avoid], t)?.Values);
    }

    void DrawSide(Rect area, long now, long len)
    {
        Draw.Fill(area, new Color(1, 1, 1, 0.03f));
        float x = area.x + 6, y = area.y + 2, w = area.width - 12;

        // selected event
        if (_sel != null)
        {
            Draw.Text(new Rect(x, y, w, 18), $"Selected: {LaneNames[(int)_selLane]} @ {Draw.Time(_sel.TimeMs)}  [{string.Join(", ", _sel.Values)}]", Draw.Bold);
            y += 20;
            float bx = x;
            Rect B(float bw) { var r = new Rect(bx, y, bw, 22); bx += bw + 4; return r; }
            if (Draw.Button(B(60), "Seek")) SeekTo(_sel.TimeMs);
            if (Draw.Button(B(70), "Preview", false, !_menuMode)) PreviewEvent(_selLane, _sel);
            if (Draw.Button(B(52), "<beat")) Nudge(-1, false);
            if (Draw.Button(B(52), "beat>")) Nudge(1, false);
            if (Draw.Button(B(80), "To playhead")) { var ev = _sel; long t = now; _s.Edit("move to playhead", _ => ev.TimeMs = t); }
            if (Draw.Button(B(62), "Delete")) DeleteEvent(_selLane, _sel);
            y += 28;
        }
        else
        {
            Draw.Text(new Rect(x, y, w, 18), "No event selected (click one; [ ] = prev/next in lane)", Draw.Label, new Color(0.7f, 0.7f, 0.7f));
            y += 22;
            if (Draw.Button(new Rect(x, y, 200, 22), $"Add {LaneNames[(int)_lane]} at playhead")) AddEvent(_lane, Snap(now, false), CurrentValues(_lane));
            y += 28;
        }

        // quick fill
        Draw.Fill(new Rect(x, y, w, 1), new Color(1, 1, 1, 0.15f));
        y += 4;
        Draw.Text(new Rect(x, y, w, 18), "Quick fill", Draw.Bold);
        y += 20;
        var chart = _s.Chart;
        var sections = _s.Sections;
        string secInfo = _s.ChartTask == null ? "" : !_s.ChartTask.IsCompleted ? "reading chart..." : chart?.Error != null ? "chart error: " + chart.Error : $"{sections.Count} sections, {chart?.Beats.Count ?? 0} beats";
        bool hasSecs = sections.Count > 0;
        if (Draw.Button(new Rect(x, y, 230, 22), "Auto from sections (mood+light)", false, hasSecs))
        {
            var pals = _rig?.Palettes.ToList() ?? new List<string>();
            int n = 0;
            _s.Edit("auto from sections", d => n = QuickFill.FromSections(d, sections, pals));
            _sel = null;
            Note($"auto from sections: {n} events" + (pals.Count == 0 ? (_menuMode ? " (moods only: lighting palettes come from the venue - fill them in the song)" : " (no palettes in this venue: moods only)") : ""));
        }
        Draw.Text(new Rect(x + 236, y + 2, w - 236, 20), secInfo, Draw.Small);
        y += 26;
        Draw.Text(new Rect(x, y + 2, 120, 20), "Camera cut every", Draw.Label);
        if (Draw.Button(new Rect(x + 122, y, 24, 22), "-")) _everyN = Math.Max(1, _everyN / 2);
        Draw.Text(new Rect(x + 148, y + 2, 34, 20), _everyN.ToString(), Draw.Center);
        if (Draw.Button(new Rect(x + 184, y, 24, 22), "+")) _everyN = Math.Min(64, _everyN * 2);
        Draw.Text(new Rect(x + 212, y + 2, 44, 20), "beats:", Draw.Label);
        bool hasBeats = chart != null && chart.Beats.Count > 0;
        if (Draw.Button(new Rect(x + 258, y, 90, 22), "whole song", false, hasBeats))
            FillCameras(chart, 0, len);
        if (Draw.Button(new Rect(x + 352, y, 80, 22), "in view", false, hasBeats))
            FillCameras(chart, (long)Math.Max(0, _viewStart), (long)(_viewStart + _viewLen));
        y += 28;
        if (Draw.Button(new Rect(x, y, 230, 22), $"Clear {LaneNames[(int)_lane]} lane in view"))
        {
            long a = (long)_viewStart, b = (long)(_viewStart + _viewLen); var lane = _lane;
            _s.Edit("clear in view", d => d[lane].RemoveAll(ev => ev.TimeMs >= a && ev.TimeMs <= b));
            _sel = null;
        }
        if (_menuMode) Draw.Text(new Rect(x + 236, y + 2, w - 236, 20), "Rescan venue / import game's show: " + NoLiveNote, Draw.Small, new Color(0.7f, 0.7f, 0.75f));
        else if (Draw.Button(new Rect(x + 236, y, 110, 22), "Rescan venue")) { _rig = VenueRig.Discover(); }
        if (!_menuMode && Draw.Button(new Rect(x + 350, y, 150, 22), "Import game's show"))
        {
            var notes = new List<string>();
            try
            {
                var ch = GameBridge.Gm?.Chart;
                if (ch == null) _rig.LastPreview = "import: no chart loaded";
                else
                {
                    var imported = GameChartReader.ImportVenue(ch, notes);
                    if (imported.Count == 0) notes.Add("the loaded chart has no venue events");
                    else { _s.Edit("import game's show", d => { foreach (var l in VenueDoc.AllLanes) { d[l].Clear(); d[l].AddRange(imported[l]); } }); _sel = null; }
                    _rig.LastPreview = $"imported {imported.Count} events from the loaded chart" + (notes.Count > 0 ? " (" + string.Join("; ", notes) + ")" : "");
                }
            }
            catch (Exception ex) { _rig.LastPreview = "import failed: " + ex.Message; }
        }
        y += 28;

        // notes for the current lane
        if (_wrap == null) _wrap = new GUIStyle(Draw.Small) { wordWrap = true };
        Draw.Text(new Rect(x, y, w, area.yMax - y), LaneNote(_lane), _wrap, new Color(0.75f, 0.75f, 0.78f));
    }

    void FillCameras(SongChartInfo chart, long from, long to)
    {
        int n = 0, every = _everyN;
        _s.Edit($"camera every {every} beats", d => n = QuickFill.CameraEveryNBeats(d, chart.Beats, every, from, to));
        _sel = null;
        Note($"{n} camera cuts every {every} beats");
    }

    static string LaneNote(Lane l) => l switch
    {
        Lane.Lighting => "Lighting cue = colour palette name of the venue (exact, case-sensitive). Several cues = the game picks one at random. Names marked * come from venue_vocab.json and may not exist in this venue (menu mode: the venue is unknown, so all recorded palettes are listed).",
        Lane.Mood => "Mood drives performer facial expressions (MoodToFacial).",
        Lane.Camera => "The game cuts to a random camera, preferring the Focus performer and skipping Avoid. A cut WITH cue strings is ignored by the current game build, so keep cuts empty and steer them with Focus/Avoid ('Cut + focus').",
        Lane.Spotlight or Lane.SingAlong => "Stored and passed to the game, but no component in the current game build reads it (no visible effect yet).",
        Lane.Focus => "Performer priority for camera cuts in effect from this time on.",
        Lane.Avoid => "Performers the camera should avoid from this time on.",
        Lane.Trigger => "Only 'play_special_effect' does something today: it fires the venue's lasers/smoke - in-game only when band health is high (>= 200/300).",
        _ => "",
    };

    void DrawStatus(Rect r)
    {
        Draw.Fill(r, new Color(0, 0, 0, 0.4f));
        string s = $"{_s.Status}   |   {(_rig != null ? _rig.LastPreview : _note)}";
        if (_s.LoadWarnings.Count > 0) s += $"   |   warnings: {string.Join("; ", _s.LoadWarnings.Take(3))}";
        Draw.Text(new Rect(r.x + 4, r.y + 2, r.width - 8, r.height), s, Draw.Small);
    }

    void DrawHelp()
    {
        var r = new Rect(_W / 2 - 360, Math.Max(10, _panelY - 470), 720, 460);
        Draw.Fill(r, new Color(0.04f, 0.04f, 0.06f, 0.96f));
        Draw.Frame(r, new Color(1f, 0.8f, 0.3f, 0.8f));
        string[] lines =
        {
            "F9  toggle the builder: in a custom song = song mode; in the menus = menu mode (song picker)          H / F1  help",
            "Menu mode: no venue or audio - edit, Quick fill, undo and Save work; drag the ruler / Left/Right/Home/End move the cursor.",
            "Space  play / pause          Left/Right  seek 5 s (Shift 1 s) or nudge selected event by a beat (Shift 10 ms)",
            "1-8 or Up/Down  choose lane          [ / ]  previous / next event in lane (previews it)",
            "Enter / I / Insert  add event at playhead with the lane's current value",
            "Double-click lane  add event there          Click event  select + preview          Drag  move (snaps to beats)",
            "Right-click event / Delete  delete          Alt while placing/dragging  no snap          G  toggle snap",
            "Click or drag the ruler  seek          Mouse wheel  zoom          Shift+wheel  scroll          + / -  zoom",
            "F  follow playhead          Home  go to start          P  preview selected event / current value",
            "Ctrl+Z  undo          Ctrl+Y / Ctrl+Shift+Z  redo          Ctrl+S  save          L  live preview on/off",
            "",
            "Picker: click a value to set it for the selected event (or for new events) and preview it.",
            "  Shift+click adds another cue (lighting/triggers: the game picks one at random).",
            "  Spotlight / Sing-along / Focus / Avoid values toggle (combined flags). 'custom' accepts comma-separated text.",
            "Live preview plays your edits through the venue while the song runs and pauses the game's own show playback.",
            "",
            "Save writes backstage_venue.json into the song folder (old file kept as .bak-<time>).",
            "The loader applies it the next time the song is loaded. Times are song audio milliseconds.",
        };
        float y = r.y + 10;
        Draw.Text(new Rect(r.x + 12, y, r.width - 24, 22), "Venue Builder - shortcuts", Draw.Header);
        y += 28;
        foreach (var l in lines) { Draw.Text(new Rect(r.x + 12, y, r.width - 24, 20), l, Draw.Small); y += 21; }
        if (Draw.Button(new Rect(r.xMax - 80, r.yMax - 30, 70, 22), "Close")) _help = false;
    }
}
