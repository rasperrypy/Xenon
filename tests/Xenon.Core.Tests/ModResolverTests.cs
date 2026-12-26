using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xenon.Core.Editing;
using Xenon.Core.Mods;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xunit;

namespace Xenon.Core.Tests;

public class ModResolverTests
{
    private static GameCatalog Catalog => MockGameFolder.CreateCatalog();

    private static XenModCandidate Candidate(XenPackage package, string fileName, string? sha = null, bool enabled = true, bool disabled = false)
    {
        return new XenModCandidate
        {
            FileName = fileName,
            FilePath = fileName,
            Enabled = enabled,
            Disabled = disabled,
            Sha256 = sha ?? "sha-" + fileName,
            ManifestId = package.Manifest.Id,
            Name = package.Manifest.Name,
            Version = package.Manifest.Version,
            Package = package
        };
    }

    private static XenPackage Package(string id, string version = "1.0.0", string gameVersion = "0.35.4", params XenDependency[] deps)
    {
        var draft = XenModDraft.CreateNew(id, id, "Owner", Catalog, version);
        draft.Manifest.GameVersion = gameVersion;
        draft.Manifest.Dependencies.AddRange(deps);
        draft.AddOverride(Catalog.Find(XenKinds.Aircraft, "CAS1")!).SetValueText("parameters.maxSpeed", "222", out _);
        return draft.BuildPackage();
    }

    [Fact]
    public void Resolve_Orders_By_Dependency_And_Computes_A_Stable_Signature()
    {
        var lib = Package("com.owner.lib");
        var addon = Package("com.owner.addon", "1.2.0", "0.35.4", new XenDependency { Id = "com.owner.lib", Version = "^1.0.0" });
        var resolution = XenModResolver.Resolve(new[]
        {
            Candidate(addon, "addon.xen", "hash-addon"),
            Candidate(lib, "lib.xen", "hash-lib")
        }, "0.35.4");

        Assert.Empty(resolution.Failed);
        Assert.Equal(new[] { "com.owner.lib", "com.owner.addon" }, resolution.Enabled.Select(m => m.Id).ToArray());
        Assert.StartsWith("xenon-1-", resolution.Signature);
        Assert.NotEqual(XenSignature.NoMods, resolution.Signature);
        Assert.Equal(2, resolution.ValueOverrideCount);
        Assert.Equal(0, resolution.NewEntryCount);

        var reversed = XenModResolver.Resolve(new[]
        {
            Candidate(lib, "lib.xen", "hash-lib"),
            Candidate(addon, "addon.xen", "hash-addon")
        }, "0.35.4");
        Assert.Equal(resolution.Signature, reversed.Signature);

        var changedHash = XenModResolver.Resolve(new[]
        {
            Candidate(lib, "lib.xen", "hash-lib-different"),
            Candidate(addon, "addon.xen", "hash-addon")
        }, "0.35.4");
        Assert.NotEqual(resolution.Signature, changedHash.Signature);
    }

    [Fact]
    public void Resolve_No_Enabled_Mods_Uses_Vanilla_Signature_And_Skips_Disabled()
    {
        var resolution = XenModResolver.Resolve(new[]
        {
            Candidate(Package("com.owner.single"), "single.xen.disabled", enabled: true, disabled: true)
        }, "0.35.4");
        Assert.Empty(resolution.Enabled);
        Assert.Empty(resolution.Failed);
        Assert.Single(resolution.Disabled);
        Assert.Equal(XenSignature.NoMods, resolution.Signature);
        Assert.Equal("0.35.4", XenSignature.ComposeApplicationVersion("0.35.4", resolution.Signature));
        Assert.Equal("0.35.4_xenon-1-abc", XenSignature.ComposeApplicationVersion("0.35.4", "xenon-1-abc"));
    }

    [Fact]
    public void Resolve_Fails_Missing_Dependency_And_Dependents()
    {
        var addon = Package("com.owner.addon", "1.0.0", "0.35.4", new XenDependency { Id = "com.owner.lib", Version = "*" });
        var standalone = Package("com.owner.standalone");
        var resolution = XenModResolver.Resolve(new[] { Candidate(addon, "addon.xen"), Candidate(standalone, "standalone.xen") }, "0.35.4");
        Assert.Single(resolution.Enabled);
        Assert.Equal("com.owner.standalone", resolution.Enabled[0].Id);
        var failed = Assert.Single(resolution.Failed);
        Assert.Equal("com.owner.addon", failed.Id);
        Assert.Contains("Missing dependency", failed.Reason);
    }

    [Fact]
    public void Resolve_Fails_Dependency_Version_Mismatch_And_Duplicate_Ids()
    {
        var lib = Package("com.owner.lib", "1.0.0");
        var addon = Package("com.owner.addon", "1.0.0", "0.35.4", new XenDependency { Id = "com.owner.lib", Version = ">=2.0.0" });
        var duplicate = Package("com.owner.lib", "1.1.0");
        var resolution = XenModResolver.Resolve(new[]
        {
            Candidate(lib, "lib-a.xen"),
            Candidate(duplicate, "lib-b.xen"),
            Candidate(addon, "addon.xen")
        }, "0.35.4");
        Assert.Contains(resolution.Failed, f => f.Id == "com.owner.lib" && f.Reason.Contains("Duplicate"));
        Assert.Contains(resolution.Failed, f => f.Id == "com.owner.addon" && f.Reason.Contains("needs >=2.0.0"));
        Assert.Single(resolution.Enabled);
    }

    [Fact]
    public void Resolve_Fails_Wrong_Game_Series_And_Invalid_Packages()
    {
        var wrong = Package("com.owner.future", "1.0.0", "0.36.0");
        var broken = new XenPackage { Manifest = new XenManifest { Id = "com.owner.broken", Name = "Broken", Author = "Owner", Version = "1.0.0", GameVersion = "0.35.4" } };
        broken.Entries.Add(new XenContentEntry { Id = "Bad Id", Kind = XenKinds.Aircraft, Name = "Bad", Key = "CAS1", BasedOn = "CAS1", Mode = XenModes.Override });
        var bad = Candidate(broken, "broken.xen");
        var resolution = XenModResolver.Resolve(new[] { Candidate(wrong, "future.xen"), bad }, "0.35.4");
        Assert.Empty(resolution.Enabled);
        Assert.Contains(resolution.Failed, f => f.Id == "com.owner.future" && f.Reason.Contains("0.36"));
        Assert.Contains(resolution.Failed, f => f.Id == "com.owner.broken" && f.Reason.Contains("Validation failed"));
    }

    [Fact]
    public void Resolve_Patch_Difference_Is_A_Warning_Not_A_Failure()
    {
        var mod = Package("com.owner.patch", "1.0.0", "0.35.2");
        var resolution = XenModResolver.Resolve(new[] { Candidate(mod, "patch.xen") }, "0.35.4");
        var ok = Assert.Single(resolution.Enabled);
        Assert.Contains("0.35.4", ok.Warnings[0]);
    }

    [Fact]
    public void Resolve_Rejects_Conflicting_New_Keys_Between_Mods_And_Allows_Stacked_Overrides()
    {
        var a = XenModDraft.CreateNew("com.owner.one", "One", "Owner", Catalog);
        a.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "SharedKey", "One Jet");
        var b = XenModDraft.CreateNew("com.owner.two", "Two", "Owner", Catalog);
        b.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "SharedKey", "Two Jet");
        b.AddOverride(Catalog.Find(XenKinds.Aircraft, "CAS1")!).SetValueText("parameters.maxSpeed", "230", out _);
        var c = XenModDraft.CreateNew("com.owner.three", "Three", "Owner", Catalog);
        c.AddOverride(Catalog.Find(XenKinds.Aircraft, "CAS1")!).SetValueText("definition.mass", "9999", out _);

        var resolution = XenModResolver.Resolve(new[]
        {
            Candidate(a.BuildPackage(), "one.xen"),
            Candidate(b.BuildPackage(), "two.xen"),
            Candidate(c.BuildPackage(), "three.xen")
        }, "0.35.4");

        Assert.Equal(2, resolution.Enabled.Count);
        Assert.Contains(resolution.Failed, f => f.Id == "com.owner.two" && f.Reason.Contains("SharedKey"));
        Assert.Equal(1, resolution.NewEntryCount);
    }

    [Fact]
    public void Resolve_Rejected_Mod_Does_Not_Block_Later_Mods_With_Its_Earlier_Keys()
    {
        var a = XenModDraft.CreateNew("com.owner.a", "A", "Owner", Catalog);
        a.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "SharedKey", "A Jet");
        var b = XenModDraft.CreateNew("com.owner.b", "B", "Owner", Catalog);
        b.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "EarlyKey", "B Early");
        b.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "SharedKey", "B Shared");
        var c = XenModDraft.CreateNew("com.owner.c", "C", "Owner", Catalog);
        c.CloneAsNew(Catalog.Find(XenKinds.Aircraft, "CAS1")!, "EarlyKey", "C Early");

        var resolution = XenModResolver.Resolve(new[]
        {
            Candidate(a.BuildPackage(), "a.xen"),
            Candidate(b.BuildPackage(), "b.xen"),
            Candidate(c.BuildPackage(), "c.xen")
        }, "0.35.4");

        Assert.Equal(new[] { "com.owner.a", "com.owner.c" }, resolution.Enabled.Select(m => m.Id).OrderBy(x => x).ToArray());
        Assert.Contains(resolution.Failed, f => f.Id == "com.owner.b" && f.Reason.Contains("SharedKey"));
        Assert.Equal(2, resolution.NewEntryCount);
    }

    [Fact]
    public void Signature_Is_Order_And_Case_Independent_Where_Intended()
    {
        var parts = new[]
        {
            new XenSignaturePart("com.b", "1.0.0", "ABCDEF"),
            new XenSignaturePart("com.a", "1.0.0", "123456")
        };
        var parts2 = new[]
        {
            new XenSignaturePart("com.a", "1.0.0", "123456"),
            new XenSignaturePart("com.b", "1.0.0", "abcdef")
        };
        Assert.Equal(XenSignature.Compute(parts), XenSignature.Compute(parts2));
        Assert.Equal(12, XenSignature.Compute(parts).Substring("xenon-1-".Length).Length);
    }
}
