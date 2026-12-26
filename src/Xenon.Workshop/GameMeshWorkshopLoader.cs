using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.GameScanner;

namespace Xenon.Workshop;

/// <summary>Loads a real game mesh for a workshop document and provides a clearly-labelled fallback preview.</summary>
public static class GameMeshWorkshopLoader
{
    public static readonly string[] DefaultSlots = { "Main", "Accent", "Metal", "Glass", "Ordnance", "Terrain", "Road", "Marker" };

    /// <summary>Tries to read the real game mesh referenced by the entry's prefab assets. Sets Scene.Mesh on success.</summary>
    public static bool TryLoadGameMesh(WorkshopDocument document, out string message)
    {
        message = string.Empty;
        try
        {
            if (document.Install == null || !document.Install.IsValid)
            {
                message = "No valid game install is selected.";
                return false;
            }
            if (document.ContentType == WorkshopContentType.Map)
            {
                message = "Maps use a terrain grid preview, not a single mesh prefab.";
                return false;
            }
            var assets = (document.BaseEntry?.Assets ?? new List<GameAssetInfo>())
                .Where(a => a.PathId > 0 && (string.Equals(a.Type, "GameObject", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(a.Type)) && IsMeshRole(a.Role))
                .OrderBy(a => RolePriority(a.Role, document.Kind))
                .ToList();
            if (assets.Count == 0)
            {
                message = "The catalog entry has no prefab path id to read a mesh from.";
                return false;
            }
            var result = GameMeshExtractor.Extract(document.Install, assets.Select(a => a.PathId));
            if (!result.Success)
            {
                message = result.Error.Length > 0 ? result.Error : "The game mesh could not be read.";
                return false;
            }
            var mesh = new EditableMesh
            {
                Name = string.IsNullOrWhiteSpace(result.MeshName) ? document.Entry.Key : result.MeshName,
                Source = "game-mesh"
            };
            foreach (var v in result.Vertices)
                mesh.Vertices.Add(new MeshVertex { X = v.X, Y = v.Y, Z = v.Z, Nx = v.Nx, Ny = v.Ny, Nz = v.Nz, U = v.U, V = v.V });
            mesh.Indices.AddRange(result.Indices);
            var allZero = mesh.Vertices.All(v => MathF.Abs(v.Nx) + MathF.Abs(v.Ny) + MathF.Abs(v.Nz) < 1e-8f);
            if (allZero) mesh.RecalculateNormals();

            document.Scene.Mesh = mesh;
            document.Scene.MeshName = mesh.Name;
            EnsureMaterialColors(document.Scene, result.MaterialNames.Concat(new[] { "Main", "Accent", "Metal" }));
            document.Scene.MeshDescription = $"Real game mesh '{result.MeshName}' (path id {result.MeshPathId}) from prefab '{result.PrefabName}' (path id {result.PrefabPathId}). {result.SourceNote}";
            message = document.Scene.MeshDescription;
            return true;
        }
        catch (Exception ex)
        {
            message = "Game mesh extraction failed: " + ex.Message;
            return false;
        }
    }

    /// <summary>Builds a box preview from catalog dimensions. It is never presented as the real game mesh.</summary>
    public static void UseFallbackPreview(WorkshopDocument document, string reason, out string message)
    {
        var length = FieldFloat(document, 10f, "definition.length", "definition.aircraftInfo.length", "definition.hullLength", "definition.size.x");
        var width = FieldFloat(document, 0f, "definition.width", "definition.aircraftInfo.width", "definition.wingSpan", "definition.size.y");
        var height = FieldFloat(document, 0f, "definition.height", "definition.aircraftInfo.height", "definition.size.z");
        var kind = document.ContentType;
        if (length <= 0.01f) length = kind switch { WorkshopContentType.Plane => 12f, WorkshopContentType.Car => 7f, WorkshopContentType.Missile => 2.5f, WorkshopContentType.Nuke => 3.5f, _ => 8f };
        if (width <= 0.01f) width = kind == WorkshopContentType.Plane ? length * 0.9f : kind == WorkshopContentType.Car ? MathF.Max(2.4f, length * 0.42f) : length * 0.22f;
        if (height <= 0.01f) height = kind == WorkshopContentType.Plane ? MathF.Max(2f, length * 0.22f) : kind == WorkshopContentType.Car ? MathF.Max(1.8f, length * 0.32f) : width;
        var mesh = EditableMesh.Box(width, height, length, document.Entry.Key + "_preview");
        mesh.Source = "builtin-preview";
        document.Scene.Mesh = mesh;
        document.Scene.MeshName = mesh.Name;
        EnsureMaterialColors(document.Scene, new[] { "Main", "Accent", "Metal" });
        document.Scene.MeshDescription = $"Built-in preview box built from catalog dimensions for {document.Entry.Key} ({width:0.##} x {height:0.##} x {length:0.##}). This is NOT the game mesh." + (string.IsNullOrWhiteSpace(reason) ? string.Empty : " Reason: " + reason);
        message = document.Scene.MeshDescription;
    }

    public static void EnsureMaterialColors(WorkshopScene scene, IEnumerable<string>? slots = null)
    {
        if (scene.MaterialColors == null) scene.MaterialColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var all = new List<string>(DefaultSlots);
        all.AddRange(scene.Parts.Select(p => p.MaterialSlot));
        all.AddRange(slots ?? Array.Empty<string>());
        var index = 0;
        foreach (var raw in all)
        {
            var slot = string.IsNullOrWhiteSpace(raw) ? "Main" : raw.Trim();
            if (scene.MaterialColors.ContainsKey(slot)) { index++; continue; }
            scene.MaterialColors[slot] = DefaultPalette[index % DefaultPalette.Length];
            index++;
        }
        if (!scene.MaterialColors.ContainsKey("Main")) scene.MaterialColors["Main"] = "#6FA8C9";
    }

    public static string ColorFor(WorkshopScene scene, string? slot)
    {
        if (scene.MaterialColors != null && !string.IsNullOrWhiteSpace(slot))
        {
            if (scene.MaterialColors.TryGetValue(slot!, out var color)) return color;
            var match = scene.MaterialColors.FirstOrDefault(p => string.Equals(p.Key, slot, StringComparison.OrdinalIgnoreCase));
            if (match.Key != null) return match.Value;
        }
        return "#6FA8C9";
    }

    private static float FieldFloat(WorkshopDocument document, float fallback, params string[] paths)
    {
        foreach (var path in paths)
        {
            var text = document.FieldValue(path);
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0f) return value;
        }
        return fallback;
    }

    private static bool IsMeshRole(string? role) =>
        string.IsNullOrWhiteSpace(role) ||
        role!.IndexOf("model", StringComparison.OrdinalIgnoreCase) >= 0 ||
        role.IndexOf("prefab", StringComparison.OrdinalIgnoreCase) >= 0 ||
        role.IndexOf("mesh", StringComparison.OrdinalIgnoreCase) >= 0;

    private static int RolePriority(string? role, string kind)
    {
        if (kind == XenKinds.Weapon && string.Equals(role, "projectileModel", StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.Equals(role, "model", StringComparison.OrdinalIgnoreCase)) return 1;
        if (string.Equals(role, "projectileModel", StringComparison.OrdinalIgnoreCase)) return 2;
        return 3;
    }

    private static readonly string[] DefaultPalette =
    {
        "#6FA8C9", "#D9A441", "#9AA7B2", "#4FA3C7", "#C05A3A", "#6B8E5A", "#B7A58A", "#E06C75"
    };
}
