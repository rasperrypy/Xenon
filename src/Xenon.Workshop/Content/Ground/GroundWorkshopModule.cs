using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Xenon.Workshop.Content.Ground;

/// <summary>
/// Workshop module for ground vehicles (cars, trucks, APCs, air-defence vehicles and armour).
/// All gameplay values are real <c>VehicleDefinition</c> fields read from the installed 0.35.4 catalog.
/// Scene coordinates use the Unity-style convention: X = right (width), Y = up, Z = forward (length).
/// </summary>
public sealed class GroundWorkshopModule : IWorkshopModule
{
    public const string ModuleId = "ground";

    private const float DefaultLength = 7.2f;
    private const float DefaultWidth = 3.1f;
    private const float DefaultHeight = 2.5f;

    private static readonly (string Name, string Hex)[] DefaultPalette =
    {
        ("Main", "#4E5D46"),
        ("Camo", "#2F3B2E"),
        ("Glass", "#263842"),
        ("Rubber", "#1A1C1E"),
        ("Metal", "#6B7076")
    };

    private static readonly string[] DefaultPartIds =
    {
        "hull", "wheels-6x6", "turret", "engine-deck", "antenna", "weapon-mount", "roof-cargo", "vision-blocks"
    };

    public string Id => ModuleId;
    public string Title => "Ground vehicles / Cars";
    public string Summary =>
        "Ground vehicles (cars, trucks, APCs, air-defence vehicles and armour). Edit mass, armour tier, " +
        "capture capacity and role weights, then place hull, wheel, turret, engine and attachment parts. " +
        "Scene axes: X = right/width, Y = up, Z = forward/length.";
    public WorkshopContentType Type => WorkshopContentType.Car;
    public bool Supports(WorkshopContentType type) => type == WorkshopContentType.Car;

    // ------------------------------------------------------------------ presets

    private sealed class PresetDefinition
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public (string Field, string Value)[] Fields { get; init; } = Array.Empty<(string, string)>();
    }

    private static readonly PresetDefinition[] PresetDefinitions =
    {
        new()
        {
            Id = "light-scout",
            Name = "Light scout / recon truck",
            Description = "Light, air-mobile scout: mass 6500, armour tier 2, damage tolerance 0.4, impact tolerance 100, " +
                          "capture capacity 4, capture strength 4, manpower 4, value 0.75, can be sling-loaded, " +
                          "visible range 4500, role weights anti-air 0.2 / anti-missile 0.1 / anti-surface 0.3. " +
                          "Field values are in the range of the LCV45 and MSV MRAP in the 0.35.4 catalog, adjusted for a lighter scout. " +
                          "Fields that are not present on the entry are skipped.",
            Fields = new[]
            {
                ("definition.mass", "6500"),
                ("definition.armorTier", "2"),
                ("definition.damageTolerance", "0.4"),
                ("definition.impactTolerance", "100"),
                ("definition.captureCapacity", "4"),
                ("definition.captureStrength", "4"),
                ("definition.manpower", "4"),
                ("definition.value", "0.75"),
                ("definition.canSlingLoad", "true"),
                ("definition.visibleRange", "4500"),
                ("definition.roleIdentity.antiAir", "0.2"),
                ("definition.roleIdentity.antiMissile", "0.1"),
                ("definition.roleIdentity.antiRadar", "0"),
                ("definition.roleIdentity.antiSurface", "0.3")
            }
        },
        new()
        {
            Id = "apc",
            Name = "Armoured personnel carrier (APC)",
            Description = "Protected troop carrier: mass 19500, armour tier 3, damage tolerance 1, impact tolerance 100, " +
                          "capture capacity 8, capture strength 12, manpower 12, value 1.3, can be sling-loaded, " +
                          "visible range 5000, role weights anti-air 0.15 / anti-missile 0 / anti-surface 0.399. " +
                          "Values follow the AFV6 APC in the 0.35.4 catalog. Fields that are not present on the entry are skipped.",
            Fields = new[]
            {
                ("definition.mass", "19500"),
                ("definition.armorTier", "3"),
                ("definition.damageTolerance", "1"),
                ("definition.impactTolerance", "100"),
                ("definition.captureCapacity", "8"),
                ("definition.captureStrength", "12"),
                ("definition.manpower", "12"),
                ("definition.value", "1.3"),
                ("definition.canSlingLoad", "true"),
                ("definition.visibleRange", "5000"),
                ("definition.roleIdentity.antiAir", "0.15"),
                ("definition.roleIdentity.antiMissile", "0"),
                ("definition.roleIdentity.antiRadar", "0"),
                ("definition.roleIdentity.antiSurface", "0.399")
            }
        },
        new()
        {
            Id = "air-defence",
            Name = "Air-defence / heavy",
            Description = "Air-defence or heavy weapon carrier: mass 30000, armour tier 3, damage tolerance 1, impact tolerance 50, " +
                          "capture capacity 4, capture strength 3, manpower 3, value 7.5, cannot be sling-loaded, " +
                          "visible range 5500, role weights anti-air 0.741 / anti-missile 0.651 / anti-surface 0. " +
                          "Values follow the AFV8 Mobile Air Defense in the 0.35.4 catalog. Fields that are not present on the entry are skipped.",
            Fields = new[]
            {
                ("definition.mass", "30000"),
                ("definition.armorTier", "3"),
                ("definition.damageTolerance", "1"),
                ("definition.impactTolerance", "50"),
                ("definition.captureCapacity", "4"),
                ("definition.captureStrength", "3"),
                ("definition.manpower", "3"),
                ("definition.value", "7.5"),
                ("definition.canSlingLoad", "false"),
                ("definition.visibleRange", "5500"),
                ("definition.roleIdentity.antiAir", "0.741"),
                ("definition.roleIdentity.antiMissile", "0.651"),
                ("definition.roleIdentity.antiRadar", "0"),
                ("definition.roleIdentity.antiSurface", "0")
            }
        },
        new()
        {
            Id = "main-battle-tank",
            Name = "Main battle tank",
            Description = "Heavy armour: mass 55000, armour tier 6, damage tolerance 3, impact tolerance 50, " +
                          "capture capacity 2, capture strength 3, manpower 3, value 15.3, cannot be sling-loaded, " +
                          "visible range 6500, role weights anti-air 0.2 / anti-missile 0.1 / anti-surface 0.7. " +
                          "Armour, value and role figures follow the MBT and MBT1 in the 0.35.4 catalog; both scan with mass 0, " +
                          "so this preset sets mass to 55000. Fields that are not present on the entry are skipped.",
            Fields = new[]
            {
                ("definition.mass", "55000"),
                ("definition.armorTier", "6"),
                ("definition.damageTolerance", "3"),
                ("definition.impactTolerance", "50"),
                ("definition.captureCapacity", "2"),
                ("definition.captureStrength", "3"),
                ("definition.manpower", "3"),
                ("definition.value", "15.3"),
                ("definition.canSlingLoad", "false"),
                ("definition.visibleRange", "6500"),
                ("definition.roleIdentity.antiAir", "0.2"),
                ("definition.roleIdentity.antiMissile", "0.1"),
                ("definition.roleIdentity.antiRadar", "0"),
                ("definition.roleIdentity.antiSurface", "0.7")
            }
        }
    };

    public IReadOnlyList<WorkshopPreset> Presets(WorkshopDocument document)
    {
        return PresetDefinitions
            .Select(p => new WorkshopPreset { Id = p.Id, Name = p.Name, Description = p.Description })
            .ToList();
    }

    public void ApplyPreset(WorkshopDocument document, string presetId, out string message)
    {
        if (document == null)
        {
            message = "No ground vehicle document is open.";
            return;
        }

        var preset = PresetDefinitions.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset == null)
        {
            message = $"Unknown ground vehicle preset '{presetId}'.";
            return;
        }

        var applied = new List<string>();
        var skipped = new List<string>();
        foreach (var (field, value) in preset.Fields)
        {
            if (!HasField(document, field))
            {
                skipped.Add(field);
                continue;
            }
            if (document.SetField(field, value, out var error))
                applied.Add(field);
            else
                skipped.Add(field + " (" + error + ")");
        }

        var text = $"Preset '{preset.Name}': changed {applied.Count} field(s)";
        if (applied.Count > 0) text += " (" + string.Join(", ", applied) + ")";
        text += ".";
        if (skipped.Count > 0) text += " Skipped fields not present in this entry: " + string.Join(", ", skipped) + ".";
        message = text;
    }

    // ------------------------------------------------------------------ stat groups

    public IReadOnlyList<WorkshopFieldGroup> StatGroups(WorkshopDocument document)
    {
        var groups = new List<WorkshopFieldGroup>();
        if (document == null) return groups;

        var identity = new WorkshopFieldGroup
        {
            Title = "Identity (read-only)",
            Description = "Game identity fields. Change the key or display name with Rename in the editor."
        };
        AddField(identity, document, "definition.jsonKey", "Game key (jsonKey)", "Unique game key for this vehicle. Read-only here; use the editor's key/name controls.", readOnly: true);
        AddField(identity, document, "definition.unitName", "Unit name", "Name shown in the game's lists. Read-only here; use the editor's name control.", readOnly: true);
        AddField(identity, document, "definition.code", "Code", "Short vehicle code from the game definition (for example APC, MRAP or AA).", readOnly: true);
        AddField(identity, document, "definition.workshopTag", "Workshop tag", "Workshop tag. New entries set this to the display name when the field exists.", readOnly: true);
        AddField(identity, document, "definition.vehicleType", "Vehicle type", "Game enum value. Not interpreted by the scanner, so it stays read-only unless you know the enum.", readOnly: true);
        AddField(identity, document, "definition.bogeyName", "Bogey name", "Asset or pose name used by the vehicle model, when present. Asset-specific, so read-only.", readOnly: true);
        if (identity.Fields.Count > 0) groups.Add(identity);

        var protection = new WorkshopFieldGroup
        {
            Title = "Protection and mobility",
            Description = "Protection, size and visibility values from the game's VehicleDefinition."
        };
        AddField(protection, document, "definition.mass", "Mass", "Positive game mass value. Units are not recorded by the scanner.");
        AddField(protection, document, "definition.armorTier", "Armour tier", "Armour protection tier used by the game's damage model.");
        AddField(protection, document, "definition.damageTolerance", "Damage tolerance", "How much damage the chassis absorbs before destruction (game field).");
        AddField(protection, document, "definition.impactTolerance", "Impact tolerance", "Impact tolerance field (game value).");
        AddField(protection, document, "definition.canSlingLoad", "Can be sling-loaded", "true or false: whether a transport helicopter can carry this vehicle.");
        AddField(protection, document, "definition.length", "Length", "Vehicle length from the game definition. Units are not recorded by the scanner; used for the default scene scale.");
        AddField(protection, document, "definition.width", "Width", "Vehicle width from the game definition. Units are not recorded by the scanner; used for the default scene scale.");
        AddField(protection, document, "definition.height", "Height", "Vehicle height from the game definition. Units are not recorded by the scanner; used for the default scene scale.");
        AddField(protection, document, "definition.visibleRange", "Visible range", "How far the vehicle can be spotted (definition.visibleRange).");
        if (protection.Fields.Count > 0) groups.Add(protection);

        var value = new WorkshopFieldGroup
        {
            Title = "Value, capture and crew",
            Description = "Cost, capture contribution and crew numbers."
        };
        AddField(value, document, "definition.value", "Value", "Vehicle cost value; zero or greater.");
        AddField(value, document, "definition.captureCapacity", "Capture capacity", "Number of occupants used for capturing locations; zero or greater.");
        AddField(value, document, "definition.captureStrength", "Capture strength", "Capture strength value from the game definition; zero or greater.");
        AddField(value, document, "definition.manpower", "Manpower", "Crew or passenger count carried by the vehicle; zero or greater.");
        AddField(value, document, "definition.captureDefense", "Capture defense", "Capture defence bonus value from the game definition.");
        AddField(value, document, "definition.leadershipPriority", "Leadership priority", "Leadership priority field from the game definition.");
        if (value.Fields.Count > 0) groups.Add(value);

        var roles = new WorkshopFieldGroup
        {
            Title = "Role weights",
            Description = "Role weights used by the game's role filters. Values in the 0.35.4 catalog range from 0 to 1."
        };
        AddField(roles, document, "definition.roleIdentity.antiAir", "Anti-air", "Weight between 0 and 1 for the anti-air role.");
        AddField(roles, document, "definition.roleIdentity.antiMissile", "Anti-missile", "Weight between 0 and 1 for the anti-missile role.");
        AddField(roles, document, "definition.roleIdentity.antiRadar", "Anti-radar", "Weight between 0 and 1 for the anti-radar role.");
        AddField(roles, document, "definition.roleIdentity.antiSurface", "Anti-surface", "Weight between 0 and 1 for the anti-surface role.");
        if (roles.Fields.Count > 0) groups.Add(roles);

        var display = new WorkshopFieldGroup
        {
            Title = "Display and editor",
            Description = "Encyclopedia text and editor/icon values."
        };
        AddField(display, document, "definition.description", "Description", "Text shown in the encyclopedia.");
        AddField(display, document, "definition.showInEncyclopedia", "Show in encyclopedia", "true or false.");
        AddField(display, document, "definition.mapIconSize", "Map icon size", "Icon size on the map (game value).");
        AddField(display, document, "definition.iconSize", "Icon size", "Icon size (game value).");
        AddField(display, document, "definition.iconRange", "Icon range", "Icon display range (game value).");
        AddField(display, document, "definition.radarSize", "Radar size", "Radar icon size (game value).");
        AddField(display, document, "definition.spawnOffset.x", "Spawn offset X", "Editor spawn offset X (game value).");
        AddField(display, document, "definition.spawnOffset.y", "Spawn offset Y", "Editor spawn offset Y (game value).");
        AddField(display, document, "definition.spawnOffset.z", "Spawn offset Z", "Editor spawn offset Z (game value).");
        if (display.Fields.Count > 0) groups.Add(display);

        return groups;
    }

    // ------------------------------------------------------------------ parts and hardpoints

    public IReadOnlyList<WorkshopPartTemplate> Parts(WorkshopDocument document)
    {
        return Templates(SizeOf(document));
    }

    public void PrepareScene(WorkshopDocument document)
    {
        if (document == null) return;
        var scene = document.Scene;
        if (scene == null)
        {
            scene = new WorkshopScene();
            document.Scene = scene;
        }
        var size = SizeOf(document);
        var baseKey = document.BaseEntry?.Key ?? document.Entry.BasedOn;
        if (string.IsNullOrWhiteSpace(scene.MeshName))
            scene.MeshName = string.IsNullOrWhiteSpace(baseKey) ? (document.Entry.Key ?? "vehicle") : baseKey;

        if (scene.Mesh.IsEmpty && (string.IsNullOrWhiteSpace(scene.MeshDescription) || scene.MeshDescription == "No mesh loaded."))
            scene.MeshDescription = "No scanned mesh loaded yet. The 3D view shows the vehicle parts and hardpoint markers.";

        if (scene.MaterialColors == null) scene.MaterialColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, hex) in DefaultPalette)
        {
            if (!scene.MaterialColors.ContainsKey(name)) scene.MaterialColors[name] = hex;
        }

        if (scene.Parts == null) scene.Parts = new List<WorkshopPart>();
        if (scene.Parts.Count == 0)
        {
            foreach (var part in CreateDefaultParts(size)) scene.Parts.Add(part);
        }

        if (scene.Hardpoints == null) scene.Hardpoints = new List<WorkshopHardpoint>();
        if (scene.Hardpoints.Count == 0)
        {
            foreach (var hardpoint in CreateDefaultHardpoints(size)) scene.Hardpoints.Add(hardpoint);
        }
    }

    private static List<WorkshopPartTemplate> Templates(VehicleSize size)
    {
        var l = size.Length;
        var w = size.Width;
        var h = size.Height;
        return new List<WorkshopPartTemplate>
        {
            new()
            {
                Id = "hull", Label = "Hull", PartType = "hull", DefaultMaterial = "Main",
                Description = "Main armoured body. Default scale follows the entry's length, width and height.",
                X = 0, Y = h * 0.42f, Z = 0, ScaleX = w * 0.9f, ScaleY = h * 0.5f, ScaleZ = l
            },
            new()
            {
                Id = "wheels-6x6", Label = "Wheels (6x6)", PartType = "wheel", DefaultMaterial = "Rubber",
                Description = "Six wheels: three axles per side along Z (length). Hide this part and add single wheels or tracks for a 4x4, 8x8 or tracked layout.",
                X = 0, Y = h * 0.24f, Z = 0, ScaleX = w, ScaleY = h * 0.48f, ScaleZ = l * 0.82f
            },
            new()
            {
                Id = "single-wheel", Label = "Single wheel", PartType = "wheel", DefaultMaterial = "Rubber",
                Description = "One wheel placed at the front-left corner. Copy it to the other corners or axles as needed.",
                X = -w * 0.5f, Y = h * 0.24f, Z = l * 0.33f, ScaleX = h * 0.22f, ScaleY = h * 0.5f, ScaleZ = h * 0.5f
            },
            new()
            {
                Id = "tracks", Label = "Tracks (tracked chassis)", PartType = "wheel", DefaultMaterial = "Metal",
                Description = "Tracked running gear alternative to wheels for tanks and tracked gun vehicles.",
                X = 0, Y = h * 0.24f, Z = 0, ScaleX = w, ScaleY = h * 0.48f, ScaleZ = l * 0.9f
            },
            new()
            {
                Id = "turret", Label = "Turret", PartType = "turret", DefaultMaterial = "Main",
                Description = "Roof turret or remote weapon station. The default turret hardpoint marker sits above it.",
                X = 0, Y = h * 0.8f, Z = -l * 0.06f, ScaleX = w * 0.62f, ScaleY = h * 0.36f, ScaleZ = l * 0.3f
            },
            new()
            {
                Id = "engine-deck", Label = "Engine deck", PartType = "engine", DefaultMaterial = "Metal",
                Description = "Rear engine cover and exhaust area.",
                X = 0, Y = h * 0.72f, Z = l * 0.32f, ScaleX = w * 0.82f, ScaleY = h * 0.18f, ScaleZ = l * 0.24f
            },
            new()
            {
                Id = "antenna", Label = "Antenna", PartType = "antenna", DefaultMaterial = "Metal",
                Description = "Radio or datalink antenna mast on the rear left of the roof.",
                X = -w * 0.4f, Y = h * 1.18f, Z = -l * 0.25f, ScaleX = 0.05f, ScaleY = h * 0.5f, ScaleZ = 0.05f
            },
            new()
            {
                Id = "weapon-mount", Label = "Turret weapon mount", PartType = "hardpoint", DefaultMaterial = "Metal",
                Description = "Pintle, turret ring or launcher position. The default 'Turret hardpoint' marker sits on top of it.",
                X = 0, Y = h * 1.02f, Z = -l * 0.06f, ScaleX = w * 0.16f, ScaleY = h * 0.14f, ScaleZ = l * 0.2f
            },
            new()
            {
                Id = "roof-cargo", Label = "Roof cargo / stowage", PartType = "attachment", DefaultMaterial = "Camo",
                Description = "Roof rack, cargo box, spare wheel or stowage attachment on the right rear roof.",
                X = w * 0.3f, Y = h * 0.82f, Z = l * 0.12f, ScaleX = w * 0.32f, ScaleY = h * 0.18f, ScaleZ = l * 0.22f
            },
            new()
            {
                Id = "armour-plates", Label = "Applique armour plates", PartType = "attachment", DefaultMaterial = "Camo",
                Description = "Add-on armour plates over the hull sides and front. Not seeded by default; add it when the vehicle should show extra armour.",
                X = 0, Y = h * 0.48f, Z = 0, ScaleX = w * 0.95f, ScaleY = h * 0.36f, ScaleZ = l * 0.9f
            },
            new()
            {
                Id = "vision-blocks", Label = "Vision blocks / windows", PartType = "attachment", DefaultMaterial = "Glass",
                Description = "Driver and crew vision blocks or armoured windows at the front of the hull.",
                X = 0, Y = h * 0.64f, Z = l * 0.46f, ScaleX = w * 0.55f, ScaleY = h * 0.1f, ScaleZ = l * 0.04f
            }
        };
    }

    private static List<WorkshopPart> CreateDefaultParts(VehicleSize size)
    {
        var defaults = new List<WorkshopPart>();
        foreach (var template in Templates(size))
        {
            if (!DefaultPartIds.Contains(template.Id, StringComparer.OrdinalIgnoreCase)) continue;
            defaults.Add(new WorkshopPart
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
        return defaults;
    }

    private static List<WorkshopHardpoint> CreateDefaultHardpoints(VehicleSize size)
    {
        return new List<WorkshopHardpoint>
        {
            new()
            {
                Name = "Turret hardpoint",
                X = 0,
                Y = size.Height * 1.1f,
                Z = -size.Length * 0.06f,
                Index = 0,
                WeaponKey = string.Empty
            },
            new()
            {
                Name = "Roof hardpoint",
                X = size.Width * 0.3f,
                Y = size.Height * 0.93f,
                Z = size.Length * 0.12f,
                Index = 1,
                WeaponKey = string.Empty
            }
        };
    }

    // ------------------------------------------------------------------ validation

    public IReadOnlyList<WorkshopIssue> Validate(WorkshopDocument document)
    {
        var issues = new List<WorkshopIssue>();
        if (document == null) return issues;

        var entry = document.Entry;
        if (entry == null)
        {
            Error(issues, "ground.entry", "No vehicle entry is open.");
            return issues;
        }

        if (string.IsNullOrWhiteSpace(entry.Key)) Error(issues, "ground.key", "Vehicle key is empty.");
        if (string.IsNullOrWhiteSpace(entry.Name)) Error(issues, "ground.name", "Vehicle display name is empty.");

        if (HasField(document, "definition.mass"))
        {
            if (!TryNumber(document.FieldValue("definition.mass"), out var mass))
                Error(issues, "ground.number", $"definition.mass '{document.FieldValue("definition.mass")}' is not a number.");
            else if (mass <= 0)
                Warning(issues, "ground.mass", $"Mass is {FormatNumber(mass)}. Some real vehicles (MBT, MBT1, SPAAG2, AFV8) scan with mass 0, so this is a warning. Set a positive mass if your mod relies on it.");
        }

        CheckNumber(document, issues, "definition.value", "ground.value", "Value", allowZero: true, isError: true);
        CheckNumber(document, issues, "definition.armorTier", "ground.armorTier", "Armour tier", allowZero: true, isError: true);
        CheckNumber(document, issues, "definition.captureCapacity", "ground.captureCapacity", "Capture capacity", allowZero: true, isError: true);
        CheckNumber(document, issues, "definition.captureStrength", "ground.captureStrength", "Capture strength", allowZero: true, isError: true);
        CheckNumber(document, issues, "definition.manpower", "ground.manpower", "Manpower", allowZero: true, isError: true);
        CheckNumber(document, issues, "definition.damageTolerance", "ground.damageTolerance", "Damage tolerance", allowZero: true, isError: false);
        CheckNumber(document, issues, "definition.impactTolerance", "ground.impactTolerance", "Impact tolerance", allowZero: true, isError: false);
        CheckNumber(document, issues, "definition.captureDefense", "ground.captureDefense", "Capture defense", allowZero: true, isError: false);

        if (entry.IsNew)
        {
            var identityFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "definition.jsonKey", "definition.unitName", "definition.workshopTag", "definition.WorkshopTag"
            };
            var changed = document.FieldPaths().Any(field => !identityFields.Contains(field) && document.IsModified(field));
            if (!changed)
                Warning(issues, "ground.noChanges", $"New vehicle differs from base '{entry.BasedOn}' only by its key or display name. Set at least one gameplay value or scene part.");
        }

        if (entry.IsOverride && SceneLooksEdited(document))
        {
            Warning(issues, "ground.overridePreview", "Mesh, material, part or hardpoint changes on an override are saved as preview data only; the loader applies value overrides. Clone the vehicle as new to register changed content.");
        }

        var scene = document.Scene;
        var hasTurretOrAttachment = scene != null && scene.Parts != null &&
            scene.Parts.Any(p => IsTurretOrAttachment(p.PartType));
        if (!hasTurretOrAttachment)
            Warning(issues, "ground.noTurret", "No turret or attachment part found. Add a turret, weapon mount or attachment in the parts view so the vehicle has a weapon or equipment position.");

        return issues;
    }

    private static void CheckNumber(WorkshopDocument document, List<WorkshopIssue> issues, string field, string code, string label, bool allowZero, bool isError)
    {
        if (!HasField(document, field)) return;
        var text = document.FieldValue(field);
        if (!TryNumber(text, out var value))
        {
            Error(issues, "ground.number", $"{field} '{text}' is not a number.");
            return;
        }
        if (value < 0 || (!allowZero && value == 0))
        {
            var message = $"{label} ({field}) is {FormatNumber(value)}; it must be {(allowZero ? "zero or greater" : "greater than zero")}.";
            if (isError) Error(issues, code, message); else Warning(issues, code, message);
        }
    }

    private static bool IsTurretOrAttachment(string? partType)
    {
        return string.Equals(partType, "turret", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(partType, "hardpoint", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(partType, "attachment", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SceneLooksEdited(WorkshopDocument document)
    {
        var scene = document.Scene;
        if (scene == null) return false;
        var size = SizeOf(document);
        var defaults = CreateDefaultParts(size);
        var parts = scene.Parts ?? new List<WorkshopPart>();
        if (parts.Count != defaults.Count) return true;
        foreach (var part in parts)
        {
            var expected = defaults.FirstOrDefault(d => string.Equals(d.Id, part.Id, StringComparison.OrdinalIgnoreCase));
            if (expected == null) return true;
            if (Different(part.X, expected.X) || Different(part.Y, expected.Y) || Different(part.Z, expected.Z) ||
                Different(part.ScaleX, expected.ScaleX) || Different(part.ScaleY, expected.ScaleY) || Different(part.ScaleZ, expected.ScaleZ) ||
                !string.Equals(part.PartType, expected.PartType, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(part.MaterialSlot, expected.MaterialSlot, StringComparison.OrdinalIgnoreCase) ||
                part.Visible != expected.Visible)
                return true;
        }

        var hardpoints = scene.Hardpoints ?? new List<WorkshopHardpoint>();
        var defaultHardpoints = CreateDefaultHardpoints(size);
        if (hardpoints.Count != defaultHardpoints.Count) return true;
        foreach (var hardpoint in hardpoints)
        {
            var expected = defaultHardpoints.FirstOrDefault(h => string.Equals(h.Name, hardpoint.Name, StringComparison.OrdinalIgnoreCase));
            if (expected == null) return true;
            if (Different(hardpoint.X, expected.X) || Different(hardpoint.Y, expected.Y) || Different(hardpoint.Z, expected.Z) ||
                !string.IsNullOrWhiteSpace(hardpoint.WeaponKey))
                return true;
        }

        if (scene.MaterialColors != null)
        {
            foreach (var pair in scene.MaterialColors)
            {
                var expected = DefaultPalette.FirstOrDefault(p => string.Equals(p.Name, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (expected.Name == null || !string.Equals(expected.Hex, pair.Value, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        var allowedMeshNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(document.Entry.BasedOn)) allowedMeshNames.Add(document.Entry.BasedOn);
        if (!string.IsNullOrWhiteSpace(document.Entry.Key)) allowedMeshNames.Add(document.Entry.Key);
        if (!string.IsNullOrWhiteSpace(document.BaseEntry?.Key)) allowedMeshNames.Add(document.BaseEntry!.Key);
        if (document.BaseEntry?.Assets != null)
        {
            foreach (var asset in document.BaseEntry.Assets)
                if (!string.IsNullOrWhiteSpace(asset.Name)) allowedMeshNames.Add(asset.Name);
        }
        if (!string.IsNullOrWhiteSpace(scene.MeshName) && !allowedMeshNames.Contains(scene.MeshName)) return true;

        var mesh = scene.Mesh;
        if (mesh != null && !string.IsNullOrWhiteSpace(mesh.Source) &&
            (mesh.Source.IndexOf("import", StringComparison.OrdinalIgnoreCase) >= 0 ||
             mesh.Source.IndexOf("edit", StringComparison.OrdinalIgnoreCase) >= 0 ||
             string.Equals(mesh.Source, "workshop", StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    // ------------------------------------------------------------------ helpers

    private readonly struct VehicleSize
    {
        public VehicleSize(float length, float width, float height)
        {
            Length = length; Width = width; Height = height;
        }
        public float Length { get; }
        public float Width { get; }
        public float Height { get; }
    }

    private static VehicleSize SizeOf(WorkshopDocument? document)
    {
        if (document == null) return new VehicleSize(DefaultLength, DefaultWidth, DefaultHeight);
        var length = ReadDimension(document, "definition.length", DefaultLength, 2f, 20f);
        var width = ReadDimension(document, "definition.width", DefaultWidth, 1.4f, 6f);
        var height = ReadDimension(document, "definition.height", DefaultHeight, 1f, 6f);
        return new VehicleSize(length, width, height);
    }

    private static float ReadDimension(WorkshopDocument document, string field, float fallback, float min, float max)
    {
        var text = document.FieldValue(field);
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0f && !float.IsNaN(value) && !float.IsInfinity(value))
            return Math.Clamp(value, min, max);
        return fallback;
    }

    private static bool HasField(WorkshopDocument document, string path)
    {
        return document.Entry.BaseValues.ContainsKey(path) ||
               document.Entry.Values.ContainsKey(path) ||
               (document.BaseEntry?.Values.ContainsKey(path) ?? false);
    }

    private static bool TryNumber(string text, out float value)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static string FormatNumber(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool Different(float a, float b) => MathF.Abs(a - b) > 0.002f;

    private static void AddField(WorkshopFieldGroup group, WorkshopDocument document, string path, string label, string hint, bool readOnly = false)
    {
        if (!HasField(document, path)) return;
        var value = document.FieldValue(path);
        if (string.IsNullOrEmpty(value) && !document.TryGetField(path, out _)) return;
        group.Fields.Add(new WorkshopField
        {
            Path = path,
            Label = label,
            Value = value,
            Hint = hint,
            IsReadOnly = readOnly
        });
    }

    private static void Error(List<WorkshopIssue> issues, string code, string message) =>
        issues.Add(new WorkshopIssue { IsError = true, Code = code, Message = message });

    private static void Warning(List<WorkshopIssue> issues, string code, string message) =>
        issues.Add(new WorkshopIssue { IsError = false, Code = code, Message = message });
}
