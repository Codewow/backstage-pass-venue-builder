using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.VenueBuilder.Model;

/// <summary>Generators for the quick-fill helpers. Pure functions over the model.</summary>
public static class QuickFill
{
    /// <summary>Section "kind" from a Clone Hero / Rock Band section name ("Chorus 2", "verse_1a", "Guitar Solo"...).</summary>
    public static string Kind(string name)
    {
        var n = (name ?? "").ToLowerInvariant().Replace('_', ' ');
        string[] kinds = { "intro", "pre chorus", "prechorus", "chorus", "verse", "bridge", "solo", "breakdown", "outro", "ending", "interlude", "build", "riff", "hook", "drop", "refrain" };
        foreach (var k in kinds) if (n.Contains(k)) return k == "prechorus" ? "pre chorus" : k == "ending" ? "outro" : k == "refrain" ? "chorus" : k;
        return n.Trim().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ' ').Trim();
    }

    public static string MoodFor(string kind) => kind switch
    {
        "intro" => "Light",
        "verse" => "Neutral",
        "pre chorus" or "build" => "Serious",
        "chorus" or "hook" or "drop" => "Powerful",
        "solo" or "riff" => "Excited",
        "bridge" or "interlude" => "Serious",
        "breakdown" => "Heavy",
        "outro" => "Light",
        _ => "Neutral",
    };

    /// <summary>
    /// One mood + one lighting change per section. Sections of the same kind (all choruses...) share a palette;
    /// palettes are assigned round-robin in order of first appearance. Existing Mood and Lighting events in
    /// [first section, end] are replaced. Events closer than <paramref name="minGapMs"/> to the previous one are merged.
    /// </summary>
    public static int FromSections(VenueDoc doc, IReadOnlyList<(long TimeMs, string Name)> sections, IReadOnlyList<string> palettes,
        bool doMoods = true, bool doLighting = true, long minGapMs = 1500)
    {
        if (sections == null || sections.Count == 0) return 0;
        var secs = sections.OrderBy(s => s.TimeMs).ToList();
        long start = secs[0].TimeMs;
        if (doMoods) doc[Lane.Mood].RemoveAll(e => e.TimeMs >= start);
        bool lights = doLighting && palettes != null && palettes.Count > 0;
        if (lights) doc[Lane.Lighting].RemoveAll(e => e.TimeMs >= start);

        var paletteForKind = new Dictionary<string, string>();
        int next = 0, added = 0;
        long last = long.MinValue;
        string lastMood = null, lastPal = null;
        foreach (var (t, name) in secs)
        {
            if (last != long.MinValue && t - last < minGapMs) continue;
            last = t;
            var kind = Kind(name);
            if (doMoods)
            {
                var mood = MoodFor(kind);
                if (mood != lastMood) { doc[Lane.Mood].Add(new VenueEvent(t, mood)); added++; lastMood = mood; }
            }
            if (lights)
            {
                if (!paletteForKind.TryGetValue(kind, out var pal)) paletteForKind[kind] = pal = palettes[next++ % palettes.Count];
                if (pal != lastPal) { doc[Lane.Lighting].Add(new VenueEvent(t, pal)); added++; lastPal = pal; }
            }
        }
        doc.SortAll();
        return added;
    }

    /// <summary>
    /// Automatic camera cuts (empty cue list) every <paramref name="everyBeats"/> beats in [startMs, endMs).
    /// Existing camera cuts in that range are replaced.
    /// </summary>
    public static int CameraEveryNBeats(VenueDoc doc, IReadOnlyList<long> beatTimesMs, int everyBeats, long startMs, long endMs)
    {
        if (beatTimesMs == null || beatTimesMs.Count == 0 || everyBeats <= 0 || endMs <= startMs) return 0;
        doc[Lane.Camera].RemoveAll(e => e.TimeMs >= startMs && e.TimeMs < endMs);
        int first = 0;
        while (first < beatTimesMs.Count && beatTimesMs[first] < startMs) first++;
        int added = 0;
        for (int i = first; i < beatTimesMs.Count && beatTimesMs[i] < endMs; i += everyBeats)
        {
            doc[Lane.Camera].Add(new VenueEvent(beatTimesMs[i]));
            added++;
        }
        doc.SortAll();
        return added;
    }

    /// <summary>Quarter-note beat times from a tempo map (tick, µs per quarter) at the given resolution.</summary>
    public static List<long> BeatsFromTempoMap(IReadOnlyList<(long Tick, long UsPerQuarter)> tempos, long resolution, long endMs)
    {
        var beats = new List<long>();
        if (resolution <= 0) return beats;
        var tm = tempos != null && tempos.Count > 0 ? tempos.OrderBy(t => t.Tick).ToList() : new List<(long Tick, long UsPerQuarter)> { (0, 500000) };
        if (tm[0].Tick != 0) tm.Insert(0, (0, tm[0].UsPerQuarter));
        var segUs = new double[tm.Count];
        for (int i = 1; i < tm.Count; i++) segUs[i] = segUs[i - 1] + (double)(tm[i].Tick - tm[i - 1].Tick) * tm[i - 1].UsPerQuarter / resolution;
        int ti = 0;
        for (long tick = 0; beats.Count < 100000; tick += resolution)
        {
            while (ti + 1 < tm.Count && tm[ti + 1].Tick <= tick) ti++;
            double us = segUs[ti] + (double)(tick - tm[ti].Tick) * tm[ti].UsPerQuarter / resolution;
            long ms = (long)Math.Round(us / 1000.0);
            if (ms >= endMs) break;
            beats.Add(ms);
        }
        return beats;
    }

    /// <summary>Evenly spaced fallback beats (no chart available).</summary>
    public static List<long> FixedBeats(double bpm, long endMs)
    {
        var l = new List<long>();
        if (bpm <= 0) bpm = 120;
        for (double t = 0; t < endMs; t += 60000.0 / bpm) l.Add((long)Math.Round(t));
        return l;
    }
}
