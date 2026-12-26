using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xenon.Core.Packages;

namespace Xenon.Core.Workshop;

/// <summary>
/// Reads the optional 3D workshop assets attached to a content entry:
/// assets/workshop/&lt;entryId&gt;.json, assets/meshes/&lt;entryId&gt;.obj and assets/materials/&lt;entryId&gt;.json.
/// Uses bytes already loaded in the package, or opens the package zip read-only when needed.
/// Never throws for missing or malformed assets; problems are written to WorkshopEntryAssets.Errors.
/// </summary>
public static class WorkshopAssetReader
{
    public const string SceneRole = "workshopScene";
    public const string MeshRole = "workshopMesh";
    public const string MaterialsRole = "workshopMaterials";

    public static string ScenePath(string entryId) => "assets/workshop/" + entryId + ".json";
    public static string MeshPath(string entryId) => "assets/meshes/" + entryId + ".obj";
    public static string MaterialsPath(string entryId) => "assets/materials/" + entryId + ".json";

    public static WorkshopEntryAssets Read(XenContentEntry entry, XenPackage package)
    {
        var result = new WorkshopEntryAssets { EntryId = entry?.Id ?? string.Empty };
        if (entry == null || package == null)
        {
            result.Errors.Add("Entry or package is missing.");
            return result;
        }

        var scenePath = PathFor(entry, SceneRole, ScenePath(entry.Id));
        var meshPath = PathFor(entry, MeshRole, MeshPath(entry.Id));
        var materialsPath = PathFor(entry, MaterialsRole, MaterialsPath(entry.Id));

        var sceneJson = ReadText(package, scenePath, out var sceneError);
        if (sceneJson == null)
        {
            result.Errors.Add(sceneError.Length > 0 ? sceneError : $"Workshop scene asset '{scenePath}' is missing.");
            return result;
        }
        result.SceneJson = sceneJson;
        try
        {
            var scene = JsonSerializer.Deserialize<WorkshopSceneAsset>(sceneJson, XenJson.Options);
            if (scene == null)
            {
                result.Errors.Add($"Workshop scene '{scenePath}' is empty.");
            }
            else
            {
                scene.MaterialColors = CopyColors(scene.MaterialColors);
                scene.Parts ??= new List<WorkshopPartAsset>();
                scene.Hardpoints ??= new List<WorkshopHardpointAsset>();
                foreach (var part in scene.Parts.Where(p => p != null))
                {
                    part.Options ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (part.ScaleX == 0f && part.ScaleY == 0f && part.ScaleZ == 0f) { part.ScaleX = 1f; part.ScaleY = 1f; part.ScaleZ = 1f; }
                }
                result.Scene = scene;
            }
        }
        catch (JsonException ex)
        {
            result.Errors.Add($"Workshop scene '{scenePath}' is not valid JSON: {ex.Message}");
        }

        var materialsJson = ReadText(package, materialsPath, out _);
        if (materialsJson != null)
        {
            try
            {
                var materials = JsonSerializer.Deserialize<WorkshopMaterialsAsset>(materialsJson, XenJson.Options);
                if (materials != null)
                {
                    materials.Colors = CopyColors(materials.Colors);
                    result.Materials = materials;
                }
            }
            catch (JsonException ex)
            {
                result.Errors.Add($"Workshop materials '{materialsPath}' is not valid JSON: {ex.Message}");
            }
        }

        // The scene's own colour table is the authority; the separate materials asset fills gaps.
        if (result.Scene != null && result.Materials != null)
        {
            foreach (var pair in result.Materials.Colors)
                if (!result.Scene.MaterialColors.ContainsKey(pair.Key)) result.Scene.MaterialColors[pair.Key] = pair.Value;
        }

        result.MeshObjText = ReadText(package, meshPath, out var meshError);
        if (result.MeshObjText == null && meshError.Length > 0 && !meshError.Contains("bytes were not loaded")) result.Errors.Add(meshError);
        return result;
    }

    /// <summary>True when the entry references any workshop asset or the package contains the canonical workshop scene path.</summary>
    public static bool HasWorkshopAssets(XenContentEntry entry)
    {
        if (entry?.Assets == null) return false;
        return entry.Assets.Any(a => string.Equals(a.Role, SceneRole, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(a.Role, MeshRole, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(a.Role, MaterialsRole, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads UTF-8 text for a package asset path. Checks loaded assets first, then the zip file. Returns null when absent.</summary>
    public static string? ReadText(XenPackage package, string path, out string error)
    {
        error = string.Empty;
        if (package == null || string.IsNullOrWhiteSpace(path)) { error = "Asset path is empty."; return null; }
        if (package.Assets != null && package.Assets.TryGetValue(path, out var bytes) && bytes != null)
            return Encoding.UTF8.GetString(bytes);

        var source = package.SourcePath;
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            error = $"Workshop asset '{path}' is referenced but its bytes were not loaded and the package file is unavailable.";
            return null;
        }
        try
        {
            using var stream = File.OpenRead(source);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            var zipEntry = archive.Entries.FirstOrDefault(e => string.Equals(NormalizeZipPath(e.FullName), path, StringComparison.OrdinalIgnoreCase));
            if (zipEntry == null) { error = string.Empty; return null; } // optional asset simply absent
            using var entryStream = zipEntry.Open();
            using var memory = new MemoryStream();
            entryStream.CopyTo(memory);
            return Encoding.UTF8.GetString(memory.ToArray());
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
        {
            error = $"Could not read workshop asset '{path}' from the package: {ex.Message}";
            return null;
        }
    }

    private static string PathFor(XenContentEntry entry, string role, string fallback)
    {
        var asset = entry.Assets?.FirstOrDefault(a => string.Equals(a.Role, role, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(a.Path));
        if (asset == null) return fallback;
        var path = asset.Path.Replace('\\', '/');
        return path.StartsWith(XenSchema.AssetsFolder, StringComparison.OrdinalIgnoreCase) && !path.Contains("..") ? path : fallback;
    }

    private static string NormalizeZipPath(string fullName) => (fullName ?? string.Empty).Replace('\\', '/');

    private static Dictionary<string, string> CopyColors(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source == null) return result;
        foreach (var pair in source) if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value)) result[pair.Key] = pair.Value;
        return result;
    }
}
