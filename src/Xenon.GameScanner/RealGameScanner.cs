using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.GameScanner;

/// <summary>
/// Read-only scanner for an installed Nuclear Option 0.35 copy. It reads resources.assets and the map level files
/// with AssetsTools.NET and never writes to the game folder. Asset field names come from the game binaries;
/// see docs/GAME-NOTES.md for what was observed on 0.35.4.
/// </summary>
public sealed class RealGameScanner : IGameScanner
{
    private const int MonoBehaviourTypeId = 114;
    private static readonly Regex LevelFilePattern = new(@"^level(\d+)$", RegexOptions.CultureInvariant);
    private static readonly string[] MapLoaderMaps = { "Maps" };

    public string Name => "AssetsTools.NET (read-only)";

    public Task<GameCatalog> ScanAsync(GameInstall install, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Scan(install, progress, cancellationToken), cancellationToken);
    }

    private GameCatalog Scan(GameInstall install, IProgress<string>? progress, CancellationToken ct)
    {
        if (install == null || !install.IsValid) throw new InvalidOperationException("The game install is not valid.");
        var resourcesPath = Path.Combine(install.DataDirectory, "resources.assets");
        if (!File.Exists(resourcesPath)) throw new FileNotFoundException("resources.assets was not found. Xenon needs a complete Nuclear Option install.", resourcesPath);

        var catalog = new GameCatalog
        {
            GameVersion = install.GameVersion,
            UnityVersion = install.UnityVersion,
            BuildHash = install.BuildHash,
            Reader = Name,
            ScannedAtUtc = DateTime.UtcNow
        };

        var manager = new AssetsManager();
        try
        {
            using (var packageStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("classdata.tpk"))
            {
                if (packageStream == null) throw new InvalidOperationException("Embedded classdata.tpk is missing.");
                manager.LoadClassPackage(packageStream);
            }
            manager.UseMonoTemplateFieldCache = true;
            manager.MonoTempGenerator = new MonoCecilTempGenerator(install.ManagedDirectory);

            progress?.Report("Opening resources.assets (read-only)...");
            var resources = manager.LoadAssetsFile(resourcesPath, true);
            manager.LoadClassDatabaseFromPackage(resources.file.Metadata.UnityVersion);

            var classCache = new Dictionary<string, string>(StringComparer.Ordinal);
            var work = new ScanWork(catalog, manager, resources, install.DataDirectory, progress, ct);

            progress?.Report("Scanning definitions, weapons and map list...");
            ScanResources(work, classCache);
            ct.ThrowIfCancellationRequested();

            ScanLevels(work, classCache);
            ct.ThrowIfCancellationRequested();

            FinishCatalog(catalog);
        }
        finally
        {
            try { manager.UnloadAllAssetsFiles(true); } catch { /* read-only cleanup */ }
        }
        return catalog;
    }

    // ------------------------------------------------------------------ resources.assets

    private static void ScanResources(ScanWork work, Dictionary<string, string> classCache)
    {
        var am = work.Manager;
        var res = work.Resources;
        var catalog = work.Catalog;
        var infos = res.file.Metadata.AssetInfos;
        var total = infos.Count;
        var processed = 0;
        var lastReport = 0;

        foreach (var info in infos)
        {
            work.Ct.ThrowIfCancellationRequested();
            processed++;
            if (processed - lastReport >= 4000)
            {
                lastReport = processed;
                work.Progress?.Report($"Scanning resources.assets... {processed}/{total}");
            }
            if (info.TypeId != MonoBehaviourTypeId) continue;

            AssetTypeValueField bf;
            try { bf = am.GetBaseField(res, info); }
            catch { continue; }
            if (bf == null) continue;

            var cls = ClassName(am, res, bf, classCache);
            switch (cls)
            {
                case "AircraftDefinition": AddAircraft(work, bf); break;
                case "MissileDefinition": AddUnit(work, bf, XenKinds.Missile); break;
                case "VehicleDefinition": AddUnit(work, bf, XenKinds.Vehicle); break;
                case "WeaponMount": AddWeapon(work, bf); break;
                case "MapLoader": ReadMapLoader(work, bf); break;
            }
        }
    }

    private static void AddAircraft(ScanWork work, AssetTypeValueField bf)
    {
        var key = Str(bf, "jsonKey");
        if (string.IsNullOrWhiteSpace(key)) return;
        var name = Str(bf, "unitName");
        var entry = NewEntry(work.Catalog, XenKinds.Aircraft, key!, string.IsNullOrWhiteSpace(name) ? key! : name!);
        if (entry == null) return;

        Flatten(bf, "definition", entry.Values, DefinitionSkip);
        var parametersPtr = Field(bf, "aircraftParameters");
        if (IsPptr(parametersPtr))
        {
            try
            {
                var ext = work.Manager.GetExtAsset(work.Resources, parametersPtr!);
                if (ext.baseField != null)
                    Flatten(ext.baseField, "parameters", entry.Values, ParameterSkip);
                else
                    entry.Warnings.Add("AircraftParameters asset was not found.");
            }
            catch (Exception ex)
            {
                entry.Warnings.Add("Could not read AircraftParameters: " + ex.Message);
            }
        }
        else
        {
            entry.Warnings.Add("This aircraft has no AircraftParameters reference.");
        }
        ReadModelAsset(work, entry, Field(bf, "unitPrefab"), "model");
    }

    private static void AddUnit(ScanWork work, AssetTypeValueField bf, string kind)
    {
        var key = Str(bf, "jsonKey");
        if (string.IsNullOrWhiteSpace(key)) return;
        var name = Str(bf, "unitName");
        var entry = NewEntry(work.Catalog, kind, key!, string.IsNullOrWhiteSpace(name) ? key! : name!);
        if (entry == null) return;

        Flatten(bf, "definition", entry.Values, DefinitionSkip);
        ReadModelAsset(work, entry, Field(bf, "unitPrefab"), "model");
    }

    private static void AddWeapon(ScanWork work, AssetTypeValueField bf)
    {
        var key = Str(bf, "jsonKey");
        if (string.IsNullOrWhiteSpace(key)) return;
        var mountName = Str(bf, "mountName");
        var infoPtr = Field(bf, "info");
        AssetTypeValueField? infoField = null;
        if (IsPptr(infoPtr))
        {
            try
            {
                var ext = work.Manager.GetExtAsset(work.Resources, infoPtr!);
                infoField = ext.baseField;
            }
            catch { /* handled below */ }
        }
        if (string.IsNullOrWhiteSpace(mountName) && infoField != null) mountName = Str(infoField, "weaponName");
        if (string.IsNullOrWhiteSpace(mountName)) mountName = key;

        var entry = NewEntry(work.Catalog, XenKinds.Weapon, key!, mountName!);
        if (entry == null) return;

        Flatten(bf, "mount", entry.Values, WeaponMountSkip);
        if (infoField != null)
        {
            Flatten(infoField, "weapon", entry.Values, WeaponInfoSkip);
            ReadModelAsset(work, entry, Field(infoField, "weaponPrefab"), "projectileModel");
        }
        else
        {
            entry.Warnings.Add("WeaponInfo is missing for this mount. Only mount values are available.");
        }
        ReadModelAsset(work, entry, Field(bf, "prefab"), "model");
    }

    private static void ReadMapLoader(ScanWork work, AssetTypeValueField loaderField)
    {
        foreach (var mapsName in MapLoaderMaps)
        {
            var mapsField = Field(loaderField, mapsName);
            foreach (var mapPtr in ArrayElements(mapsField))
            {
                if (!IsPptr(mapPtr)) continue;
                AssetTypeValueField details;
                try
                {
                    var ext = work.Manager.GetExtAsset(work.Resources, mapPtr);
                    if (ext.baseField == null) continue;
                    details = ext.baseField;
                }
                catch { continue; }

                var keyField = Field(details, "JsonKey");
                var key = keyField == null ? string.Empty : Str(keyField, "Path");
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (work.Maps.Any(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase))) continue;

                var mapName = Str(details, "MapName");
                if (string.IsNullOrWhiteSpace(mapName)) mapName = key;
                var entry = NewEntry(work.Catalog, XenKinds.Map, key!, mapName!);
                if (entry == null) continue;

                Flatten(details, "map", entry.Values, MapDetailsSkip);
                entry.Values["map.jsonKeyPath"] = XenValue.From(key);
                var info = new MapCatalogInfo
                {
                    MapKeyPath = key,
                    MapName = mapName,
                    RootScene = Str(details, "RootScene") ?? string.Empty,
                    AdditiveScene = Str(details, "AdditiveScene") ?? string.Empty
                };
                entry.Map = info;
                var workMap = new MapWork
                {
                    Key = key,
                    DetailsPathId = PptrPathId(mapPtr),
                    Entry = entry,
                    Info = info
                };
                work.Maps.Add(workMap);
            }
        }
    }

    // ------------------------------------------------------------------ level files

    private static void ScanLevels(ScanWork work, Dictionary<string, string> classCache)
    {
        if (work.Maps.Count == 0) return;

        var levelFiles = new List<(int Number, string Path)>();
        foreach (var path in Directory.EnumerateFiles(work.InstallDataDirectory, "level*", SearchOption.TopDirectoryOnly))
        {
            var match = LevelFilePattern.Match(Path.GetFileName(path));
            if (match.Success && int.TryParse(match.Groups[1].Value, out var number)) levelFiles.Add((number, path));
        }

        foreach (var level in levelFiles.OrderBy(l => l.Number))
        {
            work.Ct.ThrowIfCancellationRequested();
            var levelName = Path.GetFileName(level.Path);
            List<AssetTypeValueField> settingsFields;
            var airbases = new List<AirbaseWork>();
            var captures = new List<CaptureWork>();
            AssetsFileInstance? inst = null;

            try
            {
                inst = work.Manager.LoadAssetsFile(level.Path, true);
                work.Manager.LoadClassDatabaseFromPackage(inst.file.Metadata.UnityVersion);
                settingsFields = new List<AssetTypeValueField>();

                var monoCount = 0;
                foreach (var info in inst.file.Metadata.AssetInfos)
                {
                    work.Ct.ThrowIfCancellationRequested();
                    if (info.TypeId != MonoBehaviourTypeId) continue;
                    monoCount++;
                    AssetTypeValueField bf;
                    try { bf = work.Manager.GetBaseField(inst, info); }
                    catch { continue; }
                    if (bf == null) continue;
                    var cls = ClassName(work.Manager, inst, bf, classCache);
                    switch (cls)
                    {
                        case "MapSettings":
                            settingsFields.Add(bf);
                            break;
                        case "Airbase":
                            var airbase = ReadAirbase(bf, info.PathId);
                            if (airbase != null) airbases.Add(airbase);
                            break;
                        case "Capture":
                            var capture = ReadCapture(bf, info.PathId);
                            if (capture != null) captures.Add(capture);
                            break;
                    }
                }
                work.Progress?.Report($"Scanned {levelName}: {settingsFields.Count} map settings, {airbases.Count} airbases, {captures.Count} capture points ({monoCount} scripts).");
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                work.Catalog.Entries.FirstOrDefault(e => e.Kind == XenKinds.Map)?.Warnings.Add($"Could not scan {levelName}: {ex.Message}");
                continue;
            }
            if (inst == null) continue;

            foreach (var settings in settingsFields)
            {
                MapWork? map = null;
                var detailsId = PptrPathId(Field(settings, "MapDetails"));
                if (detailsId != 0) map = work.Maps.FirstOrDefault(m => m.DetailsPathId == detailsId);
                if (map == null)
                {
                    try
                    {
                        var detailsExt = work.Manager.GetExtAsset(inst, Field(settings, "MapDetails")!);
                        var key = detailsExt.baseField == null ? null : Str(Field(detailsExt.baseField, "JsonKey") ?? detailsExt.baseField, "Path");
                        if (key != null) map = work.Maps.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
                    }
                    catch { /* leave unmatched */ }
                }
                if (map == null)
                {
                    continue;
                }

                if (map.SettingsFound) continue;
                map.SettingsFound = true;
                map.Info.SceneLevelFile = levelName;
                Flatten(settings, "settings", map.Entry.Values, MapSettingsSkip);

                // Road networks
                var (roadsExt, roadsOk) = TryGetExt(work.Manager, inst, Field(settings, "RoadNetwork"));
                var roadsBase = roadsOk ? roadsExt.baseField : null;
                var roadCount = CountRoads(Field(roadsBase, "RoadNetwork") == null ? roadsBase : Field(Field(roadsBase, "RoadNetwork"), "roads"));
                if (roadsBase != null)
                    map.Info.Roads.Add(new MapRoadInfo { Name = ExtName(roadsBase, "RoadNetwork"), Network = "roads", Segments = roadCount });
                var (seaExt, seaOk) = TryGetExt(work.Manager, inst, Field(settings, "SeaLanes"));
                var seaBase = seaOk ? seaExt.baseField : null;
                var seaCount = CountRoads(Field(seaBase, "RoadNetwork") == null ? seaBase : Field(Field(seaBase, "RoadNetwork"), "roads"));
                if (seaCount > 0)
                    map.Info.Roads.Add(new MapRoadInfo { Name = ExtName(seaBase, "SeaLanes"), Network = "sea lanes", Segments = seaCount });

                // Airbases
                var airbaseByGo = new Dictionary<long, AirbaseWork>();
                foreach (var airbase in airbases)
                {
                    map.Info.Airbases.Add(airbase.Info);
                    if (airbase.GameObjectId != 0) airbaseByGo[airbase.GameObjectId] = airbase;
                }

                // Capture points are the per-airbase spawn / capture points.
                var used = new HashSet<long>();
                foreach (var capture in captures.OrderBy(c => c.Info.Airbase, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Info.ComponentPathId))
                {
                    if (airbaseByGo.TryGetValue(capture.GameObjectId, out var airbase))
                    {
                        used.Add(airbase.GameObjectId);
                        capture.Info.Airbase = airbase.Info.UniqueName;
                        capture.Info.UniqueName = airbase.Info.UniqueName + " capture point";
                        map.Info.SpawnPoints.Add(capture.Info);
                    }
                }
            }
        }

    }

    private static AirbaseWork? ReadAirbase(AssetTypeValueField bf, long componentId)
    {
        var settings = Field(bf, "airbaseSettings");
        if (settings == null || settings.IsDummy) return null;
        var info = new MapAirbaseInfo
        {
            UniqueName = Str(settings, "UniqueName") ?? string.Empty,
            DisplayName = Str(settings, "DisplayName") ?? string.Empty,
            Faction = ScalarText(Field(settings, "faction")),
            Capturable = Bool(settings, "Capturable"),
            Disabled = Bool(settings, "Disabled"),
            CaptureDefense = FloatProp(settings, "CaptureDefense"),
            CaptureRange = FloatProp(settings, "CaptureRange"),
            CenterX = Float(Field(settings, "Center"), "x"),
            CenterY = Float(Field(settings, "Center"), "y"),
            CenterZ = Float(Field(settings, "Center"), "z"),
            Runways = CountArray(Field(bf, "runways")),
            ServicePoints = CountArray(Field(bf, "servicePoints")),
            Helipads = CountArray(Field(bf, "verticalLandingPoints")),
            TaxiRoadSegments = CountRoads(Field(Field(bf, "taxiNetwork"), "roads"))
        };
        if (string.IsNullOrWhiteSpace(info.UniqueName)) info.UniqueName = string.IsNullOrWhiteSpace(info.DisplayName) ? "Airbase " + componentId : info.DisplayName;
        if (string.IsNullOrWhiteSpace(info.DisplayName)) info.DisplayName = info.UniqueName;
        return new AirbaseWork
        {
            Info = info,
            GameObjectId = PptrPathId(Field(bf, "m_GameObject"))
        };
    }

    private static CaptureWork? ReadCapture(AssetTypeValueField bf, long componentId)
    {
        return new CaptureWork
        {
            GameObjectId = PptrPathId(Field(bf, "m_GameObject")),
            Info = new MapSpawnPointInfo
            {
                ComponentPathId = componentId,
                GameObjectPathId = PptrPathId(Field(bf, "m_GameObject")),
                PassiveDrop = FloatProp(bf, "passiveDrop"),
                StartingCapture = FloatProp(bf, "startingCapture"),
                CheckInterval = FloatProp(bf, "checkInterval")
            }
        };
    }

    // ------------------------------------------------------------------ helpers

    private static void FinishCatalog(GameCatalog catalog)
    {
        var kindOrder = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [XenKinds.Aircraft] = 0,
            [XenKinds.Missile] = 1,
            [XenKinds.Vehicle] = 2,
            [XenKinds.Weapon] = 3,
            [XenKinds.Map] = 4
        };
        catalog.Entries = catalog.Entries
            .OrderBy(e => kindOrder.TryGetValue(e.Kind, out var i) ? i : 99)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .ToList();
    }

    private static GameCatalogEntry? NewEntry(GameCatalog catalog, string kind, string key, string name)
    {
        if (catalog.Entries.Any(e => e.Kind == kind && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase))) return null;
        var id = kind + "." + XenIds.Slugify(key);
        if (catalog.Entries.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            var n = 2;
            while (catalog.Entries.Any(e => string.Equals(e.Id, id + "-" + n, StringComparison.OrdinalIgnoreCase))) n++;
            id += "-" + n;
        }
        var entry = new GameCatalogEntry
        {
            Id = id,
            Kind = kind,
            Key = key.Trim(),
            Name = name.Trim(),
            BasedOn = key.Trim(),
            Values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal)
        };
        catalog.Entries.Add(entry);
        return entry;
    }

    private static readonly HashSet<string> CommonSkip = new(StringComparer.Ordinal)
    {
        "m_GameObject", "m_Script", "m_Name", "m_ObjectHideFlags", "m_CorrespondingSourceObject",
        "m_PrefabInstance", "m_PrefabAsset", "m_Enabled", "m_EditorHideFlags", "m_EditorClassIdentifier"
    };
    private static readonly HashSet<string> DefinitionSkip = new(CommonSkip, StringComparer.Ordinal)
    {
        "unitPrefab", "friendlyIcon", "hostileIcon", "mapIcon"
    };
    private static readonly HashSet<string> ParameterSkip = new(CommonSkip, StringComparer.Ordinal)
    {
        "DefaultPlayerLoadout", "StandardLoadouts", "liveries", "airfoils", "StatusDisplay", "HUDExtras",
        "physicalHUDExtras", "takeoffMusic", "AoAEffects"
    };
    private static readonly HashSet<string> WeaponMountSkip = new(CommonSkip, StringComparer.Ordinal) { "prefab", "info" };
    private static readonly HashSet<string> WeaponInfoSkip = new(CommonSkip, StringComparer.Ordinal) { "weaponPrefab", "weaponIcon" };
    private static readonly HashSet<string> MapDetailsSkip = new(CommonSkip, StringComparer.Ordinal)
    {
        "JsonKey", "AlternativeJsonKey", "MapImage"
    };
    private static readonly HashSet<string> MapSettingsSkip = new(CommonSkip, StringComparer.Ordinal)
    {
        "MapDetails", "RoadNetwork", "SeaLanes", "OceanBasecolor", "OceanDepthmap", "TerrainColorMap",
        "MapImage", "ReflectionProbePoint", "factionMusic"
    };
    /// <summary>
    /// MonoCecil temp templates do not keep the bool/byte distinction: both read as UInt8. These are the serialized
    /// bool fields of the scanned game classes (checked against the 0.35.4 assembly), so the editor shows true/false.
    /// </summary>
    private static readonly HashSet<string> BoolFieldNames = new(StringComparer.Ordinal)
    {
        "mapOrient", "IsObstacle", "CanSlingLoad", "IgnoreSubmergeDamage", "disabled", "isEventContent",
        "dontAutomaticallyAddToEncyclopedia", "ShowInEncyclopedia", "verticalLanding",
        "turret", "missileBay", "radar", "tailHook", "slingloadHook", "countermeasure", "colorable", "Cargo", "Troops",
        "sortWeapons", "GearSafety", "GroundSafety", "GunAmmo",
        "useWeaponDoors", "boresight", "laserGuided", "missile", "bomb", "glideBomb", "gun", "overHorizon", "nuclear",
        "strategic", "energy", "jammer", "troops", "hideInDisplay", "cargo", "mountedUnit", "rearmGround", "rearmShip",
        "sling", "jato"
    };

    private static void Flatten(AssetTypeValueField field, string prefix, IDictionary<string, JsonElement> values, HashSet<string> topSkip, bool isTop = true, int depth = 0)
    {
        if (field == null || field.IsDummy || depth > 8) return;
        var name = field.FieldName ?? string.Empty;
        // The root object itself is depth 0 and its fields are depth 1, so top-level skips apply up to depth 1.
        if (!string.IsNullOrEmpty(name) && depth <= 1 && topSkip.Contains(name)) return;
        if (!string.IsNullOrEmpty(name) && (name.StartsWith("m_", StringComparison.Ordinal) || name == "friendlyIcon" || name == "hostileIcon" || name == "mapIcon")) return;

        var template = field.TemplateField;
        if (template != null && template.IsArray) return;
        var typeName = field.TypeName ?? string.Empty;
        if (typeName.StartsWith("PPtr", StringComparison.OrdinalIgnoreCase) || typeName.IndexOf("ManagedReference", StringComparison.OrdinalIgnoreCase) >= 0) return;
        if (string.Equals(typeName, "Array", StringComparison.Ordinal) || string.Equals(typeName, "vector", StringComparison.OrdinalIgnoreCase)) return;
        var value = field.Value;
        // MonoCecil reports some bools as UInt8, so known bool names are read as booleans only when the value is an integer type.
        // TypeIdentity.missile/radar/strategic are floats with the same names and must stay floats (for example 1.0, not false).
        var knownBool = BoolFieldNames.Contains(name) && value != null &&
                        value.ValueType != AssetValueType.String && value.ValueType != AssetValueType.Float && value.ValueType != AssetValueType.Double;
        if ((string.Equals(typeName, "bool", StringComparison.OrdinalIgnoreCase) || knownBool) && field.Children.Count == 0)
        {
            values[prefix] = XenValue.From(ReadBoolValue(field));
            return;
        }

        if (value != null && value.ValueType == AssetValueType.String)
        {
            values[prefix] = XenValue.From(field.AsString ?? string.Empty);
            return;
        }
        if (field.Children == null || field.Children.Count == 0)
        {
            if (value == null) return;
            try
            {
                switch (value.ValueType)
                {
                    case AssetValueType.Bool: values[prefix] = XenValue.From(field.AsBool); break;
                    case AssetValueType.Int8: values[prefix] = XenValue.From((long)field.AsSByte); break;
                    case AssetValueType.UInt8: values[prefix] = XenValue.From((long)field.AsByte); break;
                    case AssetValueType.Int16: values[prefix] = XenValue.From((long)field.AsShort); break;
                    case AssetValueType.UInt16: values[prefix] = XenValue.From((long)field.AsUShort); break;
                    case AssetValueType.Int32: values[prefix] = XenValue.From((long)field.AsInt); break;
                    case AssetValueType.UInt32: values[prefix] = XenValue.From((long)field.AsUInt); break;
                    case AssetValueType.Int64: values[prefix] = XenValue.From(field.AsLong); break;
                    case AssetValueType.UInt64: values[prefix] = XenValue.From(field.AsULong); break;
                    case AssetValueType.Float:
                        if (!float.IsNaN(field.AsFloat) && !float.IsInfinity(field.AsFloat))
                            values[prefix] = XenValue.From(Math.Round((double)field.AsFloat, 5));
                        break;
                    case AssetValueType.Double:
                        if (!double.IsNaN(field.AsDouble) && !double.IsInfinity(field.AsDouble))
                            values[prefix] = XenValue.From(Math.Round(field.AsDouble, 6));
                        break;
                }
            }
            catch { /* skip values that cannot be converted */ }
            return;
        }

        foreach (var child in field.Children)
        {
            if (child == null) continue;
            var childName = CanonicalName(child.FieldName ?? string.Empty);
            var childPrefix = string.IsNullOrEmpty(childName) ? prefix : prefix + "." + childName;
            Flatten(child, childPrefix, values, topSkip, false, depth + 1);
        }
    }

    /// <summary>Field paths use lower camel case (MapName becomes mapName) so the schema is stable and readable.</summary>
    private static string CanonicalName(string name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        if (char.IsLower(name[0])) return name;
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static void ReadModelAsset(ScanWork work, GameCatalogEntry entry, AssetTypeValueField? pptr, string role)
    {
        if (!IsPptr(pptr)) return;
        var pathId = PptrPathId(pptr);
        string name = string.Empty;
        string type = "GameObject";
        try
        {
            var ext = work.Manager.GetExtAsset(work.Resources, pptr!);
            if (ext.baseField != null)
            {
                var n = Field(ext.baseField, "m_Name");
                if (n != null && !n.IsDummy) name = n.AsString ?? string.Empty;
                if (string.IsNullOrEmpty(type)) type = ext.baseField.TypeName ?? "GameObject";
            }
        }
        catch { /* keep the pointer id even when the name cannot be read */ }
        if (pathId == 0) return;
        if (entry.Assets.Any(a => a.Role == role && a.PathId == pathId)) return;
        entry.Assets.Add(new GameAssetInfo { Role = role, Type = type, Name = name, PathId = pathId });
    }

    private static (AssetExternal ext, bool ok) TryGetExt(AssetsManager am, AssetsFileInstance relativeTo, AssetTypeValueField? pptr)
    {
        if (!IsPptr(pptr)) return (default, false);
        try
        {
            var ext = am.GetExtAsset(relativeTo, pptr!);
            return (ext, ext.baseField != null);
        }
        catch { return (default, false); }
    }

    private static string ExtName(AssetTypeValueField? baseField, string fallback)
    {
        if (baseField == null) return fallback;
        var n = Str(baseField, "m_Name");
        return string.IsNullOrWhiteSpace(n) ? fallback : n!;
    }

    private static int CountRoads(AssetTypeValueField? roads)
    {
        if (roads == null || roads.IsDummy) return 0;
        var count = 0;
        foreach (var _ in ArrayElements(roads)) count++;
        return count;
    }

    private static int CountArray(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return 0;
        var count = 0;
        foreach (var _ in ArrayElements(field)) count++;
        return count;
    }

    /// <summary>Handles both direct arrays and Unity's vector wrapper (field type "vector" with an inner "Array" child).</summary>
    private static IEnumerable<AssetTypeValueField> ArrayElements(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy || field.Children == null) yield break;
        if ((field.TemplateField != null && field.TemplateField.IsArray) || string.Equals(field.TypeName, "Array", StringComparison.Ordinal))
        {
            foreach (var child in field.Children) yield return child;
            yield break;
        }
        foreach (var child in field.Children)
        {
            if (child == null) continue;
            if ((child.TemplateField != null && child.TemplateField.IsArray) || string.Equals(child.TypeName, "Array", StringComparison.Ordinal))
            {
                foreach (var item in child.Children) yield return item;
            }
        }
    }

    private static bool ReadBoolValue(AssetTypeValueField? f)
    {
        if (f == null || f.IsDummy || f.Value == null) return false;
        try
        {
            switch (f.Value.ValueType)
            {
                case AssetValueType.Bool: return f.AsBool;
                case AssetValueType.Int8: return f.AsSByte != 0;
                case AssetValueType.UInt8: return f.AsByte != 0;
                case AssetValueType.Int16: return f.AsShort != 0;
                case AssetValueType.UInt16: return f.AsUShort != 0;
                case AssetValueType.Int32: return f.AsInt != 0;
                case AssetValueType.UInt32: return f.AsUInt != 0;
                case AssetValueType.Int64: return f.AsLong != 0;
                case AssetValueType.UInt64: return f.AsULong != 0;
                default: return false;
            }
        }
        catch { return false; }
    }

    private static string ClassName(AssetsManager am, AssetsFileInstance inst, AssetTypeValueField bf, Dictionary<string, string> cache)
    {
        try
        {
            var script = Field(bf, "m_Script");
            if (!IsPptr(script)) return string.Empty;
            var fileId = PptrFileId(script);
            var pathId = PptrPathId(script);
            var cacheKey = fileId + ":" + pathId;
            if (cache.TryGetValue(cacheKey, out var cached)) return cached;
            var ext = am.GetExtAsset(inst, script!);
            var name = ext.baseField == null ? string.Empty : Str(ext.baseField, "m_ClassName") ?? string.Empty;
            cache[cacheKey] = name;
            return name;
        }
        catch { return string.Empty; }
    }

    private static bool IsPptr(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return false;
        var type = field.TypeName ?? string.Empty;
        if (!type.StartsWith("PPtr", StringComparison.OrdinalIgnoreCase)) return false;
        return Field(field, "m_PathID") != null || Field(field, "m_FileID") != null;
    }

    private static long PptrPathId(AssetTypeValueField? pptr)
    {
        if (!IsPptr(pptr)) return 0;
        var f = Field(pptr, "m_PathID");
        try { return f == null || f.IsDummy ? 0 : f.AsLong; } catch { return 0; }
    }

    private static int PptrFileId(AssetTypeValueField? pptr)
    {
        if (!IsPptr(pptr)) return 0;
        var f = Field(pptr, "m_FileID");
        try { return f == null || f.IsDummy ? 0 : f.AsInt; } catch { return 0; }
    }

    private static AssetTypeValueField? Field(AssetTypeValueField? field, string name)
    {
        if (field == null || field.IsDummy) return null;
        try
        {
            if (field.Children == null) return null;
            foreach (var child in field.Children)
                if (string.Equals(child.FieldName, name, StringComparison.Ordinal)) return child;
            return null;
        }
        catch { return null; }
    }

    private static string? Str(AssetTypeValueField? field, string name) => Str(Field(field, name));

    private static string? Str(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return null;
        try { return field.Value != null && field.Value.ValueType == AssetValueType.String ? field.AsString : null; }
        catch { return null; }
    }

    private static bool Bool(AssetTypeValueField? field, string name) => ReadBoolValue(Field(field, name));

    private static float FloatProp(AssetTypeValueField? field, string name) => Float(Field(field, name), null);

    private static float Float(AssetTypeValueField? field, string? childName)
    {
        var f = childName == null ? field : Field(field, childName);
        if (f == null || f.IsDummy) return 0f;
        try
        {
            if (f.Value == null) return 0f;
            return f.Value.ValueType == AssetValueType.Float || f.Value.ValueType == AssetValueType.Double ? f.AsFloat : 0f;
        }
        catch { return 0f; }
    }

    private static string ScalarText(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy || field.Value == null) return string.Empty;
        try
        {
            switch (field.Value.ValueType)
            {
                case AssetValueType.String: return field.AsString ?? string.Empty;
                case AssetValueType.Bool: return field.AsBool ? "true" : "false";
                case AssetValueType.Int8: return field.AsSByte.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.UInt8: return field.AsByte.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.Int16: return field.AsShort.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.UInt16: return field.AsUShort.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.Int32: return field.AsInt.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.UInt32: return field.AsUInt.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.Int64: return field.AsLong.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.UInt64: return field.AsULong.ToString(CultureInfo.InvariantCulture);
                case AssetValueType.Float: return field.AsFloat.ToString("0.###", CultureInfo.InvariantCulture);
                case AssetValueType.Double: return field.AsDouble.ToString("0.######", CultureInfo.InvariantCulture);
                default: return string.Empty;
            }
        }
        catch { return string.Empty; }
    }

    // ------------------------------------------------------------------ state

    private sealed class ScanWork
    {
        public GameCatalog Catalog { get; }
        public AssetsManager Manager { get; }
        public AssetsFileInstance Resources { get; }
        public IProgress<string>? Progress { get; }
        public CancellationToken Ct { get; }
        public string InstallDataDirectory { get; }
        public List<MapWork> Maps { get; } = new();

        public ScanWork(GameCatalog catalog, AssetsManager manager, AssetsFileInstance resources, string dataDirectory, IProgress<string>? progress, CancellationToken ct)
        {
            Catalog = catalog;
            Manager = manager;
            Resources = resources;
            Progress = progress;
            Ct = ct;
            InstallDataDirectory = dataDirectory;
        }
    }

    private sealed class MapWork
    {
        public string Key { get; set; } = string.Empty;
        public long DetailsPathId { get; set; }
        public GameCatalogEntry Entry { get; set; } = new();
        public MapCatalogInfo Info { get; set; } = new();
        public bool SettingsFound { get; set; }
    }

    private sealed class AirbaseWork
    {
        public MapAirbaseInfo Info { get; set; } = new();
        public long GameObjectId { get; set; }
    }

    private sealed class CaptureWork
    {
        public long GameObjectId { get; set; }
        public MapSpawnPointInfo Info { get; set; } = new();
    }
}
