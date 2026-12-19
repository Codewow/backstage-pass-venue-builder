using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace BackstagePass.VenueBuilder.Model;

// Pure model of backstage_venue.json (legacy name backstage_venue.json is still read) (docs/venue-sidecar.md in the loader project, format v1).
// No game references: this file is also compiled into the round-trip test.

public enum Lane { Lighting, Mood, Camera, Spotlight, SingAlong, Focus, Avoid, Trigger }

public sealed class VenueEvent
{
    public long TimeMs;
    /// <summary>
    /// Lane-dependent values: lighting/camera/trigger cue strings; a single mood name; location names
    /// (spotlight / sing-along); performer names (focus / avoid). Empty list is meaningful
    /// (camera = automatic cut, location/performer = None).
    /// </summary>
    public List<string> Values = new();

    public VenueEvent() { }
    public VenueEvent(long timeMs, params string[] values) { TimeMs = timeMs; Values = values.ToList(); }
    public VenueEvent Clone() => new() { TimeMs = TimeMs, Values = new List<string>(Values) };
    public override string ToString() => $"{TimeMs}:[{string.Join(",", Values)}]";
}

public sealed class VenueDoc
{
    public const string FileName = "backstage_venue.json";
    public const string LegacyFileName = "backstage_venue.json";
    public const string FormatId = "backstage-venue";
    public const string LegacyFormatId = "backstage-venue";
    public const int FormatVersion = 1;

    public static readonly string[] Moods = { "Light", "Excited", "Neutral", "Powerful", "Serious", "Heavy" };
    public static readonly string[] Locations = { "StageFront", "StageLeft", "StageRight", "StageRear" };
    public static readonly string[] Performers = { "Guitarist", "Bassist", "Drummer", "Vocalist", "All" };
    public static readonly Lane[] AllLanes = (Lane[])Enum.GetValues(typeof(Lane));

    /// <summary>JSON array name, and the per-event value property, for each lane.</summary>
    public static (string Array, string Prop) JsonNames(Lane l) => l switch
    {
        Lane.Lighting => ("lighting", "cues"),
        Lane.Mood => ("moods", "mood"),
        Lane.Camera => ("cameraCuts", "cues"),
        Lane.Spotlight => ("spotlights", "locations"),
        Lane.SingAlong => ("singAlongs", "locations"),
        Lane.Focus => ("performerPriorities", "performers"),
        Lane.Avoid => ("performerAvoidances", "performers"),
        Lane.Trigger => ("triggers", "cues"),
        _ => throw new ArgumentOutOfRangeException(nameof(l)),
    };

    public static string[] AllowedValues(Lane l) => l switch
    {
        Lane.Mood => Moods,
        Lane.Spotlight or Lane.SingAlong => Locations,
        Lane.Focus or Lane.Avoid => Performers,
        _ => null, // free strings
    };

    public static bool IsSingleValue(Lane l) => l == Lane.Mood;

    /// <summary>
    /// Lighting events need at least one cue: VenueLightingController.ChartUpdate indexes the cue array with
    /// RngUtil.Range(0, length) and would throw on an empty one. Such events are never written.
    /// </summary>
    public static bool RequiresValue(Lane l) => l == Lane.Lighting || l == Lane.Mood;

    public static bool IsWritable(Lane l, VenueEvent e) => !RequiresValue(l) || Normalize(l, e.Values).Count > 0;

    public readonly Dictionary<Lane, List<VenueEvent>> Lanes = AllLanes.ToDictionary(l => l, _ => new List<VenueEvent>());

    public List<VenueEvent> this[Lane l] => Lanes[l];
    public int Count => Lanes.Values.Sum(v => v.Count);

    public VenueDoc Clone()
    {
        var d = new VenueDoc();
        foreach (var l in AllLanes) d.Lanes[l].AddRange(Lanes[l].Select(e => e.Clone()));
        return d;
    }

    public void SortAll()
    {
        foreach (var l in AllLanes)
        {
            // stable sort: keeps insertion order for equal times
            var s = Lanes[l].Select((e, i) => (e, i)).OrderBy(x => x.e.TimeMs).ThenBy(x => x.i).Select(x => x.e).ToList();
            Lanes[l].Clear(); Lanes[l].AddRange(s);
        }
    }

    /// <summary>Normalises values: canonical casing for enums, de-duplicated flags, "All" absorbs others.</summary>
    public static List<string> Normalize(Lane l, IEnumerable<string> values)
    {
        var allowed = AllowedValues(l);
        var list = new List<string>();
        foreach (var raw in values ?? Enumerable.Empty<string>())
        {
            if (raw == null) continue;
            var v = raw.Trim();
            if (v.Length == 0) continue;
            if (allowed != null)
            {
                var canon = allowed.FirstOrDefault(a => a.Equals(v, StringComparison.OrdinalIgnoreCase));
                if (canon == null) continue;
                v = canon;
            }
            if (allowed != null && list.Contains(v)) continue;
            list.Add(v);
        }
        if ((l == Lane.Focus || l == Lane.Avoid) && list.Contains("All")) list = new List<string> { "All" };
        if (IsSingleValue(l) && list.Count > 1) list = list.Take(1).ToList();
        if (l == Lane.Spotlight || l == Lane.SingAlong || l == Lane.Focus || l == Lane.Avoid)
            list = list.OrderBy(v => Array.IndexOf(allowed, v)).ToList();
        return list;
    }

    // ------------------------------------------------------------------ JSON

    public string ToJson()
    {
        SortAll();
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("format", FormatId);
            w.WriteNumber("version", FormatVersion);
            foreach (var l in AllLanes)
            {
                var (arr, prop) = JsonNames(l);
                w.WriteStartArray(arr);
                foreach (var e in Lanes[l])
                {
                    if (!IsWritable(l, e)) continue;
                    w.WriteStartObject();
                    w.WriteNumber("timeMs", Math.Max(0, e.TimeMs));
                    var vals = Normalize(l, e.Values);
                    if (IsSingleValue(l)) w.WriteString(prop, vals.FirstOrDefault() ?? "Neutral");
                    else
                    {
                        w.WriteStartArray(prop);
                        foreach (var v in vals) w.WriteStringValue(v);
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    /// <summary>Lenient parse (unknown fields ignored, missing arrays = empty). Problems go to <paramref name="warnings"/>.</summary>
    public static VenueDoc FromJson(string json, List<string> warnings = null)
    {
        warnings ??= new List<string>();
        var doc = new VenueDoc();
        using var jd = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = jd.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("root is not a JSON object");
        if (!root.TryGetProperty("format", out var fmt) || fmt.ValueKind != JsonValueKind.String || (fmt.GetString() != FormatId && fmt.GetString() != LegacyFormatId))
            warnings.Add($"\"format\" is not \"{FormatId}\"");
        if (root.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.Number && ver.TryGetInt32(out var vi) && vi > FormatVersion)
            warnings.Add($"file version {vi} is newer than this builder (v{FormatVersion}); unknown data will be dropped on save");

        foreach (var l in AllLanes)
        {
            var (arr, prop) = JsonNames(l);
            if (!root.TryGetProperty(arr, out var a)) continue;
            if (a.ValueKind != JsonValueKind.Array) { warnings.Add($"\"{arr}\" is not an array"); continue; }
            int idx = 0;
            foreach (var item in a.EnumerateArray())
            {
                idx++;
                if (item.ValueKind != JsonValueKind.Object) { warnings.Add($"{arr}[{idx - 1}] is not an object"); continue; }
                if (!item.TryGetProperty("timeMs", out var t) || t.ValueKind != JsonValueKind.Number) { warnings.Add($"{arr}[{idx - 1}] has no numeric timeMs"); continue; }
                long time = t.TryGetInt64(out var ti) ? ti : (long)Math.Round(t.GetDouble());
                if (time < 0) { warnings.Add($"{arr}[{idx - 1}] negative time clamped to 0"); time = 0; }
                var raw = new List<string>();
                if (item.TryGetProperty(prop, out var v))
                {
                    if (v.ValueKind == JsonValueKind.String) raw.Add(v.GetString());
                    else if (v.ValueKind == JsonValueKind.Array)
                        foreach (var s in v.EnumerateArray()) if (s.ValueKind == JsonValueKind.String) raw.Add(s.GetString());
                }
                var vals = Normalize(l, raw);
                if (vals.Count != raw.Count(r => !string.IsNullOrWhiteSpace(r)) && AllowedValues(l) != null)
                    warnings.Add($"{arr}[{idx - 1}]: unknown value(s) dropped ({string.Join(", ", raw)})");
                if (RequiresValue(l) && vals.Count == 0) { warnings.Add($"{arr}[{idx - 1}]: missing/unknown {prop}, event skipped"); continue; }
                doc.Lanes[l].Add(new VenueEvent { TimeMs = time, Values = vals });
            }
        }
        doc.SortAll();
        return doc;
    }

    /// <summary>Strict validation of a JSON text against the v1 spec. Returns a list of violations (empty = valid).</summary>
    public static List<string> Validate(string json)
    {
        var errs = new List<string>();
        JsonDocument jd;
        try { jd = JsonDocument.Parse(json); }
        catch (Exception e) { errs.Add("not valid JSON: " + e.Message); return errs; }
        using (jd)
        {
            var root = jd.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { errs.Add("root is not an object"); return errs; }
            if (!root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || (f.GetString() != FormatId && f.GetString() != LegacyFormatId)) errs.Add("format must be \"backstage-venue\"");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var vi) || vi != 1) errs.Add("version must be 1");
            foreach (var l in AllLanes)
            {
                var (arr, prop) = JsonNames(l);
                if (!root.TryGetProperty(arr, out var a)) continue;
                if (a.ValueKind != JsonValueKind.Array) { errs.Add($"{arr} must be an array"); continue; }
                long prev = long.MinValue; int i = 0;
                foreach (var e in a.EnumerateArray())
                {
                    string at = $"{arr}[{i++}]";
                    if (e.ValueKind != JsonValueKind.Object) { errs.Add($"{at} must be an object"); continue; }
                    if (!e.TryGetProperty("timeMs", out var t) || t.ValueKind != JsonValueKind.Number || !t.TryGetInt64(out var tl)) { errs.Add($"{at}.timeMs must be an integer"); continue; }
                    if (tl < 0) errs.Add($"{at}.timeMs must be >= 0");
                    if (tl < prev) errs.Add($"{at} is not sorted ascending");
                    prev = tl;
                    if (!e.TryGetProperty(prop, out var p)) { errs.Add($"{at}.{prop} missing"); continue; }
                    var allowed = AllowedValues(l);
                    if (l == Lane.Mood)
                    {
                        if (p.ValueKind != JsonValueKind.String || !Moods.Contains(p.GetString())) errs.Add($"{at}.mood invalid");
                        continue;
                    }
                    if (p.ValueKind != JsonValueKind.Array) { errs.Add($"{at}.{prop} must be an array"); continue; }
                    if (RequiresValue(l) && p.GetArrayLength() == 0) errs.Add($"{at}.{prop} must not be empty (the game indexes it)");
                    foreach (var s in p.EnumerateArray())
                    {
                        if (s.ValueKind != JsonValueKind.String) errs.Add($"{at}.{prop} must contain strings");
                        else if (allowed != null && !allowed.Contains(s.GetString())) errs.Add($"{at}.{prop} has unknown value '{s.GetString()}'");
                    }
                }
            }
        }
        return errs;
    }

    // ------------------------------------------------------------------ file IO

    public static string PathIn(string songFolder) => Path.Combine(songFolder, FileName);

    public static VenueDoc Load(string songFolder, List<string> warnings = null)
    {
        var p = PathIn(songFolder);
        if (!File.Exists(p)) p = Path.Combine(songFolder, LegacyFileName);   // written before the rename
        return File.Exists(p) ? FromJson(File.ReadAllText(p, Encoding.UTF8), warnings) : null;
    }

    /// <summary>
    /// Writes backstage_venue.json into the song folder. If a different file already exists it is first copied to
    /// backstage_venue.json.bak-&lt;yyyyMMdd-HHmmss&gt;. Returns the backup path (or null), and nothing is written if
    /// the content is unchanged. No other file in the folder is touched (a temporary file is used for the write and
    /// renamed over the target).
    /// </summary>
    public string Save(string songFolder, DateTime? now = null) => Save(songFolder, out _, now);

    public string Save(string songFolder, out bool written, DateTime? now = null)
    {
        written = false;
        if (!Directory.Exists(songFolder)) throw new DirectoryNotFoundException(songFolder);
        var target = PathIn(songFolder);
        var bytes = new UTF8Encoding(false).GetBytes(ToJson());
        string backup = null;
        if (File.Exists(target))
        {
            var old = File.ReadAllBytes(target);
            if (old.AsSpan().SequenceEqual(bytes)) return null;
            var stamp = (now ?? DateTime.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            backup = target + ".bak-" + stamp;
            for (int n = 2; File.Exists(backup); n++) backup = target + ".bak-" + stamp + "-" + n;
            File.Copy(target, backup);
        }
        var tmp = target + ".tmp-venuebuilder";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, target, overwrite: true);
        written = true;
        return backup;
    }

    // ------------------------------------------------------------------ equality (tests / dirty tracking)

    public bool ContentEquals(VenueDoc o)
    {
        if (o == null) return false;
        foreach (var l in AllLanes)
        {
            var a = Lanes[l].OrderBy(e => e.TimeMs).ToList();
            var b = o.Lanes[l].OrderBy(e => e.TimeMs).ToList();
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].TimeMs != b[i].TimeMs || !Normalize(l, a[i].Values).SequenceEqual(Normalize(l, b[i].Values))) return false;
        }
        return true;
    }
}
