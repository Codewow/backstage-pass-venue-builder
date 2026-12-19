using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BackstagePass.Library;
using BackstagePass.VenueBuilder.Model;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>Editing state for one custom song (kept per song id so leaving a song keeps an unsaved draft).</summary>
internal sealed class SongSession
{
    public string SongId;
    public CustomSong Song;
    public VenueDoc Doc = new();
    public VenueDoc Saved = new();
    public readonly EditHistory History = new();
    public Task<SongChartInfo> ChartTask;
    public List<string> LoadWarnings = new();
    public string Status = "";
    public long LengthMs;
    /// <summary>Sections from the game's loaded Chart (fallback when the song files have none).</summary>
    public List<(long TimeMs, string Name)> GameSections = new();

    public List<(long TimeMs, string Name)> Sections => Chart is SongChartInfo c && c.Sections.Count > 0 ? c.Sections : GameSections;

    public string Folder => Song?.Folder;
    public string Title => Song == null ? SongId : $"{Song.Artist} - {Song.Name}";
    public bool Dirty => !Doc.ContentEquals(Saved);
    public SongChartInfo Chart => ChartTask != null && ChartTask.IsCompletedSuccessfully ? ChartTask.Result : null;

    public static SongSession Open(string id, CustomSong song, long gameLengthMs)
    {
        var s = new SongSession { SongId = id, Song = song };
        s.LengthMs = gameLengthMs > 0 ? gameLengthMs : Math.Max(song.LengthMs, 1000);
        s.ReloadFromDisk();
        long len = s.LengthMs;
        s.ChartTask = Task.Run(() => SongChartInfo.Read(song, len));
        return s;
    }

    /// <param name="undoable">Keep the current document on the undo stack (the Reload button) instead of clearing history.</param>
    public void ReloadFromDisk(bool undoable = false)
    {
        if (undoable) History.Record(Doc, "reload from disk");
        LoadWarnings.Clear();
        try
        {
            var d = VenueDoc.Load(Song.Folder, LoadWarnings);
            Doc = d ?? new VenueDoc();
            Saved = Doc.Clone();
            Status = d == null ? "New show (no backstage_venue.json yet)" : $"Loaded {VenueDoc.FileName}: {Doc.Count} events" + (LoadWarnings.Count > 0 ? $", {LoadWarnings.Count} warnings" : "");
        }
        catch (Exception e)
        {
            Doc = new VenueDoc();
            Saved = new VenueDoc();
            // Don't let a later save silently replace a file we could not read: Saved != disk, so Save makes a backup anyway.
            Status = $"Could not read {VenueDoc.FileName}: {e.Message} (saving will back it up first)";
            Plugin.L.LogWarning(Status);
        }
        if (!undoable) History.Clear();
        foreach (var w in LoadWarnings) Plugin.L.LogWarning($"[{Title}] {w}");
    }

    public bool Save()
    {
        try
        {
            var backup = Doc.Save(Song.Folder, out bool written);
            Saved = Doc.Clone();
            Status = !written ? "Saved (no changes on disk)"
                : backup != null ? $"Saved {VenueDoc.FileName} (previous version kept as {Path.GetFileName(backup)})"
                : $"Saved {VenueDoc.FileName}";
            Plugin.L.LogInfo($"[{Title}] {Status} -> {Song.Folder}");
            return true;
        }
        catch (Exception e)
        {
            Status = "SAVE FAILED: " + e.Message;
            Plugin.L.LogError($"[{Title}] {Status}");
            return false;
        }
    }

    public void Edit(string label, Action<VenueDoc> change)
    {
        History.Record(Doc, label);
        change(Doc);
        Doc.SortAll();
    }
}
