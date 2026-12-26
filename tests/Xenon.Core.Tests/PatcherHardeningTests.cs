using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xenon.Core.Packages;
using Xenon.Core.Patching;
using Xenon.Core.Scanning;
using Xunit;

namespace Xenon.Core.Tests;

/// <summary>Failure, rollback, backup-integrity and clean-unpatch tests for XenonPatcher.</summary>
public class PatcherHardeningTests
{
    [Fact]
    public void Patch_Failure_Mid_Install_Rolls_Back_All_Game_Changes()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var mods = Path.Combine(game, "mods");
        if (Directory.Exists(mods)) Directory.Delete(mods, true);
        File.WriteAllText(Path.Combine(game, "notes.txt"), "owner note");
        // The BepInEx fake archive writes changelog.txt after BepInEx/core files. A folder at that path makes the
        // write fail part-way through the install, so earlier created files and the mods folder must be rolled back.
        Directory.CreateDirectory(Path.Combine(game, "changelog.txt"));
        File.WriteAllText(Path.Combine(game, "changelog.txt", "inside.txt"), "keep this folder");
        var before = Snapshot(game);

        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), state);
        var lines = new List<string>();
        var result = engine.Patch(lines.Add);

        Assert.False(result.Success);
        Assert.Contains("rolled back", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PatcherStatus.NotPatched, result.Status);
        Assert.Equal(before, Snapshot(game));
        Assert.False(Directory.Exists(mods));
        Assert.False(File.Exists(engine.ManifestPath));
        Assert.False(Directory.Exists(Path.Combine(state, "backups")));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
        Assert.Contains(lines, l => l.Contains("Rollback complete", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrEmpty(engine.LastLogPath));
        Assert.Contains("Rollback complete", File.ReadAllText(engine.LastLogPath!), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Patch_Failure_On_ReadOnly_Existing_File_Rolls_Back_Without_Damage()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var changelog = Path.Combine(game, "changelog.txt");
        File.WriteAllText(changelog, "the owner's original changelog");
        File.SetAttributes(changelog, FileAttributes.ReadOnly);
        try
        {
            var before = Snapshot(game);
            var state = temp.Combine("state");
            var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), state);
            var result = engine.Patch();

            Assert.False(result.Success);
            Assert.Contains("rolled back", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before, Snapshot(game));
            Assert.Equal("the owner's original changelog", File.ReadAllText(changelog));
            Assert.True((File.GetAttributes(changelog) & FileAttributes.ReadOnly) != 0);
            Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));
            Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
            Assert.False(File.Exists(engine.ManifestPath));
            Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
        }
        finally
        {
            File.SetAttributes(changelog, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Unpatch_With_Corrupt_Backup_Keeps_Record_And_Retry_Restores_Original()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var changelog = Path.Combine(game, "changelog.txt");
        File.WriteAllText(changelog, "the owner's original changelog");
        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), state);
        Assert.True(engine.Patch().Success);

        var backup = Path.Combine(state, "backups", "baseline", "files", "changelog.txt");
        Assert.True(File.Exists(backup));
        File.WriteAllText(backup, "corrupted backup");
        var failed = engine.Unpatch();

        Assert.False(failed.Success);
        Assert.Equal(PatcherStatus.NeedsCleanup, failed.Status);
        Assert.True(File.Exists(engine.ManifestPath), "The journal must stay so the owner can recover.");
        Assert.True(File.Exists(backup), "The corrupt backup must not be deleted.");
        Assert.Equal("corrupted backup", File.ReadAllText(backup));
        Assert.Contains("integrity", File.ReadAllText(failed.LogPath!), StringComparison.OrdinalIgnoreCase);
        var manifest = engine.ReadManifest();
        Assert.NotNull(manifest);
        Assert.Contains(manifest!.Files, f => f.Action == "replaced" && string.Equals(f.RelativePath, "changelog.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("BepInEx fake changelog\n", File.ReadAllText(changelog));

        // Put a valid backup back in place. The kept journal lets Clean unpatch finish.
        File.WriteAllText(backup, "the owner's original changelog");
        var retry = engine.Unpatch();
        Assert.True(retry.Success, retry.Message + Environment.NewLine + string.Join(Environment.NewLine, retry.Leftovers));
        Assert.Equal(PatcherStatus.NotPatched, retry.Status);
        Assert.Equal("the owner's original changelog", File.ReadAllText(changelog));
        Assert.False(File.Exists(engine.ManifestPath));
        Assert.False(Directory.Exists(Path.Combine(state, "backups")));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
    }

    [Fact]
    public void Unpatch_With_Missing_Backup_Keeps_Record_And_Reports_It()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var changelog = Path.Combine(game, "changelog.txt");
        File.WriteAllText(changelog, "the owner's original changelog");
        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), state);
        Assert.True(engine.Patch().Success);

        var backup = Path.Combine(state, "backups", "baseline", "files", "changelog.txt");
        File.Delete(backup);
        var failed = engine.Unpatch();

        Assert.False(failed.Success);
        Assert.Equal(PatcherStatus.NeedsCleanup, failed.Status);
        Assert.True(File.Exists(engine.ManifestPath));
        Assert.Contains(failed.Leftovers, l => l.Contains("backup missing", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("backup missing", File.ReadAllText(failed.LogPath!), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("BepInEx fake changelog\n", File.ReadAllText(changelog));
        var manifest = engine.ReadManifest();
        Assert.NotNull(manifest);
        Assert.Contains(manifest!.Files, f => string.Equals(f.RelativePath, "changelog.txt", StringComparison.OrdinalIgnoreCase));

        File.WriteAllText(backup, "the owner's original changelog");
        var retry = engine.Unpatch();
        Assert.True(retry.Success, retry.Message);
        Assert.Equal("the owner's original changelog", File.ReadAllText(changelog));
        Assert.False(File.Exists(engine.ManifestPath));
    }

    [Fact]
    public void Patch_Keeps_PreExisting_NonEmpty_Mods_Folder_And_Unpatch_Preserves_Owner_Mods()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var mods = Path.Combine(game, "mods");
        var ownerMod = Path.Combine(mods, "owner.xen");
        File.WriteAllText(ownerMod, "owner mod bytes");
        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), state);
        var patch = engine.Patch();
        Assert.True(patch.Success, patch.Message);

        var manifest = engine.ReadManifest();
        Assert.NotNull(manifest);
        Assert.DoesNotContain(manifest!.Files, f => f.Type == "directory" && string.Equals(f.RelativePath, "mods", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("owner mod bytes", File.ReadAllText(ownerMod));

        var secondMod = Path.Combine(mods, "second.xen");
        File.WriteAllText(secondMod, "another mod");
        var unpatch = engine.Unpatch();
        Assert.True(unpatch.Success, unpatch.Message);
        Assert.True(Directory.Exists(mods));
        Assert.Equal("owner mod bytes", File.ReadAllText(ownerMod));
        Assert.Equal("another mod", File.ReadAllText(secondMod));
        Assert.DoesNotContain(unpatch.Leftovers, l => l.StartsWith("mods", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
    }

    [Fact]
    public void Unpatch_With_Owner_Mod_In_Patcher_Created_Mods_Folder_Keeps_File_And_Reports_Leftover()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var mods = Path.Combine(game, "mods");
        if (Directory.Exists(mods)) Directory.Delete(mods, true);
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), temp.Combine("state"));
        Assert.True(engine.Patch().Success);
        var manifest = engine.ReadManifest();
        Assert.Contains(manifest!.Files, f => f.Type == "directory" && f.RelativePath == "mods");

        var ownerMod = Path.Combine(mods, "owner.xen");
        File.WriteAllText(ownerMod, "owner mod after patch");
        var unpatch = engine.Unpatch();
        Assert.True(unpatch.Success, unpatch.Message);
        Assert.True(Directory.Exists(mods));
        Assert.Equal("owner mod after patch", File.ReadAllText(ownerMod));
        Assert.Contains(unpatch.Leftovers, l => l.StartsWith("mods/", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(engine.ManifestPath));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));
    }

    [Fact]
    public void Unpatch_Removes_Runtime_Created_BepInEx_Dirs_When_Archive_Had_No_Config_Folder()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var mods = Path.Combine(game, "mods");
        if (Directory.Exists(mods)) Directory.Delete(mods, true);
        var zip = CreateMinimalBepInExZip(temp.Combine("BepInEx-min.zip"));
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), zip, temp.Combine("state"));
        var patch = engine.Patch();
        Assert.True(patch.Success, patch.Message);

        // Simulate the first game run. The archive had no config folder, so these folders and files are not in the journal.
        var bepInEx = Path.Combine(game, "BepInEx");
        Directory.CreateDirectory(Path.Combine(bepInEx, "config"));
        Directory.CreateDirectory(Path.Combine(bepInEx, "patchers"));
        Directory.CreateDirectory(Path.Combine(bepInEx, "cache"));
        File.WriteAllText(Path.Combine(bepInEx, "config", "BepInEx.cfg"), "[Logging]\n");
        File.WriteAllText(Path.Combine(bepInEx, "config", "com.xenon.loader.cfg"), "[Menu]\n");
        File.WriteAllText(Path.Combine(bepInEx, "cache", "shader.bin"), "shader cache");
        File.WriteAllText(Path.Combine(bepInEx, "LogOutput.log"), "log");
        File.WriteAllText(Path.Combine(bepInEx, "LogOutput.log.1"), "old log");

        var unpatch = engine.Unpatch();
        Assert.True(unpatch.Success, unpatch.Message + " Leftovers: " + string.Join("; ", unpatch.Leftovers));
        Assert.False(Directory.Exists(bepInEx), "BepInEx folder should be removed after runtime artifacts are cleaned.");
        Assert.False(Directory.Exists(mods));
        Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
    }

    [Fact]
    public void Unpatch_Leaves_Unknown_Config_File_And_Reports_BepInEx_Leftover()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var zip = CreateMinimalBepInExZip(temp.Combine("BepInEx-min.zip"));
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), zip, temp.Combine("state"));
        Assert.True(engine.Patch().Success);

        var bepInEx = Path.Combine(game, "BepInEx");
        Directory.CreateDirectory(Path.Combine(bepInEx, "config"));
        var ownerConfig = Path.Combine(bepInEx, "config", "owner.cfg");
        File.WriteAllText(ownerConfig, "owner setting");
        File.WriteAllText(Path.Combine(bepInEx, "LogOutput.log"), "runtime log");
        Directory.CreateDirectory(Path.Combine(bepInEx, "cache"));
        File.WriteAllText(Path.Combine(bepInEx, "cache", "shader.bin"), "cache");

        var unpatch = engine.Unpatch();
        Assert.True(unpatch.Success, unpatch.Message + " Leftovers: " + string.Join("; ", unpatch.Leftovers));
        Assert.True(File.Exists(ownerConfig));
        Assert.Equal("owner setting", File.ReadAllText(ownerConfig));
        Assert.Contains(unpatch.Leftovers, l => l.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(bepInEx, "LogOutput.log")));
        Assert.False(Directory.Exists(Path.Combine(bepInEx, "cache")));
        Assert.False(File.Exists(Path.Combine(bepInEx, "core", "BepInEx.dll")));
        Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("..")]
    public void Patch_Rejects_Unsafe_Zip_Entry_Paths_Without_Changing_The_Game(string badEntry)
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var before = Snapshot(game);
        var zip = CreateZipWithEntries(temp.Combine("bad.zip"), new[]
        {
            ("winhttp.dll", "safe entry before the bad one"),
            (badEntry, "bad entry")
        });
        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), zip, state);
        var result = engine.Patch();

        Assert.False(result.Success);
        Assert.Contains("Unsafe path", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Snapshot(game));
        Assert.False(File.Exists(temp.Combine("outside.txt")));
        Assert.False(File.Exists(temp.Combine("evil.txt")));
        Assert.False(File.Exists(engine.ManifestPath));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
    }

    [Fact]
    public void Unpatch_Rejects_Unsafe_Manifest_And_Backup_Paths_And_Keeps_The_Record()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), state);
        Assert.True(engine.Patch().Success);

        var outside = temp.Combine("outside.txt");
        File.WriteAllText(outside, "outside file");
        var manifest = engine.ReadManifest();
        Assert.NotNull(manifest);
        manifest!.Files.Add(new PatcherFileRecord { Type = "file", Action = "created", RelativePath = "../outside.txt" });
        manifest.Files.Add(new PatcherFileRecord { Type = "file", Action = "replaced", RelativePath = "evil.txt", BackupPath = "../outside.txt", OriginalSha256 = XenHashing.Sha256File(outside) });
        File.WriteAllText(engine.ManifestPath, XenJson.Serialize(manifest));

        var unpatch = engine.Unpatch();
        Assert.False(unpatch.Success);
        Assert.Equal(PatcherStatus.NeedsCleanup, unpatch.Status);
        Assert.True(File.Exists(engine.ManifestPath));
        Assert.True(File.Exists(outside));
        Assert.Equal("outside file", File.ReadAllText(outside));
        Assert.False(File.Exists(Path.Combine(game, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(game, "evil.txt")));
        Assert.Contains("unsafe", File.ReadAllText(unpatch.LogPath!), StringComparison.OrdinalIgnoreCase);
        var kept = engine.ReadManifest();
        Assert.NotNull(kept);
        Assert.Contains(kept!.Files, f => f.RelativePath == "../outside.txt");
        Assert.Contains(kept.Files, f => f.RelativePath == "evil.txt" && f.BackupPath == "../outside.txt");
    }

    // ---------- helpers ----------

    private static string CreateMinimalBepInExZip(string path)
    {
        return CreateZipWithEntries(path, new[]
        {
            ("winhttp.dll", "fake winhttp"),
            ("doorstop_config.ini", "[General]\nenabled=true\n"),
            (".doorstop_version", "4.4.0\n"),
            ("changelog.txt", "BepInEx fake changelog\n"),
            ("BepInEx/core/BepInEx.dll", "fake bepinex core")
        });
    }

    private static string CreateZipWithEntries(string path, IEnumerable<(string Name, string Text)> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var output = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }
        return path;
    }

    private static string Snapshot(string directory)
    {
        var builder = new StringBuilder();
        foreach (var path in Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var rel = path.Substring(directory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(path)) builder.Append(rel).Append('/');
            else builder.Append(rel).Append(':').Append(Convert.ToBase64String(File.ReadAllBytes(path)));
            builder.Append('\n');
        }
        return builder.ToString();
    }
}
