using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xenon.Core.Editing;
using Xenon.Core.Packages;

namespace Xenon.Workshop;

public sealed class WorkshopMapAsset
{
    public float MapSizeX { get; set; }
    public float MapSizeY { get; set; }
    public float Latitude { get; set; }
    public string RootScene { get; set; } = string.Empty;
    public string TerrainScene { get; set; } = string.Empty;
}

/// <summary>File assets/workshop/&lt;entryId&gt;.json: parts, hardpoints, material slots and mesh source.</summary>
public sealed class WorkshopSceneAsset
{
    public int SchemaVersion { get; set; } = 1;
    public string EntryId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string MeshName { get; set; } = string.Empty;
    public string MeshSource { get; set; } = "empty";
    public string MeshDescription { get; set; } = string.Empty;
    public Dictionary<string, string> MaterialColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WorkshopPart> Parts { get; set; } = new();
    public List<WorkshopHardpoint> Hardpoints { get; set; } = new();
    public WorkshopMapAsset? Map { get; set; }
    public WorkshopOrdnanceAsset? Ordnance { get; set; }
}

/// <summary>Optional real prefab warhead values for cloned projectile/Missile components (0 = keep the base value).</summary>
public sealed class WorkshopOrdnanceAsset
{
    public float BlastYield { get; set; }
    public float PierceDamage { get; set; }
}

public sealed class WorkshopMaterialsAsset
{
    public int SchemaVersion { get; set; } = 1;
    public string EntryId { get; set; } = string.Empty;
    public Dictionary<string, string> Colors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WorkshopExportPreview
{
    public XenPackage Package { get; set; } = new();
    public XenValidationResult Validation { get; set; } = new();
    public string SceneJson { get; set; } = string.Empty;
    public string? MeshObj { get; set; }
    public string? MaterialsJson { get; set; }
    public List<string> AttachedPaths { get; set; } = new();
}

/// <summary>
/// Writes the workshop scene into package assets and saves the .xen. The workshop adds
/// assets/workshop/&lt;entryId&gt;.json, assets/meshes/&lt;entryId&gt;.obj (when a mesh exists) and
/// assets/materials/&lt;entryId&gt;.json. Existing clone recipe and unrelated assets are kept.
/// </summary>
public static class CleanWorkshopExporter
{
    public const string SceneRole = "workshopScene";
    public const string MeshRole = "workshopMesh";
    public const string MaterialsRole = "workshopMaterials";

    public static string ScenePath(XenDraftEntry entry) => "assets/workshop/" + entry.Id + ".json";
    public static string MeshPath(XenDraftEntry entry) => "assets/meshes/" + entry.Id + ".obj";
    public static string MaterialsPath(XenDraftEntry entry) => "assets/materials/" + entry.Id + ".json";

    /// <summary>Adds/replaces this entry's workshop assets in the draft. Returns the paths that were written.</summary>
    public static List<string> ExportAssets(WorkshopDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        var entry = document.Entry;
        var scene = document.Scene;

        // Remove stale workshop assets from an earlier export of this entry.
        foreach (var old in entry.Assets.Where(a => IsWorkshopAsset(a)).ToList()) document.RemoveAsset(old.Path);
        foreach (var oldPath in document.Draft.Assets.Keys.Where(k => IsOwnedPath(k, entry)).ToList())
        {
            if (!entry.Assets.Any(a => string.Equals(a.Path, oldPath, StringComparison.OrdinalIgnoreCase))) document.RemoveAsset(oldPath);
        }

        // The loader applies workshop meshes and part markers only to NEW entries. An override changes vanilla values
        // and must not carry preview-only scene assets that the game would ignore. Stale workshop assets were removed above.
        if (!entry.IsNew) return new List<string>();

        GameMeshWorkshopLoader.EnsureMaterialColors(scene);
        var written = new List<string>();
        var dto = ToAsset(document);
        var sceneJson = XenJson.Serialize(dto);
        document.AttachAsset(ScenePath(entry), SceneRole, Utf8(sceneJson), "3D workshop scene: parts, hardpoints, material slots and mesh source.");
        written.Add(ScenePath(entry));

        if (!scene.Mesh.IsEmpty)
        {
            var obj = scene.Mesh.ToObj();
            if (!string.IsNullOrWhiteSpace(obj))
            {
                document.AttachAsset(MeshPath(entry), MeshRole, Utf8(obj), $"Mesh '{scene.Mesh.Name}' exported by the Xenon 3D workshop ({scene.Mesh.Source}).");
                written.Add(MeshPath(entry));
            }
        }

        var materials = new WorkshopMaterialsAsset { EntryId = entry.Id, Colors = new Dictionary<string, string>(scene.MaterialColors, StringComparer.OrdinalIgnoreCase) };
        var materialsJson = XenJson.Serialize(materials);
        document.AttachAsset(MaterialsPath(entry), MaterialsRole, Utf8(materialsJson), "Material slot colours for the Xenon 3D workshop mesh.");
        written.Add(MaterialsPath(entry));
        return written;
    }

    /// <summary>Exports assets into the draft and returns the built package plus validation result without writing a file.</summary>
    public static WorkshopExportPreview ExportPreview(WorkshopDocument document)
    {
        ExportAssets(document);
        var package = document.Draft.BuildPackage();
        var validation = XenValidator.Validate(package, document.Catalog?.GameVersion, checkAssetHashes: true);
        var entry = document.Entry;
        return new WorkshopExportPreview
        {
            Package = package,
            Validation = validation,
            SceneJson = document.Draft.Assets.TryGetValue(ScenePath(entry), out var sceneBytes) ? Encoding.UTF8.GetString(sceneBytes) : string.Empty,
            MeshObj = document.Draft.Assets.TryGetValue(MeshPath(entry), out var meshBytes) ? Encoding.UTF8.GetString(meshBytes) : null,
            MaterialsJson = document.Draft.Assets.TryGetValue(MaterialsPath(entry), out var matBytes) ? Encoding.UTF8.GetString(matBytes) : null,
            AttachedPaths = document.Entry.Assets.Where(a => a.Role.StartsWith("workshop", StringComparison.Ordinal)).Select(a => a.Path).ToList()
        };
    }

    /// <summary>Exports the scene into the draft and saves one .xen package through XenModDraft.Save.</summary>
    public static XenValidationResult ExportAndSave(WorkshopDocument document, string path)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (string.IsNullOrWhiteSpace(path)) throw new XenPackageException("No output path was given.");
        ExportAssets(document);
        return document.Draft.Save(path, document.Catalog?.GameVersion);
    }

    /// <summary>Rebuilds a workshop document scene from assets already inside an opened .xen draft.</summary>
    public static bool LoadFromPackage(WorkshopDocument document)
    {
        if (document == null) return false;
        var entry = document.Entry;
        var sceneRef = entry.Assets.FirstOrDefault(a => string.Equals(a.Role, SceneRole, StringComparison.OrdinalIgnoreCase) || IsOwnedPath(a.Path, entry) && a.Path.StartsWith("assets/workshop/", StringComparison.OrdinalIgnoreCase));
        if (sceneRef == null) return false;
        if (!document.Draft.Assets.TryGetValue(sceneRef.Path, out var sceneBytes)) return false;
        WorkshopSceneAsset? asset;
        try { asset = XenJson.Deserialize<WorkshopSceneAsset>(Encoding.UTF8.GetString(sceneBytes)); }
        catch { return false; }
        if (asset == null) return false;

        var scene = document.Scene;
        scene.MeshName = asset.MeshName ?? string.Empty;
        scene.MeshDescription = asset.MeshDescription ?? string.Empty;
        scene.MaterialColors = new Dictionary<string, string>(asset.MaterialColors ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        scene.Parts = asset.Parts ?? new List<WorkshopPart>();
        scene.Hardpoints = asset.Hardpoints ?? new List<WorkshopHardpoint>();
        scene.OrdnanceBlastYield = asset.Ordnance?.BlastYield ?? 0f;
        scene.OrdnancePierceDamage = asset.Ordnance?.PierceDamage ?? 0f;
        if (asset.Map != null)
        {
            scene.MapSizeX = asset.Map.MapSizeX;
            scene.MapSizeY = asset.Map.MapSizeY;
            scene.Latitude = asset.Map.Latitude;
            scene.RootScene = asset.Map.RootScene ?? scene.RootScene;
            scene.TerrainScene = asset.Map.TerrainScene ?? scene.TerrainScene;
        }

        var meshRef = entry.Assets.FirstOrDefault(a => string.Equals(a.Role, MeshRole, StringComparison.OrdinalIgnoreCase) || IsOwnedPath(a.Path, entry) && a.Path.StartsWith("assets/meshes/", StringComparison.OrdinalIgnoreCase));
        if (meshRef != null && document.Draft.Assets.TryGetValue(meshRef.Path, out var meshBytes))
        {
            var mesh = EditableMesh.ImportObj(Encoding.UTF8.GetString(meshBytes), Path.GetFileNameWithoutExtension(meshRef.Path), out var error);
            if (mesh != null)
            {
                scene.Mesh = mesh;
                scene.Mesh.Source = "workshop-asset";
                if (string.IsNullOrWhiteSpace(scene.MeshDescription) || !scene.MeshDescription.Contains("package", StringComparison.OrdinalIgnoreCase))
                    scene.MeshDescription = $"Mesh loaded from package asset '{meshRef.Path}' ({mesh.Summary()}).";
            }
            else
            {
                scene.Mesh = new EditableMesh { Source = "empty" };
                scene.MeshDescription = $"Package mesh asset '{meshRef.Path}' could not be read: {error}";
            }
        }
        else
        {
            scene.Mesh = new EditableMesh { Source = "empty" };
        }
        return true;
    }

    public static WorkshopSceneAsset ToAsset(WorkshopDocument document)
    {
        document.SyncMapSceneFromFields();
        var scene = document.Scene;
        var dto = new WorkshopSceneAsset
        {
            EntryId = document.Entry.Id,
            Kind = document.Entry.Kind,
            ContentType = document.ContentType.ToString(),
            Name = document.Entry.Name,
            MeshName = string.IsNullOrWhiteSpace(scene.MeshName) ? scene.Mesh.Name : scene.MeshName,
            MeshSource = scene.Mesh.IsEmpty ? "empty" : scene.Mesh.Source,
            MeshDescription = scene.MeshDescription ?? string.Empty,
            MaterialColors = new Dictionary<string, string>(scene.MaterialColors, StringComparer.OrdinalIgnoreCase),
            Parts = scene.Parts.Select(ClonePart).ToList(),
            Hardpoints = scene.Hardpoints.Select(CloneHardpoint).ToList()
        };
        if (document.ContentType == WorkshopContentType.Map || scene.MapSizeX > 0 || scene.MapSizeY > 0)
        {
            dto.Map = new WorkshopMapAsset
            {
                MapSizeX = scene.MapSizeX,
                MapSizeY = scene.MapSizeY,
                Latitude = scene.Latitude,
                RootScene = scene.RootScene ?? string.Empty,
                TerrainScene = scene.TerrainScene ?? string.Empty
            };
        }
        if (scene.OrdnanceBlastYield > 0f || scene.OrdnancePierceDamage > 0f)
        {
            dto.Ordnance = new WorkshopOrdnanceAsset
            {
                BlastYield = scene.OrdnanceBlastYield,
                PierceDamage = scene.OrdnancePierceDamage
            };
        }
        return dto;
    }

    private static WorkshopPart ClonePart(WorkshopPart p) => new()
    {
        Id = p.Id, Label = p.Label, PartType = p.PartType,
        X = p.X, Y = p.Y, Z = p.Z,
        RotationX = p.RotationX, RotationY = p.RotationY, RotationZ = p.RotationZ,
        ScaleX = p.ScaleX, ScaleY = p.ScaleY, ScaleZ = p.ScaleZ,
        MaterialSlot = p.MaterialSlot, Visible = p.Visible,
        Options = p.Options == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>(p.Options, StringComparer.OrdinalIgnoreCase)
    };

    private static WorkshopHardpoint CloneHardpoint(WorkshopHardpoint h) => new()
    {
        Name = h.Name, X = h.X, Y = h.Y, Z = h.Z, WeaponKey = h.WeaponKey, Index = h.Index, AircraftKey = h.AircraftKey
    };

    private static bool IsWorkshopAsset(XenAssetRef asset) =>
        string.Equals(asset.Role, SceneRole, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(asset.Role, MeshRole, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(asset.Role, MaterialsRole, StringComparison.OrdinalIgnoreCase);

    private static bool IsOwnedPath(string path, XenDraftEntry entry) =>
        string.Equals(path, ScenePath(entry), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(path, MeshPath(entry), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(path, MaterialsPath(entry), StringComparison.OrdinalIgnoreCase);

    private static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);
}
