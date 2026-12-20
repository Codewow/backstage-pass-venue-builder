using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace BackstagePass.VenueBuilder;

[BepInDependency("local.backstagepass.modmanager", BepInDependency.DependencyFlags.SoftDependency)]
[BepInPlugin(Guid, "Backstage Pass Venue Builder", "0.3.1")]
[BepInDependency("local.backstagepass")]
public class Plugin : BasePlugin
{
    public const string Guid = "local.backstagepass.venuebuilder";
    internal static ManualLogSource L;

    internal static ConfigEntry<string> Hotkey;
    internal static ConfigEntry<bool> PauseOnOpen;
    internal static ConfigEntry<bool> BlockGameMouse;
    internal static ConfigEntry<bool> KeepAnimatingWhilePaused;
    internal static ConfigEntry<bool> LivePreview;
    internal static ConfigEntry<bool> LivePreviewWhenHidden;
    internal static ConfigEntry<float> UiScale;
    internal static ConfigEntry<int> PanelHeight;

    public override void Load()
    {
        L = Log;
        var enabled = Config.Bind("General", "Enabled", true, "Set to false to disable the venue builder.").Value;
        Hotkey = Config.Bind("General", "Hotkey", "F9", "Key (UnityEngine.InputSystem.Key name) that toggles the builder overlay: during a custom song (song mode) or in the menus (menu mode, with a song picker).");
        PauseOnOpen = Config.Bind("General", "PauseOnOpen", true, "Pause the song while the overlay is open.");
        BlockGameMouse = Config.Bind("General", "BlockGameMouse", true,
            "Menu mode: disable the game's UI EventSystem (mouse clicks on the menus) while the overlay is open.");
        KeepAnimatingWhilePaused = Config.Bind("General", "KeepAnimatingWhilePaused", true,
            "While the builder has the song paused, keep Time.timeScale at 1 so light gradients and camera moves stay visible.");
        LivePreview = Config.Bind("Preview", "LivePreview", true,
            "Play the show being edited through the venue as the song runs (replaces the game's own show playback while active).");
        LivePreviewWhenHidden = Config.Bind("Preview", "LivePreviewWhenHidden", true,
            "Keep the live preview running after closing the overlay (until the song ends).");
        UiScale = Config.Bind("UI", "Scale", 0f, "Overlay scale. 0 = automatic (screen height / 1080).");
        PanelHeight = Config.Bind("UI", "PanelHeight", 390, "Overlay panel height in (unscaled) pixels.");
        if (!enabled) { L.LogInfo("Disabled in config."); return; }

        try
        {
            Game.Patches.Apply(new Harmony(Guid));
            ClassInjector.RegisterTypeInIl2Cpp<UI.Overlay>();
            var go = new GameObject("BackstagePass.VenueBuilder");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<UI.Overlay>();
            L.LogInfo($"Venue builder ready. Press {Hotkey.Value} during a custom song or in the menus.");
        }
        catch (Exception e) { L.LogError("Venue builder failed to start: " + e); }
            HubRegistration.TryRegister(Log);
    }
}
