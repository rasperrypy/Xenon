using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Xenon.Core.Packages;

public readonly struct XenVersion : IComparable<XenVersion>, IEquatable<XenVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    public XenVersion(int major, int minor, int patch)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    public static bool TryParse(string? text, out XenVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var core = text!.Trim();
        var plus = core.IndexOf('+');
        if (plus >= 0) core = core.Substring(0, plus);
        var dash = core.IndexOf('-');
        if (dash >= 0) core = core.Substring(0, dash);
        var parts = core.Split('.');
        if (parts.Length < 2 || parts.Length > 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)) return false;
        var patch = 0;
        if (parts.Length == 3 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch)) return false;
        version = new XenVersion(major, minor, patch);
        return true;
    }

    public static XenVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException($"'{text}' is not a version such as 1.2.3.");

    public int CompareTo(XenVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public bool Equals(XenVersion other) => Major == other.Major && Minor == other.Minor && Patch == other.Patch;
    public override bool Equals(object? obj) => obj is XenVersion other && Equals(other);
    public override int GetHashCode() => (Major * 397 ^ Minor) * 397 ^ Patch;
    public override string ToString() => $"{Major}.{Minor}.{Patch}";
    public static bool operator <(XenVersion a, XenVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(XenVersion a, XenVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(XenVersion a, XenVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(XenVersion a, XenVersion b) => a.CompareTo(b) >= 0;
    public static bool operator ==(XenVersion a, XenVersion b) => a.Equals(b);
    public static bool operator !=(XenVersion a, XenVersion b) => !a.Equals(b);
}

/// <summary>Small semver range matcher: *, exact, >=, >, <=, &lt;, ^, ~ and comma-separated clauses.</summary>
public static class XenVersionRange
{
    public static bool Matches(string? versionText, string? rangeText)
    {
        if (!XenVersion.TryParse(versionText, out var version)) return false;
        rangeText = string.IsNullOrWhiteSpace(rangeText) ? "*" : rangeText!.Trim();
        if (rangeText == "*") return true;

        foreach (var clauseRaw in rangeText.Split(','))
        {
            var clause = clauseRaw.Trim();
            if (clause.Length == 0 || clause == "*") continue;
            string op = string.Empty;
            foreach (var candidate in new[] { ">=", "<=", ">", "<", "^", "~", "=" })
            {
                if (clause.StartsWith(candidate, StringComparison.Ordinal))
                {
                    op = candidate;
                    clause = clause.Substring(candidate.Length).Trim();
                    break;
                }
            }

            if (!XenVersion.TryParse(clause, out var bound)) return false;
            var ok = op switch
            {
                ">=" => version >= bound,
                "<=" => version <= bound,
                ">" => version > bound,
                "<" => version < bound,
                "^" => version >= bound && version.Major == bound.Major,
                "~" => version >= bound && version.Major == bound.Major && version.Minor == bound.Minor,
                _ => version == bound
            };
            if (!ok) return false;
        }
        return true;
    }

    public static bool IsValid(string? range) => range != null && range.Split(',').All(c =>
    {
        var clause = c.Trim();
        if (clause.Length == 0 || clause == "*") return true;
        foreach (var op in new[] { ">=", "<=", ">", "<", "^", "~", "=" })
            if (clause.StartsWith(op, StringComparison.Ordinal)) { clause = clause.Substring(op.Length).Trim(); break; }
        return XenVersion.TryParse(clause, out _);
    });
}

public enum XenGameCompatibility
{
    Compatible,
    PatchDifference,
    Incompatible
}

public static class XenCompatibility
{
    /// <summary>Checks a mod's gameVersion against the installed game. A series is major.minor.</summary>
    public static XenGameCompatibility Check(string? required, string? actual, out string message)
    {
        if (!XenVersion.TryParse(required, out var want) || !XenVersion.TryParse(actual, out var have))
        {
            message = $"Game version '{actual}' or mod game version '{required}' is not valid.";
            return XenGameCompatibility.Incompatible;
        }

        if (want.Major != have.Major || want.Minor != have.Minor)
        {
            message = $"This mod was made for Nuclear Option {want.Major}.{want.Minor}.x, but this is {have.Major}.{have.Minor}.x.";
            return XenGameCompatibility.Incompatible;
        }

        if (want.Patch != have.Patch)
        {
            message = $"This mod was made for Nuclear Option {want}, but this is {have}. It may still work.";
            return XenGameCompatibility.PatchDifference;
        }

        message = $"Built for Nuclear Option {have}.";
        return XenGameCompatibility.Compatible;
    }

    public static bool SeriesMatches(string? version, string? series)
    {
        if (!XenVersion.TryParse(version, out var v) || !XenVersion.TryParse(series, out var s)) return false;
        return v.Major == s.Major && v.Minor == s.Minor;
    }

    public static string SeriesOf(string version) =>
        XenVersion.TryParse(version, out var v) ? $"{v.Major}.{v.Minor}" : version;
}

public static class XenHashing
{
    public static string Sha256Hex(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(bytes));
    }

    public static string Sha256File(string path)
    {
        using var sha = SHA256.Create();
        using var stream = System.IO.File.OpenRead(path);
        return Hex(sha.ComputeHash(stream));
    }

    public static string Sha256Stream(System.IO.Stream stream)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(stream));
    }

    public static string ShortHash(string hex, int length = 8) =>
        hex.Length <= length ? hex.ToLowerInvariant() : hex.Substring(0, length).ToLowerInvariant();

    private static string Hex(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }
}

public sealed class XenSignaturePart
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;

    public XenSignaturePart() { }
    public XenSignaturePart(string id, string version, string sha256)
    {
        Id = id; Version = version; Sha256 = sha256;
    }
}

/// <summary>The multiplayer build signature. Every enabled mod's id, version and file hash feeds one short token.</summary>
public static class XenSignature
{
    public const string Prefix = "xenon-1";
    public const string NoMods = "xenon-1-vanilla";

    public static string Compute(IEnumerable<XenSignaturePart> parts)
    {
        var ordered = parts
            .Where(p => !string.IsNullOrWhiteSpace(p.Id))
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ThenBy(p => p.Sha256, StringComparer.Ordinal)
            .ToList();
        if (ordered.Count == 0) return NoMods;
        var text = new StringBuilder();
        foreach (var p in ordered)
            text.Append(p.Id).Append('|').Append(p.Version).Append('|').Append(p.Sha256.ToLowerInvariant()).Append('\n');
        var hash = XenHashing.Sha256Hex(Encoding.UTF8.GetBytes(text.ToString()));
        return Prefix + "-" + hash.Substring(0, 12);
    }

    /// <summary>The value appended to Application.version so the game's own join check rejects different mod builds.</summary>
    public static string ComposeApplicationVersion(string gameVersion, string signature) =>
        string.IsNullOrEmpty(signature) || signature == NoMods ? gameVersion : gameVersion + "_" + signature;

    public static string ComposeFromSignature(string gameVersion, string signature) =>
        gameVersion + "_" + signature;
}
