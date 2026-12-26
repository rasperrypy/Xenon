using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Xenon.Core.Workshop;

/// <summary>Map fields stored in a 3D workshop scene asset.</summary>
public sealed class WorkshopMapAsset
{
    public float MapSizeX { get; set; }
    public float MapSizeY { get; set; }
    public float Latitude { get; set; }
    public string RootScene { get; set; } = string.Empty;
    public string TerrainScene { get; set; } = string.Empty;
}

/// <summary>One part entry from assets/workshop/&lt;entryId&gt;.json.</summary>
public sealed class WorkshopPartAsset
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

/// <summary>One hardpoint marker from assets/workshop/&lt;entryId&gt;.json.</summary>
public sealed class WorkshopHardpointAsset
{
    public string Name { get; set; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public string WeaponKey { get; set; } = string.Empty;
    public int Index { get; set; }
    public string AircraftKey { get; set; } = string.Empty;
}

/// <summary>Optional real prefab warhead values written by the Xenon 3D workshop (0 = keep the base prefab value).</summary>
public sealed class WorkshopOrdnanceAsset
{
    public float BlastYield { get; set; }
    public float PierceDamage { get; set; }
}

/// <summary>Readable form of assets/workshop/&lt;entryId&gt;.json written by the Xenon 3D workshop.</summary>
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
    public List<WorkshopPartAsset> Parts { get; set; } = new();
    public List<WorkshopHardpointAsset> Hardpoints { get; set; } = new();
    public WorkshopMapAsset? Map { get; set; }
    public WorkshopOrdnanceAsset? Ordnance { get; set; }
}

/// <summary>Readable form of assets/materials/&lt;entryId&gt;.json.</summary>
public sealed class WorkshopMaterialsAsset
{
    public int SchemaVersion { get; set; } = 1;
    public string EntryId { get; set; } = string.Empty;
    public Dictionary<string, string> Colors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>All workshop assets found for one entry. Missing or malformed files are reported in Errors.</summary>
public sealed class WorkshopEntryAssets
{
    public string EntryId { get; set; } = string.Empty;
    public WorkshopSceneAsset? Scene { get; set; }
    public WorkshopMaterialsAsset? Materials { get; set; }
    public string? MeshObjText { get; set; }
    public string? SceneJson { get; set; }
    public List<string> Errors { get; } = new();

    public bool HasScene => Scene != null;
    public bool HasMeshText => !string.IsNullOrWhiteSpace(MeshObjText);

    /// <summary>Reads and validates the OBJ mesh text. Returns false with a clear error when missing or malformed.</summary>
    public bool TryParseMesh(out ParsedObjMesh mesh, out string error)
    {
        mesh = new ParsedObjMesh();
        error = string.Empty;
        if (!HasMeshText)
        {
            error = "No workshop mesh asset (.obj) was found.";
            return false;
        }
        return ObjMeshParser.TryParse(MeshObjText!, out mesh, out error);
    }
}

/// <summary>One vertex of a parsed Wavefront OBJ mesh.</summary>
public sealed class ObjVertex
{
    public float X;
    public float Y;
    public float Z;
    public float Nx;
    public float Ny;
    public float Nz;
    public float U;
    public float V;
}

/// <summary>Triangle mesh parsed from Wavefront OBJ text or from an OBJ workshop asset.</summary>
public sealed class ParsedObjMesh
{
    public string Name { get; set; } = string.Empty;
    public List<ObjVertex> Vertices { get; } = new();
    public List<int> Indices { get; } = new();

    public bool IsEmpty => Vertices.Count == 0 || Indices.Count < 3;
    public int TriangleCount => Indices.Count / 3;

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

    public void RecalculateNormals()
    {
        for (var i = 0; i < Vertices.Count; i++)
        {
            Vertices[i].Nx = 0f; Vertices[i].Ny = 0f; Vertices[i].Nz = 0f;
        }
        for (var i = 0; i + 2 < Indices.Count; i += 3)
        {
            var a = Indices[i]; var b = Indices[i + 1]; var c = Indices[i + 2];
            var va = Vertices[a]; var vb = Vertices[b]; var vc = Vertices[c];
            var ux = vb.X - va.X; var uy = vb.Y - va.Y; var uz = vb.Z - va.Z;
            var vx = vc.X - va.X; var vy = vc.Y - va.Y; var vz = vc.Z - va.Z;
            var nx = uy * vz - uz * vy;
            var ny = uz * vx - ux * vz;
            var nz = ux * vy - uy * vx;
            Vertices[a].Nx += nx; Vertices[a].Ny += ny; Vertices[a].Nz += nz;
            Vertices[b].Nx += nx; Vertices[b].Ny += ny; Vertices[b].Nz += nz;
            Vertices[c].Nx += nx; Vertices[c].Ny += ny; Vertices[c].Nz += nz;
        }
        for (var i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i];
            var len = (float)Math.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz);
            if (len < 1e-6f) { v.Nx = 0f; v.Ny = 1f; v.Nz = 0f; }
            else { v.Nx /= len; v.Ny /= len; v.Nz /= len; }
        }
    }
}

/// <summary>
/// Minimal, strict Wavefront OBJ reader for workshop meshes. Supports v, vt, vn and f with
/// v, v/vt, v//vn and v/vt/vn tokens, negative (relative) indices and polygon triangulation.
/// </summary>
public static class ObjMeshParser
{
    public static bool TryParse(string? text, out ParsedObjMesh mesh, out string error)
    {
        mesh = new ParsedObjMesh();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "OBJ text is empty.";
            return false;
        }

        var positions = new List<(float X, float Y, float Z)>();
        var texcoords = new List<(float U, float V)>();
        var normals = new List<(float X, float Y, float Z)>();
        var faces = new List<(int V, int Vt, int Vn)[]>();
        var lineNumber = 0;
        var name = string.Empty;

        foreach (var rawLine in text!.Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var hash = line.IndexOf('#');
            if (hash >= 0) line = line.Substring(0, hash).Trim();
            if (line.Length == 0) continue;
            var tokens = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) continue;

            switch (tokens[0])
            {
                case "o":
                    if (name.Length == 0 && tokens.Length > 1) name = tokens[1];
                    break;
                case "v":
                    if (tokens.Length < 4 || !TryFloat(tokens[1], out var px) || !TryFloat(tokens[2], out var py) || !TryFloat(tokens[3], out var pz))
                        return Fail($"line {lineNumber}: vertex needs three numbers (v x y z).", out mesh, out error);
                    positions.Add((px, py, pz));
                    break;
                case "vt":
                    if (tokens.Length < 2 || !TryFloat(tokens[1], out var u))
                        return Fail($"line {lineNumber}: texture coordinate is not a number.", out mesh, out error);
                    var v = 0f;
                    if (tokens.Length > 2 && !TryFloat(tokens[2], out v))
                        return Fail($"line {lineNumber}: texture coordinate is not a number.", out mesh, out error);
                    texcoords.Add((u, v));
                    break;
                case "vn":
                    if (tokens.Length < 4 || !TryFloat(tokens[1], out var nx) || !TryFloat(tokens[2], out var ny) || !TryFloat(tokens[3], out var nz))
                        return Fail($"line {lineNumber}: normal needs three numbers (vn x y z).", out mesh, out error);
                    normals.Add((nx, ny, nz));
                    break;
                case "f":
                    if (tokens.Length < 4)
                        return Fail($"line {lineNumber}: a face needs at least three vertices.", out mesh, out error);
                    var corners = new (int V, int Vt, int Vn)[tokens.Length - 1];
                    for (var i = 1; i < tokens.Length; i++)
                    {
                        var parts = tokens[i].Split('/');
                        if (parts.Length > 3 || !TryIndex(parts[0], positions.Count, out var vi) || vi < 0)
                            return Fail($"line {lineNumber}: face vertex '{tokens[i]}' is not a valid vertex index.", out mesh, out error);
                        var vt = -1;
                        if (parts.Length > 1 && parts[1].Length > 0)
                        {
                            if (!TryIndex(parts[1], texcoords.Count, out vt) || vt < 0)
                                return Fail($"line {lineNumber}: face texture index '{parts[1]}' is not valid.", out mesh, out error);
                        }
                        var vn = -1;
                        if (parts.Length > 2 && parts[2].Length > 0)
                        {
                            if (!TryIndex(parts[2], normals.Count, out vn) || vn < 0)
                                return Fail($"line {lineNumber}: face normal index '{parts[2]}' is not valid.", out mesh, out error);
                        }
                        corners[i - 1] = (vi, vt, vn);
                    }
                    faces.Add(corners);
                    break;
                case "s":
                case "g":
                case "usemtl":
                case "mtllib":
                    break;
                default:
                    break; // unsupported records are ignored
            }
        }

        if (positions.Count == 0 || faces.Count == 0)
        {
            error = "OBJ has no vertices or faces.";
            return false;
        }

        var built = new ParsedObjMesh { Name = name };
        var hasNormals = normals.Count > 0 && faces.SelectMany(f => f).All(c => c.Vn >= 0);
        foreach (var face in faces)
        {
            for (var i = 1; i + 1 < face.Length; i++)
            {
                Append(face[0]); Append(face[i]); Append(face[i + 1]);
            }
        }
        if (built.Indices.Count < 3)
        {
            mesh = new ParsedObjMesh();
            error = "OBJ has no triangles.";
            return false;
        }
        if (!hasNormals) built.RecalculateNormals();
        mesh = built;
        return true;

        void Append((int V, int Vt, int Vn) corner)
        {
            var p = positions[corner.V];
            var vertex = new ObjVertex { X = p.X, Y = p.Y, Z = p.Z };
            if (corner.Vt >= 0 && corner.Vt < texcoords.Count) { vertex.U = texcoords[corner.Vt].U; vertex.V = texcoords[corner.Vt].V; }
            if (corner.Vn >= 0 && corner.Vn < normals.Count) { vertex.Nx = normals[corner.Vn].X; vertex.Ny = normals[corner.Vn].Y; vertex.Nz = normals[corner.Vn].Z; }
            built.Indices.Add(built.Vertices.Count);
            built.Vertices.Add(vertex);
        }
    }

    private static bool Fail(string message, out ParsedObjMesh mesh, out string error)
    {
        mesh = new ParsedObjMesh();
        error = message;
        return false;
    }

    private static bool TryFloat(string token, out float value) =>
        float.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);

    private static bool TryIndex(string token, int count, out int index)
    {
        index = -1;
        if (!int.TryParse(token, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var raw) || raw == 0) return false;
        var resolved = raw > 0 ? raw - 1 : count + raw;
        if (resolved < 0 || resolved >= count) return false;
        index = resolved;
        return true;
    }
}
