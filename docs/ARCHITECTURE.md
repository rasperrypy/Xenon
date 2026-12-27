# Architecture

## Projects

| Project | Target | Output | Role |
| --- | --- | --- | --- |
| `src/Xenon.Core` | `netstandard2.0;net8.0` | `Xenon.Core.dll` | Shared logic: package model, reader/writer, validator, versioning and signature, mod store/resolver, game detection, draft editing, headless CLI, patcher engine. No Unity references. |
| `src/Xenon.GameScanner` | `net8.0` | `Xenon.GameScanner.dll` | Read-only scanner and mesh reader using AssetsTools.NET 3.0.6 and an embedded `classdata.tpk`. |
| `src/Xenon.Workshop` | `net8.0` | `Xenon.Workshop.dll` | 3D Workshop library: `WorkshopDocument`/`WorkshopScene` model, OBJ mesh tools, real game mesh loading, content modules for planes, missiles/nukes, cars and maps, and `.xen` workshop export. |
| `src/Xenon.Editor` | `net8.0` WinExe | `XenonEditor.exe` | Avalonia desktop editor with the 3D Workshop window. With `--headless`, acts as the CLI. |
| `src/Xenon.Patcher` | `net8.0` WinExe | `XenonPatcher.exe` | Avalonia patcher/unpatcher and installed-mod manager. Ships `Payload/`. |
| `src/Xenon.Loader` | `netstandard2.1` | `Xenon.Loader.dll` | BepInEx 5 plugin: mod loading, value overrides, runtime clones, workshop assets, missile/weapon linking, maps, menu. Compiled against BepInEx/Unity reference assemblies only; nothing from them is shipped except through the game's own BepInEx install. |
| `tests/Xenon.Core.Tests` | `net8.0` | xUnit | 88 tests for packages, resolver, draft, CLI, store, patcher engine, workshop mesh/export/modules, loader workshop-asset parsing and loader/exporter fixes. |

`XENON.sln` contains all seven projects. `nuget.config` points to nuget.org and the BepInEx NuGet feed (`https://nuget.bepinex.dev/v3/index.json`). Core uses `System.Text.Json` 8.0.5.

## Data flow

```
Nuclear Option 0.35.4 (read-only)
        │  resources.assets + level* files
        ▼
Xenon.GameScanner (AssetsTools.NET) ──► GameCatalog (320 entries, values, assets, map structures)
        │
        ▼
Xenon.Editor / XenonCli ──► XenModDraft ──► .xen package
        │                                      │  (manifest.json, content/, menu/, assets/)
        │                                      ▼
        │                              <game>/mods/*.xen  ──► ModStore ──► XenModResolver
        │                                                              │  validate, order, deps, conflicts, signature
        │                                                              ▼
        │                                                    Xenon.Loader (in game) ──► game objects at runtime
        └──────────────────────────────────────────────────► XenonPatcher (installs BepInEx + payload, backs up, unpatches)
```

The 3D Workshop is part of XenonEditor: it gets a real base mesh from `Xenon.GameScanner` (`GameMeshExtractor`), edits the scene in `Xenon.Workshop` modules, and writes workshop assets into the same `XenModDraft`/`.xen` package. The loader reads those assets through `Xenon.Core.Workshop.WorkshopAssetReader`.

## Xenon.Core

- `Packages/`: `XenModels` (manifest, content entry, menu, package, schema constants), `XenJson` (single JSON policy and scalar helpers), `XenIds`, `XenVersioning` (versions, ranges, game compatibility, SHA-256, build signature), `XenPackageReader`, `XenPackageWriter`, `XenValidator`, `XenMenuBuilder`.
- `Mods/`: `ModStore` (list, inspect, validate, enable/disable by renaming `.xen` <-> `.xen.disabled`) and `XenModResolver` (validate enabled files, drop duplicate IDs, resolve dependencies to a stable order, reject new-key collisions, compute counts and signature).
- `Scanning/`: `GameDetector`/`GameInstall` (Steam detection, `globalgamemanagers` game/Unity version, `build-hash.txt`, supported series check), `GameCatalog` and mock catalog/folder helpers.
- `Editing/`: `XenModDraft` and `XenDraftEntry` (new/open package, add override, clone as new including clone descriptors, set/reset values, hardpoint targets, auto-integration flags, build, save). Shared by the desktop editor and headless CLI.
- `Cli/`: `XenonCli` with `scan`, `new`, `override`, `clone`, `validate`, `inspect`.
- `Workshop/`: `WorkshopAssetModels` and `WorkshopAssetReader` (read workshop assets from a package, OBJ parser), shared by the loader and tests.
- `Patching/`: `PatcherModels` (manifest/journal records, logger, constants) and `PatcherEngine` (status check, patch, unpatch).

## Scanner

`RealGameScanner` reads the install without writing to it:

- Opens `NuclearOption_Data/resources.assets` through AssetsTools.NET with `classdata.tpk` embedded as a resource and MonoCecil template generation from `NuclearOption_Data/Managed`.
- Reads MonoBehaviour objects and identifies the game's definition types (`AircraftDefinition`, `VehicleDefinition`, `MissileDefinition`, `BuildingDefinition`, `WeaponMount`, `Encyclopedia`, `MapLoader`).
- Scans `level*` files for `MapSettings`, `Airbase`, `SpawnPoint`, runways, roads, sea lanes and script data to fill map structures.
- Canonicalises field names to lower camel case, converts booleans using a known bool field list (MonoCecil reports some bools as `UInt8`; the list applies only to integer values so float fields such as `definition.typeIdentity.missile/radar/strategic` stay numbers), and skips identity keys that must not be copied directly (map `JsonKey`).
- `GameMeshExtractor` reads a representative exterior mesh from the entry's prefab (`MeshFilter`/`SkinnedMeshRenderer` → `m_Mesh`, vertex channels, index buffer and `m_StreamData` in `resources.assets.resS`) without writing to the install. Compressed meshes are not decoded and fall back to a labelled preview.
- Result for the installed 0.35.4: 16 aircraft, 44 missiles, 49 ground vehicles, 208 weapons, 3 maps, 320 entries total, scanned in about 4 seconds. Field and map details are in [GAME-NOTES.md](GAME-NOTES.md) and [GAME-DEEP-DIVE.md](GAME-DEEP-DIVE.md).

## Editor

Avalonia 11 app (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`), dark theme:

- Top bar: game folder, Browse/Auto-detect, Scan game, Mock catalog checkbox, scan summary.
- Mod bar: New mod, Open .xen, Mod settings, Save, Save as, Validate, **3D Workshop**.
- Left pane: **My mod** (draft entries) and **Game content** (searchable/filterable catalog with value count).
- Right pane: welcome/how-to, catalog entry view with `Add override` and `Clone as new...`, draft entry editor with changed-value highlighting, reset, delete, hardpoint targets and placement toggles; map entries show read-only airbases, roads and spawn points.
- Startup scans the detected game automatically (read-only). All editing goes through `XenModDraft`, so the UI and CLI produce identical packages.

Headless mode: `XenonEditor.exe --headless ...` calls `AttachConsole(-1)` and runs `XenonCli` with `RealGameScanner` (or the mock catalog with `--mock`). Output redirection from a shell works.

## 3D Workshop

`Xenon.Workshop` is UI-independent and is referenced by the editor. `WorkshopContracts` fixes the shared types:

- `WorkshopContentType`: `Plane`, `Missile`, `Nuke`, `Car`, `Map`. `WorkshopDocument.Classify` maps aircraft to Plane, vehicles to Car, maps to Map, and weapons/missiles to Nuke when `weapon.nuclear` is true or the key contains nuke/nuclear, otherwise to Missile.
- `WorkshopDocument`: links a `XenModDraft`, one `XenDraftEntry`, the catalog and base entry. Provides `FieldValue`/`SetField`/`BaseFieldValue`/`IsModified`, `AttachAsset`/`RemoveAsset`, and the `WorkshopScene` being edited.
- `WorkshopScene`: `EditableMesh Mesh`, `MeshName`, `MeshSource`, `MeshDescription`, `Parts` (`WorkshopPart` with id, label, partType, position, rotation, scale, material slot, visibility, options), `Hardpoints` (name, position, weapon key, aircraft key, index), `MaterialColors`, map fields (`MapSizeX/Y`, `Latitude`, `TerrainScene`, `RootScene`), and optional real prefab warhead values (`OrdnanceBlastYield`, `OrdnancePierceDamage`, 0 = keep base). `WorkshopDocument.FieldValue`/`SetField` expose virtual `ordnance.blastYield`/`ordnance.pierceDamage` fields stored on the scene for weapon/missile entries; `SyncMapSceneFromFields()` copies `map.rootScene`, `map.additiveScene`, `settings.mapSize.x/y` and `settings.latitude` from the entry into `WorkshopScene` so exported map fields are never stale.
- `EditableMesh`: vertices with position/normal/UV and triangle indices, bounds, normal recalculation; `MeshTools` adds OBJ import/export (quads/polygons triangulated, negative indices handled), transforms, and box/grid/plane primitives.
- `IWorkshopModule`: presets, stat groups, part templates, `PrepareScene`, validation. Four modules exist in separate folders and are loaded by `WorkshopModuleRegistry` through reflection (with a generic fallback):
  - `Content/Aircraft` (Planes): interceptor/strike/trainer/dogfighter presets, flight/structure stat groups, airframe/wing/engine/pylon parts, six default hardpoints.
  - `Content/Ordnance` (Missiles & Nukes): high-drag bomb, glide bomb, long-range missile, cruise missile, tactical nuke, strategic nuke and gunpod presets; weapon and missile-definition fields; a **Real prefab warhead (3D workshop)** group with `ordnance.blastYield`/`ordnance.pierceDamage` for non-gun entries; warhead/body/fins/seeker/motor/nuke/pylon parts.
  - `Content/Ground` (Cars): light scout, APC, air-defence and main battle tank presets; hull/wheels/turret/engine/antenna parts.
  - `Content/Map`: temperate, boreal/arctic, desert, tropical and base-scene presets; map settings; a generated 32×32 terrain-grid preview and airbase/spawn/road/sea-lane markers (markers use a placeholder ring when the scan has no airbase centres). The preview is labelled and is not the game terrain.

`GameMeshWorkshopLoader` asks `GameMeshExtractor` for a real mesh from the base entry's prefab. The extractor follows `MeshFilter`/`SkinnedMeshRenderer` to the mesh asset, decodes `m_VertexData` and `m_IndexBuffer`, and streams vertex data from `m_StreamData` when needed. It returns one representative exterior mesh per entry (for example `CAS1_fuselage_F`, 5,458 vertices / 4,988 triangles for CAS1). On failure or for unsupported compressed meshes it builds a clearly labelled `builtin-preview` box; map entries use a generated `procedural-map-preview` grid. Preview meshes are never applied to game prefabs.

`CleanWorkshopExporter`:

- `ExportAssets(document)` removes the entry's previous workshop assets, then for a **new** entry writes `assets/workshop/<entryId>.json`, `assets/meshes/<entryId>.obj` (when the mesh is not empty) and `assets/materials/<entryId>.json` through `WorkshopDocument.AttachAsset` (SHA-256 and role refs), keeping the clone recipe and unrelated assets. An **override** gets no workshop assets (stale ones from an older export are removed) because the loader applies them only to new entries; its mesh and parts stay preview-only in the editor. `ExportPreview` builds the package and validates without writing; `ExportAndSave` saves through `XenModDraft.Save`; `LoadFromPackage` rebuilds the scene from an opened `.xen`. `ToAsset` calls `SyncMapSceneFromFields()` first and writes `ordnance` only when a real warhead value is greater than 0.
- The asset format is described in [PACKAGE-FORMAT.md](PACKAGE-FORMAT.md).

`WorkshopWindow` (in `src/Xenon.Editor/Workshop/`) uses a software 3D viewport (`WorkshopViewport`, Avalonia `DrawingContext`: perspective camera, orbit left-drag, zoom wheel, pan right-drag, shaded triangles, ground grid, axes, part and hardpoint markers). It offers the base picker with type filters and search, **Open copy as new entry** / **Open as override** / **Open selected mod entry**, OBJ import/export, reload game mesh, parts and hardpoint editors, material colours, presets and stat fields, validation issues, preview export and save. MainWindow's **3D Workshop** button (`OpenWorkshopAsync`) passes the catalog, install and draft, and refreshes the editor after the window closes. If no draft is open, the workshop creates `com.owner.mymod` from the scanned game version. `WorkshopHardpointSync.SyncIntegration` rebuilds `integration.hardpoints` from the scene markers when a weapon entry's hardpoint is added, removed or applied (empty aircraft keys and negative indices are ignored, stale targets are dropped); non-weapon entries keep their markers as clearly labelled scene metadata only. Stat edits call `SyncMapSceneFromFields()` and refresh the viewport for map entries.

## XenonPatcher

`PatcherEngine` in `Xenon.Core.Patching` contains all logic; the Avalonia window is thin.

Status values:

- `NotPatched` - no XenonPatcher journal.
- `Installed` - journal complete and every recorded file matches.
- `NeedsCleanup` - journal present but installed files are missing or changed; Patch refuses and Unpatch still cleans up.
- `ForeignBepInEx` - `BepInEx` or `winhttp.dll` exists without a XenonPatcher journal; Patch refuses without touching anything.

Patch steps:

1. Inspect the game folder. Require `NuclearOption.exe`, `NuclearOption_Data/Managed/Assembly-CSharp.dll`, a readable game version, game series `0.35` and Unity series `6000.3`. Refuse otherwise without creating files.
2. Refuse if a foreign BepInEx/`winhttp.dll` is present or status is not `NotPatched`.
3. Obtain the official BepInEx 5.4.23.6 x64 zip: download `BepInEx_win_x64_5.4.23.6.zip` and check SHA-256 `6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755`, or use the local zip chosen with "Use local BepInEx 5 zip..." (its SHA-256 is logged).
4. Check payload files exist (`Xenon.Loader.dll`, `Xenon.Core.dll` and companion files).
5. Read the BepInEx archive. Zip entries are normalized; absolute paths, drive letters and `..` paths are rejected, and extracted staging paths must stay under the staging folder.
6. Write each file transactionally: record the file or folder in the journal before touching it, copy any existing file to `<game>/XenonPatcher/backups/baseline/files/<relative path>` and record its original SHA-256, then write the new file. Created directories are recorded before they are made.
7. Create the `mods` directory next to `NuclearOption.exe` only if it does not exist (and record only then; a pre-existing `mods` folder, empty or not, is kept and not recorded as created). Write BepInEx files and the loader payload into `BepInEx/plugins/Xenon`.
8. Mark the journal complete and write a timestamped log (`<game>/XenonPatcher/logs/patcher-*.log`).

If any step fails, Patch rolls back automatically: it restores backups, removes files and folders created by this attempt, drops the journal and backup tree when rollback is complete, and leaves the game folder in its pre-patch state. If rollback is incomplete, the journal is kept so Clean unpatch can finish the job.

Clean unpatch:

- Verifies backup integrity before restoring: the backup bytes must match the recorded original SHA-256, and the restored file is hashed again after restore. A missing, hash-less or corrupted backup fails that restore with a clear error, leaves the game file in place, and keeps the journal, backup and record so the owner can recover.
- Restores every replaced file from the baseline backup, deletes every file XenonPatcher created, removes directories XenonPatcher created when empty, removes the journal, and reports any non-empty created directory as leftovers (for example if you added your own file in `BepInEx/plugins`). Manifest paths and backup paths are re-validated during restore; unsafe or malformed records are kept with an error instead of being followed.
- Removes BepInEx runtime artifacts from a `BepInEx` folder XenonPatcher created: `LogOutput.log*`, `config/BepInEx.cfg`, `config/com.xenon.loader.cfg`, the `cache` folder, and `BepInEx/config` / `BepInEx/patchers` when those directories became empty. Other files are left in place and reported; cleanup failures become leftovers and mark the unpatch incomplete.
- Deletes each backup once it is restored, removes the empty backup folders, keeps operation logs in `XenonPatcher/logs`, and leaves user `mods` files in place (a `mods` folder created by XenonPatcher is removed only when it is empty).
- Unpatching when not installed is a no-op success. `NeedsCleanup` can still be unpatched. `SaveManifest` writes through a temp file and `File.Replace` with a fallback, and cleans stale temp files.

The real game folder has not been patched by XenonPatcher during development. Tests exercise patch, idempotent re-patch, automatic rollback on failure (folder collision, read-only target), backup hash verification (corrupt/missing backups keep the journal), unsafe zip and manifest paths, unpatch restoring the exact pre-patch file tree, foreign-BepInEx refusal, unsupported version refusal, invalid game refusal, missing payload/zip refusal, `NeedsCleanup`, pre-existing and created `mods` folders, owners' files in created folders, runtime-artifact cleanup and unpatch-again.

## Loader

`XenonPlugin` (`com.xenon.loader`, version `1.0.0`, `[BepInProcess("NuclearOption.exe")]`) starts in `Awake`:

1. Reads `Application.version` before patching it, resolves the game root and binds `Menu.ShowOnStart` (default `false`) and `Menu.ToggleKey` (default `F8`) from BepInEx config.
2. Creates `ModStore` for `<game>/mods`, loads the mods folder list, resolves enabled mods with `XenModResolver`, builds `XenonApplier`. Every failure is logged; the game keeps running.
3. Installs Harmony patches by type and member name through reflection. A missing target is logged as a problem and skipped.
4. Adds the `XenonMenu` component.

Mod resolution / startup logging: mods folder, enabled/disabled/failed counts, each enabled mod, each validation warning, each failure with reason, and the multiplayer signature (`xenon-1-<12 hex>` or `xenon-1-vanilla`).

### Harmony hooks

| Target (looked up by name) | Patch | Purpose |
| --- | --- | --- |
| `Encyclopedia.AfterLoad()` | postfix | Apply overrides and register new aircraft, missiles, vehicles and weapons. Runs after the game rebuilt lists and lookups. |
| `NetworkManagerNuclearOption.RegisterPrefabs()` | postfix | After the game registers its own prefabs, register every cloned prefab that carries a Mirage `NetworkIdentity` with `ClientObjectManager.RegisterPrefab`, so remote clients can spawn per-mount projectile clones by prefab hash. Already-registered definition prefabs are accepted again because the hash and prefab match. |
| `MapLoader.OnEnable()` | postfix | After `builtInMapCount` is recorded, apply map detail overrides and append cloned `MapDetails` for new maps. |
| `MapLoader.Load(MapDetails, IProgress<float>, LoadingFade?)` | prefix | Remember the requested map's `JsonKey.Path` as the pending map key. |
| `LevelInfo.ApplyMapSettings(MapSettings)` | prefix | Apply `settings.*` from the entry for the pending map key to the `MapSettings` object before the vanilla method reads it. |
| `Airbase.AddHangar(Hangar)` | prefix | Add new aircraft clones to `Hangar.availableAircraft` when that hangar offers their base aircraft and `autoHangars` is true. |
| `UnityEngine.Application.get_version()` | postfix | Append `_<signature>` to the version string when at least one mod is enabled. With no enabled mods the vanilla string is unchanged. |

Parameter names in the patch methods (`mapDetails`, `mapSettings`, `hangar`, `__instance`, `__result`) follow Harmony injection rules.

### Applying entries

All field writes go through `XenonReflection.TrySetPath`: field or property names are matched case-insensitively along the dotted path, structs are unboxed and written back, and JSON scalars are converted to the member type (numeric, bool, string, enum). A failed path is logged with the entry ID and never aborts the remaining values or entries.

Overrides (when `Encyclopedia.AfterLoad` runs):

- aircraft/missile/vehicle: find by `jsonKey` in `encyclopedia.aircraft`, `missiles` or `vehicles`; apply `definition.*`; for aircraft apply `parameters.*` to `aircraftParameters`; call `CacheMass()`.
- weapon: find the `WeaponMount` in `encyclopedia.weaponMounts`; apply `mount.*` to the mount and `weapon.*` to `mount.info`.
- map `map.*`: applied on `MapLoader.OnEnable`; `map.jsonKeyPath` is never changed. `settings.*` is applied per load through the pending map key, so an override of a vanilla map's settings only affects that map. `map.mapName`, scenes and colors apply to the map list entry.

Runtime prefab lifetime and network identity: every cloned prefab GameObject is tracked (`TrackRuntimePrefab`). Clones stay active while they are set up, because `WeaponMount.Initialize()` scans active children and workshop code expects normal components. Any clone that contains a Mirage `NetworkIdentity` gets a stable unique `PrefabHash` (FNV-1a over `xenon.prefab:<seed>`, where the seed is `unit|weapon|projectile:<modId>:<key>` or `generated:<newKey>:mount|projectile`; 0 is never used, and hashes of encyclopedia `unitPrefab`s and of earlier clones are skipped with a `#n` retry); a clone otherwise copies the base prefab's serialized hash and `ClientObjectManager.RegisterPrefab` rejects the duplicate hash. In a `finally` block at the end of `ApplyEncyclopedia`, `PreserveRuntimePrefabs()` parents every clone under the inactive `DontDestroyOnLoad` object `Xenon_RuntimePrefabs` (so scene loads do not destroy templates referenced by `UnitDefinition.unitPrefab`, `WeaponMount.prefab` and `WeaponInfo.weaponPrefab`) and clears the serialized `NetworkIdentity._hasSpawned` flag that the template's own Awake set, so copies made from a template do not destroy themselves in `NetworkIdentity.Awake`. `RegisterClonePrefabs` (called from the `RegisterPrefabs` postfix) registers all tracked clone identities with `ClientObjectManager`.

New content (when `Encyclopedia.AfterLoad` runs, in this order: aircraft, missiles, vehicles, weapons, then hardpoint integration):

- Unit clones: `Object.Instantiate(baseDefinition)`; for aircraft also clone `aircraftParameters`; apply `definition.*` (and `parameters.*`); clone `unitPrefab`, rename it, and set every component's `definition` field whose type accepts the clone to the clone; assign the cloned prefab; add to the encyclopedia list, static `Lookup` or `WeaponLookup` dictionary, and `IndexLookup` list (setting `LookupIndex`); call `CacheMass()`. For aircraft, remember the clone for hangar integration.
- Workshop scene: for a new aircraft, vehicle, missile definition or weapon with workshop assets (`WorkshopAssetReader`), `WorkshopRuntime` builds a `UnityEngine.Mesh` from the exported OBJ, replaces one representative `MeshFilter`/`SkinnedMeshRenderer` mesh (scaled to the original bounds), recolours cloned materials through `_BaseColor`/`_Color`, and adds visible parts as child cube marker objects. Preview/procedural mesh sources are refused and logged; every failure is a problem, not a fatal error.
- New missile definitions: after the definition clone is registered, the loader searches vanilla weapon mounts whose resolved `WeaponInfo.weaponPrefab` carries a `Missile` component whose `definition` matches the new entry's `basedOn`. For each match (at most 8), it generates a complete loadout mount clone: `WeaponMount`, `WeaponInfo`, mount prefab and projectile prefab, linked to the new definition, appended to `weaponMounts`, `WeaponLookup`, `IndexLookup` and later hardpoint integration.
- Weapon clones: `Object.Instantiate(baseMount)`, clone `WeaponInfo`, clone the weapon prefab and set every component's `info` field whose type accepts the cloned info, apply `mount.*` and `weapon.*`. For mounts whose base `WeaponInfo.weaponPrefab` has a `Missile` component, the loader also clones that projectile prefab, rebinds its `Missile.definition` (to a matching new missile definition clone from the same mod when one has the same `basedOn`) and `Missile.info`, and points the cloned `WeaponInfo.weaponPrefab` at the clone. The base `Missile.blastYield`/`pierceDamage` are preserved unless the new entry's workshop scene carries `ordnance.blastYield`/`ordnance.pierceDamage`; those optional values are applied via reflection to every cloned component with those fields (mount prefab and linked projectile prefab, plus the cloned definition prefab for new missiles). `weapon.blastDamage`/`weapon.pierceDamage` are display data and are not copied into `blastYield`. Any `MissileLauncher.missile` fields on cloned prefabs are rebound as well. `WeaponMount.Initialize()` is called only on cloned mounts (it would mutate vanilla assets); immediately after it the entry's explicit `mount.*` and `weapon.*` values are re-applied to the mount and its current `info`, so Initialize cannot overwrite them. For gun mounts, `mount.ammo` changes are mirrored into `Gun.magazineCapacity`/`Gun.magazines` when those fields exist. Then add to `weaponMounts`, static `WeaponLookup`, and `IndexLookup`.
- Hardpoint integration for each new weapon (and each loadout mount generated for a new missile): when `autoHardpoints` is true, every aircraft prefab whose `WeaponManager.hardpointSets[i].weaponOptions` contains the base mount gets the new mount appended. Explicit `integration.hardpoints` entries append the new mount to the named aircraft's hardpoint set by index. Out-of-range indices and missing aircraft are logged as problems.
- Hangars: prefix on `Airbase.AddHangar` appends matching new aircraft clones to `Hangar.availableAircraft` and writes the rebuilt array back.

New maps:

- On `MapLoader.OnEnable`, find the base map by `JsonKey.Path` or `AlternativeJsonKey`; `Object.Instantiate(baseDetails)`; set `JsonKey.Type = GameWorldPrefab (1)` and `JsonKey.Path = key`; apply `map.*` values except `jsonKeyPath`; append to `MapLoader.Maps` by replacing the array. `builtInMapCount` is not changed, so the game treats appended maps as modded maps.
- The map reuses the base map's `RootScene` and `AdditiveScene` (or overrides from the entry) — it does not supply new terrain or scene files yet.
- When the map is loaded, `MapLoader.Load(MapDetails, ...)` records its key; the `LevelInfo.ApplyMapSettings` prefix writes `settings.*` (map size, grid sizes, latitude, offsets, camera position) into the `MapSettings` instance before the game applies it. `settings.jsonKey`/`settings.mapName` are not touched because they do not exist as `MapSettings` fields.
- If a new map has workshop map data (`assets/workshop/<entryId>.json` with a `map` block), its latitude and map size act only as fallbacks when entry values do not set them, and its root/terrain scene paths are applied only when they are non-empty safe `Assets/...` paths without `..`. Custom terrain meshes and scene files are not loaded into the game world.

### Multiplayer version check

`XenonSignature` (in Core) hashes the sorted `id|version|sha256` of each enabled mod file into `xenon-1-<12 hex>`. With enabled mods, `Application.version` becomes for example `0.35.4_xenon-1-1a2b3c4d5e6f`; without mods it stays vanilla. The loader relies on the game's own version/join check to reject mismatched builds; it does not replace the game's error message. The signature was computed and logged at startup in the 2026-12-26 in-game run (`xenon-1-46bac5750d77`); whether a mismatched join is rejected through this suffix is **unverified in game**.

### In-game menu

`XenonMenu` is an IMGUI overlay (`MonoBehaviour.OnGUI`) drawn as a draggable window, toggled with F8 (configurable), not shown at startup unless `ShowOnStart` is true.

- **Mods**: list files with ID, author, game version, entries, size, description and error/warning text; an Enabled/Disabled button renames the file (`.xen.disabled`) and reloads the list. The running game keeps the startup selection until restart.
- **Added content**: lists enabled entries by category with mode (NEW/CHANGE), source mod, base key, and whether a new entry is registered yet or waiting for game data to load, plus hardpoint placement info for new weapons. When the entry has workshop assets, it also shows the mesh name/source, counts of parts, hardpoints and material colours, and any unreadable-asset error.
- **Diagnostics**: signature explanation, startup failures, applied counts (overrides, map changes, new entries, new maps, workshop scenes applied, meshes replaced, parts added, materials recoloured, loadout mounts generated for new missiles, projectile prefabs cloned, workshop ordnance values applied), runtime problems, pointer to `BepInEx/LogOutput.log`.

### What the loader does not do yet

- No hot reload: enabling/disabling in game takes effect on the next game start.
- No custom AssetBundles, textures, prefab files, terrain or scene loading. A 3D Workshop OBJ mesh replaces one representative renderer of a cloned new entry and material colours are changed at runtime; it is not a full multi-part re-model, and colliders are not rebuilt. Generated preview meshes (preview boxes, map grids) are never applied to game models.
- Real ordnance yield and penetration (`Missile.blastYield`, `Missile.pierceDamage`) are preserved from the cloned projectile prefab unless a new entry's workshop scene sets optional `ordnance.blastYield`/`ordnance.pierceDamage`; the loader then writes them into the cloned prefab's `Missile` component. The 3D Workshop can clone nukes and edit these real values; it does not change `Missile` fields that are absent from the prefab, and no custom explosion effects are added. New weapon clones link to a new missile definition from the same mod when one exists. The 2026-12-27 in-game run installed the 16:34 payload (later the final payload with the hash-collision guard) and the loader log wrote workshop ordnance values to cloned projectile prefabs (`blastYield 5E+10`), but the bomb was not fired and the resulting blast/damage was not observed; the 2026-12-26 in-game run used the earlier 20:33 payload without this support.
- Map clones reuse base terrain and scene; the workshop map preview is not loaded into the game. The loader applies workshop `rootScene`/`additiveScene` only as fallbacks when the entry does not set `map.rootScene`/`map.additiveScene`, so explicit entry values always win. Full custom terrain maps need an asset bundle or scene loader, which is future work.
- Workshop assets are exported and applied only to new entries. An override saves values only; stale workshop assets on an override are removed on save, and its mesh and parts stay preview-only in the editor. Only one representative renderer is re-meshed, part markers are generated cubes rather than imported attachments, and scene hardpoint markers are metadata except explicit weapon hardpoint targets.
- No dedicated compatibility layer for other BepInEx mods; only refusal to patch over a foreign BepInEx.
- No game-side UI change; added entries appear through the game's normal lists and pickers.

## Payload

`tools/make-payload.sh` builds `Xenon.Loader` in Release and copies only the runtime closure into `src/Xenon.Patcher/Payload`:

`Xenon.Loader.dll`, `Xenon.Core.dll`, `Xenon.Loader.deps.json`, `System.Text.Json.dll`, `System.Text.Encodings.Web.dll`, `Microsoft.Bcl.AsyncInterfaces.dll`, `System.Memory.dll`, `System.Buffers.dll`, `System.Numerics.Vectors.dll`, `System.Runtime.CompilerServices.Unsafe.dll`, `System.Threading.Tasks.Extensions.dll`.

UnityEngine and BepInEx packages are compile-only (`PrivateAssets="all"`, `ExcludeAssets="runtime"`). XenonPatcher copies `Payload/**` to its output and reads it from `AppContext.BaseDirectory/Payload`. Run the script after any loader change before building the patcher.

## Tests and checks

`dotnet build XENON.sln -c Release` builds Core (both target frameworks), Scanner, Editor, Patcher (with payload), Loader, and tests.

`dotnet test tests/Xenon.Core.Tests/Xenon.Core.Tests.csproj` runs tests for:

- package round trip, deterministic writing, unsafe paths, validation errors, identity rules, assets and menu;
- resolver behavior, dependencies, conflicts, duplicate IDs, disabled/broken mods, signature, game version compatibility, and rejection bookkeeping for conflicting mods;
- draft editing (override, clone, reset, reopen without a catalog, assets, changes);
- mod store toggle/rename and broken-file handling;
- headless CLI on a mock game folder (scan JSON, new, override, clone, validate, inspect, bad arguments including malformed `--hardpoint` lists);
- patcher engine on temporary mock installs (see above), including creation of a missing `mods` folder, removal of BepInEx runtime log/config/cache artifacts on unpatch, transactional rollback on failed Patch, backup hash verification, unsafe path rejection, pre-existing `mods` handling, and owner leftovers (`PatcherHardeningTests.cs`);
- 3D Workshop mesh and OBJ tests (`WorkshopMeshTests.cs`), module presets/scenes/validation for all four content types (`WorkshopModuleTests.cs`), export/save/reload, swap and override-export tests (`WorkshopExportTests.cs`), and Core `WorkshopAssetReader`/`ObjMeshParser` tests against exported packages (`LoaderWorkshopAssetTests.cs`).

There are no automated in-game tests; the game is not part of the repository. A manual in-game run on 2026-12-26 (owner-launched, real install, installed 20:33 payload, `thatssickbro.xen`) observed plugin startup, overlay/missile registration, generated loadout mounts, a workshop mesh/material/part scene on cloned missiles, the F8 Added content tab and the generated mounts in the hangar; see [VERIFICATION.md](VERIFICATION.md) and [screenshots/README.md](../screenshots/README.md).
