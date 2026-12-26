using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Core.Patching;

/// <summary>
/// Installs and removes BepInEx 5 plus the Xenon loader. Every pre-existing file that is replaced is copied to
/// XenonPatcher/backups/baseline/files before it changes, and a journal is saved after each write.
/// </summary>
public sealed class PatcherEngine
{
    public string GameDirectory { get; }
    public string PayloadDirectory { get; }
    public string? LocalBepInExZip { get; }
    public string StateDirectory { get; }
    public string BackupDirectory => Path.Combine(StateDirectory, "backups", "baseline");
    public string ManifestPath => Path.Combine(BackupDirectory, "manifest.json");
    public string LogDirectory => Path.Combine(StateDirectory, "logs");
    public string CacheDirectory => Path.Combine(StateDirectory, "cache");
    public string? LastLogPath { get; private set; }

    public PatcherEngine(string gameDirectory, string payloadDirectory, string? localBepInExZip = null, string? stateDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) throw new ArgumentException("A game directory is required.", nameof(gameDirectory));
        if (string.IsNullOrWhiteSpace(payloadDirectory)) throw new ArgumentException("A loader payload directory is required.", nameof(payloadDirectory));
        GameDirectory = Path.GetFullPath(gameDirectory);
        PayloadDirectory = Path.GetFullPath(payloadDirectory);
        LocalBepInExZip = string.IsNullOrWhiteSpace(localBepInExZip) ? null : Path.GetFullPath(localBepInExZip);
        StateDirectory = string.IsNullOrWhiteSpace(stateDirectory)
            ? Path.Combine(GameDirectory, PatcherConstants.StateFolderName)
            : Path.GetFullPath(stateDirectory!);
    }

    public PatcherManifest? ReadManifest()
    {
        if (!File.Exists(ManifestPath)) return null;
        try { return XenJson.Deserialize<PatcherManifest>(File.ReadAllText(ManifestPath)); }
        catch { return null; }
    }

    public PatcherStatus CheckStatus(out string detail)
    {
        var manifest = ReadManifest();
        if (manifest != null)
        {
            var missing = new List<string>();
            foreach (var required in new[] { "winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll", "BepInEx/plugins/" + PatcherConstants.PayloadFolderName + "/" + PatcherConstants.LoaderFileName, "BepInEx/plugins/" + PatcherConstants.PayloadFolderName + "/" + PatcherConstants.CoreFileName })
            {
                if (!File.Exists(Path.Combine(GameDirectory, required.Replace('/', Path.DirectorySeparatorChar)))) missing.Add(required);
            }
            if (!manifest.Complete)
            {
                detail = "An earlier patch did not finish. Use Clean unpatch, then patch again.";
                return PatcherStatus.NeedsCleanup;
            }
            if (missing.Count > 0)
            {
                detail = "The patch record exists, but these files are missing: " + string.Join(", ", missing) + ". Use Clean unpatch, then patch again.";
                return PatcherStatus.NeedsCleanup;
            }
            detail = $"XenonPatcher {manifest.LoaderVersion} with BepInEx {manifest.BepInExVersion} is installed for game {manifest.GameVersion}.";
            return PatcherStatus.Installed;
        }

        if (Directory.Exists(Path.Combine(GameDirectory, "BepInEx")) ||
            File.Exists(Path.Combine(GameDirectory, "winhttp.dll")) ||
            File.Exists(Path.Combine(GameDirectory, "doorstop_config.ini")))
        {
            detail = "This folder already has BepInEx or doorstop files that XenonPatcher did not install. XenonPatcher will not overwrite them. Remove them or use a clean game copy.";
            return PatcherStatus.ForeignBepInEx;
        }

        detail = "XenonPatcher is not installed on this copy.";
        return PatcherStatus.NotPatched;
    }

    public PatcherResult Patch(Action<string>? logSink = null)
    {
        var log = new PatcherLogger(LogDirectory, logSink);
        LastLogPath = log.LogPath;
        log.Line("XenonPatcher patch started.");
        log.Line("Game folder: " + GameDirectory);
        log.Line("State folder: " + StateDirectory);

        var result = new PatcherResult { Status = PatcherStatus.NotPatched, LogPath = log.LogPath };
        string? staging = null;
        try
        {
            log.Line("Step 1: verify the game install and version.");
            var install = GameDetector.Inspect(GameDirectory);
            log.Line("Detected: " + install.VersionLine);
            foreach (var warning in install.Warnings) log.Line("WARNING: " + warning);
            if (!install.IsValid)
            {
                foreach (var error in install.Errors) log.Line("ERROR: " + error);
                return Fail(result, "This is not a usable Nuclear Option install: " + string.Join(" ", install.Errors), log);
            }
            if (!install.IsSupportedVersion)
            {
                log.Line($"ERROR: Xenon supports Nuclear Option {XenSchema.SupportedGameSeries}.x with Unity {XenSchema.SupportedUnitySeries}. Found {install.GameVersion} / Unity {install.UnityVersion}.");
                result.Status = CheckStatus(out _);
                return Fail(result, $"Unsupported game version {install.GameVersion}. Xenon supports the {XenSchema.SupportedGameSeries}.x series. Nothing was changed.", log);
            }

            var status = CheckStatus(out var statusDetail);
            log.Line("Status: " + status + " - " + statusDetail);
            result.Status = status;
            if (status == PatcherStatus.Installed)
            {
                result.Success = true;
                result.Message = "XenonPatcher is already installed. Nothing was changed.";
                log.Line(result.Message);
                return result;
            }
            if (status == PatcherStatus.ForeignBepInEx)
                return Fail(result, statusDetail + " Nothing was changed.", log);
            if (status == PatcherStatus.NeedsCleanup)
                return Fail(result, statusDetail, log);

            log.Line("Step 2: check the loader payload.");
            ValidatePayload(log);

            log.Line("Step 3: get BepInEx " + PatcherConstants.BepInExVersion + ".");
            var archivePath = ResolveBepInExArchive(log, out var archiveSha);

            staging = Path.Combine(StateDirectory, "temp", "patch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            ExtractArchive(archivePath, staging, log);
            ValidateBepInExStaging(staging);

            log.Line("Step 4: back up and install files.");
            var manifest = new PatcherManifest
            {
                GameDirectory = GameDirectory,
                GameVersion = install.GameVersion,
                UnityVersion = install.UnityVersion,
                BepInExVersion = PatcherConstants.BepInExVersion,
                BepInExSha256 = archiveSha,
                LoaderVersion = PatcherConstants.LoaderVersion,
                InstalledUtc = DateTime.UtcNow,
                Complete = false
            };
            Directory.CreateDirectory(BackupDirectory);
            SaveManifest(manifest);

            try
            {
                foreach (var source in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                                             .OrderBy(p => RelativeFrom(staging, p), StringComparer.Ordinal))
                {
                    var rel = NormalizeRelative(RelativeFrom(staging, source));
                    var bytes = File.ReadAllBytes(source);
                    ApplyFile(rel, bytes, manifest, log, result);
                }

                foreach (var source in Directory.EnumerateFiles(PayloadDirectory, "*", SearchOption.AllDirectories)
                                             .OrderBy(p => RelativeFrom(PayloadDirectory, p), StringComparer.Ordinal))
                {
                    var rel = "BepInEx/plugins/" + PatcherConstants.PayloadFolderName + "/" + NormalizeRelative(RelativeFrom(PayloadDirectory, source));
                    var bytes = File.ReadAllBytes(source);
                    ApplyFile(rel, bytes, manifest, log, result);
                }

                manifest.Complete = true;
                SaveManifest(manifest);
            }
            catch (Exception ex)
            {
                log.Line("ERROR while applying files: " + ex.Message);
                log.Line("Automatic rollback starts.");
                var rollback = RestoreFromManifest(manifest, log, out var leftovers);
                if (rollback)
                {
                    DeleteManifestAndEmptyBackups();
                    log.Line("Rollback complete. The game folder matches its state before this patch.");
                    return Fail(result, "Patch failed and was rolled back: " + ex.Message, log);
                }
                SaveManifest(manifest);
                result.Leftovers = leftovers;
                result.Status = PatcherStatus.NeedsCleanup;
                return Fail(result, "Patch failed and automatic rollback was incomplete. Use Clean unpatch: " + ex.Message, log);
            }

            result.Status = PatcherStatus.Installed;
            result.Success = true;
            result.Message = $"Installed BepInEx {PatcherConstants.BepInExVersion} and Xenon loader {PatcherConstants.LoaderVersion}. Start the game to load .xen files from the mods folder.";
            log.Line($"Added {result.FilesAdded} files, replaced {result.FilesReplaced} existing files (all replaced files are backed up in {BackupDirectory}).");
            log.Line("Patch complete: " + result.Message);
            return result;
        }
        catch (Exception ex)
        {
            log.Line("ERROR: " + ex.Message);
            result.Success = false;
            result.Message = ex.Message;
            try { result.Status = CheckStatus(out _); } catch { /* keep */ }
            return result;
        }
        finally
        {
            if (staging != null)
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* temp */ }
            }
        }
    }

    public PatcherResult Unpatch(Action<string>? logSink = null)
    {
        var log = new PatcherLogger(LogDirectory, logSink);
        LastLogPath = log.LogPath;
        log.Line("XenonPatcher clean unpatch started.");
        log.Line("Game folder: " + GameDirectory);

        var result = new PatcherResult { LogPath = log.LogPath };
        var manifest = ReadManifest();
        if (manifest == null)
        {
            var status = CheckStatus(out var detail);
            log.Line(detail);
            result.Status = status;
            if (status == PatcherStatus.ForeignBepInEx)
                return Fail(result, "No XenonPatcher backup record exists here, so there is nothing XenonPatcher can safely remove. Existing BepInEx files were left unchanged.", log);
            result.Success = true;
            result.Message = "XenonPatcher is not installed on this copy. Nothing was changed.";
            log.Line(result.Message);
            return result;
        }

        var ok = RestoreFromManifest(manifest, log, out var leftovers, result);
        result.Leftovers = leftovers;
        if (!ok)
        {
            manifest.Complete = false;
            SaveManifest(manifest);
            result.Status = PatcherStatus.NeedsCleanup;
            result.Message = "Unpatch did not finish. Files that could not be restored are still listed in the backup record; check the log and run Clean unpatch again.";
            log.Line("ERROR: " + result.Message);
            foreach (var leftover in leftovers) log.Line("Left in place: " + leftover);
            return result;
        }

        DeleteManifestAndEmptyBackups();
        result.Success = true;
        result.Status = PatcherStatus.NotPatched;
        result.Message = $"Clean unpatch complete. Restored {result.FilesRestored} files and removed {result.FilesRemoved} XenonPatcher files.";
        if (leftovers.Count > 0)
            result.Message += " Some files that XenonPatcher did not create were left in place: " + string.Join(", ", leftovers) + ".";
        log.Line(result.Message);
        return result;
    }

    // ---------- internals ----------

    private static PatcherResult Fail(PatcherResult result, string message, PatcherLogger log)
    {
        result.Success = false;
        result.Message = message;
        log.Line("RESULT: " + message);
        return result;
    }

    private void ValidatePayload(PatcherLogger log)
    {
        if (!Directory.Exists(PayloadDirectory)) throw new InvalidOperationException("Loader payload folder not found: " + PayloadDirectory);
        foreach (var required in new[] { PatcherConstants.LoaderFileName, PatcherConstants.CoreFileName })
        {
            if (!File.Exists(Path.Combine(PayloadDirectory, required)))
                throw new InvalidOperationException($"Loader payload is missing {required}. Build src/Xenon.Loader and copy its output to the payload folder.");
        }
        foreach (var blocked in new[] { "winhttp.dll", "doorstop_config.ini", "changelog.txt" })
        {
            if (File.Exists(Path.Combine(PayloadDirectory, blocked)))
                throw new InvalidOperationException("Loader payload must contain only loader files, not " + blocked + ".");
        }
        log.Line("Payload ready: " + PayloadDirectory);
    }

    private string ResolveBepInExArchive(PatcherLogger log, out string sha)
    {
        if (LocalBepInExZip != null)
        {
            if (!File.Exists(LocalBepInExZip)) throw new FileNotFoundException("Local BepInEx zip not found: " + LocalBepInExZip);
            sha = XenHashing.Sha256File(LocalBepInExZip);
            if (string.Equals(sha, PatcherConstants.BepInExSha256, StringComparison.OrdinalIgnoreCase))
                log.Line("Using local BepInEx archive; SHA-256 matches the official 5.4.23.6 x64 release.");
            else
                log.Line("WARNING: using local BepInEx archive with SHA-256 " + sha + "; it does not match the official 5.4.23.6 x64 release. Continue only if you trust this file.");
            return LocalBepInExZip;
        }

        Directory.CreateDirectory(CacheDirectory);
        var cachePath = Path.Combine(CacheDirectory, PatcherConstants.BepInExArchiveName);
        if (File.Exists(cachePath))
        {
            var cachedSha = XenHashing.Sha256File(cachePath);
            if (string.Equals(cachedSha, PatcherConstants.BepInExSha256, StringComparison.OrdinalIgnoreCase))
            {
                log.Line("Using cached official BepInEx archive; SHA-256 verified.");
                sha = cachedSha;
                return cachePath;
            }
            log.Line("Cached BepInEx archive failed the hash check and will be downloaded again.");
            File.Delete(cachePath);
        }

        var part = cachePath + ".download";
        log.Line("Downloading " + PatcherConstants.BepInExDownloadUrl);
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "XenonPatcher/" + PatcherConstants.LoaderVersion);
            var bytes = client.GetByteArrayAsync(PatcherConstants.BepInExDownloadUrl).GetAwaiter().GetResult();
            File.WriteAllBytes(part, bytes);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { /* temp */ }
            throw new InvalidOperationException("Could not download BepInEx 5.4.23.6: " + ex.Message + " You can supply the official zip manually as a local BepInEx archive.", ex);
        }

        sha = XenHashing.Sha256File(part);
        if (!string.Equals(sha, PatcherConstants.BepInExSha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(part); } catch { /* temp */ }
            throw new InvalidOperationException($"Downloaded BepInEx archive has SHA-256 {sha}, expected {PatcherConstants.BepInExSha256}. The download was rejected and nothing was changed.");
        }
        if (File.Exists(cachePath)) File.Delete(cachePath);
        File.Move(part, cachePath);
        log.Line("Downloaded BepInEx archive; SHA-256 verified.");
        return cachePath;
    }

    private static void ExtractArchive(string archivePath, string destination, PatcherLogger log)
    {
        using var stream = File.OpenRead(archivePath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(name) || name.EndsWith("/", StringComparison.Ordinal)) continue;
            if (name.StartsWith("/", StringComparison.Ordinal) || name.Contains("../") || name.Contains(":/"))
                throw new InvalidOperationException("Unsafe path in BepInEx archive: " + name);
            var target = Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent!);
            using var input = entry.Open();
            using var output = File.Create(target);
            input.CopyTo(output);
            count++;
        }
        log.Line("Extracted " + count + " files from the BepInEx archive to a staging folder.");
    }

    private static void ValidateBepInExStaging(string staging)
    {
        foreach (var required in new[] { "winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll" })
        {
            if (!File.Exists(Path.Combine(staging, required.Replace('/', Path.DirectorySeparatorChar))))
                throw new InvalidOperationException("The BepInEx archive is not a complete BepInEx 5 x64 package: missing " + required + ".");
        }
    }

    private bool ApplyFile(string relativePath, byte[] bytes, PatcherManifest manifest, PatcherLogger log, PatcherResult result)
    {
        var rel = NormalizeRelative(relativePath);
        var target = Path.Combine(GameDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
        EnsureDirectories(rel, manifest, log);

        var existing = manifest.Files.FirstOrDefault(f => f.Type == "file" && string.Equals(f.RelativePath, rel, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            File.WriteAllBytes(target, bytes);
            return true;
        }

        if (File.Exists(target))
        {
            var backupRel = "files/" + rel;
            var backupPath = Path.Combine(BackupDirectory, backupRel.Replace('/', Path.DirectorySeparatorChar));
            var backupParent = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrEmpty(backupParent)) Directory.CreateDirectory(backupParent!);
            File.Copy(target, backupPath, overwrite: true);
            var record = new PatcherFileRecord
            {
                Type = "file",
                Action = "replaced",
                RelativePath = rel,
                BackupPath = backupRel,
                OriginalSha256 = XenHashing.Sha256File(backupPath),
                InstalledSha256 = XenHashing.Sha256Hex(bytes)
            };
            File.WriteAllBytes(target, bytes);
            manifest.Files.Add(record);
            result.FilesReplaced++;
            SaveManifest(manifest);
            log.Line("Replaced " + rel + " (backup: backups/baseline/" + backupRel + ")");
            return true;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target) ?? GameDirectory);
        File.WriteAllBytes(target, bytes);
        var created = new PatcherFileRecord
        {
            Type = "file",
            Action = "created",
            RelativePath = rel,
            InstalledSha256 = XenHashing.Sha256Hex(bytes)
        };
        manifest.Files.Add(created);
        result.FilesAdded++;
        SaveManifest(manifest);
        log.Line("Added " + rel);
        return true;
    }

    private void EnsureDirectories(string relativeFilePath, PatcherManifest manifest, PatcherLogger log)
    {
        var parts = relativeFilePath.Split('/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var relDir = string.Join("/", parts.Take(i + 1));
            if (manifest.Files.Any(f => f.Type == "directory" && string.Equals(f.RelativePath, relDir, StringComparison.OrdinalIgnoreCase))) continue;
            var full = Path.Combine(GameDirectory, relDir.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(full)) continue;
            Directory.CreateDirectory(full);
            manifest.Files.Add(new PatcherFileRecord { Type = "directory", Action = "directory", RelativePath = relDir });
            SaveManifest(manifest);
            log.Line("Created folder " + relDir);
        }
    }

    private bool RestoreFromManifest(PatcherManifest manifest, PatcherLogger log, out List<string> leftovers, PatcherResult? result = null)
    {
        leftovers = new List<string>();
        var ok = true;
        var files = manifest.Files.Where(f => f.Type == "file").Reverse().ToList();
        var dirs = manifest.Files.Where(f => f.Type == "directory").Reverse().ToList();

        foreach (var record in files)
        {
            var rel = NormalizeRelative(record.RelativePath);
            var target = Path.Combine(GameDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (record.Action == "replaced")
                {
                    var backupRel = string.IsNullOrEmpty(record.BackupPath) ? "files/" + rel : record.BackupPath!;
                    var backup = Path.Combine(BackupDirectory, backupRel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(backup))
                    {
                        ok = false;
                        leftovers.Add(rel + " (backup missing at backups/baseline/" + backupRel + "; original left in place)");
                        log.Line("ERROR: backup missing for " + rel + "; file was left in place.");
                        continue;
                    }
                    File.Copy(backup, target, overwrite: true);
                    File.Delete(backup);
                    if (result != null) result.FilesRestored++;
                    log.Line("Restored original " + rel);
                }
                else if (record.Action == "created")
                {
                    if (File.Exists(target)) File.Delete(target);
                    if (result != null) result.FilesRemoved++;
                    log.Line("Removed " + rel);
                }
                else if (record.Action == "kept")
                {
                    log.Line("Kept pre-existing " + rel + " (not created by XenonPatcher)");
                }
                manifest.Files.Remove(record);
                SaveManifest(manifest);
            }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add(rel + " (" + ex.Message + ")");
                log.Line("ERROR restoring " + rel + ": " + ex.Message);
            }
        }

        foreach (var record in dirs)
        {
            var rel = NormalizeRelative(record.RelativePath);
            var dir = Path.Combine(GameDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (Directory.Exists(dir))
                {
                    if (Directory.GetFileSystemEntries(dir).Length == 0)
                    {
                        Directory.Delete(dir);
                        log.Line("Removed empty folder " + rel);
                    }
                    else
                    {
                        leftovers.Add(rel + "/ (folder is not empty)");
                        log.Line("Kept non-empty folder " + rel + "/ because it contains files XenonPatcher did not create.");
                    }
                }
                manifest.Files.Remove(record);
                SaveManifest(manifest);
            }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add(rel + "/ (" + ex.Message + ")");
                log.Line("ERROR removing folder " + rel + ": " + ex.Message);
            }
        }

        return ok;
    }

    private void SaveManifest(PatcherManifest manifest)
    {
        Directory.CreateDirectory(BackupDirectory);
        var temp = ManifestPath + ".tmp";
        File.WriteAllText(temp, XenJson.Serialize(manifest), new UTF8Encoding(false));
        if (File.Exists(ManifestPath)) File.Delete(ManifestPath);
        File.Move(temp, ManifestPath);
    }

    private void DeleteManifestAndEmptyBackups()
    {
        if (File.Exists(ManifestPath)) File.Delete(ManifestPath);
        var filesDir = Path.Combine(BackupDirectory, "files");
        if (Directory.Exists(filesDir)) TryDeleteEmptyTree(filesDir);
        if (Directory.Exists(BackupDirectory)) TryDeleteEmptyTree(BackupDirectory);
        var backupsRoot = Path.GetDirectoryName(BackupDirectory);
        if (!string.IsNullOrEmpty(backupsRoot) && Directory.Exists(backupsRoot)) TryDeleteEmptyTree(backupsRoot!);
    }

    private static void TryDeleteEmptyTree(string directory)
    {
        try
        {
            foreach (var sub in Directory.GetDirectories(directory)) TryDeleteEmptyTree(sub);
            if (Directory.GetFileSystemEntries(directory).Length == 0) Directory.Delete(directory);
        }
        catch { /* best effort */ }
    }

    private static string RelativeFrom(string root, string path)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Path is outside " + root + ": " + path);
        return full.Substring(rootFull.Length);
    }

    private static string NormalizeRelative(string path)
    {
        var rel = path.Replace('\\', '/').TrimStart('/');
        if (rel.Length == 0 || rel.Contains("../") || rel == ".." || rel.Contains(":/"))
            throw new InvalidOperationException("Unsafe relative path: " + path);
        return rel;
    }
}
