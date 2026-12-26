using System;
using System.Collections.Generic;
using System.Linq;
using Xenon.Core.Packages;

namespace Xenon.Workshop;

/// <summary>
/// Finds the four content-family modules by type name, so the shared viewport and exporter compile
/// even when a module file is unavailable. A generic fallback keeps the workshop usable.
/// </summary>
public sealed class WorkshopModuleRegistry
{
    private readonly List<IWorkshopModule> _modules = new();
    private readonly FallbackWorkshopModule _fallback = new();

    public IReadOnlyList<IWorkshopModule> Modules => _modules;

    public static WorkshopModuleRegistry CreateDefault()
    {
        var registry = new WorkshopModuleRegistry();
        registry.TryAdd("Xenon.Workshop.Content.Aircraft.AircraftWorkshopModule");
        registry.TryAdd("Xenon.Workshop.Content.Ordnance.OrdnanceWorkshopModule");
        registry.TryAdd("Xenon.Workshop.Content.Ground.GroundWorkshopModule");
        registry.TryAdd("Xenon.Workshop.Content.Map.MapWorkshopModule");
        return registry;
    }

    private void TryAdd(string typeName)
    {
        try
        {
            var type = typeof(WorkshopModuleRegistry).Assembly.GetType(typeName, throwOnError: false);
            if (type == null || type.GetConstructor(Type.EmptyTypes) == null) return;
            if (!typeof(IWorkshopModule).IsAssignableFrom(type)) return;
            if (Activator.CreateInstance(type) is IWorkshopModule module) _modules.Add(module);
        }
        catch
        {
            // A broken module must not prevent the workshop from opening. The fallback covers that content type.
        }
    }

    public IWorkshopModule For(WorkshopContentType type)
    {
        foreach (var module in _modules)
        {
            try { if (module.Supports(type)) return module; }
            catch { /* try the next module */ }
        }
        return _fallback;
    }

    public IWorkshopModule? Find(string id) =>
        _modules.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public bool HasModuleFor(WorkshopContentType type) => _modules.Any(m => { try { return m.Supports(type); } catch { return false; } });

    public static readonly WorkshopContentType[] AllTypes =
    {
        WorkshopContentType.Plane, WorkshopContentType.Missile, WorkshopContentType.Nuke, WorkshopContentType.Car, WorkshopContentType.Map
    };

    public static string TypeLabel(WorkshopContentType type) => type switch
    {
        WorkshopContentType.Plane => "Plane",
        WorkshopContentType.Missile => "Missile / ordnance",
        WorkshopContentType.Nuke => "Nuke",
        WorkshopContentType.Car => "Car / ground vehicle",
        WorkshopContentType.Map => "Map",
        _ => type.ToString()
    };

    public static string FilterLabel(WorkshopContentType type) => type switch
    {
        WorkshopContentType.Plane => "Planes",
        WorkshopContentType.Missile => "Missiles & ordnance",
        WorkshopContentType.Nuke => "Nukes",
        WorkshopContentType.Car => "Cars & ground vehicles",
        WorkshopContentType.Map => "Maps",
        _ => type.ToString()
    };
}

/// <summary>Minimal module used when a content module is missing or failed to load.</summary>
internal sealed class FallbackWorkshopModule : IWorkshopModule
{
    public string Id => "generic";
    public string Title => "Generic editor";
    public string Summary => "Basic value, mesh, part and hardpoint editing without a content-family module.";
    public WorkshopContentType Type => WorkshopContentType.Plane;
    public bool Supports(WorkshopContentType type) => true;
    public IReadOnlyList<WorkshopPreset> Presets(WorkshopDocument document) => Array.Empty<WorkshopPreset>();
    public void ApplyPreset(WorkshopDocument document, string presetId, out string message) { message = "No presets are available for this content type."; }

    public IReadOnlyList<WorkshopFieldGroup> StatGroups(WorkshopDocument document)
    {
        var group = new WorkshopFieldGroup { Title = "Values", Description = "First values of this entry. The main editor shows the full list." };
        foreach (var path in document.FieldPaths().Take(40))
        {
            var identity = XenValidator.IdentityField(document.Kind);
            group.Fields.Add(new WorkshopField
            {
                Path = path,
                Label = path.StartsWith("definition.", StringComparison.Ordinal) ? path.Substring("definition.".Length) : path.StartsWith("parameters.", StringComparison.Ordinal) ? path.Substring("parameters.".Length) : path,
                Value = document.FieldValue(path),
                IsReadOnly = string.Equals(path, identity, StringComparison.Ordinal)
            });
        }
        return new[] { group };
    }

    public IReadOnlyList<WorkshopPartTemplate> Parts(WorkshopDocument document) => new[]
    {
        new WorkshopPartTemplate { Id = "attachment", Label = "Attachment", PartType = "attachment", Description = "Generic attachment part.", DefaultMaterial = "Main" },
        new WorkshopPartTemplate { Id = "hardpoint", Label = "Hardpoint marker", PartType = "hardpoint", Description = "Marks a weapon station.", DefaultMaterial = "Accent" }
    };

    public IReadOnlyList<WorkshopIssue> Validate(WorkshopDocument document) => Array.Empty<WorkshopIssue>();

    public void PrepareScene(WorkshopDocument document)
    {
        if (document.Scene.Parts.Count == 0)
        {
            document.Scene.Parts.Add(new WorkshopPart { Id = "main", Label = "Main body", PartType = "attachment", MaterialSlot = "Main" });
        }
        GameMeshWorkshopLoader.EnsureMaterialColors(document.Scene);
    }
}
