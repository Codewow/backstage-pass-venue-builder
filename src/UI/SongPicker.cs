using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BackstagePass.Library;
using BackstagePass.VenueBuilder.Game;
using BackstagePass.VenueBuilder.Model;
using UnityEngine;

namespace BackstagePass.VenueBuilder.UI;

/// <summary>
/// Menu-mode song list: the loader's custom songs with a search box, marking songs that already have a venue
/// sidecar (backstage_venue.json) or venue cues in their chart. Marks are computed on a worker thread
/// (read-only file checks in the song folders).
/// </summary>
internal sealed class SongPicker
{
    sealed class Row
    {
        public CustomSong Song;
        public string Artist, Title;
        public volatile bool Sidecar, ChartVenue;
    }

    Task<List<CustomSong>> _task;
    List<Row> _rows;
    List<Row> _shown;
    string _shownQuery;
    Task _marks;
    volatile bool _marksDone;
    string _query = "";
    Vector2 _scroll;
    const float RowH = 24;

    public const string SearchControl = "vb_search";

    /// <summary>Starts (or reuses) the background song list load.</summary>
    public void Begin(bool refresh = false)
    {
        if (refresh) { _rows = null; _shown = null; }
        if (refresh || _task == null || _task.IsFaulted) _task = SongLocator.AllSongs(refresh);
    }

    /// <summary>Re-checks the sidecar mark of one song (after the user saved it).</summary>
    public void RefreshSidecar(CustomSong song)
    {
        if (_rows == null || song == null) return;
        foreach (var r in _rows)
            if (r.Song.Id == song.Id)
                try { r.Sidecar = File.Exists(VenueDoc.PathIn(song.Folder)); } catch { }
    }

    void Ensure()
    {
        if (_rows != null || _task == null || !_task.IsCompleted) return;
        var list = _task.IsCompletedSuccessfully ? _task.Result : new List<CustomSong>();
        if (_task.IsFaulted) Plugin.L.LogWarning("Song picker: song list failed: " + _task.Exception?.GetBaseException().Message);
        _rows = list.Where(s => s != null && s.Folder != null)
                    .Select(s => new Row { Song = s, Artist = s.Artist ?? "", Title = s.Name ?? Path.GetFileName(s.Folder) })
                    .ToList();
        _shown = null;
        var rows = _rows;
        _marksDone = false;
        _marks = Task.Run(() =>
        {
            foreach (var r in rows)
                try { r.Sidecar = File.Exists(VenueDoc.PathIn(r.Song.Folder)); } catch { }
            foreach (var r in rows)
            {
                try
                {
                    if (string.IsNullOrEmpty(r.Song.ChartPath) || !File.Exists(r.Song.ChartPath)) continue;
                    r.ChartVenue = r.Song.IsMidi
                        ? VenueMarks.MidiHasVenueTrack(File.ReadAllBytes(r.Song.ChartPath))
                        : VenueMarks.ChartHasLighting(File.ReadAllText(r.Song.ChartPath));
                }
                catch { }
            }
            _marksDone = true;
        });
    }

    /// <summary>Draws the picker; returns the song the user clicked, or null.</summary>
    /// <param name="isDraft">True for songs with unsaved edits in this game session.</param>
    public CustomSong DrawList(Rect area, Func<string, bool> isDraft, string currentId)
    {
        Ensure();
        float x = area.x + 6, y = area.y + 2, w = area.width - 12;

        Draw.Text(new Rect(x, y + 2, 60, 20), "Search:", Draw.Label);
        GUI.SetNextControlName(SearchControl);
        _query = GUI.TextField(new Rect(x + 60, y, Math.Min(360, w - 300), 22), _query ?? "");
        if (Draw.Button(new Rect(x + 64 + Math.Min(360, w - 300), y, 54, 22), "Clear", false, !string.IsNullOrEmpty(_query))) { _query = ""; GUI.FocusControl(null); }

        string info;
        if (_rows == null) info = "loading the song list...";
        else
        {
            if (_shown == null || _shownQuery != _query)
            {
                _shown = SongFilter.Apply(_rows, _query, r => r.Artist, r => r.Title);
                _shownQuery = _query;
                _scroll = Vector2.zero;
            }
            info = $"{_shown.Count} of {_rows.Count} songs" + (_marksDone ? "" : "   (checking for venue shows...)");
        }
        float ix = x + 124 + Math.Min(360, w - 300);
        Draw.Text(new Rect(ix, y + 2, Math.Max(10, area.xMax - ix - 90), 20), info, Draw.Small);
        if (Draw.Button(new Rect(area.xMax - 84, y, 78, 22), "Rescan", false, _rows != null)) Begin(refresh: true);
        y += 26;
        Draw.Text(new Rect(x, y, w, 18), "Click a song to edit its venue show.   [venue file] = has backstage_venue.json   [chart venue] = its chart has venue cues   [draft] = unsaved edits", Draw.Small, new Color(0.7f, 0.7f, 0.75f));
        y += 20;

        if (_shown == null) return null;
        var view = new Rect(area.x, y, area.width, area.yMax - y);
        var content = new Rect(0, 0, view.width - 20, Math.Max(view.height, _shown.Count * RowH + 4));
        CustomSong picked = null;
        _scroll = GUI.BeginScrollView(view, _scroll, content);
        int first = Math.Max(0, (int)(_scroll.y / RowH) - 1);
        int last = Math.Min(_shown.Count, first + (int)(view.height / RowH) + 3);
        for (int i = first; i < last; i++)
        {
            var row = _shown[i];
            var r = new Rect(2, i * RowH, content.width - 4, RowH - 2);
            if (Draw.Button(r, "", row.Song.Id == currentId)) picked = row.Song;
            float tagX = r.xMax - 6;
            Rect Tag(float tw) { tagX -= tw + 4; return new Rect(tagX, r.y + 3, tw, r.height - 4); }
            if (isDraft(row.Song.Id)) Draw.Text(Tag(44), "[draft]", Draw.Small, new Color(1f, 0.65f, 0.3f));
            if (row.ChartVenue) Draw.Text(Tag(84), "[chart venue]", Draw.Small, new Color(0.5f, 0.8f, 1f));
            if (row.Sidecar) Draw.Text(Tag(78), "[venue file]", Draw.Small, new Color(0.5f, 1f, 0.5f));
            Draw.Text(new Rect(r.x + 8, r.y + 3, Math.Max(10, tagX - r.x - 12), r.height - 4), $"{row.Artist} - {row.Title}", Draw.Label);
        }
        if (_shown.Count == 0)
            Draw.Text(new Rect(8, 4, content.width - 16, 20), _rows.Count == 0 ? "No custom songs found (check the loader's SongsFolder setting)." : "No song matches the search.", Draw.Label);
        GUI.EndScrollView();
        return picked;
    }
}
