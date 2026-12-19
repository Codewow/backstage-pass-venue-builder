using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Harmony hooks. Only parameterless methods (ChartUpdate) and SendMenuInput (reference/primitive/enum params)
/// are hooked; prefixes take no arguments. All are no-ops unless the builder is active on a custom song.
/// </summary>
internal static class Patches
{
    /// <summary>While true, the game's own venue show playback is paused and the builder's live preview drives it.</summary>
    public static volatile bool SuppressGameShow;
    /// <summary>While true, menu input (pause menu, navigation) is swallowed so typing into the overlay is safe.</summary>
    public static volatile bool BlockMenuInput;

    public static void Apply(Harmony h)
    {
        var suppress = new HarmonyMethod(typeof(Patches), nameof(ShowUpdatePrefix));
        foreach (var tn in new[]
        {
            "RebirthClient.Venues.Common.Lights.VenueLightingController",
            "RebirthClient.Venues.Common.VenueCameraManager",
            "RebirthClient.Venues.Common.MoodToFacial",
            "RebirthClient.Venues.Common.SpecialEffects.SpecialEffectMonitor",
        })
        {
            var t = AccessTools.TypeByName(tn);
            var m = t == null ? null : AccessTools.DeclaredMethod(t, "ChartUpdate", Type.EmptyTypes);
            if (m == null) { Plugin.L.LogWarning($"{tn}.ChartUpdate not found (live preview may fight the game's show)"); continue; }
            try { h.Patch(m, prefix: suppress); }
            catch (Exception e) { Plugin.L.LogWarning($"Hook {tn}.ChartUpdate failed: {e.Message}"); }
        }

        int menu = 0;
        var im = AccessTools.TypeByName("RebirthClient.Common.Input.InputManager");
        if (im != null)
        {
            var types = new[] { im }.Concat(im.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
            foreach (var t in types)
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != "SendMenuInput" && m.Name != "SendMenuPressFromUI") continue;
                    if (m.GetParameters().Any(p => p.ParameterType.IsValueType && !p.ParameterType.IsPrimitive && !p.ParameterType.IsEnum)) continue;
                    try { h.Patch(m, prefix: new HarmonyMethod(typeof(Patches), nameof(MenuInputPrefix))); menu++; }
                    catch (Exception e) { Plugin.L.LogWarning($"Hook {t.Name}.{m.Name} failed: {e.Message}"); }
                }
        }
        if (menu == 0) Plugin.L.LogWarning("InputManager.SendMenuInput not hooked: game menus will still react to keys while the overlay is open");
        else Plugin.L.LogInfo($"Menu input gate on {menu} methods");
    }

    static bool ShowUpdatePrefix() => !SuppressGameShow;

    static bool MenuInputPrefix() => !BlockMenuInput;
}
