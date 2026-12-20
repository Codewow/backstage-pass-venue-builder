using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BackstagePass.VenueBuilder.Model;

/// <summary>Search for the menu-mode song picker. Pure functions (tested offline).</summary>
public static class SongFilter
{
    /// <summary>
    /// True when every whitespace-separated word of <paramref name="query"/> occurs (case-insensitively) in
    /// "artist title". An empty query matches everything.
    /// </summary>
    public static bool Matches(string query, string artist, string title)
    {
        var words = Words(query);
        if (words.Length == 0) return true;
        var hay = ((artist ?? "") + " " + (title ?? "")).ToLowerInvariant();
        return words.All(w => hay.Contains(w));
    }

    /// <summary>Filters and sorts by artist, then title (both case-insensitive).</summary>
    public static List<T> Apply<T>(IEnumerable<T> items, string query, Func<T, string> artist, Func<T, string> title)
    {
        var words = Words(query);
        return items
            .Where(i => words.Length == 0 || Matches(query, artist(i), title(i)))
            .OrderBy(i => artist(i) ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => title(i) ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    static string[] Words(string query) =>
        (query ?? "").ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Song length when no game song player is running (menu mode).</summary>
public static class SongLength
{
    public const long DefaultMs = 180_000;
    /// <summary>Room after the chart's last event when the length comes from the chart.</summary>
    public const long ChartTailMs = 2_000;

    /// <summary>
    /// First known of: the game's song player, the audio stems (Ogg/Opus headers), the chart's last event
    /// (plus <see cref="ChartTailMs"/>), song.ini song_length, then <see cref="DefaultMs"/>.
    /// </summary>
    public static (long Ms, string Source) Resolve(long gameMs, long audioMs, long chartLastEventMs, long iniMs)
    {
        if (gameMs > 0) return (gameMs, "game");
        if (audioMs > 0) return (audioMs, "audio");
        if (chartLastEventMs > 0) return (chartLastEventMs + ChartTailMs, "chart");
        if (iniMs > 0) return (iniMs, "song.ini");
        return (DefaultMs, "default");
    }

    public static string Describe(string source) => source switch
    {
        "game" => "length from the game",
        "audio" => "length from the audio",
        "chart" => "length from the chart's last event (audio length unknown)",
        "song.ini" => "length from song.ini (audio and chart length unknown)",
        "default" => $"length unknown: using {DefaultMs / 60000}:{DefaultMs / 1000 % 60:00}",
        _ => "",
    };
}

/// <summary>Cheap "does this chart carry venue cues" checks for the picker (no full parse).</summary>
public static class VenueMarks
{
    static readonly byte[] MidiVenueName = { 0xFF, 0x03, 0x05, (byte)'V', (byte)'E', (byte)'N', (byte)'U', (byte)'E' };
    static readonly Regex ChartLighting = new(@"=\s*E\s+""?\[?lighting", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A notes.mid with a track named VENUE (track-name meta event).</summary>
    public static bool MidiHasVenueTrack(byte[] data)
    {
        if (data == null) return false;
        for (int i = 0; i + MidiVenueName.Length <= data.Length; i++)
        {
            int k = 0;
            while (k < MidiVenueName.Length && data[i + k] == MidiVenueName[k]) k++;
            if (k == MidiVenueName.Length) return true;
        }
        return false;
    }

    /// <summary>A notes.chart with lighting events (the only venue events the loader reads from .chart files).</summary>
    public static bool ChartHasLighting(string text) => text != null && ChartLighting.IsMatch(text);
}
