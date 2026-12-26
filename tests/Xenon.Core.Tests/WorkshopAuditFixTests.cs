using System;
using System.Collections.Generic;
using System.Linq;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Workshop;
using Xunit;

namespace Xenon.Core.Tests;

/// <summary>Regression tests for loader/exporter/editor fixes: hardpoint sync, map scene sync, real warhead values.</summary>
public class WorkshopAuditFixTests
{
    [Fact]
    public void Hardpoint_Sync_Rebuilds_Weapon_Integration_And_Drops_Stale_Targets()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Weapon, "bomb_125_single", "bombSyncW", "Synced Bomb");
        var doc = c.Doc;

        // Stale explicit target from an earlier edit, no matching scene marker.
        c.Entry.Integration.Hardpoints.Add(new XenHardpointTarget { Aircraft = "UFO", Indices = { 3, 7 } });
        doc.Scene.Hardpoints.Clear();
        doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "hp-CAS1", AircraftKey = "CAS1", Index = 0, X = 1f });
        doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "hp-no-aircraft", AircraftKey = "  ", Index = 4 });
        doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "hp-negative", AircraftKey = "CAS1", Index = -1 });

        var count = WorkshopHardpointSync.SyncIntegration(doc);

        Assert.Equal(1, count);
        var target = Assert.Single(c.Entry.Integration.Hardpoints);
        Assert.Equal("CAS1", target.Aircraft);
        Assert.Equal(new List<int> { 0 }, target.Indices);

        // Editing the marker moves the explicit target; old aircraft/index is dropped.
        doc.Scene.Hardpoints[0].AircraftKey = "SAH70";
        doc.Scene.Hardpoints[0].Index = 2;
        doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "hp-SAH70-5", AircraftKey = "SAH70", Index = 5 });
        doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "hp-CAS1-1", AircraftKey = "CAS1", Index = 1 });
        count = WorkshopHardpointSync.SyncIntegration(doc);

        Assert.Equal(3, count);
        Assert.Equal(2, c.Entry.Integration.Hardpoints.Count);
        var sah = c.Entry.Integration.Hardpoints.Single(h => h.Aircraft == "SAH70");
        Assert.Equal(new List<int> { 2, 5 }, sah.Indices);
        Assert.Equal(new List<int> { 1 }, c.Entry.Integration.Hardpoints.Single(h => h.Aircraft == "CAS1").Indices);

        // Removing every marker clears the explicit targets instead of leaving stale ones behind.
        doc.Scene.Hardpoints.Clear();
        Assert.Equal(0, WorkshopHardpointSync.SyncIntegration(doc));
        Assert.Empty(c.Entry.Integration.Hardpoints);

        // Non-weapon entries keep integration untouched: their hardpoint markers are scene metadata only.
        var plane = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "CAS1Sync", "Synced Plane");
        plane.Entry.Integration.Hardpoints.Add(new XenHardpointTarget { Aircraft = "UFO", Indices = { 1 } });
        plane.Doc.Scene.Hardpoints.Clear();
        plane.Doc.Scene.Hardpoints.Add(new WorkshopHardpoint { Name = "marker", AircraftKey = "CAS1", Index = 0 });
        Assert.Equal(1, WorkshopHardpointSync.SyncIntegration(plane.Doc));
        Assert.Equal("UFO", Assert.Single(plane.Entry.Integration.Hardpoints).Aircraft);
    }

    [Fact]
    public void Map_Export_Syncs_Scene_Map_Fields_From_Entry_Values()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "ValleySync", "Valley Sync");

        Assert.True(c.Doc.SetField("settings.latitude", "61.5", out var error), error);
        Assert.True(c.Doc.SetField("settings.mapSize.x", "90000", out error), error);
        Assert.True(c.Doc.SetField("settings.mapSize.y", "72000", out error), error);
        Assert.True(c.Doc.SetField("map.rootScene", "Assets/Scenes/GameWorld/CustomWorld.unity", out error), error);
        Assert.True(c.Doc.SetField("map.additiveScene", "Assets/Terrain/Custom/Custom_additive.unity", out error), error);

        // No explicit SyncMapSceneFromFields() here: export itself must keep the scene fields in step with the entry.
        var preview = CleanWorkshopExporter.ExportPreview(c.Doc);
        Assert.True(preview.Validation.IsValid, preview.Validation.Format());
        var scene = XenJson.Deserialize<WorkshopSceneAsset>(preview.SceneJson);
        Assert.NotNull(scene.Map);
        Assert.Equal("Assets/Scenes/GameWorld/CustomWorld.unity", scene.Map!.RootScene);
        Assert.Equal("Assets/Terrain/Custom/Custom_additive.unity", scene.Map.TerrainScene);
        Assert.Equal(90000f, scene.Map.MapSizeX);
        Assert.Equal(72000f, scene.Map.MapSizeY);
        Assert.Equal(61.5f, scene.Map.Latitude, 3);
        Assert.Equal(61.5f, c.Doc.Scene.Latitude, 3);
        Assert.Equal("Assets/Scenes/GameWorld/CustomWorld.unity", c.Doc.Scene.RootScene);
    }

    [Fact]
    public void Ordnance_Real_Warhead_Fields_Are_Editable_Exported_And_Reloaded()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var nuclearBase = WorkshopTestSupport.NuclearWeaponBase(catalog);
        var c = WorkshopTestSupport.Open(catalog, nuclearBase, "nuclearBomb1_workshop", "GPO-N Workshop (20kt)");
        var doc = c.Doc;

        Assert.Equal(WorkshopContentType.Nuke, doc.ContentType);
        Assert.True(doc.TryGetField(WorkshopDocument.OrdnanceBlastYieldField, out var emptyYield));
        Assert.Equal(string.Empty, emptyYield);
        Assert.False(doc.IsModified(WorkshopDocument.OrdnanceBlastYieldField));

        Assert.True(doc.SetField(WorkshopDocument.OrdnanceBlastYieldField, "20000000", out var error), error);
        Assert.True(doc.SetField(WorkshopDocument.OrdnancePierceDamageField, "900", out error), error);
        Assert.Equal("20000000", doc.FieldValue(WorkshopDocument.OrdnanceBlastYieldField));
        Assert.Equal("900", doc.FieldValue(WorkshopDocument.OrdnancePierceDamageField));
        Assert.True(doc.IsModified(WorkshopDocument.OrdnanceBlastYieldField));
        Assert.True(doc.IsModified(WorkshopDocument.OrdnancePierceDamageField));

        // Invalid values are rejected and leave the stored value intact.
        Assert.False(doc.SetField(WorkshopDocument.OrdnanceBlastYieldField, "not-a-number", out error));
        Assert.NotEmpty(error);
        Assert.False(doc.SetField(WorkshopDocument.OrdnanceBlastYieldField, "-5", out error));
        Assert.Equal("20000000", doc.FieldValue(WorkshopDocument.OrdnanceBlastYieldField));

        var statGroups = c.Module.StatGroups(doc);
        var warhead = Assert.Single(statGroups, g => g.Fields.Any(f => f.Path == WorkshopDocument.OrdnanceBlastYieldField));
        Assert.Equal("20000000", warhead.Fields.Single(f => f.Path == WorkshopDocument.OrdnanceBlastYieldField).Value);
        Assert.Equal("900", warhead.Fields.Single(f => f.Path == WorkshopDocument.OrdnancePierceDamageField).Value);

        var preview = CleanWorkshopExporter.ExportPreview(doc);
        Assert.True(preview.Validation.IsValid, preview.Validation.Format());
        var sceneAsset = XenJson.Deserialize<WorkshopSceneAsset>(preview.SceneJson);
        Assert.NotNull(sceneAsset.Ordnance);
        Assert.Equal(20000000f, sceneAsset.Ordnance!.BlastYield);
        Assert.Equal(900f, sceneAsset.Ordnance.PierceDamage);

        using var temp = new TempFolder("xenon-workshop-ordnance");
        var path = temp.Combine("nuke-workshop.xen");
        var save = CleanWorkshopExporter.ExportAndSave(doc, path);
        Assert.True(save.IsValid, save.Format());
        var saved = XenPackageReader.Read(path, loadAssets: true);
        var draft2 = XenModDraft.FromPackage(saved, catalog);
        var entry2 = draft2.Entries.Single(e => e.Kind == XenKinds.Weapon && e.Key == "nuclearBomb1_workshop");
        var base2 = catalog.Find(XenKinds.Weapon, nuclearBase.BasedOn);
        var doc2 = new WorkshopDocument(draft2, entry2, catalog, base2);
        Assert.True(CleanWorkshopExporter.LoadFromPackage(doc2));
        Assert.Equal(20000000f, doc2.Scene.OrdnanceBlastYield);
        Assert.Equal(900f, doc2.Scene.OrdnancePierceDamage);
        Assert.Equal("20000000", doc2.FieldValue(WorkshopDocument.OrdnanceBlastYieldField));
        Assert.Equal("900", doc2.FieldValue(WorkshopDocument.OrdnancePierceDamageField));

        // The loader reads the same fields from assets/workshop/<id>.json.
        var packageEntry = saved.FindEntry(entry2.Id)!;
        var loaderAssets = Xenon.Core.Workshop.WorkshopAssetReader.Read(packageEntry, saved);
        Assert.NotNull(loaderAssets?.Scene?.Ordnance);
        Assert.Equal(20000000f, loaderAssets!.Scene!.Ordnance!.BlastYield);
        Assert.Equal(900f, loaderAssets.Scene.Ordnance.PierceDamage);

        // Empty clears the value; with both cleared the scene stores no ordnance block.
        Assert.True(doc.SetField(WorkshopDocument.OrdnanceBlastYieldField, "", out error), error);
        Assert.False(doc.IsModified(WorkshopDocument.OrdnanceBlastYieldField));
        Assert.True(doc.SetField(WorkshopDocument.OrdnancePierceDamageField, "0", out error), error);
        Assert.False(doc.IsModified(WorkshopDocument.OrdnancePierceDamageField));
        var clearedPreview = CleanWorkshopExporter.ExportPreview(doc);
        Assert.True(clearedPreview.Validation.IsValid, clearedPreview.Validation.Format());
        var clearedScene = XenJson.Deserialize<WorkshopSceneAsset>(clearedPreview.SceneJson);
        Assert.Null(clearedScene.Ordnance);

        // Missile definitions expose the same virtual fields.
        var missileBase = WorkshopTestSupport.NuclearMissileBase(catalog);
        var m = WorkshopTestSupport.Open(catalog, missileBase, "nuclearBomb1_workshop_def", "GPO-N Workshop Def");
        Assert.True(m.Doc.SetField(WorkshopDocument.OrdnanceBlastYieldField, "1500000", out error), error);
        Assert.Contains(m.Module.StatGroups(m.Doc), g => g.Fields.Any(f => f.Path == WorkshopDocument.OrdnanceBlastYieldField && f.Value == "1500000"));
    }
}
