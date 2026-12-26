using System;
using System.Collections.Generic;
using System.Linq;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Workshop;

namespace Xenon.Core.Tests;

internal sealed class WorkshopCase
{
    public WorkshopCase(GameCatalog catalog, GameCatalogEntry baseEntry, XenModDraft draft, XenDraftEntry entry, WorkshopDocument document, IWorkshopModule module)
    {
        Catalog = catalog;
        BaseEntry = baseEntry;
        Draft = draft;
        Entry = entry;
        Doc = document;
        Module = module;
    }

    public GameCatalog Catalog { get; }
    public GameCatalogEntry BaseEntry { get; }
    public XenModDraft Draft { get; }
    public XenDraftEntry Entry { get; }
    public WorkshopDocument Doc { get; }
    public IWorkshopModule Module { get; }
}

/// <summary>Deterministic mock-catalog fixtures for the 3D workshop tests. No game install is needed.</summary>
internal static class WorkshopTestSupport
{
    public const string ManifestId = "com.owner.workshop-tests";

    public static GameCatalog NewCatalog() => MockGameFolder.CreateCatalog();

    public static WorkshopModuleRegistry NewRegistry() => WorkshopModuleRegistry.CreateDefault();

    public static WorkshopCase Open(GameCatalog catalog, GameCatalogEntry baseEntry, string newKey, string newName, bool prepareScene = true)
    {
        var draft = XenModDraft.CreateNew(ManifestId, "Workshop Tests", "Xenon Tests", catalog, description: "3D workshop automated test fixture.");
        var entry = draft.CloneAsNew(baseEntry, newKey, newName);
        var document = new WorkshopDocument(draft, entry, catalog, baseEntry);
        var module = NewRegistry().For(document.ContentType);
        if (prepareScene) module.PrepareScene(document);
        return new WorkshopCase(catalog, baseEntry, draft, entry, document, module);
    }

    public static WorkshopCase OpenCatalog(GameCatalog catalog, string kind, string key, string newKey, string newName, bool prepareScene = true)
    {
        var baseEntry = catalog.Find(kind, key) ?? throw new InvalidOperationException($"Mock catalog has no {kind} '{key}'.");
        return Open(catalog, baseEntry, newKey, newName, prepareScene);
    }

    /// <summary>A mock nuclear weapon mount based on the mock PAB-125 mount, carrying realistic nuclear fields.</summary>
    public static GameCatalogEntry NuclearWeaponBase(GameCatalog catalog)
    {
        var source = catalog.Find(XenKinds.Weapon, "bomb_125_single") ?? throw new InvalidOperationException("mock weapon missing");
        var entry = CopyBase(source, "weapon.nuclear-bomb-test", "nuclearBomb1_test", "GPO-N Test (1.5kt)");
        Set(entry, "mount.jsonKey", "nuclearBomb1_test");
        Set(entry, "mount.mountName", "GPO-N Test (1.5kt)");
        Set(entry, "mount.ammo", 1);
        Set(entry, "mount.mass", 400.0);
        Set(entry, "weapon.weaponName", "GPO-N Test (1.5kt)");
        Set(entry, "weapon.shortName", "GPO-N");
        Set(entry, "weapon.bomb", true);
        Set(entry, "weapon.missile", false);
        Set(entry, "weapon.glideBomb", false);
        Set(entry, "weapon.nuclear", true);
        Set(entry, "weapon.strategic", false);
        Set(entry, "weapon.blastDamage", 500.0);
        Set(entry, "weapon.pierceDamage", 700.0);
        Set(entry, "weapon.pK", 250.0);
        Set(entry, "weapon.costPerRound", 28.0);
        catalog.Entries.Add(entry);
        return entry;
    }

    /// <summary>A mock nuclear missile definition. The game has no nuclear flag on MissileDefinition, so the key marks it.</summary>
    public static GameCatalogEntry NuclearMissileBase(GameCatalog catalog)
    {
        var source = catalog.Find(XenKinds.Missile, "bomb_125_HD") ?? throw new InvalidOperationException("mock missile missing");
        var entry = CopyBase(source, "missile.nuclear-bomb-test", "nuclearBomb1_test_def", "GPO-N Test (1.5kt)");
        Set(entry, "definition.jsonKey", "nuclearBomb1_test_def");
        Set(entry, "definition.unitName", "GPO-N Test (1.5kt)");
        catalog.Entries.Add(entry);
        return entry;
    }

    public static void Set(GameCatalogEntry entry, string key, object? value) => entry.Values[key] = XenValue.From(value);

    private static GameCatalogEntry CopyBase(GameCatalogEntry source, string id, string key, string name)
    {
        var entry = new GameCatalogEntry
        {
            Id = id,
            Kind = source.Kind,
            Key = key,
            Name = name,
            BasedOn = key,
            Values = new SortedDictionary<string, System.Text.Json.JsonElement>(source.Values, StringComparer.Ordinal),
            Map = source.Map
        };
        entry.Assets.AddRange(source.Assets.Select(a => new GameAssetInfo { Role = a.Role, Type = a.Type, Name = a.Name, PathId = a.PathId }));
        entry.Warnings.AddRange(source.Warnings);
        return entry;
    }
}
