using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;

namespace Xenon.Core.Cli;

/// <summary>Headless Xenon editor. It uses the same draft, validation and writer code as the desktop app.</summary>
public static class XenonCli
{
    public static async Task<int> RunAsync(string[] args, IGameScanner? realScanner, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default)
    {
        if (args == null || args.Length == 0 || args[0] == "--help" || args[0] == "-h" || args[0] == "help")
        {
            PrintHelp(stdout);
            return args == null || args.Length == 0 ? 2 : 0;
        }

        var command = args[0].ToLowerInvariant();
        var parsed = CliArguments.Parse(args.Skip(1).ToArray());
        try
        {
            switch (command)
            {
                case "scan": return await ScanAsync(parsed, realScanner, stdout, stderr, cancellationToken).ConfigureAwait(false);
                case "new": return await NewAsync(parsed, realScanner, stdout, stderr, cancellationToken).ConfigureAwait(false);
                case "override": return await OverrideAsync(parsed, realScanner, stdout, stderr, cancellationToken).ConfigureAwait(false);
                case "clone": return await CloneAsync(parsed, realScanner, stdout, stderr, cancellationToken).ConfigureAwait(false);
                case "validate": return Validate(parsed, stdout, stderr);
                case "inspect": return Inspect(parsed, stdout, stderr);
                default:
                    stderr.WriteLine($"Unknown command '{command}'. Run 'xenon help'.");
                    return 2;
            }
        }
        catch (Exception ex) when (ex is XenPackageException || ex is IOException || ex is ArgumentException || ex is InvalidOperationException || ex is UnauthorizedAccessException || ex is FormatException)
        {
            stderr.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> ScanAsync(CliArguments args, IGameScanner? realScanner, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var (install, catalog, error) = await LoadCatalogAsync(args, realScanner, stdout, ct).ConfigureAwait(false);
        if (catalog == null) { stderr.WriteLine(error); return 1; }
        if (args.Has("json"))
        {
            stdout.WriteLine(XenJson.Serialize(catalog));
            return 0;
        }

        stdout.WriteLine($"Catalog: {catalog.Reader} | Nuclear Option {catalog.GameVersion} | Unity {catalog.UnityVersion} | {catalog.Entries.Count} entries");
        foreach (var kind in XenKinds.ContentKinds)
        {
            var entries = catalog.OfKind(kind).ToList();
            stdout.WriteLine();
            stdout.WriteLine($"{kind.ToUpperInvariant()} ({entries.Count})");
            foreach (var entry in entries)
                stdout.WriteLine($"  {entry.Key,-22} {entry.Name,-24} {entry.DisplaySubtitle}");
        }
        return 0;
    }

    private static async Task<int> NewAsync(CliArguments args, IGameScanner? realScanner, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var (install, catalog, error) = await LoadCatalogAsync(args, realScanner, stdout, ct).ConfigureAwait(false);
        if (catalog == null) { stderr.WriteLine(error); return 1; }
        var outPath = args.Get("out");
        if (string.IsNullOrWhiteSpace(outPath)) { stderr.WriteLine("Error: --out <file.xen> is required."); return 2; }
        if (File.Exists(outPath) && !args.Has("force")) { stderr.WriteLine($"Error: {outPath} already exists. Add --force to replace it."); return 1; }

        var draft = XenModDraft.CreateNew(
            Required(args, "id", stderr) ?? string.Empty,
            Required(args, "name", stderr) ?? string.Empty,
            args.Get("author") ?? "Unknown",
            catalog,
            args.Get("version") ?? "1.0.0",
            args.Get("description"));
        foreach (var dep in args.All("dep"))
        {
            var split = dep.Split(new[] { '@' }, 2);
            draft.Manifest.Dependencies.Add(new XenDependency { Id = split[0].Trim(), Version = split.Length > 1 ? split[1].Trim() : "*" });
        }

        var result = draft.Save(outPath!, catalog.GameVersion);
        stdout.WriteLine($"Saved {outPath} with {draft.Entries.Count} entries.");
        PrintWarnings(result, stdout);
        return 0;
    }

    private static async Task<int> OverrideAsync(CliArguments args, IGameScanner? realScanner, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var (install, catalog, error) = await LoadCatalogAsync(args, realScanner, stdout, ct).ConfigureAwait(false);
        if (catalog == null) { stderr.WriteLine(error); return 1; }
        var kind = Required(args, "kind", stderr);
        var key = Required(args, "key", stderr);
        var outPath = Required(args, "out", stderr);
        if (kind == null || key == null || outPath == null) return 2;

        var (draft, draftError) = LoadDraft(args, catalog, out var createdNew);
        if (draft == null) { stderr.WriteLine("Error: " + draftError); return 1; }
        if (File.Exists(outPath) && !args.Has("force") && !string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(args.Get("mod") ?? string.Empty), StringComparison.OrdinalIgnoreCase))
        {
            stderr.WriteLine($"Error: {outPath} already exists. Add --force to replace it.");
            return 1;
        }

        var baseEntry = catalog.Find(kind, key);
        if (baseEntry == null) { stderr.WriteLine($"Error: no {kind} with key '{key}'. Use 'scan' to list keys."); return 1; }

        var entry = draft.Entries.FirstOrDefault(e => string.Equals(e.Id, baseEntry.Id, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            entry = draft.AddOverride(baseEntry);
            stdout.WriteLine($"Added override for {baseEntry.Kind} '{baseEntry.Key}' ({baseEntry.Name}).");
        }
        else if (entry.IsNew)
        {
            stderr.WriteLine($"Error: '{baseEntry.Id}' is a new entry in this mod. Use 'clone' to edit a new entry.");
            return 1;
        }

        if (!ApplySetArguments(entry, args, stderr)) return 1;
        var result = draft.Save(outPath, catalog.GameVersion);
        stdout.WriteLine($"Saved {outPath}: {draft.Entries.Count} entries, {entry.Values.Count} overridden values in '{entry.Id}'.");
        PrintWarnings(result, stdout);
        return 0;
    }

    private static async Task<int> CloneAsync(CliArguments args, IGameScanner? realScanner, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var (install, catalog, error) = await LoadCatalogAsync(args, realScanner, stdout, ct).ConfigureAwait(false);
        if (catalog == null) { stderr.WriteLine(error); return 1; }
        var kind = Required(args, "kind", stderr);
        var key = Required(args, "key", stderr);
        var newKey = Required(args, "new-key", stderr);
        var newName = Required(args, "new-name", stderr);
        var outPath = Required(args, "out", stderr);
        if (kind == null || key == null || newKey == null || newName == null || outPath == null) return 2;

        var (draft, draftError) = LoadDraft(args, catalog, out _);
        if (draft == null) { stderr.WriteLine("Error: " + draftError); return 1; }
        if (File.Exists(outPath) && !args.Has("force") && !string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(args.Get("mod") ?? string.Empty), StringComparison.OrdinalIgnoreCase))
        {
            stderr.WriteLine($"Error: {outPath} already exists. Add --force to replace it.");
            return 1;
        }

        var baseEntry = catalog.Find(kind, key);
        if (baseEntry == null) { stderr.WriteLine($"Error: no {kind} with key '{key}'. Use 'scan' to list keys."); return 1; }

        var entry = draft.CloneAsNew(baseEntry, newKey, newName, args.Get("new-id"));
        foreach (var spec in args.All("hardpoint"))
        {
            var split = spec.Split(new[] { ':' }, 2);
            var indexParts = split.Length == 2 ? split[1].Split(',') : Array.Empty<string>();
            if (split.Length != 2 || string.IsNullOrWhiteSpace(split[0]) || indexParts.Length == 0 || indexParts.Any(s => !int.TryParse(s.Trim(), out _)))
            {
                stderr.WriteLine($"Error: --hardpoint must look like AircraftKey:0,1. Got '{spec}'.");
                return 2;
            }
            var indices = new List<int>();
            foreach (var part in indexParts)
            {
                if (!int.TryParse(part.Trim(), out var index))
                {
                    stderr.WriteLine($"Error: --hardpoint must look like AircraftKey:0,1. Got '{spec}'.");
                    return 2;
                }
                indices.Add(index);
            }
            if (indices.Any(i => i < 0)) { stderr.WriteLine("Error: hardpoint indices must be zero or greater."); return 2; }
            entry.Integration.Hardpoints.Add(new XenHardpointTarget { Aircraft = split[0].Trim(), Indices = indices });
        }
        if (args.Has("no-auto-hardpoints")) entry.Integration.AutoHardpoints = false;
        if (args.Has("no-auto-hangars")) entry.Integration.AutoHangars = false;

        if (!ApplySetArguments(entry, args, stderr)) return 1;
        var result = draft.Save(outPath, catalog.GameVersion);
        stdout.WriteLine($"Saved {outPath}: cloned {kind} '{key}' as new '{newKey}' ({newName}, entry {entry.Id}).");
        stdout.WriteLine("The clone reuses the installed game's model and textures at runtime. New missile definitions were observed in game on 2026-12-26; other clone kinds, firing/damage and the newest loader payload are not verified in game yet.");
        PrintWarnings(result, stdout);
        return 0;
    }

    private static int Validate(CliArguments args, TextWriter stdout, TextWriter stderr)
    {
        var file = args.Positional.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(file)) { stderr.WriteLine("Error: validate needs a package path."); return 2; }
        string? actualVersion = null;
        if (!string.IsNullOrWhiteSpace(args.Get("game")))
        {
            var install = GameDetector.Inspect(args.Get("game"));
            if (!install.IsValid) { stderr.WriteLine(string.Join(" ", install.Errors)); return 1; }
            actualVersion = install.GameVersion;
        }
        var result = XenPackageReader.ValidateFile(file, actualVersion);
        foreach (var issue in result.Issues) stdout.WriteLine(issue.ToString());
        stdout.WriteLine(result.IsValid ? "VALID" : "INVALID");
        return result.IsValid ? 0 : 1;
    }

    private static int Inspect(CliArguments args, TextWriter stdout, TextWriter stderr)
    {
        var file = args.Positional.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(file)) { stderr.WriteLine("Error: inspect needs a package path."); return 2; }
        var package = XenPackageReader.Read(file, loadAssets: false);
        var m = package.Manifest;
        stdout.WriteLine($"Package: {m.Name} ({m.Id}) {m.Version} by {m.Author}");
        stdout.WriteLine($"Game: {m.GameVersion} | Unity: {m.UnityVersion ?? "any"} | SHA-256: {package.FileSha256}");
        if (!string.IsNullOrWhiteSpace(m.Description)) stdout.WriteLine("Description: " + m.Description);
        if (m.Dependencies.Count > 0) stdout.WriteLine("Dependencies: " + string.Join(", ", m.Dependencies.Select(d => d.Id + " " + d.Version)));
        stdout.WriteLine($"Entries ({package.Entries.Count}):");
        foreach (var entry in package.Entries)
        {
            stdout.WriteLine($"  [{entry.Mode}] {entry.Id} | {entry.Kind} | key={entry.Key} | basedOn={entry.BasedOn} | {entry.Name}");
            if (entry.Values.Count <= 12)
            {
                foreach (var value in entry.Values) stdout.WriteLine($"      {value.Key} = {XenValue.Format(value.Value)}");
            }
            else
            {
                foreach (var value in entry.Values.Take(8)) stdout.WriteLine($"      {value.Key} = {XenValue.Format(value.Value)}");
                stdout.WriteLine($"      ... {entry.Values.Count - 8} more values");
            }
            foreach (var asset in entry.Assets) stdout.WriteLine($"      asset {asset.Path} ({asset.Role})");
        }
        stdout.WriteLine($"Menu: {package.Menu.Title} | {package.Menu.Items.Count} items");
        foreach (var item in package.Menu.Items) stdout.WriteLine($"  {item.Order,4} [{item.Category}] {item.Label} -> {item.GameMenu} ({item.EntryId})");
        stdout.WriteLine($"Assets in archive: {package.AssetPaths.Count}");
        return 0;
    }

    private static async Task<(GameInstall install, GameCatalog? catalog, string error)> LoadCatalogAsync(CliArguments args, IGameScanner? realScanner, TextWriter stdout, CancellationToken ct)
    {
        var gameDir = args.Get("game");
        if (string.IsNullOrWhiteSpace(gameDir)) return (new GameInstall(), null, "Error: --game <folder> is required.");
        var install = GameDetector.Inspect(gameDir);
        if (!install.IsValid) return (install, null, "Error: " + string.Join(" ", install.Errors));
        if (!install.IsSupportedVersion)
        {
            foreach (var warning in install.Warnings) stdout.WriteLine("Warning: " + warning);
        }

        IGameScanner scanner;
        if (args.Has("mock")) scanner = new MockGameScanner();
        else if (realScanner != null) scanner = realScanner;
        else return (install, null, "Error: the real game scanner is not attached to this host. Use --mock for a mock game folder.");

        IProgress<string>? progress = args.Has("json") ? null : new InlineProgress(stdout);
        var catalog = await scanner.ScanAsync(install, progress, ct).ConfigureAwait(false);
        return (install, catalog, string.Empty);
    }

    private static (XenModDraft? draft, string error) LoadDraft(CliArguments args, GameCatalog catalog, out bool createdNew)
    {
        createdNew = false;
        var modPath = args.Get("mod");
        if (!string.IsNullOrWhiteSpace(modPath))
        {
            if (!File.Exists(modPath)) return (null, $"mod file not found: {modPath}");
            var package = XenPackageReader.Read(modPath!, loadAssets: true);
            return (XenModDraft.FromPackage(package, catalog, catalog.GameVersion), string.Empty);
        }

        var id = args.Get("id");
        var name = args.Get("name");
        var author = args.Get("author");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(author))
            return (null, "give --mod <file.xen> to edit an existing mod, or --id, --name and --author to start a new one.");
        var draft = XenModDraft.CreateNew(id!, name!, author!, catalog, args.Get("version") ?? "1.0.0", args.Get("description"));
        foreach (var dep in args.All("dep"))
        {
            var split = dep.Split(new[] { '@' }, 2);
            draft.Manifest.Dependencies.Add(new XenDependency { Id = split[0].Trim(), Version = split.Length > 1 ? split[1].Trim() : "*" });
        }
        createdNew = true;
        return (draft, string.Empty);
    }

    private static bool ApplySetArguments(XenDraftEntry entry, CliArguments args, TextWriter stderr)
    {
        foreach (var assignment in args.All("set"))
        {
            var eq = assignment.IndexOf('=');
            if (eq <= 0)
            {
                stderr.WriteLine($"Error: --set must look like field.path=value. Got '{assignment}'.");
                return false;
            }
            var field = assignment.Substring(0, eq).Trim();
            var text = assignment.Substring(eq + 1);
            entry.SetValueText(field, text, out var error);
            if (!string.IsNullOrEmpty(error))
            {
                stderr.WriteLine($"Error: {field}: {error}");
                return false;
            }
        }
        return true;
    }

    private static void PrintWarnings(XenValidationResult result, TextWriter stdout)
    {
        foreach (var warning in result.Warnings) stdout.WriteLine("Warning: " + warning);
    }

    private static string? Required(CliArguments args, string name, TextWriter stderr)
    {
        var value = args.Get(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            stderr.WriteLine($"Error: --{name} is required.");
            return null;
        }
        return value;
    }

    private static void PrintHelp(TextWriter output)
    {
        output.WriteLine("Xenon headless editor");
        output.WriteLine("Usage: Xenon.Editor --headless <command> [options]");
        output.WriteLine();
        output.WriteLine("Commands:");
        output.WriteLine("  scan     --game <folder> [--mock] [--json]");
        output.WriteLine("  new      --game <folder> --id <mod.id> --name <name> --author <author> --out <file.xen> [--mock] [--version x.y.z] [--dep id@range] [--description text] [--force]");
        output.WriteLine("  override --game <folder> --kind <kind> --key <vanillaKey> --out <file.xen> [--mod <in.xen> | --id .. --name .. --author ..] [--set field=value]... [--mock] [--force]");
        output.WriteLine("  clone    --game <folder> --kind <kind> --key <vanillaKey> --new-key <key> --new-name <name> --out <file.xen> [--new-id <entryId>] [--mod <in.xen> | --id .. --name .. --author ..] [--set field=value]... [--hardpoint AircraftKey:0,1]... [--no-auto-hardpoints] [--no-auto-hangars] [--mock] [--force]");
        output.WriteLine("  validate <file.xen> [--game <folder>]");
        output.WriteLine("  inspect  <file.xen>");
        output.WriteLine();
        output.WriteLine("--mock reads NuclearOption_Data/xenon-mock-catalog.json instead of game assets.");
        output.WriteLine("Without --mock the desktop editor's real game scanner is used (AssetsTools.NET, read-only).");
    }

    private sealed class InlineProgress : IProgress<string>
    {
        private readonly TextWriter _writer;
        public InlineProgress(TextWriter writer) { _writer = writer; }
        public void Report(string value) => _writer.WriteLine("  " + value);
    }

    private sealed class CliArguments
    {
        private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Positional { get; } = new();

        public static CliArguments Parse(string[] args)
        {
            var result = new CliArguments();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Length > 2)
                {
                    var name = arg.Substring(2);
                    string? inline = null;
                    var eq = name.IndexOf('=');
                    if (eq >= 0) { inline = name.Substring(eq + 1); name = name.Substring(0, eq); }
                    string? value = inline;
                    if (value == null && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) value = args[++i];
                    if (!result._values.TryGetValue(name, out var list)) result._values[name] = list = new List<string>();
                    list.Add(value ?? "true");
                }
                else result.Positional.Add(arg);
            }
            return result;
        }

        public bool Has(string name) => _values.ContainsKey(name);
        public string? Get(string name) => _values.TryGetValue(name, out var list) && list.Count > 0 ? list[list.Count - 1] : null;
        public IReadOnlyList<string> All(string name) => _values.TryGetValue(name, out var list) ? list : (IReadOnlyList<string>)Array.Empty<string>();
    }
}
