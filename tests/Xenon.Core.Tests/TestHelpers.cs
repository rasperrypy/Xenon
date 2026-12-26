using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Core.Tests;

internal sealed class TempFolder : IDisposable
{
    public string Path { get; }

    public TempFolder(string label = "xenon-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] parts)
    {
        var all = new List<string> { Path };
        all.AddRange(parts);
        return System.IO.Path.Combine(all.ToArray());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { /* temp */ }
    }
}

internal static class TestData
{
    public static XenModDraft SampleDraft(GameCatalog catalog)
    {
        var draft = XenModDraft.CreateNew("com.owner.test-mod", "Test Mod", "Owner", catalog);
        var aircraft = catalog.Find(XenKinds.Aircraft, "CAS1")!;
        var over = draft.AddOverride(aircraft);
        over.SetValueText("parameters.maxSpeed", "240", out var error);
        if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(error);
        over.SetValueText("definition.mass", "11000", out error);
        if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(error);
        return draft;
    }

    public static string CreateFakeBepInExZip(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        Add(archive, "winhttp.dll", "fake winhttp");
        Add(archive, "doorstop_config.ini", "[General]\nenabled=true\n");
        Add(archive, ".doorstop_version", "4.4.0\n");
        Add(archive, "changelog.txt", "BepInEx fake changelog\n");
        Add(archive, "BepInEx/core/BepInEx.dll", "fake bepinex core");
        Add(archive, "BepInEx/core/0Harmony.dll", "fake harmony");
        Add(archive, "BepInEx/config/BepInEx.cfg", "[Logging]\n");
        return path;

        static void Add(ZipArchive zip, string name, string text)
        {
            var entry = zip.CreateEntry(name);
            using var output = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }
    }

    public static string CreateFakePayload(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(System.IO.Path.Combine(directory, "Xenon.Loader.dll"), "fake loader assembly");
        File.WriteAllText(System.IO.Path.Combine(directory, "Xenon.Core.dll"), "fake core assembly");
        File.WriteAllText(System.IO.Path.Combine(directory, "Xenon.Loader.deps.json"), "{}");
        Directory.CreateDirectory(System.IO.Path.Combine(directory, "data"));
        File.WriteAllText(System.IO.Path.Combine(directory, "data", "note.txt"), "payload note");
        return directory;
    }
}
