using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Workshop.Content.Map;

/// <summary>
/// Content module for custom maps in the Xenon 3D workshop.
///
/// Scope: map identity/display fields, verified MapSettings environment fields, tag colour and a generated
/// preview. The preview mesh is a lightweight deterministic grid, NOT the game's terrain; the loader still
/// reuses the installed map's root and additive scenes. New custom terrain or scene files are not loaded yet.
///
/// Scene preview convention (used by the preview mesh and by the marker parts):
///   - Values in the entry (mapSize, offsets, airbase centres) are in metres, as in the game catalog.
///   - The preview converts metres to scene units with <see cref="PreviewUnitsPerKm"/>: at most 16 scene
///     units across the longer map side, so a 81.92 km map is shown as 16 x 16 units and a 163.84 km map
///     is shown as 16 x 8 or 16 x 16 units. Small maps (8 km or less) use 1 scene unit = 1 km.
///   - Y is up. Terrain heights are a gentle generated ripple of about +/-0.1 scene units, not real elevation.
///   - An airbase with a real centre (centreX/Y/Z not all zero) is placed at centre / 1000 * scale.
///     When the catalog has no centre (all three zero, as in the 0.35.4 scan), markers are placed on an
///     evenly spaced ring as a placeholder and their Options["layout"] says "placeholder".
/// </summary>
public sealed class MapWorkshopModule : IWorkshopModule
{
    private const float PreviewMaxSideUnits = 16f;
    private const int PreviewQuads = 32;
    private const float DefaultMapSizeMetres = 8192f;
    private const double TwoPi = Math.PI * 2.0;

    public string Id => "map";
    public string Title => "Maps";
    public string Summary => "Custom map clones: map settings, colours and a generated preview. Terrain reuse stays with the base map.";
    public WorkshopContentType Type => WorkshopContentType.Map;

    public bool Supports(WorkshopContentType type) => type == WorkshopContentType.Map;

    // ------------------------------------------------------------------ presets

    public IReadOnlyList<WorkshopPreset> Presets(WorkshopDocument document) => new List<WorkshopPreset>
    {
        new()
        {
            Id = "temperate",
            Name = "Temperate",
            Description = "Latitude 45 and a green/warm tag colour (close to Heartland). Changes settings.latitude and map.tagColor.* only."
        },
        new()
        {
            Id = "boreal",
            Name = "Boreal / Arctic",
            Description = "Latitude 62 and a cool blue-grey tag colour. Changes settings.latitude and map.tagColor.* only."
        },
        new()
        {
            Id = "desert",
            Name = "Desert",
            Description = "Latitude 28 and an ochre tag colour. Changes settings.latitude and map.tagColor.* only."
        },
        new()
        {
            Id = "tropical",
            Name = "Tropical",
            Description = "Latitude 5 and a teal-green tag colour. Changes settings.latitude and map.tagColor.* only."
        },
        new()
        {
            Id = "base-scenes",
            Name = "Reuse base scenes",
            Description = "Restores map.rootScene and map.additiveScene to the base map's scene paths. It does not add custom terrain or scenes."
        }
    };

    public void ApplyPreset(WorkshopDocument document, string presetId, out string message)
    {
        if (document == null) { message = "No map entry is open."; return; }

        var applied = new List<string>();
        var skipped = new List<string>();
        var failed = new List<string>();

        switch ((presetId ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "temperate":
                ApplyEnvironmentPreset(document, 45f, 0.8f, 0.6544f, 0.52f, 1f, applied, skipped, failed);
                message = BuildPresetMessage("Temperate", applied, skipped, failed);
                break;
            case "boreal":
                ApplyEnvironmentPreset(document, 62f, 0.62f, 0.72f, 0.84f, 1f, applied, skipped, failed);
                message = BuildPresetMessage("Boreal / Arctic", applied, skipped, failed);
                break;
            case "desert":
                ApplyEnvironmentPreset(document, 28f, 0.86f, 0.68f, 0.4f, 1f, applied, skipped, failed);
                message = BuildPresetMessage("Desert", applied, skipped, failed);
                break;
            case "tropical":
                ApplyEnvironmentPreset(document, 5f, 0.48f, 0.78f, 0.62f, 1f, applied, skipped, failed);
                message = BuildPresetMessage("Tropical", applied, skipped, failed);
                break;
            case "base-scenes":
                ApplyBaseScenesPreset(document, applied, skipped, failed);
                message = BuildPresetMessage("Reuse base scenes", applied, skipped, failed);
                break;
            default:
                message = $"Unknown map preset '{presetId}'.";
                break;
        }
    }

    private static void ApplyEnvironmentPreset(WorkshopDocument document, float latitude, float r, float g, float b, float a,
        List<string> applied, List<string> skipped, List<string> failed)
    {
        TrySet(document, "settings.latitude", Number(latitude), applied, skipped, failed);
        TrySet(document, "map.tagColor.r", Number(r), applied, skipped, failed);
        TrySet(document, "map.tagColor.g", Number(g), applied, skipped, failed);
        TrySet(document, "map.tagColor.b", Number(b), applied, skipped, failed);
        TrySet(document, "map.tagColor.a", Number(a), applied, skipped, failed);
        document.Scene.Latitude = latitude;
    }

    private static void ApplyBaseScenesPreset(WorkshopDocument document, List<string> applied, List<string> skipped, List<string> failed)
    {
        var root = document.BaseFieldValue("map.rootScene");
        var additive = document.BaseFieldValue("map.additiveScene");
        if (string.IsNullOrWhiteSpace(root)) skipped.Add("map.rootScene (base map has no value)");
        else TrySet(document, "map.rootScene", root, applied, skipped, failed);
        if (string.IsNullOrWhiteSpace(additive)) skipped.Add("map.additiveScene (base map has no value)");
        else TrySet(document, "map.additiveScene", additive, applied, skipped, failed);
        document.Scene.RootScene = document.FieldValue("map.rootScene");
        document.Scene.TerrainScene = document.FieldValue("map.additiveScene");
    }

    private static string BuildPresetMessage(string presetName, List<string> applied, List<string> skipped, List<string> failed)
    {
        var parts = new List<string>();
        parts.Add(applied.Count == 0 ? "no fields changed" : "set " + string.Join(", ", applied));
        if (skipped.Count > 0) parts.Add("skipped (not present on this map): " + string.Join(", ", skipped));
        if (failed.Count > 0) parts.Add("failed: " + string.Join("; ", failed));
        return $"Preset '{presetName}': " + string.Join(". ", parts) + ".";
    }

    private static void TrySet(WorkshopDocument document, string field, string value, List<string> applied, List<string> skipped, List<string> failed)
    {
        if (!document.TryGetField(field, out _))
        {
            skipped.Add(field);
            return;
        }
        if (document.SetField(field, value, out var error))
            applied.Add(field + "=" + value);
        else
            failed.Add(field + ": " + error);
    }

    // ------------------------------------------------------------------ fields

    public IReadOnlyList<WorkshopFieldGroup> StatGroups(WorkshopDocument document)
    {
        var groups = new List<WorkshopFieldGroup>();
        if (document == null) return groups;

        var paths = new HashSet<string>(document.FieldPaths(), StringComparer.Ordinal);
        if (document.BaseEntry != null)
        {
            foreach (var path in document.BaseEntry.Values.Keys) paths.Add(path);
        }

        var identity = new WorkshopFieldGroup
        {
            Title = "Map identity and scenes",
            Description = "The key and display name of the map, and the Unity scene paths the loader gives to MapDetails."
        };
        AddField(identity, paths, document, "map.mapName", "Display name", "Shown in map lists.");
        AddField(identity, paths, document, "map.workshopTag", "Workshop tag", "Tag used by the game's workshop and map list.");
        AddField(identity, paths, document, "map.jsonKeyPath", "Map key", "Identity used by the loader. Read-only: clone the map to change it.", isReadOnly: true);
        AddField(identity, paths, document, "map.rootScene", "Root scene", "Unity scene path, for example Assets/Scenes/GameWorld/GameWorld.unity. Must exist in the game.");
        AddField(identity, paths, document, "map.additiveScene", "Additive terrain scene", "Unity scene path of the map's terrain scene. Xenon does not supply new scene files yet.");
        if (identity.Fields.Count > 0) groups.Add(identity);

        var environment = new WorkshopFieldGroup
        {
            Title = "Environment settings",
            Description = "Values applied to the game's MapSettings when this map loads."
        };
        AddField(environment, paths, document, "settings.latitude", "Latitude (degrees)", "Range -90 to 90. Rotates the world axis; positive is north.");
        AddField(environment, paths, document, "settings.mapSize.x", "Map size X (m)", "Map extent on X in game metres. Must be greater than 0.");
        AddField(environment, paths, document, "settings.mapSize.y", "Map size Y (m)", "Map extent on Y in game metres. Must be greater than 0.");
        AddField(environment, paths, document, "settings.gridSizeX", "Grid size X", "Number of map grid cells on X. Must be greater than 0.");
        AddField(environment, paths, document, "settings.gridSizeY", "Grid size Y", "Number of map grid cells on Y. Must be greater than 0.");
        AddField(environment, paths, document, "settings.offsetX", "Offset X (m)", "Map offset on X in game metres.");
        AddField(environment, paths, document, "settings.offsetY", "Offset Y (m)", "Map offset on Y in game metres.");
        AddField(environment, paths, document, "settings.cameraPositionRotation.position.x", "Camera position X", "Map-screen camera position X (m).");
        AddField(environment, paths, document, "settings.cameraPositionRotation.position.y", "Camera position Y", "Map-screen camera position Y (m).");
        AddField(environment, paths, document, "settings.cameraPositionRotation.position.z", "Camera position Z", "Map-screen camera position Z (m).");
        AddField(environment, paths, document, "settings.cameraPositionRotation.rotation.x", "Camera rotation X", "Quaternion X component.");
        AddField(environment, paths, document, "settings.cameraPositionRotation.rotation.y", "Camera rotation Y", "Quaternion Y component.");
        AddField(environment, paths, document, "settings.cameraPositionRotation.rotation.z", "Camera rotation Z", "Quaternion Z component.");
        AddField(environment, paths, document, "settings.cameraPositionRotation.rotation.w", "Camera rotation W", "Quaternion W component.");
        if (environment.Fields.Count > 0) groups.Add(environment);

        var colour = new WorkshopFieldGroup
        {
            Title = "Map tag colour",
            Description = "RGBA colour of the map tag in the map list. Each channel is 0 to 1."
        };
        AddField(colour, paths, document, "map.tagColor.r", "Red", "0 to 1.");
        AddField(colour, paths, document, "map.tagColor.g", "Green", "0 to 1.");
        AddField(colour, paths, document, "map.tagColor.b", "Blue", "0 to 1.");
        AddField(colour, paths, document, "map.tagColor.a", "Alpha", "0 to 1.");
        if (colour.Fields.Count > 0) groups.Add(colour);

        return groups;
    }

    private static void AddField(WorkshopFieldGroup group, HashSet<string> paths, WorkshopDocument document, string path, string label, string hint, bool isReadOnly = false)
    {
        if (!paths.Contains(path)) return;
        group.Fields.Add(new WorkshopField
        {
            Path = path,
            Label = label,
            Value = document.FieldValue(path),
            Hint = hint,
            IsReadOnly = isReadOnly
        });
    }

    // ------------------------------------------------------------------ parts and preview

    public IReadOnlyList<WorkshopPartTemplate> Parts(WorkshopDocument document)
    {
        return new List<WorkshopPartTemplate>
        {
            new()
            {
                Id = "terrain", Label = "Terrain preview", PartType = "terrain", DefaultMaterial = "Terrain",
                Description = "Generated preview grid of the map surface. It is not the game terrain.",
                X = 0, Y = 0, Z = 0, ScaleX = 1, ScaleY = 1, ScaleZ = 1
            },
            new()
            {
                Id = "airbase", Label = "Airbase", PartType = "airbase", DefaultMaterial = "Airbase",
                Description = "Airbase marker from the scanned map structure. Position is a preview only when the catalog has no centre.",
                X = 0, Y = 0, Z = 0, ScaleX = 1, ScaleY = 1, ScaleZ = 1
            },
            new()
            {
                Id = "runway", Label = "Runway", PartType = "runway", DefaultMaterial = "Runway",
                Description = "Runway marker. Counts come from the scanned airbase data."
            },
            new()
            {
                Id = "road", Label = "Road network", PartType = "road", DefaultMaterial = "Road",
                Description = "Road network marker. The entry carries the scanned segment count, not a road spline."
            },
            new()
            {
                Id = "spawn", Label = "Spawn point", PartType = "spawn", DefaultMaterial = "Spawn",
                Description = "Capture / spawn point marker associated with an airbase."
            },
            new()
            {
                Id = "sea-lane", Label = "Sea lane", PartType = "seaLane", DefaultMaterial = "SeaLane",
                Description = "Sea lane network marker. The entry carries the scanned segment count, not a lane spline."
            },
            new()
            {
                Id = "grid", Label = "Map grid", PartType = "grid", DefaultMaterial = "Grid",
                Description = "Reference grid marker for the preview bounds. Not saved to the game's MapSettings."
            }
        };
    }

    public void PrepareScene(WorkshopDocument document)
    {
        if (document == null) return;
        var scene = document.Scene;
        var mapInfo = document.BaseEntry?.Map ?? document.Entry?.MapInfo;

        var mapSizeX = ParseFloat(document.FieldValue("settings.mapSize.x"));
        var mapSizeY = ParseFloat(document.FieldValue("settings.mapSize.y"));
        if (mapSizeX <= 0) mapSizeX = DefaultMapSizeMetres;
        if (mapSizeY <= 0) mapSizeY = DefaultMapSizeMetres;

        scene.MapSizeX = mapSizeX;
        scene.MapSizeY = mapSizeY;
        scene.Latitude = ParseFloat(document.FieldValue("settings.latitude"));
        scene.RootScene = document.FieldValue("map.rootScene");
        scene.TerrainScene = document.FieldValue("map.additiveScene");
        scene.MeshName = "map_preview_" + (string.IsNullOrWhiteSpace(document.Entry?.Key) ? "map" : document.Entry.Key);

        SetDefaultColour(scene, "Terrain", "#6F8F5A");
        SetDefaultColour(scene, "Water", "#2E6F9E");
        SetDefaultColour(scene, "Road", "#B9A98A");
        SetDefaultColour(scene, "Airbase", "#E8B35A");
        SetDefaultColour(scene, "Spawn", "#49D6C4");
        SetDefaultColour(scene, "Grid", "#57677A");
        SetDefaultColour(scene, "Runway", "#D9DEE5");
        SetDefaultColour(scene, "SeaLane", "#4F9FC4");

        var scale = PreviewUnitsPerKm(mapSizeX, mapSizeY);
        var halfWidth = MathF.Max(0.5f, mapSizeX / 1000f * scale * 0.5f);
        var halfDepth = MathF.Max(0.5f, mapSizeY / 1000f * scale * 0.5f);

        BuildPreviewMesh(scene, halfWidth, halfDepth, SeedFor(document.Entry?.Key));

        scene.Parts.Clear();
        scene.Parts.Add(new WorkshopPart
        {
            Id = "terrain",
            Label = "Terrain preview (generated grid)",
            PartType = "terrain",
            MaterialSlot = "Terrain",
            Visible = true,
            Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["preview"] = "generated-grid",
                ["quads"] = $"{PreviewQuads}x{PreviewQuads}",
                ["note"] = "Generated preview only; not the game terrain."
            }
        });
        scene.Parts.Add(new WorkshopPart
        {
            Id = "grid",
            Label = "Map bounds",
            PartType = "grid",
            MaterialSlot = "Grid",
            Visible = true,
            ScaleX = halfWidth * 2f,
            ScaleY = 1f,
            ScaleZ = halfDepth * 2f,
            Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["widthSceneUnits"] = Number(halfWidth * 2f),
                ["depthSceneUnits"] = Number(halfDepth * 2f),
                ["unitsPerKm"] = Number(scale)
            }
        });

        AddMapStructureParts(scene, mapInfo, halfWidth, halfDepth, scale);
        scene.MeshDescription = $"Generated map preview grid ({PreviewQuads}x{PreviewQuads} quads, {Number(halfWidth * 2f)} x {Number(halfDepth * 2f)} scene units, {Number(scale)} scene units per km). "
                                + "This is a procedural preview, NOT the game's terrain. The loader reuses the base map's scenes.";
    }

    /// <summary>Scene units per kilometre for the preview so the longer map side is at most 16 scene units.</summary>
    public static float PreviewUnitsPerKm(float mapSizeXMetres, float mapSizeYMetres)
    {
        var longestKm = MathF.Max(mapSizeXMetres, mapSizeYMetres) / 1000f;
        if (longestKm <= 0.001f) return 1f;
        return MathF.Min(1f, PreviewMaxSideUnits / longestKm);
    }

    private static void BuildPreviewMesh(WorkshopScene scene, float halfWidth, float halfDepth, int seed)
    {
        var mesh = new EditableMesh
        {
            Name = scene.MeshName,
            Source = "procedural-map-preview"
        };
        var size = PreviewQuads + 1;
        for (var iz = 0; iz < size; iz++)
        {
            var vz = iz / (float)PreviewQuads;
            var z = -halfDepth + vz * halfDepth * 2f;
            for (var ix = 0; ix < size; ix++)
            {
                var vx = ix / (float)PreviewQuads;
                var x = -halfWidth + vx * halfWidth * 2f;
                var height = PreviewHeight(x, z, halfWidth, halfDepth, seed);
                mesh.Vertices.Add(new MeshVertex(x, height, z) { U = vx, V = vz });
            }
        }
        for (var iz = 0; iz < PreviewQuads; iz++)
        {
            for (var ix = 0; ix < PreviewQuads; ix++)
            {
                var a = iz * size + ix;
                var b = a + 1;
                var c = a + size;
                var d = c + 1;
                // Winding chosen so normals point up (+Y) for the X/Z ground plane.
                mesh.Indices.Add(a); mesh.Indices.Add(c); mesh.Indices.Add(b);
                mesh.Indices.Add(b); mesh.Indices.Add(c); mesh.Indices.Add(d);
            }
        }
        mesh.RecalculateNormals();
        scene.Mesh = mesh;
    }

    private static float PreviewHeight(float x, float z, float halfWidth, float halfDepth, int seed)
    {
        var reach = Math.Clamp(MathF.Max(halfWidth, halfDepth) / 8f, 0.35f, 1f);
        var phase = seed * 0.013f;
        var ripple = MathF.Sin(x * 0.85f + phase) * MathF.Cos(z * 0.7f + phase * 0.7f)
                     + 0.5f * MathF.Sin((x + z) * 1.55f + phase * 1.3f);
        return ripple * 0.1f * reach;
    }

    private static int SeedFor(string? key)
    {
        var seed = 17;
        if (string.IsNullOrEmpty(key)) return seed;
        foreach (var ch in key!) seed = unchecked(seed * 31 + char.ToUpperInvariant(ch));
        return seed & 0x7fffffff;
    }

    private static void SetDefaultColour(WorkshopScene scene, string slot, string colour)
    {
        if (!scene.MaterialColors.ContainsKey(slot)) scene.MaterialColors[slot] = colour;
    }

    private static void AddMapStructureParts(WorkshopScene scene, MapCatalogInfo? mapInfo, float halfWidth, float halfDepth, float scale)
    {
        if (mapInfo == null) return;

        var airbasePositions = new Dictionary<string, (float X, float Z)>(StringComparer.OrdinalIgnoreCase);
        var airbases = mapInfo.Airbases ?? new List<MapAirbaseInfo>();
        for (var i = 0; i < airbases.Count; i++)
        {
            var airbase = airbases[i];
            if (airbase == null) continue;
            var hasCenter = MathF.Abs(airbase.CenterX) > 0.001f || MathF.Abs(airbase.CenterY) > 0.001f || MathF.Abs(airbase.CenterZ) > 0.001f;
            float x, y, z;
            if (hasCenter)
            {
                x = airbase.CenterX / 1000f * scale;
                y = airbase.CenterY / 1000f * scale;
                z = airbase.CenterZ / 1000f * scale;
            }
            else
            {
                // The 0.35.4 scan stores all airbase centres as 0. Spread the markers on a ring so the
                // preview is readable; these coordinates are placeholders, not real map positions.
                var angle = TwoPi * i / Math.Max(1, airbases.Count);
                x = MathF.Cos((float)angle) * halfWidth * 0.68f;
                z = MathF.Sin((float)angle) * halfDepth * 0.68f;
                y = 0f;
            }
            var display = string.IsNullOrWhiteSpace(airbase.DisplayName) ? airbase.UniqueName : airbase.DisplayName;
            if (string.IsNullOrWhiteSpace(display)) display = "Airbase " + (i + 1);
            var unique = string.IsNullOrWhiteSpace(airbase.UniqueName) ? display : airbase.UniqueName;
            if (!string.IsNullOrEmpty(unique)) airbasePositions[unique] = (x, z);

            var part = new WorkshopPart
            {
                Id = "airbase:" + (string.IsNullOrWhiteSpace(airbase.UniqueName) ? (i + 1).ToString(CultureInfo.InvariantCulture) : airbase.UniqueName),
                Label = display,
                PartType = "airbase",
                MaterialSlot = "Airbase",
                X = x, Y = y, Z = z,
                Visible = !airbase.Disabled,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["uniqueName"] = airbase.UniqueName ?? string.Empty,
                    ["faction"] = airbase.Faction ?? string.Empty,
                    ["capturable"] = airbase.Capturable ? "true" : "false",
                    ["disabled"] = airbase.Disabled ? "true" : "false",
                    ["runways"] = airbase.Runways.ToString(CultureInfo.InvariantCulture),
                    ["servicePoints"] = airbase.ServicePoints.ToString(CultureInfo.InvariantCulture),
                    ["helipads"] = airbase.Helipads.ToString(CultureInfo.InvariantCulture),
                    ["taxiRoadSegments"] = airbase.TaxiRoadSegments.ToString(CultureInfo.InvariantCulture),
                    ["layout"] = hasCenter ? "catalog" : "placeholder"
                }
            };
            scene.Parts.Add(part);
        }

        var spawns = mapInfo.SpawnPoints ?? new List<MapSpawnPointInfo>();
        for (var i = 0; i < spawns.Count; i++)
        {
            var spawn = spawns[i];
            if (spawn == null) continue;
            float x, z;
            if (!string.IsNullOrEmpty(spawn.Airbase) && airbasePositions.TryGetValue(spawn.Airbase, out var pos))
            {
                // Offset the spawn slightly toward the map centre so it does not cover the airbase marker.
                x = pos.X * 0.92f;
                z = pos.Z * 0.92f;
            }
            else
            {
                var angle = TwoPi * i / Math.Max(1, spawns.Count);
                x = MathF.Cos((float)angle) * halfWidth * 0.45f;
                z = MathF.Sin((float)angle) * halfDepth * 0.45f;
            }
            var label = string.IsNullOrWhiteSpace(spawn.UniqueName)
                ? (string.IsNullOrWhiteSpace(spawn.Airbase) ? "Spawn point " + (i + 1) : spawn.Airbase + " spawn")
                : spawn.UniqueName;
            scene.Parts.Add(new WorkshopPart
            {
                Id = "spawn:" + (string.IsNullOrWhiteSpace(spawn.UniqueName) ? (i + 1).ToString(CultureInfo.InvariantCulture) : spawn.UniqueName),
                Label = label,
                PartType = "spawn",
                MaterialSlot = "Spawn",
                X = x, Y = 0.05f, Z = z,
                Visible = true,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["airbase"] = spawn.Airbase ?? string.Empty,
                    ["componentPathId"] = spawn.ComponentPathId.ToString(CultureInfo.InvariantCulture),
                    ["gameObjectPathId"] = spawn.GameObjectPathId.ToString(CultureInfo.InvariantCulture),
                    ["passiveDrop"] = Number(spawn.PassiveDrop),
                    ["startingCapture"] = Number(spawn.StartingCapture),
                    ["checkInterval"] = Number(spawn.CheckInterval),
                    ["layout"] = "preview"
                }
            });
        }

        var roads = mapInfo.Roads ?? new List<MapRoadInfo>();
        for (var i = 0; i < roads.Count; i++)
        {
            var road = roads[i];
            if (road == null) continue;
            var isSea = (road.Network ?? string.Empty).IndexOf("sea", StringComparison.OrdinalIgnoreCase) >= 0;
            var slot = isSea ? "SeaLane" : "Road";
            var type = isSea ? "seaLane" : "road";
            var fraction = roads.Count <= 1 ? 0.5f : i / (float)(roads.Count - 1);
            scene.Parts.Add(new WorkshopPart
            {
                Id = (isSea ? "sealane:" : "road:") + (string.IsNullOrWhiteSpace(road.Name) ? (i + 1).ToString(CultureInfo.InvariantCulture) : road.Name),
                Label = (string.IsNullOrWhiteSpace(road.Name) ? (isSea ? "Sea lanes" : "Road network") : road.Name)
                        + $" ({road.Segments} segments)",
                PartType = type,
                MaterialSlot = slot,
                X = -halfWidth * 0.6f + fraction * halfWidth * 1.2f,
                Y = 0.02f,
                Z = halfDepth * 0.85f,
                Visible = true,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["name"] = road.Name ?? string.Empty,
                    ["network"] = road.Network ?? string.Empty,
                    ["segments"] = road.Segments.ToString(CultureInfo.InvariantCulture),
                    ["layout"] = "summary-marker"
                }
            });
        }
    }

    // ------------------------------------------------------------------ validation

    public IReadOnlyList<WorkshopIssue> Validate(WorkshopDocument document)
    {
        var issues = new List<WorkshopIssue>();
        if (document?.Entry == null)
        {
            issues.Add(Error("map.document", "No map entry is open."));
            return issues;
        }

        var entry = document.Entry;
        var key = (entry.Key ?? string.Empty).Trim();
        var name = (entry.Name ?? string.Empty).Trim();

        if (key.Length == 0) issues.Add(Error("map.key.empty", "The map key is empty."));
        else if (!XenIds.IsValidKey(key)) issues.Add(Error("map.key.invalid", $"Map key '{key}' must be 2-64 characters: letters, digits, dot, dash or underscore, with no spaces."));
        if (name.Length == 0) issues.Add(Error("map.name.empty", "The map display name is empty."));

        if (entry.IsNew)
        {
            var identity = document.FieldValue("map.jsonKeyPath");
            if (!string.Equals(identity, key, StringComparison.Ordinal))
                issues.Add(Error("map.key.mismatch", $"map.jsonKeyPath '{identity}' must equal the entry key '{key}'. Change the key with Rename, not as a value."));
        }

        var latitudeText = document.FieldValue("settings.latitude");
        if (latitudeText.Length == 0)
            issues.Add(Error("map.latitude.missing", "settings.latitude is missing."));
        else if (!TryParseFloat(latitudeText, out var latitude))
            issues.Add(Error("map.latitude.invalid", $"settings.latitude '{latitudeText}' is not a number."));
        else if (latitude < -90f || latitude > 90f)
            issues.Add(Error("map.latitude.range", $"settings.latitude {Number(latitude)} is outside the valid range -90 to 90."));

        CheckPositive(document, "settings.mapSize.x", "mapSize.x", issues, isError: true);
        CheckPositive(document, "settings.mapSize.y", "mapSize.y", issues, isError: true);
        CheckPositive(document, "settings.gridSizeX", "gridSizeX", issues, isError: true);
        CheckPositive(document, "settings.gridSizeY", "gridSizeY", issues, isError: true);

        foreach (var field in new[] { "map.rootScene", "map.additiveScene" })
        {
            var value = document.FieldValue(field);
            if (string.IsNullOrWhiteSpace(value))
            {
                issues.Add(Error("map.scene.empty", $"{field} is empty. The loader needs a Unity scene path."));
                continue;
            }
            if (IsUnsafeScenePath(value))
                issues.Add(Error("map.scene.unsafe", $"{field} '{value}' must be a relative scene path inside the game (no '..', backslashes, drive letters or leading '/')."));
        }

        var root = document.FieldValue("map.rootScene");
        var additive = document.FieldValue("map.additiveScene");
        var baseRoot = document.BaseFieldValue("map.rootScene");
        var baseAdditive = document.BaseFieldValue("map.additiveScene");
        var sameScenes = !string.IsNullOrWhiteSpace(baseRoot) &&
                         string.Equals(root, baseRoot, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(additive, baseAdditive, StringComparison.OrdinalIgnoreCase);
        if (entry.IsNew && sameScenes)
        {
            issues.Add(Warning("map.scene.base-reuse", "This new map uses the base map's root and terrain scenes. The terrain and scene are reused, not copied; custom terrain is not included."));
        }

        if (entry.IsOverride && (entry.IsModified("map.rootScene") || entry.IsModified("map.additiveScene")))
        {
            issues.Add(Warning("map.override.scene", "This override changes map.rootScene or map.additiveScene. The workshop preview is generated only; the loader cannot add custom scene files, so the path must point to a scene that exists in the game."));
        }

        if (entry.IsNew)
        {
            var changedSettings = entry.Values.Keys.Any(k => k.StartsWith("settings.", StringComparison.Ordinal) && entry.IsModified(k));
            if (!changedSettings)
                issues.Add(Warning("map.new.no-settings", "This new map keeps every base environment setting. Change at least one settings.* value (or apply a map preset) so it differs from the base map."));
        }

        if (entry.Assets != null && entry.Assets.Any(a => a != null && (IsSceneAsset(a.Path) || IsSceneRole(a.Role))))
        {
            issues.Add(Warning("map.assets.not-loaded", "The entry references custom scene or terrain assets. Xenon stores these files in the package, but the loader does not load custom scenes or terrain yet; the map still reuses the base scenes."));
        }

        return issues;
    }

    private static void CheckPositive(WorkshopDocument document, string field, string label, List<WorkshopIssue> issues, bool isError)
    {
        var text = document.FieldValue(field);
        if (text.Length == 0)
        {
            issues.Add(Error("map.size.missing", $"{field} is missing."));
            return;
        }
        if (!TryParseFloat(text, out var value))
        {
            issues.Add(Error("map.size.invalid", $"{field} '{text}' is not a number."));
            return;
        }
        if (value <= 0f)
        {
            var message = $"{label} must be greater than 0 (value {Number(value)}).";
            issues.Add(isError ? Error("map.size.invalid", message) : Warning("map.size.invalid", message));
        }
    }

    private static bool TryParseFloat(string? text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static float ParseFloat(string? text) => TryParseFloat(text, out var value) ? value : 0f;

    private static bool IsUnsafeScenePath(string path)
    {
        var trimmed = path.Trim();
        return trimmed.Contains("..", StringComparison.Ordinal)
               || trimmed.StartsWith("/", StringComparison.Ordinal)
               || trimmed.Contains("\\", StringComparison.Ordinal)
               || trimmed.Contains(":", StringComparison.Ordinal);
    }

    private static bool IsSceneAsset(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return path!.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSceneRole(string? role)
    {
        if (string.IsNullOrEmpty(role)) return false;
        return role!.IndexOf("scene", StringComparison.OrdinalIgnoreCase) >= 0
               || role.IndexOf("terrain", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static WorkshopIssue Error(string code, string message) => new() { IsError = true, Code = code, Message = message };
    private static WorkshopIssue Warning(string code, string message) => new() { IsError = false, Code = code, Message = message };

    private static string Number(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
