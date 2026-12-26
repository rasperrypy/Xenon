using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Xenon.Core.Mods;
using Xenon.Core.Packages;

namespace Xenon.Loader;

[BepInPlugin(PluginGuid, "Xenon", PluginVersion)]
[BepInProcess("NuclearOption.exe")]
public sealed class XenonPlugin : BaseUnityPlugin
{
    public const string PluginGuid = "com.xenon.loader";
    public const string PluginVersion = "1.0.0";

    internal static XenonPlugin? Active { get; private set; }

    internal new ManualLogSource Logger => base.Logger;
    internal ModStore Store { get; private set; } = null!;
    internal XenModResolution Resolution { get; private set; } = new();
    internal XenonApplier Applier { get; private set; } = null!;
    internal List<string> LoaderProblems { get; } = new();
    internal string GameVersion { get; private set; } = "0.35";
    internal string GameRoot { get; private set; } = string.Empty;
    internal KeyCode ToggleKey { get; private set; } = KeyCode.F8;
    internal bool ShowOnStart { get; private set; }
    internal Exception? StartupError { get; private set; }

    private Harmony? _harmony;

    private void Awake()
    {
        Active = this;
        try
        {
            GameVersion = Application.version;
        }
        catch
        {
            GameVersion = "0.35";
        }
        try { GameRoot = Paths.GameRootPath; }
        catch { GameRoot = Path.GetDirectoryName(Application.dataPath) ?? AppDomain.CurrentDomain.BaseDirectory; }

        try
        {
            ShowOnStart = Config.Bind("Menu", "ShowOnStart", false, "Show the Xenon menu when the game starts. F8 toggles it.").Value;
            ToggleKey = Config.Bind("Menu", "ToggleKey", KeyCode.F8, "Key that opens and closes the Xenon menu.").Value;
        }
        catch (Exception ex)
        {
            Logger.LogWarning("[Xenon] Config could not be read; using defaults. " + ex.Message);
        }

        Logger.LogInfo($"[Xenon] Loader {PluginVersion} starting. Game version '{GameVersion}', folder '{GameRoot}'.");

        try
        {
            InitializeMods();
        }
        catch (Exception ex)
        {
            StartupError = ex;
            Resolution = new XenModResolution();
            Applier = new XenonApplier(Logger, new List<XenResolvedMod>());
            LoaderProblems.Add("Mod loading failed: " + ex.Message);
            Logger.LogError("[Xenon] Mod loading failed. The game keeps running without Xenon mods. " + ex);
        }

        try
        {
            _harmony = new Harmony(PluginGuid);
            XenonPatches.Install(_harmony, this, Applier, LoaderProblems);
            foreach (var problem in LoaderProblems) Logger.LogWarning("[Xenon] " + problem);
        }
        catch (Exception ex)
        {
            LoaderProblems.Add("Patching failed: " + ex.Message);
            Logger.LogError("[Xenon] Patching failed. Some features are unavailable. " + ex);
        }

        try
        {
            gameObject.AddComponent<XenonMenu>();
        }
        catch (Exception ex)
        {
            LoaderProblems.Add("Menu could not be created: " + ex.Message);
            Logger.LogError("[Xenon] Menu could not be created. " + ex);
        }
    }

    private void InitializeMods()
    {
        Store = new ModStore(GameRoot, XenCompatibility.SeriesOf(GameVersion));
        Store.EnsureModsDirectory();
        var candidates = Store.BuildCandidates();
        Resolution = XenModResolver.Resolve(candidates, GameVersion);
        Applier = new XenonApplier(Logger, Resolution.Enabled);

        Logger.LogInfo($"[Xenon] Mods folder: {Store.ModsDirectory}");
        Logger.LogInfo($"[Xenon] Enabled mods: {Resolution.Enabled.Count} | disabled: {Resolution.Disabled.Count} | failed: {Resolution.Failed.Count}");
        foreach (var mod in Resolution.Enabled)
        {
            Logger.LogInfo($"[Xenon]   + {mod.Id} {mod.Version} ({mod.Candidate.FileName})");
            foreach (var warning in mod.Warnings) Logger.LogWarning($"[Xenon]   ! {mod.Id}: {warning}");
        }
        foreach (var failed in Resolution.Failed)
            Logger.LogError($"[Xenon]   x {failed.FileName}: {failed.Reason}");
        Logger.LogInfo($"[Xenon] Multiplayer signature: {Resolution.Signature} (overrides: {Resolution.ValueOverrideCount}, new entries: {Resolution.NewEntryCount})");
        if (Resolution.Enabled.Count == 0)
            Logger.LogInfo("[Xenon] No enabled .xen mods. Vanilla version string is unchanged. Use the Xenon menu (F8) to enable mods.");
    }

    internal void RefreshResolution()
    {
        try
        {
            var previous = Resolution;
            var info = Store.List();
            // The running game has already applied the startup set. This refresh only updates the menu's summary text.
            Active = this;
            if (info.Count == 0 && previous.Enabled.Count == 0) return;
        }
        catch { /* menu only */ }
    }
}
