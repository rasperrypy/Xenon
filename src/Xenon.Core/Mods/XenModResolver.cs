using System;
using System.Collections.Generic;
using System.Linq;
using Xenon.Core.Packages;

namespace Xenon.Core.Mods;

public sealed class XenResolvedMod
{
    public XenModCandidate Candidate { get; set; } = new();
    public XenPackage Package { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public string Id => Package.Manifest.Id;
    public string Version => Package.Manifest.Version;
    public string Sha256 => Candidate.Sha256 ?? Package.FileSha256 ?? string.Empty;
}

public sealed class XenFailedMod
{
    public string FileName { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public sealed class XenModResolution
{
    public List<XenResolvedMod> Enabled { get; set; } = new();
    public List<XenFailedMod> Failed { get; set; } = new();
    public List<XenModCandidate> Disabled { get; set; } = new();
    public string Signature { get; set; } = XenSignature.NoMods;
    public int ValueOverrideCount { get; set; }
    public int NewEntryCount { get; set; }
}

/// <summary>
/// Pure decision logic shared by the loader and tests: validate, check the game series, resolve dependencies,
/// reject conflicts and compute the multiplayer build signature. It never touches Unity.
/// </summary>
public static class XenModResolver
{
    public static XenModResolution Resolve(IEnumerable<XenModCandidate> candidates, string actualGameVersion)
    {
        var resolution = new XenModResolution();
        var list = candidates?.Where(c => c != null).ToList() ?? new List<XenModCandidate>();
        var valid = new List<XenResolvedMod>();

        foreach (var candidate in list.Where(c => c.Disabled || !c.Enabled).OrderBy(c => c.FileName, StringComparer.OrdinalIgnoreCase))
        {
            resolution.Disabled.Add(candidate);
        }

        foreach (var candidate in list.Where(c => c.Enabled && !c.Disabled).OrderBy(c => c.FileName, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(candidate.Error) || candidate.Package == null)
            {
                resolution.Failed.Add(new XenFailedMod
                {
                    FileName = candidate.FileName,
                    Id = candidate.ManifestId ?? string.Empty,
                    Reason = candidate.Error ?? "The package could not be read."
                });
                continue;
            }

            var package = candidate.Package;
            var validation = XenValidator.Validate(package, actualGameVersion, checkAssetHashes: false);
            if (!validation.IsValid)
            {
                resolution.Failed.Add(new XenFailedMod
                {
                    FileName = candidate.FileName,
                    Id = package.Manifest.Id,
                    Reason = "Validation failed: " + string.Join(" | ", validation.Errors.Select(e => e.Message).Distinct().Take(4))
                });
                continue;
            }

            var warnings = validation.Warnings.Select(w => w.Message).ToList();
            var compatibility = XenCompatibility.Check(package.Manifest.GameVersion, actualGameVersion, out var message);
            if (compatibility == XenGameCompatibility.Incompatible)
            {
                resolution.Failed.Add(new XenFailedMod { FileName = candidate.FileName, Id = package.Manifest.Id, Reason = message });
                continue;
            }
            if (compatibility == XenGameCompatibility.PatchDifference) warnings.Add(message);

            valid.Add(new XenResolvedMod
            {
                Candidate = candidate,
                Package = package,
                Warnings = warnings
            });
        }

        // A mod id must be unique. The first file name in ordinal order wins.
        var accepted = new List<XenResolvedMod>();
        foreach (var mod in valid.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
        {
            var duplicate = accepted.FirstOrDefault(a => string.Equals(a.Id, mod.Id, StringComparison.OrdinalIgnoreCase));
            if (duplicate != null)
            {
                resolution.Failed.Add(new XenFailedMod { FileName = mod.Candidate.FileName, Id = mod.Id, Reason = $"Duplicate mod id '{mod.Id}' (already provided by {duplicate.Candidate.FileName})." });
                continue;
            }
            accepted.Add(mod);
        }

        // Remove mods with missing or mismatched dependencies, repeating until stable.
        bool changed;
        do
        {
            changed = false;
            var byId = accepted.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var mod in accepted.ToList())
            {
                string? reason = null;
                foreach (var dependency in mod.Package.Manifest.Dependencies ?? new List<XenDependency>())
                {
                    if (!byId.TryGetValue(dependency.Id, out var provider))
                    {
                        reason = $"Missing dependency '{dependency.Id}' ({dependency.Version}).";
                        break;
                    }
                    if (!XenVersionRange.Matches(provider.Version, dependency.Version))
                    {
                        reason = $"Dependency '{dependency.Id}' needs {dependency.Version}, but version {provider.Version} is installed.";
                        break;
                    }
                }
                if (reason == null) continue;
                accepted.Remove(mod);
                resolution.Failed.Add(new XenFailedMod { FileName = mod.Candidate.FileName, Id = mod.Id, Reason = reason });
                changed = true;
                break;
            }
        } while (changed);

        // Reject conflicting new game keys and duplicate entry ids between mods.
        var clean = new List<XenResolvedMod>();
        var newKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in accepted.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
        {
            string? conflict = null;
            var modKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var modEntryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in mod.Package.Entries)
            {
                // Overrides of the same vanilla entry may stack across mods; new entries must be unique.
                if (!entry.IsNew) continue;
                var gameKey = entry.Kind + "|" + entry.Key;
                if (newKeys.Contains(gameKey) || !modKeys.Add(gameKey))
                {
                    conflict = $"New {entry.Kind} key '{entry.Key}' is already provided by another mod.";
                    break;
                }
                if (entryIds.Contains(entry.Id) || !modEntryIds.Add(entry.Id))
                {
                    conflict = $"Entry id '{entry.Id}' is already provided by another mod.";
                    break;
                }
            }
            if (conflict != null)
            {
                // Do not keep keys from a rejected mod: later mods may still use them.
                resolution.Failed.Add(new XenFailedMod { FileName = mod.Candidate.FileName, Id = mod.Id, Reason = conflict });
                continue;
            }
            foreach (var key in modKeys) newKeys.Add(key);
            foreach (var id in modEntryIds) entryIds.Add(id);
            clean.Add(mod);
        }

        resolution.Enabled = OrderByDependencies(clean, resolution.Failed);
        resolution.Signature = XenSignature.Compute(resolution.Enabled.Select(m => new XenSignaturePart(m.Id, m.Version, m.Sha256)));
        resolution.ValueOverrideCount = resolution.Enabled.Sum(m => m.Package.Entries.Count(e => e.IsOverride));
        resolution.NewEntryCount = resolution.Enabled.Sum(m => m.Package.Entries.Count(e => e.IsNew));
        return resolution;
    }

    private static List<XenResolvedMod> OrderByDependencies(List<XenResolvedMod> mods, List<XenFailedMod> failed)
    {
        var remaining = mods.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var ordered = new List<XenResolvedMod>();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (remaining.Count > 0)
        {
            var ready = remaining.FirstOrDefault(m => (m.Package.Manifest.Dependencies ?? new List<XenDependency>())
                .All(d => placed.Contains(d.Id)));
            if (ready == null)
            {
                foreach (var mod in remaining)
                    failed.Add(new XenFailedMod { FileName = mod.Candidate.FileName, Id = mod.Id, Reason = "Dependency cycle between mods." });
                break;
            }
            ordered.Add(ready);
            placed.Add(ready.Id);
            remaining.Remove(ready);
        }
        return ordered;
    }
}
