# Nuclear Option 0.35.4 - deep dive with AssetRipper and ILSpy

This is a static-analysis reference for the loader and the 3D workshop. It was produced on 2026-12-26 from the owner's installed copy of Nuclear Option 0.35.4 (Unity 6000.3.28f1, build `11f64f2adfb3`, Steam app 2168680). The game folder was opened read-only; no file in it was changed.

Evidence tags used below:

- **[code]** observed in decompiled `Assembly-CSharp.dll` (ILSpy 9.1.0.7988).
- **[asset]** observed in AssetRipper 2.0.0 exports (YAML prefabs, scenes, ScriptableObjects, meshes) or in the Xenon catalog scan of the same assets.
- **[inferred]** a conclusion drawn from the code or assets, not directly observed.
- **[in game: unverified]** runtime behaviour that still needs a test inside the game.

Decompiled code and extracted game assets are **not** in the repository. They live only under `.research/` (gitignored).

## 1. Tools, inputs and output locations

| Tool | Version / source | Where it is |
| --- | --- | --- |
| ILSpy command line (`ilspycmd`) | `9.1.0.7988` from NuGet. Latest 11.x refuses to install on .NET SDK 8.0.425 (tool settings format); 9.1 works. | `.research/tools/ilspycmd.exe` |
| AssetRipper Free (Windows x64) | `2.0.0`, `AssetRipper_win_x64.zip` from GitHub releases | `.research/tools/AssetRipper/AssetRipper.GUI.Free.exe` |
| Decompiled game assembly | `NuclearOption_Data/Managed/Assembly-CSharp.dll` (3.6 MB) -> one 220,912-line C# file | `.research/ilspy/csharp/Assembly-CSharp.decompiled.cs` |
| Decompiled firstpass assembly | `Assembly-CSharp-firstpass.dll` | `.research/ilspy/firstpass/` |
| AssetRipper PrimaryContent export | models, textures, shaders, scripts, assemblies (24,471 files) | `.research/tools/extracted/PrimaryContent/` |
| AssetRipper UnityProject export | `ExportedProject/` with 985 prefabs, 3,553 mesh assets, 9 scenes, 445 materials, 1,562 textures (30,970 files total) | `.research/tools/extracted/UnityProject/ExportedProject/` |
| Targeted YAML probes | single-object YAML fetched through AssetRipper's HTTP API | `.research/ripper-targeted/` |

AssetRipper 2.0.0 is a web UI only; it has no standalone CLI binary. It was started headless and driven through its local HTTP API:

```bash
.research/tools/AssetRipper/AssetRipper.GUI.Free.exe --headless --port 17654
# load the game folder (the game version was detected as 6000.3.28f1)
curl -X POST http://127.0.0.1:17654/LoadFolder --data-urlencode 'Path=C:\Program Files (x86)\Steam\steamapps\common\Nuclear Option'
# full exports
curl -X POST http://127.0.0.1:17654/Export/PrimaryContent --data-urlencode 'path=<abs path>'
curl -X POST http://127.0.0.1:17654/Export/UnityProject   --data-urlencode 'path=<abs path>'
```

AssetRipper logged some `TypeTreeObject.DoubleTypeTreeObject.ReadRelease` exceptions while loading, but it finished processing and both exports returned HTTP 302 and wrote complete trees. The API also exposes `/Assets/Yaml?Path=...` and `/Assets/Model.glb?Path=...` for one asset. Example asset path for `resources.assets` (collection index 11 in that session): `{"C":{"B":{"P":[]},"I":11},"D":19814}`.

The Xenon catalog used for field names is `.research/catalog.json`, written by:

```bash
src/Xenon.Editor/bin/Release/net8.0/XenonEditor.exe --headless scan --json \
  --game "C:/Program Files (x86)/Steam/steamapps/common/Nuclear Option" > .research/catalog.json
```

## 2. Official modding surface and BepInEx detection

Several namespaces look like an official mod API, but the surface is narrow:

- **[code]** `NuclearOption.ModScripts` has only `ModTypes.Missions` (`MissionMod`) and `ModTypes.AircraftLivery` (`AircraftLiveryMod`), plus Steam Workshop upload helpers. `NuclearOption.AddressableScripts.ModFoldersImpl` has `AppDataSkins` and `WorkshopSkins` (livery/skin folders under `Application.persistentDataPath + "/Skins"` or Steam Workshop). These load Addressables catalogs (`catalog_1.json`, AssetBundles) for **missions and aircraft liveries only**.
- **[code]** `NuclearOption.ModdingApi` contains only chat command registration helpers (`ChatCommands.RegisterServerCommand`, `RegisterClientCommand`, argument types). It is not a unit, weapon, map or asset API.
- **[code]** There is no official API to register new aircraft, vehicles, weapons, missiles, maps, scenes, meshes or materials.

The game **does detect third-party mod loaders**:

- **[code]** `ModLoaderDetector` (`[RuntimeInitializeOnLoadMethod(BeforeSceneLoad)]`) sets `ThirdPartyModLoaderDetected = true` when any of these is present: environment variables `DOORSTOP_INITIALIZED`, `DOORSTOP_INVOKE_DLL_PATH`, `DOORSTOP_MANAGED_FOLDER_DIR`; a command-line argument starting with `--doorstop-`; or any loaded assembly whose name starts with `BepInEx`, `MelonLoader`, `UnityModManager`, `0Harmony`, `HarmonyLib`, `MonoMod.RuntimeDetour` or `Doorstop`. It logs `"Third-party mod loader detected."`.
- **[code]** The flag is read in exactly one place: on the first 0.35 startup (`PlayerPrefs` key `FirstStartup0.35` absent), `engineUpdatePanel.SetActive(true)` is called if the flag is true. No kick, block or disable path was found in the decompiled code.
- **[inferred]** BepInEx 5 with Doorstop should start the game and show an engine-update notice once on first 0.35 launch. **[in game: unverified]**

## 3. Unit definitions

### 3.1 Class hierarchy and shared fields

- **[code]** `UnitDefinition : ScriptableObject, INetworkDefinition, IHasJsonKey` is the base for `AircraftDefinition`, `VehicleDefinition`, `MissileDefinition`, and other unit types. Fields:

  `typeIdentity` (`TypeIdentity`), `roleIdentity` (`RoleIdentity`), `leadershipPriority`, `positionOrder`, `jsonKey`, `WorkshopTag`, `RichPresenceOverride`, `unitName`, `bogeyName`, `description`, `code`, `visibleRange`, `iconRange`, `radarSize`, `friendlyIcon`, `hostileIcon`, `mapIcon`, `mapOrient`, `IsObstacle`, `iconSize`, `mapIconSize`, `captureCapacity`, `captureStrength`, `captureDefense`, `length`, `width`, `height`, `value`, `mass`, `manpower`, `armorTier`, `damageTolerance`, `impactTolerance`, `CanSlingLoad`, `unitPrefab`, `spawnOffset`, `IgnoreSubmergeDamage`, private serialized `disabled` and `isEventContent`, `dontAutomaticallyAddToEncyclopedia`, `ShowInEncyclopedia`, `minEditorHeight`, `maxEditorHeight`.

- **[code]** `TypeIdentity` is five floats in `[0,1]`: `surface`, `air`, `missile`, `radar`, `strategic`. `strategic` is used as a threat multiplier in AI target selection, not as a boolean flag. `RoleIdentity` is four floats: `antiSurface`, `antiAir`, `antiMissile`, `antiRadar`.
- **[code]** `CacheMass()` sets `mass = unitPrefab.GetComponent<Unit>().GetPrefabMass()`. The serialized `mass` is a cached value.
- **[code]** `IsAllowed(includeEventContent)` returns false when `disabled`, and for `isEventContent` only when event content is enabled. `JsonKey` setter throws outside the Unity editor.

### 3.2 Aircraft

- **[code]** `AircraftDefinition : UnitDefinition` adds `aircraftParameters` (`AircraftParameters`), `aircraftInfo` (`AircraftInfo`) and `restRotation` (`Vector3`).
- **[code]** `AircraftInfo` fields: `emptyWeight`, `maxSpeed`, `stallSpeed`, `maneuverability`, `maxWeight`.
- **[code]** `AircraftParameters : ScriptableObject` fields: `aircraftName`, `rankRequired`, `airfoils` (`Airfoil[]` with `name`, `liftCoef`, `dragCoef` animation curves), `DefaultPlayerLoadout` (`Loadout`), `StandardLoadouts` (`StandardLoadout[]` with `disabled`, `Name`, `loadout`, `FuelRatio`), `DefaultFuelLevel`, `liveries` (`name`, `faction`, `assetReference`), `StatusDisplay`, `HUDExtras`, `physicalHUDExtras`, `takeoffMusic`, `AoAEffects`, `aircraftGLimit`, `PIDReferenceAirspeed`, `maxSpeed`, `takeoffSpeed`, `takeoffDistance`, `verticalLanding`, `turningRadius`, `cornerSpeed`, `approachSpeed`, `landingSpeed`, `shortLandingSpeed`, `cruiseThrottle`, `minimumRadarAlt`, `levelBias`, `hoverTiltFactor`, `lowFuelThreshold`, `collectivePID`, `hoverPID`, `tiltPID`, `groundTurningRadius`.
- **[asset]** Real catalog keys (16): `UFO` ("???"), `CAS1` A-19 Brawler, `FastBomber1` Alkyon AB-4, `CargoJet1` C-75 Mercator, `COIN` CI-22 Cricket, `EW1` EW-25 Medusa, `Fighter1` FS-12 Revoker, `SmallFighter1` FS-20 Vortex, `Multirole1` KR-67 Ifrit, `UCAV1` Q-4D Hammerhead, `AttackHelo1` SAH-46 Chicane, `Darkreach` SFB-81 Darkreach, `trainer` T/A-30 Compass, `UtilityHelo1` UH-90 Ibis, `QuadVTOL1` VL-49 Tarantula, `VTOLTrainer1` VT-7 Vagrant.
- **[asset]** The scanner skips pointer/array fields (standard loadouts, liveries, airfoils, HUD extras) so the catalog holds 85 scalar fields for an aircraft. `DefaultPlayerLoadout` and `StandardLoadouts` use the `Loadout` structure described in section 4.4; a full aircraft editor would need to read those asset objects directly.

### 3.3 Ground vehicles

- **[code]** `VehicleDefinition : UnitDefinition` adds one field: `vehicleType` (`VehicleType` enum). Enum order: `TRUCK=0`, `UGV=1`, `LCV=2`, `AFV=3`, `MBT=4`, `ART=5`, `AAA=6`, `IR_SAM=7`, `R_SAM=8`, `RDR=9`.
- **[asset]** 49 vehicle entries are scanned. Examples: `6x6_1_AA` AFV6 AA has `vehicleType=7` (IR_SAM), `mass=20000`, `armorTier=3`, `captureCapacity=4`; `HLT-TBM-N` HLT Nuclear TBM Launcher and `Truck2-TBM-N` MSV Nuclear Ballistic Missile Launcher are `vehicleType=5` (ART) and are the two nuclear launch vehicles.
- **[code]** Runtime behaviour lives on the `GroundVehicle` component (`GroundVehicle.cs`), not on the definition: wheels/axles, deployable parts, turrets, `weaponManager`/weapon stations, cargo, airdrop; the prefab supplies these.

### 3.4 Missile definitions

- **[code]** `MissileDefinition : UnitDefinition` adds no serialized fields of its own besides a cached mass. `GetMass()` reads `unitPrefab.GetComponent<Missile>().GetMass()`.
- **[asset]** 44 missile entries are scanned, with 48 distinct `definition.*` fields including `definition.code`, `length`, `width`, `height`, `mass`, `value`, `armorTier`, `damageTolerance`, `spawnOffset`, etc. Examples: `bomb_125_HD` PAB-125HD (mass 125, length 1.75), `nuclearBomb1` GPO-N (1.5kt) (mass 400), `nuclearBomb1_strategic` GPO-N (250kt) (mass 400), `ballisticMissile1_tacNuke` Piledriver TBM (20kt) (mass 2500).
- **[inferred]** Damage, yield, motor and seeker values are **not** on `MissileDefinition`; they are serialized on the prefab's `Missile` component (section 4.3). Changing `definition.*` alone will not change blast yield or penetration.

### 3.5 Encyclopedia and lookups

- **[code]** `Encyclopedia` (`ScriptableObject`) holds lists: `aircraft`, `vehicles`, `missiles`, `buildings`, `ships`, `scenery`, `otherUnits`, `weaponMounts`, `factions`, plus static `Lookup` (`Dictionary<string, UnitDefinition>`), static `WeaponLookup` (`Dictionary<string, WeaponMount>`) and instance `IndexLookup` (`List<INetworkDefinition>`).
- **[code]** `Encyclopedia.AfterLoad()` (private, called by a `ResourcesAsyncLoader<Encyclopedia>` after the asset loads): clears lookups; calls `CacheMass()` on aircraft, vehicles, missiles, ships, other units; calls `WeaponMount.Initialize()` on every mount; sorts aircraft and vehicles by `value`; fills `Lookup`, `WeaponLookup`, and assigns `LookupIndex = IndexLookup.Count` then adds each definition/mount/faction to `IndexLookup`. Xenon's postfix therefore runs after all vanilla initialization.
- **[inferred]** For new entries, `Lookup.Add` will throw on duplicate keys. Registration helpers must not add a key twice (for example if both `Lookup` and a list are appended twice on repeated calls).

## 4. Weapons, ordnance and nukes

### 4.1 Classes and fields

- **[code]** `WeaponMount : ScriptableObject, INetworkDefinition, IHasJsonKey`: `prefab` (GameObject), `jsonKey`, `info` (`WeaponInfo`), `mountName`, `description`, `ammo` (int), bool flags `turret`, `missileBay`, `radar`, `tailHook`, `slingloadHook`, `countermeasure`, `colorable`, `Cargo`, `Troops`, `sortWeapons`, `GearSafety`, `GroundSafety`, `GunAmmo`; `emptyCost`, `emptyMass`, `mass` (hidden), `drag`, `emptyDrag`, `RCS`, `emptyRCS`; private `disabled`, `isEventContent`; `dontAutomaticallyAddToEncyclopedia`.
- **[code]** `WeaponInfo : ScriptableObject`: `weaponPrefab` (GameObject), `effectiveness` (`RoleIdentity`), `targetRequirements` (`TargetRequirements` struct: `lineOfSight`, `minAltitude`, `maxAltitude`, `minRange`, `maxRange`, `maxSpeed`, `minIR`, `minRadar`, `minAlignment`, `minOwnerSpeed`, `minValue`), `pK`, `weaponName`, `shortName`, `description`, `fireInterval`, `muzzleVelocity`, `maxSpeed` (default -1), `dragCoef`, `gravMult`, `pierceDamage`, `blastDamage`, `weaponIcon`, `armorTierEffectiveness`, `airburstHeight`, `visibilityWhenFired`, `costPerRound`, `massPerRound`, booleans `useWeaponDoors`, `boresight`, `laserGuided`, `missile`, `bomb`, `glideBomb`, `gun`, `overHorizon`, `nuclear`, `strategic`, `energy`, `jammer`, `troops`, `hideInDisplay`, `cargo`, `mountedUnit`, `rearmGround`, `rearmShip`, `sling`, `jato`.
- **[code]** `Weapon : MonoBehaviour`: `attachedUnit`, `info`, `ammo`, `priority`, protected `weaponStation`, `hardpoint`, `mount`; `AttachToHardpoint` stores aircraft/hardpoint/mount; `GetMass()` = `info.massPerRound * GetAmmoTotal()`.
- **[code]** `Gun : Weapon`: adds fire rate, spread, muzzles, audio, tracer, magazine fields (`magazineCapacity`, `magazines`, `maxMagazines`, `startLoaded`, private `fireRate`, `fireInterval`, `bulletsLoaded`), overheat data. `LoadAmmunition(WeaponMount)` sets `info = weaponMount.info` and `ammo = bulletsLoaded + magazines * magazineCapacity`. `AttachToHardpoint` calls `LoadAmmunition(mount)` only when `mount.GunAmmo` is true; built-in hardpoint guns are loaded separately in `Hardpoint.SpawnMount` (`gun.LoadAmmunition(weaponMount)`).
- **[code]** `Missile : Unit, IDamageable, IRadarReturn, ICommandable`: serialized physics/motor/seeker fields (`motors`, `mass`, `finArea`, `torque`, `gLimit`, `maxTurnRate`, `liftCurve`, `dragCurve`, `armorProperties`, ...), payload fields `warhead`, `blastYield`, `pierceDamage`, `proxyFuse`, `impactFuse`, `impactFuseDelay`, a private serialized `WeaponInfo info`, and `unitCommand`. Public `GetWeaponInfo()`, `GetYield()` (returns `blastYield`), `GetPierce()` (returns `pierceDamage`). Base class `Unit` holds the `definition` reference (`UnitDefinition` or derived) and `NetworkHQ`, etc.
- **[code]** `MissileLauncher : Weapon` has `[SerializeField] public MissileDefinition missile` and spawns `Spawner.SpawnMissile(missile, ...)`; `Spawner.SpawnMissile(MissileDefinition, ...)` instantiates `missile.unitPrefab`. `Spawner.SpawnMissile(GameObject weaponPrefab, ...)` instantiates the prefab from `WeaponInfo.weaponPrefab`.

### 4.2 How a mount's info is resolved: `WeaponMount.Initialize()`

Observed order in `WeaponMount.Initialize()` **[code]**:

1. If `Cargo`, sums `Unit.GetMass()` from all `Unit` components in the prefab into `mass`.
2. If `info != null` and `info.weaponPrefab != null`: gets `Missile` on `info.weaponPrefab` (the projectile prefab). If found: sets `info.massPerRound = missile.definition.mass` and `info.costPerRound = missile.definition.value`, sets `mass = emptyMass + info.massPerRound * ammo`, then looks for `Weapon[]` components in the mount `prefab`; if any exist, sets `ammo = count`, `mountName = weaponName (xN)` and replaces `info` with `components[0].info`. Then returns.
3. Else looks for a `Gun` in children of the mount `prefab`: `ammo = gun.GetFullAmmo()`, `mountName = weaponName (N rounds)`, `info = gun.info`.
4. If not Cargo, returns; otherwise also uses `Weapon[]` on the mount prefab (Cargo/Troops mounts) to set ammo and info.

Consequences **[inferred]**:

- The runtime `WeaponMount.info` is the **prefab weapon's** `info`, not necessarily the ScriptableObject's original `info`. A new mount must set the cloned prefab's `Weapon.info` (or `Gun.info`) to the cloned `WeaponInfo`, as Xenon already does, **and** set `WeaponInfo.weaponPrefab` to the cloned projectile prefab.
- `ammo` for a gun mount comes from the `Gun` component's full ammo calculation, not from `mount.ammo`. Changing `mount.ammo` on a gunpod clone does not change magazine/bullet counts; the `Gun` component's serialized `magazines` / `magazineCapacity` do.

### 4.3 What drives real damage and nuclear yield

- **[code]** `Missile.Detonate` calls `warhead.Detonate(..., blastYield, ...)`; `RpcDetonate` calls `DamageEffects.BlastFrag(blastYield, position, ownerID, persistentID)`. `Missile.TakeDamage` and `PenetrateObject` use the prefab's `pierceDamage`.
- **[code]** `WeaponInfo.pierceDamage` and `blastDamage` are used by guns/bullets (`Gun` code around `DamageEffects.ArmorPenetrate`, `Bullet` construction) and by UI display when there is no `weaponPrefab`. For display, the encyclopedia shows `weaponPrefab.GetComponent<Missile>().GetPierce()` / `GetYield()` when `weaponPrefab != null`; otherwise `info.pierceDamage` / `info.blastDamage`.
- **[code]** `Warhead.Detonate` computes effect scale from `blastYield` (`Mathf.Pow(blastYield, 0.3333f)`), and uses `blastYield > 200f` to decide whether to keep a shockwave object (`Shockwave.SetOwner(ownerID, blastYield * 1E-6f)`).
- **[asset]** Real values show the split clearly:

  | Asset | `Missile.mass` | `Missile.blastYield` | `Missile.pierceDamage` | `WeaponInfo.blastDamage` | `WeaponInfo.pierceDamage` |
  | --- | --- | --- | --- | --- | --- |
  | `nuclearBomb1.prefab` GPO-N (1.5kt) | 400 | 1,500,000 | 500 | (see its info) | - |
  | `nuclearBomb1_strategic.prefab` GPO-N (250kt) | 400 | 250,000,000 | 500 | 500 | 700 |
  | `ballisticMissile1_tacNuke.prefab` Piledriver TBM (20kt) | 2500 | 20,000,000 | 1500 | 200 | 1500 |
  | `bomb_125_1.prefab` PAB-125 | 125 | 100 | 200 | - | - |
  | `bomb_125_HD.prefab` PAB-125HD | 125 | 100 | 200 | - | - |

- **[inferred]** `blastYield` is in kg TNT equivalent: 1.5 kt -> 1,500,000; 20 kt -> 20,000,000; 250 kt -> 250,000,000. The names and numbers match this scale.
- **[inferred]** For a **new nuclear weapon or bomb clone**, changing `weapon.blastDamage` / `weapon.pierceDamage` is not enough. The clone needs its own prefab (or a modified copy of the base prefab's `Missile` values) with `blastYield`, `pierceDamage`, `mass`, `definition` (`MissileDefinition` clone) and `info` (`WeaponInfo` clone) set. At runtime these are private serialized fields on `Missile`, normally set through reflection/Harmony or by cloning the prefab and writing fields with `XenonReflection.TrySetPath`.
- **[inferred]** The nuclear flags live on **`WeaponInfo`** (`nuclear`, `strategic`), not on `MissileDefinition`. `MissileDefinition` has no `nuclear` field. Real nuclear weapons are the 14 weapon mounts listed below; their projectile prefabs carry the large `blastYield`.

### 4.4 Loadout and hardpoint data flow

- **[code]** `Aircraft.weaponManager` (`WeaponManager`) has `HardpointSet[] hardpointSets`. `HardpointSet` fields: `name`, `precludingHardpointSets` (`List<byte>` of indices), `SymmetryWithPrev`, `SymmetryName`, `weaponOptions` (`List<WeaponMount>`; `[Tooltip("What mounts to show as options. Note: other mounts can still be loaded by customizing the mission json")]`), `dimensions` (`Vector3`), `massLimit` (float), runtime `mount` (`Loadout.Mount`), `hardpoints` (`List<Hardpoint>`).
- **[code]** `Hardpoint` fields: `transform`, `part` (`UnitPart`), `bayDoors`, `doorOpenDuration`, `editorCameraPoint`, private `pylonOptions`, `Pylon`, `Plug`, `BuiltInWeapons` (`Weapon[]`), `BuiltInTurrets`, `HardpointIndex` (int, default -1), `mount`.
- **[code]** `Hardpoint.SpawnMount(aircraft, mount, hardpointSet)` instantiates `weaponMount.prefab` under `transform`, applies `emptyMass`/`emptyDrag`/`emptyRCS`, registers every `Weapon` in children via `aircraft.weaponManager.RegisterWeapon(weapon, weaponMount, this)`, attaches turrets/radars/countermeasures if flagged, and handles Cargo via `UnitCargo`. `RegisterWeapon` creates or reuses a `WeaponStation` keyed by `weapon.info` and reads `weaponMount.info` for cost/nuclear checks.
- **[code]** `Loadout` (`Serializable`, `ICloneable`): `List<Mount> mounts` runtime view over serialized `_mounts` (`List<InspectorMount>` with `WeaponMount` and optional `InspectorCargoLoad`); `MAX_MOUNTS = 16`; `MAX_CARGO_UNITS = 64`. `SavedLoadout` (`List<SavedMount> Selected`) is the mission/loadout-menu JSON form; `SavedWeaponMount` stores a `Key` string equal to `WeaponMount.jsonKey`. `SavedWeaponMount.GetWeaponMount(hardpointSet)` looks in `hardpointSet.weaponOptions` (starting at index 1) for a matching `jsonKey`, then falls back to `Encyclopedia.WeaponLookup[Key]`. JSON converter writes `{ "Type": "Weapon", "Key": "<jsonKey>" }`.
- **[code]** Mission save/load UI uses `WeaponMount.jsonKey` for options (`hardPoint.Options.Add(weaponMount?.jsonKey ?? "")`).
- **[inferred]** A new loadout option appears in the normal loadout menu only if the new `WeaponMount` is appended to `HardpointSet.weaponOptions` (or selected via a mission JSON key, which resolves through `Encyclopedia.WeaponLookup`). For a new missile, a matching mount + `WeaponInfo` + projectile prefab chain is required.
- **[code]** Aircraft spawn flow: `WeaponManager.SpawnWeapons()` loops hardpoint sets, calls `LoadHardpointSet` → `hardpointSet.SpawnMounts` → `hardpoint.SpawnMount`; the prefab is what gets attached, and its `Weapon`/`Missile` components carry the runtime info.

### 4.5 Nuclear weapons in 0.35.4

**[asset]** Weapon mounts with `weapon.nuclear = true` (14):

- Tactical (non-strategic): `AIR-2_Genie_single` (AIR-2 Genie), `CruiseMissile20kt_internalx2` (ALND-4 (20kt) x2), `nuclearBomb1_external`, `nuclearBomb1_internal`, `nuclearBomb1_internalx2`, `nuclearBomb1_internalx4`, `nuclearBomb1_internalx4_stack` (all GPO-N (1.5kt)), `BallisticMissile1_tacNuke_single`, `BallisticMissile1_tacNuke_internalx2` (Piledriver TBM (20kt)).
- Strategic (`weapon.strategic = true`): `nuclearBomb1_strategic_external`, `nuclearBomb1_strategic_internal`, `nuclearBomb1_strategic_internalx2`, `nuclearBomb1_strategic_internalx4`, `nuclearBomb1_strategic_internalx4_stack` (all GPO-N (250kt)).
- Example values: `nuclearBomb1_strategic_external`: `mount.ammo=1`, `mount.mass=400`, `mount.emptyMass=0`, `mount.drag=0.3`, `weapon.blastDamage=500`, `weapon.pierceDamage=700`, `weapon.bomb=true`, `weapon.nuclear=true`, `weapon.strategic=true`, `weapon.costPerRound=28`, `weapon.massPerRound=400`. `BallisticMissile1_tacNuke_single`: `weapon.blastDamage=200`, `weapon.pierceDamage=1500`, `weapon.missile=true`, `weapon.nuclear=true`, `weapon.strategic=false`, `weapon.costPerRound=36.35`, `weapon.massPerRound=2500`.
- Missile definitions used by nuclear prefabs: `nuclearBomb1` (1.5kt), `nuclearBomb1_strategic` (250kt), `ballisticMissile1_tacNuke` (20kt).
- Nuclear launcher vehicles: `HLT-TBM-N`, `Truck2-TBM-N`.

Nuclear rules in code **[code]**:

- `WeaponChecker.MountAllowedNuclear`: a nuclear mount is available only if `MissionManager.AllowTactical()` and `player.PlayerRank >= MissionManager.i.tacticalMinRank`; a `strategic` mount also needs `MissionManager.AllowStrategic()` and `>= strategicMinRank`; and `hardpointSet.hardpoints.Count * mount.ammo <= airbase.GetWarheads()`.
- `WeaponChecker.PreferNukesFilter` for AI picks: if nuclear options exist and warheads/tactical rules allow, non-nuclear options are removed; if any strategic nuke fits, non-strategic options are removed.
- `WeaponManager.GetCurrentWarheads`, rearm code and `Loadout.AllowedByHQ` count ammo of stations whose `WeaponInfo.nuclear` is true; rearm consumes `airbase.RemoveWarheads`. Nuclear ammo is limited by airbase/`WarheadStorage` stock, not just money.
- `WeaponInfo.strategic` is also checked by `Loadout.AllowedByHQ` against `MissionManager.AllowStrategic()`.
- Nuclear `blastYield > 200` keeps the `Shockwave` effect object; `Missile.ExplosionForceOnPhysicsFrame` only runs extra physics force for `blastYield <= 200f` (larger yields use the Warhead/Shockwave path).

### 4.6 How to link a new missile or weapon

**[inferred, from the code paths above]**

- **New gun or other direct-fire weapon** (for example a gunpod clone): clone `WeaponMount`, clone `WeaponInfo`, clone the mount `prefab` and its `Gun` components; set cloned `Gun.info = clonedInfo`; set `clonedInfo.weaponPrefab` only if the weapon launches a projectile; add cloned mount to `encyclopedia.weaponMounts`, `WeaponLookup`, `IndexLookup` and to every `HardpointSet.weaponOptions` that offered the base mount. `Gun` ammo comes from `Gun` fields (`magazineCapacity`, `magazines`), not `mount.ammo`.
- **New missile/bomb** (including nukes): the minimal chain is:
  1. `MissileDefinition` clone (encyclopedia `missiles`, `Lookup`, `IndexLookup`) — unit metadata (`jsonKey`, `unitName`, `mass`, `value`, ...).
  2. A projectile prefab clone with `Missile.definition = newDefinition`, `Missile.info = newInfo`, and the desired private `Missile.blastYield` / `pierceDamage` / `mass`. `Missile` reads `GetYield()`/`GetPierce()` from these private fields.
  3. `WeaponInfo` clone with `weaponPrefab = clonedProjectilePrefab`, flags (`missile`/`bomb`/`nuclear`/`strategic`), names, costs, `pK`, target requirements.
  4. `WeaponMount` clone with `prefab` = a mount/pylon prefab clone, `info = newInfo`, `jsonKey`, `ammo`, masses/drag. For external pylon mounts the prefab is a `MountedMissile` weapon whose `info.weaponPrefab` is launched by `MountedMissile`; for internal/bomb-bay mounts the prefab has `Weapon`/`MissileLauncher` components and `Hardpoint.SpawnMount` uses `weaponMount.prefab`.
  5. Append the mount to `encyclopedia.weaponMounts`, `WeaponLookup`, `IndexLookup` and to the target `HardpointSet.weaponOptions` (auto by base mount, or explicit aircraft/index).
- **Caveat:** `Encyclopedia.AfterLoad` already ran `WeaponMount.Initialize()` before a postfix. Cloned mounts must either copy the already-resolved `info` and be kept consistent, or call `Initialize()` on the clone after its prefab/info fields are set. Calling `Initialize()` on the **vanilla** base `WeaponMount` would mutate the vanilla asset (it overwrites `info`, `ammo`, `mountName`, `mass`) and must be avoided.
- **Caveat:** `WeaponMount.weaponOptions` is a `List<WeaponMount>` inside each `HardpointSet`; modifying it in place affects only the in-memory ScriptableObjects and does not persist to disk.

## 5. Prefabs and meshes

### 5.1 Real prefab structure

**[asset]** Extracted prefab YAML files live under `ExportedProject/Assets/GameObject/<name>.prefab` (985 prefabs). Summary from parsed YAML:

| Prefab | GameObjects | Renderers | Colliders | MonoBehaviours (scripts) | Notes |
| --- | --- | --- | --- | --- | --- |
| `CAS1.prefab` (A-19 Brawler) | 279 | 143 MeshRenderer | 38 MeshCollider, 3 BoxCollider | 82, including 33 `AeroPart`, 6 `ControlSurface`, 5 `FuelTank`, 3 `LandingGear`, 2 `Gun`, 2 `TurbineEngine`, 2 `Transmission`, 2 `PropFan`, 1 `Aircraft`, 1 `WeaponManager` | 1 Rigidbody; `m_Layer: 14`; hierarchy names include `fuselage_F`, `cockpit`, `nose`, `canopyFrame`, `canopyGlass`, `pilot`, `lod1`; 8 hardpoint sets (section 4.4) |
| `6x6_1_AA.prefab` (AFV6 AA) | 14 | 6 MeshRenderer | 2 BoxCollider, 1 MeshCollider | 11, including `GroundVehicle`, `GroundVehicleNetworkTransform`, `UnitCommand`, `UnitPart` x2, `Turret`, `Gun`, `MissileLauncher`, `TargetDetector`, `SetGlobalParticles` | 1 Rigidbody, 1 LODGroup; named parts `turret`, `elevation`, `axle1..3`, `tube1..4`, `scanner`, `muzzleFlash`, `launchParticles` |
| `nuclearBomb1_strategic.prefab` | 1 | 1 MeshRenderer | 1 CapsuleCollider | 5: `Missile`, `OpticalSeekerBomb`, `MissileNetworkTransform`, `ImpactDetector`, Mirage network behaviour | 1 Rigidbody; `Missile.fields`: `definition` -> NuclearBomb1_strategic asset, `info` -> info_nuclearBomb1_strategic asset, `mass: 400`, `blastYield: 250000000`, `pierceDamage: 500`, `impactFuse: 0` |
| `nuclearBomb1.prefab` (1.5kt) | 4 (bomb, parachute, canopy, lines) | - | - | Missile etc. | `mass: 400`, `blastYield: 1500000`, `pierceDamage: 500` |
| `bomb_125_HD.prefab` | 11 (bomb + 4 drag petals + transforms + bombCam) | 5 MeshRenderer | 1 CapsuleCollider | `Missile`, `MissileNetworkTransform`, `OpticalSeekerBomb` | `mass: 125`, `blastYield: 100`, `pierceDamage: 200`, `impactFuse: 1` |
| `nuclearBomb1_strategic_external.prefab` | 3 (`nuclearBomb1_strategic_external`, `pylon`, `bomb`) | 2 MeshRenderer | - | 1 `MountedMissile` | LODGroup; materials `Missiles1.mat`, `Weapons3.mat`; mount prefab, not the projectile |
| `gun_12.7mm_pod.prefab` | 5 | 1 MeshRenderer | - | `Gun` (via `MonoBehaviour` script) | base prefab for `Gunpod12.7mm`; WeaponMount asset is `MonoBehaviour/gun_12.7mm_pod.asset` with `jsonKey: Gunpod12.7mm` |

- **[asset]** `CAS1.prefab` material references include `CAS1_skin.mat`, `jet_mechanical.mat`, `aircraft_structure.mat`; `nuclearBomb1_strategic.prefab` uses `Weapons3.mat`; `bomb_125_HD.prefab` uses `Bombs1.mat`; `6x6_1_AA.prefab` uses `6x6_1.mat`.
- **[asset]** `CAS1.prefab` has 8 hardpoint sets: `Internal 35mm Autocannons` (`gun_ammo_35mm_720`), `Center Pylon` (`gun_30mm_rotary_pod`, `gun_57mm_pod`), `Inner Fuselage Pylons`, `Outer Fuselage Pylons`, `Inner Wing Pylons`, `Middle Wing Pylons`, `Outer Left Wing Pylon`, `Outer Right Wing Pylon` (each with a list of mount keys such as `bomb_500_single`, `AGM1_triple`, `AAM3_double`, `bomb_125_triple`, etc.).
- **[code]** Re-meshing/replacing a unit's visuals at runtime means walking the cloned prefab's `MeshFilter` components (143 on the A-19) and every renderer's `sharedMaterials`/`materials`, plus `SkinnedMeshRenderer` where present (the A-19 uses `MeshRenderer`/`MeshFilter`, not skinned meshes; none were found in its prefab). Colliders (`MeshCollider`/`BoxCollider`) and `AeroPart`/`UnitPart` colliders are separate from `MeshRenderer` and are not automatically rebuilt when a mesh is swapped.
- **[inferred]** For a full new aircraft/vehicle model, cloning the prefab with `Object.Instantiate` preserves all 279 GameObjects, scripts, hardpoints, colliders and audio. Replacing only selected `MeshFilter.sharedMesh`/`MeshRenderer.materials` per named part is safer than replacing the root mesh. Hardpoint transforms are referenced by `Hardpoint.transform` (Transform PPtrs) and named child objects (for example `spawnTransform`).

### 5.2 Mesh assets in `resources.assets`

- **[asset]** Unity `Mesh` assets are stored as normal serialized objects (class ID 43) in `resources.assets`; binary payload comes from `resources.assets.resS` (1.2 GB stream file) for some meshes. AssetRipper exported 3,553 mesh `.asset` files under `ExportedProject/Assets/Mesh/` and 105 `.glb` files under `PrimaryContent/Assets/Mesh/` (standalone meshes; prefab-referenced meshes are in the UnityProject YAML).
- **[asset]** Example `nuclearBomb1.asset` (`m_Name: nuclearBomb1`):
  - `m_SubMeshes`: one entry with `firstByte: 0`, `indexCount: 2922`, `topology: 0` (triangles), `baseVertex: 0`, `firstVertex: 0`, `vertexCount: 858`, `localAABB`.
  - `m_IndexFormat: 0` (16-bit indices); `m_IndexBuffer` is a hex string (2922 indices little-endian).
  - `m_VertexData.serializedVersion: 3`, `m_VertexCount: 858`, `m_DataSize: 41184` (= 48 bytes x 858).
  - `m_Channels`: channel 0 (position) offset 0, format 0 (float32), dimension 3; channel 1 (normal) offset 12, dim 3; channel 2 (tangent) offset 24, dim 4; channel 4 (UV0) offset 40, dim 2; other 10 channels unused; all in stream 0.
  - `_typelessdata` is the hex vertex buffer for that layout (interleaved pos/normal/tangent/uv).
- **[asset]** Example `CAS1_fuselage_colmesh.asset` is a collision mesh (6.9 KB); `CAS1` render meshes are separate named assets (`CAS1_Canopy_F.asset`, `CAS1_aileron_lower_L.asset`, ...). Prefab `MeshFilter.m_Mesh` PPtrs point to these by GUID; prefab materials point by GUID to `Assets/Material/*.mat`.
- **[code/assets]** `AssetsTools.NET` (used by Xenon's scanner) has the game's type tree through the embedded `classdata.tpk` and reads `resources.assets`; the mesh fields above are standard `Mesh` fields. Xenon now implements this read path in `src/Xenon.GameScanner/GameMeshExtractor.cs`: it uses the same `AssetsManager`/`GetBaseField` path to read `m_VertexData` and `m_IndexBuffer`, streams `m_StreamData`, and rebuilds vertices/indices for one representative exterior mesh per catalog entry. Read-only harnesses on 0.35.4 extracted `CAS1_fuselage_F` (5,458 vertices / 4,988 triangles), `bomb_125_HD` (652 triangles), `nuclearBomb1` (858 / 974), `6x6_1_AA` (2,009 triangles) and `Gunpod12.7mm` (326 triangles). AssetRipper's YAML and GLB exports are used only as cross-check material. **[in game: unverified]**
- **[code]** For custom meshes in a `.xen` package, the 3D Workshop exports the mesh as Wavefront OBJ (`assets/meshes/<entryId>.obj`) and Xenon now implements the runtime side in `src/Xenon.Loader/WorkshopRuntime.cs`: it parses the OBJ, builds a `UnityEngine.Mesh` (`SetVertices`, `SetTriangles`, normals, bounds) and assigns it to one representative `MeshFilter`/`SkinnedMeshRenderer` on the cloned new prefab, scaling to the original bounds. Material recolours use `_BaseColor`/`_Color`; part markers are generated cubes; only one renderer is replaced. This path builds but has **not been run in game**. No custom-mesh loading exists in the base game.

## 6. Maps and scenes

### 6.1 `MapLoader` and `MapDetails`

- **[code]** `MapLoader : ScriptableObject`: `MainMenu`, `MultiplayerMenu`, `MissionsMenu`, `Encyclopedia` scene paths, private `menuCameraPrefab`, `DefaultMap` (`MapDetails`), `Maps` (`MapDetails[]`), private `builtInMapCount`, runtime current-scene fields. `FIRST_MODDED_MAP_ID = 256`. `OnEnable()` sets `builtInMapCount = Maps.Length`; `AfterLoad` calls `ResetState()`.
- **[asset]** `Assets/Resources/MapLoader.asset`: `DefaultMap` = Heartland; `Maps` = `[Heartland, Ignus Archipelago, Inland]` by GUID.
- **[code]** `TryResolveKey(MapKey, out MapDetails)` matches `MapDetails.Matches(key)`: compares `JsonKey.Path` and every `AlternativeJsonKey` entry case-insensitively. Empty path returns `DefaultMap`.
- **[code]** `Load(MapKey/MapDetails, ...)` loads `RootScene` with `SceneManager.LoadSceneAsync(scenePath, LoadSceneMode.Single)` and `AdditiveScene` with `LoadSceneMode.Additive`; it finds a `MapSettings` component on one of the additive scene's root GameObjects, calls `LevelInfo.i.ApplyMapSettings(mapSettings)`, and sets `CurrentDetails`. Reuses loaded scene when paths match; returns `AlreadyLoaded` if `mapDetails == CurrentDetails`.
- **[code]** `GetMapId(MapKey)`: built-in maps (`i < builtInMapCount`) get their index; any other map gets `256 + (GetStableHashCode(JsonKey.Path) & ... ) % 65280`. `TryGetMapNameFromId` maps back. `GetMapId` is written to Steam lobby data as `map_id` (hex) for multiplayer.
- **[code]** `MapDetails : ScriptableObject`: `JsonKey` (`MapKey { KeyType Type; string Path; }`, `KeyType` byte enum `None=0`, `GameWorldPrefab=1`, `BuiltinScene=2`), `AlternativeJsonKey` (`string[]`), `WorkshopTag`, `TagColor` (`Color`), `RootScene`, `AdditiveScene`, `MapName`, `MapImage` (Sprite). `MapKey` is marked obsolete but is still the serialized key format. `Matches` does not compare `Type`.

**[asset]** `Assets/Resources/maps/*.asset`:

| File | `JsonKey.Type/Path` | `AlternativeJsonKey` | `RootScene` | `AdditiveScene` |
| --- | --- | --- | --- | --- |
| `Heartland.asset` | `1` / `Heartland` | `Terrain1` | `Assets/Scenes/GameWorld/GameWorld.unity` | `Assets/Terrain/Terrain1/Terrain1_additive.unity` |
| `IgnusArchipelago.asset` | `1` / `Ignus Archipelago` | `Terrain_naval`, `Ignus` | `Assets/Scenes/GameWorld/GameWorld.unity` | `Assets/Terrain/Terrain_naval/Terrain_naval_additive.unity` |
| `Inland1.asset` | `1` / `Inland` | `Terrain_inland1` | `Assets/Scenes/GameWorld/GameWorld.unity` | `Assets/Terrain/Terrain_inland/Terrain_inland_additive.unity` |

(`Encyclopedia.asset` in the same folder is a `MapDetails` with `Type=2`, path `Encyclopedia`, root `Assets/Scenes/Encyclopedia/Encyclopedia.unity`; it is a menu scene, not a playable map.)

### 6.2 `MapSettings`

- **[code]** `MapSettings : MonoBehaviour, IServerBuildStrip` fields: `MapDetails`, `MapSize` (`Vector2`), `GridSizeX`, `GridSizeY`, `OffsetX`, `OffsetY` (ints), `Latitude` (float), `RoadNetwork` (`RoadNetworkSO`), `SeaLanes` (`RoadNetworkSO`), `OceanBasecolor`, `OceanDepthmap`, `TerrainColorMap` (Texture2D), `MapImage` (Sprite), `ReflectionProbePoint` (Transform), `CameraPositionRotation` (`PositionRotation`), private `factionMusic` array (`Faction`, start/tactical/strategic AudioClip).
- **[code]** `LevelInfo.ApplyMapSettings(MapSettings)` sets `LoadedMapSettings`, `mapSize = mapSettings.MapSize.x`, rotates `worldAxis` by `-Latitude` around X, creates `roadNetwork` and `seaLanes` from the two SOs and regenerates them, sets water material textures `_macro_basecolor`/`_macro_depth` and `_size = (MapSize.x, MapSize.y)`, calls `DynamicMap.LoadMapImage(mapSettings)`, then `LoadFromMission` when not in the encyclopedia state. It does **not** read `MapSettings.MapDetails` for keys. `ApplyMapSettings` is called after the additive scene has loaded.
- **[asset]** Scene `MapSettings` values:

  | Scene | `MapSize` | `GridSizeX/Y` | `OffsetX/Y` | `Latitude` | Camera position |
  | --- | --- | --- | --- | --- | --- |
  | `Terrain1_additive.unity` | 81920 x 81920 | 16 x 16 | 80000 / 80000 | 45 | (10200, 530.8, 2546.728) |
  | `Terrain_naval_additive.unity` | 163840 x 81920 | 24 x 16 | 120000 / 80000 | 30 | (-493, 530.8, 3651), rotation y 0.979, w -0.203 |
  | `Terrain_inland_additive.unity` | 163840 x 163840 | 16 x 16 | 80000 / 80000 | 52 | (-27242.3, 838.37, -1328.31), rotation approx (0.0041, 0.9875, -0.0261, 0.1556) |

### 6.3 Scene structure

- **[asset]** `ExportedProject/ProjectSettings/EditorBuildSettings.asset` lists nine enabled scenes, in order: `MainMenuLoader`, `MainMenu`, `GameWorld`, `MultiplayerMenu`, `Encyclopedia`, `MissionsMenu`, `Terrain1_additive`, `Terrain_naval_additive`, `Terrain_inland_additive`.
- **[asset]** `Assets/Scenes/GameWorld/GameWorld.unity` (6,153 YAML documents): HUD/UI canvases, `LevelInfo`, `oceanPlane`, `oceanUnderlay`, `Waterline`, `Reflection Probe`, `sunLight`, airbase map labels/overlays. No terrain tiles and no `MapSettings`; it is the shared scene loaded by every map.
- **[asset]** `Terrain1_additive.unity` (17,497 documents): 3,482 GameObjects, 2,466 `MeshRenderer`+`MeshFilter` (terrain tiles, roads, buildings), 1,143 `MeshCollider`, 708 `BoxCollider`, 315 `LODGroup`; script counts include 1,274 `MapBuilding`, 129 `Building`, 129 `TerrainHeightMapBlocker`, 127 `MeshLightSettings`, 124 `BuildingLights`, 65 `Hangar`, 44 `WarheadStorage`, 19 `Rearmer`, 19 `TerrainColorPicker`, 8 `airbaseSettings` on `Airbase` components (the scene has 210 occurrences of `Airbase` in YAML). GameObject names include `terrain2_fields_x1y0`, `terrain2_roads171`, `airbase_desert1`, `airbase1`, `hangar_med (9)`, `hangar_med (2)`, `runwayStart`, `runway21_exit2`; 125 objects start with `terrain`, 83 with `hangar`, 25 with `runway`. `Hangar` components contain `availableAircraft` arrays.
- **[asset]** `Terrain_naval_additive.unity` (32,773 documents): 5,920 GameObjects, 5,038 MeshRenderers, 4,154 MeshColliders, 82 `Hangar`, 38 `MapBuildingSet`, 164 `Gun`; 74 terrain objects such as `terrain_naval_island2`, 110 hangar-named, 66 runway-named.
- **[asset]** `Terrain_inland_additive.unity` (17,455 documents): 3,765 GameObjects, 2,046 MeshRenderers, 762 MeshColliders, 503 LODGroups, 123 `Hangar`, 397 `MapBuilding`, 23 `Scenery`, water objects `waterblock_reservoir`, `waterFront`, `waterBlock_floodFront`.
- **[asset]** Terrain is not a Unity `Terrain` component in these scenes; it is a grid of named mesh tiles (`terrain2_fields_*`, `terrain_naval_island*`, etc.) with `MeshRenderer`/`MeshCollider`, plus road tiles (`terrain2_roads*`), buildings and map props. `RoadNetworkSO` assets (`Terrain1_RoadNetwork.asset`, `Terrain1_SeaLanes.asset`, etc.) hold graph data referenced by `MapSettings`; `TerrainHeightMapBlocker` and `TerrainColorPicker` scripts mark construction blockers and terrain color sampling.
- **[inferred]** A custom map that reuses a vanilla additive scene works by cloning `MapDetails` with a new `JsonKey`, applying `MapSettings` overrides at load (Xenon's current approach). A map with **new geometry** needs either a new additive scene loaded into the Unity runtime (AssetBundle + a custom scene loader; not present in stock `MapLoader`/`SceneManager` unless the scene is registered) plus a `MapSettings` component on a root object, or replacement of the mesh tiles and road/building objects inside the cloned additive scene. Stock `MapLoader.TryLoadScene` calls `SceneManager.LoadSceneAsync(scenePath)` by build path only; no stock path was found for loading arbitrary scene files from `mods/` or AssetBundles. This matches the public NOCustomMaps approach of loading custom scenes through its own plugin.

## 7. Field paths and real examples for the 3D workshop

All paths below are the canonical lower-camel paths emitted by `RealGameScanner` (for example `parameters.maxSpeed` means `AircraftParameters.maxSpeed`).

### Planes (`kind = aircraft`)

- Identity: `definition.jsonKey`; display names: `definition.unitName`, `definition.workshopTag`, `parameters.aircraftName`.
- Flight: `parameters.maxSpeed`, `parameters.aircraftGLimit`, `parameters.cornerSpeed`, `parameters.takeoffSpeed`, `parameters.landingSpeed`, `parameters.shortLandingSpeed`, `parameters.approachSpeed`, `parameters.takeoffDistance`, `parameters.turningRadius`, `parameters.groundTurningRadius`, `parameters.minimumRadarAlt`, `parameters.cruiseThrottle`, `parameters.rankRequired`, `parameters.verticalLanding`, `parameters.defaultFuelLevel`, `parameters.levelBias`, `parameters.hoverTiltFactor`, `parameters.lowFuelThreshold`, `parameters.pIDReferenceAirspeed`, `parameters.collectivePID.*`, `parameters.hoverPID.*`, `parameters.tiltPID.*`.
- Structure and value: `definition.mass` (cached from prefab), `definition.value`, `definition.armorTier`, `definition.damageTolerance`, `definition.impactTolerance`, `definition.captureCapacity`, `definition.manpower`, `definition.length`, `definition.width`, `definition.height`, `definition.aircraftInfo.emptyWeight/maxWeight/maxSpeed/stallSpeed/maneuverability`, `definition.restRotation.x/y/z`, `definition.spawnOffset.x/y/z`.
- Example: `CAS1` (A-19 Brawler): `parameters.maxSpeed=215`, `parameters.aircraftGLimit=7.5`, `parameters.cornerSpeed=200`, `parameters.takeoffSpeed=80`, `parameters.takeoffDistance=500`, `parameters.rankRequired=2`, `definition.mass=10620`, `definition.value=36`, `definition.armorTier=1`, `definition.length=18`, `definition.width=19`, `definition.height=3.5`.
- **[asset]** Not in the catalog (skipped pointer/array fields): `DefaultPlayerLoadout`, `StandardLoadouts[]` (`Loadout` list of mounts by `WeaponMount` reference, `FuelRatio`, `Name`), `liveries[]`, `airfoils[]`, `StatusDisplay`/`HUDExtras` prefabs.

### Cars (`kind = vehicle`)

- Identity: `definition.jsonKey`; display: `definition.unitName`, `definition.code`, `definition.description`.
- Stats: `definition.mass`, `definition.value`, `definition.armorTier`, `definition.damageTolerance`, `definition.impactTolerance`, `definition.captureCapacity`, `definition.captureStrength`, `definition.captureDefense`, `definition.manpower`, `definition.length`, `definition.width`, `definition.height`, `definition.vehicleType`, `definition.canSlingLoad`, `definition.visibleRange`, `definition.radarSize`, `definition.spawnOffset.*`, `definition.roleIdentity.*`, `definition.typeIdentity.*`.
- Example: `6x6_1_AA` (AFV6 AA): `definition.vehicleType=7` (IR_SAM), `definition.mass=20000`, `definition.armorTier=3`, `definition.captureCapacity=4`, `definition.value=1.8`, `definition.length=7.2`, `definition.width=3.1`, `definition.height=2.5`, `definition.manpower=3`, `definition.canSlingLoad=true`.
- **[asset]** Prefab has `GroundVehicle`, `Turret`, `Gun`, `MissileLauncher`, axles `axle1..3`, 6 MeshRenderers, one `LODGroup`; weapons and wheels are prefab components, not vehicle definition fields.

### Missiles (`kind = missile`) and nukes

- Missile definitions carry only `definition.*` fields (same shared UnitDefinition set). There is no yield/pierce/mass of explosive on `MissileDefinition`; those are on the cloned prefab's `Missile` component (`blastYield`, `pierceDamage`, `mass`, `definition`, `info`) **[asset]**.
- Nuclear marker: `weapon.nuclear=true` on the **weapon mount's `WeaponInfo`**; strategic adds `weapon.strategic=true`. `missile` definitions with nuclear warheads: `nuclearBomb1` (1.5kt), `nuclearBomb1_strategic` (250kt), `ballisticMissile1_tacNuke` (20kt).
- Example missile definitions: `nuclearBomb1_strategic`: `definition.unitName=GPO-N (250kt)`, `definition.mass=400`, `definition.value=28`, `definition.length=2.7`, `definition.width=0.5`, `definition.height=0.5`; `bomb_125_HD`: `definition.mass=125`, `definition.value=0.01`, `definition.length=1.75`, `definition.width=0.25`.
- Example nuclear weapon mounts: `nuclearBomb1_strategic_external` (GPO-N 250kt, `weapon.nuclear=true`, `weapon.strategic=true`, `weapon.bomb=true`, `weapon.blastDamage=500`, `weapon.pierceDamage=700`, `mount.ammo=1`, `mount.mass=400`); `BallisticMissile1_tacNuke_single` (Piledriver TBM 20kt, `weapon.missile=true`, `weapon.nuclear=true`, `weapon.strategic=false`, `weapon.blastDamage=200`, `weapon.pierceDamage=1500`, `mount.mass=2500`, `weapon.costPerRound=36.35`).
- For a nuke in the 3D workshop, editing `weapon.blastDamage`/`weapon.pierceDamage` alone changes tunnel/UI damage numbers, not the explosion yield; the projectile prefab's `Missile.blastYield` (kg TNT) and `Missile.pierceDamage` are the real values. A cloned bomb prefab that keeps the base `Missile.definition` keeps the base yield/identity; set both `Missile.definition` and `Missile.info` on the clone.

### Weapons (`kind = weapon`)

- Identity: `mount.jsonKey`; display: `mount.mountName`, `weapon.weaponName`, `weapon.shortName`, `mount.description`, `weapon.description`.
- Mount: `mount.ammo`, `mount.mass`, `mount.emptyMass`, `mount.drag`, `mount.emptyDrag`, `mount.rCS`, `mount.emptyRCS`, `mount.emptyCost`, `mount.turret`, `mount.missileBay`, `mount.radar`, `mount.tailHook`, `mount.slingloadHook`, `mount.countermeasure`, `mount.colorable`, `mount.cargo`, `mount.troops`, `mount.sortWeapons`, `mount.gearSafety`, `mount.groundSafety`, `mount.gunAmmo`.
- Weapon: `weapon.pK`, `weapon.fireInterval`, `weapon.muzzleVelocity`, `weapon.maxSpeed`, `weapon.dragCoef`, `weapon.gravMult`, `weapon.pierceDamage`, `weapon.blastDamage`, `weapon.armorTierEffectiveness`, `weapon.airburstHeight`, `weapon.visibilityWhenFired`, `weapon.costPerRound`, `weapon.massPerRound`, flags `weapon.missile/bomb/glideBomb/gun/nuclear/strategic/laserGuided/overHorizon/energy/jammer/troops/cargo/mountedUnit/rearmGround/rearmShip/sling/jato/boresight/useWeaponDoors/hideInDisplay`, `weapon.effectiveness.*`, `weapon.targetRequirements.*`.
- Example real weapon keys: gunpods `Gunpod12.7mm` (`weapon.gun=true`, `weapon.muzzleVelocity=850`, `weapon.pierceDamage=160`, `weapon.blastDamage=0`, `weapon.massPerRound=0.12`), `Gunpod_25mm_flex`; bombs/missiles `bomb_125_single`, `bomb_125_HD` projectile, `AGM1_triple`, `AAM3_double`, `bomb_500_single`; nuclear list in section 4.5.
- **[asset]** `Gunpod12.7mm` mount asset is `MonoBehaviour/gun_12.7mm_pod.asset`; its prefab is `GameObject/gun_12.7mm_pod.prefab` with `Gun` (and mount info) components. Gun `WeaponMount.Initialize` takes ammo from `Gun.GetFullAmmo()`; `Gun.LoadAmmunition` sets `info = weaponMount.info`.

### Maps (`kind = map`)

- Identity: `map.jsonKeyPath` (immutable for overrides); display: `map.mapName`, `map.workshopTag`; scenes: `map.rootScene`, `map.additiveScene`; UI color: `map.tagColor.r/g/b/a`.
- Settings: `settings.mapSize.x/y`, `settings.gridSizeX`, `settings.gridSizeY`, `settings.offsetX`, `settings.offsetY`, `settings.latitude`, `settings.cameraPositionRotation.position.x/y/z`, `settings.cameraPositionRotation.rotation.x/y/z/w`.
- Real values: Heartland `map.rootScene=Assets/Scenes/GameWorld/GameWorld.unity`, `map.additiveScene=Assets/Terrain/Terrain1/Terrain1_additive.unity`, `settings.mapSize.x/y=81920`, `settings.latitude=45`; Ignus Archipelago additive `Assets/Terrain/Terrain_naval/Terrain_naval_additive.unity`, mapSize 163840/81920, latitude 30; Inverno (`Inland`) additive `Assets/Terrain/Terrain_inland/Terrain_inland_additive.unity`, mapSize 163840/163840, latitude 52, `map.mapName=Inverno`.
- **[asset]** Map terrain is mesh tiles inside the additive scene, not a `Terrain` component. A cloned `MapDetails` reuses the base scene; changing `MapSettings` numbers (size, latitude, camera) works through `ApplyMapSettings`. Replacing terrain geometry needs scene/asset loading support that the stock game does not expose in `MapLoader`.

### Scanner caveats found during this study

- **[code + asset]** `RealGameScanner.BoolFieldNames` contains `"missile"`, `"radar"` and `"strategic"`, so `definition.typeIdentity.missile`, `.radar` and `.strategic` (which are `float` fields in `TypeIdentity`, not booleans) are flattened with `ReadBoolValue`. `ReadBoolValue` has no `Float` case and returns `false`. Evidence: `nuclearBomb1_strategic` has `typeIdentity.missile: 1` in `NuclearBomb1_strategic.asset`, but the catalog reports `definition.typeIdentity.missile = false`; all 320 scanned entries report `definition.typeIdentity.strategic = false`. These three floats cannot currently be edited through the catalog/workshop. The fix is to exclude names whose actual type is float or only apply the bool-name rule to byte/int values. (The real bool flags `weapon.nuclear`, `weapon.strategic`, `weapon.missile`, `weapon.gun`, etc. are true booleans and read correctly.)
- **[asset]** Scanner skips arrays and pointers: `DefaultPlayerLoadout`, `StandardLoadouts`, `liveries`, `airfoils`, `weaponMounts` arrays on prefabs, `MapSettings.RoadNetwork`/`SeaLanes` asset refs and scene object lists are not in `values`; maps get read-only airbases/roads/spawns via the separate `MapInfo` scan.
- **[asset]** `map.tagColor` in Heartland asset is `{r: 0.8, g: 0.6544, b: 0.52000004, a: 1}`; scanner rounds/reads floats normally.
- Catalog nested field names for `TargetRequirements` lower the first letter of the struct fields (`weapon.targetRequirements.lineOfSight`, etc.); the `TargetRequirements` struct is serialized inline in `WeaponInfo`.

## 8. Practical implications for Xenon

1. **Loader new-unit clones:** the existing approach (clone definition, `AircraftParameters`, prefab and rebind `Unit.definition`) matches the real data model. Add `WeaponMount.info` / prefab `Weapon.info` alignment and never call `Initialize()` on a vanilla `WeaponMount`.
2. **New weapons and nukes:** clone the full chain `MissileDefinition -> projectile prefab (Missile fields) -> WeaponInfo -> mount prefab -> WeaponMount`. `weapon.blastDamage` / `weapon.pierceDamage` are not the real bomb/nuke payload values; `Missile.blastYield` / `pierceDamage` are.
3. **Loadout integration:** append new mounts to `HardpointSet.weaponOptions`; saved missions resolve by `WeaponMount.jsonKey` through `hardpointSet.weaponOptions` and `Encyclopedia.WeaponLookup`. New missile definitions alone never appear in loadouts.
4. **3D workshop base models:** use `GameObject/<name>.prefab` structure and `Assets/Mesh/*.asset` data. Aircraft have many named sub-parts (143 MeshRenderers on the A-19), so part-aware editing (replace selected meshes/materials, keep colliders/hardpoints/scripts) is better than replacing one root mesh. Vehicle meshes use `MeshFilter`/`MeshRenderer`; bombs are single-root prefabs with a `Missile` component carrying the payload fields.
5. **Maps:** cloned `MapDetails` + `ApplyMapSettings` is valid for variant maps. New terrain/scene assets are not loadable through stock `MapLoader`; a custom scene loader (AssetBundle or scene registration) would be required and is outside the current `.xen` runtime loader. **[in game: unverified]**
6. **BepInEx:** the game detects Doorstop/BepInEx via environment variables, arguments and assembly names, but the only observed use is showing an engine-update notice on first 0.35 startup. No block was found statically. **[in game: unverified]**
7. **Multiplayer version check:** `SteamLobby.TryJoinLobby` compares `lobby.HostVersion` with `Application.version` and shows `"Incorrect version"`; hosted lobbies publish `"version" = Application.version` and the lobby search filters on it. Appending a signature to `Application.version` therefore reaches the lobby check. Direct-IP/Mirage authentication was not traced in detail. **[in game: unverified]**

## 9. Limits of this study

- Everything here is static: decompiled IL and AssetRipper exports. Nothing was launched in the game; no claim is made that any Xenon loader hook, cloned prefab, mesh replacement, custom map or signature change works at runtime.
- AssetRipper logged TypeTree read exceptions while loading the install and wrote a few unusual exports (only 105 `.glb` meshes in PrimaryContent; the full mesh set is in the UnityProject YAML). The YAML prefab/scene/ScriptableObject data quoted here is consistent with the decompiled field names.
- `MapSettings` serialization, `NetworkAuthenticatorNuclearOption` authentication details, Mirage spawn/sync behaviour for cloned prefabs and custom AssetRipper-only assets were not fully traced.
- `StandardLoadouts`, `DefaultPlayerLoadout` and `liveries` were identified by type and usage but their per-aircraft contents were not extracted.
- Sub-asset references (Sprite icons, audio clips, shaders inside materials) were not inventoried. Material shaders are URP/custom (`Unity.RenderPipelines.Universal.Runtime` appears in prefab scripts); exact shader property names for runtime recolouring were not mapped beyond `_Color` usage in `WeaponManager.UpdateColorables` and `LiveryData` fields.
- Downloaded tools, the decompiled assembly and extracted assets remain only in `.research/` and are not part of the Xenon repository.
