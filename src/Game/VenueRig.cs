using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using LightingController = RebirthClient.Venues.Common.Lights.VenueLightingController;
using CameraManager = RebirthClient.Venues.Common.VenueCameraManager;
using VenueCamera = RebirthClient.Venues.Common.VenueCamera;
using MoodToFacial = RebirthClient.Venues.Common.MoodToFacial;
using EffectMonitor = RebirthClient.Venues.Common.SpecialEffects.SpecialEffectMonitor;
using VenueComponent = RebirthClient.Venues.Common.VenueComponent;
using Mood = RebirthCommon.Parsing.Mood;
using Micro = RebirthCommon.Parsing.Microseconds;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Live handles to the venue's show components, discovered from the loaded scene, plus preview helpers that
/// drive them directly. Everything here runs on the main thread.
/// </summary>
internal sealed class VenueRig
{
    public string VenueName = "?";
    public readonly List<LightingController> Lighting = new();
    public CameraManager CameraManager;
    public readonly List<(VenueCamera Cam, string Type, string Name)> Cameras = new();
    public readonly List<MoodToFacial> Moods = new();
    public readonly List<EffectMonitor> Effects = new();
    public readonly List<string> Palettes = new();
    public readonly List<string> EffectNames = new();
    public string LastPreview = "";
    public float DiscoveredAt;
    readonly System.Random _rng = new();

    public bool HasVenue => Lighting.Count > 0 || Cameras.Count > 0;

    /// <summary>True when the discovered objects were destroyed (scene reload) or nothing was found yet.</summary>
    public bool Stale
    {
        get
        {
            try
            {
                if (!HasVenue) return Time.unscaledTime - DiscoveredAt > 5f;   // venue may still be loading
                if (Lighting.Count > 0 && !Lighting[0]) return true;
                if (Cameras.Count > 0 && !Cameras[0].Cam) return true;
                return false;
            }
            catch { return true; }
        }
    }

    public static VenueRig Discover()
    {
        var r = new VenueRig { DiscoveredAt = Time.unscaledTime };
        try
        {
            foreach (var c in UnityEngine.Object.FindObjectsOfType<LightingController>()) r.Lighting.Add(c);
            if (r.Lighting.Count > 0) r.VenueName = r.Lighting[0].gameObject.scene.name;
            var pals = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var c in r.Lighting)
            {
                try { foreach (var kv in c._colorPalettes) if (kv.Key != null) pals.Add(kv.Key); }
                catch (Exception e) { Plugin.L.LogWarning("palettes: " + e.Message); }
            }
            r.Palettes.AddRange(pals);
        }
        catch (Exception e) { Plugin.L.LogWarning("Discover lighting: " + e.Message); }

        try
        {
            var mgrs = UnityEngine.Object.FindObjectsOfType<CameraManager>();
            if (mgrs != null && mgrs.Length > 0) r.CameraManager = mgrs[0];
            foreach (var c in UnityEngine.Object.FindObjectsOfType<VenueCamera>(true))
                r.Cameras.Add((c, c.CameraType.ToString(), c.gameObject.name));
            r.Cameras.Sort((a, b) => string.CompareOrdinal(a.Type + a.Name, b.Type + b.Name));
            if (r.VenueName == "?" && r.Cameras.Count > 0) r.VenueName = r.Cameras[0].Cam.gameObject.scene.name;
        }
        catch (Exception e) { Plugin.L.LogWarning("Discover cameras: " + e.Message); }

        try { foreach (var m in UnityEngine.Object.FindObjectsOfType<MoodToFacial>()) r.Moods.Add(m); }
        catch (Exception e) { Plugin.L.LogWarning("Discover moods: " + e.Message); }

        try
        {
            foreach (var fx in UnityEngine.Object.FindObjectsOfType<EffectMonitor>())
            {
                r.Effects.Add(fx);
                try { r.EffectNames.Add($"{fx.GetIl2CppType().Name}:{fx.gameObject.name}"); } catch { }
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("Discover effects: " + e.Message); }

        Plugin.L.LogInfo($"Venue '{r.VenueName}': {r.Lighting.Count} lighting controllers, {r.Palettes.Count} palettes, {r.Cameras.Count} cameras, {r.Moods.Count} mood/face components, {r.Effects.Count} special effects");
        return r;
    }

    /// <summary>Native pointers of the components whose ChartUpdate the live preview replaces.</summary>
    public IEnumerable<IntPtr> ShowComponents()
    {
        foreach (var c in Lighting) yield return c.Pointer;
        if (CameraManager != null) yield return CameraManager.Pointer;
        foreach (var m in Moods) yield return m.Pointer;
        foreach (var fx in Effects) yield return fx.Pointer;
    }

    // ------------------------------------------------------------------ previews

    /// <summary>
    /// Mirrors VenueLightingController.ChartUpdate: one of the event's cue strings is chosen and looked up as a palette
    /// name (exact, case-sensitive) in _colorPalettes, then AnimateGradient(palette). Unknown names do nothing.
    /// </summary>
    public bool PreviewLighting(IList<string> cues, bool random = false)
    {
        if (cues == null || cues.Count == 0) { LastPreview = "lighting: (no cue)"; return false; }
        var cue = random ? cues[_rng.Next(cues.Count)] : cues[0];
        bool any = false;
        foreach (var c in Lighting)
        {
            try
            {
                if (!c) continue;
                if (!c._colorPalettes.ContainsKey(cue)) continue;
                c.UpdateColorPalette(cue);
                any = true;
            }
            catch (Exception e) { Plugin.L.LogWarning("UpdateColorPalette: " + e.Message); }
        }
        LastPreview = any ? $"lighting: {cue}" : $"lighting: '{cue}' is not a palette of this venue";
        return any;
    }

    public bool PreviewMood(string mood)
    {
        int idx = Array.IndexOf(Model.VenueDoc.Moods, mood);
        if (idx < 0) return false;
        int n = 0;
        foreach (var m in Moods)
        {
            try { if (m) { m.SetCurrentMood((Mood)idx); n++; } }
            catch (Exception e) { Plugin.L.LogWarning("SetCurrentMood: " + e.Message); }
        }
        LastPreview = $"mood: {mood} ({n} performers)";
        return n > 0;
    }

    static readonly string[] PerformerTypes = { "Guitarist", "Bassist", "Drummer", "Vocalist" };

    /// <summary>
    /// Approximates VenueCameraManager.ActivateRandomCamera: picks a camera whose type is one of the prioritised
    /// performers (any type when none), avoiding the avoided performers' types.
    /// </summary>
    public bool PreviewCameraCut(IList<string> focus, IList<string> avoid)
    {
        bool all(IList<string> l) => l != null && l.Contains("All");
        var avoidSet = new HashSet<string>(all(avoid) ? PerformerTypes : (IEnumerable<string>)(avoid ?? Array.Empty<string>()));
        IEnumerable<(VenueCamera Cam, string Type, string Name)> pool = Cameras;
        if (focus != null && focus.Count > 0 && !all(focus))
        {
            var want = focus.Where(PerformerTypes.Contains).ToHashSet();
            var p = Cameras.Where(c => want.Contains(c.Type)).ToList();
            if (p.Count > 0) pool = p;
        }
        else if (all(focus)) pool = Cameras.Where(c => PerformerTypes.Contains(c.Type) || c.Type == "Band");
        var cands = pool.Where(c => !avoidSet.Contains(c.Type)).ToList();
        if (cands.Count == 0) cands = pool.ToList();
        if (cands.Count == 0) { LastPreview = "camera: no venue cameras found"; return false; }
        var cur = SafeCurrentCamera();
        if (cands.Count > 1) cands.RemoveAll(c => c.Cam == cur);
        var pick = cands[_rng.Next(cands.Count)];
        return ActivateCamera(pick.Cam, $"{pick.Type}:{pick.Name}");
    }

    VenueCamera SafeCurrentCamera()
    {
        try { return CameraManager != null ? CameraManager._currentlyActiveCamera : null; } catch { return null; }
    }

    /// <summary>Same order as VenueCameraManager.ActivateCamera: set current, Activate() the new one, Deactivate() the old.</summary>
    public bool ActivateCamera(VenueCamera cam, string label)
    {
        try
        {
            if (cam == null || !cam) return false;
            var old = SafeCurrentCamera();
            if (CameraManager != null) CameraManager._currentlyActiveCamera = cam;
            cam.Activate();   // returns a UniTask; fire-and-forget like the game's own async path
            if (old != null && old && old.Pointer != cam.Pointer) old.Deactivate();
            LastPreview = "camera: " + label;
            return true;
        }
        catch (Exception e) { Plugin.L.LogWarning("Activate camera: " + e.Message); return false; }
    }

    /// <summary>
    /// Venue triggers: SpecialEffectMonitor (Laser, SmokeMachine) only reacts to the id "play_special_effect"
    /// (and in-game only when band health is high enough). Preview fires them regardless of health.
    /// </summary>
    public bool PreviewTrigger(IList<string> cues)
    {
        if (cues == null || !cues.Contains(TriggerSpecialEffect)) { LastPreview = "trigger: no preview for these ids (only 'play_special_effect' is used by the game)"; return false; }
        int n = 0;
        foreach (var fx in Effects)
        {
            try { if (fx) { fx.TriggerSpecialEffect(); n++; } }
            catch (Exception e) { Plugin.L.LogWarning("TriggerSpecialEffect: " + e.Message); }
        }
        LastPreview = $"trigger: special effects fired ({n})";
        return n > 0;
    }

    public const string TriggerSpecialEffect = "play_special_effect";

    /// <summary>Lets the game's own venue components resynchronise their event trackers at <paramref name="ms"/>.</summary>
    public void ResetGameComponents(long ms)
    {
        var t = new Micro(ms * 1000);
        void Reset(VenueComponent c)
        {
            try { if (c && c.ChartInitialized) c.ChartResetToTime(t); }
            catch (Exception e) { Plugin.L.LogWarning("ChartResetToTime: " + e.Message); }
        }
        foreach (var c in Lighting) Reset(c);
        if (CameraManager != null) Reset(CameraManager);
        foreach (var m in Moods) Reset(m);
        // SpecialEffectMonitor has no reset; skip its index past `ms` so it doesn't fire a backlog at once.
        foreach (var fx in Effects)
        {
            try
            {
                if (!fx) continue;
                var times = fx._specialEffectsTriggerTimes;
                int i = 0;
                if (times != null) while (i < times.Count && times[i] <= ms * 1000) i++;
                fx._nextEffectToFireIndex = i;
            }
            catch (Exception e) { Plugin.L.LogWarning("effect reset: " + e.Message); }
        }
    }
}
