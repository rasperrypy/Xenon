# Xenon

**A mod framework for [Nuclear Option](https://store.steampowered.com/app/2168680/Nuclear_Option/).**

Xenon lets people change and add aircraft, missiles, vehicles, weapons and maps with small, readable `.xen` mod packages. A package contains plain JSON files and optional assets. One editor makes them, one loader applies them in the game, and a scanner reads the vanilla game data so the editor can show real fields and values.

> Xenon is an early work in progress. Today the repository contains the shared core library (`Xenon.Core`). The editor, loader and scanner apps are planned. See [Status](#what-works-today) and [Roadmap](#roadmap).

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
| **Xenon.Core** | Shared logic: package model, read/write, validation, versioning, mod store, dependency resolver, game detection | **Started** |
| **Xenon.GameScanner** | Reads the installed game and builds a catalog of vanilla entries | Planned (mock catalog exists) |
| **Xenon.Editor** | Desktop app to browse vanilla entries, change values, clone entries and save a `.xen` package | Planned |
| **Xenon.Patcher** | Applies a resolved mod plan to the game in memory | Planned |
| **Xenon.Loader** | In-game plugin that loads enabled `.xen` files from `mods/` and keeps multiplayer builds in sync | Planned |

## Design goals

1. **Data, not code.** A mod is JSON plus assets. It never runs arbitrary code.
2. **Readable and diffable.** Packages are zip files with stable ordering and fixed timestamps, so the same content always gives the same bytes.
3. **Safe by default.** Every package is validated before the game uses it. Bad packages fail with a clear message and never crash the game.
4. **Version aware.** A mod states the game version it was built for. Xenon checks the game series and warns about patch differences.
5. **Multiplayer first.** Every enabled mod set produces a short build signature. Players with different mod builds cannot join each other by mistake.
6. **Deterministic.** No hidden state. The loader uses the same resolver that the tests use.

## How it works

```
                  ┌────────────────────┐
  Nuclear Option  │   Xenon.GameScanner │  reads vanilla Unity assets
  game folder ───▶│   (builds catalog)  │──────┐
                  └────────────────────┘      │
                                              ▼
                                     ┌────────────────┐      .xen file
                                     │  Xenon.Editor   │◀─── (mod author)
                                     │ override / new  │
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
                  │   Xenon.Patcher     │  applies overrides + new entries
                  └────────────────────┘
```

Key terms:

- **Vanilla entry** — an object that already exists in the game, found by its `jsonKey` (for example an aircraft `CAS1`).
- **Override** — an entry that changes some fields of a vanilla entry. It keeps the same key.
- **New entry** — a new object cloned from a vanilla entry. It gets its own key and stores every field.
- **Integration** — rules that place a new entry into game menus (hangars, hardpoints).
- **Signature** — `xenon-1-<12 hex chars>`; a hash of every enabled mod's id, version and file hash.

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
    Cli/ Examples/ Patching/   (planned)
  Xenon.GameScanner/          Planned scanner app (holds AssetsTools class data)
  Xenon.Editor/               Planned editor app
  Xenon.Loader/               Planned in-game loader
  Xenon.Patcher/              Planned patcher
docs/                         Documentation (planned)
examples/                     Example mod packages (planned)
tests/                        Automated tests (planned)
```

## What works today

All of the following is in `Xenon.Core` and compiles for both `netstandard2.0` and `net8.0`:

- **Package model** — manifest, content entries, menu document and package container.
- **Package reader** — reads a `.xen` zip in place, guards against unsafe paths, loads asset bytes only when asked.
- **Package writer** — validates first, writes files in a fixed order with fixed timestamps, writes via a temp file.
- **Validator** — checks manifest, ids, versions, dependencies, values, identity fields, assets and menu links, with errors and warnings.
- **Versioning** — parses `major.minor[.patch]`, matches ranges, checks game series compatibility, computes SHA-256.
- **Build signature** — `xenon-1-<hash>` from the enabled mods; `ComposeApplicationVersion` makes the game's join check reject different mod builds.
- **Mod store** — lists `mods/`, inspects each file, renames `.xen` ↔ `.xen.disabled` to enable or disable.
- **Mod resolver** — pure logic: validate, check the game series, drop duplicate ids, resolve dependencies to a stable order, reject conflicts, compute the signature and counts.
- **Game detection** — finds a Steam install, reads the game and Unity version from `globalgamemanagers`, reads `build-hash.txt`, checks the supported series (`0.35` game, `6000.3` Unity).
- **Draft editing** — `Xenon.Core.Editing`: `XenModDraft` and `XenDraftEntry` load a package or start a new one, add overrides, clone vanilla entries as new, set and reset values, attach assets, build a valid package and save it. The desktop editor and a headless tool can share this model.
- **Mock tooling** — `MockGameFolder` and `MockGameScanner` create a fake game folder and catalog, so work can run without the game installed.

Not there yet: the real game scanner, the editor, the patcher and the loader plugin. The resolver and validator are pure functions and ready for the loader to call.

## Getting started

Requirements:

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Windows (for the game-side tools; `Xenon.Core` builds everywhere)

Build the solution:

```bash
git clone https://github.com/rasperrypy/Xenon.git
cd Xenon
dotnet build XENON.sln -c Release
```

Build only the core library:

```bash
dotnet build src/Xenon.Core/Xenon.Core.csproj
```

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
| **8. Draft editing** | `XenModDraft` and `XenDraftEntry`: add overrides, clone as new, edit values, build and save a package. | Done (library) |
| **9. Real scanner** | `Xenon.GameScanner`: walk Unity assets and write a full vanilla catalog. | Next |
| **10. Patcher** | `Xenon.Patcher`: apply the resolved plan to game data. | Planned |
| **11. Loader** | `Xenon.Loader`: in-game plugin, `mods/` folder, menu integration, signature in `Application.version`. | Planned |
| **12. Editor** | `Xenon.Editor`: browse the catalog, edit values, clone entries, attach assets, save and validate. | Planned |
| **13. Tests and CI** | Unit tests for core, sample packages, GitHub Actions build. | Planned |

## Roadmap

### v0.1 — Core library (now)
- [x] `.xen` package model, reader and writer
- [x] Validator with clear error codes
- [x] Versioning, dependency ranges and build signature
- [x] Mod store and mod resolver
- [x] Game folder detection and mock catalog
- [x] `Xenon.Core` added to `XENON.sln`
- [ ] Add a `dotnet test` project and cover the validator, resolver and signature
- [ ] Example packages in `examples/` and their tests in `tests/`
- [ ] GitHub Actions workflow: build on push, upload artifacts

### v0.2 — Scanner
- [ ] `Xenon.GameScanner` console tool: read `resources.assets`, level files and asset bundles
- [ ] Catalog aircraft, missiles, vehicles, weapons and maps with real field names and values
- [ ] Find model, prefab and texture assets for each entry
- [ ] Map details: airbases, runways, roads, spawn points
- [ ] Write `xenon-catalog.json` with game version and hash
- [ ] Unit tests against a saved catalog snapshot

### v0.3 — Patcher and loader
- [ ] `Xenon.Patcher`: apply overrides (change only listed fields)
- [ ] Apply new entries: clone a vanilla object, set the key, register it in game registries
- [ ] Auto-integration into hangars and hardpoints
- [ ] `Xenon.Loader` plugin: load on start, show enabled, disabled and broken mods in the in-game Xenon menu
- [ ] Append the build signature to `Application.version` so mismatched builds cannot join
- [ ] Hot reload: press a key to re-read the mods folder

### v0.4 — Editor
- [x] Draft model in `Xenon.Core.Editing`: override, clone as new, edit, reset, build, save
- [ ] Desktop app: open a game folder (auto-detect) and load the catalog
- [ ] Search and filter vanilla entries
- [ ] Edit values with type hints and reset to vanilla
- [ ] Clone an entry into a new one and pick integration targets
- [ ] Attach asset bundles with role and preview
- [ ] Live validation panel using the same validator as the loader
- [ ] Save, load and export `.xen` packages; drag-and-drop install to `mods/`

### v0.5 — Community and polish
- [ ] CLI: `xenon validate`, `xenon pack`, `xenon list`, `xenon install <file.xen>`, `xenon doctor`
- [ ] Package update check and one-click install
- [ ] Modpack support: a package with only dependencies
- [ ] Diff view between two versions of a package
- [ ] Documentation in `docs/` and example mods

### v1.0 — Stable
- [ ] Frozen schema version 1 with a migration tool for future schema versions
- [ ] Signed releases for loader, editor and scanner
- [ ] Full test coverage of the core library
- [ ] Game update guide: how a new Nuclear Option series is added

## Ideas for the future

These are my suggestions beyond the obvious roadmap. None are built yet.

1. **`xenon doctor` command.** Checks the game folder, the mods folder, every package, and prints one clear report. Good first help for new users.
2. **Shareable mod links.** The editor exports a `xenon://install?url=...` link or a small `.xenpack` file. A friend opens it and Xenon installs the mod and its dependencies.
3. **Conflict explainer.** When two mods change the same value, show both changes and let the user choose which mod wins instead of failing outright. The resolver today rejects conflicts between new keys; a later version could add explicit load order.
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
5. Run `dotnet build XENON.sln -c Release` before you open a pull request.
6. Describe what you changed and how you checked it.

Never commit game files, game assemblies, decompiled game code or downloaded tools. `.research/` and `.freebuff/` are ignored on purpose.

## Disclaimer

Xenon is an unofficial fan project. It is not affiliated with or supported by the developers of Nuclear Option. All game assets and code belong to their owners. Use Xenon only with a legally owned copy of the game.

No license has been chosen yet.
