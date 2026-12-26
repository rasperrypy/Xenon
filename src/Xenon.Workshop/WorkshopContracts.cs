using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Workshop;

/// <summary>The five content families edited by the Xenon 3D workshop.</summary>
public enum WorkshopContentType
{
    Plane,
    Missile,
    Nuke,
    Car,
    Map
}

public sealed class WorkshopIssue
{
    public bool IsError { get; set; } = true;
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public override string ToString() => (IsError ? "ERROR " : "WARNING ") + (Code.Length > 0 ? "[" + Code + "] " : string.Empty) + Message;
}

public sealed class WorkshopPreset
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed class WorkshopField
{
    public string Path { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Hint { get; set; } = string.Empty;
    public bool IsReadOnly { get; set; }
}

public sealed class WorkshopFieldGroup
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<WorkshopField> Fields { get; set; } = new();
}

/// <summary>A part or hardpoint that the parts view offers for one content type.</summary>
public sealed class WorkshopPartTemplate
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>fuselage, wing, engine, pylon, hardpoint, ordnance, nuke, wheel, turret, material, terrain, airbase, spawn or attachment.</summary>
    public string PartType { get; set; } = "attachment";
    public string Description { get; set; } = string.Empty;
    public string DefaultMaterial { get; set; } = "Main";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float ScaleX { get; set; } = 1f;
    public float ScaleY { get; set; } = 1f;
    public float ScaleZ { get; set; } = 1f;
}

/// <summary>One content family module. Each module owns its presets, stat groups, parts and checks.</summary>
public interface IWorkshopModule
{
    string Id { get; }
    string Title { get; }
    string Summary { get; }
    WorkshopContentType Type { get; }
    bool Supports(WorkshopContentType type);
    IReadOnlyList<WorkshopPreset> Presets(WorkshopDocument document);
    void ApplyPreset(WorkshopDocument document, string presetId, out string message);
    IReadOnlyList<WorkshopFieldGroup> StatGroups(WorkshopDocument document);
    IReadOnlyList<WorkshopPartTemplate> Parts(WorkshopDocument document);
    IReadOnlyList<WorkshopIssue> Validate(WorkshopDocument document);
    /// <summary>Called when an entry is opened. Fill document.Scene defaults for this content type.</summary>
    void PrepareScene(WorkshopDocument document);
}

public struct MeshVertex
{
    public float X;
    public float Y;
    public float Z;
    public float Nx;
    public float Ny;
    public float Nz;
    public float U;
    public float V;

    public MeshVertex(float x, float y, float z) : this()
    {
        X = x; Y = y; Z = z; Nx = 0; Ny = 1; Nz = 0;
    }
}

/// <summary>Editable triangle mesh. Viewport and importer/exporter code extend this partial class.</summary>
public sealed partial class EditableMesh
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Where the mesh came from: game-mesh, obj-import, procedural or built-in-preview.</summary>
    public string Source { get; set; } = "empty";
    public List<MeshVertex> Vertices { get; set; } = new();
    public List<int> Indices { get; set; } = new();

    public bool IsEmpty => Vertices.Count == 0 || Indices.Count < 3;
    public int TriangleCount => Indices.Count / 3;

    public void RecalculateNormals()
    {
        for (var i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i];
            v.Nx = 0; v.Ny = 0; v.Nz = 0;
            Vertices[i] = v;
        }
        for (var i = 0; i + 2 < Indices.Count; i += 3)
        {
            var a = Indices[i]; var b = Indices[i + 1]; var c = Indices[i + 2];
            if (a < 0 || b < 0 || c < 0 || a >= Vertices.Count || b >= Vertices.Count || c >= Vertices.Count) continue;
            var va = Vertices[a]; var vb = Vertices[b]; var vc = Vertices[c];
            var ux = vb.X - va.X; var uy = vb.Y - va.Y; var uz = vb.Z - va.Z;
            var vx = vc.X - va.X; var vy = vc.Y - va.Y; var vz = vc.Z - va.Z;
            var nx = uy * vz - uz * vy;
            var ny = uz * vx - ux * vz;
            var nz = ux * vy - uy * vx;
            AddNormal(a, nx, ny, nz); AddNormal(b, nx, ny, nz); AddNormal(c, nx, ny, nz);
        }
        for (var i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i];
            var len = MathF.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz);
            if (len < 1e-6f) { v.Nx = 0; v.Ny = 1; v.Nz = 0; }
            else { v.Nx /= len; v.Ny /= len; v.Nz /= len; }
            Vertices[i] = v;
        }
    }

    private void AddNormal(int index, float x, float y, float z)
    {
        var v = Vertices[index];
        v.Nx += x; v.Ny += y; v.Nz += z;
        Vertices[index] = v;
    }

    public (float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ) Bounds()
    {
        if (Vertices.Count == 0) return (0, 0, 0, 0, 0, 0);
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        foreach (var v in Vertices)
        {
            if (v.X < minX) minX = v.X; if (v.X > maxX) maxX = v.X;
            if (v.Y < minY) minY = v.Y; if (v.Y > maxY) maxY = v.Y;
            if (v.Z < minZ) minZ = v.Z; if (v.Z > maxZ) maxZ = v.Z;
        }
        return (minX, minY, minZ, maxX, maxY, maxZ);
    }
}

public sealed class WorkshopPart
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string PartType { get; set; } = "attachment";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float RotationX { get; set; }
    public float RotationY { get; set; }
    public float RotationZ { get; set; }
    public float ScaleX { get; set; } = 1f;
    public float ScaleY { get; set; } = 1f;
    public float ScaleZ { get; set; } = 1f;
    public string MaterialSlot { get; set; } = "Main";
    public bool Visible { get; set; } = true;
    public Dictionary<string, string> Options { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WorkshopHardpoint
{
    public string Name { get; set; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public string WeaponKey { get; set; } = string.Empty;
    public int Index { get; set; }
    public string AircraftKey { get; set; } = string.Empty;
}

/// <summary>Everything the 3D viewport shows and the workshop saves.</summary>
public sealed class WorkshopScene
{
    public string MeshName { get; set; } = string.Empty;
    public EditableMesh Mesh { get; set; } = new();
    public string MeshDescription { get; set; } = "No mesh loaded.";
    public List<WorkshopPart> Parts { get; set; } = new();
    public List<WorkshopHardpoint> Hardpoints { get; set; } = new();
    /// <summary>Material slot name to display colour in #RRGGBB or #RRGGBBAA form.</summary>
    public Dictionary<string, string> MaterialColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Optional terrain height field or map structure summary used by the map view.</summary>
    public float MapSizeX { get; set; }
    public float MapSizeY { get; set; }
    public float Latitude { get; set; }
    public string TerrainScene { get; set; } = string.Empty;
    public string RootScene { get; set; } = string.Empty;
    /// <summary>Optional real Missile.blastYield (kg TNT) for cloned projectile prefabs. 0 keeps the base prefab value.</summary>
    public float OrdnanceBlastYield { get; set; }
    /// <summary>Optional real Missile.pierceDamage for cloned projectile prefabs. 0 keeps the base prefab value.</summary>
    public float OrdnancePierceDamage { get; set; }
}

/// <summary>A base entry opened in the workshop together with its draft entry and scene.</summary>
public sealed class WorkshopDocument
{
    public XenModDraft Draft { get; set; }
    public XenDraftEntry Entry { get; set; }
    public GameCatalog Catalog { get; set; }
    public GameInstall? Install { get; set; }
    public GameCatalogEntry? BaseEntry { get; set; }
    public WorkshopContentType ContentType { get; set; }
    public WorkshopScene Scene { get; set; } = new();

    public WorkshopDocument(XenModDraft draft, XenDraftEntry entry, GameCatalog catalog, GameCatalogEntry? baseEntry, GameInstall? install = null)
    {
        Draft = draft;
        Entry = entry;
        Catalog = catalog;
        BaseEntry = baseEntry;
        Install = install;
        ContentType = Classify(baseEntry, entry);
        SyncMapSceneFromFields();
    }

    /// <summary>Copies the entry's map values into the workshop scene so exported scene fields never go stale.</summary>
    public void SyncMapSceneFromFields()
    {
        var root = FieldValue("map.rootScene");
        if (!string.IsNullOrWhiteSpace(root)) Scene.RootScene = root;
        var additive = FieldValue("map.additiveScene");
        if (!string.IsNullOrWhiteSpace(additive)) Scene.TerrainScene = additive;
        var sizeX = ParseFloat(FieldValue("settings.mapSize.x"));
        if (sizeX > 0f) Scene.MapSizeX = sizeX;
        var sizeY = ParseFloat(FieldValue("settings.mapSize.y"));
        if (sizeY > 0f) Scene.MapSizeY = sizeY;
        var latitudeText = FieldValue("settings.latitude");
        if (!string.IsNullOrWhiteSpace(latitudeText) && float.TryParse(latitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude)) Scene.Latitude = latitude;
    }

    public const string OrdnanceBlastYieldField = "ordnance.blastYield";
    public const string OrdnancePierceDamageField = "ordnance.pierceDamage";

    private static bool IsOrdnanceKind(string kind) =>
        string.Equals(kind, XenKinds.Missile, StringComparison.Ordinal) || string.Equals(kind, XenKinds.Weapon, StringComparison.Ordinal);

    private static string FormatOrdnance(float value) =>
        value > 0f ? value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;

    public string Kind => Entry.Kind;

    public static WorkshopContentType Classify(GameCatalogEntry? baseEntry, XenDraftEntry? entry = null)
    {
        var kind = baseEntry?.Kind ?? entry?.Kind ?? XenKinds.Aircraft;
        var values = baseEntry?.Values;
        switch (kind)
        {
            case XenKinds.Map: return WorkshopContentType.Map;
            case XenKinds.Vehicle: return WorkshopContentType.Car;
            case XenKinds.Aircraft: return WorkshopContentType.Plane;
            default:
                return IsNuclear(values, baseEntry?.Key ?? string.Empty) ? WorkshopContentType.Nuke : WorkshopContentType.Missile;
        }
    }

    public static bool IsNuclear(IEnumerable<KeyValuePair<string, JsonElement>>? values, string key)
    {
        if (!string.IsNullOrEmpty(key) && (key.Contains("nuke", StringComparison.OrdinalIgnoreCase) || key.Contains("nuclear", StringComparison.OrdinalIgnoreCase))) return true;
        if (values == null) return false;
        foreach (var pair in values)
        {
            if (pair.Key.EndsWith("nuclear", StringComparison.OrdinalIgnoreCase) && pair.Value.ValueKind == JsonValueKind.True) return true;
        }
        return false;
    }

    private bool IsOrdnanceField(string path, out bool isBlastYield)
    {
        isBlastYield = string.Equals(path, OrdnanceBlastYieldField, StringComparison.OrdinalIgnoreCase);
        return IsOrdnanceKind(Entry.Kind) && (isBlastYield || string.Equals(path, OrdnancePierceDamageField, StringComparison.OrdinalIgnoreCase));
    }

    public string FieldValue(string path)
    {
        if (IsOrdnanceField(path, out var ordnanceBlast)) return FormatOrdnance(ordnanceBlast ? Scene.OrdnanceBlastYield : Scene.OrdnancePierceDamage);
        if (Entry.TryGetEffectiveValue(path, out var value)) return XenValue.Format(value);
        if (BaseEntry != null && BaseEntry.Values.TryGetValue(path, out var baseValue)) return XenValue.Format(baseValue);
        return string.Empty;
    }

    public bool TryGetField(string path, out string value)
    {
        if (IsOrdnanceField(path, out var ordnanceBlast))
        {
            value = FormatOrdnance(ordnanceBlast ? Scene.OrdnanceBlastYield : Scene.OrdnancePierceDamage);
            return true;
        }
        if (Entry.TryGetEffectiveValue(path, out var raw)) { value = XenValue.Format(raw); return true; }
        if (BaseEntry != null && BaseEntry.Values.TryGetValue(path, out var baseRaw)) { value = XenValue.Format(baseRaw); return true; }
        value = string.Empty;
        return false;
    }

    public string BaseFieldValue(string path)
    {
        if (IsOrdnanceField(path, out _)) return string.Empty;
        if (Entry.BaseValues.TryGetValue(path, out var value)) return XenValue.Format(value);
        if (BaseEntry != null && BaseEntry.Values.TryGetValue(path, out var baseValue)) return XenValue.Format(baseValue);
        return string.Empty;
    }

    public bool IsModified(string path)
    {
        if (IsOrdnanceField(path, out var ordnanceBlast))
            return (ordnanceBlast ? Scene.OrdnanceBlastYield : Scene.OrdnancePierceDamage) > 0f;
        return Entry.IsModified(path);
    }

    public bool SetField(string path, string text, out string error)
    {
        error = string.Empty;
        if (IsOrdnanceField(path, out var ordnanceBlast))
        {
            var trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                if (ordnanceBlast) Scene.OrdnanceBlastYield = 0f; else Scene.OrdnancePierceDamage = 0f;
                return true;
            }
            if (!float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || float.IsNaN(number) || float.IsInfinity(number) || number < 0f)
            {
                error = "Enter zero or a positive number (use a dot for decimals), or leave it empty to keep the base prefab value.";
                return false;
            }
            if (ordnanceBlast) Scene.OrdnanceBlastYield = number; else Scene.OrdnancePierceDamage = number;
            return true;
        }
        try
        {
            Entry.SetValueText(path, text, out error);
            return string.IsNullOrEmpty(error);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public IEnumerable<string> FieldPaths()
    {
        foreach (var path in Entry.AllFieldPaths()) yield return path;
        if (IsOrdnanceKind(Entry.Kind))
        {
            yield return OrdnanceBlastYieldField;
            yield return OrdnancePierceDamageField;
        }
    }

    /// <summary>Adds or replaces a file in the package assets and links it to this entry.</summary>
    public XenAssetRef AttachAsset(string path, string role, byte[] bytes, string description)
    {
        if (!path.StartsWith(XenSchema.AssetsFolder, StringComparison.OrdinalIgnoreCase)) path = XenSchema.AssetsFolder + path.TrimStart('/');
        path = path.Replace('\\', '/');
        Draft.Assets[path] = bytes;
        Entry.Assets.RemoveAll(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
        var asset = new XenAssetRef
        {
            Path = path,
            Role = role,
            Sha256 = XenHashing.Sha256Hex(bytes),
            Description = description
        };
        Entry.Assets.Add(asset);
        return asset;
    }

    public void RemoveAsset(string path)
    {
        Entry.Assets.RemoveAll(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
        if (!Draft.Entries.Any(e => !ReferenceEquals(e, Entry) && e.Assets.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase))))
            Draft.Assets.Remove(path);
    }

    private static float ParseFloat(string text) =>
        float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0f;
}
