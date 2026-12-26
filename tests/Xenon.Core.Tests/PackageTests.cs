using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xunit;

namespace Xenon.Core.Tests;

public class PackageTests
{
    private static GameCatalog Catalog => MockGameFolder.CreateCatalog();

    [Fact]
    public void RoundTrip_Preserves_Manifest_Entries_Assets_Menu_And_Changes()
    {
        using var temp = new TempFolder();
        var draft = TestData.SampleDraft(Catalog);
        draft.Manifest.Description = "A test mod";
        draft.Manifest.Dependencies.Add(new XenDependency { Id = "com.owner.base", Version = "^1.0.0" });
        draft.Assets["assets/textures/test.bin"] = new byte[] { 1, 2, 3, 4 };
        var entry = draft.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "Vigilant", "SAH-70 Vigilant");
        entry.SetValueText("parameters.maxSpeed", "260", out _);
        entry.Integration.Hardpoints.Add(new XenHardpointTarget { Aircraft = "CAS1", Indices = new List<int> { 0, 1 } });
        var path = temp.Combine("sample.xen");
        draft.Save(path);

        var loaded = XenPackageReader.Read(path, loadAssets: true);
        Assert.Equal("com.owner.test-mod", loaded.Manifest.Id);
        Assert.Equal("A test mod", loaded.Manifest.Description);
        Assert.Single(loaded.Manifest.Dependencies);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, loaded.Assets["assets/textures/test.bin"]);
        Assert.True(loaded.HasAsset("assets/clones/aircraft.vigilant.json"));
        Assert.Equal(2, loaded.Menu.Items.Count);
        Assert.Equal(2, loaded.AssetPaths.Count);

        var over = loaded.FindEntry("aircraft.cas1")!;
        Assert.Equal(XenModes.Override, over.Mode);
        Assert.Equal(2, over.Values.Count);
        Assert.Equal("240", XenValue.Format(over.Values["parameters.maxSpeed"]));
        Assert.Equal("215", XenValue.Format(over.Changes!["parameters.maxSpeed"].From!.Value));
        Assert.Equal("11000", XenValue.Format(over.Values["definition.mass"]));

        var clone = loaded.FindEntry("aircraft.vigilant")!;
        Assert.True(clone.IsNew);
        Assert.Equal("Vigilant", clone.Key);
        Assert.Equal("CAS1", clone.BasedOn);
        Assert.Equal("Vigilant", XenValue.Format(clone.Values["definition.jsonKey"]));
        Assert.Equal("SAH-70 Vigilant", XenValue.Format(clone.Values["definition.unitName"]));
        Assert.Equal("SAH-70 Vigilant", XenValue.Format(clone.Values["parameters.aircraftName"]));
        Assert.True(clone.Values.ContainsKey("parameters.aircraftGLimit"));
        Assert.Contains(clone.Assets, a => a.Role == "cloneRecipe" && a.Path == "assets/clones/aircraft.vigilant.json");
        Assert.True(XenValidator.Validate(loaded, "0.35.4", true).IsValid);
    }

    [Fact]
    public void Writer_Is_Deterministic_And_Produces_Readable_Json()
    {
        using var temp = new TempFolder();
        var first = temp.Combine("a.xen");
        var second = temp.Combine("b.xen");
        TestData.SampleDraft(Catalog).Save(first);
        var draft2 = TestData.SampleDraft(Catalog);
        draft2.Assets["assets/b.txt"] = Encoding.UTF8.GetBytes("hello");
        draft2.Save(second);
        var bytesA1 = File.ReadAllBytes(second);
        draft2.Save(second);
        var bytesA2 = File.ReadAllBytes(second);
        Assert.Equal(bytesA1, bytesA2);

        using var zip = ZipFile.OpenRead(first);
        Assert.Contains(zip.Entries, e => e.FullName == "manifest.json");
        Assert.Contains(zip.Entries, e => e.FullName == "content/aircraft.cas1.json");
        Assert.Contains(zip.Entries, e => e.FullName == "menu/xenon-menu.json");
        using var reader = new StreamReader(zip.GetEntry("content/aircraft.cas1.json")!.Open());
        var text = reader.ReadToEnd();
        Assert.Contains("\"parameters.maxSpeed\": 240", text);
        Assert.Contains("\"basedOn\": \"CAS1\"", text);
        Assert.Contains("\"mode\": \"override\"", text);
    }

    [Fact]
    public void Validation_Reports_Errors_For_Bad_Manifest_Entries_And_Assets()
    {
        var package = new XenPackage();
        package.Manifest = new XenManifest { Id = "Bad Id", Name = "", Author = "", Version = "x", GameVersion = "nope" };
        package.Entries.Add(new XenContentEntry
        {
            Id = "aircraft.bad",
            Kind = XenKinds.Aircraft,
            Name = "Bad",
            Key = "Bad Key",
            BasedOn = "CAS1",
            Mode = XenModes.New,
            Values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["wrong.prefix"] = XenValue.From(1),
                ["definition.jsonKey"] = XenValue.From("Other")
            }
        });
        package.Entries.Add(new XenContentEntry
        {
            Id = "aircraft.bad",
            Kind = XenKinds.Aircraft,
            Name = "Second",
            Key = "CAS1",
            BasedOn = "CAS1",
            Mode = XenModes.Override,
            Values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal) { ["definition.jsonKey"] = XenValue.From("CAS1") }
        });
        package.Entries.Add(new XenContentEntry
        {
            Id = "aircraft.missing-asset",
            Kind = XenKinds.Aircraft,
            Name = "Missing asset",
            Key = "CAS2",
            BasedOn = "CAS1",
            Mode = XenModes.New,
            Values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal) { ["definition.jsonKey"] = XenValue.From("CAS2") },
            Assets = new List<XenAssetRef> { new XenAssetRef { Path = "assets/not-there.bin" } }
        });
        package.Menu.Items.Add(new XenMenuItem { EntryId = "missing.entry", Category = "aircraft" });

        var result = XenValidator.Validate(package);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == "manifest.id");
        Assert.Contains(result.Errors, e => e.Code == "manifest.version");
        Assert.Contains(result.Errors, e => e.Code == "entry.id.duplicate");
        Assert.Contains(result.Errors, e => e.Code == "value.prefix");
        Assert.Contains(result.Errors, e => e.Code == "value.type" || e.Code == "entry.key.chars");
        Assert.Contains(result.Errors, e => e.Code == "entry.key.immutable");
        Assert.Contains(result.Errors, e => e.Code == "menu.item.entry");
        Assert.Contains(result.Errors, e => e.Code == "asset.missing");
    }

    [Fact]
    public void Validation_Checks_Game_Compatibility_And_Asset_Hashes()
    {
        using var temp = new TempFolder();
        var draft = TestData.SampleDraft(Catalog);
        draft.Assets["assets/data.txt"] = Encoding.UTF8.GetBytes("abc");
        var clone = draft.CloneAsNew(Catalog.Find(XenKinds.Map, "Heartland")!, "Newland", "Newland");
        clone.Assets.Add(new XenAssetRef { Path = "assets/data.txt", Role = "file", Sha256 = new string('0', 64) });
        var path = temp.Combine("m.xen");
        XenPackageWriter.Write(draft.BuildPackage(), path, validate: false);

        var hashResult = XenPackageReader.ValidateFile(path);
        Assert.Contains(hashResult.Errors, e => e.Code == "asset.hash");

        var draft2 = TestData.SampleDraft(Catalog);
        draft2.Save(temp.Combine("ok.xen"), actualGameVersion: null);
        var wrongSeries = XenPackageReader.ValidateFile(temp.Combine("ok.xen"), "0.36.0");
        Assert.Contains(wrongSeries.Errors, e => e.Code == "manifest.gameVersion.incompatible");
        var patchDiff = XenPackageReader.ValidateFile(temp.Combine("ok.xen"), "0.35.9");
        Assert.True(patchDiff.IsValid);
        Assert.Contains(patchDiff.Warnings, w => w.Code == "manifest.gameVersion.patch");
    }

    [Fact]
    public void Reader_Rejects_Missing_Manifest_And_Unsafe_Paths()
    {
        using var temp = new TempFolder();
        var noManifest = temp.Combine("no-manifest.xen");
        using (var zip = ZipFile.Open(noManifest, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("content/aircraft.x.json");
            using var w = new StreamWriter(e.Open());
            w.Write("{}");
        }
        var ex = Assert.Throws<XenPackageException>(() => XenPackageReader.Read(noManifest));
        Assert.Contains("manifest.json", ex.Message);

        var unsafePath = temp.Combine("unsafe.xen");
        using (var zip = ZipFile.Open(unsafePath, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write("{}");
            using (var w = new StreamWriter(zip.CreateEntry("../evil.txt").Open())) w.Write("x");
        }
        var ex2 = Assert.Throws<XenPackageException>(() => XenPackageReader.Read(unsafePath));
        Assert.Contains("Unsafe path", ex2.Message);

        var notZip = temp.Combine("notzip.xen");
        File.WriteAllText(notZip, "hello");
        Assert.Throws<XenPackageException>(() => XenPackageReader.Read(notZip));
    }

    [Fact]
    public void Writer_Refuses_Invalid_Packages_And_Missing_Asset_Bytes()
    {
        using var temp = new TempFolder();
        var package = new XenPackage { Manifest = new XenManifest { Id = "x", Name = "x", Author = "x", Version = "1.0.0", GameVersion = "0.35.4" } };
        var path = temp.Combine("bad.xen");
        Assert.Throws<XenPackageException>(() => XenPackageWriter.Write(package, path));
        Assert.False(File.Exists(path));

        var draft = TestData.SampleDraft(Catalog);
        draft.Assets["assets/x.txt"] = new byte[] { 1 };
        var written = temp.Combine("with-asset.xen");
        draft.Save(written);
        var readAgain = XenPackageReader.Read(written, loadAssets: false);
        Assert.True(readAgain.HasAsset("assets/x.txt"));
        Assert.Empty(readAgain.Assets);
        Assert.Throws<XenPackageException>(() => XenPackageWriter.Write(readAgain, temp.Combine("missing.xen")));
    }

    [Fact]
    public void MenuBuilder_Adds_Missing_Items_And_Drops_Removed_Ones()
    {
        var draft = TestData.SampleDraft(Catalog);
        draft.Menu.Items.Clear();
        draft.Menu.Items.Add(new XenMenuItem { EntryId = "aircraft.gone", Label = "Gone", Category = "aircraft" });
        var package = draft.BuildPackage();
        Assert.Single(package.Menu.Items);
        Assert.Equal("aircraft.cas1", package.Menu.Items[0].EntryId);
        Assert.Equal("aircraft", package.Menu.Items[0].Category);
        Assert.Equal("aircraft-picker", package.Menu.Items[0].GameMenu);
    }

    [Fact]
    public void Override_Drops_A_Change_When_Value_Returns_To_Base()
    {
        var draft = TestData.SampleDraft(Catalog);
        var entry = draft.FindEntry("aircraft.cas1")!;
        entry.SetValueText("definition.mass", "10620", out _);
        Assert.False(entry.Values.ContainsKey("definition.mass"));
        Assert.Single(entry.Values);
    }

    private static string WriteTemp(XenModDraft draft, TempFolder temp)
    {
        var path = temp.Combine("helper.xen");
        draft.Save(path);
        return path;
    }
}
