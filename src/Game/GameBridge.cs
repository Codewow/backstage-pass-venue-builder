using System;
using UnityEngine;
using GameplayManager = RebirthClient.Gameplay.GameplayManager;
using Micro = RebirthCommon.Parsing.Microseconds;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Read-only-ish access to the running gameplay session (main thread only).
///   song id      GameplayManager.Song.Id
///   playhead     GameplayManager.SongTime (chart/audio time, µs)
///   length       GameplayManager._songPlayer.SongLength (falls back to the loader's audio length)
///   pause        GameplayManager.PausePlayback / ResumePlayback (the game's own pause path, minus the pause menu)
///   seek         GameplayManager.SetPosition(Microseconds)
/// </summary>
internal static class GameBridge
{
    static GameplayManager _gm;
    static float _nextFind;

    public static GameplayManager Gm
    {
        get
        {
            try { if (_gm != null && _gm) return _gm; }
            catch { }
            _gm = null;
            if (Time.unscaledTime < _nextFind) return null;
            _nextFind = Time.unscaledTime + 1f;
            try
            {
                var all = UnityEngine.Object.FindObjectsOfType<GameplayManager>();
                if (all != null && all.Length > 0) _gm = all[0];
            }
            catch (Exception e) { Plugin.L.LogWarning("Find GameplayManager: " + e.Message); }
            return _gm;
        }
    }

    public static string SongId
    {
        get
        {
            var gm = Gm;
            if (gm == null) return null;
            try { return gm.Song?.Id; } catch { return null; }
        }
    }

    public static bool CustomSongActive => SongId is string id && id.StartsWith("cs_", StringComparison.Ordinal);

    public static long TimeMs
    {
        get
        {
            var gm = Gm;
            if (gm == null) return 0;
            try { return Math.Max(0, gm.SongTime.Value / 1000); } catch { return 0; }
        }
    }

    /// <summary>Song length in ms from the game's song player, or 0 if unknown.</summary>
    public static long LengthMs
    {
        get
        {
            var gm = Gm;
            if (gm == null) return 0;
            try { var sp = gm._songPlayer; return sp == null ? 0 : sp.SongLength.Value / 1000; } catch { return 0; }
        }
    }

    public static bool Paused
    {
        get { var gm = Gm; try { return gm != null && gm.Paused; } catch { return false; } }
    }

    /// <summary>Pauses via the game's own path. Optionally keeps Time.timeScale at 1 so lights/cameras keep animating.</summary>
    public static bool Pause(bool keepAnimating)
    {
        var gm = Gm;
        if (gm == null) return false;
        try
        {
            if (!gm.Paused) gm.PausePlayback();
            if (keepAnimating) Time.timeScale = 1f;
            return gm.Paused;
        }
        catch (Exception e) { Plugin.L.LogWarning("Pause: " + e.Message); return false; }
    }

    public static void Resume()
    {
        var gm = Gm;
        if (gm == null) return;
        try { if (gm.Paused) gm.ResumePlayback(); }
        catch (Exception e) { Plugin.L.LogWarning("Resume: " + e.Message); }
    }

    public static void Seek(long ms)
    {
        var gm = Gm;
        if (gm == null) return;
        try
        {
            long len = LengthMs;
            if (len > 0) ms = Math.Min(ms, len - 1);
            gm.SetPosition(new Micro(Math.Max(0, ms) * 1000));
        }
        catch (Exception e) { Plugin.L.LogWarning("Seek: " + e.Message); }
    }
}
