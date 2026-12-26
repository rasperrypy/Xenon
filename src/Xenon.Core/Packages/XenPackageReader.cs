using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Xenon.Core.Packages;

/// <summary>Reads a .xen zip without extracting it. Asset bytes are loaded only when asked.</summary>
public static class XenPackageReader
{
    public static XenPackage Read(string path, bool loadAssets = false)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new XenPackageException("No package path was given.");
        if (!File.Exists(path)) throw new XenPackageException($"Package not found: {path}");

        var package = new XenPackage { SourcePath = Path.GetFullPath(path) };
        try
        {
            package.FileSha256 = XenHashing.Sha256File(path);
            using var stream = File.OpenRead(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

            var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                var name = NormalizeZipPath(entry.FullName);
                if (files.ContainsKey(name)) throw new XenPackageException($"The package has two files named '{name}'.");
                files[name] = entry;
            }

            if (!files.TryGetValue(XenSchema.ManifestPath, out var manifestEntry))
                throw new XenPackageException("The package has no manifest.json.");

            package.Manifest = ParseJson<XenManifest>(manifestEntry, XenSchema.ManifestPath) ?? new XenManifest();
            package.Manifest.Dependencies ??= new List<XenDependency>();

            foreach (var pair in files.Where(p => p.Key.StartsWith(XenSchema.ContentFolder, StringComparison.OrdinalIgnoreCase) &&
                                                   p.Key.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                                      .OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var entry = ParseJson<XenContentEntry>(pair.Value, pair.Key);
                if (entry == null) continue;
                entry.Values ??= new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
                entry.Integration ??= new XenIntegration();
                entry.Integration.Hardpoints ??= new List<XenHardpointTarget>();
                entry.Assets ??= new List<XenAssetRef>();
                package.Entries.Add(entry);
            }

            if (files.TryGetValue(XenSchema.MenuPath, out var menuEntry))
            {
                package.Menu = ParseJson<XenMenuDocument>(menuEntry, XenSchema.MenuPath) ?? new XenMenuDocument();
                package.Menu.Items ??= new List<XenMenuItem>();
            }
            else
            {
                package.Menu = new XenMenuDocument { Title = package.Manifest.Name };
            }

            foreach (var pair in files.Where(p => p.Key.StartsWith(XenSchema.AssetsFolder, StringComparison.OrdinalIgnoreCase))
                                      .OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                package.AssetPaths.Add(pair.Key);
                if (loadAssets)
                {
                    using var entryStream = pair.Value.Open();
                    using var memory = new MemoryStream();
                    entryStream.CopyTo(memory);
                    package.Assets[pair.Key] = memory.ToArray();
                }
            }
        }
        catch (XenPackageException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new XenPackageException("This is not a valid .xen zip package.", ex);
        }
        catch (JsonException ex)
        {
            throw new XenPackageException("A JSON file inside the package is not valid: " + ex.Message, ex);
        }

        return package;
    }

    public static XenValidationResult ValidateFile(string path, string? actualGameVersion = null, bool computeAssetHashes = true)
    {
        var package = Read(path, loadAssets: computeAssetHashes);
        return XenValidator.Validate(package, actualGameVersion, computeAssetHashes);
    }

    private static T? ParseJson<T>(ZipArchiveEntry entry, string displayPath) where T : class
    {
        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var json = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(json)) throw new XenPackageException($"{displayPath} is empty.");
            return JsonSerializer.Deserialize<T>(json, XenJson.Options);
        }
        catch (JsonException ex)
        {
            throw new XenPackageException($"{displayPath} is not valid JSON: {ex.Message}", ex);
        }
    }

    private static string NormalizeZipPath(string fullName)
    {
        var name = fullName.Replace('\\', '/');
        if (name.StartsWith("/", StringComparison.Ordinal) || name.Contains("../") || name == ".." || name.Contains(":/"))
            throw new XenPackageException($"Unsafe path inside package: '{fullName}'.");
        return name;
    }
}
