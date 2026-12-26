using System;
using System.IO;
using System.Linq;
using Xenon.Workshop;
using Xunit;

namespace Xenon.Core.Tests;

public class WorkshopMeshTests
{
    [Fact]
    public void Box_Has_Expected_Vertices_Triangles_Bounds_And_Normals()
    {
        var mesh = EditableMesh.Box(2f, 3f, 4f, "crate");

        Assert.False(mesh.IsEmpty);
        Assert.Equal("crate", mesh.Name);
        Assert.Equal("procedural", mesh.Source);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(12, mesh.TriangleCount);
        Assert.Equal(36, mesh.Indices.Count);

        var b = mesh.Bounds();
        Assert.Equal(-1f, b.MinX, 4);
        Assert.Equal(1f, b.MaxX, 4);
        Assert.Equal(-1.5f, b.MinY, 4);
        Assert.Equal(1.5f, b.MaxY, 4);
        Assert.Equal(-2f, b.MinZ, 4);
        Assert.Equal(2f, b.MaxZ, 4);

        Assert.All(mesh.Vertices, v =>
        {
            var length = MathF.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz);
            Assert.Equal(1f, length, 3);
        });
        Assert.Contains("8 vertices", mesh.Summary());
        Assert.Contains("12 triangles", mesh.Summary());
        Assert.Contains("source: procedural", mesh.Summary());
    }

    [Fact]
    public void Grid_And_Plane_Create_Subdivided_Flat_Meshes()
    {
        var grid = EditableMesh.Grid(10f, 20f, 2, 3, "ground");
        Assert.Equal(12, grid.Vertices.Count); // (2+1) * (3+1)
        Assert.Equal(12, grid.TriangleCount);   // 2*3 quads * 2 triangles
        Assert.Equal("ground", grid.Name);
        Assert.All(grid.Vertices, v =>
        {
            Assert.Equal(0f, v.Y, 4);
            Assert.Equal(0f, v.Nx, 4);
            Assert.Equal(1f, v.Ny, 4);
            Assert.Equal(0f, v.Nz, 4);
        });
        var gb = grid.Bounds();
        Assert.Equal(10f, gb.MaxX - gb.MinX, 4);
        Assert.Equal(0f, gb.MaxY - gb.MinY, 4);
        Assert.Equal(20f, gb.MaxZ - gb.MinZ, 4);

        var plane = EditableMesh.Plane(4f, 6f, "floor");
        Assert.Equal(4, plane.Vertices.Count);
        Assert.Equal(2, plane.TriangleCount);
        var pb = plane.Bounds();
        Assert.Equal(4f, pb.MaxX - pb.MinX, 4);
        Assert.Equal(6f, pb.MaxZ - pb.MinZ, 4);
    }

    [Fact]
    public void Obj_Export_And_Import_RoundTrip_Preserves_Geometry_And_Uvs()
    {
        var original = EditableMesh.Box(3f, 4f, 5f, "Round Trip");
        var v0 = original.Vertices[0];
        v0.U = 0.25f;
        v0.V = 0.75f;
        original.Vertices[0] = v0;

        var text = original.ToObj();
        Assert.Contains("v ", text);
        Assert.Contains("vt ", text);
        Assert.Contains("vn ", text);
        Assert.Contains("f ", text);
        Assert.Contains("o Round_Trip", text);

        var imported = EditableMesh.ImportObj(text, "Imported", out var error);
        Assert.NotNull(imported);
        Assert.Equal(string.Empty, error);
        Assert.Equal("Imported", imported!.Name);
        Assert.Equal("obj-import", imported.Source);
        Assert.Equal(original.Vertices.Count, imported.Vertices.Count);
        Assert.Equal(original.TriangleCount, imported.TriangleCount);

        var a = original.Bounds();
        var b = imported.Bounds();
        Assert.Equal(a.MinX, b.MinX, 4);
        Assert.Equal(a.MaxX, b.MaxX, 4);
        Assert.Equal(a.MinY, b.MinY, 4);
        Assert.Equal(a.MaxY, b.MaxY, 4);
        Assert.Equal(a.MinZ, b.MinZ, 4);
        Assert.Equal(a.MaxZ, b.MaxZ, 4);

        Assert.Equal(0.25f, imported.Vertices[0].U, 4);
        Assert.Equal(0.75f, imported.Vertices[0].V, 4);
        Assert.Equal(original.Vertices[0].Nx, imported.Vertices[0].Nx, 4);
        Assert.Equal(original.Vertices[0].Ny, imported.Vertices[0].Ny, 4);
        Assert.Equal(original.Vertices[0].Nz, imported.Vertices[0].Nz, 4);
    }

    [Fact]
    public void Obj_Import_Handles_Quads_Normals_Uvs_And_Negative_Indices()
    {
        const string obj = "# quad with negative indices\n"
            + "v 0 0 0\nv 2 0 0\nv 2 1 0\nv 0 1 0\n"
            + "vt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n"
            + "vn 0 0 1\n"
            + "f -4/-4/1 -3/-3/1 -2/-2/1 -1/-1/1\n";

        var mesh = EditableMesh.ImportObj(obj, "quad", out var error);

        Assert.NotNull(mesh);
        Assert.Equal(string.Empty, error);
        Assert.Equal(4, mesh!.Vertices.Count);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(2, mesh.Indices.Count / 3);
        var b = mesh.Bounds();
        Assert.Equal(0f, b.MinX, 4);
        Assert.Equal(2f, b.MaxX, 4);
        Assert.Equal(0f, b.MinY, 4);
        Assert.Equal(1f, b.MaxY, 4);
        Assert.Equal(0f, b.MinZ, 4);
        Assert.Equal(0f, b.MaxZ, 4);
        Assert.All(mesh.Vertices, v => Assert.Equal(1f, v.Nz, 4));
        Assert.Equal(0f, mesh.Vertices[0].U, 4);
        Assert.Equal(1f, mesh.Vertices[1].U, 4);
        Assert.Equal(1f, mesh.Vertices[2].V, 4);
    }

    [Fact]
    public void Obj_Import_Recalculates_Normals_When_Faces_Have_No_Normals()
    {
        const string obj = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
        var mesh = EditableMesh.ImportObj(obj, "triangle", out var error);
        Assert.NotNull(mesh);
        Assert.Equal(string.Empty, error);
        Assert.Equal(1, mesh!.TriangleCount);
        Assert.Equal(3, mesh.Vertices.Count);
        Assert.All(mesh.Vertices, v =>
        {
            Assert.Equal(1f, MathF.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz), 3);
            Assert.True(v.Nz > 0.99f);
        });
    }

    [Fact]
    public void Obj_Import_Reports_Errors_For_Bad_Data_Without_Throwing()
    {
        var empty = EditableMesh.ImportObj("   \n\t\n", "empty", out var emptyError);
        Assert.Null(empty);
        Assert.Contains("empty", emptyError, StringComparison.OrdinalIgnoreCase);

        var commentsOnly = EditableMesh.ImportObj("# comments only\n", "comments", out var commentsError);
        Assert.Null(commentsOnly);
        Assert.Contains("no vertex", commentsError, StringComparison.OrdinalIgnoreCase);

        var noVertices = EditableMesh.ImportObj("f 1 2 3\n", "no-vertices", out var noVertexError);
        Assert.Null(noVertices);
        Assert.Contains("does not exist", noVertexError, StringComparison.OrdinalIgnoreCase);

        var noFaces = EditableMesh.ImportObj("v 0 0 0\nv 1 0 0\nv 0 1 0\n", "no-faces", out var noFaceError);
        Assert.Null(noFaces);
        Assert.Contains("no usable faces", noFaceError, StringComparison.OrdinalIgnoreCase);

        var badVertex = EditableMesh.ImportObj("v a b c\nv 1 0 0\nv 0 1 0\nf 1 2 3\n", "bad-vertex", out var badVertexError);
        Assert.Null(badVertex);
        Assert.Contains("line 1", badVertexError);
        Assert.Contains("not a number", badVertexError, StringComparison.OrdinalIgnoreCase);

        var badFace = EditableMesh.ImportObj("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 9\n", "bad-face", out var badFaceError);
        Assert.Null(badFace);
        Assert.Contains("line 4", badFaceError);
        Assert.Contains("does not exist", badFaceError, StringComparison.OrdinalIgnoreCase);

        var zeroIndex = EditableMesh.ImportObj("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 0\n", "zero-index", out var zeroError);
        Assert.Null(zeroIndex);
        Assert.Contains("does not exist", zeroError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Obj_File_Import_And_Export_Work_And_Report_Clean_Errors()
    {
        using var temp = new TempFolder("xenon-workshop-obj");
        var mesh = EditableMesh.Box(1f, 2f, 3f, "FileMesh");
        var path = temp.Combine("nested", "mesh.obj");
        Assert.True(mesh.ExportObj(path, out var exportError));
        Assert.Equal(string.Empty, exportError);
        Assert.True(File.Exists(path));

        var imported = EditableMesh.ImportObjFile(path, out var importError);
        Assert.NotNull(imported);
        Assert.Equal(string.Empty, importError);
        Assert.Equal(12, imported!.TriangleCount);
        Assert.Equal(8, imported.Vertices.Count);

        var missing = EditableMesh.ImportObjFile(temp.Combine("missing.obj"), out var missingError);
        Assert.Null(missing);
        Assert.Contains("not found", missingError, StringComparison.OrdinalIgnoreCase);

        var empty = new EditableMesh();
        Assert.False(empty.ExportObj(temp.Combine("empty.obj"), out var emptyError));
        Assert.Contains("empty", emptyError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("No mesh loaded.", empty.Summary());
    }

    [Fact]
    public void Translate_Scale_And_Rotate_Change_Mesh_Bounds()
    {
        var mesh = EditableMesh.Box(2f, 4f, 6f, "mover");
        mesh.Translate(1f, 2f, 3f);
        var t = mesh.Bounds();
        Assert.Equal(0f, t.MinX, 3);
        Assert.Equal(2f, t.MaxX, 3);
        Assert.Equal(0f, t.MinY, 3);
        Assert.Equal(4f, t.MaxY, 3);
        Assert.Equal(0f, t.MinZ, 3);
        Assert.Equal(6f, t.MaxZ, 3);

        mesh.Scale(2f, 0.5f, 1f);
        var s = mesh.Bounds();
        Assert.Equal(4f, s.MaxX - s.MinX, 3);
        Assert.Equal(2f, s.MaxY - s.MinY, 3);
        Assert.Equal(6f, s.MaxZ - s.MinZ, 3);

        // Scaling by zero on any axis is ignored.
        var beforeZero = mesh.Bounds();
        mesh.Scale(0f, 1f, 1f);
        var afterZero = mesh.Bounds();
        Assert.Equal(beforeZero.MinX, afterZero.MinX, 4);
        Assert.Equal(beforeZero.MaxX, afterZero.MaxX, 4);

        mesh.Rotate(0f, 90f, 0f);
        var r = mesh.Bounds();
        Assert.Equal(6f, r.MaxX - r.MinX, 2);
        Assert.Equal(2f, r.MaxY - r.MinY, 2);
        Assert.Equal(4f, r.MaxZ - r.MinZ, 2);
    }

    [Fact]
    public void RecalculateNormals_Produces_Unit_Normals()
    {
        var mesh = new EditableMesh { Name = "manual", Source = "test" };
        mesh.Vertices.Add(new MeshVertex(0f, 0f, 0f));
        mesh.Vertices.Add(new MeshVertex(1f, 0f, 0f));
        mesh.Vertices.Add(new MeshVertex(0f, 1f, 0f));
        mesh.Indices.AddRange(new[] { 0, 1, 2 });

        mesh.RecalculateNormals();

        Assert.All(mesh.Vertices, v =>
        {
            var length = MathF.Sqrt(v.Nx * v.Nx + v.Ny * v.Ny + v.Nz * v.Nz);
            Assert.Equal(1f, length, 3);
            Assert.True(v.Nz > 0.99f);
        });
    }

    [Fact]
    public void Bounds_Of_Empty_Mesh_Are_Zero_And_Summary_Is_Helpful()
    {
        var mesh = new EditableMesh();
        Assert.True(mesh.IsEmpty);
        Assert.Equal(0, mesh.TriangleCount);
        var b = mesh.Bounds();
        Assert.Equal(0f, b.MinX);
        Assert.Equal(0f, b.MaxX);
        Assert.Equal("No mesh loaded.", mesh.Summary());
        Assert.Equal(string.Empty, mesh.ToObj());
    }
}
