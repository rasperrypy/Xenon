using System;
using System.Text.RegularExpressions;

namespace Xenon.Core.Packages;

public static class XenIds
{
    private static readonly Regex ManifestId = new("^[a-z0-9][a-z0-9._-]{2,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex EntryId = new("^[a-z][a-z0-9_-]*\\.[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex Slug = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex AssetPath = new("^assets/[A-Za-z0-9][A-Za-z0-9._/-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex NewKey = new("^[A-Za-z0-9][A-Za-z0-9_.-]{1,63}$", RegexOptions.CultureInvariant);

    public static bool IsValidManifestId(string? id) => !string.IsNullOrEmpty(id) && ManifestId.IsMatch(id!);

    public static bool IsValidEntryId(string? id, string? kind = null)
    {
        if (string.IsNullOrEmpty(id) || !EntryId.IsMatch(id!)) return false;
        var dot = id!.IndexOf('.');
        return kind == null || string.Equals(id.Substring(0, dot), kind, StringComparison.Ordinal);
    }

    public static bool IsValidSlug(string? slug) => !string.IsNullOrEmpty(slug) && Slug.IsMatch(slug!);

    public static bool IsValidKey(string? key) => !string.IsNullOrEmpty(key) && NewKey.IsMatch(key!);

    public static bool IsValidAssetPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || !AssetPath.IsMatch(path!)) return false;
        if (path!.Contains("..") || path.Contains("\\") || path.EndsWith("/", StringComparison.Ordinal)) return false;
        return true;
    }

    public static string Slugify(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "entry";
        var builder = new System.Text.StringBuilder();
        var dash = false;
        foreach (var ch in text!.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
                dash = false;
            }
            else if (!dash && builder.Length > 0)
            {
                builder.Append('-');
                dash = true;
            }
        }
        var result = builder.ToString().Trim('-');
        if (result.Length == 0) result = "entry";
        if (result.Length > 48) result = result.Substring(0, 48).Trim('-');
        return result;
    }

    public static string EntryIdFor(string kind, string key) => kind + "." + Slugify(key);
}
