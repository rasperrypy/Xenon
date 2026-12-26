using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Workshop;
using CoreWorkshop = Xenon.Core.Workshop;
using Xunit;

namespace Xenon.Core.Tests;

/// <summary>
/// Tests the Core workshop-asset reader and OBJ parser that Xenon.Loader uses, using the exact
/// assets written by the 3D workshop exporter. No game install and no loader assembly are needed.
/// </summary>
public class LoaderWorkshopAssetTests
{
    private static WorkshopCase CreateExportedPlane(GameCatalog catalog, string key = "ReaderPlane", string name = "Reader Plane")
    {
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", key, name);
        var mesh = EditableMesh.Box(2f, 1f, 6f, "reader-hull");
        mesh.Source = "obj-import";
        c.Doc.Scene.Mesh = mesh;
        c.Doc.Scene.MeshName = "reader-hull";
        c.Doc.Scene.MeshDescription = "Imported parser test hull.";
        c.Doc.Scene.Parts[0].X += 0.25f;
        c.Doc.Scene.Hardpoints[0].WeaponKey = "ReaderPod";
        return c;
    }

    [Fact]
    public void Reader_Parses_Exact_Plane_Assets_From_Saved_Package()
    {
        using var temp = new TempFolder("xenon-loader-workshop-plane");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreateExportedPlane(catalog);
        var path = temp.Combine("reader-plane.xen");
        Assert.True(CleanWorkshopExporter.ExportAndSave(c.Doc, path).IsValid);

        var package = XenPackageReader.Read(path, loadAssets: true);
        var entry = package.FindEntry(c.Entry.Id);
        Assert.NotNull(entry);
        Assert.True(CoreWorkshop.WorkshopAssetReader.HasWorkshopAssets(entry!));

        // Paths and role names used by the loader must match what the workshop exporter writes.
        var scenePath = CoreWorkshop.WorkshopAssetReader.ScenePath(entry!.Id);
        var meshPath = CoreWorkshop.WorkshopAssetReader.MeshPath(entry.Id);
        var materialsPath = CoreWorkshop.WorkshopAssetReader.MaterialsPath(entry.Id);
        Assert.Equal(CleanWorkshopExporter.ScenePath(c.Entry), scenePath);
        Assert.Equal(CleanWorkshopExporter.MeshPath(c.Entry), meshPath);
        Assert.Equal(CleanWorkshopExporter.MaterialsPath(c.Entry), materialsPath);
        Assert.Equal(CleanWorkshopExporter.SceneRole, CoreWorkshop.WorkshopAssetReader.SceneRole);
        Assert.Equal(CleanWorkshopExporter.MeshRole, CoreWorkshop.WorkshopAssetReader.MeshRole);
        Assert.Equal(CleanWorkshopExporter.MaterialsRole, CoreWorkshop.WorkshopAssetReader.MaterialsRole);

        var read = CoreWorkshop.WorkshopAssetReader.Read(entry, package);

        Assert.Empty(read.Errors);
        Assert.Equal(entry.Id, read.EntryId);
        Assert.True(read.HasScene);
        Assert.True(read.HasMeshText);
        Assert.NotNull(read.Scene);
        var scene = read.Scene!;
        Assert.Equal(1, scene.SchemaVersion);
        Assert.Equal(entry.Id, scene.EntryId);
        Assert.Equal(XenKinds.Aircraft, scene.Kind);
        Assert.Equal("Plane", scene.ContentType);
        Assert.Equal(c.Entry.Name, scene.Name);
        Assert.Equal("reader-hull", scene.MeshName);
        Assert.Equal("obj-import", scene.MeshSource);
        Assert.Equal("Imported parser test hull.", scene.MeshDescription);
        Assert.Equal(c.Doc.Scene.Parts.Count, scene.Parts.Count);
        Assert.Equal(c.Doc.Scene.Parts[0].Id, scene.Parts[0].Id);
        Assert.Equal(c.Doc.Scene.Parts[0].X, scene.Parts[0].X, 3);
        Assert.Equal(c.Doc.Scene.Parts[0].PartType, scene.Parts[0].PartType);
        Assert.Equal(c.Doc.Scene.Parts[0].MaterialSlot, scene.Parts[0].MaterialSlot);
        Assert.Equal(c.Doc.Scene.Hardpoints.Count, scene.Hardpoints.Count);
        Assert.Equal("ReaderPod", scene.Hardpoints[0].WeaponKey);
        Assert.Equal(0, scene.Hardpoints[0].Index);
        Assert.Equal(c.Doc.Scene.Hardpoints[0].Name, scene.Hardpoints[0].Name);
        Assert.Null(scene.Map);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), scene.MaterialColors["Main"].ToLowerInvariant());
        Assert.Equal(c.Doc.Scene.MaterialColors["Glass"].ToLowerInvariant(), scene.MaterialColors["Glass"].ToLowerInvariant());
        Assert.NotNull(read.Materials);
        Assert.Equal(entry.Id, read.Materials!.EntryId);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), read.Materials.Colors["Main"].ToLowerInvariant());

        Assert.True(read.TryParseMesh(out var parsed, out var meshError), meshError);
        Assert.Equal(string.Empty, meshError);
        Assert.Equal(12, parsed.TriangleCount);
        Assert.False(parsed.IsEmpty);
        Assert.True(parsed.Vertices.Count >= 8);
        var expected = c.Doc.Scene.Mesh.Bounds();
        var actual = parsed.Bounds();
        Assert.InRange(actual.MinX, expected.MinX - 1e-3f, expected.MinX + 1e-3f);
        Assert.InRange(actual.MaxX, expected.MaxX - 1e-3f, expected.MaxX + 1e-3f);
        Assert.InRange(actual.MinY, expected.MinY - 1e-3f, expected.MinY + 1e-3f);
        Assert.InRange(actual.MaxY, expected.MaxY - 1e-3f, expected.MaxY + 1e-3f);
        Assert.InRange(actual.MinZ, expected.MinZ - 1e-3f, expected.MinZ + 1e-3f);
        Assert.InRange(actual.MaxZ, expected.MaxZ - 1e-3f, expected.MaxZ + 1e-3f);
        Assert.All(parsed.Vertices, v =>
        {
            var length = MathF.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz);
            Assert.Equal(1f, length, 3);
        });
        Assert.All(parsed.Indices, i => Assert.InRange(i, 0, parsed.Vertices.Count - 1));
    }

    [Fact]
    public void Reader_Parses_Package_Without_Preloaded_Assets_And_Merges_Missing_Colors_From_Materials()
    {
        using var temp = new TempFolder("xenon-loader-workshop-zip");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreateExportedPlane(catalog, "ZipPlane", "Zip Plane");
        var path = temp.Combine("reader-zip.xen");
        Assert.True(CleanWorkshopExporter.ExportAndSave(c.Doc, path).IsValid);
        var scenePath = CoreWorkshop.WorkshopAssetReader.ScenePath(c.Entry.Id);
        var meshPath = CoreWorkshop.WorkshopAssetReader.MeshPath(c.Entry.Id);
        var materialsPath = CoreWorkshop.WorkshopAssetReader.MaterialsPath(c.Entry.Id);

        // No asset bytes loaded: the reader must read them from the zip through SourcePath.
        var light = XenPackageReader.Read(path, loadAssets: false);
        Assert.Empty(light.Assets);
        Assert.False(string.IsNullOrWhiteSpace(light.SourcePath));
        var lightEntry = light.FindEntry(c.Entry.Id)!;
        var fromZip = CoreWorkshop.WorkshopAssetReader.Read(lightEntry, light);
        Assert.Empty(fromZip.Errors);
        Assert.True(fromZip.HasScene);
        Assert.True(fromZip.HasMeshText);
        Assert.Equal(6, fromZip.Scene!.Hardpoints.Count);
        Assert.True(fromZip.TryParseMesh(out var zipMesh, out var zipMeshError), zipMeshError);
        Assert.Equal(12, zipMesh.TriangleCount);
        Assert.NotNull(fromZip.Materials);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), fromZip.Materials!.Colors["Main"].ToLowerInvariant());

        // Scene colours are the authority; the separate materials file fills missing slots.
        var package = XenPackageReader.Read(path, loadAssets: true);
        var scene = XenJson.Deserialize<CoreWorkshop.WorkshopSceneAsset>(Encoding.UTF8.GetString(package.Assets[scenePath]));
        scene.MaterialColors.Remove("Glass");
        package.Assets[scenePath] = Encoding.UTF8.GetBytes(XenJson.Serialize(scene));
        var materials = XenJson.Deserialize<CoreWorkshop.WorkshopMaterialsAsset>(Encoding.UTF8.GetString(package.Assets[materialsPath]));
        materials.Colors["Glass"] = "#123456";
        materials.Colors["OnlyInMaterials"] = "#ABCDEF";
        package.Assets[materialsPath] = Encoding.UTF8.GetBytes(XenJson.Serialize(materials));

        var entry = package.FindEntry(c.Entry.Id)!;
        var merged = CoreWorkshop.WorkshopAssetReader.Read(entry, package);
        Assert.Empty(merged.Errors);
        Assert.NotNull(merged.Scene);
        Assert.Equal("#123456", merged.Scene!.MaterialColors["Glass"]);
        Assert.Equal("#ABCDEF", merged.Scene.MaterialColors["OnlyInMaterials"]);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), merged.Scene.MaterialColors["Main"].ToLowerInvariant());

        // When the scene's own colour table is complete, materials must not overwrite it.
        var package2 = XenPackageReader.Read(path, loadAssets: true);
        var materials2 = XenJson.Deserialize<CoreWorkshop.WorkshopMaterialsAsset>(Encoding.UTF8.GetString(package2.Assets[materialsPath]));
        materials2.Colors["Main"] = "#000000";
        package2.Assets[materialsPath] = Encoding.UTF8.GetBytes(XenJson.Serialize(materials2));
        var read2 = CoreWorkshop.WorkshopAssetReader.Read(package2.FindEntry(c.Entry.Id)!, package2);
        Assert.Empty(read2.Errors);
        Assert.NotEqual("#000000", read2.Scene!.MaterialColors["Main"]);
        Assert.Equal(c.Doc.Scene.MaterialColors["Main"].ToLowerInvariant(), read2.Scene.MaterialColors["Main"].ToLowerInvariant());

        // The zip fallback still reads the mesh text.
        var text = CoreWorkshop.WorkshopAssetReader.ReadText(light, meshPath, out var textError);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Equal(string.Empty, textError);
        Assert.Contains("v ", text);
        Assert.Equal(package.AssetPaths.Count, package.AssetPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Reader_Parses_Map_Workshop_Assets()
    {
        using var temp = new TempFolder("xenon-loader-workshop-map");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Map, "Heartland", "ReaderMesa", "Reader Mesa", prepareScene: false);
        c.Module.ApplyPreset(c.Doc, "boreal", out _);
        c.Module.PrepareScene(c.Doc);
        var path = temp.Combine("reader-map.xen");
        Assert.True(CleanWorkshopExporter.ExportAndSave(c.Doc, path).IsValid);

        var package = XenPackageReader.Read(path, loadAssets: true);
        var entry = package.FindEntry(c.Entry.Id)!;
        Assert.True(CoreWorkshop.WorkshopAssetReader.HasWorkshopAssets(entry));
        var read = CoreWorkshop.WorkshopAssetReader.Read(entry, package);

        Assert.Empty(read.Errors);
        Assert.NotNull(read.Scene);
        var scene = read.Scene!;
        Assert.Equal(XenKinds.Map, scene.Kind);
        Assert.Equal("Map", scene.ContentType);
        Assert.Equal("procedural-map-preview", scene.MeshSource);
        Assert.NotNull(scene.Map);
        Assert.Equal(81920f, scene.Map!.MapSizeX, 1);
        Assert.Equal(81920f, scene.Map.MapSizeY, 1);
        Assert.Equal(62f, scene.Map.Latitude, 3);
        Assert.Equal("Assets/Scenes/GameWorld/GameWorld.unity", scene.Map.RootScene);
        Assert.Equal("Assets/Terrain/Terrain1/Terrain1_additive.unity", scene.Map.TerrainScene);
        Assert.Contains("Terrain", scene.MaterialColors.Keys);
        Assert.Equal(c.Doc.Scene.MaterialColors["Terrain"].ToLowerInvariant(), scene.MaterialColors["Terrain"].ToLowerInvariant());
        Assert.Contains(scene.Parts, p => p.PartType == "terrain");
        Assert.Contains(scene.Parts, p => p.PartType == "grid");
        Assert.Contains(scene.Parts, p => p.PartType == "airbase");
        Assert.Contains(scene.Parts, p => p.PartType == "spawn");
        Assert.Equal(c.Doc.Scene.Parts.Count, scene.Parts.Count);

        Assert.True(read.TryParseMesh(out var parsed, out var meshError), meshError);
        Assert.Equal(2048, parsed.TriangleCount);
        Assert.Equal(32 * 32 * 2, parsed.TriangleCount);
        Assert.True(parsed.Vertices.Count >= 1089);
        var b = parsed.Bounds();
        Assert.True(b.MaxX - b.MinX > 1f);
        Assert.True(b.MaxZ - b.MinZ > 1f);
    }

    [Fact]
    public void Reader_Reports_Missing_And_Malformed_Assets_Without_Throwing()
    {
        using var temp = new TempFolder("xenon-loader-workshop-bad");
        var catalog = WorkshopTestSupport.NewCatalog();

        // A plain clone has no workshop assets.
        var plain = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "PlainReader", "Plain Reader", prepareScene: false);
        var plainPackage = plain.Draft.BuildPackage();
        var plainEntry = plainPackage.FindEntry(plain.Entry.Id)!;
        Assert.False(CoreWorkshop.WorkshopAssetReader.HasWorkshopAssets(plainEntry));
        var plainRead = CoreWorkshop.WorkshopAssetReader.Read(plainEntry, plainPackage);
        Assert.False(plainRead.HasScene);
        Assert.False(plainRead.HasMeshText);
        Assert.Null(plainRead.Scene);
        Assert.Null(plainRead.MeshObjText);
        Assert.False(plainRead.TryParseMesh(out _, out var noMeshError));
        Assert.Contains("No workshop mesh asset", noMeshError);

        // Malformed scene JSON is reported and does not throw.
        var badScene = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "BadScene", "Bad Scene", prepareScene: false);
        var badScenePackage = badScene.Draft.BuildPackage();
        var badScenePath = CoreWorkshop.WorkshopAssetReader.ScenePath(badScene.Entry.Id);
        var badSceneEntry = badScenePackage.FindEntry(badScene.Entry.Id)!;
        badScenePackage.Assets[badScenePath] = Encoding.UTF8.GetBytes("{ this is not json");
        badSceneEntry.Assets.Add(new XenAssetRef { Path = badScenePath, Role = CoreWorkshop.WorkshopAssetReader.SceneRole, Sha256 = XenHashing.Sha256Hex(badScenePackage.Assets[badScenePath]) });
        var badSceneRead = CoreWorkshop.WorkshopAssetReader.Read(badSceneEntry, badScenePackage);
        Assert.Null(badSceneRead.Scene);
        Assert.False(badSceneRead.HasScene);
        Assert.Contains(badSceneRead.Errors, e => e.Contains("not valid JSON", StringComparison.OrdinalIgnoreCase));

        // An asset reference without bytes and without a package file gives a clear error.
        var missing = WorkshopTestSupport.OpenCatalog(catalog, XenKinds.Aircraft, "CAS1", "MissingBytes", "Missing Bytes", prepareScene: false);
        var missingPackage = missing.Draft.BuildPackage();
        var missingEntry = missingPackage.FindEntry(missing.Entry.Id)!;
        var missingPath = CoreWorkshop.WorkshopAssetReader.ScenePath(missing.Entry.Id);
        missingEntry.Assets.Add(new XenAssetRef { Path = missingPath, Role = CoreWorkshop.WorkshopAssetReader.SceneRole });
        var missingRead = CoreWorkshop.WorkshopAssetReader.Read(missingEntry, missingPackage);
        Assert.Null(missingRead.Scene);
        Assert.Contains(missingRead.Errors, e => e.Contains("not loaded", StringComparison.OrdinalIgnoreCase) || e.Contains("unavailable", StringComparison.OrdinalIgnoreCase));

        // A valid package with a malformed OBJ: scene is read, mesh parsing fails cleanly.
        var good = CreateExportedPlane(catalog, "BadMeshPlane", "Bad Mesh Plane");
        var path = temp.Combine("bad-mesh.xen");
        Assert.True(CleanWorkshopExporter.ExportAndSave(good.Doc, path).IsValid);
        var package = XenPackageReader.Read(path, loadAssets: true);
        var meshPath = CoreWorkshop.WorkshopAssetReader.MeshPath(good.Entry.Id);
        var materialsPath = CoreWorkshop.WorkshopAssetReader.MaterialsPath(good.Entry.Id);
        package.Assets[meshPath] = Encoding.UTF8.GetBytes("v 0 0 0\nv bad 0 0\nf 1 2 3\n");
        var badMeshRead = CoreWorkshop.WorkshopAssetReader.Read(package.FindEntry(good.Entry.Id)!, package);
        Assert.NotNull(badMeshRead.Scene);
        Assert.True(badMeshRead.HasMeshText);
        Assert.False(badMeshRead.TryParseMesh(out _, out var badMeshError));
        Assert.Contains("line 2", badMeshError);

        // A valid scene with malformed materials JSON: scene survives, the materials error is reported.
        package.Assets[meshPath] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(package.Assets[meshPath]).Replace("v bad 0 0", "v 0 1 0"));
        package.Assets[materialsPath] = Encoding.UTF8.GetBytes("not json at all");
        var badMaterialsRead = CoreWorkshop.WorkshopAssetReader.Read(package.FindEntry(good.Entry.Id)!, package);
        Assert.NotNull(badMaterialsRead.Scene);
        Assert.Null(badMaterialsRead.Materials);
        Assert.Contains(badMaterialsRead.Errors, e => e.Contains("materials", StringComparison.OrdinalIgnoreCase) && e.Contains("not valid JSON", StringComparison.OrdinalIgnoreCase));

        // Missing arguments are handled without throwing.
        var emptyScenePackage = new XenPackage();
        Assert.False(CoreWorkshop.WorkshopAssetReader.HasWorkshopAssets(null!));
        var nullRead = CoreWorkshop.WorkshopAssetReader.Read(null!, emptyScenePackage);
        Assert.Single(nullRead.Errors);
        Assert.Contains("missing", nullRead.Errors[0], StringComparison.OrdinalIgnoreCase);
        Assert.False(nullRead.HasScene);
    }

    [Fact]
    public void ReadText_Handles_Loaded_Bytes_Zip_Fallback_And_Missing_Paths()
    {
        using var temp = new TempFolder("xenon-loader-workshop-text");
        var catalog = WorkshopTestSupport.NewCatalog();
        var c = CreateExportedPlane(catalog, "TextPlane", "Text Plane");
        var path = temp.Combine("text-plane.xen");
        Assert.True(CleanWorkshopExporter.ExportAndSave(c.Doc, path).IsValid);
        var scenePath = CoreWorkshop.WorkshopAssetReader.ScenePath(c.Entry.Id);

        var loaded = XenPackageReader.Read(path, loadAssets: true);
        var text = CoreWorkshop.WorkshopAssetReader.ReadText(loaded, scenePath, out var error);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Equal(string.Empty, error);
        Assert.Contains("\"entryId\"", text);

        var light = XenPackageReader.Read(path, loadAssets: false);
        var zipText = CoreWorkshop.WorkshopAssetReader.ReadText(light, scenePath, out error);
        Assert.Equal(text, zipText);
        Assert.Equal(string.Empty, error);

        var notInLoaded = CoreWorkshop.WorkshopAssetReader.ReadText(loaded, "assets/workshop/does-not-exist.json", out error);
        Assert.Null(notInLoaded);
        Assert.Equal(string.Empty, error); // optional asset absent from the package file

        var notInZip = CoreWorkshop.WorkshopAssetReader.ReadText(light, "assets/workshop/does-not-exist.json", out error);
        Assert.Null(notInZip);
        Assert.Equal(string.Empty, error); // optional asset absent from the zip

        var inMemory = new XenPackage();
        var unavailable = CoreWorkshop.WorkshopAssetReader.ReadText(inMemory, scenePath, out error);
        Assert.Null(unavailable);
        Assert.Contains("unavailable", error, StringComparison.OrdinalIgnoreCase);

        var emptyPath = CoreWorkshop.WorkshopAssetReader.ReadText(loaded, "  ", out error);
        Assert.Null(emptyPath);
        Assert.Contains("empty", error, StringComparison.OrdinalIgnoreCase);

        var noPackage = CoreWorkshop.WorkshopAssetReader.ReadText(null!, scenePath, out error);
        Assert.Null(noPackage);
        Assert.Contains("empty", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ObjMeshParser_Handles_Triangles_Quads_Polygons_Negative_Indices_And_Normals()
    {
        Assert.False(CoreWorkshop.ObjMeshParser.TryParse(null, out _, out var nullError));
        Assert.Contains("empty", nullError, StringComparison.OrdinalIgnoreCase);
        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("   \n", out _, out var blankError));
        Assert.Contains("empty", blankError, StringComparison.OrdinalIgnoreCase);

        const string quadObj = "o quad\nv 0 0 0\nv 2 0 0\nv 2 1 0\nv 0 1 0\n"
            + "vt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nvn 0 0 1\n"
            + "f -4/-4/1 -3/-3/1 -2/-2/1 -1/-1/1\n";
        Assert.True(CoreWorkshop.ObjMeshParser.TryParse(quadObj, out var quad, out var quadError), quadError);
        Assert.Equal("quad", quad.Name);
        Assert.Equal(2, quad.TriangleCount);
        Assert.Equal(6, quad.Vertices.Count); // the loader parser emits one vertex per face corner
        var qb = quad.Bounds();
        Assert.Equal(0f, qb.MinX, 4);
        Assert.Equal(2f, qb.MaxX, 4);
        Assert.Equal(0f, qb.MinY, 4);
        Assert.Equal(1f, qb.MaxY, 4);
        Assert.Equal(0f, qb.MinZ, 4);
        Assert.Equal(0f, qb.MaxZ, 4);
        Assert.All(quad.Vertices, v => Assert.Equal(1f, v.Nz, 4));
        Assert.Equal(0f, quad.Vertices[0].U, 4);
        Assert.Equal(1f, quad.Vertices[1].U, 4);
        Assert.All(quad.Indices, i => Assert.InRange(i, 0, quad.Vertices.Count - 1));

        const string quadNoNormals = "v 0 0 0\nv 2 0 0\nv 2 1 0\nv 0 1 0\nf 1 2 3 4\n";
        Assert.True(CoreWorkshop.ObjMeshParser.TryParse(quadNoNormals, out var recalculated, out var recalcError), recalcError);
        Assert.Equal(2, recalculated.TriangleCount);
        Assert.All(recalculated.Vertices, v =>
        {
            var length = MathF.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz);
            Assert.Equal(1f, length, 3);
            Assert.True(v.Nz > 0.99f);
        });

        const string pentagon = "v 0 0 0\nv 1 0 0\nv 1.5 1 0\nv 0.5 1.5 0\nv -0.5 1 0\nf 1 2 3 4 5\n";
        Assert.True(CoreWorkshop.ObjMeshParser.TryParse(pentagon, out var pent, out var pentError), pentError);
        Assert.Equal(3, pent.TriangleCount);
        Assert.Equal(9, pent.Vertices.Count);

        // v/vt and v//vn token forms are accepted; unknown records are ignored.
        const string tokenForms = "v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0.5 0.5\nvn 0 0 1\nf 1/1 2//1 3/1\n";
        Assert.True(CoreWorkshop.ObjMeshParser.TryParse(tokenForms, out var forms, out var formsError), formsError);
        Assert.Equal(1, forms.TriangleCount);
        Assert.Equal(0.5f, forms.Vertices[0].U, 4);
        Assert.Equal(0.5f, forms.Vertices[0].V, 4);
        Assert.Equal(0f, forms.Vertices[1].U, 4); // token '2//1' has no texture index
    }

    [Fact]
    public void ObjMeshParser_Reports_Errors_For_Malformed_Obj_Without_Throwing()
    {
        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\n", out _, out var noFaces));
        Assert.Contains("no vertices or faces", noFaces, StringComparison.OrdinalIgnoreCase);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv bad 0 0\n", out _, out var badVertex));
        Assert.Contains("line 2", badVertex);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2\n", out _, out var shortFace));
        Assert.Contains("at least three", shortFace, StringComparison.OrdinalIgnoreCase);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 9\n", out _, out var badIndex));
        Assert.Contains("not a valid vertex index", badIndex, StringComparison.OrdinalIgnoreCase);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 0\n", out _, out var zeroIndex));
        Assert.Contains("not a valid vertex index", zeroIndex, StringComparison.OrdinalIgnoreCase);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -4 1 2\n", out _, out var relativeBad));
        Assert.Contains("not a valid vertex index", relativeBad, StringComparison.OrdinalIgnoreCase);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\nvt bad 0\nf 1/1 2/1 3/1\n", out _, out var badUv));
        Assert.Contains("line 4", badUv);

        Assert.False(CoreWorkshop.ObjMeshParser.TryParse("v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 bad 1\nf 1 2 3\n", out _, out var badNormal));
        Assert.Contains("line 4", badNormal);
    }
}
