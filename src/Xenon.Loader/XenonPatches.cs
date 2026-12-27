using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Loader;

/// <summary>
/// Harmony patches are installed by name with reflection, so the loader still compiles and starts if a game class
/// changes. A patch that cannot be installed is logged; it never stops the game.
/// </summary>
internal static class XenonPatches
{
    public static void Install(Harmony harmony, XenonPlugin plugin, XenonApplier applier, List<string> problems)
    {
        PatchEncyclopedia(harmony, plugin, applier, problems);
        PatchPrefabRegistration(harmony, plugin, problems);
        PatchMapLoader(harmony, plugin, applier, problems);
        PatchLevelInfo(harmony, plugin, applier, problems);
        PatchAirbase(harmony, plugin, applier, problems);
        PatchApplicationVersion(harmony, plugin, problems);
    }

    private static void PatchEncyclopedia(Harmony harmony, XenonPlugin plugin, XenonApplier applier, List<string> problems)
    {
        var type = XenonReflection.Type("Encyclopedia");
        if (type == null) { problems.Add("Encyclopedia type was not found; value overrides and new units are disabled."); plugin.Logger.LogWarning("[Xenon] Encyclopedia type was not found."); return; }
        var target = AccessTools.Method(type, "AfterLoad", Type.EmptyTypes);
        if (target == null) { problems.Add("Encyclopedia.AfterLoad was not found; value overrides and new units are disabled."); plugin.Logger.LogWarning("[Xenon] Encyclopedia.AfterLoad was not found."); return; }
        var postfix = new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(EncyclopediaAfterLoadPostfix), BindingFlags.Static | BindingFlags.NonPublic));
        harmony.Patch(target, postfix: postfix);
    }

    private static void PatchPrefabRegistration(Harmony harmony, XenonPlugin plugin, List<string> problems)
    {
        var type = XenonReflection.Type("NetworkManagerNuclearOption") ?? XenonReflection.Type("NuclearOption.Networking.NetworkManagerNuclearOption");
        var target = type == null ? null : AccessTools.Method(type, "RegisterPrefabs", Type.EmptyTypes);
        if (target == null)
        {
            problems.Add("NetworkManagerNuclearOption.RegisterPrefabs was not found; cloned prefabs may not spawn on remote clients.");
            plugin.Logger.LogWarning("[Xenon] NetworkManagerNuclearOption.RegisterPrefabs was not found.");
            return;
        }
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(RegisterPrefabsPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
    }

    private static void PatchMapLoader(Harmony harmony, XenonPlugin plugin, XenonApplier applier, List<string> problems)
    {
        var type = XenonReflection.Type("MapLoader");
        if (type == null) { problems.Add("MapLoader type was not found; new maps are disabled."); plugin.Logger.LogWarning("[Xenon] MapLoader type was not found."); return; }

        var onEnable = AccessTools.Method(type, "OnEnable", Type.EmptyTypes);
        if (onEnable != null)
            harmony.Patch(onEnable, postfix: new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(MapLoaderOnEnablePostfix), BindingFlags.Static | BindingFlags.NonPublic)));
        else
        {
            problems.Add("MapLoader.OnEnable was not found; new maps may not appear.");
            plugin.Logger.LogWarning("[Xenon] MapLoader.OnEnable was not found.");
        }

        var mapDetailsType = XenonReflection.Type("MapDetails");
        var loadingFadeType = XenonReflection.Type("LoadingFade");
        MethodInfo? load = null;
        if (mapDetailsType != null && loadingFadeType != null)
        {
            load = AccessTools.Method(type, "Load", new[] { mapDetailsType, typeof(IProgress<float>), typeof(Nullable<>).MakeGenericType(loadingFadeType) });
        }
        if (load != null)
        {
            harmony.Patch(load, prefix: new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(MapLoaderLoadPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
        }
        else
        {
            problems.Add("MapLoader.Load(MapDetails, ...) was not found; map settings changes will not be applied.");
            plugin.Logger.LogWarning("[Xenon] MapLoader.Load(MapDetails, ...) was not found.");
        }
    }

    private static void PatchLevelInfo(Harmony harmony, XenonPlugin plugin, XenonApplier applier, List<string> problems)
    {
        var type = XenonReflection.Type("LevelInfo");
        var mapSettingsType = XenonReflection.Type("MapSettings");
        var target = type == null || mapSettingsType == null ? null : AccessTools.Method(type, "ApplyMapSettings", new[] { mapSettingsType });
        if (target == null) { problems.Add("LevelInfo.ApplyMapSettings was not found; map settings changes will not be applied."); plugin.Logger.LogWarning("[Xenon] LevelInfo.ApplyMapSettings was not found."); return; }
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(ApplyMapSettingsPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
    }

    private static void PatchAirbase(Harmony harmony, XenonPlugin plugin, XenonApplier applier, List<string> problems)
    {
        var airbaseType = XenonReflection.Type("Airbase");
        var hangarType = XenonReflection.Type("Hangar");
        var target = airbaseType == null || hangarType == null ? null : AccessTools.Method(airbaseType, "AddHangar", new[] { hangarType });
        if (target == null) { problems.Add("Airbase.AddHangar was not found; new aircraft will not be added to hangars automatically."); plugin.Logger.LogWarning("[Xenon] Airbase.AddHangar was not found."); return; }
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(AddHangarPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
    }

    private static void PatchApplicationVersion(Harmony harmony, XenonPlugin plugin, List<string> problems)
    {
        try
        {
            var getter = AccessTools.PropertyGetter(typeof(UnityEngine.Application), nameof(UnityEngine.Application.version));
            if (getter == null) { problems.Add("Application.version getter was not found; the multiplayer mod signature is disabled."); return; }
            harmony.Patch(getter, postfix: new HarmonyMethod(typeof(XenonPatches).GetMethod(nameof(ApplicationVersionPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
        }
        catch (Exception ex)
        {
            problems.Add("Could not patch Application.version: " + ex.Message);
        }
    }

    // Harmony parameter names must match the original method's parameter names.
    private static void EncyclopediaAfterLoadPostfix(object __instance)
    {
        try { XenonPlugin.Active?.Applier?.ApplyEncyclopedia(__instance); }
        catch (Exception ex) { XenonPlugin.Active?.Logger.LogError("[Xenon] Encyclopedia postfix failed: " + ex); }
    }

    private static void RegisterPrefabsPostfix(object __instance)
    {
        try
        {
            var manager = XenonReflection.GetMember(__instance, "ClientObjectManager");
            XenonPlugin.Active?.Applier?.RegisterClonePrefabs(manager);
        }
        catch (Exception ex) { XenonPlugin.Active?.Logger.LogError("[Xenon] RegisterPrefabs postfix failed: " + ex); }
    }

    private static void MapLoaderOnEnablePostfix(object __instance)
    {
        try { XenonPlugin.Active?.Applier?.ApplyMapLoader(__instance); }
        catch (Exception ex) { XenonPlugin.Active?.Logger.LogError("[Xenon] MapLoader postfix failed: " + ex); }
    }

    private static void MapLoaderLoadPrefix(object mapDetails)
    {
        try { XenonPlugin.Active?.Applier?.RecordPendingMap(mapDetails); }
        catch (Exception ex) { XenonPlugin.Active?.Logger.LogError("[Xenon] MapLoader prefix failed: " + ex); }
    }

    private static void ApplyMapSettingsPrefix(object __instance, object mapSettings)
    {
        try { XenonPlugin.Active?.Applier?.ApplyMapSettings(__instance, mapSettings); }
        catch (Exception ex) { XenonPlugin.Active?.Logger.LogError("[Xenon] ApplyMapSettings prefix failed: " + ex); }
    }

    private static void AddHangarPrefix(object __instance, object hangar)
    {
        try { XenonPlugin.Active?.Applier?.ApplyHangar(hangar); }
        catch (Exception ex) { XenonPlugin.Active?.Logger.LogError("[Xenon] AddHangar prefix failed: " + ex); }
    }

    private static void ApplicationVersionPostfix(ref string __result)
    {
        try
        {
            var plugin = XenonPlugin.Active;
            if (plugin == null) return;
            var signature = plugin.Resolution?.Signature ?? XenSignature.NoMods;
            if (string.IsNullOrEmpty(signature) || signature == XenSignature.NoMods) return;
            if (__result != null && __result.Contains(signature)) return;
            __result = XenSignature.ComposeFromSignature(__result ?? string.Empty, signature);
        }
        catch { /* never break Application.version */ }
    }
}
