using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Xenon.Core.Scanning;

namespace Xenon.GameScanner;

public sealed class GameMeshVertex
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Nx { get; set; }
    public float Ny { get; set; }
    public float Nz { get; set; }
    public float U { get; set; }
    public float V { get; set; }
}

public sealed class GameMeshResult
{
    public bool Success { get; set; }
    public string Error { get; set; } = string.Empty;
    public string MeshName { get; set; } = string.Empty;
    public string PrefabName { get; set; } = string.Empty;
    public long MeshPathId { get; set; }
    public long PrefabPathId { get; set; }
    public string RendererName { get; set; } = string.Empty;
    public List<string> MaterialNames { get; set; } = new();
    public List<GameMeshVertex> Vertices { get; set; } = new();
    public List<int> Indices { get; set; } = new();
    public int VertexCount => Vertices.Count;
    public int TriangleCount => Indices.Count / 3;
    public string SourceNote { get; set; } = string.Empty;
}

/// <summary>
/// Read-only reader for Unity Mesh assets referenced by a prefab. It follows the prefab's MeshFilter or
/// SkinnedMeshRenderer to the Mesh asset, reads vertex channels and index buffer, and streams vertex data
/// from the companion .resS file when m_StreamData is used. It never writes to the game folder.
/// Every failure is returned as a message; nothing throws out of Extract.
/// </summary>
public static class GameMeshExtractor
{
    private const int GameObjectTypeId = 1;
    private const int TransformTypeId = 4;
    private const int MeshRendererTypeId = 23;
    private const int MeshFilterTypeId = 33;
    private const int SkinnedMeshRendererTypeId = 137;

    public static GameMeshResult Extract(GameInstall install, IEnumerable<long> prefabPathIds)
    {
        var result = new GameMeshResult();
        try
        {
            if (install == null || !install.IsValid) { result.Error = "The game install is not valid."; return result; }
            var ids = (prefabPathIds ?? Enumerable.Empty<long>()).Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) { result.Error = "No prefab id was given for this entry."; return result; }
            var resourcesPath = Path.Combine(install.DataDirectory, "resources.assets");
            if (!File.Exists(resourcesPath)) { result.Error = "resources.assets was not found."; return result; }

            var manager = new AssetsManager();
            try
            {
                using (var packageStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("classdata.tpk"))
                {
                    if (packageStream == null) { result.Error = "Embedded classdata.tpk is missing."; return result; }
                    manager.LoadClassPackage(packageStream);
                }
                manager.UseMonoTemplateFieldCache = true;
                manager.MonoTempGenerator = new MonoCecilTempGenerator(install.ManagedDirectory);
                var resources = manager.LoadAssetsFile(resourcesPath, true);
                manager.LoadClassDatabaseFromPackage(resources.file.Metadata.UnityVersion);

                var candidates = new List<MeshCandidate>();
                foreach (var prefabId in ids)
                    TraverseGameObject(manager, resources, prefabId, 0, new HashSet<long>(), candidates, result.Error);
                if (candidates.Count == 0)
                {
                    if (result.Error.Length == 0)
                        result.Error = "No MeshFilter or SkinnedMeshRenderer with an assigned mesh was found under the entry's prefab(s).";
                    return result;
                }

                // Prefer an exterior body mesh (fuselage/hull/body/wing) over interior, cockpit or collision meshes,
                // then the mesh with the most vertices. The workshop shows one representative mesh per entry.
                MeshCandidate? best = null;
                var bestScore = int.MinValue;
                foreach (var candidate in candidates)
                {
                    var meshField = GetBaseField(manager, resources, candidate.MeshPathId);
                    var count = meshField == null ? 0 : (int)Unsigned(Field(meshField, "m_VertexData") == null ? null : Field(Field(meshField, "m_VertexData")!, "m_VertexCount"));
                    if (count <= 0) continue;
                    var meshName = meshField == null ? string.Empty : Str(meshField, "m_Name") ?? string.Empty;
                    var score = count + MeshPreferenceScore(meshName);
                    if (score > bestScore) { bestScore = score; best = candidate; }
                }
                if (best == null) { result.Error = "No readable Mesh asset was found."; return result; }

                ReadMesh(manager, resources, install.DataDirectory, best, result);
                if (result.Success)
                {
                    result.SourceNote = $"Mesh '{result.MeshName}' (path id {result.MeshPathId}) from prefab '{result.PrefabName}' (path id {result.PrefabPathId}); {candidates.Count} renderer(s) found, best exterior-body match selected.";
                }
            }
            finally
            {
                try { manager.UnloadAllAssetsFiles(true); } catch { /* read-only cleanup */ }
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.GetType().Name + ": " + ex.Message;
        }
        return result;
    }

    private static int MeshPreferenceScore(string meshName)
    {
        var name = meshName.ToLowerInvariant();
        var score = 0;
        if (name.Contains("fuselage") || name.Contains("hull") || name.Contains("airframe") || name.Contains("body") || name.Contains("main")) score += 2_000_000;
        if (name.Contains("wing") || name.Contains("nose")) score += 1_000_000;
        if (name.Contains("cockpit") || name.Contains("_int") || name.Contains("interior") || name.Contains("colmesh") || name.Contains("collision") || name.Contains("collider")) score -= 5_000_000;
        return score;
    }

    private static void ReadMesh(AssetsManager manager, AssetsFileInstance resources, string dataDirectory, MeshCandidate candidate, GameMeshResult result)
    {
        var meshField = GetBaseField(manager, resources, candidate.MeshPathId);
        if (meshField == null) { result.Error = $"Mesh asset {candidate.MeshPathId} could not be read."; return; }
        result.MeshName = Str(meshField, "m_Name") ?? string.Empty;
        result.MeshPathId = candidate.MeshPathId;
        result.PrefabName = candidate.PrefabName;
        result.PrefabPathId = candidate.PrefabPathId;
        result.RendererName = candidate.RendererName;
        result.MaterialNames = new List<string>(candidate.MaterialNames);

        var compression = Int(meshField, "m_MeshCompression");
        if (compression != 0)
        {
            result.Error = $"Mesh '{result.MeshName}' uses mesh compression ({compression}); compressed meshes are not supported by the preview extractor.";
            return;
        }

        var vertexData = Field(meshField, "m_VertexData");
        if (vertexData == null) { result.Error = "Mesh has no m_VertexData."; return; }
        var vertexCount = (int)Unsigned(Field(vertexData, "m_VertexCount"));
        if (vertexCount <= 0) { result.Error = "Mesh has no vertices."; return; }

        var channelsField = Field(vertexData, "m_Channels");
        var channelElements = ArrayElements(channelsField).ToList();
        var channels = new ChannelInfo[Math.Min(channelElements.Count, 32)];
        for (var i = 0; i < channels.Length; i++)
        {
            var c = channelElements[i];
            channels[i] = new ChannelInfo
            {
                Stream = (int)Byte(Field(c, "stream")),
                Offset = (int)Byte(Field(c, "offset")),
                Format = (int)Byte(Field(c, "format")),
                Dimension = (int)Byte(Field(c, "dimension"))
            };
        }
        if (channels.Length == 0 || channels[0].Dimension < 3)
        {
            result.Error = "Mesh has no position channel (channel 0).";
            return;
        }

        var stride = 0;
        foreach (var ch in channels)
        {
            if (ch.Stream != 0 || ch.Dimension <= 0) continue;
            var end = ch.Offset + FormatSize(ch.Format) * ch.Dimension;
            if (end > stride) stride = end;
        }
        if (stride <= 0) { result.Error = "Mesh vertex stride could not be determined."; return; }

        var vertexBytes = ReadVertexData(meshField, vertexData, dataDirectory, vertexCount, stride, out var dataError);
        if (vertexBytes == null) { result.Error = dataError; return; }
        if ((long)vertexCount * stride > vertexBytes.Length)
        {
            result.Error = $"Vertex stream is too small: {vertexBytes.Length} bytes for {vertexCount} vertices at stride {stride}.";
            return;
        }

        var indexBytes = GetByteArray(Field(meshField, "m_IndexBuffer"));
        var indexFormat = Int(meshField, "m_IndexFormat");
        var indexSize = indexFormat == 1 ? 4 : 2;
        var indices = new List<int>();
        var subMeshes = ArrayElements(Field(meshField, "m_SubMeshes")).ToList();
        foreach (var sub in subMeshes)
        {
            var topology = Int(sub, "topology");
            if (topology != 0) continue; // only triangle lists are previewed
            var firstByte = (int)Unsigned(Field(sub, "firstByte"));
            var indexCount = (int)Unsigned(Field(sub, "indexCount"));
            var baseVertex = (int)Unsigned(Field(sub, "baseVertex"));
            if (firstByte < 0 || indexCount <= 0 || indexSize <= 0) continue;
            var usable = Math.Min(indexCount, (indexBytes.Length - firstByte) / indexSize);
            usable -= usable % 3;
            for (var i = 0; i + 2 < usable; i += 3)
            {
                var a = ReadIndex(indexBytes, firstByte + i * indexSize, indexFormat) + baseVertex;
                var b = ReadIndex(indexBytes, firstByte + (i + 1) * indexSize, indexFormat) + baseVertex;
                var c = ReadIndex(indexBytes, firstByte + (i + 2) * indexSize, indexFormat) + baseVertex;
                if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount) continue;
                indices.Add(a); indices.Add(b); indices.Add(c);
            }
        }
        if (indices.Count < 3) { result.Error = "Mesh has no triangle indices in its index buffer."; return; }

        var vertices = new List<GameMeshVertex>(vertexCount);
        var hasNormal = channels.Length > 1 && channels[1].Stream == 0 && channels[1].Dimension >= 3;
        var hasUv = channels.Length > 4 && channels[4].Stream == 0 && channels[4].Dimension >= 2;
        for (var v = 0; v < vertexCount; v++)
        {
            var baseOffset = v * stride;
            var vertex = new GameMeshVertex
            {
                X = ReadChannel(vertexBytes, baseOffset, channels[0], 0),
                Y = ReadChannel(vertexBytes, baseOffset, channels[0], 1),
                Z = ReadChannel(vertexBytes, baseOffset, channels[0], 2)
            };
            if (hasNormal)
            {
                vertex.Nx = ReadChannel(vertexBytes, baseOffset, channels[1], 0);
                vertex.Ny = ReadChannel(vertexBytes, baseOffset, channels[1], 1);
                vertex.Nz = ReadChannel(vertexBytes, baseOffset, channels[1], 2);
            }
            if (hasUv)
            {
                vertex.U = ReadChannel(vertexBytes, baseOffset, channels[4], 0);
                vertex.V = ReadChannel(vertexBytes, baseOffset, channels[4], 1);
            }
            vertices.Add(vertex);
        }

        result.Vertices = vertices;
        result.Indices = indices;
        result.Success = true;
    }

    private static byte[]? ReadVertexData(AssetTypeValueField meshField, AssetTypeValueField vertexData, string dataDirectory, int vertexCount, int stride, out string error)
    {
        error = string.Empty;
        var stream = Field(meshField, "m_StreamData");
        var streamSize = stream == null ? 0u : (uint)Unsigned(Field(stream, "size"));
        var streamOffset = stream == null ? 0ul : Unsigned64(Field(stream, "offset"));
        var streamPath = stream == null ? null : Str(stream, "path");
        try
        {
            if (streamSize > 0 && !string.IsNullOrWhiteSpace(streamPath))
            {
                var root = Path.GetFullPath(dataDirectory);
                var full = Path.GetFullPath(Path.Combine(root, streamPath!.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    error = "Mesh stream path points outside the game data folder.";
                    return null;
                }
                if (!File.Exists(full)) { error = "Mesh stream file was not found: " + streamPath; return null; }
                var needed = (long)vertexCount * stride;
                if (streamSize < needed) { error = $"Mesh stream size {streamSize} is smaller than {needed} bytes expected for {vertexCount} vertices."; return null; }
                using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (streamOffset + streamSize > (ulong)fs.Length) { error = "Mesh stream range is outside the data file."; return null; }
                var bytes = new byte[streamSize];
                fs.Position = (long)streamOffset;
                var read = 0;
                while (read < bytes.Length)
                {
                    var n = fs.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < bytes.Length) { error = "Mesh stream ended early."; return null; }
                return bytes;
            }

            var inline = GetByteArray(Field(vertexData, "m_DataSize"));
            if (inline.Length > 0) return inline;
            var dataSize = Field(vertexData, "m_DataSize");
            if (dataSize?.Value != null)
            {
                try
                {
                    var valueBytes = dataSize.Value.AsByteArray;
                    if (valueBytes != null && valueBytes.Length > 0) return valueBytes;
                }
                catch { /* fall through */ }
            }
            error = "Mesh has no inline vertex data and no stream data (m_StreamData is empty).";
            return null;
        }
        catch (Exception ex)
        {
            error = "Could not read mesh vertex data: " + ex.Message;
            return null;
        }
    }

    private static int ReadIndex(byte[] buffer, int offset, int indexFormat)
    {
        if (offset < 0 || offset + (indexFormat == 1 ? 4 : 2) > buffer.Length) return -1;
        return indexFormat == 1 ? (int)BitConverter.ToUInt32(buffer, offset) : BitConverter.ToUInt16(buffer, offset);
    }

    private static float ReadChannel(byte[] bytes, int vertexBase, ChannelInfo channel, int component)
    {
        if (component >= channel.Dimension) return 0f;
        var size = FormatSize(channel.Format);
        var offset = vertexBase + channel.Offset + component * size;
        if (offset < 0 || offset + size > bytes.Length) return 0f;
        switch (channel.Format)
        {
            case 0: return BitConverter.ToSingle(bytes, offset);
            case 1: return (float)BitConverter.ToHalf(bytes, offset);
            case 2: return bytes[offset] / 255f;
            case 3: return Math.Max(bytes[offset] / 127f, -1f);
            case 4: return BitConverter.ToUInt16(bytes, offset) / 65535f;
            case 5: return Math.Max(BitConverter.ToInt16(bytes, offset) / 32767f, -1f);
            case 6: return bytes[offset];
            case 7: return (sbyte)bytes[offset];
            case 8: return BitConverter.ToUInt16(bytes, offset);
            case 9: return BitConverter.ToInt16(bytes, offset);
            case 10: return BitConverter.ToUInt32(bytes, offset);
            case 11: return BitConverter.ToInt32(bytes, offset);
            default: return 0f;
        }
    }

    private static int FormatSize(int format) => format switch
    {
        0 => 4,
        1 => 2,
        2 => 1,
        3 => 1,
        4 => 2,
        5 => 2,
        6 => 1,
        7 => 1,
        8 => 2,
        9 => 2,
        10 => 4,
        11 => 4,
        _ => 4
    };

    // ------------------------------------------------------------------ prefab traversal

    private static void TraverseGameObject(AssetsManager am, AssetsFileInstance file, long goPathId, int depth, HashSet<long> seen, List<MeshCandidate> candidates, string errorCarrier)
    {
        if (depth > 8 || goPathId <= 0 || !seen.Add(goPathId)) return;
        var go = GetBaseField(am, file, goPathId);
        if (go == null) return;
        var goName = Str(go, "m_Name") ?? string.Empty;
        var componentList = Field(go, "m_Component");
        foreach (var element in ArrayElements(componentList))
        {
            var ptr = FindPptr(element);
            var componentId = ptr == null ? 0 : PptrPathId(ptr);
            if (componentId == 0) continue;
            var info = file.file.Metadata.GetAssetInfo(componentId);
            if (info == null) continue;
            var typeId = info.TypeId;
            if (typeId == MeshFilterTypeId || typeId == SkinnedMeshRendererTypeId)
            {
                var component = GetBaseField(am, file, componentId);
                if (component == null) continue;
                var meshPtr = Field(component, "m_Mesh");
                var meshId = meshPtr == null ? 0 : PptrPathId(meshPtr);
                if (meshId != 0)
                {
                    var candidate = new MeshCandidate
                    {
                        MeshPathId = meshId,
                        PrefabPathId = goPathId,
                        PrefabName = goName,
                        RendererName = goName,
                        RendererPathId = componentId
                    };
                    if (typeId == SkinnedMeshRendererTypeId || typeId == MeshRendererTypeId)
                        candidate.MaterialNames = ReadMaterials(am, file, component);
                    candidates.Add(candidate);
                }
            }
            else if (typeId == MeshRendererTypeId)
            {
                var component = GetBaseField(am, file, componentId);
                if (component != null)
                {
                    // Renderers without a mesh on the same object can still carry useful names; ignore for selection.
                    ReadMaterials(am, file, component);
                }
            }
            else if (typeId == TransformTypeId)
            {
                var transform = GetBaseField(am, file, componentId);
                if (transform == null) continue;
                var tris = Field(transform, "m_Children");
                foreach (var childPtr in ArrayElements(tris))
                {
                    var childTransformId = PptrPathId(childPtr);
                    if (childTransformId == 0) continue;
                    var childTransform = GetBaseField(am, file, childTransformId);
                    var childGoPtr = childTransform == null ? null : Field(childTransform, "m_GameObject");
                    var childGo = childGoPtr == null ? 0 : PptrPathId(childGoPtr);
                    if (childGo != 0) TraverseGameObject(am, file, childGo, depth + 1, seen, candidates, errorCarrier);
                }
            }
        }
    }

    private static List<string> ReadMaterials(AssetsManager am, AssetsFileInstance file, AssetTypeValueField renderer)
    {
        var names = new List<string>();
        foreach (var ptr in ArrayElements(Field(renderer, "m_Materials")))
        {
            var materialId = PptrPathId(ptr);
            if (materialId == 0) continue;
            var material = GetBaseField(am, file, materialId);
            var name = material == null ? null : Str(material, "m_Name");
            if (!string.IsNullOrWhiteSpace(name)) names.Add(name!);
        }
        return names;
    }

    private static AssetTypeValueField? FindPptr(AssetTypeValueField field)
    {
        if (field == null || field.IsDummy) return null;
        if (IsPptr(field)) return field;
        if (field.Children != null)
        {
            foreach (var child in field.Children)
            {
                var found = FindPptr(child);
                if (found != null) return found;
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ AssetsTools helpers

    private static AssetTypeValueField? GetBaseField(AssetsManager am, AssetsFileInstance file, long pathId)
    {
        try
        {
            var info = file.file.Metadata.GetAssetInfo(pathId);
            if (info == null) return null;
            return am.GetBaseField(file, info);
        }
        catch { return null; }
    }

    private static IEnumerable<AssetTypeValueField> ArrayElements(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy || field.Children == null) yield break;
        var arrayChild = field.Children.FirstOrDefault(c => c.FieldName == "Array");
        if (arrayChild != null)
        {
            if (arrayChild.Children == null) yield break;
            foreach (var item in arrayChild.Children) yield return item;
            yield break;
        }
        if ((field.TemplateField != null && field.TemplateField.IsArray) || string.Equals(field.TypeName, "Array", StringComparison.Ordinal))
        {
            foreach (var item in field.Children) yield return item;
            yield break;
        }
        foreach (var child in field.Children)
        {
            if (child == null) continue;
            if (string.Equals(child.FieldName, "Array", StringComparison.Ordinal) && child.Children != null)
                foreach (var item in child.Children) yield return item;
        }
    }

    private static byte[] GetByteArray(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return Array.Empty<byte>();
        try
        {
            var arrayChild = field.Children?.FirstOrDefault(c => c.FieldName == "Array") ?? field;
            var bytes = arrayChild.AsByteArray;
            if (bytes != null) return bytes;
        }
        catch { /* fall through */ }
        try
        {
            var valueBytes = field.Value?.AsByteArray;
            if (valueBytes != null) return valueBytes;
        }
        catch { /* fall through */ }
        return Array.Empty<byte>();
    }

    private static AssetTypeValueField? Field(AssetTypeValueField? field, string name)
    {
        if (field == null || field.IsDummy || field.Children == null) return null;
        try
        {
            foreach (var child in field.Children)
                if (string.Equals(child.FieldName, name, StringComparison.Ordinal)) return child;
        }
        catch { /* ignore */ }
        return null;
    }

    private static string? Str(AssetTypeValueField? field, string name) => Str(Field(field, name));

    private static string? Str(AssetTypeValueField? field)
    {
        try { return field?.Value != null && field.Value.ValueType == AssetValueType.String ? field.AsString : null; }
        catch { return null; }
    }

    private static int Int(AssetTypeValueField? field, string name)
    {
        var f = Field(field, name);
        if (f == null) return 0;
        try { return f.AsInt; } catch { return 0; }
    }

    private static uint Unsigned(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return 0;
        try
        {
            return field.Value == null ? 0u : field.Value.ValueType switch
            {
                AssetValueType.UInt32 => field.AsUInt,
                AssetValueType.Int32 => (uint)Math.Max(0, field.AsInt),
                AssetValueType.UInt64 => (uint)Math.Min(uint.MaxValue, field.AsULong),
                AssetValueType.Int64 => (uint)Math.Max(0, field.AsLong),
                AssetValueType.UInt16 => field.AsUShort,
                AssetValueType.Int16 => (uint)Math.Max(0, (int)field.AsShort),
                AssetValueType.UInt8 => field.AsByte,
                AssetValueType.Int8 => (uint)Math.Max(0, (int)field.AsSByte),
                _ => 0u
            };
        }
        catch { return 0; }
    }

    private static ulong Unsigned64(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return 0;
        try
        {
            return field.Value == null ? 0ul : field.Value.ValueType switch
            {
                AssetValueType.UInt64 => field.AsULong,
                AssetValueType.Int64 => (ulong)Math.Max(0, field.AsLong),
                AssetValueType.UInt32 => field.AsUInt,
                AssetValueType.Int32 => (ulong)Math.Max(0, field.AsInt),
                _ => 0ul
            };
        }
        catch { return 0; }
    }

    private static int Byte(AssetTypeValueField? field)
    {
        if (field == null) return 0;
        try { return field.AsByte; } catch { try { return field.AsInt; } catch { return 0; } }
    }

    private static bool IsPptr(AssetTypeValueField? field)
    {
        if (field == null || field.IsDummy) return false;
        var type = field.TypeName ?? string.Empty;
        if (!type.StartsWith("PPtr", StringComparison.OrdinalIgnoreCase)) return false;
        return Field(field, "m_PathID") != null || Field(field, "m_FileID") != null;
    }

    private static long PptrPathId(AssetTypeValueField? pptr)
    {
        if (!IsPptr(pptr)) return 0;
        try { return Field(pptr, "m_PathID")?.AsLong ?? 0; } catch { return 0; }
    }

    private sealed class MeshCandidate
    {
        public long MeshPathId { get; set; }
        public long PrefabPathId { get; set; }
        public long RendererPathId { get; set; }
        public string PrefabName { get; set; } = string.Empty;
        public string RendererName { get; set; } = string.Empty;
        public List<string> MaterialNames { get; set; } = new();
    }

    private struct ChannelInfo
    {
        public int Stream;
        public int Offset;
        public int Format;
        public int Dimension;
    }
}
