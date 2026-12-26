using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xenon.Core.Packages;

namespace Xenon.Core.Scanning;

public sealed class GameInstall
{
    public string GameDirectory { get; set; } = string.Empty;
    public string DataDirectory { get; set; } = string.Empty;
    public string ManagedDirectory { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string UnityVersion { get; set; } = string.Empty;
    public string BuildHash { get; set; } = string.Empty;
    public bool IsValid { get; set; }
    public bool IsSupportedVersion { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    public bool IsSupported => IsValid && IsSupportedVersion;

    public string VersionLine => IsValid
        ? $"Nuclear Option {GameVersion} (Unity {UnityVersion}, build {BuildHash})"
        : "Not a valid Nuclear Option folder";

    public override string ToString() => VersionLine;
}

public static class GameDetector
{
    public const string GameFolderName = "Nuclear Option";
    public const string ExecutableName = "NuclearOption.exe";
    public const string DataFolderName = "NuclearOption_Data";
    private static readonly Regex UnityVersionPattern = new(@"^\d{4}\.\d+\.\d+[abfp]\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex GameVersionPattern = new(@"^0\.\d+\.\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex LibraryPathPattern = new(@"""path""\s+""([^""]+)""", RegexOptions.CultureInvariant);

    public static GameInstall Inspect(string? gameDirectory)
    {
        var install = new GameInstall();
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            install.Errors.Add("No game folder was given.");
            return install;
        }

        string full;
        try { full = Path.GetFullPath(gameDirectory!.Trim().Trim('"')); }
        catch (Exception ex) { install.Errors.Add("Invalid game folder path: " + ex.Message); return install; }

        install.GameDirectory = full;
        install.DataDirectory = Path.Combine(full, DataFolderName);
        install.ManagedDirectory = Path.Combine(install.DataDirectory, "Managed");
        install.ExecutablePath = Path.Combine(full, ExecutableName);

        if (!Directory.Exists(full)) { install.Errors.Add($"Game folder does not exist: {full}"); return install; }
        if (!File.Exists(install.ExecutablePath)) install.Errors.Add($"NuclearOption.exe was not found in {full}.");
        if (!Directory.Exists(install.DataDirectory)) install.Errors.Add("NuclearOption_Data folder was not found.");
        if (!File.Exists(Path.Combine(install.ManagedDirectory, "Assembly-CSharp.dll")))
            install.Errors.Add("NuclearOption_Data/Managed/Assembly-CSharp.dll was not found.");

        var managers = Path.Combine(install.DataDirectory, "globalgamemanagers");
        if (!File.Exists(managers))
        {
            install.Errors.Add("NuclearOption_Data/globalgamemanagers was not found.");
        }
        else
        {
            try
            {
                var data = File.ReadAllBytes(managers);
                var versions = ExtractAsciiStrings(data);
                install.UnityVersion = versions.FirstOrDefault(v => UnityVersionPattern.IsMatch(v)) ?? string.Empty;
                var gameVersions = versions.Where(v => GameVersionPattern.IsMatch(v)).Distinct().ToList();
                // Prefer the newest-looking 0.x.y release string; the file also stores engine library versions.
                install.GameVersion = gameVersions
                    .Select(v => (text: v, ok: XenVersion.TryParse(v, out var parsed), parsed))
                    .Where(x => x.ok && x.parsed.Major == 0 && x.parsed.Minor >= 20)
                    .OrderByDescending(x => x.parsed.Minor).ThenByDescending(x => x.parsed.Patch)
                    .Select(x => x.text)
                    .FirstOrDefault() ?? gameVersions.FirstOrDefault() ?? string.Empty;
            }
            catch (Exception ex)
            {
                install.Errors.Add("Could not read globalgamemanagers: " + ex.Message);
            }
            if (string.IsNullOrEmpty(install.UnityVersion)) install.Warnings.Add("Unity version was not found in globalgamemanagers.");
            if (string.IsNullOrEmpty(install.GameVersion)) install.Warnings.Add("Game version was not found in globalgamemanagers.");
        }

        var buildHash = Path.Combine(full, "build-hash.txt");
        if (File.Exists(buildHash))
        {
            try { install.BuildHash = File.ReadAllText(buildHash).Trim(); } catch { /* optional */ }
        }

        install.IsValid = install.Errors.Count == 0;
        if (install.IsValid)
        {
            var seriesOk = XenCompatibility.SeriesMatches(install.GameVersion, XenSchema.SupportedGameSeries);
            var unityOk = string.IsNullOrEmpty(install.UnityVersion) || install.UnityVersion.StartsWith(XenSchema.SupportedUnitySeries, StringComparison.Ordinal);
            install.IsSupportedVersion = seriesOk && unityOk;
            if (!seriesOk)
                install.Warnings.Add($"Xenon supports Nuclear Option {XenSchema.SupportedGameSeries}.x. This copy is {install.GameVersion}.");
            if (!unityOk)
                install.Warnings.Add($"Xenon supports Unity {XenSchema.SupportedUnitySeries}. This copy is Unity {install.UnityVersion}.");
        }
        return install;
    }

    public static IEnumerable<string> ExtractAsciiStrings(byte[] data)
    {
        var builder = new StringBuilder();
        foreach (var b in data)
        {
            if (b >= 32 && b < 127)
            {
                builder.Append((char)b);
                if (builder.Length == 400)
                {
                    yield return builder.ToString();
                    builder.Clear();
                }
            }
            else
            {
                if (builder.Length > 0)
                {
                    yield return builder.ToString();
                    builder.Clear();
                }
            }
        }
        if (builder.Length > 0) yield return builder.ToString();
    }

    public static IReadOnlyList<string> ParseLibraryFolders(string vdf)
    {
        var paths = new List<string>();
        foreach (Match match in LibraryPathPattern.Matches(vdf ?? string.Empty))
        {
            var path = match.Groups[1].Value.Replace("\\\\", "\\");
            if (!string.IsNullOrWhiteSpace(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase)) paths.Add(path);
        }
        return paths;
    }

    /// <summary>Finds a Steam install using the registry on Windows and common library folders.</summary>
    public static string? FindSteamInstall()
    {
        var candidates = new List<string>();
        var steamRoots = new List<string>();

        string? steamPath = null;
#if NET8_0_OR_GREATER
        if (OperatingSystem.IsWindows())
        {
            steamPath = ReadRegistry(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath") ??
                        ReadRegistry(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") ??
                        ReadRegistry(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath");
        }
#endif
        if (!string.IsNullOrWhiteSpace(steamPath)) steamRoots.Add(steamPath!.Replace('/', '\\'));

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86)) steamRoots.Add(Path.Combine(programFilesX86, "Steam"));

        foreach (var root in steamRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(Path.Combine(root, "steamapps", "common", GameFolderName));
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            try
            {
                foreach (var library in ParseLibraryFolders(File.ReadAllText(vdf)))
                    candidates.Add(Path.Combine(library, "steamapps", "common", GameFolderName));
            }
            catch { /* ignore unreadable library file */ }
        }

#if NET8_0_OR_GREATER
        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            {
                foreach (var sub in new[] { "SteamLibrary", "Games", "Steam" })
                    candidates.Add(Path.Combine(drive.RootDirectory.FullName, sub, "steamapps", "common", GameFolderName));
            }
        }
#endif

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(Path.Combine(candidate, ExecutableName)) && Directory.Exists(Path.Combine(candidate, DataFolderName)))
                    return Path.GetFullPath(candidate);
            }
            catch { /* keep searching */ }
        }
        return null;
    }

#if NET8_0_OR_GREATER
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? ReadRegistry(string key, string valueName)
    {
        try { return Microsoft.Win32.Registry.GetValue(key, valueName, null) as string; }
        catch { return null; }
    }
#endif
}
