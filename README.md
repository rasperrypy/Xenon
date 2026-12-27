<div align="center">

# Xenon

**A modding toolset for Nuclear Option 0.35.x**

Editor with 3D Workshop · safe patcher · BepInEx 5 loader and F8 menu · read-only game scanner

[![Release](https://img.shields.io/github/v/release/rasperrypy/Xenon?style=for-the-badge&label=release&color=2ea043)](https://github.com/rasperrypy/Xenon/releases)
[![Downloads](https://img.shields.io/github/downloads/rasperrypy/Xenon/total?style=for-the-badge&label=downloads&color=2ea043)](https://github.com/rasperrypy/Xenon/releases)
[![CI](https://img.shields.io/github/actions/workflow/status/rasperrypy/Xenon/ci.yml?branch=main&style=for-the-badge&label=CI)](https://github.com/rasperrypy/Xenon/actions/workflows/ci.yml)
[![Release workflow](https://img.shields.io/github/actions/workflow/status/rasperrypy/Xenon/release.yml?branch=main&style=for-the-badge&label=release%20zip)](https://github.com/rasperrypy/Xenon/actions/workflows/release.yml)
[![Stars](https://img.shields.io/github/stars/rasperrypy/Xenon?style=for-the-badge&logo=github&color=blue)](https://github.com/rasperrypy/Xenon/stargazers)
[![Wiki](https://img.shields.io/badge/docs-wiki-4c1?style=for-the-badge&logo=github)](https://github.com/rasperrypy/Xenon/wiki)

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/download/dotnet/8.0)
![Windows](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white)
![Game](https://img.shields.io/badge/Nuclear%20Option-0.35.x-24292f?style=for-the-badge)
![BepInEx](https://img.shields.io/badge/BepInEx-5.4.23.6-ff6f00?style=for-the-badge)
![Tests](https://img.shields.io/badge/tests-88%20passing-2ea043?style=for-the-badge)
![License](https://img.shields.io/badge/license-not%20chosen-lightgrey?style=for-the-badge)

</div>

## What is Xenon

Xenon lets you change Nuclear Option aircraft, missiles, ground vehicles, weapons and maps, and add new ones. A mod is one `.xen` file: a ZIP with readable JSON and optional assets.

| Component | What it does |
| --- | --- |
| **XenonEditor** | Browse the game catalog, add overrides, clone entries as new, validate and save `.xen` packages |
| **3D Workshop** | Edit real game meshes, OBJ meshes, parts, hardpoints, colours, warhead values and map settings |
| **XenonPatcher** | Install BepInEx 5 and the Xenon loader with backups, manage installed mods, clean unpatch |
| **Xenon Loader** | BepInEx 5 plugin: applies mods at runtime, adds the F8 menu, signs the multiplayer version |
| **Headless CLI** | `XenonEditor --headless` for scripted `scan`, `new`, `override`, `clone`, `validate`, `inspect` |
| **Core libraries** | Package format, validator, resolver, scanner, 3D Workshop library and 88 xUnit tests |

## Status

- Build: Release solution builds with 0 warnings and 0 errors. Tests: **88 passed**.
- **In game 2026-12-26:** loader started, 1 mod, 3 new missile definitions, 15 generated loadout mounts, 6 workshop scenes applied. F8 menu, hangar mounts and a modded GPO-N in the cockpit were seen.
- **In game 2026-12-27:** cloned-prefab lifetime and prefab-hash fix. Loader log had no warnings; the clones were kept, given unique hashes and registered with the client object manager; a KR-67 Ifrit with a GPO-N (250kt) forward-weapon-bay row selected spawned and flew; `Player.log` had 0 exceptions. The game does not log which same-name row was equipped, so a generated mount in flight is still unproven (see [docs/VERIFICATION.md](docs/VERIFICATION.md)).
- **Not yet verified in game:** firing and blast/damage, new aircraft, vehicles, weapons and maps, real `ordnance.blastYield`/`pierceDamage` effects, mesh in flight, multiplayer version check and clean unpatch on the real folder. See [docs/VERIFICATION.md](docs/VERIFICATION.md).

## Quick start

1. **Download** `Xenon-<version>-win-x64.zip` from [Releases](https://github.com/rasperrypy/Xenon/releases) and extract it. You need the [.NET 8 runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
2. **Patch:** close the game, run `XenonPatcher.exe`, press **Patch game**. It installs BepInEx 5.4.23.6, the loader and `<game>/mods`.
3. **Play:** copy `examples/a19-tuned.xen` or `examples/xenon-showcase.xen` into `<game>/mods`, then start Nuclear Option.
4. **In game:** press **F8** for the Xenon menu. Check `<game>/BepInEx/LogOutput.log` for `[Xenon]` lines.

Full guides: [Wiki](https://github.com/rasperrypy/Xenon/wiki) · [Patching](https://github.com/rasperrypy/Xenon/wiki/Patching-the-Game) · [Making a mod](https://github.com/rasperrypy/Xenon/wiki/Making-a-Mod) · [FAQ](https://github.com/rasperrypy/Xenon/wiki/FAQ-and-Troubleshooting)

## Screenshots

| | |
| --- | --- |
| ![Xenon Editor](screenshots/01-editor-showcase-mod.png) Editor: showcase mod | ![3D Workshop plane](screenshots/02-workshop-plane.png) 3D Workshop: plane |
| ![3D Workshop missile](screenshots/03-workshop-missile.png) 3D Workshop: missile | ![3D Workshop nuke](screenshots/04-workshop-nuke.png) 3D Workshop: nuke |
| ![3D Workshop car](screenshots/05-workshop-car.png) 3D Workshop: ground vehicle | ![3D Workshop map](screenshots/06-workshop-map.png) 3D Workshop: map preview |
| ![XenonPatcher](screenshots/07-patcher.png) Patcher: 0.35.4 patched | ![F8 Xenon menu](screenshots/08-in-game-xenon-menu-added-content.png) In game: F8 menu |
| ![Cockpit with modded GPO-N](screenshots/09-in-game-cockpit-modded-weapon.png) In game: modded GPO-N | ![Generated mounts](screenshots/10-in-game-loadout-generated-mounts.png) In game: generated mounts |

More detail: [screenshots/README.md](screenshots/README.md).

## Build

```bash
git clone https://github.com/rasperrypy/Xenon.git
cd Xenon
dotnet build XENON.sln -c Release
dotnet test tests/Xenon.Core.Tests/Xenon.Core.Tests.csproj -c Release --no-build
```

- Apps: `src/Xenon.Editor/bin/Release/net8.0/XenonEditor.exe` and `src/Xenon.Patcher/bin/Release/net8.0/XenonPatcher.exe`.
- Close running Xenon apps before building: they lock their DLLs.
- After a loader change, run `bash tools/make-payload.sh` to refresh `src/Xenon.Patcher/Payload`.
- **CI** builds and tests every push and pull request. **Release** publishes `Xenon-<version>-win-x64.zip` when `<Version>` in `src/Xenon.Core/Xenon.Core.csproj` has no matching `v*` tag, or when a `v*` tag is pushed. See [CI and releases](https://github.com/rasperrypy/Xenon/wiki/CI-and-Releases).

## Command line

```bash
XenonEditor=src/Xenon.Editor/bin/Release/net8.0/XenonEditor.exe
Game="C:/Program Files (x86)/Steam/steamapps/common/Nuclear Option"

"$XenonEditor" --headless help
"$XenonEditor" --headless scan --game "$Game"
"$XenonEditor" --headless validate examples/xenon-showcase.xen --game "$Game"
"$XenonEditor" --headless inspect examples/xenon-showcase.xen
```

Commands: `scan`, `new`, `override`, `clone`, `validate`, `inspect`. Options are listed on [Headless CLI](https://github.com/rasperrypy/Xenon/wiki/Headless-CLI).

## Mods and recovery

| Task | How |
| --- | --- |
| Enable / disable a mod | Rename `.xen` <-> `.xen.disabled`, or use the button in XenonPatcher or the F8 menu. Restart the game to apply. |
| Remove a mod | Delete or move its `.xen` file out of `<game>/mods`. |
| Remove the loader | Close the game, press **Clean unpatch** in XenonPatcher. Backups are verified, created files removed, your files kept. |
| Logs | `<game>/BepInEx/LogOutput.log` (loader), `<game>/XenonPatcher/logs/patcher-*.log` (patcher). |

## Project layout

| Path | Role |
| --- | --- |
| `src/Xenon.Core/` | Package format, validation, resolver, draft editing, CLI, patcher engine |
| `src/Xenon.GameScanner/` | Read-only scanner and real game mesh reader (AssetsTools.NET) |
| `src/Xenon.Workshop/` | 3D Workshop library: scenes, OBJ tools, modules, export |
| `src/Xenon.Editor/` | XenonEditor desktop app, 3D Workshop window, `--headless` mode |
| `src/Xenon.Patcher/` | XenonPatcher desktop app and `Payload/` (loader + core) |
| `src/Xenon.Loader/` | BepInEx 5 plugin: mod loading, runtime clones, F8 menu |
| `tests/Xenon.Core.Tests/` | 88 xUnit tests |
| `examples/` | Valid example `.xen` packages (`a19-tuned.xen`, `xenon-showcase.xen`) |
| `tools/make-payload.sh` | Rebuilds `src/Xenon.Patcher/Payload` |
| `screenshots/`, `docs/`, `.github/workflows/` | Gallery, detailed docs, CI and release workflows |

## Documentation

- [Wiki](https://github.com/rasperrypy/Xenon/wiki) - full user and developer guide.
- [Package format](docs/PACKAGE-FORMAT.md) - `.xen` format and validation rules.
- [Architecture](docs/ARCHITECTURE.md) - projects, data flow, patcher safety, loader hooks.
- [Game notes](docs/GAME-NOTES.md) and [deep dive](docs/GAME-DEEP-DIVE.md) - Nuclear Option 0.35.4 findings.
- [Verification](docs/VERIFICATION.md) - what was tested, seen in game and still open.
- [Screenshots](screenshots/README.md) - gallery index and captions.

## Notes

- Xenon is an unofficial fan project. It is not affiliated with or supported by Shockfront Studios. Use it only with a legally owned copy of Nuclear Option.
- No game files, game assemblies, decompiled code or downloaded tools are committed. `.research/` and build outputs are ignored.
- No license has been chosen yet.
