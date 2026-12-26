using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Xenon.Core.Packages;

namespace Xenon.Workshop.Content.Ordnance;

/// <summary>
/// Workshop content module for missiles, bombs, guided weapons and nuclear weapons.
/// It works on both game kinds used by ordnance in 0.35.4:
/// <c>missile</c> entries (MissileDefinition, <c>definition.*</c> fields) and
/// <c>weapon</c> entries (WeaponMount / WeaponInfo, <c>mount.*</c> and <c>weapon.*</c> fields).
/// Every preset and stat field is checked against the entry first; nothing here throws for missing fields.
/// In game on 2026-12-26, new missile definitions, generated loadout mounts and workshop mesh/material/part
/// application on cloned missile prefabs were observed. Other ordnance loader paths and the real prefab
/// warhead values are unverified in game.
/// </summary>
public sealed class OrdnanceWorkshopModule : IWorkshopModule
{
    public string Id => "ordnance";
    public string Title => "Missiles & Nukes";
    public string Summary => "Missiles, bombs, guided weapons and nuclear weapons: edit real MissileDefinition and WeaponMount/WeaponInfo fields, design parts and material colours, and attach a custom mesh. New missiles, generated mounts and workshop meshes on cloned missiles were seen in game; other ordnance paths and real warhead values are unverified in game.";
    public WorkshopContentType Type => WorkshopContentType.Missile;

    public bool Supports(WorkshopContentType type) => type == WorkshopContentType.Missile || type == WorkshopContentType.Nuke;

    private const string PresetHighDrag = "high_drag_bomb";
    private const string PresetGlide = "glide_bomb";
    private const string PresetLongRange = "long_range_missile";
    private const string PresetCruise = "cruise_missile";
    private const string PresetGunTune = "gunpod_tune";
    private const string PresetTacticalNuke = "tactical_nuke";
    private const string PresetStrategicNuke = "strategic_nuke";

    private static readonly Dictionary<string, string> DefaultColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Main"] = "#7A8794",
        ["Warhead"] = "#C96A3B",
        ["Fins"] = "#3D4854",
        ["Seeker"] = "#49D6C4",
        ["Metal"] = "#9AA7B4",
        ["Pylon"] = "#5F6B78",
        ["Nuke"] = "#E8B35A"
    };

    // ------------------------------------------------------------------ presets

    /// <summary>
    /// Presets for the current entry. Missile entries get four conventional presets
    /// (plus a gun tune preset for gun-type weapon mounts); nuclear entries get two nuclear presets.
    /// </summary>
    public IReadOnlyList<WorkshopPreset> Presets(WorkshopDocument document)
    {
        var presets = new List<WorkshopPreset>();
        if (document == null) return presets;

        if (IsWeapon(document) && IsGun(document))
        {
            presets.Add(new WorkshopPreset
            {
                Id = PresetGunTune,
                Name = "Gunpod damage tune",
                Description = "Sets weapon.pierceDamage to 220 and weapon.blastDamage to 0.05 where those fields exist. The reference values come from the XG-13 Gunpod showcase, which is a Gunpod12.7mm clone (not verified in game)."
            });
        }

        if (IsNuclear(document))
        {
            presets.Add(new WorkshopPreset
            {
                Id = PresetTacticalNuke,
                Name = "Tactical nuclear profile",
                Description = "Weapon entries: nuclear=true, strategic=false, blastDamage 500, pierceDamage 700, pK 250 and costPerRound 28 (values observed on GPO-N (1.5kt) weapon mounts). Missile definitions: the GPO-N (1.5kt) definition profile (mass 400, value 28, length 2.7, width 0.5, height 0.5). Only fields present on this entry are changed."
            });
            presets.Add(new WorkshopPreset
            {
                Id = PresetStrategicNuke,
                Name = "Strategic nuclear profile",
                Description = "Weapon entries: nuclear=true, strategic=true, blastDamage 500, pierceDamage 700, pK 1000 and costPerRound 28 (values observed on GPO-N (250kt) weapon mounts). Missile definitions: the GPO-N (250kt) definition profile (mass 400, value 28, length 2.7, width 0.5, height 0.5). Only fields present on this entry are changed."
            });
            return presets;
        }

        presets.Add(new WorkshopPreset
        {
            Id = PresetHighDrag,
            Name = "High-drag bomb",
            Description = "Weapon entries: bomb=true, missile=false, glideBomb=false, blastDamage 150, pierceDamage 250, fireInterval 0.15, dragCoef 0.1, gravMult 1, targetRequirements.maxRange 4000 (values observed on PAB-125, the bomb_125_single weapon). Missile definitions: the PAB-125HD definition profile (mass 125, value 0.01, length 1.75, width 0.25, height 0.25). Only fields present on this entry are changed."
        });
        presets.Add(new WorkshopPreset
        {
            Id = PresetGlide,
            Name = "Glide bomb",
            Description = "Weapon entries: glideBomb=true, bomb=true, missile=false, blastDamage 250, pierceDamage 350, targetRequirements.maxRange 10000 (values observed on PAB-250LR, the bomb_250_glide weapon). Missile definitions: the PAB-250LR definition profile (mass 270, value 0.105, length 2.25, width 0.3, height 0.3). Only fields present on this entry are changed."
        });
        presets.Add(new WorkshopPreset
        {
            Id = PresetLongRange,
            Name = "Long-range missile",
            Description = "Weapon entries: missile=true, bomb=false, glideBomb=false, overHorizon=false, blastDamage 200, pierceDamage 1500, massPerRound 650, costPerRound 1.65, targetRequirements.maxRange 60000, targetRequirements.minRange 3000 (values observed on Tusko-B (HE), the AShM3 weapon). Missile definitions: the Tusko-B (HE) definition profile (mass 650, value 1.65, length 3.9, width 0.6, height 0.6). Only fields present on this entry are changed."
        });
        presets.Add(new WorkshopPreset
        {
            Id = PresetCruise,
            Name = "Cruise missile",
            Description = "Weapon entries: missile=true, bomb=false, glideBomb=false, overHorizon=true, blastDamage 120, pierceDamage 700, costPerRound 1.5, targetRequirements.maxRange 1000000, targetRequirements.minRange 2000 (values observed on ALM-C450, the CruiseMissile1 weapon). Missile definitions: the ALM-C450 definition profile (mass 900, value 1.5, length 4.4, width 3.2, height 0.6). Only fields present on this entry are changed."
        });
        return presets;
    }

    /// <summary>Applies a preset through <see cref="WorkshopDocument.SetField"/> only for fields that exist on the entry.</summary>
    public void ApplyPreset(WorkshopDocument document, string presetId, out string message)
    {
        message = string.Empty;
        if (document == null) { message = "No entry is open."; return; }
        if (string.IsNullOrWhiteSpace(presetId)) { message = "No preset was selected."; return; }

        var weapon = IsWeapon(document);
        var nuke = IsNuclear(document);
        var gun = weapon && IsGun(document);

        if (gun && !string.Equals(presetId, PresetGunTune, StringComparison.OrdinalIgnoreCase))
        {
            message = $"'{document.Entry.Key}' is a gun-type weapon (weapon.gun=true). The preset '{presetId}' targets bombs, missiles or nuclear weapons, so no fields were changed. Use the gunpod preset or edit the gun stats directly.";
            return;
        }

        List<KeyValuePair<string, string>>? values = null;
        string name;
        switch (presetId)
        {
            case PresetHighDrag:
                name = "High-drag bomb";
                values = weapon ? WeaponHighDrag() : MissileHighDrag();
                break;
            case PresetGlide:
                name = "Glide bomb";
                values = weapon ? WeaponGlide() : MissileGlide();
                break;
            case PresetLongRange:
                name = "Long-range missile";
                values = weapon ? WeaponLongRange() : MissileLongRange();
                break;
            case PresetCruise:
                name = "Cruise missile";
                values = weapon ? WeaponCruise() : MissileCruise();
                break;
            case PresetGunTune:
                if (!gun) { message = "The gunpod preset only applies to gun-type weapon mounts (weapon.gun=true). No fields were changed."; return; }
                name = "Gunpod damage tune";
                values = GunTune();
                break;
            case PresetTacticalNuke:
                if (!nuke) { message = "The tactical nuclear preset only applies to nuclear entries. Choose a nuclear base or set weapon.nuclear=true first."; return; }
                name = "Tactical nuclear profile";
                values = weapon ? WeaponTacticalNuke() : MissileTacticalNuke();
                break;
            case PresetStrategicNuke:
                if (!nuke) { message = "The strategic nuclear preset only applies to nuclear entries. Choose a nuclear base or set weapon.nuclear=true first."; return; }
                name = "Strategic nuclear profile";
                values = weapon ? WeaponStrategicNuke() : MissileStrategicNuke();
                break;
            default:
                message = $"Unknown preset '{presetId}'.";
                return;
        }

        // Some scanned/mock weapon entries use the flat field weapon.maxRange instead of
        // weapon.targetRequirements.maxRange. When only the flat field exists, use it for the same preset value.
        if (weapon && !HasField(document, "weapon.targetRequirements.maxRange") && HasField(document, "weapon.maxRange"))
        {
            for (var i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i].Key, "weapon.targetRequirements.maxRange", StringComparison.Ordinal))
                    values[i] = new KeyValuePair<string, string>("weapon.maxRange", values[i].Value);
            }
        }

        var applied = new List<string>();
        var skipped = new List<string>();
        var failed = new List<string>();
        foreach (var pair in values)
        {
            if (!HasField(document, pair.Key))
            {
                skipped.Add(pair.Key);
                continue;
            }
            if (document.SetField(pair.Key, pair.Value, out var error)) applied.Add(pair.Key);
            else failed.Add(pair.Key + " (" + error + ")");
        }

        var text = new StringBuilder();
        text.Append("Preset '").Append(name).Append("' on ").Append(document.Entry.Kind).Append(" '").Append(document.Entry.Key).Append("': ");
        text.Append(applied.Count == 0 ? "no fields were changed" : "set " + string.Join(", ", applied));
        if (skipped.Count > 0) text.Append(". Skipped (field not present on this entry): " + string.Join(", ", skipped));
        if (failed.Count > 0) text.Append(". Failed: " + string.Join("; ", failed));
        if (weapon)
            text.Append(". A new missile definition with the same basedOn can be linked to a new weapon clone by the loader when that support is available (not verified in game)");
        if (nuke && !weapon)
            text.Append(". MissileDefinition entries have no weapon.nuclear field in 0.35.4; the nuclear flag lives on the matching weapon entry");
        text.Append('.');
        message = text.ToString();
    }

    private static List<KeyValuePair<string, string>> WeaponHighDrag() => Pairs(
        ("weapon.bomb", "true"),
        ("weapon.missile", "false"),
        ("weapon.glideBomb", "false"),
        ("weapon.blastDamage", "150"),
        ("weapon.pierceDamage", "250"),
        ("weapon.fireInterval", "0.15"),
        ("weapon.dragCoef", "0.1"),
        ("weapon.gravMult", "1"),
        ("weapon.targetRequirements.maxRange", "4000"));

    private static List<KeyValuePair<string, string>> MissileHighDrag() => Pairs(
        ("definition.mass", "125"),
        ("definition.value", "0.01"),
        ("definition.length", "1.75"),
        ("definition.width", "0.25"),
        ("definition.height", "0.25"));

    private static List<KeyValuePair<string, string>> WeaponGlide() => Pairs(
        ("weapon.glideBomb", "true"),
        ("weapon.bomb", "true"),
        ("weapon.missile", "false"),
        ("weapon.blastDamage", "250"),
        ("weapon.pierceDamage", "350"),
        ("weapon.targetRequirements.maxRange", "10000"));

    private static List<KeyValuePair<string, string>> MissileGlide() => Pairs(
        ("definition.mass", "270"),
        ("definition.value", "0.105"),
        ("definition.length", "2.25"),
        ("definition.width", "0.3"),
        ("definition.height", "0.3"));

    private static List<KeyValuePair<string, string>> WeaponLongRange() => Pairs(
        ("weapon.missile", "true"),
        ("weapon.bomb", "false"),
        ("weapon.glideBomb", "false"),
        ("weapon.overHorizon", "false"),
        ("weapon.blastDamage", "200"),
        ("weapon.pierceDamage", "1500"),
        ("weapon.massPerRound", "650"),
        ("weapon.costPerRound", "1.65"),
        ("weapon.targetRequirements.maxRange", "60000"),
        ("weapon.targetRequirements.minRange", "3000"));

    private static List<KeyValuePair<string, string>> MissileLongRange() => Pairs(
        ("definition.mass", "650"),
        ("definition.value", "1.65"),
        ("definition.length", "3.9"),
        ("definition.width", "0.6"),
        ("definition.height", "0.6"));

    private static List<KeyValuePair<string, string>> WeaponCruise() => Pairs(
        ("weapon.missile", "true"),
        ("weapon.bomb", "false"),
        ("weapon.glideBomb", "false"),
        ("weapon.overHorizon", "true"),
        ("weapon.blastDamage", "120"),
        ("weapon.pierceDamage", "700"),
        ("weapon.costPerRound", "1.5"),
        ("weapon.targetRequirements.maxRange", "1000000"),
        ("weapon.targetRequirements.minRange", "2000"));

    private static List<KeyValuePair<string, string>> MissileCruise() => Pairs(
        ("definition.mass", "900"),
        ("definition.value", "1.5"),
        ("definition.length", "4.4"),
        ("definition.width", "3.2"),
        ("definition.height", "0.6"));

    private static List<KeyValuePair<string, string>> WeaponTacticalNuke() => Pairs(
        ("weapon.nuclear", "true"),
        ("weapon.strategic", "false"),
        ("weapon.blastDamage", "500"),
        ("weapon.pierceDamage", "700"),
        ("weapon.pK", "250"),
        ("weapon.costPerRound", "28"));

    private static List<KeyValuePair<string, string>> MissileTacticalNuke() => Pairs(
        ("definition.mass", "400"),
        ("definition.value", "28"),
        ("definition.length", "2.7"),
        ("definition.width", "0.5"),
        ("definition.height", "0.5"));

    private static List<KeyValuePair<string, string>> WeaponStrategicNuke() => Pairs(
        ("weapon.nuclear", "true"),
        ("weapon.strategic", "true"),
        ("weapon.blastDamage", "500"),
        ("weapon.pierceDamage", "700"),
        ("weapon.pK", "1000"),
        ("weapon.costPerRound", "28"));

    private static List<KeyValuePair<string, string>> MissileStrategicNuke() => Pairs(
        ("definition.mass", "400"),
        ("definition.value", "28"),
        ("definition.length", "2.7"),
        ("definition.width", "0.5"),
        ("definition.height", "0.5"));

    private static List<KeyValuePair<string, string>> GunTune() => Pairs(
        ("weapon.pierceDamage", "220"),
        ("weapon.blastDamage", "0.05"));

    private static List<KeyValuePair<string, string>> Pairs(params (string Path, string Value)[] pairs) =>
        pairs.Select(p => new KeyValuePair<string, string>(p.Path, p.Value)).ToList();

    // ------------------------------------------------------------------ stat groups

    /// <summary>Stat groups built from fields that actually exist on the open entry.</summary>
    public IReadOnlyList<WorkshopFieldGroup> StatGroups(WorkshopDocument document)
    {
        var groups = new List<WorkshopFieldGroup>();
        if (document == null) return groups;

        if (IsWeapon(document))
        {
            var warhead = new WorkshopFieldGroup
            {
                Title = "Warhead and damage",
                Description = "WeaponInfo fields. For bomb and missile mounts the actual ordnance may also use the linked MissileDefinition; that link is unverified in game."
            };
            Add(warhead, document, "weapon.blastDamage", "Blast damage", "WeaponInfo.blastDamage");
            Add(warhead, document, "weapon.pierceDamage", "Pierce damage", "WeaponInfo.pierceDamage");
            Add(warhead, document, "weapon.nuclear", "Nuclear weapon", "True on the 14 nuclear weapon mounts in the 0.35.4 catalog; false on conventional weapons.");
            Add(warhead, document, "weapon.strategic", "Strategic weapon", "True on the five GPO-N (250kt) strategic bomb mounts in the 0.35.4 catalog.");
            Add(warhead, document, "weapon.pK", "pK", "WeaponInfo.pK");
            Add(warhead, document, "weapon.armorTierEffectiveness", "Armor tier effectiveness", "WeaponInfo.armorTierEffectiveness");
            Add(warhead, document, "weapon.airburstHeight", "Airburst height", "WeaponInfo.airburstHeight");
            Add(warhead, document, "weapon.effectiveness.antiAir", "Effectiveness: anti-air", "WeaponInfo.effectiveness.antiAir");
            Add(warhead, document, "weapon.effectiveness.antiMissile", "Effectiveness: anti-missile", "WeaponInfo.effectiveness.antiMissile");
            Add(warhead, document, "weapon.effectiveness.antiRadar", "Effectiveness: anti-radar", "WeaponInfo.effectiveness.antiRadar");
            Add(warhead, document, "weapon.effectiveness.antiSurface", "Effectiveness: anti-surface", "WeaponInfo.effectiveness.antiSurface");
            Add(warhead, document, "weapon.bomb", "Bomb flag", "WeaponInfo.bomb");
            Add(warhead, document, "weapon.missile", "Missile flag", "WeaponInfo.missile");
            Add(warhead, document, "weapon.glideBomb", "Glide bomb flag", "WeaponInfo.glideBomb");
            Add(warhead, document, "weapon.laserGuided", "Laser guided flag", "WeaponInfo.laserGuided");
            Add(warhead, document, "weapon.gun", "Gun flag", "WeaponInfo.gun. True on gun-type mounts such as Gunpod12.7mm.");
            Add(warhead, document, "weapon.energy", "Energy flag", "WeaponInfo.energy");
            Add(warhead, document, "weapon.jammer", "Jammer flag", "WeaponInfo.jammer");
            Add(warhead, document, "weapon.overHorizon", "Over-horizon flag", "WeaponInfo.overHorizon");
            if (warhead.Fields.Count > 0) groups.Add(warhead);

            var guidance = new WorkshopFieldGroup
            {
                Title = "Guidance and flight",
                Description = "WeaponInfo targeting, launch and flight fields. No physical units are assumed here."
            };
            Add(guidance, document, "weapon.targetRequirements.maxRange", "Target max range", "WeaponInfo.targetRequirements.maxRange");
            Add(guidance, document, "weapon.maxRange", "Max range", "WeaponInfo.maxRange (flat range field when the scanned entry has it)");
            Add(guidance, document, "weapon.targetRequirements.minRange", "Target min range", "WeaponInfo.targetRequirements.minRange");
            Add(guidance, document, "weapon.targetRequirements.minAltitude", "Target min altitude", "WeaponInfo.targetRequirements.minAltitude");
            Add(guidance, document, "weapon.targetRequirements.maxAltitude", "Target max altitude", "WeaponInfo.targetRequirements.maxAltitude");
            Add(guidance, document, "weapon.targetRequirements.maxSpeed", "Target max speed", "WeaponInfo.targetRequirements.maxSpeed");
            Add(guidance, document, "weapon.targetRequirements.minAlignment", "Target min alignment", "WeaponInfo.targetRequirements.minAlignment");
            Add(guidance, document, "weapon.targetRequirements.minOwnerSpeed", "Owner min speed", "WeaponInfo.targetRequirements.minOwnerSpeed");
            Add(guidance, document, "weapon.targetRequirements.lineOfSight", "Requires line of sight", "WeaponInfo.targetRequirements.lineOfSight");
            Add(guidance, document, "weapon.maxSpeed", "Max speed", "WeaponInfo.maxSpeed");
            Add(guidance, document, "weapon.muzzleVelocity", "Muzzle velocity", "WeaponInfo.muzzleVelocity");
            Add(guidance, document, "weapon.fireInterval", "Fire interval", "WeaponInfo.fireInterval");
            Add(guidance, document, "weapon.dragCoef", "Drag coefficient", "WeaponInfo.dragCoef");
            Add(guidance, document, "weapon.gravMult", "Gravity multiplier", "WeaponInfo.gravMult");
            Add(guidance, document, "weapon.visibilityWhenFired", "Visibility when fired", "WeaponInfo.visibilityWhenFired");
            Add(guidance, document, "weapon.useWeaponDoors", "Use weapon doors", "WeaponInfo.useWeaponDoors");
            Add(guidance, document, "weapon.boresight", "Boresight", "WeaponInfo.boresight");
            if (guidance.Fields.Count > 0) groups.Add(guidance);

            var mass = new WorkshopFieldGroup
            {
                Title = "Mount, mass and cost",
                Description = "WeaponMount and WeaponInfo mass, ammunition and cost fields."
            };
            Add(mass, document, "mount.ammo", "Ammunition", "WeaponMount.ammo");
            Add(mass, document, "mount.mass", "Mount mass", "WeaponMount.mass");
            Add(mass, document, "mount.emptyMass", "Empty mount mass", "WeaponMount.emptyMass");
            Add(mass, document, "mount.drag", "Mount drag", "WeaponMount.drag");
            Add(mass, document, "mount.emptyDrag", "Empty mount drag", "WeaponMount.emptyDrag");
            Add(mass, document, "mount.rCS", "Mount RCS", "WeaponMount.rCS");
            Add(mass, document, "mount.emptyRCS", "Empty mount RCS", "WeaponMount.emptyRCS");
            Add(mass, document, "mount.emptyCost", "Empty mount cost", "WeaponMount.emptyCost");
            Add(mass, document, "mount.gunAmmo", "Gun ammunition", "WeaponMount.gunAmmo");
            Add(mass, document, "mount.missileBay", "Missile bay", "WeaponMount.missileBay");
            Add(mass, document, "weapon.massPerRound", "Mass per round", "WeaponInfo.massPerRound");
            Add(mass, document, "weapon.costPerRound", "Cost per round", "WeaponInfo.costPerRound");
            if (mass.Fields.Count > 0) groups.Add(mass);

            var identity = new WorkshopFieldGroup
            {
                Title = "Identity",
                Description = "Read-only identity and display fields. Use Apply key/name in the entry bar to rename a new entry."
            };
            Add(identity, document, "mount.jsonKey", "Mount key", "Identity field; loaders look up this key.", true);
            Add(identity, document, "mount.mountName", "Mount name", "Display name.", true);
            Add(identity, document, "weapon.weaponName", "Weapon name", "Display name.", true);
            Add(identity, document, "weapon.shortName", "Short name", "Display name.", true);
            Add(identity, document, "weapon.description", "Weapon description", "Description text.", true);
            Add(identity, document, "mount.description", "Mount description", "Description text.", true);
            if (identity.Fields.Count > 0) groups.Add(identity);
            AddOrdnanceGroup(groups, document);
            return groups;
        }

        // MissileDefinition entries only hold unit/definition fields. They do not carry blastDamage,
        // pierceDamage or nuclear flags in the 0.35.4 catalog.
        // MissileDefinition has no warhead scalar fields in the 0.35.4 catalog (damage lives on the prefab's Missile
        // component and the matching weapon entry), so do not add an empty Warhead group here.

        var stats = new WorkshopFieldGroup
        {
            Title = "Mass, size and cost",
            Description = "MissileDefinition fields from the game catalog. No physical units are assumed here."
        };
        Add(stats, document, "definition.mass", "Mass", "MissileDefinition.mass");
        Add(stats, document, "definition.value", "Value", "MissileDefinition.value");
        Add(stats, document, "definition.length", "Length", "MissileDefinition.length");
        Add(stats, document, "definition.width", "Width", "MissileDefinition.width");
        Add(stats, document, "definition.height", "Height", "MissileDefinition.height");
        Add(stats, document, "definition.armorTier", "Armor tier", "MissileDefinition.armorTier");
        Add(stats, document, "definition.impactTolerance", "Impact tolerance", "MissileDefinition.impactTolerance");
        Add(stats, document, "definition.damageTolerance", "Damage tolerance", "MissileDefinition.damageTolerance");
        Add(stats, document, "definition.captureCapacity", "Capture capacity", "MissileDefinition.captureCapacity");
        if (stats.Fields.Count > 0) groups.Add(stats);

        var roles = new WorkshopFieldGroup
        {
            Title = "Signatures and roles",
            Description = "Identity flags and sensor values of the missile definition."
        };
        Add(roles, document, "definition.typeIdentity.air", "Type: air", "MissileDefinition.typeIdentity.air");
        Add(roles, document, "definition.typeIdentity.missile", "Type: missile", "MissileDefinition.typeIdentity.missile");
        Add(roles, document, "definition.typeIdentity.surface", "Type: surface", "MissileDefinition.typeIdentity.surface");
        Add(roles, document, "definition.typeIdentity.radar", "Type: radar", "MissileDefinition.typeIdentity.radar");
        Add(roles, document, "definition.typeIdentity.strategic", "Type: strategic", "MissileDefinition.typeIdentity.strategic. False on the three nuclear missile definitions in the 0.35.4 catalog.");
        Add(roles, document, "definition.roleIdentity.antiAir", "Role: anti-air", "MissileDefinition.roleIdentity.antiAir");
        Add(roles, document, "definition.roleIdentity.antiMissile", "Role: anti-missile", "MissileDefinition.roleIdentity.antiMissile");
        Add(roles, document, "definition.roleIdentity.antiRadar", "Role: anti-radar", "MissileDefinition.roleIdentity.antiRadar");
        Add(roles, document, "definition.roleIdentity.antiSurface", "Role: anti-surface", "MissileDefinition.roleIdentity.antiSurface");
        Add(roles, document, "definition.radarSize", "Radar size", "MissileDefinition.radarSize");
        Add(roles, document, "definition.visibleRange", "Visible range", "MissileDefinition.visibleRange");
        Add(roles, document, "definition.iconRange", "Icon range", "MissileDefinition.iconRange");
        Add(roles, document, "definition.iconSize", "Icon size", "MissileDefinition.iconSize");
        Add(roles, document, "definition.mapIconSize", "Map icon size", "MissileDefinition.mapIconSize");
        if (roles.Fields.Count > 0) groups.Add(roles);

        var missileIdentity = new WorkshopFieldGroup
        {
            Title = "Identity",
            Description = "Read-only identity and display fields. Use Apply key/name in the entry bar to rename a new entry."
        };
        Add(missileIdentity, document, "definition.jsonKey", "Definition key", "Identity field; loaders look up this key.", true);
        Add(missileIdentity, document, "definition.unitName", "Unit name", "Display name.", true);
        Add(missileIdentity, document, "definition.code", "Code", "Display code.", true);
        Add(missileIdentity, document, "definition.bogeyName", "Bogey name", "Display name.", true);
        Add(missileIdentity, document, "definition.description", "Description", "Description text.", true);
        Add(missileIdentity, document, "definition.workshopTag", "Workshop tag", "Workshop tag.", true);
        if (missileIdentity.Fields.Count > 0) groups.Add(missileIdentity);
        AddOrdnanceGroup(groups, document);
        return groups;
    }

    /// <summary>
    /// Real prefab warhead values. The game reads Missile.blastYield (kg TNT) and Missile.pierceDamage from the
    /// projectile prefab, not from WeaponInfo.blastDamage/pierceDamage. These virtual fields are stored in the
    /// workshop scene asset and applied by the loader to cloned projectile prefabs. Unverified in game.
    /// </summary>
    private static void AddOrdnanceGroup(List<WorkshopFieldGroup> groups, WorkshopDocument document)
    {
        if (document == null) return;
        var gun = string.Equals(document.Entry.Kind, XenKinds.Weapon, StringComparison.Ordinal) &&
                  string.Equals(document.FieldValue("weapon.gun"), "true", StringComparison.OrdinalIgnoreCase);
        if (gun) return;
        var group = new WorkshopFieldGroup
        {
            Title = "Real prefab warhead (3D workshop)",
            Description = "Optional real Missile.blastYield (kg TNT) and Missile.pierceDamage on cloned projectile prefabs. Leave empty or 0 to keep the base prefab value. WeaponInfo.blastDamage/pierceDamage above are display values and do not change explosion yield. Not verified in game."
        };
        group.Fields.Add(new WorkshopField
        {
            Path = WorkshopDocument.OrdnanceBlastYieldField,
            Label = "Blast yield (kg TNT)",
            Value = document.FieldValue(WorkshopDocument.OrdnanceBlastYieldField),
            Hint = "Real Missile.blastYield on the cloned projectile prefab. Examples from 0.35.4: 1.5 kt = 1500000, 20 kt = 20000000, 250 kt = 250000000. Empty keeps the base prefab value."
        });
        group.Fields.Add(new WorkshopField
        {
            Path = WorkshopDocument.OrdnancePierceDamageField,
            Label = "Pierce damage (prefab)",
            Value = document.FieldValue(WorkshopDocument.OrdnancePierceDamageField),
            Hint = "Real Missile.pierceDamage on the cloned projectile prefab. Empty keeps the base prefab value."
        });
        groups.Add(group);
    }

    private static void Add(WorkshopFieldGroup group, WorkshopDocument document, string path, string label, string hint = "", bool readOnly = false)
    {
        if (!document.TryGetField(path, out var value)) return;
        group.Fields.Add(new WorkshopField
        {
            Path = path,
            Label = label,
            Value = value,
            Hint = hint,
            IsReadOnly = readOnly
        });
    }

    // ------------------------------------------------------------------ parts and scene

    /// <summary>Part and hardpoint templates for the parts view.</summary>
    public IReadOnlyList<WorkshopPartTemplate> Parts(WorkshopDocument document)
    {
        var parts = new List<WorkshopPartTemplate>
        {
            new()
            {
                Id = "body", Label = "Body", PartType = "body", DefaultMaterial = "Main",
                Description = "Main ordnance body (roughly 1.2 m long at the default scale).",
                X = 0, Y = 0, Z = 0, ScaleX = 0.3f, ScaleY = 0.3f, ScaleZ = 1.2f
            },
            new()
            {
                Id = "warhead", Label = "Warhead", PartType = "warhead", DefaultMaterial = "Warhead",
                Description = "Nose warhead section.",
                X = 0, Y = 0, Z = 0.65f, ScaleX = 0.3f, ScaleY = 0.3f, ScaleZ = 0.35f
            },
            new()
            {
                Id = "fins", Label = "Tail fins", PartType = "fin", DefaultMaterial = "Fins",
                Description = "Tail fin assembly.",
                X = 0, Y = 0, Z = -0.85f, ScaleX = 0.55f, ScaleY = 0.55f, ScaleZ = 0.2f
            },
            new()
            {
                Id = "seeker", Label = "Seeker", PartType = "seeker", DefaultMaterial = "Seeker",
                Description = "Seeker or guidance head at the nose.",
                X = 0, Y = 0, Z = 0.9f, ScaleX = 0.22f, ScaleY = 0.22f, ScaleZ = 0.2f
            },
            new()
            {
                Id = "motor", Label = "Motor / booster", PartType = "motor", DefaultMaterial = "Metal",
                Description = "Rocket motor or booster section.",
                X = 0, Y = 0, Z = -0.25f, ScaleX = 0.28f, ScaleY = 0.28f, ScaleZ = 0.6f
            },
            new()
            {
                Id = "pylon", Label = "Pylon attachment", PartType = "pylon", DefaultMaterial = "Pylon",
                Description = "Pylon or rack attachment above the body.",
                X = 0, Y = 0.35f, Z = 0, ScaleX = 0.12f, ScaleY = 0.3f, ScaleZ = 0.5f
            },
            new()
            {
                Id = "hardpoint", Label = "Hardpoint mount marker", PartType = "hardpoint", DefaultMaterial = "Pylon",
                Description = "Marker for a hardpoint attachment point; link it to an aircraft in the hardpoint view.",
                X = 0, Y = 0.5f, Z = 0, ScaleX = 0.15f, ScaleY = 0.15f, ScaleZ = 0.15f
            }
        };

        if (IsNuclear(document))
        {
            parts.Add(new WorkshopPartTemplate
            {
                Id = "nuke_core", Label = "Nuclear core / fat body", PartType = "nuke", DefaultMaterial = "Nuke",
                Description = "Distinct fat nuclear core body for nuclear ordnance.",
                X = 0, Y = 0, Z = 0, ScaleX = 0.5f, ScaleY = 0.5f, ScaleZ = 1.25f
            });
        }
        return parts;
    }

    /// <summary>
    /// Seeds default material colours, mesh name, parts and explicit hardpoint markers.
    /// Existing parts and colours are kept so reopening an entry does not erase edits.
    /// </summary>
    public void PrepareScene(WorkshopDocument document)
    {
        if (document == null || document.Scene == null) return;
        var scene = document.Scene;
        var nuke = IsNuclear(document);

        foreach (var pair in DefaultColors)
        {
            if (nuke || !string.Equals(pair.Key, "Nuke", StringComparison.OrdinalIgnoreCase))
            {
                if (!scene.MaterialColors.ContainsKey(pair.Key)) scene.MaterialColors[pair.Key] = pair.Value;
            }
        }

        if (string.IsNullOrWhiteSpace(scene.MeshName))
            scene.MeshName = string.IsNullOrWhiteSpace(document.Entry.BasedOn) ? document.Entry.Key : document.Entry.BasedOn;

        if (scene.Parts.Count == 0)
        {
            foreach (var template in Parts(document))
            {
                if (string.Equals(template.Id, "hardpoint", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(template.Id, "nuke_core", StringComparison.OrdinalIgnoreCase) && !nuke) continue;
                scene.Parts.Add(new WorkshopPart
                {
                    Id = template.Id,
                    Label = template.Label,
                    PartType = template.PartType,
                    X = template.X,
                    Y = template.Y,
                    Z = template.Z,
                    ScaleX = template.ScaleX,
                    ScaleY = template.ScaleY,
                    ScaleZ = template.ScaleZ,
                    MaterialSlot = template.DefaultMaterial,
                    Visible = true,
                    Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                });
            }
        }

        // Explicit hardpoint targets become markers in the hardpoint view. Automatic placement
        // (autoHardpoints) is not an explicit aircraft and is described in validation instead.
        if (scene.Hardpoints.Count == 0)
        {
            var targets = document.Entry.Integration?.Hardpoints ?? new List<XenHardpointTarget>();
            foreach (var target in targets)
            {
                if (target == null || string.IsNullOrWhiteSpace(target.Aircraft) || target.Indices == null) continue;
                foreach (var index in target.Indices)
                {
                    if (index < 0) continue;
                    scene.Hardpoints.Add(new WorkshopHardpoint
                    {
                        Name = $"{target.Aircraft} hardpoint {index}",
                        AircraftKey = target.Aircraft,
                        WeaponKey = document.Entry.Key,
                        Index = index,
                        X = 0,
                        Y = 0,
                        Z = 0
                    });
                }
            }
        }
    }

    // ------------------------------------------------------------------ validation

    /// <summary>Checks for common mistakes. These are workshop guidance checks; the loader uses the same package data.</summary>
    public IReadOnlyList<WorkshopIssue> Validate(WorkshopDocument document)
    {
        var issues = new List<WorkshopIssue>();
        if (document == null) return issues;
        var entry = document.Entry;
        var weapon = IsWeapon(document);
        var nuke = IsNuclear(document);

        // Fields that are not in the base entry's catalog value set may not be found on the game object.
        if (entry.BaseValues != null && entry.BaseValues.Count > 0)
        {
            foreach (var key in entry.Values.Keys)
            {
                if (entry.BaseValues.ContainsKey(key)) continue;
                issues.Add(Warning("ordnance.field.unknown", $"Field '{key}' is not in the base entry's value set; the loader may not find it on the game object."));
            }
        }

        if (nuke && weapon)
        {
            var hasFlag = HasField(document, "weapon.nuclear");
            var flagOn = IsTrue(document.FieldValue("weapon.nuclear"));
            if (hasFlag && !flagOn)
            {
                if (entry.IsNew)
                    issues.Add(Error("ordnance.nuke.flag", "A new nuclear weapon must have weapon.nuclear=true."));
                else
                    issues.Add(Warning("ordnance.nuke.flag.override", "This nuclear parent entry has weapon.nuclear=false; the result is a conventional weapon."));
            }

            if (TryDouble(document.FieldValue("weapon.blastDamage"), out var blast))
            {
                if (blast <= 0)
                    issues.Add(Warning("ordnance.nuke.blast", "Nuclear weapon blastDamage is 0 or less."));
                else if (TryDouble(document.BaseFieldValue("weapon.blastDamage"), out var baseBlast) && baseBlast > 0 && blast <= baseBlast
                         && (entry.IsNew || entry.IsModified("weapon.blastDamage")))
                    issues.Add(Warning("ordnance.nuke.blast.base", $"Nuclear weapon blastDamage ({blast.ToString(CultureInfo.InvariantCulture)}) is not greater than the base value ({baseBlast.ToString(CultureInfo.InvariantCulture)})."));
            }
        }
        else if (nuke && !weapon)
        {
            issues.Add(Warning("ordnance.nuke.definitionOnly", "MissileDefinition entries have no weapon.nuclear field in 0.35.4. Clone or edit the matching weapon entry to carry the nuclear flag."));
        }

        if (weapon)
        {
            if (TryDouble(document.FieldValue("mount.ammo"), out var ammo) && ammo <= 0)
                issues.Add(Warning("ordnance.weapon.ammo", "mount.ammo is 0 or less; the mount cannot carry ammunition in a loadout."));

            if (entry.IsNew)
            {
                var explicitTargets = (entry.Integration?.Hardpoints ?? new List<XenHardpointTarget>())
                    .Where(h => h != null && !string.IsNullOrWhiteSpace(h.Aircraft))
                    .Sum(h => h.Indices?.Count ?? 0);
                if ((entry.Integration?.AutoHardpoints ?? true) == false && explicitTargets == 0)
                    issues.Add(Warning("ordnance.hardpoints.none", "autoHardpoints is off and no explicit hardpoint targets are set; this new weapon will not be added to any aircraft loadout."));
                else if (explicitTargets > 0 && (entry.Integration?.AutoHardpoints ?? true))
                    issues.Add(Warning("ordnance.hardpoints.redundant", "autoHardpoints is on and explicit hardpoint targets are also set. Disable autoHardpoints if you only want the explicit targets."));
            }
        }
        else
        {
            if (TryDouble(document.FieldValue("definition.mass"), out var mass) && mass <= 0)
                issues.Add(Warning("ordnance.missile.mass", "definition.mass is 0 or less."));
        }

        if (entry.IsOverride && HasEditedScene(document, nuke))
        {
            issues.Add(Warning("ordnance.override.scene", "Scene parts, material colours and imported meshes are stored as workshop assets and are preview data for an override of a vanilla entry. Clone as new to register a new model."));
        }

        if (document.Scene != null)
        {
            if (document.Scene.Mesh != null && document.Scene.Mesh.IsEmpty)
                issues.Add(Warning("ordnance.mesh.empty", "No mesh is loaded in the 3D view yet. Open the base model or import an OBJ file to see geometry."));

            foreach (var part in document.Scene.Parts.Where(p => p != null))
            {
                if (!string.IsNullOrWhiteSpace(part.MaterialSlot) && !document.Scene.MaterialColors.ContainsKey(part.MaterialSlot))
                    issues.Add(Warning("ordnance.material.missing", $"Part '{part.Id}' uses material slot '{part.MaterialSlot}', which has no colour in the scene."));
            }
        }

        return issues;
    }

    private static bool HasEditedScene(WorkshopDocument document, bool nuke)
    {
        var scene = document.Scene;
        if (scene == null) return false;
        if (scene.Mesh != null && !string.IsNullOrWhiteSpace(scene.Mesh.Source)
            && string.Equals(scene.Mesh.Source, "obj-import", StringComparison.OrdinalIgnoreCase)) return true;
        var expectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "body", "warhead", "fins", "seeker", "motor", "pylon" };
        if (nuke) expectedIds.Add("nuke_core");
        if (scene.Parts.Count != expectedIds.Count || scene.Parts.Any(p => !expectedIds.Contains(p.Id))) return true;
        foreach (var pair in DefaultColors)
        {
            if (string.Equals(pair.Key, "Nuke", StringComparison.OrdinalIgnoreCase) && !nuke) continue;
            if (scene.MaterialColors.TryGetValue(pair.Key, out var value) && !string.Equals(value, pair.Value, StringComparison.OrdinalIgnoreCase)) return true;
        }
        foreach (var key in scene.MaterialColors.Keys)
            if (!DefaultColors.ContainsKey(key)) return true;
        return false;
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsWeapon(WorkshopDocument document) =>
        string.Equals(document.Entry?.Kind, XenKinds.Weapon, StringComparison.OrdinalIgnoreCase);

    private static bool IsGun(WorkshopDocument document) =>
        IsTrue(document.FieldValue("weapon.gun"));

    /// <summary>True when the entry is nuclear by content type, by key/name, or by its weapon.nuclear field.</summary>
    private static bool IsNuclear(WorkshopDocument document)
    {
        if (document.ContentType == WorkshopContentType.Nuke) return true;
        if (IsTrue(document.FieldValue("weapon.nuclear"))) return true;
        var baseKey = document.BaseEntry?.Key ?? document.Entry?.BasedOn ?? string.Empty;
        var key = document.Entry?.Key ?? string.Empty;
        var name = document.Entry?.Name ?? string.Empty;
        return baseKey.Contains("nuke", StringComparison.OrdinalIgnoreCase) || baseKey.Contains("nuclear", StringComparison.OrdinalIgnoreCase)
            || key.Contains("nuke", StringComparison.OrdinalIgnoreCase) || key.Contains("nuclear", StringComparison.OrdinalIgnoreCase)
            || name.Contains("nuke", StringComparison.OrdinalIgnoreCase) || name.Contains("nuclear", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasField(WorkshopDocument document, string path) =>
        document.Entry.BaseValues.ContainsKey(path)
        || document.Entry.Values.ContainsKey(path)
        || (document.BaseEntry != null && document.BaseEntry.Values.ContainsKey(path));

    private static bool IsTrue(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        return string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) || trimmed == "1";
    }

    private static bool TryDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static WorkshopIssue Warning(string code, string message) => new() { IsError = false, Code = code, Message = message };

    private static WorkshopIssue Error(string code, string message) => new() { IsError = true, Code = code, Message = message };
}
