using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xenon.Core.Packages;

public static class XenSchema
{
    public const int CurrentVersion = 1;
    public const string PackageExtension = ".xen";
    public const string DisabledExtension = ".xen.disabled";
    public const string ManifestPath = "manifest.json";
    public const string MenuPath = "menu/xenon-menu.json";
    public const string ContentFolder = "content/";
    public const string AssetsFolder = "assets/";
    public const string LoaderGuid = "com.xenon.loader";
    public const string LoaderVersion = "1.0.0";
    public const string SupportedGameSeries = "0.35";
    public const string SupportedUnitySeries = "6000.3";
}

public static class XenKinds
{
    public const string Aircraft = "aircraft";
    public const string Missile = "missile";
    public const string Vehicle = "vehicle";
    public const string Weapon = "weapon";
    public const string Map = "map";
    public const string Menu = "menu";

    public static readonly string[] All = { Aircraft, Missile, Vehicle, Weapon, Map, Menu };
    public static readonly string[] ContentKinds = { Aircraft, Missile, Vehicle, Weapon, Map };

    public static bool IsKnown(string? kind) => kind != null && Array.IndexOf(All, kind) >= 0;
    public static bool IsContent(string? kind) => kind != null && Array.IndexOf(ContentKinds, kind) >= 0;

    public static string Category(string kind) => kind switch
    {
        Aircraft => "aircraft",
        Missile => "missiles",
        Vehicle => "vehicles",
        Weapon => "weapons",
        Map => "maps",
        Menu => "menus",
        _ => "other"
    };

    public static string GameMenu(string kind) => kind switch
    {
        Aircraft => "aircraft-picker",
        Missile => "unit-picker",
        Vehicle => "unit-picker",
        Weapon => "hardpoints",
        Map => "map-picker",
        _ => "xenon"
    };

    public static string Singular(string category) => category switch
    {
        "aircraft" => Aircraft,
        "missiles" => Missile,
        "vehicles" => Vehicle,
        "weapons" => Weapon,
        "maps" => Map,
        "menus" => Menu,
        _ => category
    };

    public static string[] ValuePrefixes(string kind) => kind switch
    {
        Aircraft => new[] { "definition.", "parameters." },
        Missile => new[] { "definition." },
        Vehicle => new[] { "definition." },
        Weapon => new[] { "mount.", "weapon." },
        Map => new[] { "map.", "settings." },
        Menu => new[] { "menu." },
        _ => Array.Empty<string>()
    };
}

public sealed class XenManifest
{
    public int SchemaVersion { get; set; } = XenSchema.CurrentVersion;
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = string.Empty;
    public string GameVersion { get; set; } = "0.35.4";
    public string? UnityVersion { get; set; }
    public string? Description { get; set; }
    public List<XenDependency> Dependencies { get; set; } = new();
}

public sealed class XenDependency
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = "*";

    public override string ToString() => Id + " " + Version;
}

public sealed class XenChange
{
    public JsonElement? From { get; set; }
    public JsonElement? To { get; set; }
}

public sealed class XenAssetRef
{
    /// <summary>Path inside the package, always starting with assets/.</summary>
    public string Path { get; set; } = string.Empty;
    public string Role { get; set; } = "file";
    public string? Sha256 { get; set; }
    public string? Description { get; set; }
}

public sealed class XenHardpointTarget
{
    public string Aircraft { get; set; } = string.Empty;
    public List<int> Indices { get; set; } = new();
}

public sealed class XenIntegration
{
    /// <summary>When true, a new aircraft is added to every hangar that offers its base aircraft.</summary>
    public bool AutoHangars { get; set; } = true;
    /// <summary>When true, a new weapon is added to every hardpoint that offers its base weapon mount.</summary>
    public bool AutoHardpoints { get; set; } = true;
    /// <summary>Optional explicit hardpoint targets. Aircraft may be a new or vanilla jsonKey.</summary>
    public List<XenHardpointTarget> Hardpoints { get; set; } = new();
}

public sealed class XenEntrySource
{
    public string? GameVersion { get; set; }
    public string? UnityVersion { get; set; }
    public string? GameClass { get; set; }
    public string? PackageVersion { get; set; }
}

public sealed class XenContentEntry
{
    public int SchemaVersion { get; set; } = XenSchema.CurrentVersion;
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>The game's jsonKey. For an override this equals BasedOn.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The vanilla entry this entry is based on.</summary>
    public string BasedOn { get; set; } = string.Empty;

    /// <summary>"override" changes vanilla fields; "new" registers a cloned entry.</summary>
    public string Mode { get; set; } = XenModes.Override;

    /// <summary>Dotted field path to value. Overrides store only changed fields; new entries store every field.</summary>
    public SortedDictionary<string, JsonElement> Values { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Differences from the vanilla entry, for readers and diffs. Values is the authority used by the loader.</summary>
    public SortedDictionary<string, XenChange>? Changes { get; set; }

    public XenIntegration Integration { get; set; } = new();
    public List<XenAssetRef> Assets { get; set; } = new();
    public XenEntrySource? Source { get; set; }

    [JsonIgnore]
    public bool IsNew => string.Equals(Mode, XenModes.New, StringComparison.Ordinal);

    [JsonIgnore]
    public bool IsOverride => string.Equals(Mode, XenModes.Override, StringComparison.Ordinal);
}

public static class XenModes
{
    public const string Override = "override";
    public const string New = "new";
}

public sealed class XenMenuItem
{
    /// <summary>The entry ID this item shows in the Xenon menu.</summary>
    public string EntryId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Category { get; set; } = "other";
    /// <summary>Where the normal game menus pick the entry up: aircraft-picker, unit-picker, hardpoints, map-picker or xenon.</summary>
    public string GameMenu { get; set; } = "xenon";
    public int Order { get; set; } = 100;
    public string? Description { get; set; }
}

public sealed class XenMenuDocument
{
    public int SchemaVersion { get; set; } = XenSchema.CurrentVersion;
    public string Title { get; set; } = string.Empty;
    public List<XenMenuItem> Items { get; set; } = new();
}

public sealed class XenPackage
{
    public XenManifest Manifest { get; set; } = new();
    public List<XenContentEntry> Entries { get; set; } = new();
    public XenMenuDocument Menu { get; set; } = new();
    /// <summary>Asset bytes, loaded only when requested by the editor.</summary>
    public Dictionary<string, byte[]> Assets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every asset path present in the archive, even when asset bytes were not loaded.</summary>
    public List<string> AssetPaths { get; set; } = new();
    public string? SourcePath { get; set; }
    public string? FileSha256 { get; set; }

    public XenContentEntry? FindEntry(string id) =>
        Entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    public bool HasAsset(string path) =>
        Assets.ContainsKey(path) || AssetPaths.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
}

public sealed class XenPackageException : Exception
{
    public XenPackageException(string message) : base(message) { }
    public XenPackageException(string message, Exception inner) : base(message, inner) { }
}
