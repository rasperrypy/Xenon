using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using BepInEx.Logging;
using Xenon.Core.Mods;
using Xenon.Core.Packages;

namespace Xenon.Loader;

/// <summary>
/// Applies resolved mods to the running game through reflection. Every entry is isolated: a failure is logged,
/// shown in the Xenon menu and never stops the game or the remaining mods.
/// </summary>
internal sealed class XenonApplier
{
    private readonly ManualLogSource _log;
    private readonly List<XenResolvedMod> _mods;
    private readonly HashSet<string> _registered = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, object> _newWeapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(XenContentEntry Entry, object Clone)> _newAircraft = new();
    private readonly List<string> _problems = new();
    private readonly object _gate = new();
    private object? _lastEncyclopedia;
    private string? _pendingMapKey;
    private int _appliedOverrides;
    private int _mapOverridesApplied;
    private int _mapsRegistered;

    public XenonApplier(ManualLogSource log, List<XenResolvedMod> mods)
    {
        _log = log;
        _mods = mods ?? new List<XenResolvedMod>();
    }

    public int AppliedOverrides => _appliedOverrides;
    public int MapOverridesApplied => _mapOverridesApplied;
    public int MapsRegistered => _mapsRegistered;
    public int NewEntriesRegistered => _registered.Count(k => !k.StartsWith("map|", StringComparison.OrdinalIgnoreCase)) + _mapsRegistered;
    public IReadOnlyList<string> Problems { get { lock (_gate) return _problems.ToList(); } }
    public bool IsRegistered(string kind, string key) => _registered.Contains(kind + "|" + key);

    private IEnumerable<(XenResolvedMod Mod, XenContentEntry Entry)> AllEntries()
    {
        foreach (var mod in _mods)
        {
            if (mod?.Package?.Entries == null) continue;
            foreach (var entry in mod.Package.Entries) yield return (mod, entry);
        }
    }

    private void Problem(string message)
    {
        lock (_gate) _problems.Add(message);
        _log.LogError("[Xenon] " + message);
    }

    // ------------------------------------------------------------------ encyclopedia

    public void ApplyEncyclopedia(object? encyclopedia)
    {
        if (encyclopedia == null) return;
        lock (_gate)
        {
            if (ReferenceEquals(_lastEncyclopedia, encyclopedia)) return;
            _lastEncyclopedia = encyclopedia;
        }
        if (_mods.Count == 0) return;

        _log.LogInfo("[Xenon] Applying mods to the game encyclopedia...");
        foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind != XenKinds.Map && x.Entry.IsOverride).ToList())
        {
            try { ApplyUnitOrWeaponOverride(mod, entry, encyclopedia); }
            catch (Exception ex) { Problem($"{mod.Id}/{entry.Id}: override failed: {ex.Message}"); }
        }

        foreach (var kind in new[] { XenKinds.Aircraft, XenKinds.Missile, XenKinds.Vehicle, XenKinds.Weapon })
        {
            foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == kind && x.Entry.IsNew).ToList())
            {
                try
                {
                    if (kind == XenKinds.Weapon) RegisterNewWeapon(mod, entry, encyclopedia);
                    else RegisterNewUnit(mod, entry, encyclopedia);
                }
                catch (Exception ex)
                {
                    Problem($"{mod.Id}/{entry.Id}: could not register new {kind}: {ex.Message}");
                }
            }
        }

        try { ApplyWeaponHardpoints(encyclopedia); }
        catch (Exception ex) { Problem("Weapon hardpoint integration failed: " + ex.Message); }

        _log.LogInfo($"[Xenon] Encyclopedia ready: {_appliedOverrides} overrides applied, {NewEntriesRegistered} new entries registered.");
    }

    private void ApplyUnitOrWeaponOverride(XenResolvedMod mod, XenContentEntry entry, object encyclopedia)
    {
        var label = mod.Id + "/" + entry.Id;
        if (entry.Kind == XenKinds.Weapon)
        {
            var mount = FindByKey(encyclopedia, "weaponMounts", entry.Key);
            if (mount == null) { Problem($"{label}: weapon key '{entry.Key}' was not found in the game."); return; }
            var ok = ApplyValues(mount, "mount.", entry.Values, label);
            var info = XenonReflection.GetMember(mount, "info");
            if (info == null) Problem($"{label}: WeaponInfo is null.");
            else ok &= ApplyValues(info, "weapon.", entry.Values, label);
            if (ok) _appliedOverrides++;
            return;
        }

        var listName = entry.Kind switch
        {
            XenKinds.Aircraft => "aircraft",
            XenKinds.Missile => "missiles",
            XenKinds.Vehicle => "vehicles",
            _ => null
        };
        if (listName == null) return;
        var target = FindByKey(encyclopedia, listName, entry.Key);
        if (target == null) { Problem($"{label}: {entry.Kind} key '{entry.Key}' was not found in the game."); return; }

        var success = ApplyValues(target, "definition.", entry.Values, label);
        if (entry.Kind == XenKinds.Aircraft)
        {
            var parameters = XenonReflection.GetMember(target, "aircraftParameters");
            if (parameters == null) Problem($"{label}: aircraftParameters is null.");
            else success &= ApplyValues(parameters, "parameters.", entry.Values, label);
        }
        if (success)
        {
            _appliedOverrides++;
            XenonReflection.InvokeMember(target, "CacheMass");
        }
    }

    private static object? FindByKey(object encyclopedia, string listName, string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        foreach (var item in XenonReflection.Enumerate(XenonReflection.GetMember(encyclopedia, listName)))
        {
            if (string.Equals(XenonReflection.StringMember(item, "jsonKey"), key, StringComparison.OrdinalIgnoreCase)) return item;
        }
        return null;
    }

    private bool ApplyValues(object target, string prefix, SortedDictionary<string, JsonElement> values, string label)
    {
        var allOk = true;
        foreach (var pair in values)
        {
            if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var path = pair.Key.Substring(prefix.Length);
            if (!XenonReflection.TrySetPath(target, path, pair.Value, out var error))
            {
                allOk = false;
                Problem($"{label}: {pair.Key}: {error}");
            }
        }
        return allOk;
    }

    private void RegisterNewUnit(XenResolvedMod mod, XenContentEntry entry, object encyclopedia)
    {
        var label = mod.Id + "/" + entry.Id;
        var (listName, baseListName) = entry.Kind switch
        {
            XenKinds.Aircraft => ("aircraft", "aircraft"),
            XenKinds.Missile => ("missiles", "missiles"),
            XenKinds.Vehicle => ("vehicles", "vehicles"),
            _ => (string.Empty, string.Empty)
        };
        if (listName.Length == 0) return;

        var baseDef = FindByKey(encyclopedia, baseListName, entry.BasedOn);
        if (baseDef == null) { Problem($"{label}: base {entry.Kind} '{entry.BasedOn}' was not found; cannot create '{entry.Key}'."); return; }
        if (FindByKey(encyclopedia, listName, entry.Key) != null) { Problem($"{label}: a {entry.Kind} with key '{entry.Key}' already exists."); return; }

        var clone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseDef);
        if (clone == null) { Problem($"{label}: Instantiate returned null."); return; }
        try { clone.name = "Xenon_" + entry.Key; } catch { /* name is cosmetic */ }

        if (entry.Kind == XenKinds.Aircraft)
        {
            var baseParameters = XenonReflection.GetMember(baseDef, "aircraftParameters");
            if (baseParameters is UnityEngine.Object baseParametersObject)
            {
                var parametersClone = UnityEngine.Object.Instantiate(baseParametersObject);
                XenonReflection.TrySetMember(clone, "aircraftParameters", parametersClone);
            }
        }

        var ok = ApplyValues(clone, "definition.", entry.Values, label);
        if (entry.Kind == XenKinds.Aircraft)
        {
            var parameters = XenonReflection.GetMember(clone, "aircraftParameters");
            if (parameters == null) Problem($"{label}: cloned aircraftParameters is null.");
            else ok &= ApplyValues(parameters, "parameters.", entry.Values, label);
        }

        // Give the new entry its own prefab so the Unit.definition references and hardpoints stay separate from vanilla.
        var basePrefab = XenonReflection.GetMember(baseDef, "unitPrefab");
        if (basePrefab is UnityEngine.Object basePrefabObject)
        {
            var prefabClone = UnityEngine.Object.Instantiate(basePrefabObject);
            if (prefabClone is UnityEngine.GameObject prefabGo)
            {
                try { prefabGo.name = "Xenon_" + entry.Key + "_Prefab"; } catch { /* cosmetic */ }
                RebindDefinition(prefabGo, clone);
                XenonReflection.TrySetMember(clone, "unitPrefab", prefabClone);
            }
            else
            {
                Problem($"{label}: base unitPrefab is not a GameObject.");
            }
        }
        else
        {
            Problem($"{label}: base entry has no unitPrefab.");
        }

        AddToList(encyclopedia, listName, clone);
        AddToStaticLookup(encyclopedia, "Lookup", entry.Key, clone);
        AddToIndexLookup(encyclopedia, clone);
        XenonReflection.InvokeMember(clone, "CacheMass");

        if (entry.Kind == XenKinds.Aircraft)
        {
            lock (_gate) _newAircraft.Add((entry, clone));
        }
        _registered.Add(entry.Kind + "|" + entry.Key);
        _log.LogInfo($"[Xenon] Registered new {entry.Kind} '{entry.Key}' ({entry.Name}){(ok ? "" : " with some skipped values")}.");
    }

    private void RebindDefinition(UnityEngine.GameObject prefab, object definition)
    {
        try
        {
            foreach (var component in prefab.GetComponentsInChildren<UnityEngine.MonoBehaviour>(true))
            {
                if (component == null) continue;
                var field = XenonReflection.FindField(component.GetType(), "definition");
                if (field == null) continue;
                if (!field.FieldType.IsInstanceOfType(definition)) continue;
                try { field.SetValue(component, definition); } catch { /* keep the base reference */ }
            }
        }
        catch (Exception ex)
        {
            Problem("Could not rebind prefab definitions: " + ex.Message);
        }
    }

    private void RegisterNewWeapon(XenResolvedMod mod, XenContentEntry entry, object encyclopedia)
    {
        var label = mod.Id + "/" + entry.Id;
        var baseMount = FindByKey(encyclopedia, "weaponMounts", entry.BasedOn);
        if (baseMount == null) { Problem($"{label}: base weapon mount '{entry.BasedOn}' was not found; cannot create '{entry.Key}'."); return; }
        if (FindByKey(encyclopedia, "weaponMounts", entry.Key) != null) { Problem($"{label}: a weapon with key '{entry.Key}' already exists."); return; }

        var clone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseMount);
        if (clone == null) { Problem($"{label}: Instantiate returned null."); return; }
        try { clone.name = "Xenon_" + entry.Key; } catch { /* cosmetic */ }

        object? infoClone = null;
        var baseInfo = XenonReflection.GetMember(baseMount, "info");
        if (baseInfo is UnityEngine.Object baseInfoObject)
        {
            infoClone = UnityEngine.Object.Instantiate(baseInfoObject);
            XenonReflection.TrySetMember(clone, "info", infoClone);
        }
        else
        {
            Problem($"{label}: base weapon has no WeaponInfo.");
        }

        // Hardpoint.SpawnMount instantiates WeaponMount.prefab and groups stations by the Weapon.info on that prefab,
        // so a new weapon needs its own prefab whose Weapon/Gun info points at the cloned WeaponInfo.
        var basePrefab = XenonReflection.GetMember(baseMount, "prefab");
        if (basePrefab is UnityEngine.Object basePrefabObject)
        {
            var prefabClone = UnityEngine.Object.Instantiate(basePrefabObject);
            if (prefabClone is UnityEngine.GameObject prefabGo)
            {
                try { prefabGo.name = "Xenon_" + entry.Key + "_Prefab"; } catch { /* cosmetic */ }
                if (infoClone != null) RebindInfo(prefabGo, infoClone);
                XenonReflection.TrySetMember(clone, "prefab", prefabClone);
            }
            else
            {
                Problem($"{label}: base weapon prefab is not a GameObject.");
            }
        }
        else
        {
            Problem($"{label}: base weapon has no prefab.");
        }

        var ok = ApplyValues(clone, "mount.", entry.Values, label);
        var info = XenonReflection.GetMember(clone, "info");
        if (info == null) Problem($"{label}: cloned WeaponInfo is null.");
        else ok &= ApplyValues(info, "weapon.", entry.Values, label);

        AddToList(encyclopedia, "weaponMounts", clone);
        AddToStaticLookup(encyclopedia, "WeaponLookup", entry.Key, clone);
        AddToIndexLookup(encyclopedia, clone);
        lock (_gate) _newWeapons[entry.Key] = clone;
        _registered.Add(XenKinds.Weapon + "|" + entry.Key);
        _log.LogInfo($"[Xenon] Registered new weapon '{entry.Key}' ({entry.Name}){(ok ? "" : " with some skipped values")}.");
    }

    private void RebindInfo(UnityEngine.GameObject prefab, object info)
    {
        try
        {
            foreach (var component in prefab.GetComponentsInChildren<UnityEngine.MonoBehaviour>(true))
            {
                if (component == null) continue;
                var field = XenonReflection.FindField(component.GetType(), "info");
                if (field == null || !field.FieldType.IsInstanceOfType(info)) continue;
                try { field.SetValue(component, info); } catch { /* keep base info */ }
            }
        }
        catch (Exception ex)
        {
            Problem("Could not rebind weapon info: " + ex.Message);
        }
    }

    private void AddToList(object encyclopedia, string listName, object item)
    {
        var list = XenonReflection.GetMember(encyclopedia, listName);
        if (list is IList ilist) { ilist.Add(item); return; }
        Problem($"Encyclopedia list '{listName}' is missing or not a list.");
    }

    private static void AddToStaticLookup(object encyclopedia, string lookupName, string key, object item)
    {
        var lookup = XenonReflection.GetStaticMember(encyclopedia.GetType(), lookupName);
        if (lookup == null) return;
        var indexer = lookup.GetType().GetProperty("Item");
        if (indexer != null && indexer.CanWrite) indexer.SetValue(lookup, item, new object[] { key });
        else
        {
            var add = lookup.GetType().GetMethod("Add", new[] { typeof(string), item.GetType().BaseType ?? item.GetType() });
            add?.Invoke(lookup, new[] { key, item });
        }
    }

    private static void AddToIndexLookup(object encyclopedia, object item)
    {
        var indexList = XenonReflection.GetMember(encyclopedia, "IndexLookup") as IList;
        if (indexList == null) return;
        try
        {
            var interfaceType = XenonReflection.Type("INetworkDefinition");
            var property = interfaceType?.GetProperty("LookupIndex");
            if (property != null && property.CanWrite) property.SetValue(item, (int?)indexList.Count, null);
        }
        catch { /* index is an optimization; keep going */ }
        indexList.Add(item);
    }

    private void ApplyWeaponHardpoints(object encyclopedia)
    {
        var aircraft = XenonReflection.Enumerate(XenonReflection.GetMember(encyclopedia, "aircraft")).ToList();
        foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == XenKinds.Weapon && x.Entry.IsNew).ToList())
        {
            object? mount;
            lock (_gate) _newWeapons.TryGetValue(entry.Key, out mount);
            if (mount == null) continue;
            var label = mod.Id + "/" + entry.Id;
            var baseMount = FindByKey(encyclopedia, "weaponMounts", entry.BasedOn);
            var integration = entry.Integration ?? new XenIntegration();

            if (integration.AutoHardpoints && baseMount != null)
            {
                foreach (var aircraftDef in aircraft)
                {
                    var weaponManager = FindWeaponManager(aircraftDef);
                    if (weaponManager == null) continue;
                    var sets = XenonReflection.GetMember(weaponManager, "hardpointSets");
                    foreach (var set in XenonReflection.Enumerate(sets))
                    {
                        var options = XenonReflection.GetMember(set, "weaponOptions") as IList;
                        if (options == null) continue;
                        if (!ContainsReference(options, baseMount)) continue;
                        if (!ContainsReference(options, mount)) options.Add(mount);
                    }
                }
            }

            foreach (var target in integration.Hardpoints ?? new List<XenHardpointTarget>())
            {
                var aircraftDef = aircraft.FirstOrDefault(a => string.Equals(XenonReflection.StringMember(a, "jsonKey"), target.Aircraft, StringComparison.OrdinalIgnoreCase));
                if (aircraftDef == null) { Problem($"{label}: hardpoint target aircraft '{target.Aircraft}' was not found."); continue; }
                var weaponManager = FindWeaponManager(aircraftDef);
                if (weaponManager == null) { Problem($"{label}: aircraft '{target.Aircraft}' has no WeaponManager."); continue; }
                var sets = XenonReflection.Enumerate(XenonReflection.GetMember(weaponManager, "hardpointSets")).ToList();
                foreach (var index in target.Indices)
                {
                    if (index < 0 || index >= sets.Count) { Problem($"{label}: hardpoint index {index} is out of range on '{target.Aircraft}' ({sets.Count} hardpoints)."); continue; }
                    var options = XenonReflection.GetMember(sets[index], "weaponOptions") as IList;
                    if (options == null) { Problem($"{label}: hardpoint {index} on '{target.Aircraft}' has no weaponOptions list."); continue; }
                    if (!ContainsReference(options, mount)) options.Add(mount);
                }
            }
        }
    }

    private static object? FindWeaponManager(object aircraftDef)
    {
        var prefab = XenonReflection.GetMember(aircraftDef, "unitPrefab") as UnityEngine.GameObject;
        if (prefab == null) return null;
        var type = XenonReflection.Type("WeaponManager");
        if (type == null) return null;
        try { return prefab.GetComponentInChildren(type, true); }
        catch { return null; }
    }

    private static bool ContainsReference(IList list, object item)
    {
        foreach (var candidate in list)
            if (XenonReflection.IsReferenceOrValueEqual(candidate, item)) return true;
        return false;
    }

    // ------------------------------------------------------------------ hangars

    public void ApplyHangar(object? hangar)
    {
        if (hangar == null || _newAircraft.Count == 0) return;
        lock (_gate)
        {
            try
            {
                var availableObj = XenonReflection.GetMember(hangar, "availableAircraft");
                var available = availableObj as Array;
                if (available == null || available.Length == 0) return;
                var current = available.Cast<object>().Where(x => x != null).ToList();
                var changed = false;

                foreach (var pair in _newAircraft)
                {
                    var entry = pair.Entry;
                    var clone = pair.Clone;
                    if (!(entry.Integration?.AutoHangars ?? true)) continue;
                    var offersBase = current.Any(a => string.Equals(XenonReflection.StringMember(a, "jsonKey"), entry.BasedOn, StringComparison.OrdinalIgnoreCase));
                    if (!offersBase) continue;
                    if (current.Any(a => XenonReflection.IsReferenceOrValueEqual(a, clone))) continue;
                    current.Add(clone);
                    changed = true;
                }
                if (!changed) return;

                var elementType = available.GetType().GetElementType() ?? current[0].GetType();
                var replacement = Array.CreateInstance(elementType, current.Count);
                for (var i = 0; i < current.Count; i++) replacement.SetValue(current[i], i);
                XenonReflection.TrySetMember(hangar, "availableAircraft", replacement);
                _log.LogInfo($"[Xenon] Added {current.Count - available.Length} new aircraft to a hangar.");
            }
            catch (Exception ex)
            {
                Problem("Hangar integration failed: " + ex.Message);
            }
        }
    }

    // ------------------------------------------------------------------ maps

    public void ApplyMapLoader(object? mapLoader)
    {
        if (mapLoader == null) return;
        lock (_gate)
        {
            try
            {
                var mapsField = XenonReflection.GetMember(mapLoader, "Maps") as Array;
                if (mapsField == null) { Problem("MapLoader.Maps is missing."); return; }
                var elementType = mapsField.GetType().GetElementType() ?? XenonReflection.Type("MapDetails");
                if (elementType == null) { Problem("MapDetails type was not found."); return; }
                var maps = mapsField.Cast<object>().Where(x => x != null).ToList();
                var changed = false;

                // Map overrides change menu-visible details on the existing vanilla map.
                foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == XenKinds.Map && x.Entry.IsOverride).ToList())
                {
                    var details = maps.FirstOrDefault(m => string.Equals(GetMapKey(m), entry.Key, StringComparison.OrdinalIgnoreCase));
                    if (details == null) { Problem($"{mod.Id}/{entry.Id}: map key '{entry.Key}' was not found in MapLoader.Maps."); continue; }
                    var label = mod.Id + "/" + entry.Id;
                    var ok = true;
                    foreach (var pair in entry.Values)
                    {
                        if (pair.Key == "map.jsonKeyPath" || !pair.Key.StartsWith("map.", StringComparison.Ordinal)) continue;
                        var path = pair.Key.Substring("map.".Length);
                        if (!XenonReflection.TrySetPath(details, path, pair.Value, out var error)) { ok = false; Problem($"{label}: {pair.Key}: {error}"); }
                    }
                    if (ok && entry.Values.Keys.Any(k => k.StartsWith("map.", StringComparison.Ordinal)))
                    {
                        _mapOverridesApplied++;
                        _log.LogInfo($"[Xenon] Applied map details override for '{entry.Key}'.");
                    }
                }

                // New maps clone the base map's scene setup and add a new key. builtInMapCount stays at the vanilla count.
                foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == XenKinds.Map && x.Entry.IsNew).ToList())
                {
                    var label = mod.Id + "/" + entry.Id;
                    if (maps.Any(m => string.Equals(GetMapKey(m), entry.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        _registered.Add("map|" + entry.Key);
                        continue;
                    }
                    var baseDetails = maps.FirstOrDefault(m => MapMatches(m, entry.BasedOn));
                    if (baseDetails == null) { Problem($"{label}: base map '{entry.BasedOn}' was not found; cannot create '{entry.Key}'."); continue; }
                    var clone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseDetails);
                    if (clone == null) { Problem($"{label}: Instantiate returned null."); continue; }
                    try { clone.name = "Xenon_Map_" + entry.Key; } catch { /* cosmetic */ }

                    var ok = SetMapKey(clone, entry.Key);
                    foreach (var pair in entry.Values)
                    {
                        if (!pair.Key.StartsWith("map.", StringComparison.Ordinal) || pair.Key == "map.jsonKeyPath") continue;
                        if (!XenonReflection.TrySetPath(clone, pair.Key.Substring("map.".Length), pair.Value, out var error)) { ok = false; Problem($"{label}: {pair.Key}: {error}"); }
                    }
                    maps.Add(clone);
                    changed = true;
                    _mapsRegistered++;
                    _registered.Add("map|" + entry.Key);
                    _log.LogInfo($"[Xenon] Registered new map '{entry.Key}' ({entry.Name}) from base '{entry.BasedOn}'{(ok ? "" : " with some skipped values")}.");
                }

                if (changed)
                {
                    var replacement = Array.CreateInstance(elementType, maps.Count);
                    for (var i = 0; i < maps.Count; i++) replacement.SetValue(maps[i], i);
                    XenonReflection.TrySetMember(mapLoader, "Maps", replacement);
                }
            }
            catch (Exception ex)
            {
                Problem("Map registration failed: " + ex.Message);
            }
        }
    }

    public void RecordPendingMap(object? mapDetails)
    {
        if (mapDetails == null) return;
        var key = GetMapKey(mapDetails);
        if (!string.IsNullOrEmpty(key)) _pendingMapKey = key;
    }

    public void ApplyMapSettings(object? levelInfo, object? mapSettings)
    {
        if (mapSettings == null) return;
        var key = _pendingMapKey;
        if (string.IsNullOrEmpty(key)) return;
        _pendingMapKey = null;
        lock (_gate)
        {
            foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == XenKinds.Map && string.Equals(x.Entry.Key, key, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var label = mod.Id + "/" + entry.Id;
                var ok = true;
                var any = false;
                foreach (var pair in entry.Values)
                {
                    if (!pair.Key.StartsWith("settings.", StringComparison.Ordinal)) continue;
                    any = true;
                    if (!XenonReflection.TrySetPath(mapSettings, pair.Key.Substring("settings.".Length), pair.Value, out var error)) { ok = false; Problem($"{label}: {pair.Key}: {error}"); }
                }
                if (any && ok)
                {
                    _mapOverridesApplied++;
                    _log.LogInfo($"[Xenon] Applied map settings from '{entry.Id}' to map '{key}'.");
                }
            }
        }
    }

    private static string GetMapKey(object details)
    {
        var jsonKey = XenonReflection.GetMember(details, "JsonKey");
        return XenonReflection.StringMember(jsonKey, "Path");
    }

    private static bool MapMatches(object details, string key)
    {
        if (string.Equals(GetMapKey(details), key, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var alt in XenonReflection.Enumerate(XenonReflection.GetMember(details, "AlternativeJsonKey")))
            if (alt is string text && string.Equals(text, key, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool SetMapKey(object details, string key)
    {
        // MapKey.KeyType.GameWorldPrefab = 1. The key path is what mission JSON and multiplayer use.
        var ok = XenonReflection.TrySetPath(details, "jsonKey.type", XenValue.From(1), out var error);
        if (!ok) return false;
        ok = XenonReflection.TrySetPath(details, "jsonKey.path", XenValue.From(key), out error);
        return ok;
    }
}
