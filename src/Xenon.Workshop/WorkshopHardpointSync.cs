using System;
using System.Collections.Generic;
using System.Linq;
using Xenon.Core.Packages;

namespace Xenon.Workshop;

/// <summary>
/// Keeps explicit hardpoint targets (integration.hardpoints) in step with the hardpoint markers in the
/// workshop scene. The loader reads integration.hardpoints to place a new weapon on named aircraft hardpoints.
/// For non-weapon entries the markers are scene metadata only and integration is left untouched.
/// </summary>
public static class WorkshopHardpointSync
{
    /// <summary>
    /// Rebuilds integration.hardpoints from the scene hardpoint markers for a weapon entry. Markers with an
    /// empty aircraft key or a negative index are ignored. Stale targets (removed markers, old aircraft or old
    /// indices) are dropped. Returns the number of explicit aircraft/index targets now recorded.
    /// </summary>
    public static int SyncIntegration(WorkshopDocument document)
    {
        if (document?.Entry == null) return 0;
        var entry = document.Entry;
        entry.Integration ??= new XenIntegration();
        if (!string.Equals(entry.Kind, XenKinds.Weapon, StringComparison.Ordinal))
            return (entry.Integration.Hardpoints ?? new List<XenHardpointTarget>()).Where(h => h?.Indices != null).Sum(h => h!.Indices.Count);

        var groups = new Dictionary<string, SortedSet<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var hp in document.Scene?.Hardpoints ?? new List<WorkshopHardpoint>())
        {
            if (hp == null || hp.Index < 0) continue;
            var aircraft = (hp.AircraftKey ?? string.Empty).Trim();
            if (aircraft.Length == 0) continue;
            if (!groups.TryGetValue(aircraft, out var indices))
            {
                indices = new SortedSet<int>();
                groups[aircraft] = indices;
            }
            indices.Add(hp.Index);
        }

        entry.Integration.Hardpoints = groups
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new XenHardpointTarget { Aircraft = pair.Key, Indices = pair.Value.ToList() })
            .ToList();
        return entry.Integration.Hardpoints.Sum(h => h.Indices.Count);
    }
}
