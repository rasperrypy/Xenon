using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using BepInEx.Logging;
using Xenon.Core.Mods;
using Xenon.Core.Packages;
using Xenon.Core.Workshop;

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
    private readonly List<(XenContentEntry SourceEntry, string NewKey, string BaseMountKey)> _generatedWeapons = new();
    private readonly List<(XenContentEntry Entry, object Clone)> _newAircraft = new();
    private readonly Dictionary<string, WorkshopEntryAssets?> _workshopCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _workshopReported = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _problems = new();
    private readonly object _gate = new();
    private object? _lastEncyclopedia;
    private string? _pendingMapKey;
    private int _appliedOverrides;
    private int _mapOverridesApplied;
    private int _mapsRegistered;
    private int _workshopScenesApplied;
    private int _workshopMeshesReplaced;
    private int _workshopPartsAdded;
    private int _workshopMaterialsRecolored;
    private int _generatedWeaponMounts;
    private int _projectilePrefabsCloned;
    private int _workshopOrdnanceApplied;
    private readonly List<UnityEngine.GameObject> _runtimePrefabs = new();
    private readonly List<UnityEngine.Component> _clientPrefabs = new();
    private readonly HashSet<string> _reportedOnce = new(StringComparer.Ordinal);
    private readonly HashSet<int> _usedPrefabHashes = new();
    private bool _prefabHashPoolSeeded;
    private UnityEngine.GameObject? _runtimePrefabRoot;

    public XenonApplier(ManualLogSource log, List<XenResolvedMod> mods)
    {
        _log = log;
        _mods = mods ?? new List<XenResolvedMod>();
    }

    public int AppliedOverrides => _appliedOverrides;
    public int MapOverridesApplied => _mapOverridesApplied;
    public int MapsRegistered => _mapsRegistered;
    public int WorkshopScenesApplied => _workshopScenesApplied;
    public int WorkshopMeshesReplaced => _workshopMeshesReplaced;
    public int WorkshopPartsAdded => _workshopPartsAdded;
    public int WorkshopMaterialsRecolored => _workshopMaterialsRecolored;
    public int GeneratedWeaponMounts => _generatedWeaponMounts;
    public int ProjectilePrefabsCloned => _projectilePrefabsCloned;
    public int WorkshopOrdnanceApplied => _workshopOrdnanceApplied;
    public int NewEntriesRegistered => _registered.Count(k => !k.StartsWith("map|", StringComparison.OrdinalIgnoreCase)) + _mapsRegistered - _generatedWeaponMounts;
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

    private void ProblemOnce(string message)
    {
        lock (_gate)
        {
            if (!_reportedOnce.Add(message)) return;
        }
        Problem(message);
    }

    // ------------------------------------------------------------------ runtime prefab lifetimes

    private UnityEngine.GameObject EnsureRuntimePrefabRoot()
    {
        if (_runtimePrefabRoot != null) return _runtimePrefabRoot;
        var root = new UnityEngine.GameObject("Xenon_RuntimePrefabs");
        UnityEngine.Object.DontDestroyOnLoad(root);
        root.SetActive(false);
        _runtimePrefabRoot = root;
        return root;
    }

    /// <summary>
    /// Remembers a cloned prefab so it is not destroyed when the game changes scenes, and gives any NetworkIdentity
    /// on it a stable unique prefab hash. The clone stays active while it is set up because WeaponMount.Initialize
    /// scans active children; PreserveRuntimePrefabs moves it under an inactive DontDestroyOnLoad holder at the end.
    /// </summary>
    private void TrackRuntimePrefab(UnityEngine.GameObject prefab, string seed)
    {
        if (prefab == null) return;
        lock (_gate) _runtimePrefabs.Add(prefab);
        AssignCloneNetworkIdentity(prefab, seed);
    }

    private void AssignCloneNetworkIdentity(UnityEngine.GameObject prefab, string seed)
    {
        var identityType = XenonReflection.Type("Mirage.NetworkIdentity");
        if (identityType == null) return;
        UnityEngine.Component[] identities;
        try { identities = prefab.GetComponentsInChildren(identityType, true); }
        catch (Exception ex)
        {
            ProblemOnce($"Could not inspect cloned prefab '{prefab.name}' for NetworkIdentity components: {ex.Message}");
            return;
        }
        for (var i = 0; i < identities.Length; i++)
        {
            var identity = identities[i];
            if (identity == null) continue;
            // Clones copy the base prefab's serialized hash. Reusing it makes ClientObjectManager refuse the
            // registration ("Prefab with hash ... already registered") and makes clients spawn the vanilla prefab.
            var hash = ReservePrefabHash(i == 0 ? seed : seed + "#" + i);
            if (hash == 0 || !XenonReflection.TrySetMember(identity, "PrefabHash", hash))
            {
                Problem($"Could not give cloned prefab '{prefab.name}' its own network prefab hash.");
                continue;
            }
            lock (_gate) _clientPrefabs.Add(identity);
        }
    }

    /// <summary>Returns a hash not used by any vanilla or already assigned cloned prefab; 0 when every try collides.</summary>
    private int ReservePrefabHash(string seed)
    {
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var hash = StablePrefabHash(attempt == 0 ? seed : seed + "#" + attempt);
            lock (_gate)
            {
                if (_usedPrefabHashes.Add(hash)) return hash;
            }
        }
        return 0;
    }

    private void SeedPrefabHashes(object encyclopedia)
    {
        if (_prefabHashPoolSeeded) return;
        _prefabHashPoolSeeded = true;
        var identityType = XenonReflection.Type("Mirage.NetworkIdentity");
        if (identityType == null) return;
        try
        {
            // The game registers one unitPrefab per definition (plus the player/airbase/formation prefabs).
            // Avoid those hashes so a cloned prefab can never collide with a vanilla registration.
            foreach (var listName in new[] { "aircraft", "vehicles", "missiles", "buildings", "ships", "scenery", "otherUnits" })
            {
                foreach (var definition in XenonReflection.Enumerate(XenonReflection.GetMember(encyclopedia, listName)))
                {
                    if (!(XenonReflection.GetMember(definition, "unitPrefab") is UnityEngine.GameObject prefab)) continue;
                    foreach (var identity in prefab.GetComponentsInChildren(identityType, true))
                    {
                        if (identity == null) continue;
                        if (XenonReflection.GetMember(identity, "PrefabHash") is int hash && hash != 0)
                        {
                            lock (_gate) _usedPrefabHashes.Add(hash);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ProblemOnce("Could not collect existing prefab hashes; cloned prefabs use their own hashes only: " + ex.Message);
        }
    }

    private static int StablePrefabHash(string seed)
    {
        // FNV-1a 32-bit over a deterministic seed, so host and clients agree on cloned prefab hashes.
        unchecked
        {
            var hash = 2166136261u;
            foreach (var value in System.Text.Encoding.UTF8.GetBytes("xenon.prefab:" + seed))
            {
                hash ^= value;
                hash *= 16777619u;
            }
            return hash == 0u ? 1 : (int)hash;
        }
    }

    /// <summary>
    /// Moves every cloned prefab under an inactive DontDestroyOnLoad holder so it survives scene loads, and clears
    /// the serialized NetworkIdentity._hasSpawned flag that the template's own Awake set. Instances made from the
    /// template then start clean and run their Awake normally.
    /// </summary>
    private void PreserveRuntimePrefabs()
    {
        List<UnityEngine.GameObject> prefabs;
        lock (_gate) prefabs = _runtimePrefabs.ToList();
        if (prefabs.Count == 0) return;
        UnityEngine.GameObject root;
        try { root = EnsureRuntimePrefabRoot(); }
        catch (Exception ex) { Problem("Could not create the runtime prefab holder: " + ex.Message); return; }

        var identityType = XenonReflection.Type("Mirage.NetworkIdentity");
        var kept = 0;
        foreach (var prefab in prefabs)
        {
            if (prefab == null) continue;
            try
            {
                // activeSelf stays true under the inactive holder, so instances made from the template are active.
                if (!prefab.activeSelf) prefab.SetActive(true);
                prefab.transform.SetParent(root.transform, false);
                if (identityType != null)
                {
                    foreach (var identity in prefab.GetComponentsInChildren(identityType, true))
                    {
                        if (identity == null) continue;
                        if (!XenonReflection.TrySetMember(identity, "_hasSpawned", false))
                            Problem($"Could not reset NetworkIdentity state on cloned prefab '{prefab.name}'.");
                    }
                }
                kept++;
            }
            catch (Exception ex)
            {
                Problem($"Could not keep cloned prefab '{prefab.name}' alive across scene loads: {ex.Message}");
            }
        }
        int networkable;
        lock (_gate) networkable = _clientPrefabs.Count;
        _log.LogInfo($"[Xenon] Kept {kept} cloned prefab(s) alive across scene loads under inactive '{root.name}'; {networkable} cloned NetworkIdentity component(s) get unique prefab hashes.");
    }

    /// <summary>
    /// Called after the game registers its own prefabs on client/host start. Registers the cloned prefabs that are
    /// not UnitDefinition.unitPrefab entries (for example per-mount projectile prefabs) so remote clients can spawn
    /// them by prefab hash. Re-registering the same prefab is accepted by Mirage.
    /// </summary>
    public void RegisterClonePrefabs(object? clientObjectManager)
    {
        if (clientObjectManager == null) return;
        List<UnityEngine.Component> identities;
        lock (_gate) identities = _clientPrefabs.ToList();
        var sample = identities.FirstOrDefault(x => x != null);
        if (sample == null) return;
        var method = clientObjectManager.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => string.Equals(m.Name, "RegisterPrefab", StringComparison.Ordinal) &&
                                 m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsInstanceOfType(sample));
        if (method == null)
        {
            ProblemOnce("ClientObjectManager.RegisterPrefab(NetworkIdentity) was not found; cloned prefabs may not spawn on remote clients.");
            return;
        }
        var registered = 0;
        foreach (var identity in identities)
        {
            if (identity == null) continue;
            try
            {
                method.Invoke(clientObjectManager, new object[] { identity });
                registered++;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                ProblemOnce($"Could not register cloned prefab '{identity.name}' with the client object manager: {inner.Message}");
            }
        }
        _log.LogInfo($"[Xenon] Registered {registered}/{identities.Count} cloned prefab network identities with the client object manager.");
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

        SeedPrefabHashes(encyclopedia);
        _log.LogInfo("[Xenon] Applying mods to the game encyclopedia...");
        try
        {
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

            try { CreateMountsForNewMissiles(encyclopedia); }
            catch (Exception ex) { Problem("Loadout generation for new missiles failed: " + ex.Message); }

            try { ApplyWeaponHardpoints(encyclopedia); }
            catch (Exception ex) { Problem("Weapon hardpoint integration failed: " + ex.Message); }
        }
        finally
        {
            // Cloned prefabs live in the scene that loaded the encyclopedia; keep them alive before it unloads.
            PreserveRuntimePrefabs();
        }

        _log.LogInfo($"[Xenon] Encyclopedia ready: {_appliedOverrides} overrides applied, {NewEntriesRegistered} new entries registered, {_generatedWeaponMounts} loadout mounts generated for new missiles, {_workshopScenesApplied} workshop scenes applied (meshes {_workshopMeshesReplaced}, parts {_workshopPartsAdded}).");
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
            if (!(baseParameters is UnityEngine.Object baseParametersObject))
            {
                Problem($"{label}: base aircraft has no aircraftParameters; new aircraft was not registered.");
                return;
            }
            var parametersClone = UnityEngine.Object.Instantiate(baseParametersObject);
            if (parametersClone == null || !XenonReflection.TrySetMember(clone, "aircraftParameters", parametersClone))
            {
                Problem($"{label}: could not clone aircraftParameters; new aircraft was not registered.");
                return;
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
        UnityEngine.GameObject? registeredPrefab = null;
        var basePrefab = XenonReflection.GetMember(baseDef, "unitPrefab");
        if (basePrefab is UnityEngine.Object basePrefabObject)
        {
            var prefabClone = UnityEngine.Object.Instantiate(basePrefabObject);
            if (prefabClone is UnityEngine.GameObject prefabGo)
            {
                try { prefabGo.name = "Xenon_" + entry.Key + "_Prefab"; } catch { /* cosmetic */ }
                RebindDefinition(prefabGo, clone);
                TrackRuntimePrefab(prefabGo, "unit:" + mod.Id + ":" + entry.Key);
                registeredPrefab = prefabGo;
                if (!XenonReflection.TrySetMember(clone, "unitPrefab", prefabClone))
                {
                    Problem($"{label}: could not assign the cloned prefab; new {entry.Kind} was not registered.");
                    return;
                }
            }
            else
            {
                Problem($"{label}: base unitPrefab is not a GameObject; new {entry.Kind} was not registered.");
                return;
            }
        }
        else
        {
            Problem($"{label}: base entry has no unitPrefab; new {entry.Kind} was not registered.");
            return;
        }

        if (!RegistrationContainersReady(encyclopedia, listName, "Lookup", label, entry.Kind)) return;

        AddToList(encyclopedia, listName, clone);
        if (!AddToStaticLookup(encyclopedia, "Lookup", entry.Key, clone, label)) return;
        AddToIndexLookup(encyclopedia, clone, label);
        XenonReflection.InvokeMember(clone, "CacheMass");

        if (entry.Kind == XenKinds.Aircraft)
        {
            lock (_gate) _newAircraft.Add((entry, clone));
        }
        _registered.Add(entry.Kind + "|" + entry.Key);
        _log.LogInfo($"[Xenon] Registered new {entry.Kind} '{entry.Key}' ({entry.Name}){(ok ? "" : " with some skipped values")}.");
        TryApplyWorkshopScene(mod, entry, registeredPrefab, label);
        TryApplyWorkshopOrdnance(mod, entry, registeredPrefab, label);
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

    /// <summary>Rebinds MissileLauncher-style `missile` fields on a cloned mount prefab to a new MissileDefinition clone.</summary>
    private void RebindMissileReferences(UnityEngine.GameObject prefab, object missileDefinition)
    {
        try
        {
            foreach (var component in prefab.GetComponentsInChildren<UnityEngine.MonoBehaviour>(true))
            {
                if (component == null) continue;
                var field = XenonReflection.FindField(component.GetType(), "missile");
                if (field == null) continue;
                if (!field.FieldType.IsInstanceOfType(missileDefinition)) continue;
                try { field.SetValue(component, missileDefinition); } catch { /* keep the base reference */ }
            }
        }
        catch (Exception ex)
        {
            Problem("Could not rebind MissileLauncher.missile references: " + ex.Message);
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

        var baseInfo = XenonReflection.GetMember(baseMount, "info");
        if (!(baseInfo is UnityEngine.Object baseInfoObject))
        {
            Problem($"{label}: base weapon has no WeaponInfo; new weapon was not registered.");
            return;
        }
        var infoClone = UnityEngine.Object.Instantiate(baseInfoObject);
        if (infoClone == null || !XenonReflection.TrySetMember(clone, "info", infoClone))
        {
            Problem($"{label}: could not clone WeaponInfo; new weapon was not registered.");
            return;
        }

        // Hardpoint.SpawnMount instantiates WeaponMount.prefab and groups stations by the Weapon.info on that prefab,
        // so a new weapon needs its own prefab whose Weapon/Gun info points at the cloned WeaponInfo.
        var basePrefab = XenonReflection.GetMember(baseMount, "prefab");
        if (!(basePrefab is UnityEngine.Object basePrefabObject))
        {
            Problem($"{label}: base weapon has no prefab; new weapon was not registered.");
            return;
        }
        var prefabClone = UnityEngine.Object.Instantiate(basePrefabObject);
        if (!(prefabClone is UnityEngine.GameObject prefabGo))
        {
            Problem($"{label}: base weapon prefab is not a GameObject; new weapon was not registered.");
            return;
        }
        try { prefabGo.name = "Xenon_" + entry.Key + "_Prefab"; } catch { /* cosmetic */ }
        RebindInfo(prefabGo, infoClone);
        TrackRuntimePrefab(prefabGo, "weapon:" + mod.Id + ":" + entry.Key);
        if (!XenonReflection.TrySetMember(clone, "prefab", prefabClone))
        {
            Problem($"{label}: could not assign the cloned weapon prefab; new weapon was not registered.");
            return;
        }

        var ok = ApplyValues(clone, "mount.", entry.Values, label);
        var info = XenonReflection.GetMember(clone, "info");
        if (info == null) { Problem($"{label}: cloned WeaponInfo is null; new weapon was not registered."); return; }
        ok &= ApplyValues(info, "weapon.", entry.Values, label);

        // Ordnance mounts carry a projectile prefab with a Missile component. Clone that prefab too, point it at the
        // cloned WeaponInfo and at a matching new MissileDefinition clone when the same mod provides one.
        TryLinkProjectilePrefab(encyclopedia, mod, entry, baseInfo, info, prefabGo, label);

        // Gun ammo is read from the Gun component, not from mount.ammo. Mirror an explicit mount.ammo change.
        TryApplyGunAmmo(baseMount, info, prefabGo, baseInfo, entry, label);

        // WeaponMount.Initialize recomputes ammo, mountName, info, massPerRound and costPerRound from the prefab;
        // call it only on the clone, then put this entry's explicit mount.*/weapon.* values back on top.
        TryInitializeMount(clone, label);
        ReapplyWeaponValuesAfterInitialize(clone, entry.Values, label);

        if (!RegistrationContainersReady(encyclopedia, "weaponMounts", "WeaponLookup", label, XenKinds.Weapon)) return;

        AddToList(encyclopedia, "weaponMounts", clone);
        if (!AddToStaticLookup(encyclopedia, "WeaponLookup", entry.Key, clone, label)) return;
        AddToIndexLookup(encyclopedia, clone, label);
        lock (_gate) _newWeapons[entry.Key] = clone;
        _registered.Add(XenKinds.Weapon + "|" + entry.Key);
        _log.LogInfo($"[Xenon] Registered new weapon '{entry.Key}' ({entry.Name}){(ok ? "" : " with some skipped values")}.");
        TryApplyWorkshopScene(mod, entry, prefabGo, label);
        // The mount prefab may be a pylon without a Missile component; the linked projectile prefab is the real target.
        TryApplyWorkshopOrdnance(mod, entry, prefabGo, label, reportMissing: false);
        try
        {
            var currentInfo = XenonReflection.GetMember(clone, "info");
            var projectile = currentInfo == null ? null : XenonReflection.GetMember(currentInfo, "weaponPrefab") as UnityEngine.GameObject;
            if (projectile != null && !ReferenceEquals(projectile, prefabGo)) TryApplyWorkshopOrdnance(mod, entry, projectile, label + " (projectile)");
        }
        catch (Exception ex) { Problem($"{label}: could not apply workshop ordnance values to the projectile: {ex.Message}"); }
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

    private static UnityEngine.Component? FindDefinitionCarrier(UnityEngine.GameObject prefab, out FieldInfo? definitionField, out object? definition)
    {
        definitionField = null;
        definition = null;
        if (prefab == null) return null;
        try
        {
            foreach (var component in prefab.GetComponentsInChildren<UnityEngine.MonoBehaviour>(true))
            {
                if (component == null) continue;
                var field = XenonReflection.FindField(component.GetType(), "definition");
                if (field == null) continue;
                var value = field.GetValue(component);
                if (value == null) continue;
                definitionField = field;
                definition = value;
                return component;
            }
        }
        catch { /* treat as no definition carrier */ }
        return null;
    }

    private object? FindMatchingNewMissile(object encyclopedia, XenResolvedMod mod, string baseMissileKey, out string newKey)
    {
        newKey = string.Empty;
        if (string.IsNullOrWhiteSpace(baseMissileKey)) return null;
        var candidates = AllEntries()
            .Where(x => x.Entry.Kind == XenKinds.Missile && x.Entry.IsNew &&
                        string.Equals(x.Entry.BasedOn, baseMissileKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var (candidateMod, candidateEntry) in candidates)
            {
                var sameMod = ReferenceEquals(candidateMod, mod);
                if ((pass == 0) != sameMod) continue;
                if (!IsRegistered(XenKinds.Missile, candidateEntry.Key)) continue;
                var definition = FindByKey(encyclopedia, "missiles", candidateEntry.Key);
                if (definition == null) continue;
                newKey = candidateEntry.Key;
                return definition;
            }
        }
        return null;
    }

    private void TryLinkProjectilePrefab(object encyclopedia, XenResolvedMod mod, XenContentEntry entry, object? baseInfo, object? infoClone, UnityEngine.GameObject mountPrefabGo, string label)
    {
        if (baseInfo == null || infoClone == null) return;
        try
        {
            var baseProjectile = XenonReflection.GetMember(baseInfo, "weaponPrefab") as UnityEngine.GameObject;
            if (baseProjectile == null) return;
            var carrier = FindDefinitionCarrier(baseProjectile, out _, out var baseDefinition);
            if (carrier == null || baseDefinition == null) return; // gun-type mount: no projectile definition

            var projectileClone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseProjectile);
            if (!(projectileClone is UnityEngine.GameObject projectileGo))
            {
                Problem($"{label}: cloned projectile prefab is not a GameObject; base projectile is kept.");
                return;
            }
            try { projectileGo.name = "Xenon_" + entry.Key + "_Projectile"; } catch { /* cosmetic */ }
            RebindInfo(projectileGo, infoClone);
            TrackRuntimePrefab(projectileGo, "projectile:" + mod.Id + ":" + entry.Key);

            var baseDefKey = XenonReflection.StringMember(baseDefinition, "jsonKey");
            var newMissile = FindMatchingNewMissile(encyclopedia, mod, baseDefKey, out var newKey);
            if (newMissile != null)
            {
                RebindDefinition(projectileGo, newMissile);
                RebindMissileReferences(mountPrefabGo, newMissile);
            }

            if (!XenonReflection.TrySetMember(infoClone, "weaponPrefab", projectileClone))
            {
                Problem($"{label}: could not point WeaponInfo.weaponPrefab at the cloned projectile prefab; base projectile is kept.");
                return;
            }

            lock (_gate) _projectilePrefabsCloned++;
            if (newMissile != null)
                _log.LogInfo($"[Xenon] {label}: cloned projectile prefab '{baseProjectile.name}' and linked it to new missile definition '{newKey}' (base '{baseDefKey}'). Missile blastYield/pierceDamage are kept from the base prefab.");
            else
                _log.LogInfo($"[Xenon] {label}: cloned projectile prefab '{baseProjectile.name}' with the cloned WeaponInfo; it keeps the base missile definition '{baseDefKey}' because no new missile entry matches that base.");
        }
        catch (Exception ex)
        {
            Problem($"{label}: could not clone/link projectile prefab: {ex.Message}");
        }
    }

    private void TryApplyGunAmmo(object baseMount, object? info, UnityEngine.GameObject prefabGo, object? baseInfo, XenContentEntry entry, string label)
    {
        if (entry.Values == null || !entry.Values.TryGetValue("mount.ammo", out var ammoValue)) return;
        if (!TryInt(ammoValue, out var targetAmmo) || targetAmmo <= 0) return;
        var isGun = (info != null && XenonReflection.GetMember(info, "gun") is bool gun && gun) ||
                    (baseInfo != null && XenonReflection.GetMember(baseInfo, "gun") is bool baseGun && baseGun);
        if (!isGun) return;
        var baseAmmo = GetInt(XenonReflection.GetMember(baseMount, "ammo"));
        if (targetAmmo == baseAmmo) return;
        try
        {
            var components = prefabGo.GetComponentsInChildren<UnityEngine.MonoBehaviour>(true)
                .Where(c => c != null && XenonReflection.FindField(c.GetType(), "magazineCapacity") != null && XenonReflection.FindField(c.GetType(), "magazines") != null)
                .ToList();
            if (components.Count == 0)
            {
                Problem($"{label}: mount.ammo is {targetAmmo} but the cloned gun prefab has no Gun component with magazineCapacity/magazines; gun ammo was not changed.");
                return;
            }
            foreach (var gunComponent in components)
            {
                var capacity = GetInt(XenonReflection.GetMember(gunComponent, "magazineCapacity"));
                if (capacity <= 0)
                {
                    capacity = targetAmmo;
                    if (!XenonReflection.TrySetMember(gunComponent, "magazineCapacity", capacity))
                        Problem($"{label}: could not set Gun.magazineCapacity.");
                }
                var magazines = Math.Max(1, (targetAmmo + capacity - 1) / capacity);
                if (!XenonReflection.TrySetMember(gunComponent, "magazines", magazines))
                {
                    Problem($"{label}: could not set Gun.magazines for mount.ammo {targetAmmo}.");
                    continue;
                }
                var maxMagazines = GetInt(XenonReflection.GetMember(gunComponent, "maxMagazines"));
                if (maxMagazines < magazines) XenonReflection.TrySetMember(gunComponent, "maxMagazines", magazines);
            }
            _log.LogInfo($"[Xenon] {label}: mirrored mount.ammo {targetAmmo} (base {baseAmmo}) into Gun magazine fields on {components.Count} component(s).");
        }
        catch (Exception ex)
        {
            Problem($"{label}: could not update Gun ammo fields: {ex.Message}");
        }
    }

    /// <summary>Puts the entry's explicit mount.* and weapon.* values back after WeaponMount.Initialize() rescans the prefab.</summary>
    private void ReapplyWeaponValuesAfterInitialize(object mount, SortedDictionary<string, JsonElement> values, string label)
    {
        try
        {
            ApplyValues(mount, "mount.", values, label);
            var info = XenonReflection.GetMember(mount, "info");
            if (info != null) ApplyValues(info, "weapon.", values, label);
        }
        catch (Exception ex)
        {
            Problem($"{label}: could not re-apply mount/weapon values after Initialize(): {ex.Message}");
        }
    }

    /// <summary>
    /// Applies optional 3D workshop ordnance values to a cloned prefab: Missile.blastYield (kg TNT) and
    /// Missile.pierceDamage, the real values the game reads. Never touches vanilla prefabs. Unverified in game.
    /// </summary>
    private void TryApplyWorkshopOrdnance(XenResolvedMod mod, XenContentEntry entry, UnityEngine.GameObject? prefab, string label, bool reportMissing = true)
    {
        if (prefab == null) return;
        var assets = GetWorkshopAssetsCached(mod, entry);
        var ordnance = assets?.Scene?.Ordnance;
        if (ordnance == null || (ordnance.BlastYield <= 0f && ordnance.PierceDamage <= 0f)) return;
        try
        {
            var components = prefab.GetComponentsInChildren<UnityEngine.MonoBehaviour>(true)
                .Where(c => c != null && (XenonReflection.FindField(c.GetType(), "blastYield") != null || XenonReflection.FindField(c.GetType(), "pierceDamage") != null))
                .ToList();
            if (components.Count == 0)
            {
                if (reportMissing) Problem($"{label}: workshop ordnance values are set but the prefab has no component with blastYield/pierceDamage; values were not applied.");
                return;
            }
            var applied = 0;
            foreach (var component in components)
            {
                if (ordnance.BlastYield > 0f && XenonReflection.FindField(component.GetType(), "blastYield") != null)
                {
                    if (XenonReflection.TrySetMember(component, "blastYield", ordnance.BlastYield)) applied++;
                    else Problem($"{label}: could not set Missile.blastYield to {ordnance.BlastYield}.");
                }
                if (ordnance.PierceDamage > 0f && XenonReflection.FindField(component.GetType(), "pierceDamage") != null)
                {
                    if (XenonReflection.TrySetMember(component, "pierceDamage", ordnance.PierceDamage)) applied++;
                    else Problem($"{label}: could not set Missile.pierceDamage to {ordnance.PierceDamage}.");
                }
            }
            if (applied > 0)
            {
                lock (_gate) _workshopOrdnanceApplied++;
                _log.LogInfo($"[Xenon] {label}: applied workshop ordnance values (blastYield {ordnance.BlastYield}, pierceDamage {ordnance.PierceDamage}) on {components.Count} component(s).");
            }
        }
        catch (Exception ex)
        {
            Problem($"{label}: could not apply workshop ordnance values: {ex.Message}");
        }
    }

    private void TryInitializeMount(object mount, string label)
    {
        try
        {
            var method = mount.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => string.Equals(m.Name, "Initialize", StringComparison.OrdinalIgnoreCase) && m.GetParameters().Length == 0);
            if (method == null) return;
            method.Invoke(mount, null);
            _log.LogInfo($"[Xenon] {label}: called Initialize() on the cloned mount.");
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
            Problem($"{label}: cloned mount Initialize() failed; cloned fields are kept: {inner.Message}");
        }
    }

    private static bool TryInt(JsonElement value, out int result)
    {
        result = 0;
        try
        {
            if (value.ValueKind == JsonValueKind.Number)
            {
                if (value.TryGetInt32(out result)) return true;
                result = (int)Math.Round(value.GetDouble());
                return true;
            }
            if (value.ValueKind == JsonValueKind.String)
                return int.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out result);
        }
        catch { /* not a number */ }
        return false;
    }

    private static int GetInt(object? value)
    {
        if (value == null) return 0;
        try
        {
            if (value is int i) return i;
            if (value is float f) return (int)Math.Round(f);
            if (value is double d) return (int)Math.Round(d);
            if (value is long l) return (int)l;
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return 0; }
    }

    private void AddToList(object encyclopedia, string listName, object item)
    {
        var list = XenonReflection.GetMember(encyclopedia, listName);
        if (list is IList ilist) { ilist.Add(item); return; }
        Problem($"Encyclopedia list '{listName}' is missing or not a list.");
    }

    private bool RegistrationContainersReady(object encyclopedia, string listName, string lookupName, string label, string kind)
    {
        var ok = true;
        if (!(XenonReflection.GetMember(encyclopedia, listName) is IList))
        {
            Problem($"{label}: Encyclopedia.{listName} is missing; new {kind} was not registered.");
            ok = false;
        }
        if (XenonReflection.GetStaticMember(encyclopedia.GetType(), lookupName) == null)
        {
            Problem($"{label}: Encyclopedia.{lookupName} is missing; new {kind} was not registered.");
            ok = false;
        }
        if (!(XenonReflection.GetMember(encyclopedia, "IndexLookup") is IList))
        {
            Problem($"{label}: Encyclopedia.IndexLookup is missing; new {kind} was not registered.");
            ok = false;
        }
        return ok;
    }

    private bool AddToStaticLookup(object encyclopedia, string lookupName, string key, object item, string label)
    {
        var lookup = XenonReflection.GetStaticMember(encyclopedia.GetType(), lookupName);
        if (lookup == null) { Problem($"{label}: Encyclopedia.{lookupName} is missing."); return false; }
        try
        {
            var indexer = lookup.GetType().GetProperty("Item");
            if (indexer != null && indexer.CanWrite && indexer.PropertyType.IsInstanceOfType(item))
            {
                indexer.SetValue(lookup, item, new object[] { key });
                return true;
            }
            var add = lookup.GetType().GetMethods().FirstOrDefault(m =>
            {
                if (m.Name != "Add") return false;
                var parameters = m.GetParameters();
                return parameters.Length == 2 && parameters[0].ParameterType == typeof(string) && parameters[1].ParameterType.IsInstanceOfType(item);
            });
            if (add == null) { Problem($"{label}: no usable Add method on Encyclopedia.{lookupName}."); return false; }
            add.Invoke(lookup, new[] { key, item });
            return true;
        }
        catch (Exception ex)
        {
            Problem($"{label}: could not add to Encyclopedia.{lookupName}: {ex.Message}");
            return false;
        }
    }

    private void AddToIndexLookup(object encyclopedia, object item, string label)
    {
        var indexList = XenonReflection.GetMember(encyclopedia, "IndexLookup") as IList;
        if (indexList == null) { Problem($"{label}: Encyclopedia.IndexLookup is missing."); return; }
        try
        {
            var interfaceType = XenonReflection.Type("INetworkDefinition");
            var property = interfaceType?.GetProperty("LookupIndex");
            if (property != null && property.CanWrite) property.SetValue(item, (int?)indexList.Count, null);
            else Problem($"{label}: LookupIndex could not be set on {item.GetType().Name}.");
        }
        catch (Exception ex) { Problem($"{label}: LookupIndex was not set: {ex.Message}"); }
        indexList.Add(item);
    }

    private void CreateMountsForNewMissiles(object encyclopedia)
    {
        var newMissiles = AllEntries().Where(x => x.Entry.Kind == XenKinds.Missile && x.Entry.IsNew).ToList();
        if (newMissiles.Count == 0) return;
        if (!(XenonReflection.GetMember(encyclopedia, "weaponMounts") is IList))
        {
            Problem("Encyclopedia.weaponMounts is missing; loadout mounts for new missiles were not created.");
            return;
        }

        // Snapshot the vanilla mounts that fire each projectile definition before any generated mount is added.
        var byDefinition = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mount in XenonReflection.Enumerate(XenonReflection.GetMember(encyclopedia, "weaponMounts")).ToList())
        {
            var definitionKey = GetMountProjectileDefinitionKey(mount);
            if (string.IsNullOrEmpty(definitionKey)) continue;
            if (!byDefinition.TryGetValue(definitionKey, out var list))
            {
                list = new List<object>();
                byDefinition[definitionKey] = list;
            }
            list.Add(mount);
        }

        foreach (var (mod, entry) in newMissiles)
        {
            var label = mod.Id + "/" + entry.Id;
            if (!IsRegistered(XenKinds.Missile, entry.Key)) continue;
            var definitionClone = FindByKey(encyclopedia, "missiles", entry.Key);
            if (definitionClone == null) continue;
            if (!byDefinition.TryGetValue(entry.BasedOn, out var baseList) || baseList.Count == 0)
            {
                _log.LogInfo($"[Xenon] {label}: no vanilla weapon mount fires missile definition '{entry.BasedOn}'; no loadout mounts were generated.");
                continue;
            }

            const int cap = 8;
            var created = 0;
            foreach (var baseMount in baseList)
            {
                if (created >= cap)
                {
                    Problem($"{label}: more than {cap} vanilla mounts fire '{entry.BasedOn}'; extra loadout mounts for new missile '{entry.Key}' were skipped.");
                    break;
                }
                var baseKey = XenonReflection.StringMember(baseMount, "jsonKey");
                if (string.IsNullOrEmpty(baseKey)) continue;
                var newKey = MakeGeneratedWeaponKey(encyclopedia, entry.Key, baseKey);
                var mountClone = TryCreateLinkedWeaponClone(encyclopedia, baseMount, newKey, definitionClone, label);
                if (mountClone == null) continue;
                lock (_gate)
                {
                    _newWeapons[newKey] = mountClone;
                    _generatedWeapons.Add((entry, newKey, baseKey));
                    _generatedWeaponMounts++;
                }
                _registered.Add(XenKinds.Weapon + "|" + newKey);
                _log.LogInfo($"[Xenon] {label}: generated loadout mount '{newKey}' for new missile '{entry.Key}' from base mount '{baseKey}'.");
                try
                {
                    var linkedInfo = XenonReflection.GetMember(mountClone, "info");
                    var linkedProjectile = XenonReflection.GetMember(linkedInfo, "weaponPrefab") as UnityEngine.GameObject;
                    if (linkedProjectile != null)
                    {
                        TryApplyWorkshopScene(mod, entry, linkedProjectile, label + " (projectile)");
                        TryApplyWorkshopOrdnance(mod, entry, linkedProjectile, label + " (projectile)");
                    }
                }
                catch (Exception ex)
                {
                    Problem($"{label}: could not apply workshop scene to generated projectile prefab: {ex.Message}");
                }
                created++;
            }
        }
    }

    private static string GetMountProjectileDefinitionKey(object mount)
    {
        try
        {
            var info = XenonReflection.GetMember(mount, "info");
            var projectile = XenonReflection.GetMember(info, "weaponPrefab") as UnityEngine.GameObject;
            if (projectile == null) return string.Empty;
            var carrier = FindDefinitionCarrier(projectile, out _, out var definition);
            if (carrier == null || definition == null) return string.Empty;
            return XenonReflection.StringMember(definition, "jsonKey");
        }
        catch { return string.Empty; }
    }

    /// <summary>
    /// Builds a complete clone chain for a new missile definition: WeaponMount, WeaponInfo, mount prefab and
    /// projectile prefab, linked to the new MissileDefinition. Registers the clone in the encyclopedia lookups.
    /// </summary>
    private object? TryCreateLinkedWeaponClone(object encyclopedia, object baseMount, string newKey, object definitionClone, string label)
    {
        var baseKey = XenonReflection.StringMember(baseMount, "jsonKey");
        try
        {
            var baseInfo = XenonReflection.GetMember(baseMount, "info");
            if (!(baseInfo is UnityEngine.Object baseInfoObject))
            {
                Problem($"{label}: base mount '{baseKey}' has no WeaponInfo; generated loadout mount '{newKey}' was skipped.");
                return null;
            }
            var basePrefab = XenonReflection.GetMember(baseMount, "prefab");
            if (!(basePrefab is UnityEngine.Object basePrefabObject))
            {
                Problem($"{label}: base mount '{baseKey}' has no prefab; generated loadout mount '{newKey}' was skipped.");
                return null;
            }
            var baseProjectile = XenonReflection.GetMember(baseInfo, "weaponPrefab") as UnityEngine.GameObject;
            if (baseProjectile == null)
            {
                Problem($"{label}: base mount '{baseKey}' has no projectile prefab; generated loadout mount '{newKey}' was skipped.");
                return null;
            }
            var baseDefinition = FindDefinitionCarrier(baseProjectile, out _, out var oldDefinition) == null ? null : oldDefinition;
            if (baseDefinition == null)
            {
                Problem($"{label}: base projectile prefab for mount '{baseKey}' has no Missile definition component; generated loadout mount '{newKey}' was skipped.");
                return null;
            }

            var mountClone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseMount);
            var infoClone = UnityEngine.Object.Instantiate(baseInfoObject);
            var mountPrefabClone = UnityEngine.Object.Instantiate(basePrefabObject);
            var projectileClone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseProjectile);
            if (mountClone == null || infoClone == null || !(mountPrefabClone is UnityEngine.GameObject mountPrefabGo) || !(projectileClone is UnityEngine.GameObject projectileGo))
            {
                Problem($"{label}: could not clone the mount chain for generated mount '{newKey}'.");
                return null;
            }
            try
            {
                mountClone.name = "Xenon_" + newKey;
                mountPrefabGo.name = "Xenon_" + newKey + "_Prefab";
                projectileGo.name = "Xenon_" + newKey + "_Projectile";
            }
            catch { /* cosmetic */ }

            RebindDefinition(projectileGo, definitionClone);
            RebindMissileReferences(mountPrefabGo, definitionClone);
            RebindInfo(projectileGo, infoClone);
            RebindInfo(mountPrefabGo, infoClone);
            TrackRuntimePrefab(mountPrefabGo, "generated:" + newKey + ":mount");
            TrackRuntimePrefab(projectileGo, "generated:" + newKey + ":projectile");
            if (!XenonReflection.TrySetMember(infoClone, "weaponPrefab", projectileClone) ||
                !XenonReflection.TrySetMember(mountClone, "info", infoClone) ||
                !XenonReflection.TrySetMember(mountClone, "prefab", mountPrefabClone))
            {
                Problem($"{label}: could not wire the cloned info/prefab for generated mount '{newKey}'.");
                return null;
            }
            if (!XenonReflection.TrySetMember(mountClone, "jsonKey", newKey))
            {
                Problem($"{label}: could not set jsonKey on generated mount '{newKey}'.");
                return null;
            }

            TryInitializeMount(mountClone, label);
            XenonReflection.TrySetMember(mountClone, "jsonKey", newKey);

            if (!RegistrationContainersReady(encyclopedia, "weaponMounts", "WeaponLookup", label, XenKinds.Weapon)) return null;
            AddToList(encyclopedia, "weaponMounts", mountClone);
            if (!AddToStaticLookup(encyclopedia, "WeaponLookup", newKey, mountClone, label)) return null;
            AddToIndexLookup(encyclopedia, mountClone, label);
            lock (_gate) _projectilePrefabsCloned++;
            return mountClone;
        }
        catch (Exception ex)
        {
            Problem($"{label}: generated loadout mount '{newKey}' failed: {ex.Message}");
            return null;
        }
    }

    private string MakeGeneratedWeaponKey(object encyclopedia, string missileKey, string baseMountKey)
    {
        var clean = new string((baseMountKey ?? string.Empty).Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' ? c : '_').ToArray());
        if (clean.Length == 0) clean = "mount";
        var stem = missileKey + "_" + clean;
        if (stem.Length > 56) stem = stem.Substring(0, 56);
        var candidate = stem;
        var n = 2;
        while (FindByKey(encyclopedia, "weaponMounts", candidate) != null || _registered.Contains(XenKinds.Weapon + "|" + candidate))
        {
            var suffix = "_" + n++;
            var cut = stem.Length + suffix.Length > 64 ? 64 - suffix.Length : stem.Length;
            candidate = stem.Substring(0, cut) + suffix;
        }
        return candidate;
    }

    private void ApplyWeaponHardpoints(object encyclopedia)
    {
        var aircraft = XenonReflection.Enumerate(XenonReflection.GetMember(encyclopedia, "aircraft")).ToList();
        var placements = new List<(string Label, object Mount, object? BaseMount, XenIntegration Integration)>();
        foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == XenKinds.Weapon && x.Entry.IsNew).ToList())
        {
            object? mount;
            lock (_gate) _newWeapons.TryGetValue(entry.Key, out mount);
            if (mount == null) continue;
            placements.Add((mod.Id + "/" + entry.Id, mount, FindByKey(encyclopedia, "weaponMounts", entry.BasedOn), entry.Integration ?? new XenIntegration()));
        }
        List<(XenContentEntry SourceEntry, string NewKey, string BaseMountKey)> generated;
        lock (_gate) generated = _generatedWeapons.ToList();
        foreach (var link in generated)
        {
            object? mount;
            lock (_gate) _newWeapons.TryGetValue(link.NewKey, out mount);
            if (mount == null) continue;
            placements.Add((link.SourceEntry.Id + "->" + link.NewKey, mount, FindByKey(encyclopedia, "weaponMounts", link.BaseMountKey), link.SourceEntry.Integration ?? new XenIntegration()));
        }
        foreach (var placement in placements)
            PlaceWeaponOnHardpoints(aircraft, placement.Label, placement.Mount, placement.BaseMount, placement.Integration);
    }

    private void PlaceWeaponOnHardpoints(List<object> aircraft, string label, object mount, object? baseMount, XenIntegration integration)
    {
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
                if (!XenonReflection.TrySetMember(hangar, "availableAircraft", replacement))
                {
                    Problem("Could not replace Hangar.availableAircraft.");
                    return;
                }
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
                var pendingMaps = new List<(XenContentEntry Entry, bool ValuesOk)>();
                foreach (var (mod, entry) in AllEntries().Where(x => x.Entry.Kind == XenKinds.Map && x.Entry.IsNew).ToList())
                {
                    var label = mod.Id + "/" + entry.Id;
                    if (maps.Any(m => string.Equals(GetMapKey(m), entry.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        // A second OnEnable pass sees our own already registered map; anything else is a collision.
                        if (!_registered.Contains("map|" + entry.Key))
                            Problem($"{label}: a map with key '{entry.Key}' already exists.");
                        continue;
                    }
                    var baseDetails = maps.FirstOrDefault(m => MapMatches(m, entry.BasedOn));
                    if (baseDetails == null) { Problem($"{label}: base map '{entry.BasedOn}' was not found; cannot create '{entry.Key}'."); continue; }
                    var clone = UnityEngine.Object.Instantiate((UnityEngine.Object)baseDetails);
                    if (clone == null) { Problem($"{label}: Instantiate returned null."); continue; }
                    try { clone.name = "Xenon_Map_" + entry.Key; } catch { /* cosmetic */ }

                    if (!SetMapKey(clone, entry.Key))
                    {
                        Problem($"{label}: could not set MapDetails.JsonKey; new map '{entry.Key}' was not registered.");
                        continue;
                    }
                    var ok = true;
                    foreach (var pair in entry.Values)
                    {
                        if (!pair.Key.StartsWith("map.", StringComparison.Ordinal) || pair.Key == "map.jsonKeyPath") continue;
                        if (!XenonReflection.TrySetPath(clone, pair.Key.Substring("map.".Length), pair.Value, out var error)) { ok = false; Problem($"{label}: {pair.Key}: {error}"); }
                    }

                    // Optional workshop map asset: only accept safe Assets/ scene paths; reject traversal or unknown roots.
                    var workshopMap = GetWorkshopMapInfo(mod, entry, label);
                    if (workshopMap != null)
                    {
                        if (!string.IsNullOrWhiteSpace(workshopMap.RootScene) && entry.Values.ContainsKey("map.rootScene"))
                        {
                            _log.LogInfo($"[Xenon] {label}: entry map.rootScene is the authority; workshop root scene '{workshopMap.RootScene}' was not applied.");
                        }
                        else if (!string.IsNullOrWhiteSpace(workshopMap.RootScene))
                        {
                            if (IsSafeScenePath(workshopMap.RootScene))
                            {
                                if (!XenonReflection.TrySetPath(clone, "map.rootScene", XenValue.From(workshopMap.RootScene), out var rootError))
                                { ok = false; Problem($"{label}: workshop map.rootScene: {rootError}"); }
                                else _log.LogInfo($"[Xenon] {label}: applied workshop root scene '{workshopMap.RootScene}' to new map '{entry.Key}'.");
                            }
                            else Problem($"{label}: workshop map root scene '{workshopMap.RootScene}' is not a safe Assets/ path; ignored.");
                        }
                        if (!string.IsNullOrWhiteSpace(workshopMap.TerrainScene) && entry.Values.ContainsKey("map.additiveScene"))
                        {
                            _log.LogInfo($"[Xenon] {label}: entry map.additiveScene is the authority; workshop additive scene '{workshopMap.TerrainScene}' was not applied.");
                        }
                        else if (!string.IsNullOrWhiteSpace(workshopMap.TerrainScene))
                        {
                            if (IsSafeScenePath(workshopMap.TerrainScene))
                            {
                                if (!XenonReflection.TrySetPath(clone, "map.additiveScene", XenValue.From(workshopMap.TerrainScene), out var sceneError))
                                { ok = false; Problem($"{label}: workshop map.additiveScene: {sceneError}"); }
                                else _log.LogInfo($"[Xenon] {label}: applied workshop additive scene '{workshopMap.TerrainScene}' to new map '{entry.Key}'.");
                            }
                            else Problem($"{label}: workshop map additive scene '{workshopMap.TerrainScene}' is not a safe Assets/ path; ignored.");
                        }
                    }
                    maps.Add(clone);
                    changed = true;
                    pendingMaps.Add((entry, ok));
                }

                if (changed)
                {
                    var replacement = Array.CreateInstance(elementType, maps.Count);
                    for (var i = 0; i < maps.Count; i++) replacement.SetValue(maps[i], i);
                    if (!XenonReflection.TrySetMember(mapLoader, "Maps", replacement))
                    {
                        Problem("Could not replace MapLoader.Maps; new maps were not registered.");
                        return;
                    }
                    foreach (var pending in pendingMaps)
                    {
                        var entry = pending.Entry;
                        _mapsRegistered++;
                        _registered.Add("map|" + entry.Key);
                        _log.LogInfo($"[Xenon] Registered new map '{entry.Key}' ({entry.Name}) from base '{entry.BasedOn}'{(pending.ValuesOk ? "" : " with some skipped values")}.");
                    }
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

                // Workshop map asset fallback: only fields the entry values do not already set.
                var workshopMap = GetWorkshopMapInfo(mod, entry, label);
                if (workshopMap != null)
                {
                    if (!entry.Values.ContainsKey("settings.latitude") && workshopMap.Latitude != 0f)
                    {
                        any = true;
                        if (!XenonReflection.TrySetPath(mapSettings, "latitude", XenValue.From(workshopMap.Latitude), out var latError)) { ok = false; Problem($"{label}: workshop map latitude: {latError}"); }
                        else _log.LogInfo($"[Xenon] {label}: applied workshop latitude {workshopMap.Latitude} to map '{key}'.");
                    }
                    if (!entry.Values.ContainsKey("settings.mapSize.x") && workshopMap.MapSizeX > 0f)
                    {
                        any = true;
                        if (!XenonReflection.TrySetPath(mapSettings, "mapSize.x", XenValue.From(workshopMap.MapSizeX), out var sizeXError)) { ok = false; Problem($"{label}: workshop map mapSize.x: {sizeXError}"); }
                    }
                    if (!entry.Values.ContainsKey("settings.mapSize.y") && workshopMap.MapSizeY > 0f)
                    {
                        any = true;
                        if (!XenonReflection.TrySetPath(mapSettings, "mapSize.y", XenValue.From(workshopMap.MapSizeY), out var sizeYError)) { ok = false; Problem($"{label}: workshop map mapSize.y: {sizeYError}"); }
                    }
                }
                if (any && ok)
                {
                    _mapOverridesApplied++;
                    _log.LogInfo($"[Xenon] Applied map settings from '{entry.Id}' to map '{key}'.");
                }
            }
        }
    }

    // ------------------------------------------------------------------ 3D workshop assets

    internal WorkshopEntryAssets? GetWorkshopAssetsCached(XenResolvedMod mod, XenContentEntry entry)
    {
        if (mod?.Package == null || entry == null) return null;
        var key = mod.Id + "/" + entry.Id;
        lock (_gate)
        {
            if (_workshopCache.TryGetValue(key, out var cached)) return cached;
        }
        WorkshopEntryAssets? assets = null;
        if (WorkshopAssetReader.HasWorkshopAssets(entry))
        {
            try { assets = WorkshopAssetReader.Read(entry, mod.Package); }
            catch (Exception ex)
            {
                assets = new WorkshopEntryAssets { EntryId = entry.Id };
                assets.Errors.Add("Could not read workshop assets: " + ex.Message);
            }
        }
        lock (_gate) _workshopCache[key] = assets;
        return assets;
    }

    private void ReportWorkshopErrors(XenResolvedMod mod, XenContentEntry entry, WorkshopEntryAssets assets, string label)
    {
        var key = mod.Id + "/" + entry.Id;
        lock (_gate)
        {
            if (!_workshopReported.Add(key)) return;
        }
        foreach (var error in assets.Errors) Problem($"{label}: {error}");
    }

    private void TryApplyWorkshopScene(XenResolvedMod mod, XenContentEntry entry, UnityEngine.GameObject? prefab, string label)
    {
        if (prefab == null) return;
        var assets = GetWorkshopAssetsCached(mod, entry);
        if (assets == null) return;
        ReportWorkshopErrors(mod, entry, assets, label);
        if (assets.Scene == null) return;
        try
        {
            var result = WorkshopRuntime.Apply(prefab, assets, entry.Kind, label, Problem, _log.LogInfo);
            if (!result.Applied) return;
            lock (_gate)
            {
                _workshopScenesApplied++;
                _workshopMeshesReplaced += result.MeshesReplaced;
                _workshopPartsAdded += result.PartsAdded;
                _workshopMaterialsRecolored += result.MaterialsRecolored;
            }
            _log.LogInfo($"[Xenon] {label}: workshop scene applied: {result.MeshesReplaced} mesh(es) replaced, {result.MaterialsRecolored} material(s) recoloured, {result.PartsAdded} part marker(s) added.");
        }
        catch (Exception ex)
        {
            Problem($"{label}: workshop scene failed: {ex.Message}");
        }
    }

    /// <summary>Menu helper: describes the workshop assets attached to an entry, or null when it has none. Never throws.</summary>
    public string? GetWorkshopSummary(XenResolvedMod mod, XenContentEntry entry)
    {
        try
        {
            var assets = GetWorkshopAssetsCached(mod, entry);
            if (assets == null) return null;
            if (assets.Scene == null)
                return assets.Errors.Count > 0 ? "workshop assets unreadable: " + assets.Errors[0] : null;
            var scene = assets.Scene;
            var parts = scene.Parts?.Count(p => p != null && p.Visible) ?? 0;
            var hardpoints = scene.Hardpoints?.Count ?? 0;
            var colours = scene.MaterialColors?.Count ?? 0;
            var text = $"mesh '{scene.MeshName}' ({scene.MeshSource}), {parts} part(s), {hardpoints} hardpoint(s), {colours} colour(s)";
            if (scene.Map != null) text += $"; map preview {scene.Map.MapSizeX:0}x{scene.Map.MapSizeY:0} m, latitude {scene.Map.Latitude:0.#}";
            if (assets.Errors.Count > 0) text += $" ({assets.Errors.Count} asset warning(s))";
            return text;
        }
        catch { return null; }
    }

    private WorkshopMapAsset? GetWorkshopMapInfo(XenResolvedMod mod, XenContentEntry entry, string label)
    {
        var assets = GetWorkshopAssetsCached(mod, entry);
        if (assets == null) return null;
        ReportWorkshopErrors(mod, entry, assets, label);
        return assets.Scene?.Map;
    }

    private static bool IsSafeScenePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path!.Replace('\\', '/');
        return p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !p.Contains("..");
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
