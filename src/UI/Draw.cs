using System;
using UnityEngine;

namespace BackstagePass.VenueBuilder.UI;

/// <summary>IMGUI primitives built only from explicit-Rect GUI calls (GUILayout is not used: parts are stripped in IL2CPP builds).</summary>
internal static class Draw
{
    static Texture2D _white;
    public static GUIStyle Label, Small, Bold, Center, Header, Box;

    public static Texture2D White
    {
        get
        {
            if (_white == null || !_white)
            {
                _white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _white.SetPixel(0, 0, Color.white);
                _white.Apply();
                _white.hideFlags = HideFlags.HideAndDontSave;
                Box = null; // rebuild styles that reference the texture
            }
            return _white;
        }
    }

    /// <summary>Must be called from OnGUI (GUI.skin is only valid there).</summary>
    public static void EnsureStyles(float scale)
    {
        var w = White;
        if (Label != null && Box != null) return;
        Label = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, clipping = TextClipping.Clip, richText = false };
        Label.normal.textColor = new Color(0.92f, 0.92f, 0.92f);
        Small = new GUIStyle(Label) { fontSize = 11 };
        Bold = new GUIStyle(Label) { fontStyle = FontStyle.Bold };
        Center = new GUIStyle(Label) { alignment = TextAnchor.MiddleCenter };
        Header = new GUIStyle(Label) { fontSize = 15, fontStyle = FontStyle.Bold };
        Header.normal.textColor = new Color(1f, 0.85f, 0.45f);
        Box = new GUIStyle(GUI.skin.box);
        Box.normal.background = w;
    }

    public static void Fill(Rect r, Color c)
    {
        var old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, White);
        GUI.color = old;
    }

    public static void Frame(Rect r, Color c, float t = 1f)
    {
        Fill(new Rect(r.x, r.y, r.width, t), c);
        Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
        Fill(new Rect(r.x, r.y, t, r.height), c);
        Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
    }

    public static void Text(Rect r, string s, GUIStyle st = null, Color? color = null)
    {
        st ??= Label;
        if (color is Color c)
        {
            var old = st.normal.textColor;
            st.normal.textColor = c;
            GUI.Label(r, s, st);
            st.normal.textColor = old;
        }
        else GUI.Label(r, s, st);
    }

    /// <summary>Button with an "on" tint.</summary>
    public static bool Button(Rect r, string text, bool on = false, bool enabled = true)
    {
        var oldBg = GUI.backgroundColor;
        var oldEn = GUI.enabled;
        if (on) GUI.backgroundColor = new Color(0.3f, 0.8f, 1f);
        GUI.enabled = enabled;
        bool b = GUI.Button(r, text);
        GUI.backgroundColor = oldBg;
        GUI.enabled = oldEn;
        return b;
    }

    public static string Time(long ms)
    {
        if (ms < 0) ms = 0;
        return $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    }

    public static string TimeShort(long ms) => $"{ms / 60000}:{ms / 1000 % 60:00}";

    /// <summary>
    /// Row-based scrolling without GUI.BeginScrollView (stripped from the game's build): handles the mouse wheel over
    /// <paramref name="view"/> and clicks/drags on a thin track at its right edge, draws the track, returns the new top row.
    /// </summary>
    public static int ScrollRows(Rect view, int top, int totalRows, int visibleRows, int wheelStep = 3)
    {
        int max = Math.Max(0, totalRows - visibleRows);
        var e = Event.current;
        if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition))
        {
            top += e.delta.y > 0 ? wheelStep : e.delta.y < 0 ? -wheelStep : 0;
            e.Use();
        }
        var track = new Rect(view.xMax - 14, view.y, 12, view.height);
        if (max > 0)
        {
            if ((e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && e.button == 0 && track.Contains(e.mousePosition))
            {
                top = (int)Math.Round((e.mousePosition.y - track.y) / Math.Max(1f, track.height) * max);
                e.Use();
            }
            top = Math.Clamp(top, 0, max);
            Fill(track, new Color(1, 1, 1, 0.06f));
            float th = Math.Max(20f, track.height * visibleRows / Math.Max(1, totalRows));
            Fill(new Rect(track.x + 2, track.y + (track.height - th) * top / max, track.width - 4, th), new Color(1, 1, 1, 0.35f));
        }
        return Math.Clamp(top, 0, max);
    }
}
