using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using BackstagePass.Library;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Maps a game song id ("cs_...") to the Clone Hero song folder. Preferred path: the loader's own registry
/// (BackstagePass.Game.CustomSongs.Get, internal, called by reflection). Fallback: scan the loader's
/// configured songs folder with its public SongLibrary (same id scheme: "cs_" + FNV-1a-64 of the lowercased
/// relative folder path).
/// </summary>
internal static class SongLocator
{
    static MethodInfo _get;
    static bool _resolved;
    static Task<Dictionary<string, CustomSong>> _fallback;

    public static CustomSong Find(string id)
    {
        if (id == null || !id.StartsWith("cs_", StringComparison.Ordinal)) return null;
        if (!_resolved)
        {
            _resolved = true;
            try
            {
                var t = AccessTools.TypeByName("BackstagePass.Game.CustomSongs");
                _get = t == null ? null : AccessTools.Method(t, "Get", new[] { typeof(string) });
                if (_get == null) Plugin.L.LogWarning("Loader registry (CustomSongs.Get) not found; falling back to scanning the songs folder");
            }
            catch (Exception e) { Plugin.L.LogWarning("Loader registry lookup failed: " + e.Message); }
        }
        if (_get != null)
        {
            try { if (_get.Invoke(null, new object[] { id }) is CustomSong s) return s; }
            catch (Exception e) { Plugin.L.LogWarning("CustomSongs.Get failed: " + e.Message); _get = null; }
        }
        return FromFallback(id);
    }

    /// <summary>True while the fallback scan is still running (Find returns null meanwhile).</summary>
    public static bool Scanning => _fallback != null && !_fallback.IsCompleted;

    static CustomSong FromFallback(string id)
    {
        _fallback ??= Task.Run(() =>
        {
            var root = LoaderSongsFolder();
            Plugin.L.LogInfo($"Scanning {root} to locate custom song folders");
            var list = SongLibrary.Scan(root, msg => { });
            var d = new Dictionary<string, CustomSong>();
            foreach (var s in list) d[s.Id] = s;
            return d;
        });
        if (!_fallback.IsCompleted) return null;
        try { return _fallback.Result.TryGetValue(id, out var s) ? s : null; }
        catch { return null; }
    }

    /// <summary>The SongsFolder setting from the loader's BepInEx config (same default as the loader).</summary>
    public static string LoaderSongsFolder()
    {
        var def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Clone Hero", "Songs");
        try
        {
            var cfg = Path.Combine(BepInEx.Paths.ConfigPath, "local.backstagepass.cfg");
            if (!File.Exists(cfg)) cfg = Path.Combine(BepInEx.Paths.ConfigPath, "local.backstagepass.cfg");
            if (!File.Exists(cfg)) return def;
            foreach (var raw in File.ReadLines(cfg))
            {
                var line = raw.Trim();
                if (!line.StartsWith("SongsFolder", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = line.IndexOf('=');
                if (eq > 0) { var v = line.Substring(eq + 1).Trim(); if (v.Length > 0) return v; }
            }
        }
        catch { }
        return def;
    }
}
