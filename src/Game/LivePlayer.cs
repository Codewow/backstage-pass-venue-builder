using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.VenueBuilder.Model;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Plays the document being edited through the venue as the song runs (so edits are visible without saving
/// and restarting). While active, the game's own show playback (lighting / camera / mood / effects ChartUpdate)
/// is suppressed, so the two never fight. When deactivated the game's trackers are reset to the current time.
/// </summary>
internal sealed class LivePlayer
{
    long _lastMs = -1;
    bool _active;

    public bool Active => _active;

    public void SetActive(bool on, VenueRig rig, long nowMs)
    {
        if (on == _active) return;
        _active = on;
        if (on && rig != null) Patches.SuppressGameShow(rig.ShowComponents());
        else Patches.ReleaseGameShow();
        _lastMs = -1;
        if (!on) rig?.ResetGameComponents(nowMs);
    }

    /// <summary>Call every frame.</summary>
    public void Tick(VenueDoc doc, VenueRig rig, long nowMs)
    {
        if (!_active || doc == null || rig == null) return;
        if (_lastMs < 0 || nowMs < _lastMs || nowMs - _lastMs > 1500)
        {
            Resync(doc, rig, nowMs);
            _lastMs = nowMs;
            return;
        }
        if (nowMs == _lastMs) return;
        long from = _lastMs;
        _lastMs = nowMs;

        var l = Crossed(doc[Lane.Lighting], from, nowMs).LastOrDefault();
        if (l != null) rig.PreviewLighting(l.Values, random: true);
        var m = Crossed(doc[Lane.Mood], from, nowMs).LastOrDefault();
        if (m != null && m.Values.Count > 0) rig.PreviewMood(m.Values[0]);
        var c = Crossed(doc[Lane.Camera], from, nowMs).LastOrDefault();
        if (c != null) CameraCut(doc, rig, c);
        foreach (var t in Crossed(doc[Lane.Trigger], from, nowMs))
            if (t.Values.Contains(VenueRig.TriggerSpecialEffect)) rig.PreviewTrigger(t.Values);
    }

    /// <summary>Applies the state in effect at <paramref name="nowMs"/> (after a seek or when starting).</summary>
    public void Resync(VenueDoc doc, VenueRig rig, long nowMs)
    {
        var l = At(doc[Lane.Lighting], nowMs);
        if (l != null) rig.PreviewLighting(l.Values);
        var m = At(doc[Lane.Mood], nowMs);
        if (m != null && m.Values.Count > 0) rig.PreviewMood(m.Values[0]);
        var c = At(doc[Lane.Camera], nowMs);
        if (c != null) CameraCut(doc, rig, c);
    }

    /// <summary>
    /// Mirrors VenueCameraManager.ChartUpdate: a cut with a NON-empty cue list is skipped by the game, an empty one
    /// does a random cut steered by the performer priority/avoidance in effect at that time.
    /// </summary>
    public static void CameraCut(VenueDoc doc, VenueRig rig, VenueEvent cut)
    {
        if (cut.Values.Count > 0) { rig.LastPreview = "camera: cut has cue strings - the game ignores such cuts"; return; }
        var focus = At(doc[Lane.Focus], cut.TimeMs)?.Values;
        var avoid = At(doc[Lane.Avoid], cut.TimeMs)?.Values;
        rig.PreviewCameraCut(focus, avoid);
    }

    static IEnumerable<VenueEvent> Crossed(List<VenueEvent> lane, long fromExcl, long toIncl) =>
        lane.Where(e => e.TimeMs > fromExcl && e.TimeMs <= toIncl);

    public static VenueEvent At(List<VenueEvent> lane, long ms)
    {
        VenueEvent best = null;
        foreach (var e in lane) if (e.TimeMs <= ms && (best == null || e.TimeMs >= best.TimeMs)) best = e;
        return best;
    }
}
