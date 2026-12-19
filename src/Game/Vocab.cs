using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Optional vocabulary recorded by the loader in BepInEx/probe/venue_vocab.json (palette names per venue scene,
/// cameras per venue, and the distinct cue strings seen in built-in charts). Read-only; missing file = empty.
/// </summary>
internal sealed class Vocab
{
    public Dictionary<string, List<string>> PalettesByVenue = new();
    public Dictionary<string, List<string>> CamerasByVenue = new();
    public List<string> LightingCues = new(), CameraCutCues = new(), TriggerCues = new(), Moods = new();
    public DateTime LoadedStamp;

    public static string FilePath => Path.Combine(BepInEx.Paths.BepInExRootPath, "probe", "venue_vocab.json");

    static Vocab _cached;

    /// <summary>Re-reads the file when it changed on disk.</summary>
    public static Vocab Get()
    {
        try
        {
            var p = FilePath;
            if (!File.Exists(p)) return _cached = new Vocab();
            var stamp = File.GetLastWriteTimeUtc(p);
            if (_cached != null && _cached.LoadedStamp == stamp) return _cached;
            var v = Parse(File.ReadAllText(p));
            v.LoadedStamp = stamp;
            return _cached = v;
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning("venue_vocab.json: " + e.Message);
            return _cached ??= new Vocab();
        }
    }

    static Vocab Parse(string json)
    {
        var v = new Vocab();
        using var d = JsonDocument.Parse(json);
        var r = d.RootElement;
        Map(r, "PalettesByVenue", v.PalettesByVenue);
        Map(r, "CamerasByVenue", v.CamerasByVenue);
        List(r, "LightingCues", v.LightingCues);
        List(r, "CameraCutCues", v.CameraCutCues);
        List(r, "TriggerCues", v.TriggerCues);
        List(r, "Moods", v.Moods);
        return v;
    }

    static void List(JsonElement r, string name, List<string> into)
    {
        if (r.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var s in a.EnumerateArray()) if (s.ValueKind == JsonValueKind.String) into.Add(s.GetString());
    }

    static void Map(JsonElement r, string name, Dictionary<string, List<string>> into)
    {
        if (!r.TryGetProperty(name, out var o) || o.ValueKind != JsonValueKind.Object) return;
        foreach (var p in o.EnumerateObject())
        {
            var l = new List<string>();
            if (p.Value.ValueKind == JsonValueKind.Array)
                foreach (var s in p.Value.EnumerateArray()) if (s.ValueKind == JsonValueKind.String) l.Add(s.GetString());
            into[p.Name] = l;
        }
    }

    public IEnumerable<string> AllPalettes() => PalettesByVenue.Values.SelectMany(x => x).Distinct();
}
