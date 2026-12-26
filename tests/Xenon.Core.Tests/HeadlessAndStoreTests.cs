using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xenon.Core.Cli;
using Xenon.Core.Editing;
using Xenon.Core.Mods;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xunit;

namespace Xenon.Core.Tests;

public class HeadlessAndStoreTests
{
    private static async Task<(int code, string stdout, string stderr)> RunCli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await XenonCli.RunAsync(args, realScanner: null, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task Headless_Scan_Shows_Mock_Content()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var (code, output, error) = await RunCli("scan", "--game", game, "--mock");
        Assert.True(code == 0, error);
        Assert.Contains("Nuclear Option 0.35.4", output);
        Assert.Contains("A-19 Brawler", output);
        Assert.Contains("PAB-125", output);
        Assert.Contains("AFV6 AA", output);
        Assert.Contains("Heartland", output);
        Assert.Contains("2 airbases", output);

        var json = await RunCli("scan", "--game", game, "--mock", "--json");
        Assert.Equal(0, json.code);
        using var doc = JsonDocument.Parse(json.stdout);
        Assert.Equal("mock-catalog", doc.RootElement.GetProperty("reader").GetString());
    }

    [Fact]
    public async Task Headless_New_Override_Clone_Validate_Inspect_End_To_End()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var modPath = temp.Combine("out", "owner-mod.xen");

        var created = await RunCli("new", "--game", game, "--mock", "--id", "com.owner.headless", "--name", "Headless Mod", "--author", "Owner", "--out", modPath);
        Assert.True(created.code == 0, created.stderr);
        Assert.True(File.Exists(modPath));

        var overridden = await RunCli("override", "--game", game, "--mock", "--mod", modPath, "--kind", "aircraft", "--key", "CAS1", "--out", modPath, "--set", "parameters.maxSpeed=260", "--set", "definition.mass=11200");
        Assert.True(overridden.code == 0, overridden.stderr);
        Assert.Contains("Added override", overridden.stdout);

        var cloned = await RunCli("clone", "--game", game, "--mock", "--mod", modPath, "--kind", "aircraft", "--key", "CAS1", "--new-key", "Vigilant", "--new-name", "SAH-70 Vigilant", "--out", modPath, "--set", "parameters.aircraftGLimit=9.5", "--hardpoint", "CAS1:0,1");
        Assert.True(cloned.code == 0, cloned.stderr);
        Assert.Contains("SAH-70 Vigilant", cloned.stdout);

        var weaponClone = await RunCli("clone", "--game", game, "--mock", "--mod", modPath, "--kind", "weapon", "--key", "bomb_125_single", "--new-key", "bomb_125_xenon", "--new-name", "PAB-125X", "--out", modPath, "--set", "weapon.blastDamage=220");
        Assert.True(weaponClone.code == 0, weaponClone.stderr);

        var mapClone = await RunCli("clone", "--game", game, "--mock", "--mod", modPath, "--kind", "map", "--key", "Heartland", "--new-key", "Xenon_Valley", "--new-name", "Xenon Valley", "--out", modPath, "--set", "settings.latitude=47.5");
        Assert.True(mapClone.code == 0, mapClone.stderr);

        var validation = await RunCli("validate", modPath, "--game", game);
        Assert.True(validation.code == 0, validation.stdout + validation.stderr);
        Assert.Contains("VALID", validation.stdout);

        var inspect = await RunCli("inspect", modPath);
        Assert.True(inspect.code == 0, inspect.stderr);
        Assert.Contains("[override] aircraft.cas1", inspect.stdout);
        Assert.Contains("[new] aircraft.vigilant", inspect.stdout);
        Assert.Contains("parameters.maxSpeed = 260", inspect.stdout);
        Assert.Contains("map.jsonKeyPath = Xenon_Valley", inspect.stdout);
        Assert.Contains("assets/clones/weapon.bomb-125-xenon.json", inspect.stdout);

        var package = XenPackageReader.Read(modPath, loadAssets: true);
        Assert.Equal(4, package.Entries.Count);
        var aircraftClone = package.FindEntry("aircraft.vigilant")!;
        Assert.Equal("CAS1", aircraftClone.Integration.Hardpoints[0].Aircraft);
        Assert.Equal(new[] { 0, 1 }, aircraftClone.Integration.Hardpoints[0].Indices.ToArray());
        Assert.Contains("runtime-clone", System.Text.Encoding.UTF8.GetString(package.Assets["assets/clones/aircraft.vigilant.json"]));
        Assert.Equal("260", XenValue.Format(package.FindEntry("aircraft.cas1")!.Values["parameters.maxSpeed"]));
        Assert.False(package.FindEntry("aircraft.cas1")!.Values.ContainsKey("definition.armorTier"));
    }

    [Fact]
    public async Task Headless_Rejects_Bad_Arguments_And_Reports_Validation_Errors()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);

        var missingKey = await RunCli("override", "--game", game, "--mock", "--id", "com.owner.bad", "--name", "Bad", "--author", "Owner", "--kind", "aircraft", "--key", "NOPE", "--out", temp.Combine("bad.xen"));
        Assert.Equal(1, missingKey.code);
        Assert.Contains("no aircraft with key", missingKey.stderr);

        var badSet = await RunCli("override", "--game", game, "--mock", "--id", "com.owner.bad", "--name", "Bad", "--author", "Owner", "--kind", "aircraft", "--key", "CAS1", "--out", temp.Combine("bad.xen"), "--set", "parameters.maxSpeed=fast");
        Assert.Equal(1, badSet.code);
        Assert.Contains("Enter a number", badSet.stderr);

        var noGame = await RunCli("scan", "--game", temp.Combine("does-not-exist"), "--mock");
        Assert.Equal(1, noGame.code);
        Assert.Contains("does not exist", noGame.stderr);

        var badHardpoint = await RunCli("clone", "--game", game, "--mock", "--id", "com.owner.bad", "--name", "Bad", "--author", "Owner", "--kind", "aircraft", "--key", "CAS1", "--new-key", "CAS1Y", "--new-name", "CAS1 Y", "--out", temp.Combine("badhp.xen"), "--hardpoint", "CAS1:0,abc");
        Assert.Equal(2, badHardpoint.code);
        Assert.Contains("--hardpoint", badHardpoint.stderr);
        Assert.False(File.Exists(temp.Combine("badhp.xen")));

        var badId = await RunCli("new", "--game", game, "--mock", "--id", "Bad Id", "--name", "Bad", "--author", "Owner", "--out", temp.Combine("bad.xen"));
        Assert.Equal(1, badId.code);
        Assert.Contains("manifest.id", badId.stderr);

        var missing = await RunCli("validate", temp.Combine("missing.xen"));
        Assert.Equal(1, missing.code);
    }

    [Fact]
    public async Task Headless_Override_Edits_An_Existing_Mod_File_And_Keeps_New_Entries()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var modPath = temp.Combine("m.xen");
        Assert.Equal(0, (await RunCli("new", "--game", game, "--mock", "--id", "com.owner.edit", "--name", "Edit", "--author", "Owner", "--out", modPath)).code);
        Assert.Equal(0, (await RunCli("clone", "--game", game, "--mock", "--mod", modPath, "--kind", "vehicle", "--key", "6x6_1_AA", "--new-key", "6x6_X", "--new-name", "AFV6 X", "--out", modPath)).code);
        var edited = await RunCli("override", "--game", game, "--mock", "--mod", modPath, "--kind", "aircraft", "--key", "CAS1", "--out", modPath, "--set", "parameters.maxSpeed=250");
        Assert.True(edited.code == 0, edited.stderr);
        var inspect = await RunCli("inspect", modPath);
        Assert.Contains("[new] vehicle.6x6-x", inspect.stdout);
        Assert.Contains("[override] aircraft.cas1", inspect.stdout);
        var package = XenPackageReader.Read(modPath, loadAssets: false);
        Assert.True(package.HasAsset("assets/clones/vehicle.6x6-x.json"));
    }

    [Fact]
    public void Draft_FromPackage_Preserves_Assets_And_Changes_Without_A_Catalog()
    {
        using var temp = new TempFolder();
        var draft = TestData.SampleDraft(MockGameFolder.CreateCatalog());
        var loadedEntry = draft.CloneAsNew(MockGameFolder.CreateCatalog().Find(XenKinds.Weapon, "bomb_125_single")!, "bomb_new", "New Bomb");
        draft.Assets["assets/textures/custom.bin"] = new byte[] { 9, 8, 7 };
        var path = temp.Combine("p.xen");
        draft.Save(path);

        var package = XenPackageReader.Read(path, loadAssets: true);
        var reopened = XenModDraft.FromPackage(package, catalog: null);
        Assert.Equal(2, reopened.Entries.Count);
        Assert.Equal(new byte[] { 9, 8, 7 }, reopened.Assets["assets/textures/custom.bin"]);
        var weapon = reopened.FindEntry(loadedEntry.Id)!;
        Assert.True(weapon.IsNew);
        Assert.True(weapon.Values.ContainsKey("weapon.weaponName"));
        reopened.Manifest.Version = "1.1.0";
        var saved = temp.Combine("p2.xen");
        reopened.Save(saved, actualGameVersion: null);
        var again = XenPackageReader.Read(saved, loadAssets: false);
        Assert.Equal("1.1.0", again.Manifest.Version);
        Assert.NotNull(again.FindEntry(loadedEntry.Id)!.Changes);
        Assert.Contains(again.FindEntry(loadedEntry.Id)!.Changes!, c => c.Key == "mount.jsonKey");
        Assert.True(again.HasAsset("assets/textures/custom.bin"));
    }

    [Fact]
    public void ModStore_Lists_Validates_Enables_Disables_And_Renames_Files()
    {
        using var temp = new TempFolder();
        var game = temp.Combine("game");
        MockGameFolder.Create(game);
        var store = new ModStore(game, "0.35.4");
        Assert.Empty(store.List());
        var modsDir = store.EnsureModsDirectory();
        Assert.True(Directory.Exists(modsDir));

        var draft = TestData.SampleDraft(MockGameFolder.CreateCatalog());
        var good = Path.Combine(modsDir, "good.xen");
        draft.Save(good);

        var broken = Path.Combine(modsDir, "broken.xen");
        File.WriteAllText(broken, "not a zip");
        var secondDraft = XenModDraft.CreateNew("com.owner.second", "Second Mod", "Owner", MockGameFolder.CreateCatalog());
        secondDraft.AddOverride(MockGameFolder.CreateCatalog().Find(XenKinds.Map, "Heartland")!).SetValueText("settings.latitude", "50", out _);
        secondDraft.Save(Path.Combine(modsDir, "second.xen"));

        var list = store.List();
        Assert.Equal(3, list.Count);
        var goodInfo = list.Single(m => m.FileName == "good.xen");
        Assert.True(goodInfo.Valid);
        Assert.True(goodInfo.Enabled);
        Assert.Equal("com.owner.test-mod", goodInfo.Id);
        var brokenInfo = list.Single(m => m.FileName == "broken.xen");
        Assert.False(brokenInfo.Valid);
        Assert.Contains("not a valid", brokenInfo.Error);

        var disabled = store.SetEnabled("good.xen", false);
        Assert.True(disabled.Success, disabled.Message);
        Assert.True(File.Exists(good + ".disabled"));
        Assert.False(File.Exists(good));
        var afterDisable = store.List().Single(m => m.Id == "com.owner.test-mod");
        Assert.False(afterDisable.Enabled);
        Assert.True(afterDisable.Valid);

        var candidates = store.BuildCandidates();
        Assert.False(candidates.Single(c => c.FileName == "good.xen.disabled").Enabled);
        Assert.True(candidates.Single(c => c.FileName == "good.xen.disabled").Disabled);

        var enabled = store.SetEnabled("com.owner.test-mod", true);
        Assert.True(enabled.Success, enabled.Message);
        Assert.True(File.Exists(good));
        Assert.True(store.SetEnabled("com.owner.second", false).Success);
        Assert.Throws<XenPackageException>(() => XenModDraft.FromPackage(XenPackageReader.Read(broken, false)).Save(temp.Combine("never.xen")));
    }
}
