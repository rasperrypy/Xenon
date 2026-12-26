using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Core.Editing;

/// <summary>One entry being edited in the Xenon editor or the headless tool.</summary>
public sealed class XenDraftEntry
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BasedOn { get; set; } = string.Empty;
    public string Mode { get; set; } = XenModes.Override;
    public SortedDictionary<string, JsonElement> BaseValues { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Override: changed fields only. New: the complete value set.</summary>
    public SortedDictionary<string, JsonElement> Values { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, XenChange>? OriginalChanges { get; set; }
    public XenIntegration Integration { get; set; } = new();
    public List<XenAssetRef> Assets { get; set; } = new();
    public XenEntrySource? Source { get; set; }
    public MapCatalogInfo? MapInfo { get; set; }

    public bool IsNew => string.Equals(Mode, XenModes.New, StringComparison.Ordinal);
    public bool IsOverride => !IsNew;

    public bool TryGetEffectiveValue(string field, out JsonElement value)
    {
        if (Values.TryGetValue(field, out value)) return true;
        if (IsOverride && BaseValues.TryGetValue(field, out value)) return true;
        value = default;
        return false;
    }

    public bool TryGetBaseValue(string field, out JsonElement value) => BaseValues.TryGetValue(field, out value);

    public bool IsModified(string field)
    {
        if (IsOverride) return Values.ContainsKey(field);
        var hasNew = Values.TryGetValue(field, out var current);
        var hasBase = BaseValues.TryGetValue(field, out var original);
        if (!hasNew) return false;
        return !hasBase || !XenValue.ScalarEquals(current, original);
    }

    public IEnumerable<string> AllFieldPaths()
    {
        var fields = new SortedSet<string>(BaseValues.Keys, StringComparer.Ordinal);
        if (IsNew) fields.UnionWith(Values.Keys);
        else fields.UnionWith(Values.Keys);
        return fields;
    }

    /// <summary>Sets a scalar field. Overrides keep only differences from the base entry.</summary>
    public void SetValue(string field, JsonElement value)
    {
        if (string.IsNullOrWhiteSpace(field)) throw new ArgumentException("A field path is required.", nameof(field));
        var identity = XenValidator.IdentityField(Kind);
        if (identity != null && string.Equals(identity, field, StringComparison.Ordinal))
            throw new InvalidOperationException("Change the key with Rename, not as a value.");

        if (IsOverride)
        {
            if (BaseValues.TryGetValue(field, out var baseValue) && XenValue.ScalarEquals(baseValue, value))
                Values.Remove(field);
            else
                Values[field] = XenValue.From(value);
        }
        else
        {
            Values[field] = XenValue.From(value);
        }
    }

    public void SetValueText(string field, string text, out string error)
    {
        error = string.Empty;
        JsonElement hint;
        if (!TryGetEffectiveValue(field, out hint)) hint = XenJson.Parse("null");
        if (!XenValue.TryParse(text, hint, out var parsed, out error)) return;
        SetValue(field, parsed);
    }

    public void ResetValue(string field)
    {
        if (IsOverride) Values.Remove(field);
        else if (BaseValues.TryGetValue(field, out var original)) Values[field] = XenValue.From(original);
    }

    public void Rename(string newKey, string newName)
    {
        if (string.IsNullOrWhiteSpace(newKey)) throw new ArgumentException("A key is required.", nameof(newKey));
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentException("A name is required.", nameof(newName));
        newKey = newKey.Trim();
        newName = newName.Trim();

        if (IsOverride)
        {
            if (!string.Equals(newKey, BasedOn, StringComparison.Ordinal))
                throw new InvalidOperationException("An override keeps the vanilla key. Clone the entry to give it a new key.");
            Key = newKey;
            Name = newName;
            return;
        }

        if (!XenIds.IsValidKey(newKey))
            throw new ArgumentException("A new key must be 2-64 characters: letters, digits, dot, dash or underscore, and no spaces.", nameof(newKey));
        if (string.Equals(newKey, BasedOn, StringComparison.Ordinal))
            throw new ArgumentException("A new entry needs a key different from its basedOn entry.", nameof(newKey));

        Key = newKey;
        Name = newName;
        if (Values.TryGetValue("definition.jsonKey", out _)) Values["definition.jsonKey"] = XenValue.From(newKey);
        if (Values.TryGetValue("mount.jsonKey", out _)) Values["mount.jsonKey"] = XenValue.From(newKey);
        if (Values.TryGetValue("map.jsonKeyPath", out _)) Values["map.jsonKeyPath"] = XenValue.From(newKey);

        foreach (var field in new[] { "definition.unitName", "definition.WorkshopTag", "parameters.aircraftName", "mount.mountName", "mount.description", "weapon.weaponName", "weapon.shortName", "map.mapName", "map.workshopTag" })
        {
            if (!Values.ContainsKey(field)) continue;
            if (field.EndsWith("WorkshopTag", StringComparison.Ordinal) && Kind == XenKinds.Missile || field == "definition.WorkshopTag" && Kind == XenKinds.Vehicle)
            {
                // Combat vehicles and missiles use WorkshopTag as an empty optional field. Keep it empty.
                continue;
            }
            if (field == "mount.description" || field.StartsWith("weapon.", StringComparison.Ordinal) && Kind == XenKinds.Weapon)
            {
                // Weapon projectile names are optional; the mountName is what the loadout menu shows.
                if (field.StartsWith("weapon.", StringComparison.Ordinal)) Values[field] = XenValue.From(newName);
                continue;
            }
            Values[field] = XenValue.From(newName);
        }
    }

    public SortedDictionary<string, XenChange> ComputeChanges()
    {
        var changes = new SortedDictionary<string, XenChange>(StringComparer.Ordinal);
        if (IsOverride)
        {
            foreach (var pair in Values)
            {
                changes[pair.Key] = new XenChange
                {
                    From = BaseValues.TryGetValue(pair.Key, out var original) ? XenJson.Clone(original) : null,
                    To = XenJson.Clone(pair.Value)
                };
            }
            return changes;
        }

        if (OriginalChanges != null && BaseValues.Count == 0)
        {
            foreach (var pair in OriginalChanges)
                changes[pair.Key] = new XenChange { From = pair.Value.From.HasValue ? XenJson.Clone(pair.Value.From.Value) : null, To = pair.Value.To.HasValue ? XenJson.Clone(pair.Value.To.Value) : null };
        }

        foreach (var pair in Values)
        {
            var hasBase = BaseValues.TryGetValue(pair.Key, out var original);
            if (hasBase && XenValue.ScalarEquals(pair.Value, original)) continue;
            changes[pair.Key] = new XenChange { From = hasBase ? XenJson.Clone(original) : null, To = XenJson.Clone(pair.Value) };
        }
        return changes;
    }

    public XenContentEntry ToContentEntry()
    {
        var values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        if (IsOverride)
        {
            foreach (var pair in Values) values[pair.Key] = XenJson.Clone(pair.Value);
        }
        else
        {
            foreach (var pair in Values) values[pair.Key] = XenJson.Clone(pair.Value);
        }

        return new XenContentEntry
        {
            Id = Id,
            Kind = Kind,
            Name = Name,
            Key = Key,
            BasedOn = BasedOn,
            Mode = Mode,
            Values = values,
            Changes = ComputeChanges(),
            Integration = new XenIntegration
            {
                AutoHangars = Integration?.AutoHangars ?? true,
                AutoHardpoints = Integration?.AutoHardpoints ?? true,
                Hardpoints = (Integration?.Hardpoints ?? new List<XenHardpointTarget>())
                    .Select(h => new XenHardpointTarget { Aircraft = h.Aircraft, Indices = new List<int>(h.Indices) }).ToList()
            },
            Assets = Assets.Select(a => new XenAssetRef { Path = a.Path, Role = a.Role, Sha256 = a.Sha256, Description = a.Description }).ToList(),
            Source = Source == null ? null : new XenEntrySource { GameVersion = Source.GameVersion, UnityVersion = Source.UnityVersion, GameClass = Source.GameClass, PackageVersion = Source.PackageVersion }
        };
    }
}

/// <summary>Editable mod project. Builds a valid .xen package and is shared by the desktop UI and headless mode.</summary>
public sealed class XenModDraft
{
    public XenManifest Manifest { get; set; } = new();
    public List<XenDraftEntry> Entries { get; } = new();
    public XenMenuDocument Menu { get; set; } = new();
    public Dictionary<string, byte[]> Assets { get; } = new(StringComparer.OrdinalIgnoreCase);
    public GameCatalog? Catalog { get; set; }
    public string? SourcePath { get; set; }

    public static XenModDraft CreateNew(string id, string name, string author, GameCatalog catalog, string? version = "1.0.0", string? description = null)
    {
        var draft = new XenModDraft { Catalog = catalog };
        draft.Manifest = new XenManifest
        {
            Id = id,
            Name = name,
            Author = string.IsNullOrWhiteSpace(author) ? "Unknown" : author,
            Version = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version!,
            GameVersion = string.IsNullOrWhiteSpace(catalog.GameVersion) ? "0.35.4" : catalog.GameVersion,
            UnityVersion = catalog.UnityVersion,
            Description = description
        };
        return draft;
    }

    public static XenModDraft FromPackage(XenPackage package, GameCatalog? catalog = null, string? gameVersionOverride = null)
    {
        var draft = new XenModDraft
        {
            Catalog = catalog,
            SourcePath = package.SourcePath,
            Manifest = XenJson.Deserialize<XenManifest>(XenJson.Serialize(package.Manifest))
        };
        if (!string.IsNullOrWhiteSpace(gameVersionOverride)) draft.Manifest.GameVersion = gameVersionOverride!;
        draft.Menu = XenJson.Deserialize<XenMenuDocument>(XenJson.Serialize(package.Menu ?? new XenMenuDocument()));

        foreach (var asset in package.Assets) draft.Assets[asset.Key] = asset.Value.ToArray();
        foreach (var entry in package.Entries)
        {
            var baseEntry = catalog?.Find(entry.Kind, entry.BasedOn);
            var draftEntry = new XenDraftEntry
            {
                Id = entry.Id,
                Kind = entry.Kind,
                Key = entry.Key,
                Name = entry.Name,
                BasedOn = entry.BasedOn,
                Mode = entry.Mode,
                BaseValues = CloneValues(baseEntry?.Values),
                Values = CloneValues(entry.Values),
                OriginalChanges = entry.Changes,
                Integration = new XenIntegration
                {
                    AutoHangars = entry.Integration?.AutoHangars ?? true,
                    AutoHardpoints = entry.Integration?.AutoHardpoints ?? true,
                    Hardpoints = (entry.Integration?.Hardpoints ?? new List<XenHardpointTarget>())
                        .Select(h => new XenHardpointTarget { Aircraft = h.Aircraft, Indices = new List<int>(h.Indices) }).ToList()
                },
                Assets = (entry.Assets ?? new List<XenAssetRef>()).Select(a => new XenAssetRef { Path = a.Path, Role = a.Role, Sha256 = a.Sha256, Description = a.Description }).ToList(),
                Source = entry.Source,
                MapInfo = baseEntry?.Map
            };
            draft.Entries.Add(draftEntry);
        }
        return draft;
    }

    public XenDraftEntry? FindEntry(string idOrKey)
    {
        return Entries.FirstOrDefault(e => string.Equals(e.Id, idOrKey, StringComparison.OrdinalIgnoreCase)) ??
               Entries.FirstOrDefault(e => string.Equals(e.Key, idOrKey, StringComparison.OrdinalIgnoreCase)) ??
               Entries.FirstOrDefault(e => string.Equals(e.Name, idOrKey, StringComparison.OrdinalIgnoreCase));
    }

    public XenDraftEntry AddOverride(GameCatalogEntry baseEntry)
    {
        if (baseEntry == null || !XenKinds.IsContent(baseEntry.Kind))
            throw new ArgumentException("Only aircraft, missile, vehicle, weapon and map entries can be edited.", nameof(baseEntry));
        if (Entries.Any(e => string.Equals(e.Id, baseEntry.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"'{baseEntry.Name}' is already in this mod.");

        var entry = new XenDraftEntry
        {
            Id = baseEntry.Id,
            Kind = baseEntry.Kind,
            Key = baseEntry.Key,
            Name = baseEntry.Name,
            BasedOn = baseEntry.Key,
            Mode = XenModes.Override,
            BaseValues = CloneValues(baseEntry.Values),
            Values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal),
            Integration = new XenIntegration(),
            MapInfo = baseEntry.Map,
            Source = SourceFor(baseEntry)
        };
        Entries.Add(entry);
        return entry;
    }

    /// <summary>Copies an existing entry and its game model as a new registered entry.</summary>
    public XenDraftEntry CloneAsNew(GameCatalogEntry baseEntry, string newKey, string newName, string? entryId = null)
    {
        if (baseEntry == null || !XenKinds.IsContent(baseEntry.Kind))
            throw new ArgumentException("Only aircraft, missile, vehicle, weapon and map entries can be cloned.", nameof(baseEntry));
        if (string.IsNullOrWhiteSpace(newKey)) throw new ArgumentException("A new key is required.", nameof(newKey));
        if (!XenIds.IsValidKey(newKey)) throw new ArgumentException("A new key must be 2-64 characters: letters, digits, dot, dash or underscore, and no spaces.", nameof(newKey));
        if (string.Equals(newKey, baseEntry.Key, StringComparison.Ordinal))
            throw new ArgumentException("A new entry needs a key different from its basedOn entry.", nameof(newKey));
        if (string.IsNullOrWhiteSpace(newName)) newName = newKey;

        entryId ??= baseEntry.Kind + "." + XenIds.Slugify(newKey);
        if (!XenIds.IsValidEntryId(entryId, baseEntry.Kind))
            throw new ArgumentException($"Entry id '{entryId}' is not valid for kind '{baseEntry.Kind}'.", nameof(entryId));
        if (Entries.Any(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Entry id '{entryId}' is already in this mod.");
        if (Entries.Any(e => e.IsNew && string.Equals(e.Kind, baseEntry.Kind, StringComparison.Ordinal) && string.Equals(e.Key, newKey, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A new {baseEntry.Kind} with key '{newKey}' is already in this mod.");

        var entry = new XenDraftEntry
        {
            Id = entryId,
            Kind = baseEntry.Kind,
            Key = baseEntry.Key,
            Name = baseEntry.Name,
            BasedOn = baseEntry.Key,
            Mode = XenModes.New,
            BaseValues = CloneValues(baseEntry.Values),
            Values = CloneValues(baseEntry.Values),
            Integration = new XenIntegration(),
            MapInfo = baseEntry.Map,
            Source = SourceFor(baseEntry)
        };

        AddIdentityValue(entry, XenValidator.IdentityField(baseEntry.Kind)!, newKey);
        AddOrUpdate(entry, "definition.unitName", newName);
        AddOrUpdateIfPresent(entry, "definition.WorkshopTag", newName);
        AddOrUpdateIfPresent(entry, "parameters.aircraftName", newName);
        AddOrUpdateIfPresent(entry, "mount.mountName", newName);
        AddOrUpdateIfPresent(entry, "weapon.weaponName", newName);
        AddOrUpdateIfPresent(entry, "weapon.shortName", newName);
        AddOrUpdateIfPresent(entry, "map.mapName", newName);
        AddOrUpdateIfPresent(entry, "map.workshopTag", newName);
        entry.Rename(newKey, newName);

        AddCloneRecipe(entry, baseEntry);
        Entries.Add(entry);
        return entry;
    }

    public bool RemoveEntry(string id)
    {
        var entry = Entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return false;
        Entries.Remove(entry);
        foreach (var asset in entry.Assets)
        {
            if (!Entries.Any(e => !ReferenceEquals(e, entry) && e.Assets.Any(a => string.Equals(a.Path, asset.Path, StringComparison.OrdinalIgnoreCase))))
                Assets.Remove(asset.Path);
        }
        return true;
    }

    public XenPackage BuildPackage()
    {
        var package = new XenPackage
        {
            Manifest = XenJson.Deserialize<XenManifest>(XenJson.Serialize(Manifest)),
            Menu = XenJson.Deserialize<XenMenuDocument>(XenJson.Serialize(Menu ?? new XenMenuDocument()))
        };
        foreach (var entry in Entries) package.Entries.Add(entry.ToContentEntry());
        foreach (var asset in Assets) package.Assets[asset.Key] = asset.Value.ToArray();
        package.AssetPaths = package.Assets.Keys.ToList();
        if (string.IsNullOrWhiteSpace(package.Menu.Title)) package.Menu.Title = package.Manifest.Name;
        XenMenuBuilder.Sync(package);
        return package;
    }

    public XenValidationResult Validate(string? actualGameVersion = null)
    {
        var package = BuildPackage();
        return XenValidator.Validate(package, actualGameVersion ?? Catalog?.GameVersion, checkAssetHashes: true);
    }

    public XenValidationResult Save(string path, string? actualGameVersion = null)
    {
        var package = BuildPackage();
        return XenPackageWriter.Write(package, path, validate: true, actualGameVersion: actualGameVersion ?? Catalog?.GameVersion);
    }

    private static XenEntrySource SourceFor(GameCatalogEntry baseEntry) => new()
    {
        GameVersion = baseEntry.Map != null ? null : null,
        GameClass = baseEntry.Kind
    };

    private void AddCloneRecipe(XenDraftEntry entry, GameCatalogEntry baseEntry)
    {
        var model = baseEntry.Assets?.FirstOrDefault(a => string.Equals(a.Role, "model", StringComparison.OrdinalIgnoreCase));
        var recipe = new Dictionary<string, object?>
        {
            ["strategy"] = "runtime-clone",
            ["kind"] = entry.Kind,
            ["sourceKey"] = baseEntry.Key,
            ["newKey"] = entry.Key,
            ["sourceModel"] = model == null ? null : new Dictionary<string, object?> { ["name"] = model.Name, ["type"] = model.Type, ["pathId"] = model.PathId },
            ["note"] = entry.Kind == XenKinds.Map
                ? "Xenon.Loader reuses the installed map's scene and terrain, then applies the values in this entry."
                : "Xenon.Loader clones the installed game model and its textures at startup, then applies the values in this entry. No game asset bytes are included."
        };
        var path = "assets/clones/" + entry.Id + ".json";
        var bytes = new UTF8Encoding(false).GetBytes(XenJson.Serialize(recipe));
        Assets[path] = bytes;
        entry.Assets.RemoveAll(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
        entry.Assets.Add(new XenAssetRef
        {
            Path = path,
            Role = "cloneRecipe",
            Sha256 = XenHashing.Sha256Hex(bytes),
            Description = "Runtime clone instructions for the installed game's own model and textures."
        });
    }

    private static void AddOrUpdate(XenDraftEntry entry, string field, string value)
    {
        if (entry.BaseValues.ContainsKey(field) || entry.Kind == XenKinds.Aircraft && field == "parameters.aircraftName")
            entry.Values[field] = XenValue.From(value);
    }

    private static void AddOrUpdateIfPresent(XenDraftEntry entry, string field, string value)
    {
        if (entry.Values.ContainsKey(field)) entry.Values[field] = XenValue.From(value);
    }

    private static void AddIdentityValue(XenDraftEntry entry, string field, string value)
    {
        entry.Values[field] = XenValue.From(value);
    }

    private static SortedDictionary<string, JsonElement> CloneValues(IDictionary<string, JsonElement>? source)
    {
        var result = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        if (source == null) return result;
        foreach (var pair in source) result[pair.Key] = XenJson.Clone(pair.Value);
        return result;
    }
}
