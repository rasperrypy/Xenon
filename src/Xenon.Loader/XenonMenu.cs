using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xenon.Core.Mods;
using Xenon.Core.Packages;

namespace Xenon.Loader;

/// <summary>The in-game Xenon menu. IMGUI overlay, toggled with F8 by default.</summary>
internal sealed class XenonMenu : MonoBehaviour
{
    private const int WindowId = 0x58454E;
    private bool _visible;
    private Rect _window = new Rect(40, 40, 780, 620);
    private int _tab;
    private Vector2 _scroll;
    private string _notice = string.Empty;
    private List<XenModFileInfo> _mods = new();
    private bool _loaded;
    private GUIStyle? _titleStyle;
    private GUIStyle? _smallStyle;
    private GUIStyle? _wrapStyle;

    private void Start()
    {
        var plugin = XenonPlugin.Active;
        _visible = plugin?.ShowOnStart ?? false;
        RefreshMods();
        _loaded = true;
    }

    private void Update()
    {
        var plugin = XenonPlugin.Active;
        if (plugin == null) return;
        if (Input.GetKeyDown(plugin.ToggleKey))
        {
            _visible = !_visible;
            if (_visible) RefreshMods();
        }
    }

    private void RefreshMods()
    {
        try
        {
            var plugin = XenonPlugin.Active;
            _mods = plugin?.Store?.List()?.ToList() ?? new List<XenModFileInfo>();
        }
        catch (Exception ex)
        {
            _mods = new List<XenModFileInfo>();
            _notice = "Could not list mods: " + ex.Message;
        }
    }

    private void OnGUI()
    {
        if (!_visible) return;
        var plugin = XenonPlugin.Active;
        if (plugin == null) return;
        if (_titleStyle == null)
        {
            _titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
            _wrapStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
        }
        _window.width = Mathf.Min(820, Mathf.Max(520, Screen.width - 80));
        _window.height = Mathf.Min(640, Mathf.Max(360, Screen.height - 80));
        _window.x = Mathf.Clamp(_window.x, 0, Mathf.Max(0, Screen.width - _window.width));
        _window.y = Mathf.Clamp(_window.y, 0, Mathf.Max(0, Screen.height - _window.height));
        GUI.Window(WindowId, _window, DrawWindow, $"XENON {XenonPlugin.PluginVersion} - mod menu ({plugin.ToggleKey})");
    }

    private void DrawWindow(int id)
    {
        var plugin = XenonPlugin.Active;
        if (plugin == null) return;
        GUILayout.BeginVertical();
        GUILayout.Label($"Game {plugin.GameVersion} | signature {plugin.Resolution.Signature} | {plugin.Resolution.Enabled.Count} enabled, {plugin.Resolution.Failed.Count} failed", _titleStyle);
        GUILayout.Label("Added aircraft, missiles, vehicles, weapons and maps appear in the normal mission and multiplayer pickers. Enable or disable mods here, then restart the game to apply changes.", _smallStyle);
        GUILayout.Space(4);
        GUILayout.BeginHorizontal();
        if (GUILayout.Toggle(_tab == 0, "Mods", "Button", GUILayout.Width(110))) _tab = 0;
        if (GUILayout.Toggle(_tab == 1, "Added content", "Button", GUILayout.Width(130))) _tab = 1;
        if (GUILayout.Toggle(_tab == 2, "Diagnostics", "Button", GUILayout.Width(120))) _tab = 2;
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Refresh", GUILayout.Width(90))) { RefreshMods(); _notice = string.Empty; }
        if (GUILayout.Button("Close", GUILayout.Width(70))) _visible = false;
        GUILayout.EndHorizontal();
        if (!string.IsNullOrEmpty(_notice)) GUILayout.Label(_notice, _wrapStyle);
        GUILayout.Space(4);

        _scroll = GUILayout.BeginScrollView(_scroll);
        try
        {
            if (_tab == 0) DrawMods(plugin);
            else if (_tab == 1) DrawContent(plugin);
            else DrawDiagnostics(plugin);
        }
        catch (Exception ex)
        {
            GUILayout.Label("Menu error: " + ex.Message, _wrapStyle);
        }
        GUILayout.EndScrollView();
        GUILayout.EndVertical();
        GUI.DragWindow(new Rect(0, 0, 10000, 22));
    }

    private void DrawMods(XenonPlugin plugin)
    {
        if (plugin.Store == null)
        {
            GUILayout.Label("Mod storage is unavailable because startup failed. Check the BepInEx log (BepInEx/LogOutput.log).", _wrapStyle);
            return;
        }
        if (!_loaded) RefreshMods();
        if (_mods.Count == 0)
        {
            GUILayout.Label($"No .xen files in {plugin.Store.ModsDirectory}.", _wrapStyle);
            return;
        }
        GUILayout.Label("Click Enabled/Disabled to rename the file (.xen.disabled). This menu shows the startup state; restart the game to load the new selection.", _smallStyle);
        foreach (var mod in _mods.ToList())
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.BeginHorizontal();
            var label = mod.Enabled ? "Enabled" : "Disabled";
            if (GUILayout.Button(label, GUILayout.Width(90)))
            {
                var result = plugin.Store.SetFileNameEnabled(mod, !mod.Enabled);
                _notice = result.Message;
                RefreshMods();
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
                return;
            }
            var title = string.IsNullOrWhiteSpace(mod.Name) ? mod.FileName : $"{mod.Name} {mod.Version}";
            GUILayout.Label(title, _titleStyle);
            GUILayout.FlexibleSpace();
            GUILayout.Label(mod.Id.Length > 0 ? mod.Id : mod.FileName, _smallStyle);
            GUILayout.EndHorizontal();
            GUILayout.Label($"{mod.FileName} | by {mod.Author} | game {mod.GameVersion} | {mod.EntryCount} entries | {mod.SizeBytes / 1024.0:0.0} KB", _smallStyle);
            if (!string.IsNullOrEmpty(mod.Description)) GUILayout.Label(mod.Description, _smallStyle);
            if (!mod.Valid && mod.Error != null) GUILayout.Label("Problem: " + mod.Error, _wrapStyle);
            else if (!mod.Enabled) GUILayout.Label("Disabled. Click Enabled to turn it on for the next start.", _smallStyle);
            else if (mod.Issues.Any(i => i.Severity == XenIssueSeverity.Warning))
                GUILayout.Label("Warnings: " + string.Join(" | ", mod.Issues.Where(i => i.Severity == XenIssueSeverity.Warning).Select(i => i.Message)), _smallStyle);
            GUILayout.EndVertical();
        }
    }

    private void DrawContent(XenonPlugin plugin)
    {
        var enabled = plugin.Resolution.Enabled;
        if (enabled.Count == 0)
        {
            GUILayout.Label("No enabled mods were loaded at startup.", _wrapStyle);
            return;
        }
        foreach (var category in new[] { "aircraft", "missiles", "vehicles", "weapons", "maps" })
        {
            var items = new List<(XenResolvedMod Mod, XenContentEntry Entry)>();
            foreach (var mod in enabled)
                foreach (var entry in mod.Package.Entries)
                    if (XenKinds.Category(entry.Kind) == category) items.Add((mod, entry));
            if (items.Count == 0) continue;
            GUILayout.Label(category.ToUpperInvariant(), _titleStyle);
            foreach (var (mod, entry) in items)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                var mode = entry.IsNew ? "NEW" : "CHANGE";
                GUILayout.Label($"[{mode}] {entry.Name}  (key {entry.Key})", _wrapStyle);
                var target = entry.IsNew
                    ? entry.Kind == XenKinds.Map ? "map picker" : entry.Kind == XenKinds.Weapon ? "aircraft loadouts" : "mission and multiplayer pickers"
                    : "vanilla " + entry.BasedOn;
                var status = entry.IsNew
                    ? plugin.Applier.IsRegistered(entry.Kind, entry.Key) ? "registered in the " + target : "registered when game data loads (" + target + ")"
                    : "changes " + entry.Values.Count + " values";
                GUILayout.Label($"From {mod.Id} | based on {entry.BasedOn} | {status}", _smallStyle);
                if (entry.IsNew && entry.Kind == XenKinds.Weapon)
                {
                    var hp = entry.Integration?.Hardpoints?.Count ?? 0;
                    var auto = entry.Integration?.AutoHardpoints ?? true;
                    GUILayout.Label($"Loadout placement: {(auto ? "auto (same hardpoints as base)" : "auto off")}{(hp > 0 ? $", {hp} explicit hardpoint target(s)" : "")}", _smallStyle);
                }
                var workshop = plugin.Applier.GetWorkshopSummary(mod, entry);
                if (!string.IsNullOrEmpty(workshop)) GUILayout.Label("3D workshop: " + workshop, _smallStyle);
                GUILayout.EndVertical();
            }
        }
    }

    private void DrawDiagnostics(XenonPlugin plugin)
    {
        GUILayout.Label("Multiplayer version check", _titleStyle);
        GUILayout.Label($"The game version string gets '_{plugin.Resolution.Signature}' appended when at least one mod is enabled. Clients with a different mod set or file hash get a different string and the game's join check rejects them. The message shown by the game has not been changed. With no mods enabled the vanilla version string is left unchanged.", _wrapStyle);
        GUILayout.Space(6);
        GUILayout.Label("Startup failures", _titleStyle);
        if (plugin.Resolution.Failed.Count == 0) GUILayout.Label("None.", _smallStyle);
        foreach (var failed in plugin.Resolution.Failed)
            GUILayout.Label($"x {failed.FileName}: {failed.Reason}", _wrapStyle);
        if (plugin.StartupError != null) GUILayout.Label("Startup error: " + plugin.StartupError, _wrapStyle);
        GUILayout.Space(6);
        GUILayout.Label("Applied at runtime", _titleStyle);
        GUILayout.Label($"Overrides applied: {plugin.Applier.AppliedOverrides} | map changes applied: {plugin.Applier.MapOverridesApplied} | new entries registered: {plugin.Applier.NewEntriesRegistered} | new maps: {plugin.Applier.MapsRegistered}", _smallStyle);
        GUILayout.Label($"Workshop scenes applied: {plugin.Applier.WorkshopScenesApplied} | meshes replaced: {plugin.Applier.WorkshopMeshesReplaced} | parts added: {plugin.Applier.WorkshopPartsAdded} | materials recoloured: {plugin.Applier.WorkshopMaterialsRecolored}", _smallStyle);
        GUILayout.Label($"Loadout mounts generated for new missiles: {plugin.Applier.GeneratedWeaponMounts} | projectile prefabs cloned: {plugin.Applier.ProjectilePrefabsCloned} | workshop ordnance values applied: {plugin.Applier.WorkshopOrdnanceApplied}", _smallStyle);
        GUILayout.Space(6);
        GUILayout.Label("Problems", _titleStyle);
        var problems = plugin.Applier.Problems.Concat(plugin.LoaderProblems).ToList();
        if (problems.Count == 0) GUILayout.Label("None.", _smallStyle);
        foreach (var problem in problems) GUILayout.Label("- " + problem, _wrapStyle);
        GUILayout.Space(6);
        GUILayout.Label("Loader log", _titleStyle);
        GUILayout.Label("Use the BepInEx console or BepInEx/LogOutput.log for full loader messages. Runtime cloning of game models and maps is new and was not tested inside the game by the Xenon build.", _smallStyle);
    }
}
