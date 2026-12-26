using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Xenon.Workshop;

/// <summary>Wavefront OBJ import/export, transforms and procedural primitives for EditableMesh.</summary>
public sealed partial class EditableMesh
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Reads a Wavefront OBJ file from disk. Never throws for bad OBJ data; returns null with an error.</summary>
    public static EditableMesh? ImportObjFile(string path, out string error)
    {
        try
        {
            if (!File.Exists(path)) { error = "OBJ file was not found: " + path; return null; }
            return ImportObj(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), out error);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Parses Wavefront OBJ text. Supports v, vt, vn and f with triangles, quads and convex polygons; unsupported records are ignored.</summary>
    public static EditableMesh? ImportObj(string text, string name, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) { error = "OBJ text is empty."; return null; }

        var positions = new List<(float X, float Y, float Z)>();
        var texcoords = new List<(float U, float V)>();
        var normals = new List<(float X, float Y, float Z)>();
        var corners = new List<(int V, int Vt, int Vn)>();
        var faceCorners = new List<int>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var faces = 0;
        var skipped = 0;

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var hash = line.IndexOf('#');
            if (hash >= 0) line = line.Substring(0, hash).Trim();
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            try
            {
                switch (parts[0])
                {
                    case "v":
                        if (parts.Length < 4) { skipped++; break; }
                        positions.Add((ParseF(parts[1]), ParseF(parts[2]), ParseF(parts[3])));
                        break;
                    case "vt":
                        if (parts.Length < 3) { skipped++; break; }
                        texcoords.Add((ParseF(parts[1]), ParseF(parts[2])));
                        break;
                    case "vn":
                        if (parts.Length < 4) { skipped++; break; }
                        normals.Add((ParseF(parts[1]), ParseF(parts[2]), ParseF(parts[3])));
                        break;
                    case "f":
                        if (parts.Length < 4) { skipped++; break; }
                        var polygon = new List<(int V, int Vt, int Vn)>();
                        for (var i = 1; i < parts.Length; i++)
                        {
                            var token = parts[i];
                            var sub = token.Split('/');
                            var v = ParseFaceIndex(sub.Length > 0 ? sub[0] : string.Empty, positions.Count);
                            if (v < 0) throw new FormatException("face uses a vertex index that does not exist.");
                            var vt = -1;
                            var vn = -1;
                            if (sub.Length > 1 && sub[1].Length > 0)
                            {
                                vt = ParseFaceIndex(sub[1], texcoords.Count);
                                if (vt < 0) throw new FormatException("face uses a UV index that does not exist.");
                            }
                            if (sub.Length > 2 && sub[2].Length > 0)
                            {
                                vn = ParseFaceIndex(sub[2], normals.Count);
                                if (vn < 0) throw new FormatException("face uses a normal index that does not exist.");
                            }
                            polygon.Add((v, vt, vn));
                        }
                        // Triangulate around the first corner (convex polygons and quads).
                        for (var i = 1; i + 1 < polygon.Count; i++)
                        {
                            AddCorner(corners, faceCorners, polygon[0]);
                            AddCorner(corners, faceCorners, polygon[i]);
                            AddCorner(corners, faceCorners, polygon[i + 1]);
                        }
                        faces++;
                        break;
                    default:
                        // o, g, s, usemtl, mtllib, l, p and other records are not part of the editable mesh.
                        break;
                }
            }
            catch (FormatException ex)
            {
                error = $"OBJ line {lineIndex + 1}: {ex.Message}";
                return null;
            }
        }

        if (positions.Count == 0) { error = "OBJ contains no vertex (v) records."; return null; }
        if (faces == 0 || faceCorners.Count < 3) { error = "OBJ contains no usable faces (f records)."; return null; }

        var mesh = new EditableMesh
        {
            Name = string.IsNullOrWhiteSpace(name) ? "imported" : name,
            Source = "obj-import"
        };
        var map = new Dictionary<(int, int, int), int>();
        var anyMissingNormal = false;
        foreach (var corner in corners)
        {
            if (!map.TryGetValue(corner, out var index))
            {
                var p = positions[corner.V];
                var vertex = new MeshVertex(p.X, p.Y, p.Z);
                if (corner.Vt >= 0 && corner.Vt < texcoords.Count) { vertex.U = texcoords[corner.Vt].U; vertex.V = texcoords[corner.Vt].V; }
                if (corner.Vn >= 0 && corner.Vn < normals.Count)
                {
                    var n = normals[corner.Vn];
                    vertex.Nx = n.X; vertex.Ny = n.Y; vertex.Nz = n.Z;
                }
                else anyMissingNormal = true;
                index = mesh.Vertices.Count;
                mesh.Vertices.Add(vertex);
                map[corner] = index;
            }
            mesh.Indices.Add(index);
        }
        if (anyMissingNormal) mesh.RecalculateNormals();
        _ = skipped;
        return mesh;
    }

    private static float ParseF(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, Inv, out var value) || float.IsNaN(value) || float.IsInfinity(value))
            throw new FormatException($"'{text}' is not a number.");
        return value;
    }

    private static int ParseFaceIndex(string text, int count)
    {
        if (!int.TryParse(text, NumberStyles.Integer, Inv, out var raw)) throw new FormatException($"'{text}' is not an index.");
        if (raw == 0) return -1;
        var index = raw > 0 ? raw - 1 : count + raw;
        return index >= 0 && index < count ? index : -1;
    }

    private static void AddCorner(List<(int V, int Vt, int Vn)> corners, List<int> faceCorners, (int V, int Vt, int Vn) corner)
    {
        faceCorners.Add(corners.Count);
        corners.Add(corner);
    }

    /// <summary>Writes the mesh as Wavefront OBJ text with vertex positions, UVs, normals and 1-based triangles.</summary>
    public string ToObj()
    {
        if (IsEmpty) return string.Empty;
        var normalsZero = Vertices.All(v => MathF.Abs(v.Nx) + MathF.Abs(v.Ny) + MathF.Abs(v.Nz) < 1e-8f);
        if (normalsZero) RecalculateNormals();
        var sb = new StringBuilder();
        sb.Append("# Xenon workshop OBJ\n");
        sb.Append("# ").Append(SanitizeComment(Name)).Append('\n');
        sb.Append("# ").Append(VertexCountLabel()).Append('\n');
        sb.Append("o ").Append(SanitizeName(Name)).Append('\n');
        foreach (var v in Vertices)
            sb.Append("v ").Append(F(v.X)).Append(' ').Append(F(v.Y)).Append(' ').Append(F(v.Z)).Append('\n');
        foreach (var v in Vertices)
            sb.Append("vt ").Append(F(v.U)).Append(' ').Append(F(v.V)).Append('\n');
        foreach (var v in Vertices)
            sb.Append("vn ").Append(F(v.Nx)).Append(' ').Append(F(v.Ny)).Append(' ').Append(F(v.Nz)).Append('\n');
        for (var i = 0; i + 2 < Indices.Count; i += 3)
        {
            var a = Indices[i] + 1; var b = Indices[i + 1] + 1; var c = Indices[i + 2] + 1;
            sb.Append("f ").Append(a).Append('/').Append(a).Append('/').Append(a)
              .Append(' ').Append(b).Append('/').Append(b).Append('/').Append(b)
              .Append(' ').Append(c).Append('/').Append(c).Append('/').Append(c).Append('\n');
        }
        return sb.ToString();
    }

    public bool ExportObj(string path, out string error)
    {
        error = string.Empty;
        try
        {
            if (IsEmpty) { error = "The mesh is empty. Load or import a mesh first."; return false; }
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, ToObj(), new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string F(float value) => value.ToString("0.######", Inv);
    private static string SanitizeComment(string text) => (text ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ');
    private static string SanitizeName(string text)
    {
        var cleaned = new string((text ?? "mesh").Select(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' ? ch : '_').ToArray());
        return cleaned.Length == 0 ? "mesh" : cleaned;
    }

    private string VertexCountLabel() => $"{Vertices.Count} vertices, {TriangleCount} triangles, source: {Source}";

    /// <summary>Small human-readable summary for the UI and reports.</summary>
    public string Summary()
    {
        if (IsEmpty) return "No mesh loaded.";
        var b = Bounds();
        return $"{Vertices.Count:N0} vertices, {TriangleCount:N0} triangles | bounds {b.MaxX - b.MinX:0.##} x {b.MaxY - b.MinY:0.##} x {b.MaxZ - b.MinZ:0.##} m | source: {Source}";
    }

    public void Translate(float x, float y, float z)
    {
        for (var i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i]; v.X += x; v.Y += y; v.Z += z; Vertices[i] = v;
        }
    }

    public void Scale(float x, float y, float z)
    {
        if (MathF.Abs(x) < 1e-9f || MathF.Abs(y) < 1e-9f || MathF.Abs(z) < 1e-9f) return;
        for (var i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i]; v.X *= x; v.Y *= y; v.Z *= z; Vertices[i] = v;
        }
    }

    /// <summary>Rotates the vertices around the mesh centre. Angles are in degrees, applied X then Y then Z.</summary>
    public void Rotate(float xDegrees, float yDegrees, float zDegrees)
    {
        if (Vertices.Count == 0) return;
        var b = Bounds();
        var cx = (b.MinX + b.MaxX) * 0.5f; var cy = (b.MinY + b.MaxY) * 0.5f; var cz = (b.MinZ + b.MaxZ) * 0.5f;
        var rx = xDegrees * MathF.PI / 180f; var ry = yDegrees * MathF.PI / 180f; var rz = zDegrees * MathF.PI / 180f;
        var cosX = MathF.Cos(rx); var sinX = MathF.Sin(rx);
        var cosY = MathF.Cos(ry); var sinY = MathF.Sin(ry);
        var cosZ = MathF.Cos(rz); var sinZ = MathF.Sin(rz);
        for (var i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i];
            var px = v.X - cx; var py = v.Y - cy; var pz = v.Z - cz;
            var nx = v.Nx; var ny = v.Ny; var nz = v.Nz;
            // X axis
            var ty = py * cosX - pz * sinX; var tz = py * sinX + pz * cosX; py = ty; pz = tz;
            var tny = ny * cosX - nz * sinX; var tnz = ny * sinX + nz * cosX; ny = tny; nz = tnz;
            // Y axis
            var tx = px * cosY + pz * sinY; tz = -px * sinY + pz * cosY; px = tx; pz = tz;
            var tnx = nx * cosY + nz * sinY; tnz = -nx * sinY + nz * cosY; nx = tnx; nz = tnz;
            // Z axis
            tx = px * cosZ - py * sinZ; ty = px * sinZ + py * cosZ; px = tx; py = ty;
            tnx = nx * cosZ - ny * sinZ; tny = nx * sinZ + ny * cosZ; nx = tnx; ny = tny;

            v.X = px + cx; v.Y = py + cy; v.Z = pz + cz;
            v.Nx = nx; v.Ny = ny; v.Nz = nz;
            Vertices[i] = v;
        }
    }

    /// <summary>Adds every triangle of another mesh, including transformed part placement (simple translate/scale).</summary>
    public static EditableMesh Box(float width, float height, float depth, string name = "box")
    {
        width = MathF.Max(width, 0.001f); height = MathF.Max(height, 0.001f); depth = MathF.Max(depth, 0.001f);
        var hx = width * 0.5f; var hy = height * 0.5f; var hz = depth * 0.5f;
        var mesh = new EditableMesh { Name = name, Source = "procedural" };
        var pts = new[]
        {
            new MeshVertex(-hx, -hy, -hz), new MeshVertex(hx, -hy, -hz), new MeshVertex(hx, hy, -hz), new MeshVertex(-hx, hy, -hz),
            new MeshVertex(-hx, -hy, hz), new MeshVertex(hx, -hy, hz), new MeshVertex(hx, hy, hz), new MeshVertex(-hx, hy, hz)
        };
        mesh.Vertices.AddRange(pts);
        var tris = new[]
        {
            0, 2, 1, 0, 3, 2,       // -Z
            4, 5, 6, 4, 6, 7,       // +Z
            0, 1, 5, 0, 5, 4,       // -Y
            3, 6, 2, 3, 7, 6,       // +Y
            0, 4, 7, 0, 7, 3,       // -X
            1, 2, 6, 1, 6, 5        // +X
        };
        mesh.Indices.AddRange(tris);
        mesh.RecalculateNormals();
        // Box UVs: simple planar projections per face are not critical for the preview; keep 0..1 per face corner.
        for (var i = 0; i + 5 < mesh.Indices.Count; i += 6)
        {
            // no-op: UVs stay at zero; the viewport colours by material, not by texture.
        }
        return mesh;
    }

    /// <summary>Flat XZ grid centred at the origin, with +Y normals. Useful as ground or terrain preview.</summary>
    public static EditableMesh Grid(float width, float depth, int divisionsX, int divisionsZ, string name = "grid")
    {
        divisionsX = Math.Max(1, Math.Min(divisionsX, 200));
        divisionsZ = Math.Max(1, Math.Min(divisionsZ, 200));
        width = MathF.Max(width, 0.001f); depth = MathF.Max(depth, 0.001f);
        var mesh = new EditableMesh { Name = name, Source = "procedural" };
        for (var z = 0; z <= divisionsZ; z++)
        {
            for (var x = 0; x <= divisionsX; x++)
            {
                var v = new MeshVertex(-width * 0.5f + width * x / divisionsX, 0f, -depth * 0.5f + depth * z / divisionsZ);
                v.Nx = 0f; v.Ny = 1f; v.Nz = 0f; v.U = (float)x / divisionsX; v.V = (float)z / divisionsZ;
                mesh.Vertices.Add(v);
            }
        }
        var cols = divisionsX + 1;
        for (var z = 0; z < divisionsZ; z++)
        {
            for (var x = 0; x < divisionsX; x++)
            {
                var a = z * cols + x; var b = (z + 1) * cols + x; var c = z * cols + x + 1; var d = (z + 1) * cols + x + 1;
                mesh.Indices.Add(a); mesh.Indices.Add(b); mesh.Indices.Add(c);
                mesh.Indices.Add(c); mesh.Indices.Add(b); mesh.Indices.Add(d);
            }
        }
        return mesh;
    }

    public static EditableMesh Plane(float width, float depth, string name = "plane") => Grid(width, depth, 1, 1, name);
}
