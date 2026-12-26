using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Xenon.Core.Packages;

/// <summary>Writes packages in a stable order and with fixed timestamps so equal content makes equal bytes.</summary>
public static class XenPackageWriter
{
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static XenValidationResult Write(XenPackage package, string path, bool validate = true, string? actualGameVersion = null)
    {
        if (package == null) throw new ArgumentNullException(nameof(package));
        if (string.IsNullOrWhiteSpace(path)) throw new XenPackageException("No output path was given.");

        var result = XenValidator.Validate(package, actualGameVersion, checkAssetHashes: true);
        if (validate && !result.IsValid)
            throw new XenPackageException("The package has validation errors:\n" + result.FormatErrors());

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory!);
        var temp = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            using (var stream = File.Create(temp))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                AddText(archive, XenSchema.ManifestPath, XenJson.Serialize(package.Manifest));

                foreach (var entry in package.Entries.OrderBy(e => e.Id, StringComparer.Ordinal))
                {
                    AddText(archive, XenSchema.ContentFolder + entry.Id + ".json", XenJson.Serialize(entry));
                }

                AddText(archive, XenSchema.MenuPath, XenJson.Serialize(package.Menu));

                var assetPaths = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var key in package.Assets.Keys) assetPaths.Add(key);
                foreach (var key in package.AssetPaths) assetPaths.Add(key);

                foreach (var assetPath in assetPaths)
                {
                    if (!XenIds.IsValidAssetPath(assetPath))
                        throw new XenPackageException($"Invalid asset path '{assetPath}'. Assets must live under assets/.");
                    if (!package.Assets.TryGetValue(assetPath, out var bytes))
                        throw new XenPackageException($"Asset '{assetPath}' has no bytes. Load the package with assets before writing it.");
                    var zipEntry = archive.CreateEntry(assetPath, CompressionLevel.Optimal);
                    zipEntry.LastWriteTime = FixedTimestamp;
                    using var output = zipEntry.Open();
                    output.Write(bytes, 0, bytes.Length);
                }
            }

            if (File.Exists(fullPath)) File.Delete(fullPath);
            File.Move(temp, fullPath);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* best effort */ }
            }
        }

        return result;
    }

    private static void AddText(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedTimestamp;
        using var output = entry.Open();
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        output.Write(bytes, 0, bytes.Length);
    }
}
