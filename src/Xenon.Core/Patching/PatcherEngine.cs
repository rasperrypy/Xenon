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
                EnsureDirectory("mods", manifest, log);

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
                if (rollback && manifest.Files.Count == 0)
                {
                    DeleteManifestAndEmptyBackups(removeBackupTree: true);
                    result.Leftovers = leftovers;
                    log.Line("Rollback complete. The game folder matches its state before this patch.");
                    foreach (var leftover in leftovers) log.Line("Left in place: " + leftover + " (not created by XenonPatcher)");
                    try { result.Status = CheckStatus(out _); } catch { /* keep NotPatched */ }
                    return Fail(result, "Patch failed and was rolled back: " + ex.Message, log);
                }
                try { SaveManifest(manifest); } catch (Exception saveError) { log.Line("ERROR saving the incomplete backup record: " + saveError.Message); }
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

        DeleteManifestAndEmptyBackups(removeBackupTree: true);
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
            string rel;
            try { rel = NormalizeRelative(name); }
            catch (Exception ex) { throw new InvalidOperationException("Unsafe path in BepInEx archive: " + name + " (" + ex.Message + ")"); }
            var target = Path.GetFullPath(Path.Combine(destination, rel.Replace('/', Path.DirectorySeparatorChar)));
            var destinationRoot = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!target.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsafe path in BepInEx archive: " + name);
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
        var installedHash = XenHashing.Sha256Hex(bytes);

        var existing = manifest.Files.FirstOrDefault(f => f.Type == "file" && string.Equals(f.RelativePath, rel, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            // A later payload file overwrote a file from the same archive. The original backup record stays valid.
            existing.InstalledSha256 = installedHash;
            SaveManifest(manifest);
            File.WriteAllBytes(target, bytes);
            log.Line("Updated " + rel + " from the loader payload");
            return true;
        }

        if (Directory.Exists(target))
            throw new IOException("A folder already exists at " + rel + "; XenonPatcher will not replace it with a file.");

        if (File.Exists(target))
        {
            var backupRel = "files/" + rel;
            var backupPath = Path.Combine(BackupDirectory, backupRel.Replace('/', Path.DirectorySeparatorChar));
            var backupParent = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrEmpty(backupParent)) Directory.CreateDirectory(backupParent!);
            var originalHash = XenHashing.Sha256File(target);
            File.Copy(target, backupPath, overwrite: true);
            if (!string.Equals(XenHashing.Sha256File(backupPath), originalHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Backup copy of " + rel + " did not match the original file; nothing was changed.");
            var record = new PatcherFileRecord
            {
                Type = "file",
                Action = "replaced",
                RelativePath = rel,
                BackupPath = backupRel,
                OriginalSha256 = originalHash,
                InstalledSha256 = installedHash
            };
            // Record the backup in the journal BEFORE replacing the game file, so a failed write always rolls back.
            manifest.Files.Add(record);
            SaveManifest(manifest);
            try
            {
                File.WriteAllBytes(target, bytes);
            }
            catch
            {
                // Keep the record: rollback checks whether the target still matches the original and restores it if not.
                throw;
            }
            result.FilesReplaced++;
            log.Line("Replaced " + rel + " (backup: backups/baseline/" + backupRel + ", original SHA-256 " + originalHash + ")");
            return true;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target) ?? GameDirectory);
        var created = new PatcherFileRecord
        {
            Type = "file",
            Action = "created",
            RelativePath = rel,
            InstalledSha256 = installedHash
        };
        // Record the file BEFORE writing it, so a partial write or I/O error is cleaned up by rollback.
        manifest.Files.Add(created);
        SaveManifest(manifest);
        File.WriteAllBytes(target, bytes);
        result.FilesAdded++;
        log.Line("Added " + rel);
        return true;
    }

    private void EnsureDirectories(string relativeFilePath, PatcherManifest manifest, PatcherLogger log)
    {
        var parts = relativeFilePath.Split('/');
        for (var i = 0; i < parts.Length - 1; i++)
            EnsureDirectory(string.Join("/", parts.Take(i + 1)), manifest, log);
    }

    private void EnsureDirectory(string relativeDirectory, PatcherManifest manifest, PatcherLogger log)
    {
        var parts = NormalizeRelative(relativeDirectory).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var relDir = string.Join("/", parts.Take(i + 1));
            if (manifest.Files.Any(f => f.Type == "directory" && string.Equals(f.RelativePath, relDir, StringComparison.OrdinalIgnoreCase))) continue;
            var full = Path.Combine(GameDirectory, relDir.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(full)) continue;
            // Record the folder BEFORE creating it, so rollback removes a folder left by a partial attempt.
            manifest.Files.Add(new PatcherFileRecord { Type = "directory", Action = "directory", RelativePath = relDir });
            SaveManifest(manifest);
            Directory.CreateDirectory(full);
            log.Line("Created folder " + relDir);
        }
    }

    private bool RestoreFromManifest(PatcherManifest manifest, PatcherLogger log, out List<string> leftovers, PatcherResult? result = null)
    {
        leftovers = new List<string>();
        var ok = RemoveKnownRuntimeFiles(manifest, log, result, leftovers);
        var files = manifest.Files.Where(f => f.Type == "file").Reverse().ToList();
        var dirs = manifest.Files.Where(f => f.Type == "directory").Reverse().ToList();

        foreach (var record in files)
        {
            string rel;
            try { rel = NormalizeRelative(record.RelativePath ?? string.Empty); }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add((record.RelativePath ?? "?") + " (unsafe path in backup record; record kept)");
                log.Line("ERROR: unsafe path in backup record '" + record.RelativePath + "': " + ex.Message);
                continue;
            }
            var target = Path.Combine(GameDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (record.Action == "replaced")
                {
                    var backupRel = string.IsNullOrEmpty(record.BackupPath) ? "files/" + rel : record.BackupPath!;
                    var backup = ResolveBackupPath(backupRel, out var backupError);
                    if (backup == null)
                    {
                        ok = false;
                        leftovers.Add(rel + " (unsafe backup path '" + backupRel + "' in the backup record; record kept)");
                        log.Line("ERROR: unsafe backup path for " + rel + ": " + backupError + "; original left in place and the record was kept.");
                        continue;
                    }
                    if (!File.Exists(backup))
                    {
                        ok = false;
                        leftovers.Add(rel + " (backup missing at backups/baseline/" + backupRel + "; record kept)");
                        log.Line("ERROR: backup missing for " + rel + " at " + backup + "; original left in place and the record was kept.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(record.OriginalSha256))
                    {
                        ok = false;
                        leftovers.Add(rel + " (backup has no recorded SHA-256; record kept)");
                        log.Line("ERROR: backup for " + rel + " has no recorded SHA-256; refusing to restore an unverified backup. The record was kept.");
                        continue;
                    }
                    var backupHash = XenHashing.Sha256File(backup);
                    if (!string.Equals(backupHash, record.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        ok = false;
                        leftovers.Add(rel + " (backup integrity check failed: expected " + record.OriginalSha256 + ", found " + backupHash + "; backup and record kept)");
                        log.Line("ERROR: backup integrity check failed for " + rel + ": expected SHA-256 " + record.OriginalSha256 + ", found " + backupHash + "; original game file left in place and the backup record was kept.");
                        continue;
                    }

                    var targetExists = File.Exists(target);
                    if (targetExists && string.Equals(XenHashing.Sha256File(target), record.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        log.Line("Original " + rel + " is already in place (matches backup SHA-256).");
                    }
                    else
                    {
                        var parent = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent!);
                        File.Copy(backup, target, overwrite: true);
                        var restoredHash = XenHashing.Sha256File(target);
                        if (!string.Equals(restoredHash, record.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("restored file SHA-256 " + restoredHash + " does not match the backup SHA-256 " + record.OriginalSha256 + ".");
                        if (result != null) result.FilesRestored++;
                        log.Line("Restored original " + rel + " (SHA-256 verified)");
                    }
                    TryDeleteBackupFile(backup, log);
                }
                else if (record.Action == "created")
                {
                    if (Directory.Exists(target))
                    {
                        ok = false;
                        leftovers.Add(rel + " (a folder now exists at this file path; record kept)");
                        log.Line("ERROR: " + rel + " is now a folder that XenonPatcher did not create; record kept.");
                        continue;
                    }
                    if (File.Exists(target)) File.Delete(target);
                    if (result != null) result.FilesRemoved++;
                    log.Line("Removed " + rel);
                }
                else if (record.Action == "kept")
                {
                    log.Line("Kept pre-existing " + rel + " (not created by XenonPatcher)");
                }
                else
                {
                    ok = false;
                    leftovers.Add(rel + " (unknown backup record action '" + record.Action + "'; record kept)");
                    log.Line("ERROR: unknown backup record action '" + record.Action + "' for " + rel + "; record kept.");
                    continue;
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
            string rel;
            try { rel = NormalizeRelative(record.RelativePath ?? string.Empty); }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add((record.RelativePath ?? "?") + " (unsafe folder path in backup record; record kept)");
                log.Line("ERROR: unsafe folder path in backup record '" + record.RelativePath + "': " + ex.Message);
                continue;
            }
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

    /// <summary>
    /// BepInEx and the loader write these files at runtime, after XenonPatcher recorded its install. They are not part
    /// of the install journal, so clean unpatch removes the known ones inside the BepInEx folder XenonPatcher created.
    /// Other files (for example the owner's own plugins or configs) are left in place and reported as leftovers.
    /// </summary>
    private bool RemoveKnownRuntimeFiles(PatcherManifest manifest, PatcherLogger log, PatcherResult? result, List<string> leftovers)
    {
        var ok = true;
        if (!manifest.Files.Any(f => f.Type == "directory" && string.Equals(f.RelativePath, "BepInEx", StringComparison.OrdinalIgnoreCase))) return true;

        foreach (var rel in new[] { "BepInEx/LogOutput.log", "BepInEx/config/BepInEx.cfg", "BepInEx/config/com.xenon.loader.cfg" })
        {
            if (manifest.Files.Any(f => f.Type == "file" && string.Equals(f.RelativePath, rel, StringComparison.OrdinalIgnoreCase))) continue;
            var full = Path.Combine(GameDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) continue;
            try
            {
                File.Delete(full);
                if (result != null) result.FilesRemoved++;
                log.Line("Removed BepInEx runtime file " + rel);
            }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add(rel + " (BepInEx runtime file could not be removed: " + ex.Message + ")");
                log.Line("ERROR removing BepInEx runtime file " + rel + ": " + ex.Message);
            }
        }

        var logDir = Path.Combine(GameDirectory, "BepInEx");
        try
        {
            // Windows pattern matching is unreliable with several dots, so use LogOutput.log* and skip the main log.
            foreach (var logFile in Directory.GetFiles(logDir, "LogOutput.log*"))
            {
                var name = Path.GetFileName(logFile);
                if (string.Equals(name, "LogOutput.log", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    File.Delete(logFile);
                    if (result != null) result.FilesRemoved++;
                    log.Line("Removed BepInEx runtime log " + name);
                }
                catch (Exception ex)
                {
                    ok = false;
                    leftovers.Add("BepInEx/" + name + " (BepInEx runtime log could not be removed: " + ex.Message + ")");
                    log.Line("ERROR removing BepInEx runtime log " + name + ": " + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            if (Directory.Exists(logDir))
            {
                ok = false;
                leftovers.Add("BepInEx/LogOutput.log* (could not scan BepInEx runtime logs: " + ex.Message + ")");
                log.Line("ERROR scanning BepInEx runtime logs: " + ex.Message);
            }
        }

        var cacheDir = Path.Combine(GameDirectory, "BepInEx", "cache");
        if (Directory.Exists(cacheDir))
        {
            try
            {
                Directory.Delete(cacheDir, recursive: true);
                log.Line("Removed BepInEx runtime cache folder");
            }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add("BepInEx/cache/ (BepInEx runtime cache could not be removed: " + ex.Message + ")");
                log.Line("ERROR removing BepInEx runtime cache folder: " + ex.Message);
            }
        }

        // BepInEx creates these folders on first run when the archive did not ship them. Remove them only when empty.
        foreach (var relDir in new[] { "BepInEx/config", "BepInEx/patchers" })
        {
            if (manifest.Files.Any(f => f.Type == "directory" && string.Equals(f.RelativePath, relDir, StringComparison.OrdinalIgnoreCase))) continue;
            var dir = Path.Combine(GameDirectory, relDir.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;
            try
            {
                if (Directory.GetFileSystemEntries(dir).Length == 0)
                {
                    Directory.Delete(dir);
                    log.Line("Removed empty BepInEx runtime folder " + relDir);
                }
            }
            catch (Exception ex)
            {
                ok = false;
                leftovers.Add(relDir + "/ (BepInEx runtime folder could not be removed: " + ex.Message + ")");
                log.Line("ERROR removing empty BepInEx runtime folder " + relDir + ": " + ex.Message);
            }
        }

        return ok;
    }

    private string? ResolveBackupPath(string backupRelativePath, out string error)
    {
        error = string.Empty;
        try
        {
            var rel = NormalizeRelative(backupRelativePath);
            var root = Path.GetFullPath(BackupDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(BackupDirectory, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                error = "Path is outside backups/baseline.";
                return null;
            }
            return full;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static void TryDeleteBackupFile(string backup, PatcherLogger log)
    {
        try
        {
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch (Exception ex)
        {
            log.Line("WARNING: restored the original file but could not delete backup " + backup + ": " + ex.Message);
        }
    }

    private void SaveManifest(PatcherManifest manifest)
    {
        Directory.CreateDirectory(BackupDirectory);
        var temp = ManifestPath + ".tmp";
        File.WriteAllText(temp, XenJson.Serialize(manifest), new UTF8Encoding(false));
        if (File.Exists(ManifestPath))
        {
            try
            {
                File.Replace(temp, ManifestPath, null);
                return;
            }
            catch
            {
                // Some file systems do not support File.Replace. Fall back to delete and move.
                File.Delete(ManifestPath);
            }
        }
        File.Move(temp, ManifestPath);
    }

    private void DeleteManifestAndEmptyBackups(bool removeBackupTree = false)
    {
        if (File.Exists(ManifestPath)) File.Delete(ManifestPath);
        foreach (var suffix in new[] { ".tmp", ".bak" })
        {
            try { if (File.Exists(ManifestPath + suffix)) File.Delete(ManifestPath + suffix); } catch { /* best effort */ }
        }
        if (removeBackupTree && Directory.Exists(BackupDirectory))
        {
            try { Directory.Delete(BackupDirectory, recursive: true); }
            catch { TryDeleteEmptyTree(BackupDirectory); }
        }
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
        if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("Unsafe relative path: empty path");
        var raw = path.Replace('\\', '/');
        if (raw.StartsWith("/", StringComparison.Ordinal) || raw.IndexOf(':') >= 0)
            throw new InvalidOperationException("Unsafe relative path: " + path);
        var segments = new List<string>();
        foreach (var segment in raw.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..") throw new InvalidOperationException("Unsafe relative path: " + path);
            segments.Add(segment);
        }
        if (segments.Count == 0) throw new InvalidOperationException("Unsafe relative path: " + path);
        return string.Join("/", segments);
    }
}
