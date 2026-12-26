using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Xenon.Workshop;

namespace Xenon.Editor.Workshop;

/// <summary>
/// Software 3D preview drawn with Avalonia's DrawingContext. It needs no GPU or OpenGL context.
/// Left drag orbits, right/middle drag pans, wheel zooms, R resets the camera.
/// </summary>
public sealed class WorkshopViewport : Control
{
    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#0A1017"));
    private static readonly IBrush HudBrush = new SolidColorBrush(Color.Parse("#B8C7D6"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#6F8194"));
    private static readonly Pen GridPen = new Pen(new SolidColorBrush(Color.Parse("#1D2C3A")), 1);
    private static readonly Pen AxisXPen = new Pen(new SolidColorBrush(Color.Parse("#D45C5C")), 1.5);
    private static readonly Pen AxisYPen = new Pen(new SolidColorBrush(Color.Parse("#5FC27A")), 1.5);
    private static readonly Pen AxisZPen = new Pen(new SolidColorBrush(Color.Parse("#5599E0")), 1.5);
    private static readonly Pen MarkerPen = new Pen(new SolidColorBrush(Color.Parse("#0A1017")), 1);
    private static readonly Typeface LabelFace = new Typeface("Consolas,Menlo,monospace");
    private readonly Dictionary<int, IBrush> _brushCache = new();

    private WorkshopScene? _scene;
    private EditableMesh? _shownMesh;
    private float _yaw = -0.65f;
    private float _pitch = 0.42f;
    private float _zoom = 1f;
    private Vector3 _pan;
    private int _dragMode; // 1 orbit, 2 pan
    private Point _lastPointer;
    private int _selectedHardpoint = -1;

    public WorkshopViewport()
    {
        Focusable = true;
        ClipToBounds = true;
        Background = BackgroundBrush;
        MinHeight = 260;
    }

    public IBrush Background { get; set; }

    /// <summary>Optional callback fired when the user clicks a hardpoint marker (index), for list selection.</summary>
    public Action<int>? HardpointClicked { get; set; }

    public void SetScene(WorkshopScene? scene, bool resetCamera = false)
    {
        _scene = scene;
        if (scene != null && (!ReferenceEquals(_shownMesh, scene.Mesh) || resetCamera))
        {
            _shownMesh = scene.Mesh;
            ResetCamera();
        }
        InvalidateVisual();
    }

    public void SelectHardpoint(int index)
    {
        _selectedHardpoint = index;
        InvalidateVisual();
    }

    public void ResetCamera()
    {
        _yaw = -0.65f;
        _pitch = 0.42f;
        _zoom = 1f;
        _pan = default;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ pointer input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed) _dragMode = 1;
        else if (point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed) _dragMode = 2;
        else return;
        _lastPointer = point.Position;
        e.Pointer.Capture(this);

        // A left click near a hardpoint marker selects it in the list.
        if (_dragMode == 1 && _scene != null && HardpointClicked != null)
        {
            var hit = HitTestHardpoint(point.Position);
            if (hit >= 0) { HardpointClicked(hit); e.Handled = true; }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragMode == 0) return;
        var point = e.GetCurrentPoint(this);
        var position = point.Position;
        var dx = (float)(position.X - _lastPointer.X);
        var dy = (float)(position.Y - _lastPointer.Y);
        _lastPointer = position;
        if (_dragMode == 1)
        {
            _yaw -= dx * 0.008f;
            _pitch = Math.Clamp(_pitch + dy * 0.008f, -1.45f, 1.45f);
        }
        else if (_dragMode == 2)
        {
            var camera = ComputeCamera(out var radius);
            var scale = camera.Distance * 2f * MathF.Tan(Fov * 0.5f) / Math.Max(1, (float)Bounds.Height);
            _pan += camera.Right * (-dx * scale) + camera.Up * (dy * scale);
            _ = radius;
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragMode = 0;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 0.86f : 1.16f), 0.12f, 12f);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.R)
        {
            ResetCamera();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ rendering

    private const float Fov = 50f * MathF.PI / 180f;

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        context.FillRectangle(BackgroundBrush, new Rect(0, 0, width, height));
        if (width < 20 || height < 20) return;

        using var clip = context.PushClip(new Rect(0, 0, width, height));
        var scene = _scene;
        if (scene == null)
        {
            DrawCenteredText(context, "No entry open. Choose a base model on the left.", width, height * 0.5, 14, MutedBrush);
            return;
        }

        var mesh = scene.Mesh;
        var hasMesh = mesh != null && !mesh.IsEmpty;
        var camera = ComputeCamera(out var radius, out var center);

        DrawGrid(context, camera, center, radius, width, height);
        DrawAxes(context, camera, center, radius, width, height);

        if (hasMesh)
        {
            DrawMesh(context, scene, mesh!, camera, width, height);
        }
        else
        {
            DrawCenteredText(context, "No mesh loaded. Use Import OBJ or Reload game mesh.", width, height * 0.5, 13, MutedBrush);
        }

        DrawParts(context, scene, camera, center, width, height);
        DrawHardpoints(context, scene, camera, center, width, height);

        // HUD. The mesh source and triangle counts are also shown below the viewport.
        DrawText(context, "Left drag: orbit   Right drag: pan   Wheel: zoom   R: reset camera", new Point(12, 10), 10.5, HudBrush);
        var sourceColor = scene.Mesh != null && scene.Mesh.Source == "game-mesh" ? "#6ED49A" : scene.Mesh != null && scene.Mesh.Source == "builtin-preview" ? "#E8B35A" : "#94A4B5";
        var badge = scene.Mesh != null && !scene.Mesh.IsEmpty ? "MESH SOURCE: " + scene.Mesh.Source.ToUpperInvariant() : "NO MESH";
        DrawText(context, badge, new Point(12, height - 22), 10, new SolidColorBrush(Color.Parse(sourceColor)));
    }

    private void DrawGrid(DrawingContext context, Camera camera, Vector3 center, float radius, double width, double height)
    {
        var groundY = center.Y - radius * 0.55f;
        var extent = radius * 2.4f;
        if (extent < 1f) extent = 5f;
        var step = extent / 5f;
        for (var i = -5; i <= 5; i++)
        {
            var offset = i * step;
            DrawLine(context, new Vector3(center.X + offset, groundY, center.Z - extent), new Vector3(center.X + offset, groundY, center.Z + extent), camera, width, height, GridPen);
            DrawLine(context, new Vector3(center.X - extent, groundY, center.Z + offset), new Vector3(center.X + extent, groundY, center.Z + offset), camera, width, height, GridPen);
        }
    }

    private void DrawAxes(DrawingContext context, Camera camera, Vector3 center, float radius, double width, double height)
    {
        var length = MathF.Max(0.5f, radius * 0.25f);
        var origin = center;
        DrawLine(context, origin, origin + new Vector3(length, 0, 0), camera, width, height, AxisXPen);
        DrawLine(context, origin, origin + new Vector3(0, length, 0), camera, width, height, AxisYPen);
        DrawLine(context, origin, origin + new Vector3(0, 0, length), camera, width, height, AxisZPen);
    }

    private void DrawMesh(DrawingContext context, WorkshopScene scene, EditableMesh mesh, Camera camera, double width, double height)
    {
        var vertices = mesh.Vertices;
        var projected = new Point[vertices.Count];
        var depth = new float[vertices.Count];
        var visible = new bool[vertices.Count];
        for (var i = 0; i < vertices.Count; i++)
        {
            var v = vertices[i];
            if (TryProject(new Vector3(v.X, v.Y, v.Z), camera, width, height, out var point, out var z))
            {
                projected[i] = point; depth[i] = z; visible[i] = true;
            }
        }

        var baseColor = ParseColor(GameMeshWorkshopLoader.ColorFor(scene, "Main"), Color.Parse("#6FA8C9"));
        var light = Normalize(new Vector3(0.35f, 0.82f, 0.45f));
        var draw = new List<TriDraw>(mesh.TriangleCount);
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var ia = mesh.Indices[i]; var ib = mesh.Indices[i + 1]; var ic = mesh.Indices[i + 2];
            if (ia < 0 || ib < 0 || ic < 0 || ia >= vertices.Count || ib >= vertices.Count || ic >= vertices.Count) continue;
            if (!visible[ia] || !visible[ib] || !visible[ic]) continue;
            draw.Add(new TriDraw { A = ia, B = ib, C = ic, Depth = (depth[ia] + depth[ib] + depth[ic]) / 3f });
        }
        // Painter's algorithm: far triangles first.
        draw.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        var normalCache = new Vector3[vertices.Count];
        for (var i = 0; i < normalCache.Length; i++)
        {
            var v = vertices[i];
            normalCache[i] = new Vector3(v.Nx, v.Ny, v.Nz);
        }
        // While dragging, draw a lighter subset so the preview stays responsive on big meshes.
        var step = _dragMode != 0 && draw.Count > 1800 ? (draw.Count + 1799) / 1800 : 1;
        for (var drawIndex = 0; drawIndex < draw.Count; drawIndex += step)
        {
            var tri = draw[drawIndex];
            var va = vertices[tri.A]; var vb = vertices[tri.B]; var vc = vertices[tri.C];
            var pa = new Vector3(va.X, va.Y, va.Z); var pb = new Vector3(vb.X, vb.Y, vb.Z); var pc = new Vector3(vc.X, vc.Y, vc.Z);
            var face = Cross(pb - pa, pc - pa);
            var normal = Length(face) > 1e-8f ? Normalize(face) : Normalize(normalCache[tri.A] + normalCache[tri.B] + normalCache[tri.C]);
            var intensity = 0.38f + 0.62f * MathF.Abs(Dot(normal, light));
            if (intensity > 1.15f) intensity = 1.15f;
            var brush = GetShadedBrush(baseColor, intensity);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(projected[tri.A], true);
                g.LineTo(projected[tri.B]);
                g.LineTo(projected[tri.C]);
                g.EndFigure(true);
            }
            context.DrawGeometry(brush, null, geometry);
        }
    }

    private void DrawParts(DrawingContext context, WorkshopScene scene, Camera camera, Vector3 center, double width, double height)
    {
        if (scene.Parts.Count == 0) return;
        var labels = 0;
        foreach (var part in scene.Parts)
        {
            if (!part.Visible) continue;
            var world = center + new Vector3(part.X, part.Y, part.Z);
            if (!TryProject(world, camera, width, height, out var point, out _)) continue;
            if (point.X < 8 || point.X > width - 8 || point.Y < 26 || point.Y > height - 30) continue;
            var color = ParseColor(GameMeshWorkshopLoader.ColorFor(scene, part.MaterialSlot), Color.Parse("#D9A441"));
            var brush = new SolidColorBrush(color);
            context.DrawRectangle(brush, MarkerPen, new Rect(point.X - 3.5, point.Y - 3.5, 7, 7));
            if (labels < 8 && point.X < width - 140 && point.Y > 30)
            {
                DrawLabel(context, part.Label, new Point(point.X + 7, point.Y - 8), 10, brush, width, height);
                labels++;
            }
        }
    }

    private void DrawHardpoints(DrawingContext context, WorkshopScene scene, Camera camera, Vector3 center, double width, double height)
    {
        for (var i = 0; i < scene.Hardpoints.Count; i++)
        {
            var hp = scene.Hardpoints[i];
            var world = center + new Vector3(hp.X, hp.Y, hp.Z);
            if (!TryProject(world, camera, width, height, out var point, out _)) continue;
            if (point.X < 8 || point.X > width - 8 || point.Y < 26 || point.Y > height - 30) continue;
            var selected = i == _selectedHardpoint;
            var brush = new SolidColorBrush(Color.Parse(selected ? "#FFFFFF" : "#FF9D4D"));
            var pen = selected ? new Pen(brush, 2) : MarkerPen;
            context.DrawEllipse(brush, pen, point, selected ? 5.5 : 4, selected ? 5.5 : 4);
            if (i < 10 && point.X < width - 140 && point.Y > 30)
            {
                var label = string.IsNullOrWhiteSpace(hp.Name) ? "HP " + i : hp.Name;
                DrawLabel(context, label, new Point(point.X + 8, point.Y - 7), 10, brush, width, height);
            }
        }
    }

    private int HitTestHardpoint(Point point)
    {
        if (_scene == null || _scene.Hardpoints.Count == 0) return -1;
        var width = Bounds.Width; var height = Bounds.Height;
        if (width < 20 || height < 20) return -1;
        var camera = ComputeCamera(out _, out var center);
        var best = -1; var bestDistance = 12f;
        for (var i = 0; i < _scene.Hardpoints.Count; i++)
        {
            var hp = _scene.Hardpoints[i];
            var world = center + new Vector3(hp.X, hp.Y, hp.Z);
            if (!TryProject(world, camera, width, height, out var projected, out _)) continue;
            var dx = (float)(projected.X - point.X); var dy = (float)(projected.Y - point.Y);
            var distance = MathF.Sqrt(dx * dx + dy * dy);
            if (distance < bestDistance) { bestDistance = distance; best = i; }
        }
        return best;
    }

    private void DrawLine(DrawingContext context, Vector3 a, Vector3 b, Camera camera, double width, double height, IPen pen)
    {
        if (!TryProject(a, camera, width, height, out var pa, out _)) return;
        if (!TryProject(b, camera, width, height, out var pb, out _)) return;
        context.DrawLine(pen, pa, pb);
    }

    private void DrawCenteredText(DrawingContext context, string text, double width, double y, double size, IBrush brush)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);
        context.DrawText(formatted, new Point(Math.Max(8, (width - formatted.Width) * 0.5), y));
    }

    private static void DrawText(DrawingContext context, string text, Point point, double size, IBrush brush)
    {
        if (string.IsNullOrEmpty(text)) return;
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, size, brush);
        context.DrawText(formatted, point);
    }

    private static readonly IBrush LabelBackBrush = new SolidColorBrush(Color.FromArgb(170, 8, 14, 22));

    private static void DrawLabel(DrawingContext context, string text, Point point, double size, IBrush brush, double width, double height)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, size, brush);
        var x = Math.Min(point.X, Math.Max(4, width - formatted.Width - 6));
        var y = Math.Clamp(point.Y, 24, height - 28);
        context.FillRectangle(LabelBackBrush, new Rect(x - 2, y - 1, formatted.Width + 4, formatted.Height + 1));
        context.DrawText(formatted, new Point(x, y));
    }

    private IBrush GetShadedBrush(Color baseColor, float intensity)
    {
        var level = Math.Clamp((int)MathF.Round(intensity * 20f), 0, 24);
        var key = unchecked((int)(((uint)level << 24) | ((uint)baseColor.R << 16) | ((uint)baseColor.G << 8) | baseColor.B));
        if (_brushCache.TryGetValue(key, out var cached)) return cached;
        byte Scale(byte channel) => (byte)Math.Clamp(channel * (0.35f + level * 0.035f), 0, 255);
        var brush = new SolidColorBrush(Color.FromRgb(Scale(baseColor.R), Scale(baseColor.G), Scale(baseColor.B)));
        if (_brushCache.Count > 4096) _brushCache.Clear();
        _brushCache[key] = brush;
        return brush;
    }

    private Camera ComputeCamera(out float radius) => ComputeCamera(out radius, out _);

    private Camera ComputeCamera(out float radius, out Vector3 center)
    {
        var mesh = _scene?.Mesh;
        if (mesh != null && !mesh.IsEmpty)
        {
            var b = mesh.Bounds();
            center = new Vector3((b.MinX + b.MaxX) * 0.5f, (b.MinY + b.MaxY) * 0.5f, (b.MinZ + b.MaxZ) * 0.5f);
            radius = 0.5f * MathF.Sqrt((b.MaxX - b.MinX) * (b.MaxX - b.MinX) + (b.MaxY - b.MinY) * (b.MaxY - b.MinY) + (b.MaxZ - b.MinZ) * (b.MaxZ - b.MinZ));
            if (radius < 0.5f) radius = 0.5f;
        }
        else
        {
            center = new Vector3(0, 1, 0);
            radius = 5f;
        }
        var target = center + _pan;
        var distance = radius * 2.6f * _zoom;
        var offsetDir = new Vector3(MathF.Cos(_pitch) * MathF.Sin(_yaw), MathF.Sin(_pitch), MathF.Cos(_pitch) * MathF.Cos(_yaw));
        var eye = target + offsetDir * distance;
        var forward = Normalize(target - eye);
        var right = Cross(forward, new Vector3(0, 1, 0));
        if (Length(right) < 1e-5f) right = new Vector3(1, 0, 0);
        right = Normalize(right);
        var up = Normalize(Cross(right, forward));
        return new Camera { Eye = eye, Target = target, Forward = forward, Right = right, Up = up, Distance = distance, Radius = radius };
    }

    private static bool TryProject(Vector3 world, Camera camera, double width, double height, out Point point, out float z)
    {
        var relative = world - camera.Eye;
        z = Dot(relative, camera.Forward);
        var near = MathF.Max(0.05f, camera.Radius * 0.01f);
        if (z <= near) { point = default; return false; }
        var x = Dot(relative, camera.Right);
        var y = Dot(relative, camera.Up);
        var focal = (float)(height * 0.5) / MathF.Tan(Fov * 0.5f);
        point = new Point(width * 0.5 + x * focal / z, height * 0.5 - y * focal / z);
        return true;
    }

    private static Color ParseColor(string? text, Color fallback)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            var raw = text!.Trim();
            if (raw.Length == 7 || raw.Length == 9)
            {
                if (Color.TryParse(raw, out var color)) return color;
            }
        }
        return fallback;
    }

    private struct Camera
    {
        public Vector3 Eye, Target, Forward, Right, Up;
        public float Distance, Radius;
    }

    private struct TriDraw
    {
        public int A, B, C;
        public float Depth;
    }

    private readonly struct Vector3
    {
        public readonly float X, Y, Z;
        public Vector3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vector3 operator *(Vector3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
    }

    private static Vector3 Cross(Vector3 a, Vector3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    private static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static float Length(Vector3 a) => MathF.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
    private static Vector3 Normalize(Vector3 a) { var l = Length(a); return l < 1e-9f ? new Vector3(0, 1, 0) : a * (1f / l); }
}
