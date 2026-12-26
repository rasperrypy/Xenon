using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xenon.Core.Packages;
using Xenon.Core.Patching;
using Xenon.Core.Scanning;
using Xunit;

namespace Xenon.Core.Tests;

public class PatcherTests
{
    [Fact]
    public void Detector_Reads_Mock_Game_Version_And_Flags_Unsupported_Versions()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        var install = MockGameFolder.Create(game);
        Assert.True(install.IsValid, string.Join(" ", install.Errors));
        Assert.Equal("0.35.2" == install.GameVersion ? "0.35.2" : "0.35.4", install.GameVersion);
        Assert.Equal("6000.3.28f1", install.UnityVersion);
        Assert.Equal("mockbuild0001", install.BuildHash);
        Assert.True(install.IsSupportedVersion);

        var missing = GameDetector.Inspect(temp.Combine("missing"));
        Assert.False(missing.IsValid);
        Assert.Contains(missing.Errors, e => e.Contains("does not exist"));

        var future = temp.Combine("future");
        MockGameFolder.Create(future, gameVersion: "0.36.1");
        var futureInstall = GameDetector.Inspect(future);
        Assert.True(futureInstall.IsValid);
        Assert.False(futureInstall.IsSupportedVersion);
        Assert.Contains(futureInstall.Warnings, w => w.Contains("0.36.1"));
    }

    [Fact]
    public void Detector_Parses_Steam_Library_Folders_File()
    {
        var vdf = "\"libraryfolders\"\n{\n \"0\"\n {\n  \"path\" \"C:\\\\Program Files (x86)\\\\Steam\"\n }\n \"1\"\n {\n  \"path\" \"D:\\\\SteamLibrary\"\n }\n}";
        var paths = GameDetector.ParseLibraryFolders(vdf);
        Assert.Equal(2, paths.Count);
        Assert.Equal("C:\\Program Files (x86)\\Steam", paths[0]);
        Assert.Equal("D:\\SteamLibrary", paths[1]);
    }

    [Fact]
    public void Patch_Installs_Backs_Up_Existing_Files_And_Unpatch_Restores_Everything()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        File.WriteAllText(Path.Combine(game, "changelog.txt"), "the owner's original changelog");
        var before = Directory.GetFileSystemEntries(game, "*", SearchOption.AllDirectories).OrderBy(p => p).ToList();

        var payload = TestData.CreateFakePayload(temp.Combine("payload"));
        var zip = TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip"));
        var state = temp.Combine("state");
        var engine = new PatcherEngine(game, payload, zip, state);
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));

        var logLines = new System.Collections.Generic.List<string>();
        var patch = engine.Patch(logLines.Add);
        Assert.True(patch.Success, patch.Message + Environment.NewLine + string.Join(Environment.NewLine, logLines));
        Assert.Equal(PatcherStatus.Installed, patch.Status);
        Assert.Equal(PatcherStatus.Installed, engine.CheckStatus(out var detail));
        Assert.Contains("5.4.23.6", detail);
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll")));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Xenon", "Xenon.Loader.dll")));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Xenon", "Xenon.Core.dll")));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Xenon", "data", "note.txt")));
        Assert.True(File.Exists(Path.Combine(game, "winhttp.dll")));
        Assert.Equal("BepInEx fake changelog\n", File.ReadAllText(Path.Combine(game, "changelog.txt")));
        Assert.True(File.Exists(Path.Combine(state, "backups", "baseline", "files", "changelog.txt")));
        Assert.Equal("the owner's original changelog", File.ReadAllText(Path.Combine(state, "backups", "baseline", "files", "changelog.txt")));
        Assert.True(File.Exists(Path.Combine(state, "backups", "baseline", "manifest.json")));
        Assert.True(File.Exists(engine.LastLogPath));
        var logText = File.ReadAllText(engine.LastLogPath!);
        Assert.Contains("Replaced changelog.txt", logText);
        Assert.Contains("SHA-256", logText.Replace("SHA-256", "SHA-256"));
        Assert.Equal(1, patch.FilesReplaced);
        Assert.True(patch.FilesAdded >= 7);

        var again = engine.Patch();
        Assert.True(again.Success);
        Assert.Contains("already installed", again.Message);

        var unpatchLines = new System.Collections.Generic.List<string>();
        var unpatch = engine.Unpatch(unpatchLines.Add);
        Assert.True(unpatch.Success, unpatch.Message + Environment.NewLine + string.Join(Environment.NewLine, unpatchLines));
        Assert.Equal(PatcherStatus.NotPatched, unpatch.Status);
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
        Assert.Equal("the owner's original changelog", File.ReadAllText(Path.Combine(game, "changelog.txt")));
        Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));
        Assert.False(File.Exists(engine.ManifestPath));
        var after = Directory.GetFileSystemEntries(game, "*", SearchOption.AllDirectories).OrderBy(p => p).ToList();
        Assert.Equal(before, after);

        var unpatchAgain = engine.Unpatch();
        Assert.True(unpatchAgain.Success);
        Assert.Contains("not installed", unpatchAgain.Message);
    }

    [Fact]
    public void Patch_Refuses_Foreign_BepInEx_And_Unsupported_Or_Invalid_Game_Without_Changes()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "Other.dll"), "other mod");
        var payload = TestData.CreateFakePayload(temp.Combine("payload"));
        var zip = TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip"));
        var engine = new PatcherEngine(game, payload, zip, temp.Combine("state"));
        Assert.Equal(PatcherStatus.ForeignBepInEx, engine.CheckStatus(out _));

        var before = Snapshot(game);
        var refused = engine.Patch();
        Assert.False(refused.Success);
        Assert.Contains("will not overwrite", refused.Message);
        Assert.Equal(before, Snapshot(game));
        Assert.False(Directory.Exists(Path.Combine(game, PatcherConstants.StateFolderName)));

        var future = temp.Combine("future");
        MockGameFolder.Create(future, gameVersion: "0.36.0");
        var futureEngine = new PatcherEngine(future, payload, zip, temp.Combine("future-state"));
        var futureBefore = Snapshot(future);
        var futureResult = futureEngine.Patch();
        Assert.False(futureResult.Success);
        Assert.Contains("Unsupported game version", futureResult.Message);
        Assert.Equal(futureBefore, Snapshot(future));

        var notGame = temp.Combine("notgame");
        Directory.CreateDirectory(notGame);
        File.WriteAllText(Path.Combine(notGame, "readme.txt"), "not nuclear option");
        var badEngine = new PatcherEngine(notGame, payload, zip, temp.Combine("bad-state"));
        var badBefore = Snapshot(notGame);
        var badResult = badEngine.Patch();
        Assert.False(badResult.Success);
        Assert.Equal(badBefore, Snapshot(notGame));
        Assert.False(Directory.Exists(Path.Combine(notGame, PatcherConstants.StateFolderName)));
    }

    [Fact]
    public void Patch_With_Missing_Payload_Does_Not_Touch_The_Game()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var payload = temp.Combine("empty-payload");
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "Xenon.Loader.dll"), "loader only");
        var zip = TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip"));
        var engine = new PatcherEngine(game, payload, zip, temp.Combine("state"));
        var before = Snapshot(game);
        var result = engine.Patch();
        Assert.False(result.Success);
        Assert.Contains("Xenon.Core.dll", result.Message);
        Assert.Equal(before, Snapshot(game));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));

        var noZip = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("good-payload")), temp.Combine("missing.zip"), temp.Combine("state2"));
        var missingZip = noZip.Patch();
        Assert.False(missingZip.Success);
        Assert.Equal(before, Snapshot(game));
    }

    [Fact]
    public void Status_Reports_NeedsCleanup_When_Installed_Files_Are_Removed_And_Unpatch_Still_Cleans_Up()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        File.WriteAllText(Path.Combine(game, "changelog.txt"), "original");
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), temp.Combine("state"));
        Assert.True(engine.Patch().Success);

        File.Delete(Path.Combine(game, "BepInEx", "plugins", "Xenon", "Xenon.Core.dll"));
        Assert.Equal(PatcherStatus.NeedsCleanup, engine.CheckStatus(out var detail));
        Assert.Contains("Xenon.Core.dll", detail);
        Assert.False(engine.Patch().Success);

        var cleanup = engine.Unpatch();
        Assert.True(cleanup.Success, cleanup.Message);
        Assert.Equal("original", File.ReadAllText(Path.Combine(game, "changelog.txt")));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
    }

    [Fact]
    public void Unpatch_Leaves_Owner_Files_That_Live_In_Created_Folders_And_Reports_Them()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), temp.Combine("state"));
        Assert.True(engine.Patch().Success);
        var ownerFile = Path.Combine(game, "BepInEx", "plugins", "OwnerAdded.txt");
        File.WriteAllText(ownerFile, "keep me");
        var result = engine.Unpatch();
        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(ownerFile));
        Assert.Contains(result.Leftovers, l => l.Contains("BepInEx/plugins"));
        Assert.False(File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll")));
        Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
    }

    [Fact]
    public void Patch_Creates_Missing_Mods_Folder_And_Unpatch_Removes_BepInEx_Runtime_Artifacts()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var mods = Path.Combine(game, "mods");
        if (Directory.Exists(mods)) Directory.Delete(mods, true);
        var engine = new PatcherEngine(game, TestData.CreateFakePayload(temp.Combine("payload")), TestData.CreateFakeBepInExZip(temp.Combine("BepInEx.zip")), temp.Combine("state"));
        var patch = engine.Patch();
        Assert.True(patch.Success, patch.Message);
        Assert.True(Directory.Exists(mods));
        var manifest = engine.ReadManifest();
        Assert.NotNull(manifest);
        Assert.Contains(manifest!.Files, f => f.Type == "directory" && f.RelativePath == "mods");

        // Simulate one game run: BepInEx writes its log, a generated core config, the loader config and cache files.
        File.WriteAllText(Path.Combine(game, "BepInEx", "LogOutput.log"), "log");
        File.WriteAllText(Path.Combine(game, "BepInEx", "LogOutput.log.1"), "old log");
        File.WriteAllText(Path.Combine(game, "BepInEx", "config", "BepInEx.cfg"), "generated");
        File.WriteAllText(Path.Combine(game, "BepInEx", "config", "com.xenon.loader.cfg"), "[Menu]");
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "cache"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "cache", "shader.bin"), "cache");

        var unpatch = engine.Unpatch();
        Assert.True(unpatch.Success, unpatch.Message + " " + string.Join("; ", unpatch.Leftovers));
        Assert.False(File.Exists(Path.Combine(game, "BepInEx", "LogOutput.log")));
        Assert.False(File.Exists(Path.Combine(game, "BepInEx", "config", "com.xenon.loader.cfg")));
        var bepInEx = Path.Combine(game, "BepInEx");
        var remaining = Directory.Exists(bepInEx) ? string.Join(" | ", Directory.GetFileSystemEntries(bepInEx, "*", SearchOption.AllDirectories)) : string.Empty;
        var logText = File.Exists(unpatch.LogPath) ? File.ReadAllText(unpatch.LogPath!) : string.Empty;
        Assert.True(!Directory.Exists(bepInEx), "BepInEx remains: " + remaining + Environment.NewLine + logText);
        Assert.False(Directory.Exists(mods));
        Assert.Equal(PatcherStatus.NotPatched, engine.CheckStatus(out _));
    }

    private static string Snapshot(string directory)
    {
        var builder = new StringBuilder();
        foreach (var path in Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var rel = path.Substring(directory.Length).TrimStart(Path.DirectorySeparatorChar);
            builder.Append(rel).Append(Directory.Exists(path) ? "/" : ":" + File.ReadAllText(path)).Append('\n');
        }
        return builder.ToString();
    }
}
