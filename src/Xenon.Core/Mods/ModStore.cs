using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xenon.Core.Packages;

namespace Xenon.Core.Mods;

public sealed class XenModFileInfo
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool Enabled { get; set; }
    public bool Valid { get; set; }
    public long SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public string? Error { get; set; }
    public List<XenValidationIssue> Issues { get; set; } = new();
    public int EntryCount { get; set; }
}

public sealed class XenModToggleResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? FilePath { get; set; }
    public bool Enabled { get; set; }
}

/// <summary>Lists, validates, enables and disables .xen files in a game's mods folder.</summary>
public sealed class ModStore
{
    public const string ModsFolderName = "mods";
    public string GameDirectory { get; }
    public string ModsDirectory => Path.Combine(GameDirectory, ModsFolderName);
    public string? ActualGameVersion { get; set; }

    public ModStore(string gameDirectory, string? actualGameVersion = null)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) throw new ArgumentException("A game directory is required.", nameof(gameDirectory));
        GameDirectory = Path.GetFullPath(gameDirectory);
        ActualGameVersion = actualGameVersion;
    }

    public string EnsureModsDirectory()
    {
        Directory.CreateDirectory(ModsDirectory);
        return ModsDirectory;
    }

    public static bool IsModFileName(string fileName) =>
        fileName.EndsWith(XenSchema.PackageExtension, StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(XenSchema.DisabledExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsDisabledFileName(string fileName) =>
        fileName.EndsWith(XenSchema.DisabledExtension, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<XenModFileInfo> List()
    {
        var result = new List<XenModFileInfo>();
        if (!Directory.Exists(ModsDirectory)) return result;

        foreach (var path in Directory.EnumerateFiles(ModsDirectory).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(path);
            if (!IsModFileName(fileName)) continue;
            result.Add(Inspect(path));
        }
        return result.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public XenModFileInfo Inspect(string path)
    {
        var fileName = Path.GetFileName(path);
        var info = new XenModFileInfo
        {
            FilePath = Path.GetFullPath(path),
            FileName = fileName,
            Enabled = !IsDisabledFileName(fileName)
        };
        try { info.SizeBytes = new FileInfo(path).Length; } catch { /* keep zero */ }

        try
        {
            var package = XenPackageReader.Read(path, loadAssets: false);
            ApplyManifest(info, package.Manifest);
            info.Sha256 = package.FileSha256;
            info.EntryCount = package.Entries.Count;
            var validation = XenValidator.Validate(package, ActualGameVersion, checkAssetHashes: false);
            info.Issues = validation.Issues;
            info.Valid = validation.IsValid;
            if (!validation.IsValid) info.Error = validation.Errors.First().Message;
        }
        catch (Exception ex)
        {
            info.Valid = false;
            info.Error = ex.Message;
            info.Name = string.IsNullOrEmpty(info.Name) ? Path.GetFileNameWithoutExtension(fileName.Replace(".disabled", string.Empty)) : info.Name;
        }

        if (!info.Enabled && info.Valid) info.Error = "Disabled.";
        return info;
    }

    private static void ApplyManifest(XenModFileInfo info, XenManifest manifest)
    {
        info.Id = manifest.Id ?? string.Empty;
        info.Name = manifest.Name ?? string.Empty;
        info.Version = manifest.Version ?? string.Empty;
        info.Author = manifest.Author ?? string.Empty;
        info.GameVersion = manifest.GameVersion ?? string.Empty;
        info.Description = manifest.Description;
    }

    public XenModToggleResult SetEnabled(string idOrFileName, bool enabled)
    {
        if (!Directory.Exists(ModsDirectory))
            return new XenModToggleResult { Success = false, Message = "The mods folder does not exist yet.", Enabled = enabled };

        var files = List();
        var matches = files.Where(f =>
            string.Equals(f.FileName, idOrFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(f.Id, idOrFileName, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matches.Count == 0)
            return new XenModToggleResult { Success = false, Message = $"No installed mod matches '{idOrFileName}'.", Enabled = enabled };
        if (matches.Count > 1 && matches.Any(m => string.Equals(m.Id, idOrFileName, StringComparison.OrdinalIgnoreCase)))
            return new XenModToggleResult { Success = false, Message = $"More than one mod file has id '{idOrFileName}'. Use the file name instead.", Enabled = enabled };

        return SetFileNameEnabled(matches[0], enabled);
    }

    public XenModToggleResult SetFileNameEnabled(XenModFileInfo mod, bool enabled)
    {
        if (mod.Enabled == enabled)
            return new XenModToggleResult { Success = true, Message = $"'{mod.Name}' is already {(enabled ? "enabled" : "disabled")}.", FilePath = mod.FilePath, Enabled = enabled };

        var target = enabled
            ? mod.FilePath.Substring(0, mod.FilePath.Length - ".disabled".Length)
            : mod.FilePath + ".disabled";

        if (!enabled && !mod.FilePath.EndsWith(XenSchema.PackageExtension, StringComparison.OrdinalIgnoreCase))
            return new XenModToggleResult { Success = false, Message = $"'{mod.FileName}' is not an enabled .xen file.", Enabled = false };
        if (File.Exists(target))
            return new XenModToggleResult { Success = false, Message = $"Cannot rename to '{Path.GetFileName(target)}': that file already exists.", Enabled = mod.Enabled };

        try
        {
            File.Move(mod.FilePath, target);
            return new XenModToggleResult
            {
                Success = true,
                Message = $"'{mod.Name}' is now {(enabled ? "enabled" : "disabled")}. Restart the game to apply.",
                FilePath = target,
                Enabled = enabled
            };
        }
        catch (Exception ex)
        {
            return new XenModToggleResult { Success = false, Message = $"Could not change '{mod.FileName}': {ex.Message}", Enabled = mod.Enabled };
        }
    }

    /// <summary>Reads every file for the loader. Disabled files are included so the menu can show them.</summary>
    public IReadOnlyList<XenModCandidate> BuildCandidates()
    {
        var candidates = new List<XenModCandidate>();
        foreach (var info in List())
        {
            var candidate = new XenModCandidate
            {
                FileName = info.FileName,
                FilePath = info.FilePath,
                Enabled = info.Enabled,
                Sha256 = info.Sha256
            };
            if (!info.Enabled)
            {
                candidate.ManifestId = info.Id;
                candidate.Name = info.Name;
                candidate.Version = info.Version;
                candidate.Error = null;
                candidate.Disabled = true;
                candidates.Add(candidate);
                continue;
            }
            try
            {
                candidate.Package = XenPackageReader.Read(info.FilePath, loadAssets: false);
                candidate.Sha256 ??= candidate.Package.FileSha256;
                candidate.ManifestId = candidate.Package.Manifest.Id;
                candidate.Name = candidate.Package.Manifest.Name;
                candidate.Version = candidate.Package.Manifest.Version;
            }
            catch (Exception ex)
            {
                candidate.Error = ex.Message;
                candidate.ManifestId = info.Id;
                candidate.Name = info.Name;
            }
            candidates.Add(candidate);
        }
        return candidates;
    }
}

public sealed class XenModCandidate
{
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool Disabled { get; set; }
    public string? Sha256 { get; set; }
    public string? ManifestId { get; set; }
    public string? Name { get; set; }
    public string? Version { get; set; }
    public XenPackage? Package { get; set; }
    public string? Error { get; set; }
}
