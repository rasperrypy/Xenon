using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.GameScanner;
using Xenon.Workshop;
using Xunit;

namespace Xenon.Core.Tests;

public class WorkshopExportTests
{
    private static WorkshopCase CreatePlaneCase(GameCatalog catalog, string newKey = "VigilantW", string newName = "SAH-70 Workshop")
    {
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", newKey, newName);
        c.Module.PrepareScene(c.Doc);
        var mesh = EditableMesh.Box(2.4f, 1.8f, 6.2f, "custom-hull");
        mesh.Source = "obj-import";
        c.Doc.Scene.Mesh = mesh;
        c.Doc.Scene.MeshName = "custom-hull";
        c.Doc.Scene.MeshDescription = "Imported test hull.";
        c.Doc.Scene.Parts[0].X += 0.5f;
        c.Doc.Scene.Hardpoints[0].WeaponKey = "GunpodW";
        return c;
    }

    [Fact]
    public void ExportPreview_Attaches_Workshop_Scene_Mesh_And_Materials_With_Valid_Hashes()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreatePlaneCase(catalog);

        var preview = CleanWorkshopExporter.ExportPreview(c.Doc);

        Assert.True(preview.Validation.IsValid, preview.Validation.Format());
        Assert.DoesNotContain(preview.Validation.Issues, i => i.Severity == XenIssueSeverity.Error);
        Assert.NotNull(preview.MeshObj);
        Assert.Contains("v ", preview.MeshObj);
        Assert.Contains("f ", preview.MeshObj);
        Assert.NotNull(preview.MaterialsJson);

        var scenePath = CleanWorkshopExporter.ScenePath(c.Entry);
        var meshPath = CleanWorkshopExporter.MeshPath(c.Entry);
        var materialsPath = CleanWorkshopExporter.MaterialsPath(c.Entry);
        Assert.Equal("assets/workshop/" + c.Entry.Id + ".json", scenePath);
        Assert.Equal("assets/meshes/" + c.Entry.Id + ".obj", meshPath);
        Assert.Equal("assets/materials/" + c.Entry.Id + ".json", materialsPath);
        Assert.Equal(3, preview.AttachedPaths.Count);
        Assert.Contains(scenePath, preview.AttachedPaths);
        Assert.Contains(meshPath, preview.AttachedPaths);
        Assert.Contains(materialsPath, preview.AttachedPaths);

        var sceneRef = c.Entry.Assets.Single(a => a.Path == scenePath);
        var meshRef = c.Entry.Assets.Single(a => a.Path == meshPath);
        var materialsRef = c.Entry.Assets.Single(a => a.Path == materialsPath);
        Assert.Equal(CleanWorkshopExporter.SceneRole, sceneRef.Role);
        Assert.Equal(CleanWorkshopExporter.MeshRole, meshRef.Role);
        Assert.Equal(CleanWorkshopExporter.MaterialsRole, materialsRef.Role);
        Assert.Equal(XenHashing.Sha256Hex(c.Draft.Assets[scenePath]).ToLowerInvariant(), (sceneRef.Sha256 ?? string.Empty).ToLowerInvariant());
        Assert.Equal(XenHashing.Sha256Hex(c.Draft.Assets[meshPath]).ToLowerInvariant(), (meshRef.Sha256 ?? string.Empty).ToLowerInvariant());
        Assert.Equal(XenHashing.Sha256Hex(c.Draft.Assets[materialsPath]).ToLowerInvariant(), (materialsRef.Sha256 ?? string.Empty).ToLowerInvariant());
        Assert.Contains(c.Entry.Assets, a => a.Role == "cloneRecipe" && a.Path.StartsWith("assets/clones/", StringComparison.OrdinalIgnoreCase));

        var sceneAsset = XenJson.Deserialize<WorkshopSceneAsset>(preview.SceneJson);
        Assert.Equal(1, sceneAsset.SchemaVersion);
        Assert.Equal(c.Entry.Id, sceneAsset.EntryId);
        Assert.Equal(XenKinds.Aircraft, sceneAsset.Kind);
        Assert.Equal("Plane", sceneAsset.ContentType);
        Assert.Equal(c.Entry.Name, sceneAsset.Name);
        Assert.Equal("custom-hull", sceneAsset.MeshName);
        Assert.Equal("obj-import", sceneAsset.MeshSource);
        Assert.Equal("Imported test hull.", sceneAsset.MeshDescription);
        Assert.Equal(c.Doc.Scene.Parts.Count, sceneAsset.Parts.Count);
        Assert.Equal(c.Doc.Scene.Parts[0].X, sceneAsset.Parts[0].X, 3);
        Assert.Equal(c.Doc.Scene.Hardpoints.Count, sceneAsset.Hardpoints.Count);
        Assert.Equal("GunpodW", sceneAsset.Hardpoints[0].WeaponKey);
        Assert.Equal(0, sceneAsset.Hardpoints[0].Index);
        Assert.Null(sceneAsset.Map);
        Assert.Contains("Main", sceneAsset.MaterialColors.Keys);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), sceneAsset.MaterialColors["Main"].ToLowerInvariant());

        var materialsAsset = XenJson.Deserialize<WorkshopMaterialsAsset>(preview.MaterialsJson!);
        Assert.Equal(c.Entry.Id, materialsAsset.EntryId);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), materialsAsset.Colors["Main"].ToLowerInvariant());
    }

    [Fact]
    public void ExportAndSave_Writes_One_Readable_Xen_With_Workshop_Assets()
    {
        using var temp = new TempFolder("xenon-workshop-export");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreatePlaneCase(catalog);
        var path = temp.Combine("workshop-plane.xen");

        var saveResult = CleanWorkshopExporter.ExportAndSave(c.Doc, path);

        Assert.True(saveResult.IsValid, saveResult.Format());
        Assert.True(File.Exists(path));
        var fileValidation = XenPackageReader.ValidateFile(path, "0.35.4");
        Assert.True(fileValidation.IsValid, fileValidation.Format());

        var saved = XenPackageReader.Read(path, loadAssets: true);
        Assert.Equal(WorkshopTestSupport.ManifestId, saved.Manifest.Id);
        Assert.True(XenValidator.Validate(saved, "0.35.4", checkAssetHashes: true).IsValid);
        var savedEntry = saved.FindEntry(c.Entry.Id);
        Assert.NotNull(savedEntry);
        Assert.Equal(c.Entry.Key, savedEntry!.Key);
        Assert.Equal(XenModes.New, savedEntry.Mode);
        Assert.Contains(saved.Menu.Items, m => m.EntryId == c.Entry.Id);

        var scenePath = CleanWorkshopExporter.ScenePath(c.Entry);
        var meshPath = CleanWorkshopExporter.MeshPath(c.Entry);
        var materialsPath = CleanWorkshopExporter.MaterialsPath(c.Entry);
        Assert.True(saved.HasAsset(scenePath));
        Assert.True(saved.HasAsset(meshPath));
        Assert.True(saved.HasAsset(materialsPath));
        Assert.True(saved.Assets.ContainsKey(scenePath));
        Assert.True(saved.Assets.ContainsKey(meshPath));
        Assert.True(saved.Assets.ContainsKey(materialsPath));
        Assert.Contains("v ", Encoding.UTF8.GetString(saved.Assets[meshPath]));
        Assert.Contains("\"Main\"", Encoding.UTF8.GetString(saved.Assets[materialsPath]));

        foreach (var assetPath in new[] { scenePath, meshPath, materialsPath })
        {
            var asset = savedEntry.Assets.Single(a => a.Path == assetPath);
            Assert.False(string.IsNullOrWhiteSpace(asset.Sha256));
            Assert.Equal(XenHashing.Sha256Hex(saved.Assets[assetPath]).ToLowerInvariant(), (asset.Sha256 ?? string.Empty).ToLowerInvariant());
        }

        using var zip = ZipFile.OpenRead(path);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("manifest.json", names);
        Assert.Contains("content/" + c.Entry.Id + ".json", names);
        Assert.Contains("menu/xenon-menu.json", names);
        Assert.Contains(scenePath, names);
        Assert.Contains(meshPath, names);
        Assert.Contains(materialsPath, names);
        Assert.Contains(names, n => n.StartsWith("assets/clones/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ReExport_Replaces_Workshop_Assets_And_Keeps_Unrelated_Assets()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreatePlaneCase(catalog);
        var scenePath = CleanWorkshopExporter.ScenePath(c.Entry);
        var meshPath = CleanWorkshopExporter.MeshPath(c.Entry);
        var materialsPath = CleanWorkshopExporter.MaterialsPath(c.Entry);

        var first = CleanWorkshopExporter.ExportPreview(c.Doc);
        Assert.True(first.Validation.IsValid, first.Validation.Format());
        var cloneRecipe = c.Entry.Assets.Single(a => a.Role == "cloneRecipe");
        var firstSceneHash = c.Entry.Assets.Single(a => a.Path == scenePath).Sha256;

        // An unrelated asset on the same entry must survive every workshop export.
        var notesPath = "assets/notes/readme.txt";
        var notesBytes = Encoding.UTF8.GetBytes("keep me\n");
        c.Draft.Assets[notesPath] = notesBytes;
        c.Entry.Assets.Add(new XenAssetRef { Path = notesPath, Role = "notes", Sha256 = XenHashing.Sha256Hex(notesBytes), Description = "Unrelated owner note." });

        c.Doc.Scene.Parts[0].Label = "Renamed hull";
        var second = CleanWorkshopExporter.ExportPreview(c.Doc);

        Assert.True(second.Validation.IsValid, second.Validation.Format());
        Assert.Single(c.Entry.Assets, a => a.Path == scenePath);
        Assert.Single(c.Entry.Assets, a => a.Path == meshPath);
        Assert.Single(c.Entry.Assets, a => a.Path == materialsPath);
        Assert.Equal(1, c.Entry.Assets.Count(a => a.Role == CleanWorkshopExporter.SceneRole));
        Assert.Equal(1, c.Entry.Assets.Count(a => a.Role == CleanWorkshopExporter.MeshRole));
        Assert.Equal(1, c.Entry.Assets.Count(a => a.Role == CleanWorkshopExporter.MaterialsRole));
        Assert.Contains(c.Entry.Assets, a => a.Path == cloneRecipe.Path && a.Role == cloneRecipe.Role);
        var notesRef = c.Entry.Assets.Single(a => a.Path == notesPath);
        Assert.Equal("notes", notesRef.Role);
        Assert.Equal(XenHashing.Sha256Hex(notesBytes).ToLowerInvariant(), (notesRef.Sha256 ?? string.Empty).ToLowerInvariant());
        Assert.Contains(notesPath, c.Draft.Assets.Keys);
        var secondScene = XenJson.Deserialize<WorkshopSceneAsset>(second.SceneJson);
        Assert.Equal("Renamed hull", secondScene.Parts[0].Label);
        Assert.NotEqual(firstSceneHash, c.Entry.Assets.Single(a => a.Path == scenePath).Sha256);

        // Removing the mesh drops the stale mesh asset, but keeps scene, materials, clone recipe and notes.
        c.Doc.Scene.Mesh = new EditableMesh { Source = "empty" };
        c.Doc.Scene.MeshName = string.Empty;
        c.Doc.Scene.MeshDescription = "No mesh.";
        var third = CleanWorkshopExporter.ExportPreview(c.Doc);

        Assert.True(third.Validation.IsValid, third.Validation.Format());
        Assert.Null(third.MeshObj);
        Assert.DoesNotContain(c.Entry.Assets, a => a.Path == meshPath);
        Assert.DoesNotContain(meshPath, c.Draft.Assets.Keys);
        Assert.Single(c.Entry.Assets, a => a.Path == scenePath);
        Assert.Single(c.Entry.Assets, a => a.Path == materialsPath);
        Assert.Contains(scenePath, c.Draft.Assets.Keys);
        Assert.Contains(materialsPath, c.Draft.Assets.Keys);
        Assert.Contains(cloneRecipe.Path, c.Draft.Assets.Keys);
        Assert.Contains(notesPath, c.Draft.Assets.Keys);
        var thirdScene = XenJson.Deserialize<WorkshopSceneAsset>(third.SceneJson);
        Assert.Equal("empty", thirdScene.MeshSource);
        Assert.Equal("No mesh.", thirdScene.MeshDescription);
    }

    [Fact]
    public void LoadFromPackage_Restores_Plane_Scene_Mesh_Hardpoints_And_Materials()
    {
        using var temp = new TempFolder("xenon-workshop-reload");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreatePlaneCase(catalog, "ReloadPlane", "Reload Plane");
        var path = temp.Combine("reload-plane.xen");
        Assert.True(CleanWorkshopExporter.ExportAndSave(c.Doc, path).IsValid);

        var saved = XenPackageReader.Read(path, loadAssets: true);
        var draft2 = XenModDraft.FromPackage(saved, catalog);
        var entry2 = draft2.FindEntry(c.Entry.Id);
        Assert.NotNull(entry2);
        var baseEntry2 = catalog.Find(entry2!.Kind, entry2.BasedOn);
        Assert.NotNull(baseEntry2);
        var document2 = new WorkshopDocument(draft2, entry2, catalog, baseEntry2);

        Assert.Equal(WorkshopContentType.Plane, document2.ContentType);
        Assert.True(CleanWorkshopExporter.LoadFromPackage(document2));

        var originalScene = c.Doc.Scene;
        var restored = document2.Scene;
        Assert.False(restored.Mesh.IsEmpty);
        Assert.Equal(originalScene.Mesh.Vertices.Count, restored.Mesh.Vertices.Count);
        Assert.Equal(originalScene.Mesh.TriangleCount, restored.Mesh.TriangleCount);
        Assert.Equal("workshop-asset", restored.Mesh.Source);
        Assert.Equal("custom-hull", restored.MeshName);
        Assert.Contains("package asset", restored.MeshDescription);

        var a = originalScene.Mesh.Bounds();
        var b = restored.Mesh.Bounds();
        Assert.InRange(b.MinX, a.MinX - 1e-3f, a.MinX + 1e-3f);
        Assert.InRange(b.MaxX, a.MaxX - 1e-3f, a.MaxX + 1e-3f);
        Assert.InRange(b.MinY, a.MinY - 1e-3f, a.MinY + 1e-3f);
        Assert.InRange(b.MaxY, a.MaxY - 1e-3f, a.MaxY + 1e-3f);
        Assert.InRange(b.MinZ, a.MinZ - 1e-3f, a.MinZ + 1e-3f);
        Assert.InRange(b.MaxZ, a.MaxZ - 1e-3f, a.MaxZ + 1e-3f);

        Assert.Equal(originalScene.Parts.Count, restored.Parts.Count);
        Assert.Equal(originalScene.Parts[0].Id, restored.Parts[0].Id);
        Assert.Equal(originalScene.Parts[0].Label, restored.Parts[0].Label);
        Assert.Equal(originalScene.Parts[0].PartType, restored.Parts[0].PartType);
        Assert.Equal(originalScene.Parts[0].X, restored.Parts[0].X, 3);
        Assert.Equal(originalScene.Parts[0].MaterialSlot, restored.Parts[0].MaterialSlot);
        Assert.Equal(originalScene.Hardpoints.Count, restored.Hardpoints.Count);
        Assert.Equal(originalScene.Hardpoints[0].Name, restored.Hardpoints[0].Name);
        Assert.Equal(originalScene.Hardpoints[0].Index, restored.Hardpoints[0].Index);
        Assert.Equal(originalScene.Hardpoints[0].WeaponKey, restored.Hardpoints[0].WeaponKey);
        Assert.Equal("GunpodW", restored.Hardpoints[0].WeaponKey);
        Assert.Equal(originalScene.MaterialColors["Main"].ToLowerInvariant(), restored.MaterialColors["Main"].ToLowerInvariant());

        var module2 = WorkshopTestSupport.NewRegistry().For(document2.ContentType);
        Assert.Equal("aircraft", module2.Id);
        var issues = module2.Validate(document2);
        Assert.DoesNotContain(issues, i => i.IsError);
    }

    [Fact]
    public void Map_Export_Reload_RoundTrip_Restores_Map_Asset_Fields_And_Mesh()
    {
        using var temp = new TempFolder("xenon-workshop-map");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "XenonMesa", "Xenon Mesa", prepareScene: false);
        Assert.Equal("map", c.Module.Id);
        Assert.Equal(WorkshopContentType.Map, c.Doc.ContentType);

        c.Module.ApplyPreset(c.Doc, "boreal", out var presetMessage);
        Assert.False(string.IsNullOrWhiteSpace(presetMessage));
        Assert.True(c.Doc.SetField("settings.mapSize.x", "90000", out var error), error);
        c.Module.PrepareScene(c.Doc);

        Assert.Equal(90000f, c.Doc.Scene.MapSizeX, 1);
        Assert.Equal(81920f, c.Doc.Scene.MapSizeY, 1);
        Assert.Equal(62f, c.Doc.Scene.Latitude, 3);
        var originalParts = c.Doc.Scene.Parts.Count;
        var originalVertices = c.Doc.Scene.Mesh.Vertices.Count;
        var originalTriangles = c.Doc.Scene.Mesh.TriangleCount;

        var preview = CleanWorkshopExporter.ExportPreview(c.Doc);
        Assert.True(preview.Validation.IsValid, preview.Validation.Format());
        var sceneAsset = XenJson.Deserialize<WorkshopSceneAsset>(preview.SceneJson);
        Assert.Equal("Map", sceneAsset.ContentType);
        Assert.NotNull(sceneAsset.Map);
        Assert.Equal(90000f, sceneAsset.Map!.MapSizeX, 1);
        Assert.Equal(81920f, sceneAsset.Map.MapSizeY, 1);
        Assert.Equal(62f, sceneAsset.Map.Latitude, 3);
        Assert.Equal("Assets/Scenes/GameWorld/GameWorld.unity", sceneAsset.Map.RootScene);
        Assert.Equal("Assets/Terrain/Terrain1/Terrain1_additive.unity", sceneAsset.Map.TerrainScene);
        Assert.Equal(originalParts, sceneAsset.Parts.Count);
        Assert.Equal("procedural-map-preview", sceneAsset.MeshSource);

        var path = temp.Combine("xenon-mesa.xen");
        var result = CleanWorkshopExporter.ExportAndSave(c.Doc, path);
        Assert.True(result.IsValid, result.Format());

        var saved = XenPackageReader.Read(path, loadAssets: true);
        Assert.True(XenValidator.Validate(saved, "0.35.4", checkAssetHashes: true).IsValid);
        var draft2 = XenModDraft.FromPackage(saved, catalog);
        var entry2 = draft2.FindEntry(c.Entry.Id);
        Assert.NotNull(entry2);
        var baseMap2 = catalog.Find(XenKinds.Map, "Heartland");
        Assert.NotNull(baseMap2);
        var document2 = new WorkshopDocument(draft2, entry2!, catalog, baseMap2);
        Assert.Equal(WorkshopContentType.Map, document2.ContentType);

        Assert.True(CleanWorkshopExporter.LoadFromPackage(document2));
        var restored = document2.Scene;
        Assert.Equal(90000f, restored.MapSizeX, 1);
        Assert.Equal(81920f, restored.MapSizeY, 1);
        Assert.Equal(62f, restored.Latitude, 3);
        Assert.Equal("Assets/Scenes/GameWorld/GameWorld.unity", restored.RootScene);
        Assert.Equal("Assets/Terrain/Terrain1/Terrain1_additive.unity", restored.TerrainScene);
        Assert.Equal(originalParts, restored.Parts.Count);
        Assert.Equal(originalVertices, restored.Mesh.Vertices.Count);
        Assert.Equal(originalTriangles, restored.Mesh.TriangleCount);
        Assert.Equal("procedural-map-preview", sceneAsset.MeshSource);
        Assert.Equal("workshop-asset", restored.Mesh.Source);
        Assert.Equal(2048, restored.Mesh.TriangleCount);
        Assert.Equal(c.Doc.Scene.MaterialColors["Terrain"].ToLowerInvariant(), restored.MaterialColors["Terrain"].ToLowerInvariant());
        Assert.Contains(restored.Parts, p => p.PartType == "airbase");
        Assert.Contains(restored.Parts, p => p.PartType == "spawn");
        Assert.Contains(restored.Parts, p => p.PartType == "terrain");

        var mapModule2 = WorkshopTestSupport.NewRegistry().For(document2.ContentType);
        Assert.Equal("map", mapModule2.Id);
        Assert.DoesNotContain(mapModule2.Validate(document2), i => i.IsError);
    }

    [Fact]
    public void Override_Export_Does_Not_Attach_Preview_Only_Workshop_Assets_And_Removes_Stale_Ones()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var baseEntry = catalog.Find(XenKinds.Aircraft, "CAS1")!;
        var draft = XenModDraft.CreateNew(WorkshopTestSupport.ManifestId, "Workshop Tests", "Xenon Tests", catalog, description: "Override export fixture.");
        var entry = draft.AddOverride(baseEntry);
        var doc = new WorkshopDocument(draft, entry, catalog, baseEntry);
        var module = WorkshopTestSupport.NewRegistry().For(doc.ContentType);
        module.PrepareScene(doc);
        var mesh = EditableMesh.Box(2f, 1.5f, 5f, "override-preview");
        mesh.Source = "obj-import";
        doc.Scene.Mesh = mesh;

        // Simulate a package from an older build that attached workshop assets to an override.
        doc.AttachAsset(CleanWorkshopExporter.ScenePath(entry), CleanWorkshopExporter.SceneRole, new byte[] { 1, 2, 3 }, "stale override scene");
        doc.AttachAsset(CleanWorkshopExporter.MeshPath(entry), CleanWorkshopExporter.MeshRole, new byte[] { 4, 5, 6 }, "stale override mesh");
        Assert.Contains(entry.Assets, a => a.Role == CleanWorkshopExporter.SceneRole);

        var preview = CleanWorkshopExporter.ExportPreview(doc);

        Assert.True(preview.Validation.IsValid, preview.Validation.Format());
        Assert.Empty(preview.AttachedPaths);
        Assert.DoesNotContain(entry.Assets, a => a.Role.StartsWith("workshop", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(draft.Assets.Keys, k => k.StartsWith("assets/workshop/", StringComparison.OrdinalIgnoreCase) || k.StartsWith("assets/meshes/", StringComparison.OrdinalIgnoreCase) || k.StartsWith("assets/materials/", StringComparison.OrdinalIgnoreCase));
        Assert.Null(preview.MeshObj);
        Assert.Null(preview.MaterialsJson);
        Assert.False(CleanWorkshopExporter.LoadFromPackage(doc));
    }

    [Fact]
    public void LoadFromPackage_Returns_False_When_Entry_Has_No_Workshop_Assets()
    {
        var catalog = WorkshopTestSupport.NewCatalog();
        var plain = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "PlainPlane", "Plain Plane", prepareScene: false);
        Assert.False(CleanWorkshopExporter.LoadFromPackage(plain.Doc));
        Assert.True(plain.Doc.Scene.Mesh.IsEmpty);
    }

    [Fact]
    public void FallbackPreview_Is_Clearly_Labelled_And_Mesh_Extractor_Fails_Gracefully_Without_Game_Data()
    {
        using var temp = new TempFolder("xenon-workshop-mesh");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "PreviewPlane", "Preview Plane", prepareScene: false);
        var doc = c.Doc;

        Assert.False(GameMeshWorkshopLoader.TryLoadGameMesh(doc, out var failMessage));
        Assert.False(string.IsNullOrWhiteSpace(failMessage));
        Assert.Contains("install", failMessage, StringComparison.OrdinalIgnoreCase);

        GameMeshWorkshopLoader.UseFallbackPreview(doc, "unit test reason", out var message);
        Assert.Equal("builtin-preview", doc.Scene.Mesh.Source);
        Assert.False(doc.Scene.Mesh.IsEmpty);
        Assert.Equal(12, doc.Scene.Mesh.TriangleCount);
        Assert.False(string.IsNullOrWhiteSpace(doc.Scene.MeshName));
        Assert.Contains("NOT the game mesh", doc.Scene.MeshDescription);
        Assert.Contains("unit test reason", doc.Scene.MeshDescription);
        Assert.Contains("NOT the game mesh", message);
        Assert.False(string.IsNullOrWhiteSpace(doc.Scene.MaterialColors["Main"]));

        // A mock install has no resources.assets; extraction must return an error instead of throwing.
        var mockInstall = MockGameFolder.Create(temp.Combine("game"));
        var result = GameMeshExtractor.Extract(mockInstall, new[] { 1L });
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Contains("resources.assets", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.Vertices);
        Assert.Empty(result.Indices);

        // An entry with no prefab path id returns a clean failure too.
        var noAssetsDoc = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "PreviewMap", "Preview Map", prepareScene: false).Doc;
        Assert.False(GameMeshWorkshopLoader.TryLoadGameMesh(noAssetsDoc, out var mapMessage));
        Assert.False(string.IsNullOrWhiteSpace(mapMessage));
    }
}
