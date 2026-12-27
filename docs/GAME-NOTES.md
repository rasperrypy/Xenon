# Nuclear Option 0.35 game notes

These notes record what was found on the owner's installed copy of Nuclear Option and in public open-source projects. Everything was read without modifying the game folder during investigation. Symbols listed under "Observed internals" come from static analysis of the local install; some loader paths were later seen in a real modded run (see [VERIFICATION.md](VERIFICATION.md)), the rest are not runtime-verified by Xenon. A second, deeper pass with AssetRipper and ILSpy is in [GAME-DEEP-DIVE.md](GAME-DEEP-DIVE.md); the key facts are summarised below.

## Install used

| Item | Value |
| --- | --- |
| Game | Nuclear Option by Shockfront Studios, Steam app 2168680 |
| Install folder | `C:\Program Files (x86)\Steam\steamapps\common\Nuclear Option` |
| Game version | `0.35.4` |
| Unity version | `6000.3.28f1` |
| Build hash (`build-hash.txt`) | `11f64f2adfb3` |
| Data folder | `NuclearOption_Data` |
| Main asset file | `NuclearOption_Data/resources.assets` (93,348 asset infos) |
| Map levels | `level4`, `level6`, `level7`, `level8` (scene files) |

Xenon accepts only game series `0.35` with Unity series `6000.3`. A different game series is refused by the patcher and flagged as incompatible by the validator; the scanner may still read a newer copy but its field names may differ.

## Scanned catalog (0.35.4)

`RealGameScanner` reads 320 entries in about 4 seconds:

| Kind | Count | Examples |
| --- | --- | --- |
| aircraft | 16 | `CAS1` A-19 Brawler, `FastBomber1` Alkyon AB-4, `CargoJet1` C-75 Mercator, `COIN` CI-22 Cricket, `Fighter1` FS-12 Revoker, `SmallFighter1` FS-20 Vortex (the catalog also contains an entry named `???` with key `UFO`) |
| missile | 44 | `bomb_125_HD` PAB-125HD and other bombs/torpedoes/missiles |
| ground vehicle | 49 | `6x6_1_AA` AFV6 AA and other vehicles |
| weapon | 208 | `bomb_125_single` PAB-125, `AShM3_internalx2` Tusko-B (HE) x2 and other mounts/loadout items |
| map | 3 | `Heartland`, `Ignus Archipelago`, `Inland` (display name Inverno) |

Value counts per entry: aircraft 85, weapons 78, vehicles and missiles vary by type, maps 23. Values are stored as dotted paths sorted by name.

### Maps

| Map | Key | Level | Airbases | Road segments | Sea lanes | Spawn/capture points |
| --- | --- | --- | --- | --- | --- | --- |
| Heartland | `Heartland` | `level6` | 8 | 787 | 0 | 8 |
| Ignus Archipelago | `Ignus Archipelago` | `level7` | 9 | 1276 | 126 | 9 |
| Inverno | `Inland` | `level8` | 16 | 474 | 0 | 16 |

`level4` has a `MapSettings` object that is not tied to a playable map listed in `MapLoader.Maps`.

Map catalog fields include:

- `map.jsonKeyPath`, `map.mapName`, `map.workshopTag`, `map.rootScene`, `map.additiveScene`, `map.tagColor.r/g/b/a`
- `settings.cameraPositionRotation.position.x/y/z` and rotation fields, `settings.gridSizeX/Y`, `settings.latitude`, `settings.mapSize.x/y`, `settings.offsetX/Y`

Read-only map details are also captured separately in the catalog: each airbase (unique name, display name, faction, capturable/disabled, capture defense/range, center x/y/z, runways, service points, helipads, taxi segments), road and sea-lane networks with segment counts, and spawn points (airbase, unique name, component and GameObject path ids, passive drop, starting capture, check interval).

### Value families

- Aircraft: `definition.*` (`jsonKey`, `unitName`, `workshopTag`, `code`, `description`, `mass`, `value`, `armorTier`, `capture*`, `aircraftInfo.emptyWeight/maxWeight/maxSpeed/stallSpeed/maneuverability`, dimensions, rest rotation...) and `parameters.*` (`aircraftName`, `maxSpeed`, `aircraftGLimit`, `cornerSpeed`, `rankRequired`, `minimumRadarAlt`, `cruiseThrottle`...).
- Missiles: `definition.*` (unit definition fields plus type-specific values).
- Vehicles: `definition.*` (unit definition fields, mass, armor, capture capacity...).
- Weapons: `mount.*` (`jsonKey`, `mountName`, `description`, `ammo`, `mass`, `emptyMass`, `drag`, `RCS`, flags...) and `weapon.*` (`weaponName`, `shortName`, `description`, `blastDamage`, `pierceDamage`, `maxRange`, `fireInterval`, `massPerRound`, `costPerRound`, `pK`, flags...).
- Maps: `map.*` and `settings.*` as above.

The scanner canonicalises field names to lower camel case. Some bool fields are reported by MonoCecil as `UInt8`, so a known list of bool field names is used to convert them to real booleans; that rule now applies only to integer values, so the float fields `definition.typeIdentity.missile`, `.radar` and `.strategic` are scanned as numbers (for example `nuclearBomb1_strategic` now reports `typeIdentity.missile = 1` instead of `false`). `map.JsonKey` is skipped during scanning because its `Type` value must be preserved; `map.jsonKeyPath` is filled from the resolved key path.

## Observed internals (static analysis; partly confirmed in game)

These are the game members the loader targets. They are looked up by name at runtime, so a missing member is logged instead of preventing the plugin from starting.

| Game type / member | Observed behaviour |
| --- | --- |
| `Encyclopedia` (`ScriptableObject`) | Holds `aircraft`, `vehicles`, `missiles`, `buildings`, `ships`, `scenery`, `otherUnits`, `weaponMounts`, `factions`; static `Lookup` (`Dictionary<string, UnitDefinition>`) and `WeaponLookup` (`Dictionary<string, WeaponMount>`); instance `IndexLookup` (`List<INetworkDefinition>`). |
| `Encyclopedia.AfterLoad()` | Private instance method called once after the resource loads. Clears and rebuilds `Lookup`, `WeaponLookup`, `IndexLookup`; calls `CacheMass()` on units and `Initialize()` on weapon mounts; sorts aircraft/vehicles by value; adds every item with its `JsonKey`; assigns `LookupIndex` for network definitions. Our postfix runs after all of that. |
| `UnitDefinition` / `AircraftDefinition` | `UnitDefinition` has `unitPrefab`, `jsonKey`, name/description/mass/value fields and `CacheMass`. `AircraftDefinition` adds `aircraftParameters` (`AircraftParameters` ScriptableObject), `aircraftInfo` and `restRotation`. `AircraftParameters` holds `aircraftName`, speed and handling values, loadouts and liveries. |
| `Unit` components | A component field named `definition` references the unit definition (`UnitDefinition` or derived). Prefab clones must be rebound to the clone definition. |
| `WeaponMount` (`ScriptableObject`) | `prefab` (GameObject), `jsonKey`, `info` (`WeaponInfo`), `mountName`, `description`, `ammo`, mass/drag/RCS fields, many bool flags. `Initialize()` recomputes `ammo`, `mountName` and `info` from the prefab's `Missile`/`Gun` components. |
| `WeaponInfo` (`ScriptableObject`) | `weaponPrefab`, `weaponName`, `shortName`, `description`, `fireInterval`, `muzzleVelocity`, `maxSpeed`, `pierceDamage`, `blastDamage`, `massPerRound`, `costPerRound`, flags (missile, bomb, gun, nuclear...). |
| `Weapon` / `Gun` components | `Weapon` has public `WeaponInfo info`; `Gun` derives from `Weapon` and overrides `LoadAmmunition(WeaponMount)` with `info = weaponMount.info`. |
| `WeaponManager` | `hardpointSets` (`HardpointSet[]`). `RegisterWeapon(Weapon, WeaponMount, Hardpoint)` groups stations by `weapon.info` and reads `weaponMount.info` for cost/nuclear checks. |
| `HardpointSet` | `name`, `weaponOptions` (`List<WeaponMount>`), dimensions, mass limit, precluding indices, hardpoints. The loadout menu shows `weaponOptions`; missions can still load other mounts. |
| `Hardpoint.SpawnMount` | Instantiates `weaponMount.prefab`, registers each `Weapon` component on the spawned prefab, and uses `weaponMount.mass`/`emptyMass` etc. for mass changes. |
| `Hangar.availableAircraft` | Array of `AircraftDefinition`; hangar UI offers these to the player. The public Blueprinter pattern appends with `hangar.availableAircraft = hangar.availableAircraft.AddToArray(aircraft)`. |
| `Airbase.AddHangar(Hangar)` | Adds a hangar to the airbase. We use a prefix to extend `hangar.availableAircraft` for new aircraft. |
| `MapDetails` (`ScriptableObject`) | `JsonKey` (`MapKey`), `AlternativeJsonKey` (`string[]`), `WorkshopTag`, `TagColor`, `RootScene`, `AdditiveScene`, `MapName`, `MapImage`. `Matches(MapKey)` compares the key path with `JsonKey.Path` and `AlternativeJsonKey`, case-insensitively. |
| `MapKey` | Struct `{ KeyType Type; string Path; }`. `KeyType` enum (byte): `None`, `GameWorldPrefab`, `BuiltinScene`; marked obsolete but still the key format in 0.35.4 (`GameWorldPrefab = 1` for map entries). |
| `MapLoader` (`ScriptableObject`) | `Maps` (`MapDetails[]`), `DefaultMap`, menu scene paths, private `builtInMapCount` set in `OnEnable()` from `Maps.Length`, `TryResolveKey`, `Load(MapKey, ...)`, `Load(MapDetails, IProgress<float>, LoadingFade?)`. Since December 2026 the game gives maps past `builtInMapCount` a modded id of 256 or more from a hash of the key. |
| `MapLoader.Load(MapDetails, ...)` | Async (`UniTask`). Loads root scene and additive scene, finds a `MapSettings` component among additive root objects, and calls `NetworkSceneSingleton<LevelInfo>.i.ApplyMapSettings(mapSettings)`. It reuses the loaded additive scene when `AdditiveScene` equals the current path, and returns `AlreadyLoaded` when `MapDetails` is the current one. |
| `LevelInfo.ApplyMapSettings(MapSettings)` | Assigns `LoadedMapSettings`, `mapSize`, latitude (rotates world axis), road network, sea lanes, ocean textures, map image, then loads the mission. A prefix that edits the passed `MapSettings` changes what the vanilla method applies. |
| `Application.version` | Standard UnityEngine property used in the game's version/join checks. We append `_xenon-1-<hash>` only when mods are enabled. |

### Consequence for new entries

- A new aircraft/missile/vehicle gets its own definition clone, `AircraftParameters` clone (aircraft only) and prefab clone, with `definition` fields rebound to the clone. It is appended to the encyclopedia list, `Lookup` and `IndexLookup`, and to hangars that offer its base aircraft (if `autoHangars` is true).
- A new weapon gets its own `WeaponMount`, `WeaponInfo` and weapon prefab clone, with the prefab's `info` fields (Weapon/Gun) rebound to the cloned info. It is appended to `weaponMounts`, `WeaponLookup`, `IndexLookup`, and to hardpoints that offered its base mount or explicit targets. For bomb/missile mounts, the loader now also clones the projectile prefab from `WeaponInfo.weaponPrefab`, rebinds `Missile.definition` (to a matching new missile definition from the same mod when one has the same `basedOn`) and `Missile.info`, and points the cloned `WeaponInfo.weaponPrefab` at the clone. The base prefab's `Missile.blastYield`/`pierceDamage` are preserved; `weapon.blastDamage`/`weapon.pierceDamage` are display data and are not copied into `blastYield`. Gun-type mounts use the cloned `WeaponInfo`, and `mount.ammo` changes are mirrored into `Gun.magazineCapacity`/`Gun.magazines` when possible (the showcase example clones the `Gunpod12.7mm` gunpod).
- A new missile definition is registered in the encyclopedia, `Lookup` and `IndexLookup`. In addition, the loader finds vanilla weapon mounts whose projectile's `Missile.definition` matches the new entry's `basedOn` and generates up to 8 complete loadout mount clones (`WeaponMount`, `WeaponInfo`, mount prefab, projectile prefab) wired to the new definition, with lookup and hardpoint option registration like a new weapon. A 3D Workshop scene can set optional `ordnance.blastYield`/`ordnance.pierceDamage` values that the current loader writes to cloned prefabs; those values were not yet run in game. In the 2026-12-26 run, 3 GPO-N-based missile definitions generated 15 mounts, and one workshop scene replaced the mesh, recoloured a material and added 6 part markers on 6 cloned prefabs.
- A new map is a cloned `MapDetails` with a new `JsonKey.Path` (`Type = GameWorldPrefab`), reusing the base map's `RootScene` and `AdditiveScene`. Its `settings.*` values are written into the live `MapSettings` when it loads. A workshop map asset can supply latitude and map size as fallbacks and safe `Assets/...` scene paths only.
- New entries with 3D Workshop assets also get the workshop scene applied: one representative renderer mesh is replaced with the exported OBJ mesh, cloned materials are recoloured, visible parts become child marker objects. Preview meshes are never applied. Overrides do not get mesh or part changes.
- `builtInMapCount` is left at the vanilla count because `MapLoader.OnEnable` sets it before our postfix appends maps.

### Observed in game (2026-12-26)

The owner patched the real 0.35.4 install with XenonPatcher (BepInEx 5.4.23.6) and launched it with `mods/thatssickbro.xen`. `BepInEx/LogOutput.log` (67 lines, no warnings or errors) shows `Loader 1.0.0 starting`, 1 enabled mod, `Multiplayer signature: xenon-1-46bac5750d77 (overrides: 1, new entries: 3)`, registration of `gpo-boost-x`, `nuclearBomb1_strategic_2` and `nuclearBomb1_strategic_WS`, workshop mesh application on the cloned prefab and generated projectiles, 15 generated loadout mounts, and `Encyclopedia ready: 1 overrides applied, 3 new entries registered, 15 loadout mounts generated for new missiles, 6 workshop scenes applied (meshes 6, parts 36)`. In the F8 menu the **Added content** tab listed the A-19 override and the three new missiles with workshop summaries; a hangar weapon selector listed the generated GPO-N (250kt) mounts and the cockpit HUD showed a GPO-N (250kt) weapon selected. The installed loader payload was from 20:33, older than the current source (20:45), so `ordnance.blastYield` and later fixes were not tested; new aircraft/vehicle/weapon/map clones, firing, damage and clean unpatch were not part of the run. See [VERIFICATION.md](VERIFICATION.md) and `screenshots/`.

### Runtime clones, scene loads and Mirage prefab identity (2026-12-27)

- `Encyclopedia.AfterLoad` runs while the MainMenu scene is loading. Prefab clones made with `Object.Instantiate` belong to that scene, and Unity destroys them when it unloads even though the encyclopedia still references them. The loader now parents all cloned prefabs (33 with `thatssickbro.xen`) under one inactive `DontDestroyOnLoad` object, `Xenon_RuntimePrefabs`. The clones keep `activeSelf = true`, so instances the game creates from them are active; while the holder is inactive, the template components do not run.
- Mirage `NetworkIdentity._prefabHash` is serialized and copied by `Instantiate`. A clone of `nuclearBomb1_strategic.prefab` kept `_prefabHash = -1803043570`; `NetworkManagerNuclearOption.RegisterPrefabs()` -> `RegisterAll(Encyclopedia list)` reaches the vanilla prefab first and then throws `InvalidOperationException: Prefab with hash -1803043570 already registered` in `ClientObjectManager.RegisterPrefab`. Cloned prefabs now get a stable unique `PrefabHash` (FNV-1a over `xenon.prefab:<seed>`; 0 is never used, and hashes of encyclopedia `unitPrefab`s and of earlier clones are skipped by retrying with a `#n` suffix), so host and clients agree on the hash carried in spawn messages.
- `NetworkIdentity.Awake()` sets the serialized `_hasSpawned` flag and destroys the object if it was already true. Because the clone templates are instantiated active during setup, their own Awake sets `_hasSpawned = true`; copies made from such a template would be destroyed in Awake. The loader clears `_hasSpawned` when it moves the templates under the inactive holder.
- `RegisterPrefabs()` registers only the player, airbase, formation prefab and each definition list's `unitPrefab`. Per-mount projectile clones (`WeaponInfo.weaponPrefab`, used by `MountedMissile` via `Spawner.SpawnMissile(GameObject, ...)`) are not in those lists; the loader's `RegisterPrefabs` postfix registers them with `ClientObjectManager.RegisterPrefab`. Server spawn messages carry the instance's `PrefabHash`; clients look up that hash in `ClientObjectManager` and instantiate the registered template. Host mode reuses the server object and does not need the lookup.
- Failure seen without this handling: `Hardpoint.SpawnMount`'s `Object.Instantiate(weaponMount.prefab, transform)` threw `ArgumentNullException ... data` when the generated mount's cloned prefab had been destroyed. That aborted `Unit.InitializeUnit()`'s multicast (pilot, fuel, power, boot and weapon stations never initialized, so the plane never started and no weapon mass, drag or cost was applied). `RegisterAll` threw `NullReferenceException` in `GetNetworkIdentity` on destroyed missile prefabs. With the fix and the 16:34 payload, the 2026-12-27 game session logged `Kept 33 cloned prefab(s)...` and `Registered 18/18 cloned prefab network identities...`, spawned a KR-67 Ifrit with a GPO-N (250kt) loadout row selected and flew with zero exceptions in `Player.log` (see [VERIFICATION.md](VERIFICATION.md)). With the final payload (hash-collision guard) and a temporary test mod, the log showed `Kept 44 cloned prefab(s)...`, `24 cloned NetworkIdentity component(s)...` and `Registered 24/24 cloned prefab network identities...`, also with zero exceptions. The game does not log the mount key and its hangar sorts equal names with an unstable sort, so equipping a generated clone in flight is not proven.

## Deep dive highlights (static, from AssetRipper and ILSpy)

Full details, evidence tags and extracted data are in [GAME-DEEP-DIVE.md](GAME-DEEP-DIVE.md). Nothing here is runtime-verified in game unless stated.

- **No official content API** [code]: `NuclearOption.ModScripts` covers missions and aircraft liveries only; `NuclearOption.ModdingApi` is chat commands only. There is no API to register units, weapons, maps, scenes, meshes or materials.
- **Mod-loader detection** [code]: `ModLoaderDetector` sees BepInEx/Doorstop through environment variables, `--doorstop-` arguments and loaded assembly names, logs `Third-party mod loader detected.` and sets a flag. The flag is used in one place only: a one-time engine-update panel on first 0.35 startup. No kick, block or disable path was found. **In game: unverified.**
- **Nuclear weapons** [asset/code]: the nuclear flags are `weapon.nuclear` and `weapon.strategic` on `WeaponInfo`, not on `MissileDefinition`. The 0.35.4 catalog has 14 nuclear weapon mounts (for example `nuclearBomb1_strategic_external`, `nuclearBomb1_external`, `BallisticMissile1_tacNuke_single`, `CruiseMissile20kt_internalx2`, `AIR-2_Genie_single`), 3 nuclear missile definitions (`nuclearBomb1`, `nuclearBomb1_strategic`, `ballisticMissile1_tacNuke`) and 2 nuclear launcher vehicles (`HLT-TBM-N`, `Truck2-TBM-N`).
- **Real ordnance damage** [code/asset]: `Missile.GetYield()`/`GetPierce()` return the prefab's serialized `blastYield`/`pierceDamage`, not `WeaponInfo.blastDamage`/`pierceDamage` (those are used by guns and UI display). Values show kg TNT scale: GPO-N 1.5kt has `blastYield = 1,500,000`, GPO-N 250kt has `250,000,000`, Piledriver TBM 20kt has `20,000,000`; all have `pierceDamage` 500-1500. A clone keeps the base prefab's values.
- **Mount resolution** [code]: `WeaponMount.Initialize()` overwrites the mount's `info`, `ammo`, `mountName` and mass from the prefab. For ordnance it reads `WeaponInfo.weaponPrefab` → `Missile.definition.mass/value`; for guns it reads ammo from the `Gun` component(s), not `mount.ammo`. Do not call `Initialize()` on vanilla assets.
- **Loadout flow** [code]: the loadout selector shows `HardpointSet.weaponOptions`; saved loadouts store `WeaponMount.jsonKey` and resolve through `weaponOptions` or `Encyclopedia.WeaponLookup`. New mounts must be added to `weaponOptions` or selected by key through `WeaponLookup`.
- **Prefabs and meshes** [asset]: `CAS1.prefab` has 279 GameObjects, 143 MeshRenderers, 38 MeshColliders and 8 hardpoint sets; `6x6_1_AA.prefab` has 14 GameObjects; `nuclearBomb1_strategic.prefab` is a single-root prefab with `Missile.blastYield = 250,000,000`. Meshes are standard Unity `Mesh` assets in `resources.assets` with vertex data, index buffer and `resources.assets.resS` streams; Xenon's `GameMeshExtractor` reads one representative mesh per prefab.
- **Maps** [asset/code]: terrain is a grid of mesh tiles in the additive scenes (`Terrain1_additive.unity` alone has 2,466 MeshRenderers), not a Unity `Terrain` component. `MapLoader` loads scenes by build path only; new terrain geometry needs an AssetBundle plus a scene loader, or replacement of mesh tiles, and the stock game exposes neither. Xenon's map clones reuse the base additive scene and override `MapSettings`.

## Public sources studied

- **BatongMaster/NOCustomMaps** - BepInEx plugin loading custom maps as Unity scenes since 0.35. Source notes: since December 2026 the game counts maps past `builtInMapCount` as modded and derives their ids from a hash of the key; maps are appended to `MapLoader.Maps`; scene maps use the `GameWorld` root scene plus an additive scene carrying `MapSettings`; `MapDetails.Matches` accepts alternative keys; map loading is hooked at `MapLoader`/`LevelInfo.ApplyMapSettings`.
- **MinecrackTyler/NOMapLoader** - map structure documentation: `MapSettings`, `TerrainScatter`, `MapDetails`, `Datum`, road networks, sea lanes, terrain layout. Xenon's map catalog mirrors the airbases, roads, sea lanes and spawn points those structures describe.
- **nikkorap/NOBlueprinter-Editor** - building assets with the game's own prefabs, components and ScriptableObjects. Source notes: appending new aircraft to hangars by replacing `hangar.availableAircraft`; adding a `WeaponMount` to `WeaponManager.hardpointSets[index].weaponOptions`; assigning `LookupIndex` and adding definitions to `encyclopedia.IndexLookup`; the `Application.version` suffix trick for multiplayer version mismatch.
- **Nuclear Option: Terrain Generator** (Nexus Mods mod 13) and the **Nuclear Option Modding Documentation** wiki - background on terrain and modding conventions.
- Static inspection of the owner's legal Steam copy (read-only): `resources.assets`, `level*`, `globalgamemanagers`, `Managed/Assembly-CSharp.dll`, `build-hash.txt`. Decompiled output and downloaded tools lived only in the ignored `.research/` scratch folder and are not part of the repository.

## Known gaps

- Custom terrain, scenes, textures, prefab files and AssetBundles are not imported by Xenon yet. New maps reuse the base map's scene and terrain; the 3D Workshop map grid is a generated preview, not game terrain. A 3D Workshop OBJ mesh replaces one representative renderer of a cloned new entry at runtime; other renderers, colliders and textures stay as the base prefab.
- New content runtime cloning was observed in game on 2026-12-26 for new missile definitions, their generated loadout mounts and a 3D Workshop scene on cloned missiles (see above). On 2026-12-27 a KR-67 Ifrit with a GPO-N (250kt) forward-weapon-bay row selected spawned and flew without exceptions after the prefab-lifetime/hash fix; the game does not log the mount key, so a generated mount in flight is not proven (see above). New aircraft, vehicle and weapon clones, new maps, workshop assets on those content types, new weapon projectile prefab clones, firing/damage and remote multiplayer clients have not been run inside Nuclear Option yet.
- Real ordnance yield and penetration normally stay at the cloned projectile prefab's `Missile.blastYield`/`pierceDamage`. The 2026-12-27 loader payload wrote optional `ordnance.blastYield`/`pierceDamage` from the 3D Workshop scene to cloned projectile prefabs (log: `blastYield 5E+10`), but the effect was not observed in an explosion; `weapon.blastDamage`/`weapon.pierceDamage` are display data only.
- Loadout/standard loadout pre-selection, aircraft preview cameras and hangar UI refresh after cloning may need follow-up testing in game.
- Enabling or disabling a mod in the F8 menu renames the file immediately but the running game keeps the startup selection; restart to apply.
- The loader does not inspect or adjust other BepInEx plugins.
- Game updates beyond 0.35.x with Unity 6000.3 are not supported; the patcher refuses other version series.
