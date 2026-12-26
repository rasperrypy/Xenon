# Xenon

**A mod framework for [Nuclear Option](https://store.steampowered.com/app/2168680/Nuclear_Option/).**

Xenon lets people change and add aircraft, missiles, vehicles, weapons and maps with small, readable `.xen` mod packages. A package contains plain JSON files and optional assets. One editor makes them, one loader applies them in the game, and a scanner reads the vanilla game data so the editor can show real fields and values.

> Xenon is an early work in progress, tested against Nuclear Option 0.35.4 (Unity 6000.3.28f1). The shared core, the real game scanner, the desktop editor, the patcher, the in-game loader and a headless command line are in the repository. See [What works today](#what-works-today) and [Roadmap](#roadmap).

---

## Table of contents

- [What Xenon does](#what-xenon-does)
- [Design goals](#design-goals)
- [How it works](#how-it-works)
- [The `.xen` package format](#the-xen-package-format)
- [Repository layout](#repository-layout)
- [What works today](#what-works-today)
- [Getting started](#getting-started)
- [Development steps so far](#development-steps-so-far)
- [Roadmap](#roadmap)
- [Ideas for the future](#ideas-for-the-future)
- [Contributing](#contributing)
- [Disclaimer](#disclaimer)

---

## What Xenon does

Nuclear Option is a Unity game. Its aircraft, weapons and maps are data objects inside Unity assets. Editing them with general Unity tools is hard and easy to break.

Xenon gives that work a shape:

| Tool | What it does | State |
| --- | --- | --- |
| **Xenon.Core** | Shared logic: package model, read/write, validation, versioning, mod store, dependency resolver, game detection, draft editing, patcher engine, headless commands | **Started** |
| **Xenon.GameScanner** | Read-only scanner (AssetsTools.NET) that reads the installed game and builds a catalog of vanilla entries | **Started** |
| **Xenon.Editor** | Desktop app (Avalonia) to browse vanilla entries, change values, clone entries and save a `.xen` package | **Started** |
| **Xenon.Patcher** | Desktop app (Avalonia) that installs BepInEx 5 and the Xenon loader into the game folder, and removes them cleanly | **Started** |
| **Xenon.Loader** | In-game BepInEx plugin (Harmony) that loads enabled `.xen` files from `mods/` and keeps multiplayer builds in sync | **Started** |
| **Xenon.Core.Cli** | Headless editor run through `XenonEditor --headless`: `scan`, `new`, `override`, `clone`, `validate`, `inspect` | **Started** |

## Design goals

1. **Data, not code.** A mod is JSON plus assets. It never runs arbitrary code.
2. **Readable and diffable.** Packages are zip files with stable ordering and fixed timestamps, so the same content always gives the same bytes.
3. **Safe by default.** Every package is validated before the game uses it. Bad packages fail with a clear message and never crash the game.
4. **Version aware.** A mod states the game version it was built for. Xenon checks the game series and warns about patch differences.
5. **Multiplayer first.** Every enabled mod set produces a short build signature. Players with different mod builds cannot join each other by mistake.
6. **Deterministic.** No hidden state. The loader uses the same resolver that the tests use.
7. **Read-only scanner, reversible patcher.** The scanner never writes to the game folder. The patcher backs up every file it replaces and can remove everything it added.

## How it works

```
                  ┌────────────────────┐
  Nuclear Option  │  Xenon.GameScanner  │  reads vanilla Unity assets (read-only)
  game folder ───▶│  RealGameScanner    │──────┐
                  └────────────────────┘      │  catalog
                                              ▼
                                     ┌────────────────┐      .xen file
                                     │  Xenon.Editor   │◀─── (mod author)
                                     │ override / new  │      or XenonEditor --headless
                                     └───────┬────────┘
                                             │ save
                                             ▼
                                     mods/  *.xen
                                             │
                  ┌────────────────────┐      │
                  │  Xenon.Loader       │◀────┘
                  │  ModStore           │  list, validate, enable/disable
                  │  XenModResolver     │  sort, dependencies, conflicts
                  │  XenSignature       │  build signature for multiplayer
                  └─────────┬──────────┘
                            ▼
                  ┌────────────────────┐
                  │  XenonApplier       │  changes values in memory, clones new
                  │  + Harmony patches  │  entries, registers them in game lists
                  └────────────────────┘
```

Key terms:

- **Vanilla entry** — an object that already exists in the game, found by its `jsonKey` (for example an aircraft `CAS1`).
- **Override** — an entry that changes some fields of a vanilla entry. It keeps the same key. Overrides of the same vanilla entry can stack across mods.
- **New entry** — a new object cloned from a vanilla entry. It gets its own key and stores every field.
- **Integration** — rules that place a new entry into game menus (hangars, hardpoints).
- **Signature** — `xenon-1-<12 hex chars>`; a hash of every enabled mod's id, version and file hash.
- **Patcher** — `XenonPatcher`. It installs BepInEx 5.4.23.6 and the Xenon loader into `BepInEx/plugins/Xenon`, keeps a backup manifest in `XenonPatcher/`, and can remove all of it again.

## The `.xen` package format

A `.xen` file is a ZIP archive. A disabled mod is the same file renamed to `.xen.disabled`.

```
my-mod.xen
├── manifest.json
├── content/
│   ├── aircraft.my-cas1.json
│   └── weapon.my-bomb.json
├── menu/
│   └── xenon-menu.json
└── assets/
    └── models/my-cas1.bundle
```

### `manifest.json`

```json
{
  "schemaVersion": 1,
  "id": "com.example.my-mod",
  "name": "My Mod",
  "version": "1.0.0",
  "author": "Your Name",
  "gameVersion": "0.35.4",
  "unityVersion": "6000.3.28f1",
  "description": "Adds one aircraft and one weapon.",
  "dependencies": [
    { "id": "com.example.core-pack", "version": ">=1.0.0,<2.0.0" }
  ]
}
```

- `id` must be 3–64 lowercase letters, digits, dots, dashes or underscores.
- `version` and `gameVersion` use `major.minor.patch`.
- Dependency ranges support `*`, `=x.y.z`, `>=`, `>`, `<=`, `<`, `^x.y.z`, `~x.y.z` and comma-separated clauses.

### `content/<kind>.<slug>.json`

```json
{
  "schemaVersion": 1,
  "id": "aircraft.cas1",
  "kind": "aircraft",
  "name": "A-19 Brawler (tuned)",
  "key": "CAS1",
  "basedOn": "CAS1",
  "mode": "override",
  "values": {
    "definition.mass": 11000,
    "parameters.maxSpeed": 230.0,
    "parameters.aircraftGLimit": 8.5
  },
  "integration": {
    "autoHangars": true,
    "autoHardpoints": true,
    "hardpoints": []
  },
  "assets": [],
  "source": {
    "gameVersion": "0.35.4",
    "unityVersion": "6000.3.28f1",
    "gameClass": "AircraftDefinition",
    "packageVersion": "1.0.0"
  }
}
```

Kinds and their allowed value prefixes:

| Kind | Identity field | Allowed value prefixes | Game menu |
| --- | --- | --- | --- |
| `aircraft` | `definition.jsonKey` | `definition.`, `parameters.` | `aircraft-picker` |
| `missile` | `definition.jsonKey` | `definition.` | `unit-picker` |
| `vehicle` | `definition.jsonKey` | `definition.` | `unit-picker` |
| `weapon` | `mount.jsonKey` | `mount.`, `weapon.` | `hardpoints` |
| `map` | `map.jsonKeyPath` | `map.`, `settings.` | `map-picker` |
| `menu` | — | `menu.` | `xenon` |

Rules:

- An **override** stores only the changed fields. It must use the same `key` as `basedOn`, and it cannot change the identity field.
- A **new** entry stores every field. Its `key` must differ from `basedOn`, and its identity field must equal its `key`.
- Values must be text, number or `true`/`false`. Nested data is not supported.
- Asset paths must start with `assets/` and stay inside the package. A SHA-256 hash is optional but checked when present.
- Every entry must have a place in the Xenon menu.
- Two mods may override the same vanilla entry. Two mods may not both create a **new** entry with the same kind and key.

### `menu/xenon-menu.json`

```json
{
  "schemaVersion": 1,
  "title": "My Mod",
  "items": [
    {
      "entryId": "aircraft.cas1",
      "label": "A-19 Brawler (tuned)",
      "category": "aircraft",
      "gameMenu": "aircraft-picker",
      "order": 100,
      "description": "Changes CAS1"
    }
  ]
}
```

`XenMenuBuilder.Auto(package)` creates this document from the entries. `XenMenuBuilder.Sync(package)` keeps custom labels and order, adds missing items and drops items for removed entries.

## Repository layout

```
XENON.sln
nuget.config                  nuget.org + the BepInEx package feed
src/
  Xenon.Core/                 Shared library (netstandard2.0 + net8.0)
    Packages/                 Models, JSON policy, ids, versioning, reader, writer, validator
      XenModels.cs            Manifest, entry, menu, package, schema constants
      XenJson.cs              One JSON policy and typed scalar value helpers
      XenIds.cs               Id, slug and asset path rules
      XenVersioning.cs        Versions, ranges, game compatibility, SHA-256, build signature
      XenPackageReader.cs     Reads a .xen zip without extracting it
      XenPackageWriter.cs     Writes a stable .xen zip
      XenValidator.cs         Validation rules and menu builder
    Mods/                     Mods folder handling and load planning
      ModStore.cs             List, inspect, enable and disable .xen files
      XenModResolver.cs       Validate, resolve dependencies, reject conflicts, sign
    Editing/                  Document model for editing
      XenModDraft.cs          Draft entry, mod draft, build and save
    Scanning/                 Game folder detection and vanilla catalog
      GameInstall.cs          Steam discovery, version read from globalgamemanagers
      GameCatalog.cs          Catalog model, scanner interface, mock catalog and mock game folder
    Cli/                      Headless editor commands (XenonCli)
    Patching/                 PatcherEngine, backup manifest, logs (shared by XenonPatcher)
  Xenon.GameScanner/          RealGameScanner (AssetsTools.NET) + embedded classdata.tpk
  Xenon.Editor/               Desktop editor (Avalonia 11) and the --headless entry point
  Xenon.Loader/               BepInEx 5 plugin (netstandard2.1): Harmony patches, applier, F8 menu
  Xenon.Patcher/              Desktop patcher (Avalonia 11) + Payload/ (loader files it installs)
examples/                     Example mod packages: a19-tuned.xen, xenon-showcase.xen
tests/Xenon.Core.Tests/       xUnit tests for core, resolver, headless CLI, store and patcher
tools/make-payload.sh         Rebuilds Xenon.Loader and refreshes src/Xenon.Patcher/Payload
docs/                         Documentation (planned)
```

`src/Xenon.Patcher/Payload/` holds the exact files the patcher copies into `BepInEx/plugins/Xenon`: `Xenon.Loader.dll`, `Xenon.Core.dll`, `Xenon.Loader.deps.json` and the System.Text.Json runtime closure. Run `tools/make-payload.sh` after you change `Xenon.Loader` or `Xenon.Core`.

## What works today

All of this builds with `dotnet build XENON.sln -c Release` and the 29 tests in `tests/Xenon.Core.Tests` pass with `dotnet test XENON.sln -c Release`.

**`Xenon.Core`**

- **Package model** — manifest, content entries, menu document and package container.
- **Package reader** — reads a `.xen` zip in place, guards against unsafe paths, loads asset bytes only when asked.
- **Package writer** — validates first, writes files in a fixed order with fixed timestamps, writes via a temp file.
- **Validator** — checks manifest, ids, versions, dependencies, values, identity fields, assets and menu links, with errors and warnings.
- **Versioning** — parses `major.minor[.patch]`, matches ranges, checks game series compatibility, computes SHA-256.
- **Build signature** — `xenon-1-<hash>` from the enabled mods; `ComposeApplicationVersion` makes the game's join check reject different mod builds.
- **Mod store** — lists `mods/`, inspects each file, renames `.xen` ↔ `.xen.disabled` to enable or disable.
- **Mod resolver** — pure logic: validate, check the game series, drop duplicate ids, resolve dependencies to a stable order, reject conflicting new keys, allow stacked overrides, compute the signature and counts.
- **Game detection** — finds a Steam install, reads the game and Unity version from `globalgamemanagers`, reads `build-hash.txt`, checks the supported series (`0.35` game, `6000.3` Unity).
- **Draft editing** — `Xenon.Core.Editing`: `XenModDraft` and `XenDraftEntry` load a package or start a new one, add overrides, clone vanilla entries as new, set and reset values, attach assets, build a valid package and save it.
- **Headless commands** — `Xenon.Core.Cli`: `scan`, `new`, `override`, `clone`, `validate`, `inspect`, with `--mock` for work without the game.
- **Patcher engine** — `Xenon.Core.Patching.PatcherEngine`: checks game version, downloads or takes a local BepInEx 5.4.23.6 zip (SHA-256 checked), backs up replaced files, writes files with a journal, restores everything on unpatch, refuses to overwrite a BepInEx it did not install.
- **Mock tooling** — `MockGameFolder` and `MockGameScanner` create a fake game folder and catalog, so work can run without the game installed.

**`Xenon.GameScanner`**

- `RealGameScanner` reads `resources.assets` and the map level files with AssetsTools.NET, using the embedded class data and Mono Cecil for field names. It never writes to the game folder.
- It catalogs `AircraftDefinition`, `MissileDefinition`, `VehicleDefinition`, `WeaponMount` and `MapLoader` entries with real field names and values.
- It reads map details (airbases, runways, spawn points, roads, sea lanes) and `MapSettings` from the level files.

**`Xenon.Editor`**

- Avalonia desktop app: auto-detect or browse the game folder, scan it, search and filter game content by kind, edit values with reset to vanilla, clone an entry as new (new key and name), see the game assets an entry uses, open and save `.xen` packages, and validate with the shared validator.
- `XenonEditor --headless <command>` runs the same draft, validation and writer code from a terminal.

**`Xenon.Patcher`**

- Avalonia desktop app: detect the game, show the patch status (not patched, installed, needs cleanup, foreign BepInEx), patch the game, cleanly unpatch, open the mods folder, show the log.
- Install layout: BepInEx 5.4.23.6 in the game root plus `BepInEx/plugins/Xenon/`. Backups, manifest and logs go to `<game>/XenonPatcher/`.

**`Xenon.Loader`**

- BepInEx 5 plugin for `NuclearOption.exe` (`com.xenon.loader`). On start it reads `mods/`, resolves the enabled set and logs the multiplayer signature.
- Harmony patches are installed by name with reflection, so a missing game class is logged and never stops the game.
- It applies overrides to the encyclopedia, clones new aircraft, missiles, vehicles, weapons and maps, registers them in the game lookups, adds new aircraft to hangars and new weapons to hardpoints, and appends the build signature to `Application.version`.
- An in-game Xenon menu opens with **F8** (`ShowOnStart` and `ToggleKey` in the BepInEx config) and lists enabled, disabled and broken mods plus loader problems.

**Examples**

- `examples/a19-tuned.xen` — one override: a faster, more agile A-19 Brawler with real 0.35.4 field names.
- `examples/xenon-showcase.xen` — a new aircraft from the A-19, a new bomb from the PAB-125, a new map from Heartland, a new vehicle and a map override.

Not there yet: a CI workflow, `docs/`, and full coverage of every game class. The loader patches and the editor UI have not been tested inside a running game in this repository.

## Getting started

Requirements:

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Windows (for the game-side tools and the patcher; `Xenon.Core` builds everywhere)

Build and test the solution:

```bash
git clone https://github.com/rasperrypy/Xenon.git
cd Xenon
dotnet build XENON.sln -c Release
dotnet test XENON.sln -c Release
```

Build only the core library:

```bash
dotnet build src/Xenon.Core/Xenon.Core.csproj
```

### Install the loader in the game

1. Run `src/Xenon.Patcher/bin/Release/net8.0/XenonPatcher.exe`.
2. Pick your Nuclear Option folder (or use Auto-detect) and press **Patch game**. If you are offline, pick a local `BepInEx_win_x64_5.4.23.6.zip` first.
3. Copy `.xen` files into `<game>/mods/`. Start the game and press **F8** to see the Xenon menu.
4. Press **Clean unpatch** in XenonPatcher to remove BepInEx and Xenon and restore the backed-up files.

### Edit mods in the desktop app

Run `src/Xenon.Editor/bin/Release/net8.0/XenonEditor.exe`. Scan the game, pick a vanilla entry, change or clone it, validate and save a `.xen` file.

### Use the headless editor

```bash
XenonEditor --headless scan --game "C:/Program Files (x86)/Steam/steamapps/common/Nuclear Option"
XenonEditor --headless scan --game <folder> --mock --json
XenonEditor --headless new --game <folder> --mock --id com.example.demo --name "Demo" --author "You" --out demo.xen
XenonEditor --headless override --game <folder> --mock --mod demo.xen --kind aircraft --key CAS1 --out demo.xen --set parameters.maxSpeed=260
XenonEditor --headless clone --game <folder> --mock --mod demo.xen --kind aircraft --key CAS1 --new-key CAS1X --new-name "A-19X" --out demo.xen
XenonEditor --headless validate demo.xen --game <folder>
XenonEditor --headless inspect demo.xen
```

`--mock` reads `NuclearOption_Data/xenon-mock-catalog.json` instead of game assets. Without `--mock`, the real scanner is used (read-only).

### Using the core library

```csharp
using Xenon.Core.Packages;
using Xenon.Core.Mods;
using Xenon.Core.Scanning;

// Find the game and check its version
var install = GameDetector.Inspect(GameDetector.FindSteamInstall());
Console.WriteLine(install.VersionLine); // Nuclear Option 0.35.4 (Unity 6000.3.28f1, build ...)

// Validate a package file before use
var result = XenPackageReader.ValidateFile("mods/my-mod.xen", install.GameVersion);
Console.WriteLine(result.Format());

// Resolve all mods in mods/ and get the multiplayer signature
var store = new ModStore(install.GameDirectory, install.GameVersion);
var plan = XenModResolver.Resolve(store.BuildCandidates(), install.GameVersion);
Console.WriteLine($"{plan.Enabled.Count} mods active, signature {plan.Signature}");

foreach (var failed in plan.Failed)
    Console.WriteLine($"Skipped {failed.FileName}: {failed.Reason}");
```

Turn a mod on or off:

```csharp
var store = new ModStore(install.GameDirectory, install.GameVersion);
var toggle = store.SetEnabled("com.example.my-mod", enabled: false);
Console.WriteLine(toggle.Message);
```

## Development steps so far

| Step | Description | State |
| --- | --- | --- |
| **0. Research** | Probe the game files: Unity version 6000.3, asset bundles, class layout for aircraft, missiles, vehicles, weapons and maps. | Done (local notes, not in repo) |
| **1. Package format** | Define `.xen` as a zip with `manifest.json`, `content/*.json`, `menu/xenon-menu.json` and `assets/`. Write the models and JSON policy. | Done |
| **2. Read and write** | `XenonPackageReader` and `XenonPackageWriter` with safe paths, fixed timestamps and atomic replace. | Done |
| **3. Validation** | `XenValidator` with error codes, warnings, identity rules and menu consistency. | Done |
| **4. Versioning** | Version parse, dependency ranges, game series compatibility, SHA-256 and the multiplayer build signature. | Done |
| **5. Mods folder** | `ModStore` for listing, inspecting and toggling `.xen` files. | Done |
| **6. Load planning** | `XenModResolver`: validate, check game version, dedupe, resolve dependencies, reject conflicts, compute signature. | Done |
| **7. Game detection** | `GameDetector` finds the Steam install and reads the game and Unity versions. Mock folder and catalog for headless work. | Done |
| **8. Draft editing** | `XenModDraft` and `XenDraftEntry`: add overrides, clone as new, edit values, build and save a package. | Done |
| **9. Real scanner** | `Xenon.GameScanner`: `RealGameScanner` reads `resources.assets` and level files, writes the full vanilla catalog with maps, airbases and spawn points. | Done |
| **10. Patcher engine** | `PatcherEngine`: install BepInEx 5.4.23.6 and the loader with backups, manifest, journal, logs and clean unpatch. | Done |
| **11. Loader** | `Xenon.Loader`: BepInEx plugin, `mods/` folder, overrides, new entries, hangars, hardpoints, maps, signature in `Application.version`, F8 menu. | Done (needs in-game testing) |
| **12. Editor** | `Xenon.Editor`: Avalonia app plus `--headless` commands to scan, edit, clone, validate, save and inspect. | Done |
| **13. Patcher app** | `Xenon.Patcher`: Avalonia app with status, patch, unpatch, log and mods folder. | Done |
| **14. Tests and examples** | 29 xUnit tests for core, resolver, headless CLI, store and patcher; two example packages in `examples/`. | Done |
| **15. CI** | GitHub Actions workflow: build on push, run tests. | Next |

## Roadmap

### v0.1 — Core library
- [x] `.xen` package model, reader and writer
- [x] Validator with clear error codes
- [x] Versioning, dependency ranges and build signature
- [x] Mod store and mod resolver
- [x] Game folder detection and mock catalog
- [x] `Xenon.Core` added to `XENON.sln`
- [x] Add a `dotnet test` project and cover the validator, resolver and signature
- [x] Example packages in `examples/` and their tests in `tests/`
- [ ] GitHub Actions workflow: build on push, run tests, upload artifacts

### v0.2 — Scanner
- [x] `RealGameScanner` console-ready scanner: read `resources.assets` and level files with AssetsTools.NET
- [x] Catalog aircraft, missiles, vehicles, weapons and maps with real field names and values
- [x] Map details: airbases, runways, roads, sea lanes, spawn points
- [ ] Find model, prefab and texture assets for each entry
- [ ] Write `xenon-catalog.json` with game version and hash
- [ ] Unit tests against a saved catalog snapshot

### v0.3 — Patcher and loader
- [x] `PatcherEngine`: apply overrides (change only listed fields)
- [x] Apply new entries: clone a vanilla object, set the key, register it in game registries
- [x] Auto-integration into hangars and hardpoints
- [x] `Xenon.Patcher` desktop app: patch, unpatch, backups, logs
- [x] `Xenon.Loader` plugin: load on start, show enabled, disabled and broken mods in the in-game Xenon menu (F8)
- [x] Append the build signature to `Application.version` so mismatched builds cannot join
- [ ] In-game testing pass on a real 0.35.4 install
- [ ] Hot reload: press a key to re-read the mods folder
- [ ] Loader support for custom asset bundles (models, textures)

### v0.4 — Editor
- [x] Draft model in `Xenon.Core.Editing`: override, clone as new, edit, reset, build, save
- [x] Desktop app: open a game folder (auto-detect) and load the catalog
- [x] Search and filter vanilla entries, edit values, reset to vanilla
- [x] Clone an entry into a new one
- [x] Validate with the same validator as the loader; save and load `.xen` packages
- [x] Headless commands: `scan`, `new`, `override`, `clone`, `validate`, `inspect`
- [ ] Pick hangar and hardpoint integration targets in the editor
- [ ] Asset bundles with role and preview
- [ ] Drag-and-drop install to `mods/`

### v0.5 — Community and polish
- [ ] More CLI commands: `xenon list`, `xenon install <file.xen>`, `xenon doctor`
- [ ] Package update check and one-click install
- [ ] Modpack support: a package with only dependencies
- [ ] Diff view between two versions of a package
- [ ] Documentation in `docs/` (game notes, field reference, mod author guide)

### v1.0 — Stable
- [ ] Frozen schema version 1 with a migration tool for future schema versions
- [ ] Signed releases for loader, editor and scanner
- [ ] Full test coverage of the core library
- [ ] Game update guide: how a new Nuclear Option series is added

## Ideas for the future

These are my suggestions beyond the obvious roadmap. None are built yet.

1. **`xenon doctor` command.** Checks the game folder, the mods folder, every package, and prints one clear report. Good first help for new users.
2. **Shareable mod links.** The editor exports a `xenon://install?url=...` link or a small `.xenpack` file. A friend opens it and Xenon installs the mod and its dependencies.
3. **Conflict explainer.** When two mods change the same value, show both changes and let the user choose which mod wins. The resolver today allows stacked overrides and rejects conflicts between new keys; a later version could add explicit load order.
4. **Vanilla diff after a game update.** Save the catalog per game version. After an update, Xenon shows which fields changed and which mods need attention.
5. **Package templates.** `xenon new aircraft` creates a small valid package with one override, ready to open in the editor.
6. **Multiplayer signature panel.** A small overlay or menu page that shows your signature and the required mod set for a server/lobby.
7. **Localization.** Menu labels and descriptions in the author's language, with a fallback to English.
8. **Package signing (optional).** Authors can sign a package with a key. Xenon can show "signed by the author of previous version", which helps users trust downloads.
9. **Automated game-folder tests.** A hidden CI job that runs the scanner on a real install and reports when a game update breaks the catalog.
10. **Dry-run preview.** `XenonPatching.Preview(plan)` returns the final value of every changed field before anything is applied, so tests and the editor can show "what the game will see".

## Contributing

1. Open an issue to discuss a bug or a feature.
2. Fork the repository and create a branch: `feature/short-name` or `fix/short-name`.
3. Keep the core library pure: no Unity references in `Xenon.Core`.
4. Follow the existing naming: types start with `Xen`, JSON is camelCase, one JSON policy from `XenJson.Options`.
5. Run `dotnet build XENON.sln -c Release` and `dotnet test XENON.sln -c Release` before you open a pull request.
6. If you change `Xenon.Loader` or `Xenon.Core`, run `tools/make-payload.sh` and commit the refreshed `src/Xenon.Patcher/Payload/` files.
7. Describe what you changed and how you checked it.

Never commit game files, game assemblies, decompiled game code or downloaded tools. `.research/` and `.freebuff/` are ignored on purpose.

## Disclaimer

Xenon is an unofficial fan project. It is not affiliated with or supported by the developers of Nuclear Option. All game assets and code belong to their owners. Use Xenon only with a legally owned copy of the game.

No license has been chosen yet.
