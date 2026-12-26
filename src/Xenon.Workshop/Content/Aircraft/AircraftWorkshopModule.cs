using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xenon.Core.Packages;

namespace Xenon.Workshop.Content.Aircraft;

/// <summary>
/// Workshop content module for aircraft ("planes"). It exposes flights, structure and identity fields
/// from the scanned catalog, tuning presets, a set of editable airframe part templates and a default
/// six-station hardpoint layout. All values come from the entry's own base values, so missing fields
/// are skipped rather than invented.
/// </summary>
/// <remarks>
/// Part coordinates use metres on a nominal 15 m aircraft: +Z points to the nose, +X to the right wing,
/// +Y up. The viewport is free to scale or re-centre this preview.
/// </remarks>
public sealed class AircraftWorkshopModule : IWorkshopModule
{
    private static readonly string[] AutoRenamedFields =
    {
        "definition.jsonKey",
        "definition.unitName",
        "definition.workshopTag",
        "definition.WorkshopTag",
        "parameters.aircraftName"
    };

    private static readonly (string Slot, string Color)[] DefaultColors =
    {
        ("Main", "#8A9AA8"),
        ("Accent", "#E0A33A"),
        ("Glass", "#3E6F85"),
        ("Metal", "#4A5058"),
        ("Underside", "#5C6670")
    };

    public string Id => "aircraft";
    public string Title => "Planes";
    public string Summary => "Aircraft clones and overrides: flight performance, structure and cost, airframe parts and hardpoints.";
    public WorkshopContentType Type => WorkshopContentType.Plane;

    public bool Supports(WorkshopContentType type) => type == WorkshopContentType.Plane;

    // ------------------------------------------------------------------ presets

    private static readonly WorkshopPreset[] PresetList =
    {
        new()
        {
            Id = "interceptor",
            Name = "Interceptor",
            Description = "Faster top speed, stronger turn limit and higher cost. Uses the base entry's own values."
        },
        new()
        {
            Id = "strike",
            Name = "Strike",
            Description = "More take-off weight and mass, slightly lower speed and G limit, higher cost."
        },
        new()
        {
            Id = "trainer",
            Name = "Trainer / Transport",
            Description = "Lower top speed, gentler G limit, lower rank and cost for a support aircraft."
        },
        new()
        {
            Id = "agile",
            Name = "Agile dogfighter",
            Description = "Higher G limit and corner speed, slightly lighter and slower in a straight line."
        }
    };

    public IReadOnlyList<WorkshopPreset> Presets(WorkshopDocument document) => PresetList;

    public void ApplyPreset(WorkshopDocument document, string presetId, out string message)
    {
        if (document == null || document.Entry == null)
        {
            message = "No aircraft entry is open.";
            return;
        }

        var id = (presetId ?? string.Empty).Trim().ToLowerInvariant();
        var changed = new List<string>();
        var skipped = new List<string>();

        switch (id)
        {
            case "interceptor":
                Scale(document, "parameters.maxSpeed", 1.12, changed, skipped);
                Adjust(document, "parameters.aircraftGLimit", 1.0, 0.5, 12.0, changed, skipped);
                Scale(document, "parameters.cornerSpeed", 1.10, changed, skipped);
                Scale(document, "definition.value", 1.15, changed, skipped);
                break;
            case "strike":
                Scale(document, "definition.aircraftInfo.maxWeight", 1.15, changed, skipped);
                Scale(document, "definition.mass", 1.08, changed, skipped);
                Adjust(document, "parameters.aircraftGLimit", -0.5, 1.5, 12.0, changed, skipped);
                Scale(document, "definition.value", 1.15, changed, skipped);
                Scale(document, "parameters.maxSpeed", 0.97, changed, skipped);
                break;
            case "trainer":
                Scale(document, "parameters.maxSpeed", 0.88, changed, skipped);
                Adjust(document, "parameters.aircraftGLimit", -1.5, 2.0, 12.0, changed, skipped);
                Scale(document, "parameters.cornerSpeed", 0.95, changed, skipped);
                Adjust(document, "parameters.rankRequired", -1.0, 0.0, 20.0, changed, skipped, roundToInteger: true);
                Scale(document, "definition.value", 0.80, changed, skipped);
                break;
            case "agile":
                Adjust(document, "parameters.aircraftGLimit", 1.5, 1.5, 12.0, changed, skipped);
                Scale(document, "parameters.cornerSpeed", 1.20, changed, skipped);
                Scale(document, "parameters.maxSpeed", 0.95, changed, skipped);
                Scale(document, "definition.mass", 0.92, changed, skipped);
                break;
            default:
                message = $"Unknown aircraft preset '{presetId}'.";
                return;
        }

        var presetName = PresetList.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal))?.Name ?? id;
        if (changed.Count == 0)
        {
            message = $"Applied preset '{presetName}' to {document.Entry.Key}, but none of its fields exist on this entry."
                      + (skipped.Count > 0 ? " Skipped: " + string.Join(", ", skipped) + "." : string.Empty);
            return;
        }

        message = $"Applied preset '{presetName}' to {document.Entry.Key}: {string.Join(", ", changed)}.";
        if (skipped.Count > 0) message += " Skipped (field not present or invalid): " + string.Join(", ", skipped) + ".";
    }

    // ------------------------------------------------------------------ stat groups

    public IReadOnlyList<WorkshopFieldGroup> StatGroups(WorkshopDocument document)
    {
        var groups = new List<WorkshopFieldGroup>();
        if (document == null || document.Entry == null) return groups;

        var flight = new WorkshopFieldGroup
        {
            Title = "Flight performance",
            Description = "AircraftParameters values used by the flight model. Units are the game's own catalog values; compare with other aircraft before changing them."
        };
        Add(flight, document, "parameters.maxSpeed", "Max speed", "Maximum level speed in the game's AircraftParameters. Vanilla range is about 100-600.");
        Add(flight, document, "parameters.cornerSpeed", "Corner speed", "Speed at which the aircraft turns best.");
        Add(flight, document, "parameters.aircraftGLimit", "G limit", "Maximum load factor used by the flight model.");
        Add(flight, document, "parameters.cruiseThrottle", "Cruise throttle", "Throttle setting used for cruise.");
        Add(flight, document, "parameters.minimumRadarAlt", "Minimum radar altitude", "Lowest altitude used by radar/AI settings.");
        Add(flight, document, "parameters.rankRequired", "Rank required", "Rank needed to unlock the aircraft.");
        Add(flight, document, "parameters.takeoffSpeed", "Takeoff speed", "Speed target for takeoff.");
        Add(flight, document, "parameters.takeoffDistance", "Takeoff distance", "Runway distance target for takeoff.");
        Add(flight, document, "parameters.landingSpeed", "Landing speed", "Speed target for landing.");
        Add(flight, document, "parameters.approachSpeed", "Approach speed", "Speed target for approach.");
        if (flight.Fields.Count > 0) groups.Add(flight);

        var structure = new WorkshopFieldGroup
        {
            Title = "Structure and cost",
            Description = "Unit definition values for mass, cost, armor and the aircraft info block."
        };
        Add(structure, document, "definition.mass", "Mass", "Mass stored on the unit definition. Some vanilla aircraft use 0.");
        Add(structure, document, "definition.value", "Value", "Point value used by the game for this aircraft.");
        Add(structure, document, "definition.armorTier", "Armor tier", "Armor tier stored on the unit definition.");
        Add(structure, document, "definition.aircraftInfo.emptyWeight", "Info empty weight", "Empty weight from AircraftInfo.");
        Add(structure, document, "definition.aircraftInfo.maxWeight", "Info max weight", "Maximum weight from AircraftInfo.");
        Add(structure, document, "definition.aircraftInfo.maxSpeed", "Info max speed", "Maximum speed from AircraftInfo, when present.");
        Add(structure, document, "definition.aircraftInfo.stallSpeed", "Info stall speed", "Stall speed from AircraftInfo.");
        Add(structure, document, "definition.aircraftInfo.maneuverability", "Info maneuverability", "Maneuverability rating from AircraftInfo.");
        if (structure.Fields.Count > 0) groups.Add(structure);

        var size = new WorkshopFieldGroup
        {
            Title = "Size and spawn offset",
            Description = "Definition dimensions and spawn offset."
        };
        Add(size, document, "definition.length", "Length", "Length stored on the unit definition.");
        Add(size, document, "definition.width", "Width", "Width stored on the unit definition.");
        Add(size, document, "definition.height", "Height", "Height stored on the unit definition.");
        Add(size, document, "definition.spawnOffset.x", "Spawn offset X", "Spawn offset on X.");
        Add(size, document, "definition.spawnOffset.y", "Spawn offset Y", "Spawn offset on Y.");
        Add(size, document, "definition.spawnOffset.z", "Spawn offset Z", "Spawn offset on Z.");
        if (size.Fields.Count > 0) groups.Add(size);

        var identity = new WorkshopFieldGroup
        {
            Title = "Identity and text",
            Description = "Key and name are read-only here; use the key/name fields at the top of the workshop to rename a clone."
        };
        Add(identity, document, "definition.jsonKey", "Game key", "Identity field. Clone the entry as new to use a different key.", readOnly: true);
        Add(identity, document, "definition.unitName", "Unit name", "Use the key/name fields at the top to rename a clone.", readOnly: true);
        Add(identity, document, "parameters.aircraftName", "Aircraft name", "Use the key/name fields at the top to rename a clone.", readOnly: true);
        Add(identity, document, "definition.workshopTag", "Workshop tag", "Name shown in workshop-style menus; updated by key/name.", readOnly: true);
        Add(identity, document, "definition.code", "Code", "Short aircraft code, for example A-19.");
        Add(identity, document, "definition.description", "Description", "Text shown in the encyclopedia.");
        if (identity.Fields.Count > 0) groups.Add(identity);

        return groups;
    }

    private static void Add(WorkshopFieldGroup group, WorkshopDocument document, string path, string label, string hint, bool readOnly = false)
    {
        if (!HasField(document, path)) return;
        group.Fields.Add(new WorkshopField
        {
            Path = path,
            Label = label,
            Value = document.FieldValue(path),
            Hint = hint,
            IsReadOnly = readOnly
        });
    }

    // ------------------------------------------------------------------ parts and hardpoints

    public IReadOnlyList<WorkshopPartTemplate> Parts(WorkshopDocument document)
    {
        return new[]
        {
            new WorkshopPartTemplate
            {
                Id = "fuselage", Label = "Fuselage", PartType = "fuselage", DefaultMaterial = "Main",
                Description = "Main body section of the airframe. Default position is the model centre.",
                X = 0f, Y = 0f, Z = 0f, ScaleX = 2.2f, ScaleY = 2.2f, ScaleZ = 12f
            },
            new WorkshopPartTemplate
            {
                Id = "wing-left", Label = "Left wing", PartType = "wing", DefaultMaterial = "Main",
                Description = "Left wing panel extending to -X.",
                X = -4.8f, Y = 0f, Z = -1f, ScaleX = 8f, ScaleY = 0.35f, ScaleZ = 3.2f
            },
            new WorkshopPartTemplate
            {
                Id = "wing-right", Label = "Right wing", PartType = "wing", DefaultMaterial = "Main",
                Description = "Right wing panel extending to +X.",
                X = 4.8f, Y = 0f, Z = -1f, ScaleX = 8f, ScaleY = 0.35f, ScaleZ = 3.2f
            },
            new WorkshopPartTemplate
            {
                Id = "engine-left", Label = "Left engine", PartType = "engine", DefaultMaterial = "Metal",
                Description = "Left engine nacelle or exhaust section.",
                X = -1.8f, Y = -0.4f, Z = -3.2f, ScaleX = 1.4f, ScaleY = 1.4f, ScaleZ = 3.6f
            },
            new WorkshopPartTemplate
            {
                Id = "engine-right", Label = "Right engine", PartType = "engine", DefaultMaterial = "Metal",
                Description = "Right engine nacelle or exhaust section.",
                X = 1.8f, Y = -0.4f, Z = -3.2f, ScaleX = 1.4f, ScaleY = 1.4f, ScaleZ = 3.6f
            },
            new WorkshopPartTemplate
            {
                Id = "cockpit", Label = "Cockpit canopy", PartType = "cockpit", DefaultMaterial = "Glass",
                Description = "Cockpit canopy and sensor cover.",
                X = 0f, Y = 1.1f, Z = 3.2f, ScaleX = 1.3f, ScaleY = 0.9f, ScaleZ = 2.2f
            },
            new WorkshopPartTemplate
            {
                Id = "underside", Label = "Underside panel", PartType = "attachment", DefaultMaterial = "Underside",
                Description = "Belly panel or sensor fairing.",
                X = 0f, Y = -0.9f, Z = 0f, ScaleX = 1.8f, ScaleY = 0.25f, ScaleZ = 6f
            },
            new WorkshopPartTemplate
            {
                Id = "pylon-inner-left", Label = "Inner pylon (left)", PartType = "pylon", DefaultMaterial = "Accent",
                Description = "Inboard underwing pylon. Add matching stations in the hardpoint list.",
                X = -2.6f, Y = -0.9f, Z = -0.5f, ScaleX = 0.3f, ScaleY = 1.6f, ScaleZ = 2f
            },
            new WorkshopPartTemplate
            {
                Id = "pylon-inner-right", Label = "Inner pylon (right)", PartType = "pylon", DefaultMaterial = "Accent",
                Description = "Inboard underwing pylon. Add matching stations in the hardpoint list.",
                X = 2.6f, Y = -0.9f, Z = -0.5f, ScaleX = 0.3f, ScaleY = 1.6f, ScaleZ = 2f
            },
            new WorkshopPartTemplate
            {
                Id = "pylon-outer-left", Label = "Outer pylon (left)", PartType = "pylon", DefaultMaterial = "Accent",
                Description = "Outboard underwing pylon for lighter stores.",
                X = -5.2f, Y = -0.9f, Z = -0.8f, ScaleX = 0.3f, ScaleY = 1.4f, ScaleZ = 1.8f
            },
            new WorkshopPartTemplate
            {
                Id = "pylon-outer-right", Label = "Outer pylon (right)", PartType = "pylon", DefaultMaterial = "Accent",
                Description = "Outboard underwing pylon for lighter stores.",
                X = 5.2f, Y = -0.9f, Z = -0.8f, ScaleX = 0.3f, ScaleY = 1.4f, ScaleZ = 1.8f
            }
        };
    }

    public void PrepareScene(WorkshopDocument document)
    {
        if (document == null || document.Entry == null) return;
        var scene = document.Scene;
        if (scene == null) return;
        var baseKey = string.IsNullOrWhiteSpace(document.Entry.BasedOn) ? document.Entry.Key : document.Entry.BasedOn;

        if (string.IsNullOrWhiteSpace(scene.MeshName))
        {
            scene.MeshName = baseKey + " airframe";
            scene.MeshDescription = $"Base game model '{baseKey}'. The viewport loads it from the installed game when available; use Import OBJ to replace it.";
        }

        foreach (var (slot, color) in DefaultColors)
        {
            if (!scene.MaterialColors.ContainsKey(slot)) scene.MaterialColors[slot] = color;
        }

        if (scene.Parts.Count == 0)
        {
            scene.Parts.Add(MakePart("fuselage", "Fuselage", "fuselage", "Main", 0f, 0f, 0f, 2.2f, 2.2f, 12f));
            scene.Parts.Add(MakePart("wing-left", "Left wing", "wing", "Main", -4.8f, 0f, -1f, 8f, 0.35f, 3.2f));
            scene.Parts.Add(MakePart("wing-right", "Right wing", "wing", "Main", 4.8f, 0f, -1f, 8f, 0.35f, 3.2f));
            scene.Parts.Add(MakePart("engine-left", "Left engine", "engine", "Metal", -1.8f, -0.4f, -3.2f, 1.4f, 1.4f, 3.6f));
            scene.Parts.Add(MakePart("engine-right", "Right engine", "engine", "Metal", 1.8f, -0.4f, -3.2f, 1.4f, 1.4f, 3.6f));
            scene.Parts.Add(MakePart("cockpit", "Cockpit canopy", "cockpit", "Glass", 0f, 1.1f, 3.2f, 1.3f, 0.9f, 2.2f));
            scene.Parts.Add(MakePart("pylon-inner-left", "Inner pylon (left)", "pylon", "Accent", -2.6f, -0.9f, -0.5f, 0.3f, 1.6f, 2f));
            scene.Parts.Add(MakePart("pylon-inner-right", "Inner pylon (right)", "pylon", "Accent", 2.6f, -0.9f, -0.5f, 0.3f, 1.6f, 2f));
        }

        if (scene.Hardpoints.Count == 0)
        {
            var stations = new (string Name, float X, float Y, float Z)[]
            {
                ("Station 1 - inboard left", -3.0f, -1.0f, 0.5f),
                ("Station 2 - inboard right", 3.0f, -1.0f, 0.5f),
                ("Station 3 - mid left", -4.6f, -1.0f, -1.0f),
                ("Station 4 - mid right", 4.6f, -1.0f, -1.0f),
                ("Station 5 - centreline forward", 0f, -1.2f, -1.2f),
                ("Station 6 - centreline aft", 0f, -1.2f, -3.2f)
            };
            for (var i = 0; i < stations.Length; i++)
            {
                scene.Hardpoints.Add(new WorkshopHardpoint
                {
                    Name = stations[i].Name,
                    X = stations[i].X,
                    Y = stations[i].Y,
                    Z = stations[i].Z,
                    Index = i,
                    AircraftKey = document.Entry.Key,
                    WeaponKey = string.Empty
                });
            }
        }
    }

    private static WorkshopPart MakePart(string id, string label, string partType, string material, float x, float y, float z, float sx, float sy, float sz) => new()
    {
        Id = id,
        Label = label,
        PartType = partType,
        MaterialSlot = material,
        X = x,
        Y = y,
        Z = z,
        ScaleX = sx,
        ScaleY = sy,
        ScaleZ = sz,
        Visible = true,
        Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["template"] = "aircraft",
            ["description"] = "Preview part; the loader applies the workshop scene to the cloned aircraft."
        }
    };

    // ------------------------------------------------------------------ checks

    public IReadOnlyList<WorkshopIssue> Validate(WorkshopDocument document)
    {
        var issues = new List<WorkshopIssue>();
        if (document == null || document.Entry == null)
        {
            issues.Add(Error("aircraft.document", "No aircraft entry is open."));
            return issues;
        }

        var entry = document.Entry;
        if (string.IsNullOrWhiteSpace(entry.Key)) issues.Add(Error("aircraft.key", "The entry needs a game key."));
        if (string.IsNullOrWhiteSpace(entry.Name)) issues.Add(Error("aircraft.name", "The entry needs a display name."));
        if (!string.Equals(entry.Kind, XenKinds.Aircraft, StringComparison.Ordinal))
            issues.Add(Error("aircraft.kind", $"This module edits aircraft, but the entry kind is '{entry.Kind}'."));

        var mass = Number(document, "definition.mass");
        if (mass.HasValue && mass.Value <= 0)
            issues.Add(Warn("aircraft.mass", "definition.mass is 0 or negative. The game accepts it, but the aircraft may have odd mass or cost behavior."));
        if (mass.HasValue && mass.Value < 0)
            issues.Add(Error("aircraft.mass.negative", "definition.mass cannot be negative."));

        var maxSpeed = Number(document, "parameters.maxSpeed");
        if (maxSpeed.HasValue)
        {
            if (maxSpeed.Value <= 0) issues.Add(Error("aircraft.maxSpeed", "parameters.maxSpeed must be greater than 0."));
            else if (maxSpeed.Value > 1500) issues.Add(Warn("aircraft.maxSpeed.high", "parameters.maxSpeed is far above the vanilla AircraftParameters range (about 100-600). Check the value."));
        }

        var gLimit = Number(document, "parameters.aircraftGLimit");
        if (gLimit.HasValue)
        {
            if (gLimit.Value <= 0) issues.Add(Error("aircraft.glimit", "parameters.aircraftGLimit must be greater than 0."));
            else if (gLimit.Value > 15) issues.Add(Warn("aircraft.glimit.high", "parameters.aircraftGLimit is above 15. Check the flight model."));
        }

        var corner = Number(document, "parameters.cornerSpeed");
        if (corner.HasValue && corner.Value <= 0)
            issues.Add(Warn("aircraft.cornerSpeed", "parameters.cornerSpeed is 0 or negative; turning performance may be broken."));

        var value = Number(document, "definition.value");
        if (value.HasValue && value.Value < 0)
            issues.Add(Error("aircraft.value.negative", "definition.value cannot be negative."));

        var scene = document.Scene;
        if (entry.IsNew)
        {
            var identity = Xenon.Core.Packages.XenValidator.IdentityField(entry.Kind);
            var hasRealChange = false;
            foreach (var field in entry.AllFieldPaths())
            {
                if (string.Equals(field, identity, StringComparison.Ordinal)) continue;
                if (AutoRenamedFields.Contains(field, StringComparer.Ordinal)) continue;
                if (entry.IsModified(field)) { hasRealChange = true; break; }
            }
            if (!hasRealChange)
                issues.Add(Warn("aircraft.unchanged", "This new aircraft has the same stats as its base entry. Edit stats or parts so the clone is more than a rename."));
        }
        else
        {
            if (entry.Values.Count == 0)
                issues.Add(Warn("aircraft.override.empty", "This override changes no values. Add a stat change or clone the entry as new."));

            var hasSceneAsset = entry.Assets.Any(a =>
                string.Equals(a.Role, "mesh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.Role, "workshopScene", StringComparison.OrdinalIgnoreCase) ||
                a.Path.StartsWith("assets/meshes/", StringComparison.OrdinalIgnoreCase) ||
                a.Path.StartsWith("assets/workshop/", StringComparison.OrdinalIgnoreCase));
            var meshSource = scene?.Mesh?.Source ?? "empty";
            var meshEdited = meshSource.StartsWith("obj-import", StringComparison.OrdinalIgnoreCase) ||
                             (!string.IsNullOrEmpty(meshSource) && meshSource != "empty" && !meshSource.StartsWith("game", StringComparison.OrdinalIgnoreCase) && !string.Equals(meshSource, "built-in-preview", StringComparison.OrdinalIgnoreCase));
            var partEdited = scene != null && scene.Parts.Any(p => p.Options != null && (p.Options.ContainsKey("edited") || p.Options.ContainsKey("modified")));
            if (hasSceneAsset || meshEdited || partEdited)
                issues.Add(Warn("aircraft.override.scene", "Mesh or scene edits on an override are preview-only and are not exported as a new aircraft model. Clone the entry as new to register a new aircraft."));
        }

        if (scene != null)
        {
            if (scene.Hardpoints.Count == 0)
                issues.Add(Warn("aircraft.hardpoints", "No hardpoints are defined. Add stations in the parts and hardpoint view if weapons should be placed on this aircraft."));
            var seenIndices = new HashSet<int>();
            foreach (var hardpoint in scene.Hardpoints)
            {
                if (hardpoint == null) continue;
                if (hardpoint.Index < 0) issues.Add(Error("aircraft.hardpoint.index", $"Hardpoint '{hardpoint.Name}' has a negative index."));
                else if (!seenIndices.Add(hardpoint.Index)) issues.Add(Warn("aircraft.hardpoint.duplicate", $"Hardpoint index {hardpoint.Index} appears more than once."));
                if (string.IsNullOrWhiteSpace(hardpoint.Name)) issues.Add(Warn("aircraft.hardpoint.name", $"Hardpoint {hardpoint.Index} has no name."));
                if (string.IsNullOrWhiteSpace(hardpoint.AircraftKey))
                    issues.Add(Warn("aircraft.hardpoint.aircraft", $"Hardpoint '{hardpoint.Name}' has no aircraft key. Set it to '{entry.Key}'."));
            }

            if (scene.Parts.Count == 0)
                issues.Add(Warn("aircraft.parts", "The scene has no parts. Use the parts list to add an airframe or wings."));

            var mesh = scene.Mesh;
            if (mesh == null || mesh.IsEmpty)
                issues.Add(Warn("aircraft.mesh", "No mesh is loaded for the preview. The loader can still clone the base game model; import an OBJ to add a custom mesh."));
        }

        return issues;
    }

    // ------------------------------------------------------------------ helpers

    private static WorkshopIssue Error(string code, string message) => new() { IsError = true, Code = code, Message = message };

    private static WorkshopIssue Warn(string code, string message) => new() { IsError = false, Code = code, Message = message };

    private static bool HasField(WorkshopDocument document, string path)
    {
        if (document.Entry.BaseValues.ContainsKey(path) || document.Entry.Values.ContainsKey(path)) return true;
        return document.BaseEntry != null && document.BaseEntry.Values.ContainsKey(path);
    }

    private static double? Number(WorkshopDocument document, string path)
    {
        if (document == null || document.Entry == null) return null;
        if (!document.TryGetField(path, out var text) || string.IsNullOrWhiteSpace(text)) return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static double? BaseNumber(WorkshopDocument document, string path)
    {
        var text = document.BaseFieldValue(path);
        if (string.IsNullOrWhiteSpace(text)) text = document.FieldValue(path);
        if (string.IsNullOrWhiteSpace(text)) return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static void Scale(WorkshopDocument document, string path, double factor, List<string> changed, List<string> skipped)
    {
        if (!HasField(document, path)) { skipped.Add(path); return; }
        var current = BaseNumber(document, path);
        if (!current.HasValue) { skipped.Add(path + " (not a number)"); return; }
        Set(document, path, current.Value * factor, changed, skipped);
    }

    private static void Adjust(WorkshopDocument document, string path, double delta, double minimum, double maximum, List<string> changed, List<string> skipped, bool roundToInteger = false)
    {
        if (!HasField(document, path)) { skipped.Add(path); return; }
        var current = BaseNumber(document, path);
        if (!current.HasValue) { skipped.Add(path + " (not a number)"); return; }
        var value = Math.Min(maximum, Math.Max(minimum, current.Value + delta));
        if (roundToInteger) value = Math.Round(value, 0, MidpointRounding.AwayFromZero);
        Set(document, path, value, changed, skipped);
    }

    private static void Set(WorkshopDocument document, string path, double value, List<string> changed, List<string> skipped)
    {
        var text = FormatNumber(value);
        if (document.SetField(path, text, out var error)) changed.Add(path + " = " + text);
        else skipped.Add(path + " (" + error + ")");
    }

    private static string FormatNumber(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "0";
        var rounded = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
