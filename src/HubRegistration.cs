using System;
using HarmonyLib;

namespace BackstagePass.VenueBuilder;

/// <summary>Adds this tool to the mod manager's "Backstage" menu when the manager is installed (no hard dependency).</summary>
static class HubRegistration
{
    public static void TryRegister(BepInEx.Logging.ManualLogSource log)
    {
        try
        {
            var hub = Type.GetType("BackstagePass.ModManager.ModHub, BackstagePass.ModManager", false);
            if (hub == null) return;   // mod manager not installed: the hotkey still works
            var register = hub.GetMethod("Register", new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>), typeof(Func<string>),
            });
            register?.Invoke(null, new object[]
            {
                "local.backstagepass.venuebuilder", "Venue Builder", "Build the light show, camera cuts and effects for the song you are playing.",
                (Action)(() => BackstagePass.VenueBuilder.UI.Overlay.OpenFromHub()),
                (Func<bool>)(() => BackstagePass.VenueBuilder.Game.GameBridge.SongId?.StartsWith("cs_", StringComparison.Ordinal) == true),
                (Func<string>)(() => "start a custom song first"),
            });
            log.LogInfo("Added to the Backstage menu");
        }
        catch (Exception e) { log.LogWarning("Backstage menu registration failed (hotkey still works): " + e.Message); }
    }
}
