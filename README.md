# Xenon

Xenon is a modding toolset for **Nuclear Option** (Unity 6, game version 0.35.x, Steam app 2168680). It includes a desktop editor with a 3D Workshop, a safe patcher, an in-game BepInEx 5 loader and menu, a read-only game scanner, and a shared core library.

A Xenon mod is one `.xen` file: a ZIP with readable JSON and optional assets. Mods can:

- change values of existing aircraft, missiles, ground vehicles, weapons and maps (overrides);
- add new aircraft, missiles, vehicles, weapons and maps by cloning the game's own prefabs and definitions at runtime;
- place new content in the normal hangars, hardpoints and map picker through the loader;
- be enabled or disabled from XenonPatcher or from the in-game Xenon menu (F8 by default).

> **Status:** everything below builds, the test suite has 85 passing tests, the editor and patcher were launched and checked on this PC, the 3D Workshop export path was tested in a headless harness on the real game files, and the read-only scanner works on the installed 0.35.4 game. **The in-game loader has not been run inside Nuclear Option yet**, and the patcher has only been exercised on mock installs, not on the real game folder. Runtime behaviour of the loader, 3D Workshop assets in game, new content, maps, menus and the multiplayer version check is **UNVERIFIED IN GAME**. See [docs/VERIFICATION.md](docs/VERIFICATION.md).

## Requirements

- Windows 10/11 x64 (the game-side tools are Windows-only).
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
- Nuclear Option 0.35.x with Unity 6000.3 (Steam install, usually `C:\Program Files (x86)\Steam\steamapps\common\Nuclear Option`).
- Internet access once, to download the official BepInEx 5.4.23.6 x64 zip, or a local copy of that zip.

No game files are included in this repository.

## 1. Build

```bash
git clone https://github.com/rasperrypy/Xenon.git
cd Xenon
dotnet build XENON.sln -c Release
```

The apps are written to:

- `src/Xenon.Patcher/bin/Release/net8.0/XenonPatcher.exe`
- `src/Xenon.Editor/bin/Release/net8.0/XenonEditor.exe`

XenonPatcher ships the loader payload from `src/Xenon.Patcher/Payload`. If that folder is missing after a fresh clone, rebuild it with:

```bash
bash tools/make-payload.sh
```

## 2. Patch the game with XenonPatcher

Close Nuclear Option first. Start `XenonPatcher.exe`.

1. XenonPatcher finds the Steam install automatically. Use **Browse...**, **Auto-detect** or **Refresh** if needed. The header shows the detected game version and whether it is supported. Only 0.35.x with Unity 6000.3 is accepted.
2. On the **1. Patch game** tab press **Patch game**. XenonPatcher:
   - downloads the official BepInEx 5.4.23.6 x64 archive and verifies its SHA-256, or uses a zip you choose with **Use local BepInEx 5 zip...**;
   - copies every existing file it will replace (for example `changelog.txt`) into `<game>/XenonPatcher/backups/baseline/files` and writes a journal;
   - installs BepInEx and the Xenon loader into `<game>/BepInEx/plugins/Xenon`;
   - creates `<game>/mods` for `.xen` files;
   - writes a timestamped log to `<game>/XenonPatcher/logs`.
3. If another BepInEx or `winhttp.dll` is already present and was not installed by XenonPatcher, it refuses to touch the game.
4. **2. Installed mods** lists every `.xen` in `mods/`, shows validation problems, and enables or disables a mod by renaming it between `.xen` and `.xen.disabled`.
5. **Clean unpatch** restores every original file, removes every file and folder XenonPatcher created (including the BepInEx runtime log, generated configs and cache that appear after the game has run), leaves your own files in place, and reports anything it left behind. Operation logs stay in `<game>/XenonPatcher/logs`; the backup record is removed after a successful unpatch.

The real game folder has **not** been patched by XenonPatcher during development. Patch/unpatch safety is covered by tests on temporary mock installs only, so keep the baseline backup folder until you are satisfied.

## 3. Make or edit a mod with Xenon

Start `XenonEditor.exe`.

1. The editor scans the game folder read-only on startup (about 4 seconds) and shows 320 entries for 0.35.4: 16 aircraft, 44 missiles, 49 ground vehicles, 208 weapons and 3 maps with their airbases, roads, spawn points and settings.
2. Pick **Game content** on the left to browse entries and values. Select **My mod** after you create or open a package.
3. Press **New mod** (or **Open .xen...**). Fill in the ID, name, author and version in the dialog.
4. On a game entry choose **Add override** to change values of the vanilla entry, or **Clone as new...** to copy it and its game model into a new entry with its own key. Edit values in **My mod**; changed fields are highlighted and can be reset. For new entries you can also set hardpoint targets and toggle automatic hangar/hardpoint placement.
5. **Validate** runs the same validator as the loader. **Save** / **Save as...** write one `.xen` package. Save it to `<game>/mods` to install it, or anywhere else to share it.

Map settings (`settings.*`) and map fields (`map.*`) are editable. Airbases, roads and spawn points are shown read-only.

New aircraft, missiles, vehicles, weapons and maps use **runtime cloning** of the installed game's models and prefabs. The loader code exists, but this has not been tested in game; see [docs/VERIFICATION.md](docs/VERIFICATION.md).

### 3D Workshop

The editor includes a 3D Workshop for planes, missiles and nukes, ground vehicles (cars) and maps. Start the editor, scan the game, then press **3D Workshop**.

1. Pick a base model on the left. Filters: All content, Planes, Missiles & ordnance, Nukes, Cars & ground vehicles, Maps; search by name or key.
2. Press **Open copy as new entry** to clone it into the open mod, or **Open as override** to edit vanilla values. An override saves values only; its mesh and parts are preview only and are not exported. **Open selected mod entry** reopens an entry already in the mod. If no mod is open, the workshop creates `com.owner.mymod` with the scanned game version.
3. The viewport shows one representative real game mesh for the base model, or a clearly labelled preview box or terrain grid when a real mesh cannot be loaded. Left-drag orbits, the mouse wheel zooms, right-drag pans, **Reset view** restores the camera.
4. Mesh: **Import OBJ...** replaces the mesh with your own Wavefront OBJ, **Export OBJ...** saves the current mesh, and **Reload game mesh** loads the game mesh again.
5. Edit material colours, parts (add from templates, remove, hide/show, position, scale, material), hardpoint markers (name, position, weapon key, aircraft key, index), presets and stat fields (flight, mass, warhead, vehicle, map settings and so on).
6. **Preview export** checks the package and assets without writing a file. **Save .xen** / **Save as...** write the mod. For each new entry the workshop adds `assets/workshop/<entryId>.json`, `assets/meshes/<entryId>.obj` and `assets/materials/<entryId>.json`, then validates and saves through the same path as the rest of the editor. An override is saved with its values only; any old workshop assets on that override are removed.

The loader reads the workshop assets for **new** entries: it builds a mesh, replaces one representative renderer, recolours cloned materials, adds visible part markers, and uses the map latitude or size as a fallback. Generated preview meshes (preview boxes, map grid) are never applied to game models. Only one representative renderer is re-meshed, part markers are simple generated cubes, and textures are not exported. All of this is **UNVERIFIED IN GAME**.

## 4. Try the example packages

Copy one or both files from `examples/` into `<game>/mods`:

- `a19-tuned.xen` changes five values of `CAS1` (A-19 Brawler): max speed 235, G limit 8.5, corner speed 215, mass 10400, value 40. Use this first to check value overrides.
- `xenon-showcase.xen` contains six entries: new aircraft `SAH-70 Vigilant` (from `CAS1`), new missile/bomb definition `PAB-125HDX` (from `bomb_125_HD`), new vehicle `AFV6-X` (from `6x6_1_AA`), new gunpod `XG-13 Gunpod` (from `Gunpod12.7mm`, with `weapon.pierceDamage` 220 and `weapon.blastDamage` 0.05, and an explicit hardpoint target on the new aircraft), new map `Xenon Valley` (from `Heartland`, latitude 46.5), and an override of `6x6_1_AA`.

Loader support for the showcase (all **UNVERIFIED IN GAME**): a new missile definition now generates up to 8 complete loadout mount clones from vanilla mounts that use the same base missile, so `PAB-125HDX` may appear in the loadout of aircraft that offered `bomb_125_HD`. New weapon clones based on bomb or missile mounts now clone the projectile prefab and link it to a matching new missile definition from the same mod when one exists. Real warhead yield and penetration come from the prefab's `Missile.blastYield` and `Missile.pierceDamage`; `weapon.blastDamage` is display data and is not copied into them, so cloning a nuke keeps the base prefab's real yield. See [docs/VERIFICATION.md](docs/VERIFICATION.md).

Both packages validate for game 0.35.4. Start the game after adding them. Check `BepInEx/LogOutput.log` for `[Xenon]` lines and press **F8** in game for the Xenon menu. A disabled file is renamed `.xen.disabled`; restart the game to apply an enable/disable change.

## 5. Headless editor (CLI)

The same editor executable has a headless mode that uses the same draft, writer and validator as the desktop app. This is useful for scripted builds and tests:

```bash
XenonEditor=src/Xenon.Editor/bin/Release/net8.0/XenonEditor.exe
Game="C:/Program Files (x86)/Steam/steamapps/common/Nuclear Option"

"$XenonEditor" --headless help
"$XenonEditor" --headless scan --game "$Game"
"$XenonEditor" --headless validate examples/xenon-showcase.xen --game "$Game"
"$XenonEditor" --headless inspect examples/xenon-showcase.xen
```

Create and edit a package from the command line:

```bash
"$XenonEditor" --headless new --game "$Game" --id com.owner.my-mod --name "My Mod" --author Owner --out my-mod.xen
"$XenonEditor" --headless override --game "$Game" --mod my-mod.xen --kind aircraft --key CAS1 --out my-mod.xen --set parameters.maxSpeed=240 --set definition.mass=11000
"$XenonEditor" --headless clone --game "$Game" --mod my-mod.xen --kind aircraft --key CAS1 --new-key SAH70X --new-name "SAH-70X" --out my-mod.xen --set parameters.maxSpeed=260
```

Commands are `scan`, `new`, `override`, `clone`, `validate` and `inspect`. `--mock` reads `NuclearOption_Data/xenon-mock-catalog.json` instead of game assets, for tests on a fake game folder. `--help` lists every option.

## 6. Turn mods off and recover

- **One file:** press its Enabled/Disabled button in the XenonPatcher **2. Installed mods** tab, or in the in-game Xenon menu. This only renames the file to/from `.xen.disabled`.
- **Remove a mod:** delete or move its `.xen` file out of `<game>/mods`.
- **Remove the loader:** press **Clean unpatch** in XenonPatcher. Every touched game file is restored from `<game>/XenonPatcher/backups/baseline`; files/folders created by XenonPatcher, including the BepInEx log, generated configs and cache, are removed. Your own files are left in place and reported if they keep a folder from being empty.
- **Logs:** `<game>/BepInEx/LogOutput.log` for the loader, `<game>/XenonPatcher/logs/patcher-*.log` for the patcher.
- **Fully vanilla start:** Clean unpatch, then start Nuclear Option normally. No game file is ever deleted or overwritten by XenonPatcher without a backup copy first.

## Repository layout

```
src/Xenon.Core/          Shared library (netstandard2.0 + net8.0): package format, validation, versioning,
                         mod store/resolver, game detection, draft editing, headless CLI, patcher engine
src/Xenon.GameScanner/   Read-only scanner: AssetsTools.NET + embedded classdata.tpk, real game mesh reader
src/Xenon.Workshop/      3D Workshop library: scenes, OBJ mesh tools, real game mesh loading, content modules, .xen export
src/Xenon.Editor/        Xenon desktop editor + 3D Workshop window + --headless mode
src/Xenon.Patcher/       XenonPatcher desktop app + Payload (loader + core + System.Text.Json closure)
src/Xenon.Loader/        BepInEx 5 plugin: mod loading, value overrides, runtime clones, workshop assets, missile linking, maps, F8 menu
tests/Xenon.Core.Tests/  85 xUnit tests
examples/                Valid example .xen packages built from the real 0.35.4 catalog
tools/make-payload.sh    Rebuilds the loader and refreshes src/Xenon.Patcher/Payload
docs/                    Detailed documentation
```

## Documentation

- [docs/PACKAGE-FORMAT.md](docs/PACKAGE-FORMAT.md) - the `.xen` format and validation rules.
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) - projects, data flow, patcher safety, loader hooks and payload.
- [docs/GAME-NOTES.md](docs/GAME-NOTES.md) - what was observed in Nuclear Option 0.35.4 and the public mod projects.
- [docs/GAME-DEEP-DIVE.md](docs/GAME-DEEP-DIVE.md) - AssetRipper and ILSpy findings for 0.35.4 (units, weapons, nukes, prefabs, meshes, maps), with evidence tags.
- [docs/VERIFICATION.md](docs/VERIFICATION.md) - what was tested here, what is unverified in game, and a manual checklist for the owner.

## Notes

- Xenon is an unofficial fan project. It is not affiliated with or supported by Shockfront Studios. Use it only with a legally owned copy of Nuclear Option.
- No game files, game assemblies, decompiled game code or downloaded tools are committed. `.research/` and build outputs are ignored.
- No license has been chosen yet.
