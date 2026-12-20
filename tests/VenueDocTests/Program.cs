using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BackstagePass.VenueBuilder.Model;

int failures = 0, checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok) { failures++; Console.WriteLine("FAIL: " + what); }
}

// ---------- 1. full document round trip
var doc = new VenueDoc();
doc[Lane.Lighting].Add(new VenueEvent(15000, "verse_warm"));
doc[Lane.Lighting].Add(new VenueEvent(0, "intro_cool", "intro_alt"));
doc[Lane.Mood].Add(new VenueEvent(0, "neutral"));              // case-normalised to Neutral
doc[Lane.Mood].Add(new VenueEvent(30000, "Powerful"));
doc[Lane.Camera].Add(new VenueEvent(15000));                     // automatic cut = empty cues
doc[Lane.Camera].Add(new VenueEvent(20000, "directed_guitar"));
doc[Lane.Spotlight].Add(new VenueEvent(30000, "StageRight", "StageFront"));
doc[Lane.Spotlight].Add(new VenueEvent(40000));                  // None
doc[Lane.SingAlong].Add(new VenueEvent(45000, "StageLeft", "StageRight"));
doc[Lane.Focus].Add(new VenueEvent(15000, "Guitarist", "All"));  // All absorbs the rest
doc[Lane.Avoid].Add(new VenueEvent(15000, "Drummer", "drummer"));// de-duplicated
doc[Lane.Trigger].Add(new VenueEvent(60000, "play_special_effect"));

var json = doc.ToJson();
var errs = VenueDoc.Validate(json);
Check(errs.Count == 0, "serialized doc validates: " + string.Join("; ", errs));
var warn = new List<string>();
var back = VenueDoc.FromJson(json, warn);
Check(warn.Count == 0, "no parse warnings: " + string.Join("; ", warn));
Check(back.ContentEquals(doc), "round trip equals original");
Check(back.ToJson() == json, "re-serialization is byte-identical");
Check(back[Lane.Lighting][0].TimeMs == 0 && back[Lane.Lighting][0].Values.SequenceEqual(new[] { "intro_cool", "intro_alt" }), "lighting sorted, multi-cue kept in order");
Check(back[Lane.Mood][0].Values.Single() == "Neutral", "mood canonical casing");
Check(back[Lane.Camera][0].Values.Count == 0, "empty camera cue list kept");
Check(back[Lane.Spotlight][0].Values.SequenceEqual(new[] { "StageFront", "StageRight" }), "locations in flag order");
Check(back[Lane.Spotlight][1].Values.Count == 0, "empty location list = None kept");
Check(back[Lane.Focus][0].Values.SequenceEqual(new[] { "All" }), "All absorbs other performers");
Check(back[Lane.Avoid][0].Values.SequenceEqual(new[] { "Drummer" }), "performers de-duplicated");
Check(json.Contains("\"format\": \"backstage-venue\"") && json.Contains("\"version\": 1"), "header fields");
foreach (var name in new[] { "lighting", "moods", "cameraCuts", "spotlights", "singAlongs", "performerPriorities", "performerAvoidances", "triggers" })
    Check(json.Contains($"\"{name}\":"), "array present: " + name);
Check(json.Contains("\"mood\": \"Powerful\""), "mood is a plain string");

// ---------- 2. spec example parses; unknown fields ignored; missing arrays = empty
var spec = """
{
  "format": "backstage-venue",
  "version": 1,
  "extra": { "ignored": true },
  "lighting":            [ { "timeMs": 0,     "cues": ["p1"], "note": "x" } ],
  "moods":               [ { "timeMs": 0,     "mood": "Neutral" } ],
  "cameraCuts":          [ { "timeMs": 15000, "cues": ["c"] } ],
  "spotlights":          [ { "timeMs": 30000, "locations": ["StageFront"] } ],
  "singAlongs":          [ { "timeMs": 45000, "locations": ["StageLeft", "StageRight"] } ],
  "performerPriorities": [ { "timeMs": 15000, "performers": ["Guitarist"] } ],
  "performerAvoidances": [ { "timeMs": 15000, "performers": ["Drummer"] } ],
  "triggers":            [ { "timeMs": 60000, "cues": ["t"] } ]
}
""";
Check(VenueDoc.Validate(spec).Count == 0, "spec example validates");
var sp = VenueDoc.FromJson(spec);
Check(sp.Count == 8, "spec example: 8 events");
var minimal = VenueDoc.FromJson("{\"format\":\"backstage-venue\",\"version\":1}");
Check(minimal.Count == 0, "missing arrays mean no events");
Check(VenueDoc.Validate(VenueDoc.FromJson(spec).ToJson()).Count == 0, "re-serialized spec validates");

// ---------- 3. validator catches violations; lenient parser recovers
var bad = """{"format":"x","version":2,"moods":[{"timeMs":5,"mood":"Angry"},{"timeMs":1,"mood":"Light"}],"lighting":[{"timeMs":0,"cues":[]}],"spotlights":[{"timeMs":-3,"locations":["Moon"]}]}""";
var be = VenueDoc.Validate(bad);
Check(be.Any(e => e.Contains("format")), "validator: format");
Check(be.Any(e => e.Contains("version")), "validator: version");
Check(be.Any(e => e.Contains("mood invalid")), "validator: unknown mood");
Check(be.Any(e => e.Contains("not sorted")), "validator: unsorted");
Check(be.Any(e => e.Contains("must not be empty")), "validator: empty lighting cues");
Check(be.Any(e => e.Contains(">= 0")), "validator: negative time");
Check(be.Any(e => e.Contains("Moon")), "validator: unknown location");
var bw = new List<string>();
var bd = VenueDoc.FromJson(bad, bw);
Check(bd[Lane.Mood].Count == 1 && bd[Lane.Mood][0].Values[0] == "Light", "lenient: bad mood skipped");
Check(bd[Lane.Lighting].Count == 0, "lenient: empty lighting event skipped");
Check(bd[Lane.Spotlight].Count == 1 && bd[Lane.Spotlight][0].TimeMs == 0 && bd[Lane.Spotlight][0].Values.Count == 0, "lenient: negative clamped, unknown location dropped");
Check(bw.Count >= 4, "lenient: warnings reported");
Check(VenueDoc.Validate(bd.ToJson()).Count == 0, "lenient result serializes to a valid file");

// an in-memory lighting event without cues is never written (the game would index an empty array)
var nolight = new VenueDoc();
nolight[Lane.Lighting].Add(new VenueEvent(100));
Check(VenueDoc.Validate(nolight.ToJson()).Count == 0 && !nolight.ToJson().Contains("\"timeMs\""), "cue-less lighting event dropped on write");

// ---------- 4. save + backup behaviour
var dir = Path.Combine(Path.GetTempPath(), "venuebuilder-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    File.WriteAllText(Path.Combine(dir, "song.ini"), "[song]\nname=x\n");
    File.WriteAllText(Path.Combine(dir, "notes.chart"), "dummy");
    var before = Directory.GetFiles(dir).ToDictionary(f => f, File.ReadAllBytes);

    var t0 = new DateTime(2026, 12, 19, 10, 0, 0);
    var b1 = doc.Save(dir, out bool w1, t0);
    var target = Path.Combine(dir, VenueDoc.FileName);
    Check(w1 && b1 == null && File.Exists(target), "first save writes, no backup");
    Check(VenueDoc.Load(dir).ContentEquals(doc), "load after save equals");
    Check(VenueDoc.Validate(File.ReadAllText(target)).Count == 0, "file on disk validates");

    var b2 = doc.Save(dir, out bool w2, t0.AddMinutes(1));
    Check(!w2 && b2 == null, "unchanged save writes nothing and makes no backup");

    var firstBytes = File.ReadAllBytes(target);
    var doc2 = doc.Clone();
    doc2[Lane.Mood].Add(new VenueEvent(90000, "Heavy"));
    var b3 = doc2.Save(dir, out bool w3, t0.AddMinutes(2));
    Check(w3 && b3 != null && Path.GetFileName(b3) == "backstage_venue.json.bak-20261219-100200", "changed save backs up with timestamp: " + b3);
    Check(b3 != null && File.ReadAllBytes(b3).SequenceEqual(firstBytes), "backup holds previous content");
    Check(VenueDoc.Load(dir).ContentEquals(doc2), "new content saved");

    var doc3 = doc2.Clone();
    doc3[Lane.Mood].RemoveAt(0);
    var b4 = doc3.Save(dir, out _, t0.AddMinutes(2));   // same second as the previous backup
    Check(b4 != null && b4 != b3 && File.Exists(b3) && File.Exists(b4), "backup name collision gets a suffix, old backup kept");

    // nothing else in the folder changed; only our file + backups were added; no temp file left
    foreach (var (f, bytes) in before) Check(File.ReadAllBytes(f).SequenceEqual(bytes), "untouched: " + Path.GetFileName(f));
    var extra = Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => !before.Keys.Select(Path.GetFileName).Contains(n)).OrderBy(n => n).ToList();
    Check(extra.All(n => n == VenueDoc.FileName || n.StartsWith(VenueDoc.FileName + ".bak-")), "only sidecar + backups created: " + string.Join(", ", extra));
    Check(extra.Count == 3, "sidecar + 2 backups");
}
finally { Directory.Delete(dir, true); }

// ---------- 5. undo / redo
var h = new EditHistory();
var cur = new VenueDoc();
h.Record(cur, "add"); cur[Lane.Mood].Add(new VenueEvent(1, "Light"));
h.Record(cur, "add2"); cur[Lane.Mood].Add(new VenueEvent(2, "Heavy"));
cur = h.Undo(cur, out var l1);
Check(l1 == "add2" && cur[Lane.Mood].Count == 1, "undo");
cur = h.Undo(cur, out _);
Check(cur.Count == 0 && !h.CanUndo, "undo to empty");
cur = h.Redo(cur, out _); cur = h.Redo(cur, out _);
Check(cur[Lane.Mood].Count == 2 && !h.CanRedo, "redo twice");
h.Record(cur, "x"); Check(!h.CanRedo, "new edit clears redo");

// ---------- 6. quick fill
var qf = new VenueDoc();
var secs = new List<(long, string)> { (0, "Intro"), (10000, "Verse 1"), (20000, "Chorus 1"), (30000, "Verse 2"), (40000, "Chorus 2"), (40500, "chorus 2b"), (50000, "Guitar Solo"), (60000, "Outro") };
int n = QuickFill.FromSections(qf, secs, new[] { "A", "B", "C" });
Check(n > 0 && VenueDoc.Validate(qf.ToJson()).Count == 0, "auto from sections produces valid file");
var chorusPal = qf[Lane.Lighting].Where(e => e.TimeMs == 20000 || e.TimeMs == 40000).Select(e => e.Values[0]).Distinct().Count();
Check(chorusPal == 1, "same palette for every chorus");
Check(!qf[Lane.Mood].Any(e => e.TimeMs == 40500), "sections closer than min gap merged");
Check(qf[Lane.Mood].First(e => e.TimeMs == 20000).Values[0] == "Powerful", "chorus = Powerful");

var beats = QuickFill.BeatsFromTempoMap(new List<(long, long)> { (0, 500000), (192 * 4, 250000) }, 192, 4000);
Check(beats.Take(6).SequenceEqual(new long[] { 0, 500, 1000, 1500, 2000, 2250 }), "beat map with tempo change: " + string.Join(",", beats.Take(6)));
var cams = new VenueDoc();
cams[Lane.Camera].Add(new VenueEvent(700));
int c = QuickFill.CameraEveryNBeats(cams, beats, 2, 0, 3000);
Check(c == cams[Lane.Camera].Count && cams[Lane.Camera].All(e => e.Values.Count == 0) && !cams[Lane.Camera].Any(e => e.TimeMs == 700), "camera every N beats replaces range with empty cuts");
Check(cams[Lane.Camera].Select(e => e.TimeMs).SequenceEqual(new long[] { 0, 1000, 2000, 2500 }), "every 2 beats: " + string.Join(",", cams[Lane.Camera].Select(e => e.TimeMs)));

// ---------- 7. menu mode: song picker search
var lib = new List<(string Artist, string Title)>
{
    ("The Band", "Song One"), ("another artist", "Big Tune"), ("The Band", "a Ballad"), ("Solo Act", "The Band Song"), ("Zed", "Last"),
};
var all = SongFilter.Apply(lib, "", x => x.Artist, x => x.Title);
Check(all.Count == 5, "empty query keeps everything");
Check(all.Select(x => x.Title).SequenceEqual(new[] { "Big Tune", "The Band Song", "a Ballad", "Song One", "Last" }), "sorted by artist then title, case-insensitive: " + string.Join(",", all.Select(x => x.Title)));
Check(SongFilter.Apply(lib, "  ", x => x.Artist, x => x.Title).Count == 5, "whitespace query = empty");
var band = SongFilter.Apply(lib, "the BAND", x => x.Artist, x => x.Title);
Check(band.Count == 3, "words match artist or title, case-insensitive: " + band.Count);
Check(SongFilter.Apply(lib, "band ballad", x => x.Artist, x => x.Title).Single().Title == "a Ballad", "all words must match (artist word + title word)");
Check(SongFilter.Apply(lib, "nothing here", x => x.Artist, x => x.Title).Count == 0, "no match");
Check(SongFilter.Matches("tune", null, "Big Tune") && !SongFilter.Matches("x", null, null), "null artist/title tolerated");

// ---------- 8. menu mode: song length fallback
Check(SongLength.Resolve(200000, 190000, 150000, 120000) == (200000, "game"), "game length wins");
Check(SongLength.Resolve(0, 190000, 150000, 120000) == (190000, "audio"), "audio when no game length");
Check(SongLength.Resolve(0, 0, 150000, 120000) == (150000 + SongLength.ChartTailMs, "chart"), "chart last event + tail when audio unknown");
Check(SongLength.Resolve(0, 0, 0, 120000) == (120000, "song.ini"), "song.ini when chart unreadable");
Check(SongLength.Resolve(0, 0, 0, 0) == (SongLength.DefaultMs, "default"), "default when nothing is known");
Check(SongLength.Describe("default").Contains("3:00"), "default is reported to the user");

// ---------- 9. menu mode: venue marks
var midi = new byte[] { 0x4D, 0x54, 0x72, 0x6B, 0, 0, 0, 13, 0x00, 0xFF, 0x03, 0x05, (byte)'V', (byte)'E', (byte)'N', (byte)'U', (byte)'E', 0x00 };
Check(VenueMarks.MidiHasVenueTrack(midi), "MIDI VENUE track name found");
var midiNo = new byte[] { 0x00, 0xFF, 0x03, 0x06, (byte)'E', (byte)'V', (byte)'E', (byte)'N', (byte)'T', (byte)'S', 0xFF, 0x01, 0x05, (byte)'V', (byte)'E', (byte)'N', (byte)'U', (byte)'E' };
Check(!VenueMarks.MidiHasVenueTrack(midiNo) && !VenueMarks.MidiHasVenueTrack(null), "VENUE as plain text (not a track name) is not a venue track");
Check(VenueMarks.ChartHasLighting("[Events]\n{\n  768 = E \"lighting (verse)\"\n}"), ".chart lighting event found");
Check(VenueMarks.ChartHasLighting("  768 = E \"[lighting (chorus)]\""), ".chart bracketed lighting event found");
Check(!VenueMarks.ChartHasLighting("  768 = E \"section Lighting Solo\""), "a section named lighting is not a venue cue");

Console.WriteLine($"{checks - failures}/{checks} checks passed");
return failures == 0 ? 0 : 1;
