using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Workshop;
using Xunit;

namespace Xenon.Core.Tests;

public class WorkshopModuleTests
{
    [Fact]
    public void Registry_Discovers_All_Four_Content_Modules()
    {
        var registry = WorkshopTestSupport.NewRegistry();

        Assert.Equal(4, registry.Modules.Count);
        var ids = registry.Modules.Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "aircraft", "ground", "map", "ordnance" }, ids);

        Assert.NotNull(registry.Find("aircraft"));
        Assert.NotNull(registry.Find("ordnance"));
        Assert.NotNull(registry.Find("ground"));
        Assert.NotNull(registry.Find("map"));

        foreach (var type in WorkshopModuleRegistry.AllTypes)
        {
            Assert.True(registry.HasModuleFor(type), $"No module registered for {type}.");
            var module = registry.For(type);
            Assert.NotEqual("generic", module.Id);
            Assert.True(module.Supports(type));
            Assert.False(string.IsNullOrWhiteSpace(module.Title));
            Assert.False(string.IsNullOrWhiteSpace(module.Summary));
        }

        Assert.Equal("aircraft", registry.For(WorkshopContentType.Plane).Id);
        Assert.Equal("ordnance", registry.For(WorkshopContentType.Missile).Id);
        Assert.Equal("ordnance", registry.For(WorkshopContentType.Nuke).Id);
        Assert.Same(registry.For(WorkshopContentType.Missile), registry.For(WorkshopContentType.Nuke));
        Assert.Equal("ground", registry.For(WorkshopContentType.Car).Id);
        Assert.Equal("map", registry.For(WorkshopContentType.Map).Id);
    }

    [Fact]
    public void Classify_Maps_Catalog_Entries_And_Nuclear_Flags_To_Content_Types()
    {
        var catalog = WorkshopTestSupport.NewCatalog();

        Assert.Equal(WorkshopContentType.Plane, WorkshopDocument.Classify(catalog.Find(XenKinds.Aircraft, "CAS1")));
        Assert.Equal(WorkshopContentType.Missile, WorkshopDocument.Classify(catalog.Find(XenKinds.Missile, "bomb_125_HD")));
        Assert.Equal(WorkshopContentType.Missile, WorkshopDocument.Classify(catalog.Find(XenKinds.Weapon, "bomb_125_single")));
        Assert.Equal(WorkshopContentType.Car, WorkshopDocument.Classify(catalog.Find(XenKinds.Vehicle, "6x6_1_AA")));
        Assert.Equal(WorkshopContentType.Map, WorkshopDocument.Classify(catalog.Find(XenKinds.Map, "Heartland")));
        Assert.Equal(WorkshopContentType.Nuke, WorkshopDocument.Classify(WorkshopTestSupport.NuclearWeaponBase(catalog)));
        Assert.Equal(WorkshopContentType.Nuke, WorkshopDocument.Classify(WorkshopTestSupport.NuclearMissileBase(catalog)));

        var values = new Dictionary<string, JsonElement>
        {
            ["weapon.nuclear"] = XenValue.From(true)
        };
        Assert.True(WorkshopDocument.IsNuclear(values, "conventional_key"));
        Assert.False(WorkshopDocument.IsNuclear(new Dictionary<string, JsonElement> { ["weapon.nuclear"] = XenValue.From(false) }, "conventional_key"));
        Assert.True(WorkshopDocument.IsNuclear(null, "nuclearBomb1_external"));
        Assert.True(WorkshopDocument.IsNuclear(null, "tacticalNuke"));
        Assert.False(WorkshopDocument.IsNuclear(null, "bomb_125_single"));
    }

    [Fact]
    public void PrepareScene_Populates_Plane_Scene_And_Is_Idempotent()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "VigilantW", "SAH-70 Workshop");

        Assert.Equal(WorkshopContentType.Plane, c.Doc.ContentType);
        Assert.Equal("aircraft", c.Module.Id);
        Assert.Equal("aircraft", c.Entry.Kind);

        var scene = c.Doc.Scene;
        Assert.False(string.IsNullOrWhiteSpace(scene.MeshName));
        Assert.Contains("CAS1", scene.MeshName);
        Assert.Contains("CAS1", scene.MeshDescription);
        Assert.True(scene.MaterialColors.ContainsKey("Main"));
        Assert.True(scene.MaterialColors.ContainsKey("Accent"));
        Assert.True(scene.MaterialColors.ContainsKey("Glass"));
        Assert.True(scene.MaterialColors.ContainsKey("Metal"));
        Assert.True(scene.MaterialColors.ContainsKey("Underside"));
        Assert.Contains(scene.Parts, p => p.PartType == "fuselage");
        Assert.Contains(scene.Parts, p => p.PartType == "wing");
        Assert.Contains(scene.Parts, p => p.PartType == "engine");
        Assert.Contains(scene.Parts, p => p.PartType == "pylon");
        Assert.Contains(scene.Parts, p => p.PartType == "cockpit");
        Assert.Equal(6, scene.Hardpoints.Count);
        Assert.Equal(Enumerable.Range(0, 6), scene.Hardpoints.Select(h => h.Index).OrderBy(i => i));
        Assert.All(scene.Hardpoints, h => Assert.Equal("VigilantW", h.AircraftKey));
        Assert.All(scene.Parts, p => Assert.True(scene.MaterialColors.ContainsKey(p.MaterialSlot), $"Part {p.Id} has no material colour for {p.MaterialSlot}."));

        var partCount = scene.Parts.Count;
        var hardpointCount = scene.Hardpoints.Count;
        var colorCount = scene.MaterialColors.Count;
        c.Module.PrepareScene(c.Doc);
        Assert.Equal(partCount, scene.Parts.Count);
        Assert.Equal(hardpointCount, scene.Hardpoints.Count);
        Assert.Equal(colorCount, scene.MaterialColors.Count);
    }

    [Fact]
    public void PrepareScene_Populates_Ordnance_Scenes_For_Missiles_Nukes_And_Weapons()
    {
        var catalog = WorkshopTestSupport.NewCatalog();

        // Weapon mount (kind weapon) classified as Missile.
        var weapon = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Weapon, "bomb_125_single", "BombW", "PAB-125 Workshop");
        Assert.Equal(XenKinds.Weapon, weapon.Entry.Kind);
        Assert.Equal(WorkshopContentType.Missile, weapon.Doc.ContentType);
        Assert.Equal("ordnance", weapon.Module.Id);
        weapon.Module.PrepareScene(weapon.Doc);
        Assert.Equal("bomb_125_single", weapon.Doc.Scene.MeshName);
        Assert.Contains(weapon.Doc.Scene.Parts, p => p.Id == "body");
        Assert.Contains(weapon.Doc.Scene.Parts, p => p.Id == "warhead");
        Assert.Contains(weapon.Doc.Scene.Parts, p => p.Id == "fins");
        Assert.Contains(weapon.Doc.Scene.Parts, p => p.Id == "seeker");
        Assert.Contains(weapon.Doc.Scene.Parts, p => p.Id == "motor");
        Assert.Contains(weapon.Doc.Scene.Parts, p => p.Id == "pylon");
        Assert.DoesNotContain(weapon.Doc.Scene.Parts, p => p.Id == "nuke_core");
        Assert.True(weapon.Doc.Scene.MaterialColors.ContainsKey("Main"));
        Assert.True(weapon.Doc.Scene.MaterialColors.ContainsKey("Warhead"));
        Assert.True(weapon.Doc.Scene.MaterialColors.ContainsKey("Fins"));
        Assert.False(weapon.Doc.Scene.MaterialColors.ContainsKey("Nuke"));

        // Missile definition (kind missile) classified as Missile.
        var missile = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Missile, "bomb_125_HD", "BombHDW", "PAB-125HD Workshop");
        Assert.Equal(XenKinds.Missile, missile.Entry.Kind);
        Assert.Equal(WorkshopContentType.Missile, missile.Doc.ContentType);
        Assert.Equal("ordnance", missile.Module.Id);
        missile.Module.PrepareScene(missile.Doc);
        Assert.Equal("bomb_125_HD", missile.Doc.Scene.MeshName);
        Assert.Contains(missile.Doc.Scene.Parts, p => p.Id == "body");
        Assert.Contains(missile.Doc.Scene.Parts, p => p.Id == "warhead");
        Assert.DoesNotContain(missile.Doc.Scene.Parts, p => p.Id == "nuke_core");
        Assert.True(missile.Doc.Scene.MaterialColors.ContainsKey("Main"));

        // Nuclear weapon mount.
        var nukeBase = WorkshopTestSupport.NuclearWeaponBase(catalog);
        var nuke = WorkshopTestSupport.Open(catalog, nukeBase, "NukeW", "GPO-N Workshop");
        Assert.Equal(WorkshopContentType.Nuke, nuke.Doc.ContentType);
        Assert.Equal("ordnance", nuke.Module.Id);
        nuke.Module.PrepareScene(nuke.Doc);
        Assert.Equal("nuclearBomb1_test", nuke.Doc.Scene.MeshName);
        Assert.Contains(nuke.Doc.Scene.Parts, p => p.Id == "nuke_core" && p.PartType == "nuke");
        Assert.Contains(nuke.Doc.Scene.Parts, p => p.Id == "body");
        Assert.True(nuke.Doc.Scene.MaterialColors.ContainsKey("Nuke"));
        Assert.All(nuke.Doc.Scene.Parts, p => Assert.True(nuke.Doc.Scene.MaterialColors.ContainsKey(p.MaterialSlot)));

        // Nuclear missile definition.
        var nukeMissileBase = WorkshopTestSupport.NuclearMissileBase(catalog);
        var nukeMissile = WorkshopTestSupport.Open(catalog, nukeMissileBase, "NukeMissileW", "GPO-N Definition Workshop");
        Assert.Equal(XenKinds.Missile, nukeMissile.Entry.Kind);
        Assert.Equal(WorkshopContentType.Nuke, nukeMissile.Doc.ContentType);
        Assert.Equal("ordnance", nukeMissile.Module.Id);
        nukeMissile.Module.PrepareScene(nukeMissile.Doc);
        Assert.Contains(nukeMissile.Doc.Scene.Parts, p => p.Id == "nuke_core");
        Assert.True(nukeMissile.Doc.Scene.MaterialColors.ContainsKey("Nuke"));
    }

    [Fact]
    public void PrepareScene_Populates_Car_Scene()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Vehicle, "6x6_1_AA", "ApcW", "AFV6 Workshop");

        Assert.Equal(WorkshopContentType.Car, c.Doc.ContentType);
        Assert.Equal("ground", c.Module.Id);
        var scene = c.Doc.Scene;
        Assert.Equal("6x6_1_AA", scene.MeshName);
        Assert.Contains(scene.Parts, p => p.PartType == "hull");
        Assert.Contains(scene.Parts, p => p.PartType == "wheel");
        Assert.Contains(scene.Parts, p => p.PartType == "turret");
        Assert.Contains(scene.Parts, p => p.PartType == "engine");
        Assert.True(scene.Parts.Count >= 6);
        Assert.True(scene.Hardpoints.Count >= 2);
        Assert.All(scene.Hardpoints, h => Assert.False(string.IsNullOrWhiteSpace(h.Name)));
        Assert.True(scene.MaterialColors.ContainsKey("Main"));
        Assert.True(scene.MaterialColors.ContainsKey("Camo"));
        Assert.True(scene.MaterialColors.ContainsKey("Rubber"));
        Assert.All(scene.Parts, p => Assert.True(scene.MaterialColors.ContainsKey(p.MaterialSlot), $"Part {p.Id} has no colour for {p.MaterialSlot}."));
        Assert.Contains("No scanned mesh", scene.MeshDescription);

        var partsBefore = scene.Parts.Count;
        c.Module.PrepareScene(c.Doc);
        Assert.Equal(partsBefore, scene.Parts.Count);
    }

    [Fact]
    public void PrepareScene_Populates_Map_Preview_Mesh_And_Structure_Markers()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "XenonMesa", "Xenon Mesa");

        Assert.Equal(WorkshopContentType.Map, c.Doc.ContentType);
        Assert.Equal("map", c.Module.Id);
        var scene = c.Doc.Scene;

        Assert.False(scene.Mesh.IsEmpty);
        Assert.Equal("procedural-map-preview", scene.Mesh.Source);
        Assert.Equal(33 * 33, scene.Mesh.Vertices.Count);
        Assert.Equal(32 * 32 * 2, scene.Mesh.TriangleCount);
        Assert.Equal(81920f, scene.MapSizeX, 1);
        Assert.Equal(81920f, scene.MapSizeY, 1);
        Assert.Equal(45f, scene.Latitude, 3);
        Assert.Equal("Assets/Scenes/GameWorld/GameWorld.unity", scene.RootScene);
        Assert.Equal("Assets/Terrain/Terrain1/Terrain1_additive.unity", scene.TerrainScene);
        Assert.Contains("NOT the game's terrain", scene.MeshDescription);
        Assert.Contains("procedural preview", scene.MeshDescription);
        Assert.Equal("procedural-map-preview", scene.Mesh.Source);

        foreach (var slot in new[] { "Terrain", "Water", "Road", "Airbase", "Spawn", "Grid" })
            Assert.True(scene.MaterialColors.ContainsKey(slot), $"Missing map colour slot {slot}.");
        Assert.Contains(scene.Parts, p => p.PartType == "terrain");
        Assert.Contains(scene.Parts, p => p.PartType == "grid");
        Assert.Equal(2, scene.Parts.Count(p => p.PartType == "airbase")); // mock Heartland has 2 airbases
        Assert.Single(scene.Parts, p => p.PartType == "spawn");      // and 1 capture/spawn point
        Assert.All(scene.Parts.Where(p => p.PartType == "airbase"), p => Assert.False(string.IsNullOrWhiteSpace(p.Label)));

        var parts = scene.Parts.Count;
        var verts = scene.Mesh.Vertices.Count;
        c.Module.PrepareScene(c.Doc);
        Assert.Equal(parts, scene.Parts.Count);
        Assert.Equal(verts, scene.Mesh.Vertices.Count);
    }

    private static IEnumerable<(string Label, Func<GameCatalog, WorkshopCase> Create, string PresetId)> PresetCases()
    {
        yield return ("aircraft", cat => WorkshopTestSupport.OpenCatalog(cat, XenKinds.Aircraft, "CAS1", "PresetPlane", "Preset Plane"), "interceptor");
        yield return ("weapon-missile", cat => WorkshopTestSupport.OpenCatalog(cat, XenKinds.Weapon, "bomb_125_single", "PresetBomb", "Preset Bomb"), "high_drag_bomb");
        yield return ("missile-definition", cat => WorkshopTestSupport.OpenCatalog(cat, XenKinds.Missile, "bomb_125_HD", "PresetMissile", "Preset Missile"), "glide_bomb");
        yield return ("nuke-weapon", cat => WorkshopTestSupport.Open(cat, WorkshopTestSupport.NuclearWeaponBase(cat), "PresetNuke", "Preset Nuke"), "strategic_nuke");
        yield return ("nuke-missile-definition", cat => WorkshopTestSupport.Open(cat, WorkshopTestSupport.NuclearMissileBase(cat), "PresetNukeDef", "Preset Nuke Definition"), "tactical_nuke");
        yield return ("vehicle", cat => WorkshopTestSupport.OpenCatalog(cat, XenKinds.Vehicle, "6x6_1_AA", "PresetCar", "Preset Car"), "apc");
        yield return ("map", cat => WorkshopTestSupport.OpenCatalog(cat, XenKinds.Map, "Heartland", "PresetMap", "Preset Map"), "boreal");
    }

    [Fact]
    public void Presets_Exist_And_Change_Values_For_Every_Content_Type()
    {
        foreach (var (label, create, presetId) in PresetCases())
        {
            var catalog = WorkshopTestSupport.NewCatalog();
            var c = create(catalog);
            var presets = c.Module.Presets(c.Doc);
            Assert.True(presets.Count >= 2, $"{label}: expected at least 2 presets, got {presets.Count}.");
            Assert.Contains(presets, p => p.Id == presetId);
            Assert.All(presets, p =>
            {
                Assert.False(string.IsNullOrWhiteSpace(p.Id));
                Assert.False(string.IsNullOrWhiteSpace(p.Name));
                Assert.False(string.IsNullOrWhiteSpace(p.Description));
            });

            var before = new Dictionary<string, JsonElement>(c.Entry.Values);
            c.Module.ApplyPreset(c.Doc, presetId, out var message);

            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.DoesNotContain("Unknown", message, StringComparison.OrdinalIgnoreCase);
            var changed = c.Entry.Values.Count(pair => !before.TryGetValue(pair.Key, out var old) || !XenValue.ScalarEquals(old, pair.Value));
            Assert.True(changed > 0, $"{label}: preset '{presetId}' changed no values. Message: {message}");
        }

        // Spot-check the values for each family so a preset cannot pass by only renaming a field.
        var catalog2 = WorkshopTestSupport.NewCatalog();
        var plane = WorkshopTestSupport.OpenCatalog(catalog2, XenKinds.Aircraft, "CAS1", "SpotPlane", "Spot Plane");
        plane.Module.ApplyPreset(plane.Doc, "interceptor", out _);
        Assert.True(plane.Entry.IsModified("parameters.maxSpeed"));
        Assert.NotEqual("215", plane.Doc.FieldValue("parameters.maxSpeed"));

        var weapon = WorkshopTestSupport.OpenCatalog(catalog2, XenKinds.Weapon, "bomb_125_single", "SpotBomb", "Spot Bomb");
        weapon.Module.ApplyPreset(weapon.Doc, "high_drag_bomb", out _);
        Assert.True(weapon.Entry.IsModified("weapon.pierceDamage"));
        Assert.Equal("250", weapon.Doc.FieldValue("weapon.pierceDamage"));

        var missile = WorkshopTestSupport.OpenCatalog(catalog2, XenKinds.Missile, "bomb_125_HD", "SpotMissile", "Spot Missile");
        missile.Module.ApplyPreset(missile.Doc, "glide_bomb", out _);
        Assert.True(missile.Entry.IsModified("definition.mass"));
        Assert.Equal("270", missile.Doc.FieldValue("definition.mass"));

        var nuke = WorkshopTestSupport.Open(catalog2, WorkshopTestSupport.NuclearWeaponBase(catalog2), "SpotNuke", "Spot Nuke");
        nuke.Module.ApplyPreset(nuke.Doc, "strategic_nuke", out _);
        Assert.True(nuke.Entry.IsModified("weapon.strategic"));
        Assert.Equal("true", nuke.Doc.FieldValue("weapon.strategic"));
        Assert.Equal("1000", nuke.Doc.FieldValue("weapon.pK"));

        var car = WorkshopTestSupport.OpenCatalog(catalog2, XenKinds.Vehicle, "6x6_1_AA", "SpotCar", "Spot Car");
        car.Module.ApplyPreset(car.Doc, "apc", out _);
        var carChanged = car.Entry.Values.Count(pair => !car.Entry.BaseValues.TryGetValue(pair.Key, out var baseValue) || !XenValue.ScalarEquals(baseValue, pair.Value));
        Assert.True(carChanged > 0);

        var map = WorkshopTestSupport.OpenCatalog(catalog2, XenKinds.Map, "Heartland", "SpotMap", "Spot Map");
        map.Module.ApplyPreset(map.Doc, "boreal", out _);
        Assert.True(map.Entry.IsModified("settings.latitude"));
        Assert.Equal("62", map.Doc.FieldValue("settings.latitude"));
        Assert.Equal(62f, map.Doc.Scene.Latitude, 3);
    }

    [Fact]
    public void Unknown_Preset_Returns_A_Message_And_Does_Not_Throw()
    {
        foreach (var (label, create, _) in PresetCases())
        {
            var c = create(WorkshopTestSupport.NewCatalog());
            var before = new Dictionary<string, JsonElement>(c.Entry.Values);
            c.Module.ApplyPreset(c.Doc, "preset-that-does-not-exist", out var message);
            Assert.False(string.IsNullOrWhiteSpace(message), $"{label}: no message for an unknown preset.");
            Assert.Contains("Unknown", message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before.Count, c.Entry.Values.Count);
            foreach (var pair in before) Assert.True(c.Entry.Values.TryGetValue(pair.Key, out var after) && XenValue.ScalarEquals(pair.Value, after));
        }
    }

    [Fact]
    public void StatGroups_Return_Fields_That_Exist_In_The_Document()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var cases = new List<(string Label, WorkshopCase Case)>
        {
            ("aircraft", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "StatsPlane", "Stats Plane")),
            ("weapon", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Weapon, "bomb_125_single", "StatsBomb", "Stats Bomb")),
            ("missile", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Missile, "bomb_125_HD", "StatsMissile", "Stats Missile")),
            ("nuke", WorkshopTestSupport.Open(catalog, WorkshopTestSupport.NuclearWeaponBase(catalog), "StatsNuke", "Stats Nuke")),
            ("car", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Vehicle, "6x6_1_AA", "StatsCar", "Stats Car")),
            ("map", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "StatsMap", "Stats Map"))
        };

        foreach (var (label, c) in cases)
        {
            c.Module.PrepareScene(c.Doc);
            var groups = c.Module.StatGroups(c.Doc);
            Assert.NotEmpty(groups);
            Assert.True(groups.Any(g => g.Fields.Count > 0), $"{label}: no stat fields were returned.");
            foreach (var group in groups)
            {
                Assert.False(string.IsNullOrWhiteSpace(group.Title), $"{label}: group has no title.");
                foreach (var field in group.Fields)
                {
                    Assert.False(string.IsNullOrWhiteSpace(field.Path), $"{label}: a stat field has no path.");
                    Assert.False(string.IsNullOrWhiteSpace(field.Label), $"{label}/{field.Path}: no label.");
                    Assert.True(c.Doc.TryGetField(field.Path, out var current), $"{label}: stat field '{field.Path}' does not exist in the document.");
                    Assert.Equal(current, field.Value);
                    var virtualOrdnance = field.Path == WorkshopDocument.OrdnanceBlastYieldField || field.Path == WorkshopDocument.OrdnancePierceDamageField;
                    Assert.True(virtualOrdnance || c.Entry.BaseValues.ContainsKey(field.Path) || c.Entry.Values.ContainsKey(field.Path) || (c.Doc.BaseEntry?.Values.ContainsKey(field.Path) ?? false),
                        $"{label}: stat field '{field.Path}' is not part of the entry values.");
                }
            }
        }
    }

    [Fact]
    public void Sane_Clones_Validate_Without_Errors()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var cases = new List<(string Label, WorkshopCase Case)>
        {
            ("aircraft", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "SanePlane", "Sane Plane")),
            ("weapon", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Weapon, "bomb_125_single", "SaneBomb", "Sane Bomb")),
            ("missile", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Missile, "bomb_125_HD", "SaneMissile", "Sane Missile")),
            ("nuke", WorkshopTestSupport.Open(catalog, WorkshopTestSupport.NuclearWeaponBase(catalog), "SaneNuke", "Sane Nuke")),
            ("nuke-definition", WorkshopTestSupport.Open(catalog, WorkshopTestSupport.NuclearMissileBase(catalog), "SaneNukeDef", "Sane Nuke Definition")),
            ("car", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Vehicle, "6x6_1_AA", "SaneCar", "Sane Car")),
            ("map", WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "SaneMap", "Sane Map"))
        };

        foreach (var (label, c) in cases)
        {
            c.Module.PrepareScene(c.Doc);
            var issues = c.Module.Validate(c.Doc);
            Assert.True(issues.All(i => !i.IsError), $"{label}: sane clone has errors: {string.Join(" | ", issues.Where(i => i.IsError).Select(i => i.ToString()))}");
            Assert.All(issues, i => Assert.False(string.IsNullOrWhiteSpace(i.Code)));
            Assert.All(issues, i => Assert.False(string.IsNullOrWhiteSpace(i.Message)));
        }
    }

    [Fact]
    public void Aircraft_Validation_Reports_Bad_Stats_And_Hardpoints()
    {
        var c = WorkshopTestSupport.OpenCatalog(WorkshopTestSupport.NewCatalog(), XenKinds.Aircraft, "CAS1", "BadPlane", "Bad Plane");
        Assert.True(c.Doc.SetField("parameters.maxSpeed", "0", out var error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "aircraft.maxSpeed");
        c.Entry.ResetValue("parameters.maxSpeed");

        Assert.True(c.Doc.SetField("parameters.aircraftGLimit", "-1", out error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "aircraft.glimit");
        c.Entry.ResetValue("parameters.aircraftGLimit");

        Assert.True(c.Doc.SetField("definition.mass", "-5", out error), error);
        var massIssues = c.Module.Validate(c.Doc);
        Assert.Contains(massIssues, i => i.IsError && i.Code == "aircraft.mass.negative");
        Assert.Contains(massIssues, i => !i.IsError && i.Code == "aircraft.mass");
        c.Entry.ResetValue("definition.mass");

        c.Doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "Bad station", Index = -1, AircraftKey = c.Entry.Key });
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "aircraft.hardpoint.index");
    }

    [Fact]
    public void Ground_Validation_Reports_Bad_Values_And_Missing_Turret()
    {
        var c = WorkshopTestSupport.OpenCatalog(WorkshopTestSupport.NewCatalog(), XenKinds.Vehicle, "6x6_1_AA", "BadCar", "Bad Car");

        Assert.True(c.Doc.SetField("definition.value", "-5", out var error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "ground.value");
        c.Entry.ResetValue("definition.value");

        Assert.True(c.Doc.SetField("definition.captureCapacity", "-1", out error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "ground.captureCapacity");
        c.Entry.ResetValue("definition.captureCapacity");

        Assert.True(c.Doc.SetField("definition.armorTier", "-1", out error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "ground.armorTier");
        c.Entry.ResetValue("definition.armorTier");

        c.Doc.Scene.Parts.Clear();
        Assert.Contains(c.Module.Validate(c.Doc), i => !i.IsError && i.Code == "ground.noTurret");
    }

    [Fact]
    public void Map_Validation_Reports_Bad_Latitude_Size_And_Scene()
    {
        var c = WorkshopTestSupport.OpenCatalog(WorkshopTestSupport.NewCatalog(), XenKinds.Map, "Heartland", "BadMap", "Bad Map");

        Assert.True(c.Doc.SetField("settings.latitude", "99", out var error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "map.latitude.range");
        c.Entry.ResetValue("settings.latitude");

        Assert.True(c.Doc.SetField("settings.mapSize.x", "0", out error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "map.size.invalid");
        c.Entry.ResetValue("settings.mapSize.x");

        Assert.True(c.Doc.SetField("map.additiveScene", "../evil.unity", out error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "map.scene.unsafe");
        c.Entry.ResetValue("map.additiveScene");

        Assert.True(c.Doc.SetField("map.rootScene", "", out error), error);
        Assert.Contains(c.Module.Validate(c.Doc), i => i.IsError && i.Code == "map.scene.empty");
        c.Entry.ResetValue("map.rootScene");

        var issues = c.Module.Validate(c.Doc);
        Assert.Contains(issues, i => !i.IsError && i.Code == "map.scene.base-reuse");
        Assert.Contains(issues, i => !i.IsError && i.Code == "map.new.no-settings");
        Assert.DoesNotContain(issues, i => i.IsError);
    }

    [Fact]
    public void Ordnance_Validation_Reports_Nuclear_Ammo_Mass_And_Hardpoint_Problems()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var nuke = WorkshopTestSupport.Open(catalog, WorkshopTestSupport.NuclearWeaponBase(catalog), "BadNuke", "Bad Nuke");

        Assert.True(nuke.Doc.SetField("weapon.nuclear", "false", out var error), error);
        Assert.Contains(nuke.Module.Validate(nuke.Doc), i => i.IsError && i.Code == "ordnance.nuke.flag");
        nuke.Entry.ResetValue("weapon.nuclear");

        Assert.True(nuke.Doc.SetField("mount.ammo", "0", out error), error);
        Assert.Contains(nuke.Module.Validate(nuke.Doc), i => !i.IsError && i.Code == "ordnance.weapon.ammo");
        nuke.Entry.ResetValue("mount.ammo");

        Assert.True(nuke.Doc.SetField("weapon.blastDamage", "0", out error), error);
        Assert.Contains(nuke.Module.Validate(nuke.Doc), i => !i.IsError && i.Code == "ordnance.nuke.blast");
        nuke.Entry.ResetValue("weapon.blastDamage");

        var nukeDef = WorkshopTestSupport.Open(catalog, WorkshopTestSupport.NuclearMissileBase(catalog), "BadNukeDef", "Bad Nuke Definition");
        var defIssues = nukeDef.Module.Validate(nukeDef.Doc);
        Assert.Contains(defIssues, i => !i.IsError && i.Code == "ordnance.nuke.definitionOnly");
        Assert.DoesNotContain(defIssues, i => i.IsError);

        var missile = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Missile, "bomb_125_HD", "BadMissile", "Bad Missile");
        Assert.True(missile.Doc.SetField("definition.mass", "0", out error), error);
        Assert.Contains(missile.Module.Validate(missile.Doc), i => !i.IsError && i.Code == "ordnance.missile.mass");

        var weapon = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Weapon, "bomb_125_single", "BadBomb", "Bad Bomb");
        weapon.Entry.Integration.AutoHardpoints = false;
        weapon.Entry.Integration.Hardpoints.Clear();
        Assert.Contains(weapon.Module.Validate(weapon.Doc), i => !i.IsError && i.Code == "ordnance.hardpoints.none");
    }

    [Fact]
    public void SetField_Rejects_NonNumeric_Text_And_Provides_An_Error()
    {
        var c = WorkshopTestSupport.OpenCatalog(WorkshopTestSupport.NewCatalog(), XenKinds.Aircraft, "CAS1", "TextPlane", "Text Plane");
        var ok = c.Doc.SetField("definition.mass", "not-a-number", out var error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(c.Entry.IsModified("definition.mass"));
        Assert.True(c.Doc.TryGetField("definition.mass", out var value));
        Assert.Equal("10620", value);

        Assert.True(c.Doc.SetField("definition.mass", "11000", out error), error);
        Assert.Equal("11000", c.Doc.FieldValue("definition.mass"));
        Assert.True(c.Entry.IsModified("definition.mass"));
    }
}
