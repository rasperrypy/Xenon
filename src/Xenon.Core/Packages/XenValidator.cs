using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Xenon.Core.Packages;

public enum XenIssueSeverity
{
    Warning,
    Error
}

public sealed class XenValidationIssue
{
    public XenIssueSeverity Severity { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public override string ToString() => $"{Severity.ToString().ToUpperInvariant()} [{Code}] {Path}: {Message}";
}

public sealed class XenValidationResult
{
    public List<XenValidationIssue> Issues { get; } = new();
    public bool IsValid => Issues.All(i => i.Severity != XenIssueSeverity.Error);
    public IEnumerable<XenValidationIssue> Errors => Issues.Where(i => i.Severity == XenIssueSeverity.Error);
    public IEnumerable<XenValidationIssue> Warnings => Issues.Where(i => i.Severity == XenIssueSeverity.Warning);

    public void Error(string code, string path, string message) =>
        Issues.Add(new XenValidationIssue { Severity = XenIssueSeverity.Error, Code = code, Path = path, Message = message });

    public void Warn(string code, string path, string message) =>
        Issues.Add(new XenValidationIssue { Severity = XenIssueSeverity.Warning, Code = code, Path = path, Message = message });

    public string FormatErrors() => string.Join(Environment.NewLine, Errors.Select(e => e.ToString()));

    public string Format()
    {
        if (Issues.Count == 0) return "No problems found.";
        var builder = new StringBuilder();
        foreach (var issue in Issues) builder.AppendLine(issue.ToString());
        return builder.ToString().TrimEnd();
    }
}

public static class XenValidator
{
    public static XenValidationResult Validate(XenPackage package, string? actualGameVersion = null, bool checkAssetHashes = true)
    {
        var result = new XenValidationResult();
        if (package == null) { result.Error("package.null", "", "No package."); return result; }
        var manifest = package.Manifest ?? new XenManifest();
        var prefix = XenSchema.ManifestPath + ":";

        if (manifest.SchemaVersion != XenSchema.CurrentVersion)
            result.Error("manifest.schema", prefix, $"schemaVersion must be {XenSchema.CurrentVersion}.");
        if (!XenIds.IsValidManifestId(manifest.Id))
            result.Error("manifest.id", prefix, "id must be 3-64 lowercase letters, digits, dots, dashes or underscores (for example com.owner.mymod).");
        if (string.IsNullOrWhiteSpace(manifest.Name))
            result.Error("manifest.name", prefix, "name is required.");
        if (string.IsNullOrWhiteSpace(manifest.Author))
            result.Error("manifest.author", prefix, "author is required.");
        if (!XenVersion.TryParse(manifest.Version, out _))
            result.Error("manifest.version", prefix, "version must be a version such as 1.0.0.");
        if (string.IsNullOrWhiteSpace(manifest.GameVersion))
            result.Error("manifest.gameVersion", prefix, "gameVersion is required, for example 0.35.4.");
        else if (XenVersion.TryParse(manifest.GameVersion, out var modGame) && modGame.Major == 0 && modGame.Minor < 35)
            result.Warn("manifest.gameSeries", prefix, $"gameVersion {manifest.GameVersion} is older than the supported 0.35 series.");

        if (!string.IsNullOrWhiteSpace(actualGameVersion) && !string.IsNullOrWhiteSpace(manifest.GameVersion))
        {
            var compatibility = XenCompatibility.Check(manifest.GameVersion, actualGameVersion, out var message);
            if (compatibility == XenGameCompatibility.Incompatible) result.Error("manifest.gameVersion.incompatible", prefix, message);
            else if (compatibility == XenGameCompatibility.PatchDifference) result.Warn("manifest.gameVersion.patch", prefix, message);
        }

        var dependencyIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in manifest.Dependencies ?? new List<XenDependency>())
        {
            if (dependency == null) { result.Error("manifest.dependency.null", prefix, "A dependency is null."); continue; }
            if (!XenIds.IsValidManifestId(dependency.Id))
                result.Error("manifest.dependency.id", prefix, $"Dependency id '{dependency.Id}' is not valid.");
            if (string.Equals(dependency.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
                result.Error("manifest.dependency.self", prefix, "A mod cannot depend on itself.");
            if (!dependencyIds.Add(dependency.Id))
                result.Error("manifest.dependency.duplicate", prefix, $"Dependency '{dependency.Id}' is listed twice.");
            if (!XenVersionRange.IsValid(dependency.Version))
                result.Error("manifest.dependency.version", prefix, $"Dependency '{dependency.Id}' has an invalid version range '{dependency.Version}'.");
        }

        var entries = package.Entries ?? new List<XenContentEntry>();
        var entryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var path = "content/" + (entry?.Id ?? "?") + ".json:";
            if (entry == null) { result.Error("entry.null", "content:", "An entry is null."); continue; }

            if (entry.SchemaVersion != XenSchema.CurrentVersion)
                result.Error("entry.schema", path, $"schemaVersion must be {XenSchema.CurrentVersion}.");
            if (!XenKinds.IsKnown(entry.Kind))
                result.Error("entry.kind", path, $"Unknown kind '{entry.Kind}'. Use aircraft, missile, vehicle, weapon, map or menu.");
            if (!XenIds.IsValidEntryId(entry.Id, entry.Kind))
                result.Error("entry.id", path, $"id '{entry.Id}' must start with '{entry.Kind}.' and use lowercase letters, digits, dots, dashes or underscores.");
            if (!entryIds.Add(entry.Id ?? string.Empty))
                result.Error("entry.id.duplicate", path, $"Entry id '{entry.Id}' appears more than once.");
            if (string.IsNullOrWhiteSpace(entry.Name)) result.Error("entry.name", path, "name is required.");
            if (string.IsNullOrWhiteSpace(entry.Key)) result.Error("entry.key", path, "key is required.");
            if (string.IsNullOrWhiteSpace(entry.BasedOn)) result.Error("entry.basedOn", path, "basedOn must name a vanilla entry.");

            if (entry.Mode != XenModes.Override && entry.Mode != XenModes.New)
                result.Error("entry.mode", path, "mode must be 'override' or 'new'.");
            else if (entry.IsOverride && !string.Equals(entry.Key, entry.BasedOn, StringComparison.Ordinal))
                result.Error("entry.key.override", path, "An override must use the same key as its basedOn vanilla entry.");
            else if (entry.IsNew)
            {
                if (!XenIds.IsValidKey(entry.Key))
                    result.Error("entry.key.chars", path, "A new key must be 2-64 characters: letters, digits, dot, dash or underscore, and no spaces.");
                if (string.Equals(entry.Key, entry.BasedOn, StringComparison.Ordinal))
                    result.Error("entry.key.new", path, "A new entry needs its own key, different from basedOn.");
                if (!newKeys.Add(entry.Kind + "|" + entry.Key))
                    result.Error("entry.key.duplicate", path, $"A new {entry.Kind} with key '{entry.Key}' already exists in this package.");
            }

            var values = entry.Values ?? new SortedDictionary<string, JsonElement>();
            if (values.Count == 0)
            {
                if (entry.IsNew) result.Error("entry.values.empty", path, "A new entry needs its full value set.");
                else result.Warn("entry.values.empty", path, "This override changes no values.");
            }

            var allowedPrefixes = XenKinds.ValuePrefixes(entry.Kind);
            foreach (var pair in values)
            {
                var valuePath = path + " values." + pair.Key;
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.StartsWith(".", StringComparison.Ordinal) || pair.Key.EndsWith(".", StringComparison.Ordinal))
                    result.Error("value.path", valuePath, "Field path is empty or malformed.");
                if (allowedPrefixes.Length > 0 && !allowedPrefixes.Any(p => pair.Key.StartsWith(p, StringComparison.Ordinal)))
                    result.Error("value.prefix", valuePath, $"A {entry.Kind} value must start with {string.Join(" or ", allowedPrefixes)}.");
                var kind = pair.Value.ValueKind;
                if (kind != JsonValueKind.String && kind != JsonValueKind.Number && kind != JsonValueKind.True && kind != JsonValueKind.False)
                    result.Error("value.type", valuePath, "Values must be text, number or true/false. Nested data is not supported.");
            }

            if (entry.IsNew && XenKinds.IsContent(entry.Kind))
            {
                var identityField = IdentityField(entry.Kind);
                if (identityField != null)
                {
                    if (!values.TryGetValue(identityField, out var identity))
                        result.Error("entry.key.missing", path, $"A new {entry.Kind} must set '{identityField}' to its key.");
                    else if (!string.Equals(XenValue.Format(identity), entry.Key, StringComparison.Ordinal))
                        result.Error("entry.key.mismatch", path, $"'{identityField}' must equal the entry key '{entry.Key}'.");
                }
            }
            if (entry.IsOverride)
            {
                var identityField = IdentityField(entry.Kind);
                if (identityField != null && values.ContainsKey(identityField))
                    result.Error("entry.key.immutable", path, $"An override cannot change '{identityField}'. Clone the entry as new instead.");
            }

            var assetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in entry.Assets ?? new List<XenAssetRef>())
            {
                if (asset == null) { result.Error("asset.null", path, "An asset reference is null."); continue; }
                if (!XenIds.IsValidAssetPath(asset.Path))
                    result.Error("asset.path", path + " assets", $"Asset path '{asset.Path}' must start with assets/ and stay inside the package.");
                if (!assetPaths.Add(asset.Path))
                    result.Error("asset.duplicate", path, $"Asset '{asset.Path}' is referenced twice.");
                if (!package.HasAsset(asset.Path))
                    result.Error("asset.missing", path, $"Asset '{asset.Path}' is not in the package.");
                if (checkAssetHashes && !string.IsNullOrWhiteSpace(asset.Sha256) && package.Assets.TryGetValue(asset.Path, out var bytes))
                {
                    var actual = XenHashing.Sha256Hex(bytes);
                    if (!string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                        result.Error("asset.hash", path, $"Asset '{asset.Path}' has SHA-256 {actual}, not {asset.Sha256}.");
                }
            }

            if (entry.Integration?.Hardpoints != null)
            {
                foreach (var hardpoint in entry.Integration.Hardpoints)
                {
                    if (hardpoint == null || string.IsNullOrWhiteSpace(hardpoint.Aircraft))
                        result.Error("integration.hardpoints", path, "Every hardpoint target needs an aircraft key.");
                    else if (hardpoint.Indices == null || hardpoint.Indices.Count == 0 || hardpoint.Indices.Any(i => i < 0))
                        result.Error("integration.hardpoints", path, "Hardpoint indices must be zero or greater.");
                }
            }

            if (entry.Changes != null)
            {
                foreach (var change in entry.Changes)
                {
                    if (!values.TryGetValue(change.Key, out var value) || change.Value?.To == null || !XenValue.ScalarEquals(value, change.Value.To.Value))
                        result.Warn("entry.changes.stale", path, $"changes.{change.Key} does not match values.{change.Key}; Values is what the loader uses.");
                }
            }
        }

        var menu = package.Menu ?? new XenMenuDocument();
        var menuPath = XenSchema.MenuPath + ":";
        if (menu.SchemaVersion != XenSchema.CurrentVersion)
            result.Error("menu.schema", menuPath, $"schemaVersion must be {XenSchema.CurrentVersion}.");
        if (string.IsNullOrWhiteSpace(menu.Title)) result.Warn("menu.title", menuPath, "Menu title is empty.");
        var validCategories = new HashSet<string>(StringComparer.Ordinal) { "aircraft", "missiles", "vehicles", "weapons", "maps", "menus", "other" };
        var menuEntryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in menu.Items ?? new List<XenMenuItem>())
        {
            if (item == null) { result.Error("menu.item.null", menuPath, "A menu item is null."); continue; }
            var entry = entries.FirstOrDefault(e => string.Equals(e.Id, item.EntryId, StringComparison.OrdinalIgnoreCase));
            if (entry == null) result.Error("menu.item.entry", menuPath, $"Menu item '{item.Label}' points to missing entry '{item.EntryId}'.");
            else if (!string.Equals(XenKinds.Category(entry.Kind), item.Category, StringComparison.Ordinal))
                result.Error("menu.item.category", menuPath, $"Entry '{item.EntryId}' belongs in category '{XenKinds.Category(entry.Kind)}', not '{item.Category}'.");
            if (!validCategories.Contains(item.Category ?? string.Empty))
                result.Error("menu.item.category.unknown", menuPath, $"Unknown menu category '{item.Category}'.");
            if (!menuEntryIds.Add(item.EntryId ?? string.Empty))
                result.Error("menu.item.duplicate", menuPath, $"Entry '{item.EntryId}' has two menu items.");
            if (item.Order < 0) result.Error("menu.item.order", menuPath, "Order must be zero or greater.");
        }
        foreach (var entry in entries)
        {
            if (entry != null && !menuEntryIds.Contains(entry.Id ?? string.Empty))
                result.Error("menu.item.missing", menuPath, $"Entry '{entry.Id}' has no menu item. Every entry needs a place in the Xenon menu.");
        }

        return result;
    }

    public static string? IdentityField(string kind) => kind switch
    {
        XenKinds.Aircraft or XenKinds.Missile or XenKinds.Vehicle => "definition.jsonKey",
        XenKinds.Weapon => "mount.jsonKey",
        XenKinds.Map => "map.jsonKeyPath",
        _ => null
    };
}

/// <summary>Builds and repairs the menu/xenon-menu.json document that places entries in menus.</summary>
public static class XenMenuBuilder
{
    public static XenMenuDocument Auto(XenPackage package)
    {
        var menu = new XenMenuDocument
        {
            Title = string.IsNullOrWhiteSpace(package.Manifest?.Name) ? "Xenon mod" : package.Manifest!.Name
        };
        foreach (var entry in package.Entries.OrderBy(e => e.Id, StringComparer.Ordinal))
            menu.Items.Add(ItemFor(entry));
        return menu;
    }

    public static XenMenuItem ItemFor(XenContentEntry entry) => new()
    {
        EntryId = entry.Id,
        Label = string.IsNullOrWhiteSpace(entry.Name) ? entry.Key : entry.Name,
        Category = XenKinds.Category(entry.Kind),
        GameMenu = XenKinds.GameMenu(entry.Kind),
        Order = 100,
        Description = entry.IsNew ? "New " + entry.Kind + " based on " + entry.BasedOn : "Changes " + entry.BasedOn
    };

    /// <summary>Keeps custom item order and labels, adds missing items and drops items for removed entries.</summary>
    public static void Sync(XenPackage package)
    {
        package.Menu ??= new XenMenuDocument();
        package.Menu.Items ??= new List<XenMenuItem>();
        if (string.IsNullOrWhiteSpace(package.Menu.Title)) package.Menu.Title = package.Manifest?.Name ?? "Xenon mod";
        var entryIds = new HashSet<string>(package.Entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        package.Menu.Items.RemoveAll(i => i == null || !entryIds.Contains(i.EntryId));
        var existing = new HashSet<string>(package.Menu.Items.Select(i => i.EntryId), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in package.Entries)
        {
            if (existing.Contains(entry.Id)) continue;
            package.Menu.Items.Add(ItemFor(entry));
            existing.Add(entry.Id);
        }
        package.Menu.Items = package.Menu.Items.OrderBy(i => i.Category, StringComparer.Ordinal)
            .ThenBy(i => i.Order).ThenBy(i => i.EntryId, StringComparer.Ordinal).ToList();
    }
}
