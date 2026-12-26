using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Xenon.Core.Workshop;

namespace Xenon.Loader;

internal sealed class WorkshopApplyResult
{
    public bool Applied { get; set; }
    public int MeshesReplaced { get; set; }
    public int PartsAdded { get; set; }
    public int MaterialsRecolored { get; set; }
}

/// <summary>
/// Applies a 3D workshop scene (mesh, material colours, visual part markers) to a cloned prefab at runtime.
/// Every call is defensive: missing Unity members or failed assets are logged as problems and never stop the mod.
/// Preview/generated meshes (builtin-preview, procedural map grid) are never written onto real game models.
/// This code has not been verified inside Nuclear Option.
/// </summary>
internal static class WorkshopRuntime
{
    private static readonly HashSet<string> AllowedMeshSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "game-mesh", "obj-import", "workshop-asset"
    };

    private static readonly HashSet<string> AllowedPartTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "attachment", "hardpoint", "pylon", "turret", "engine", "wing", "fuselage", "cockpit", "hull",
        "wheel", "antenna", "nuke_core", "warhead", "body", "fin", "seeker", "motor", "ordnance"
    };

    private static Mesh? _cubeMesh;

    public static WorkshopApplyResult Apply(
        GameObject prefab,
        WorkshopEntryAssets assets,
        string kind,
        string label,
        Action<string> problem,
        Action<string> info)
    {
        var result = new WorkshopApplyResult();
        if (prefab == null || assets == null || assets.Scene == null) return result;
        var scene = assets.Scene;
        var source = (scene.MeshSource ?? "empty").Trim();
        var isPreview = source.Length == 0 ||
                        source.IndexOf("preview", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        source.Equals("procedural", StringComparison.OrdinalIgnoreCase) ||
                        source.Equals("procedural-map-grid", StringComparison.OrdinalIgnoreCase) ||
                        source.Equals("empty", StringComparison.OrdinalIgnoreCase);

        if (isPreview)
        {
            info($"[Xenon] {label}: workshop mesh source '{source}' is a generated preview, not a game mesh. Mesh and part markers are not applied to the cloned game model.");
            return result;
        }
        if (!AllowedMeshSources.Contains(source))
        {
            info($"[Xenon] {label}: workshop mesh source '{source}' is not a supported game mesh source; mesh not applied.");
            return result;
        }

        result.Applied = true;

        // 1. Replace the most representative mesh renderer with the workshop mesh, scaled to its bounds.
        if (assets.HasMeshText)
        {
            if (!assets.TryParseMesh(out var parsed, out var parseError))
            {
                problem($"{label}: workshop OBJ mesh could not be read: {parseError}");
            }
            else if (!parsed.IsEmpty)
            {
                try
                {
                    if (ReplaceMainMesh(prefab, parsed, scene.Name, label, out var replacedName, problem))
                    {
                        result.MeshesReplaced = 1;
                        info($"[Xenon] {label}: replaced mesh on '{replacedName}' with workshop mesh '{parsed.Name}' ({parsed.Vertices.Count} vertices, {parsed.TriangleCount} triangles).");
                    }
                }
                catch (Exception ex)
                {
                    problem($"{label}: could not apply workshop mesh: {ex.Message}");
                }
            }
        }
        else if (source.Length > 0 && !source.Equals("empty", StringComparison.OrdinalIgnoreCase))
        {
            problem($"{label}: workshop scene says mesh source '{source}' but the mesh asset is missing.");
        }

        // 2. Recolour cloned renderer materials (Main colour on every renderer, named slots on matching renderers).
        if (scene.MaterialColors != null && scene.MaterialColors.Count > 0)
        {
            try { result.MaterialsRecolored = RecolorMaterials(prefab, scene, label, problem); }
            catch (Exception ex) { problem($"{label}: material recolour failed: {ex.Message}"); }
        }

        // 3. Add conservative visual part markers as child objects (never for maps, never preview-only scenes).
        if (!string.Equals(kind, "map", StringComparison.OrdinalIgnoreCase) && scene.Parts != null && scene.Parts.Count > 0)
        {
            try { result.PartsAdded = AddPartMarkers(prefab, scene, label, problem); }
            catch (Exception ex) { problem($"{label}: workshop parts could not be added: {ex.Message}"); }
        }

        return result;
    }

    // ------------------------------------------------------------------ mesh

    private static bool ReplaceMainMesh(GameObject prefab, ParsedObjMesh parsed, string sceneName, string label, out string replacedName, Action<string> problem)
    {
        replacedName = string.Empty;
        MeshFilter? targetFilter = null;
        SkinnedMeshRenderer? targetSkinned = null;
        Bounds targetBounds = new Bounds(Vector3.zero, Vector3.one);
        var bestScore = -1f;

        try
        {
            foreach (var filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter == null || filter.sharedMesh == null) continue;
                var score = MeshScore(filter.sharedMesh);
                if (score <= bestScore) continue;
                bestScore = score;
                targetFilter = filter;
                targetBounds = filter.sharedMesh.bounds;
            }
            foreach (var skinned in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skinned == null || skinned.sharedMesh == null) continue;
                var score = MeshScore(skinned.sharedMesh) * 1.05f;
                if (score <= bestScore) continue;
                bestScore = score;
                targetSkinned = skinned;
                targetFilter = null;
                targetBounds = skinned.sharedMesh.bounds;
            }
        }
        catch (Exception ex)
        {
            problem($"{label}: could not inspect cloned prefab meshes: {ex.Message}");
            return false;
        }

        if (targetFilter == null && targetSkinned == null)
        {
            problem($"{label}: cloned prefab has no MeshFilter or SkinnedMeshRenderer with a mesh; workshop mesh was not applied.");
            return false;
        }

        var sourceBounds = parsed.Bounds();
        var srcSize = new Vector3(sourceBounds.MaxX - sourceBounds.MinX, sourceBounds.MaxY - sourceBounds.MinY, sourceBounds.MaxZ - sourceBounds.MinZ);
        var srcCenter = new Vector3((sourceBounds.MinX + sourceBounds.MaxX) * 0.5f, (sourceBounds.MinY + sourceBounds.MaxY) * 0.5f, (sourceBounds.MinZ + sourceBounds.MaxZ) * 0.5f);
        var dstSize = targetBounds.size;
        var dstCenter = targetBounds.center;

        // Uniform scale keeps the workshop model's proportions; average the usable axis ratios.
        var sum = 0f; var count = 0;
        if (srcSize.x > 1e-4f && dstSize.x > 1e-4f) { sum += dstSize.x / srcSize.x; count++; }
        if (srcSize.y > 1e-4f && dstSize.y > 1e-4f) { sum += dstSize.y / srcSize.y; count++; }
        if (srcSize.z > 1e-4f && dstSize.z > 1e-4f) { sum += dstSize.z / srcSize.z; count++; }
        var scale = count > 0 ? sum / count : 1f;
        if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 1e-5f) scale = 1f;
        // Do not blow up a mesh when the target bounds are empty.
        if (dstSize.sqrMagnitude < 1e-8f) { scale = 1f; dstCenter = Vector3.zero; }

        var vertices = new Vector3[parsed.Vertices.Count];
        var normals = new Vector3[parsed.Vertices.Count];
        var uvs = new Vector2[parsed.Vertices.Count];
        for (var i = 0; i < parsed.Vertices.Count; i++)
        {
            var v = parsed.Vertices[i];
            vertices[i] = new Vector3((v.X - srcCenter.x) * scale + dstCenter.x, (v.Y - srcCenter.y) * scale + dstCenter.y, (v.Z - srcCenter.z) * scale + dstCenter.z);
            normals[i] = new Vector3(v.Nx, v.Ny, v.Nz);
            uvs[i] = new Vector2(v.U, v.V);
        }

        var mesh = new Mesh();
        mesh.name = "Xenon_Workshop_" + (string.IsNullOrWhiteSpace(parsed.Name) ? (string.IsNullOrWhiteSpace(sceneName) ? "Mesh" : sceneName) : parsed.Name);
        mesh.vertices = vertices;
        mesh.normals = normals;
        mesh.uv = uvs;
        mesh.triangles = parsed.Indices.ToArray();
        mesh.RecalculateBounds();
        if (mesh.normals == null || mesh.normals.Length != vertices.Length || mesh.normals.All(n => n.sqrMagnitude < 1e-8f))
            mesh.RecalculateNormals();

        if (targetFilter != null)
        {
            replacedName = targetFilter.name + " (" + targetFilter.sharedMesh.name + ")";
            targetFilter.sharedMesh = mesh;
        }
        else if (targetSkinned != null)
        {
            replacedName = targetSkinned.name + " (" + targetSkinned.sharedMesh.name + ")";
            targetSkinned.sharedMesh = mesh;
        }
        return true;
    }

    private static float MeshScore(Mesh mesh)
    {
        try
        {
            var size = mesh.bounds.size;
            var volume = Mathf.Abs(size.x * size.y * size.z);
            if (volume > 1e-6f) return volume;
        }
        catch { /* fall through */ }
        try { return 0.0001f * Mathf.Max(1, mesh.vertexCount); } catch { return 0f; }
    }

    // ------------------------------------------------------------------ materials

    private static int RecolorMaterials(GameObject prefab, WorkshopSceneAsset scene, string label, Action<string> problem)
    {
        if (!TryFindColor(scene.MaterialColors, "Main", out var mainColor) && scene.MaterialColors.Count > 0)
        {
            // Use the first declared colour as Main when no Main slot exists.
            foreach (var pair in scene.MaterialColors)
            {
                if (TryParseColor(pair.Value, out mainColor)) break;
            }
        }

        var changed = 0;
        var renderers = prefab.GetComponentsInChildren<Renderer>(true);
        foreach (var renderer in renderers)
        {
            if (renderer == null) continue;
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
            Material[] materials;
            try { materials = renderer.materials; }
            catch (Exception ex) { problem($"{label}: could not read materials of renderer '{renderer.name}': {ex.Message}"); continue; }
            if (materials == null) continue;

            foreach (var material in materials)
            {
                if (material == null) continue;
                var applied = false;
                if (mainColor.a > 0f || scene.MaterialColors.ContainsKey("Main"))
                {
                    applied |= TrySetMaterialColor(material, mainColor, 1f);
                }
                foreach (var pair in scene.MaterialColors)
                {
                    if (string.Equals(pair.Key, "Main", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!NameMatches(pair.Key, renderer.name) && !NameMatches(pair.Key, material.name)) continue;
                    if (!TryParseColor(pair.Value, out var slotColor)) continue;
                    applied |= TrySetMaterialColor(material, slotColor, 1f);
                }
                if (applied) changed++;
            }
        }
        return changed;
    }

    private static bool NameMatches(string slot, string? name)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(slot)) return false;
        return name.IndexOf(slot, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool TrySetMaterialColor(Material material, Color color, float alpha)
    {
        var applied = false;
        try
        {
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", new Color(color.r, color.g, color.b, color.a * alpha));
                applied = true;
            }
        }
        catch { /* shader may not expose _BaseColor */ }
        try
        {
            if (material.HasProperty("_Color"))
            {
                material.SetColor("_Color", new Color(color.r, color.g, color.b, color.a * alpha));
                applied = true;
            }
        }
        catch { /* shader may not expose _Color */ }
        return applied;
    }

    internal static bool TryParseColor(string? text, out Color color)
    {
        color = new Color(0.7f, 0.75f, 0.8f, 1f);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = text!.Trim();
        if (hex.StartsWith("#", StringComparison.Ordinal)) hex = hex.Substring(1);
        if (hex.Length == 3)
            hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
        if (hex.Length != 6 && hex.Length != 8) return false;
        if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return false;
        if (hex.Length == 6)
        {
            color = new Color(((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f, 1f);
        }
        else
        {
            color = new Color(((value >> 24) & 0xFF) / 255f, ((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f);
        }
        return true;
    }

    private static bool TryFindColor(Dictionary<string, string>? colors, string slot, out Color color)
    {
        color = new Color(0.7f, 0.75f, 0.8f, 1f);
        if (colors == null || colors.Count == 0) return false;
        foreach (var pair in colors)
        {
            if (!string.Equals(pair.Key, slot, StringComparison.OrdinalIgnoreCase)) continue;
            return TryParseColor(pair.Value, out color);
        }
        return false;
    }

    // ------------------------------------------------------------------ parts

    private static int AddPartMarkers(GameObject prefab, WorkshopSceneAsset scene, string label, Action<string> problem)
    {
        Material? template = null;
        try
        {
            foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
                var mats = renderer.sharedMaterials;
                template = mats?.FirstOrDefault(m => m != null);
                if (template != null) break;
            }
        }
        catch { /* handled below */ }
        if (template == null)
        {
            problem($"{label}: no renderer material found on the cloned prefab; workshop parts were skipped.");
            return 0;
        }

        var cube = GetUnitCubeMesh();
        var partsRoot = new GameObject("Xenon_WorkshopParts");
        try { partsRoot.transform.SetParent(prefab.transform, false); } catch { /* keep root */ }
        var materials = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        const int maxParts = 64;

        foreach (var part in scene.Parts)
        {
            if (part == null || !part.Visible) continue;
            var type = (part.PartType ?? string.Empty).Trim();
            if (!AllowedPartTypes.Contains(type)) continue;
            if (added >= maxParts) { problem($"{label}: workshop part limit ({maxParts}) reached; extra parts were skipped."); break; }

            var slot = string.IsNullOrWhiteSpace(part.MaterialSlot) ? "Main" : part.MaterialSlot;
            if (!materials.TryGetValue(slot, out var material))
            {
                try
                {
                    material = new Material(template);
                    material.name = "XenonPart_" + slot;
                    var color = new Color(0.7f, 0.75f, 0.8f, 1f);
                    if (!TryFindColor(scene.MaterialColors, slot, out color)) TryFindColor(scene.MaterialColors, "Main", out color);
                    TrySetMaterialColor(material, color, 1f);
                    materials[slot] = material;
                }
                catch (Exception ex)
                {
                    problem($"{label}: could not create part material for slot '{slot}': {ex.Message}");
                    continue;
                }
            }

            try
            {
                var go = new GameObject("XenonPart_" + Sanitize(part.Id.Length > 0 ? part.Id : part.Label));
                go.transform.SetParent(partsRoot.transform, false);
                go.transform.localPosition = new Vector3(part.X, part.Y, part.Z);
                go.transform.localRotation = Quaternion.Euler(part.RotationX, part.RotationY, part.RotationZ);
                go.transform.localScale = new Vector3(part.ScaleX == 0f ? 1f : part.ScaleX, part.ScaleY == 0f ? 1f : part.ScaleY, part.ScaleZ == 0f ? 1f : part.ScaleZ);
                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = cube;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                added++;
            }
            catch (Exception ex)
            {
                problem($"{label}: could not add workshop part '{part.Id}': {ex.Message}");
            }
        }
        return added;
    }

    private static string Sanitize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Part";
        var chars = text!.Trim().Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray();
        var result = new string(chars);
        return result.Length > 48 ? result.Substring(0, 48) : result;
    }

    private static Mesh GetUnitCubeMesh()
    {
        if (_cubeMesh != null) return _cubeMesh;
        // Cube centred on the origin, 1 m on each side. y is up.
        var vertices = new[]
        {
            new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f), new Vector3(0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f),
            new Vector3(-0.5f, -0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f)
        };
        var triangles = new[]
        {
            0, 2, 1, 0, 3, 2, // back
            4, 5, 6, 4, 6, 7, // front
            0, 1, 5, 0, 5, 4, // bottom
            3, 7, 6, 3, 6, 2, // top
            0, 4, 7, 0, 7, 3, // left
            1, 2, 6, 1, 6, 5  // right
        };
        var mesh = new Mesh { name = "Xenon_WorkshopPartCube" };
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        _cubeMesh = mesh;
        return mesh;
    }
}
