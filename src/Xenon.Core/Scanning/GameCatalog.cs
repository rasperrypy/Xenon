using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xenon.Core.Packages;

namespace Xenon.Core.Scanning;

public interface IGameScanner
{
    string Name { get; }
    Task<GameCatalog> ScanAsync(GameInstall install, IProgress<string>? progress = null, CancellationToken cancellationToken = default);
}

public sealed class GameCatalog
{
    public string GameVersion { get; set; } = string.Empty;
    public string UnityVersion { get; set; } = string.Empty;
    public string BuildHash { get; set; } = string.Empty;
    public DateTime ScannedAtUtc { get; set; } = DateTime.UtcNow;
    public string Reader { get; set; } = string.Empty;
    public List<GameCatalogEntry> Entries { get; set; } = new();

    public IEnumerable<GameCatalogEntry> OfKind(string kind) =>
        Entries.Where(e => string.Equals(e.Kind, kind, StringComparison.Ordinal));

    public GameCatalogEntry? Find(string kind, string key) =>
        Entries.FirstOrDefault(e => string.Equals(e.Kind, kind, StringComparison.Ordinal) &&
                                    (string.Equals(e.Key, key, StringComparison.Ordinal) || string.Equals(e.Id, key, StringComparison.OrdinalIgnoreCase)));
}

public sealed class GameCatalogEntry
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BasedOn { get; set; } = string.Empty;
    public SortedDictionary<string, JsonElement> Values { get; set; } = new(StringComparer.Ordinal);
    public List<GameAssetInfo> Assets { get; set; } = new();
    public MapCatalogInfo? Map { get; set; }
    public List<string> Warnings { get; set; } = new();

    public string DisplaySubtitle
    {
        get
        {
            var count = Values?.Count ?? 0;
            if (Map != null) return $"{Map.Airbases.Count} airbases · {Map.Roads.Sum(r => r.Segments)} road segments · {Map.SpawnPoints.Count} spawn points";
            return $"{count} values";
        }
    }
}

public sealed class GameAssetInfo
{
    public string Role { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long PathId { get; set; }
}

public sealed class MapCatalogInfo
{
    public string MapKeyPath { get; set; } = string.Empty;
    public string MapName { get; set; } = string.Empty;
    public string RootScene { get; set; } = string.Empty;
    public string AdditiveScene { get; set; } = string.Empty;
    public string SceneLevelFile { get; set; } = string.Empty;
    public List<MapAirbaseInfo> Airbases { get; set; } = new();
    public List<MapRoadInfo> Roads { get; set; } = new();
    public List<MapSpawnPointInfo> SpawnPoints { get; set; } = new();
}

public sealed class MapAirbaseInfo
{
    public string UniqueName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Faction { get; set; } = string.Empty;
    public bool Capturable { get; set; }
    public bool Disabled { get; set; }
    public float CaptureDefense { get; set; }
    public float CaptureRange { get; set; }
    public float CenterX { get; set; }
    public float CenterY { get; set; }
    public float CenterZ { get; set; }
    public int Runways { get; set; }
    public int ServicePoints { get; set; }
    public int Helipads { get; set; }
    public int TaxiRoadSegments { get; set; }
}

public sealed class MapRoadInfo
{
    public string Name { get; set; } = string.Empty;
    public string Network { get; set; } = string.Empty;
    public int Segments { get; set; }
}

public sealed class MapSpawnPointInfo
{
    public string Airbase { get; set; } = string.Empty;
    public string UniqueName { get; set; } = string.Empty;
    public long ComponentPathId { get; set; }
    public long GameObjectPathId { get; set; }
    public float PassiveDrop { get; set; }
    public float StartingCapture { get; set; }
    public float CheckInterval { get; set; }
}

/// <summary>Reads a catalog file written by a fixture or test, so headless mode works without game binaries.</summary>
public sealed class MockGameScanner : IGameScanner
{
    public const string CatalogFileName = "xenon-mock-catalog.json";
    public string Name => "Mock catalog";

    public Task<GameCatalog> ScanAsync(GameInstall install, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(install.DataDirectory, CatalogFileName);
        if (!File.Exists(path)) throw new FileNotFoundException("Mock catalog was not found. Use a real game folder or create " + CatalogFileName + ".", path);
        progress?.Report("Reading mock catalog " + path);
        var catalog = XenJson.Deserialize<GameCatalog>(File.ReadAllText(path));
        catalog.GameVersion = install.GameVersion;
        catalog.UnityVersion = install.UnityVersion;
        catalog.BuildHash = install.BuildHash;
        catalog.Reader = "mock-catalog";
        catalog.ScannedAtUtc = DateTime.UtcNow;
        return Task.FromResult(catalog);
    }
}

public static class MockGameFolder
{
    /// <summary>Builds a small fake Nuclear Option folder with a valid version file and mock content.</summary>
    public static GameInstall Create(string root, string gameVersion = "0.35.4", string unityVersion = "6000.3.28f1", bool withCatalog = true)
    {
        Directory.CreateDirectory(root);
        var data = Path.Combine(root, "NuclearOption_Data");
        var managed = Path.Combine(data, "Managed");
        Directory.CreateDirectory(managed);
        Directory.CreateDirectory(Path.Combine(root, "mods"));
        File.WriteAllText(Path.Combine(root, "NuclearOption.exe"), "mock executable");
        File.WriteAllBytes(Path.Combine(managed, "Assembly-CSharp.dll"), new byte[] { 0x4d, 0x5a });
        File.WriteAllText(Path.Combine(root, "build-hash.txt"), "mockbuild0001");

        using (var stream = File.Create(Path.Combine(data, "globalgamemanagers")))
        {
            void WriteString(string text)
            {
                var bytes = System.Text.Encoding.ASCII.GetBytes(text);
                stream.Write(new byte[] { 1, 0, 0, 0 }, 0, 4);
                stream.Write(bytes, 0, bytes.Length);
                stream.WriteByte(0);
            }
            WriteString(unityVersion);
            WriteString("1.0");
            WriteString(gameVersion);
            WriteString("mock");
        }

        if (withCatalog) File.WriteAllText(Path.Combine(data, MockGameScanner.CatalogFileName), XenJson.Serialize(CreateCatalog()));

        var install = GameDetector.Inspect(root);
        return install;
    }

    public static GameCatalog CreateCatalog()
    {
        var catalog = new GameCatalog { Reader = "mock-catalog", GameVersion = "0.35.4", UnityVersion = "6000.3.28f1", BuildHash = "mockbuild0001" };

        catalog.Entries.Add(Entry("aircraft.cas1", XenKinds.Aircraft, "CAS1", "A-19 Brawler", new Dictionary<string, object?>
        {
            ["definition.jsonKey"] = "CAS1",
            ["definition.unitName"] = "A-19 Brawler",
            ["definition.workshopTag"] = "A-19 Brawler",
            ["definition.code"] = "A-19",
            ["definition.description"] = "Rugged precision strike aircraft.",
            ["definition.mass"] = 10620,
            ["definition.value"] = 36,
            ["definition.armorTier"] = 1,
            ["definition.aircraftInfo.emptyWeight"] = 9000,
            ["definition.aircraftInfo.maxWeight"] = 14000,
            ["parameters.aircraftName"] = "A-19 Brawler",
            ["parameters.maxSpeed"] = 215.0,
            ["parameters.aircraftGLimit"] = 7.5,
            ["parameters.rankRequired"] = 2,
            ["parameters.minimumRadarAlt"] = 50.0,
            ["parameters.cruiseThrottle"] = 1.0
        }, new[] { new GameAssetInfo { Role = "model", Type = "GameObject", Name = "CAS1_Prefab", PathId = 23324 } }));

        catalog.Entries.Add(Entry("missile.bomb-125-hd", XenKinds.Missile, "bomb_125_HD", "PAB-125HD", new Dictionary<string, object?>
        {
            ["definition.jsonKey"] = "bomb_125_HD",
            ["definition.unitName"] = "PAB-125HD",
            ["definition.workshopTag"] = "",
            ["definition.code"] = "BOMB",
            ["definition.description"] = "A high drag 125kg bomb.",
            ["definition.mass"] = 125.0,
            ["definition.value"] = 0.01,
            ["definition.armorTier"] = 1,
            ["definition.length"] = 1.75,
            ["definition.width"] = 0.25
        }, new[] { new GameAssetInfo { Role = "model", Type = "GameObject", Name = "Bomb_125_HD_Prefab", PathId = 20337 } }));

        catalog.Entries.Add(Entry("vehicle.6x6-1-aa", XenKinds.Vehicle, "6x6_1_AA", "AFV6 AA", new Dictionary<string, object?>
        {
            ["definition.jsonKey"] = "6x6_1_AA",
            ["definition.unitName"] = "AFV6 AA",
            ["definition.workshopTag"] = "",
            ["definition.code"] = "AA",
            ["definition.description"] = "Short range air-defence variant.",
            ["definition.mass"] = 20000.0,
            ["definition.value"] = 1.8,
            ["definition.armorTier"] = 3.0,
            ["definition.captureCapacity"] = 4,
            ["definition.length"] = 7.2,
            ["definition.width"] = 3.1
        }, new[] { new GameAssetInfo { Role = "model", Type = "GameObject", Name = "AFV6_AA_Prefab", PathId = 23819 } }));

        catalog.Entries.Add(Entry("weapon.bomb-125-single", XenKinds.Weapon, "bomb_125_single", "PAB-125", new Dictionary<string, object?>
        {
            ["mount.jsonKey"] = "bomb_125_single",
            ["mount.mountName"] = "PAB-125",
            ["mount.description"] = "Single PAB-125 bomb.",
            ["mount.ammo"] = 1,
            ["mount.mass"] = 125.0,
            ["mount.emptyMass"] = 20.0,
            ["mount.drag"] = 0.2,
            ["mount.RCS"] = 0.02,
            ["weapon.weaponName"] = "PAB-125",
            ["weapon.shortName"] = "PAB-125",
            ["weapon.description"] = "A small optically guided 125kg bomb.",
            ["weapon.blastDamage"] = 150.0,
            ["weapon.pierceDamage"] = 100.0,
            ["weapon.maxRange"] = 4000.0,
            ["weapon.fireInterval"] = 0.15,
            ["weapon.massPerRound"] = 125.0
        }, new[] { new GameAssetInfo { Role = "model", Type = "GameObject", Name = "Bomb_125_1_Prefab", PathId = 20343 } }));

        var map = Entry("map.heartland", XenKinds.Map, "Heartland", "Heartland", new Dictionary<string, object?>
        {
            ["map.jsonKeyPath"] = "Heartland",
            ["map.mapName"] = "Heartland",
            ["map.workshopTag"] = "Heartland",
            ["map.rootScene"] = "Assets/Scenes/GameWorld/GameWorld.unity",
            ["map.additiveScene"] = "Assets/Terrain/Terrain1/Terrain1_additive.unity",
            ["settings.mapSize.x"] = 81920.0,
            ["settings.mapSize.y"] = 81920.0,
            ["settings.gridSizeX"] = 16,
            ["settings.gridSizeY"] = 16,
            ["settings.offsetX"] = 80000,
            ["settings.offsetY"] = 80000,
            ["settings.latitude"] = 45.0,
            ["settings.cameraPositionRotation.position.x"] = 10200.0,
            ["settings.cameraPositionRotation.position.y"] = 530.8,
            ["settings.cameraPositionRotation.position.z"] = 2546.728
        });
        map.Map = new MapCatalogInfo
        {
            MapKeyPath = "Heartland",
            MapName = "Heartland",
            RootScene = "Assets/Scenes/GameWorld/GameWorld.unity",
            AdditiveScene = "Assets/Terrain/Terrain1/Terrain1_additive.unity",
            SceneLevelFile = "level6",
            Airbases =
            {
                new MapAirbaseInfo { UniqueName = "Agrapol Airbase", DisplayName = "Agrapol Airbase", Faction = "None", Capturable = true, CaptureDefense = 10, CaptureRange = 1463, Runways = 1, ServicePoints = 1, Helipads = 1, TaxiRoadSegments = 12 },
                new MapAirbaseInfo { UniqueName = "K92 Highway Strip", DisplayName = "K92 Highway Strip", Faction = "None", Capturable = true, CaptureDefense = 10, CaptureRange = 1200, Runways = 1, ServicePoints = 1, Helipads = 0, TaxiRoadSegments = 6 }
            },
            Roads =
            {
                new MapRoadInfo { Name = "Terrain1_RoadNetwork", Network = "roads", Segments = 14 },
                new MapRoadInfo { Name = "Agrapol taxiways", Network = "taxi", Segments = 12 }
            },
            SpawnPoints =
            {
                new MapSpawnPointInfo { Airbase = "Agrapol Airbase", UniqueName = "Agrapol Airbase", ComponentPathId = 15150, GameObjectPathId = 3002, PassiveDrop = 1, StartingCapture = 0.1f, CheckInterval = 1 }
            }
        };
        catalog.Entries.Add(map);
        return catalog;
    }

    private static GameCatalogEntry Entry(string id, string kind, string key, string name, Dictionary<string, object?> values, IEnumerable<GameAssetInfo>? assets = null)
    {
        var entry = new GameCatalogEntry
        {
            Id = id,
            Kind = kind,
            Key = key,
            Name = name,
            BasedOn = key,
            Values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal)
        };
        foreach (var pair in values) entry.Values[pair.Key] = XenValue.From(pair.Value);
        if (assets != null) entry.Assets.AddRange(assets);
        return entry;
    }
}
