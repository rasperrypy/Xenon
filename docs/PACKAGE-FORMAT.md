# The `.xen` package format

A `.xen` file is a ZIP archive with readable JSON and optional assets. A disabled mod is the same file renamed to `.xen.disabled`. Schema version is `1`.

```
my-mod.xen
├── manifest.json
├── content/
│   ├── aircraft.cas1.json
│   ├── weapon.pab125x.json
│   └── map.xenon-valley.json
├── menu/
│   └── xenon-menu.json
└── assets/
    └── clones/
        ├── aircraft.sah70-vigilant.json
        ├── weapon.pab125x.json
        └── map.xenon-valley.json
```

- Paths inside the archive use `/` and are checked against directory traversal.
- The writer validates first, sorts entries, writes a fixed timestamp (2026-01-01 00:00:00 UTC) and replaces the target through a temp file. The same content produces the same archive bytes.
- The reader reads the ZIP in memory without extracting it and loads asset bytes only when asked.
- File names are not trusted for content: every JSON document carries its own IDs and `schemaVersion`.

## `manifest.json`

```json
{
  "schemaVersion": 1,
  "id": "com.xenon.example.a19-tuned",
  "name": "A-19 Brawler - Tuned",
  "version": "1.0.0",
  "author": "Xenon Examples",
  "gameVersion": "0.35.4",
  "unityVersion": "6000.3.28f1",
  "description": "Example override.",
  "dependencies": [
    { "id": "com.example.core-pack", "version": ">=1.0.0,<2.0.0" }
  ]
}
```

| Field | Rule |
| --- | --- |
| `schemaVersion` | Must be `1`. |
| `id` | 3-64 characters: lowercase letters, digits, dots, dashes or underscores. Unique among enabled mods. |
| `name`, `author` | Required non-empty text. |
| `version` | `major.minor.patch` (two or three numeric parts). |
| `gameVersion` | Game version the mod was made for, for example `0.35.4`. A different game series (`0.36` vs `0.35`) is an error; a patch difference is a warning. |
| `unityVersion` | Optional, for example `6000.3.28f1`. |
| `description` | Optional. |
| `dependencies` | Optional list of `{ "id": "...", "version": "<range>" }`. Supported ranges: `*`, `=x.y.z`, `>=`, `>`, `<=`, `<`, `^x.y.z`, `~x.y.z`, and comma-separated clauses. |

## `content/<kind>.<slug>.json`

One JSON file per entry. Example override from `examples/a19-tuned.xen`:

```json
{
  "schemaVersion": 1,
  "id": "aircraft.cas1",
  "kind": "aircraft",
  "name": "A-19 Brawler",
  "key": "CAS1",
  "basedOn": "CAS1",
  "mode": "override",
  "values": {
    "definition.mass": 10400,
    "definition.value": 40,
    "parameters.aircraftGLimit": 8.5,
    "parameters.cornerSpeed": 215,
    "parameters.maxSpeed": 235
  },
  "changes": {
    "definition.mass": { "from": 10620, "to": 10400 },
    "parameters.maxSpeed": { "from": 215, "to": 235 }
  },
  "integration": { "autoHangars": true, "autoHardpoints": true, "hardpoints": [] },
  "assets": [],
  "source": {
    "gameVersion": "0.35.4",
    "unityVersion": "6000.3.28f1",
    "gameClass": "aircraft",
    "packageVersion": "1.0.0"
  }
}
```

| Field | Meaning |
| --- | --- |
| `id` | Entry ID, must start with `<kind>.` and use lowercase letters, digits, dots, dashes or underscores. |
| `kind` | `aircraft`, `missile`, `vehicle`, `weapon`, `map` or `menu`. |
| `name` | Display name. New entries also write this name into the game's name fields. |
| `key` | The game's `jsonKey` for the entry. |
| `basedOn` | The vanilla `jsonKey` this entry is based on. For `new` entries it is the clone source. |
| `mode` | `override` or `new`. |
| `values` | Dotted field path to scalar value. Overrides store only changed fields. New entries store the full value set. The loader uses `values` as the authority. |
| `changes` | Optional diff from vanilla (`from` / `to`) for readers. A stale `changes` entry only raises a warning. |
| `integration` | `autoHangars`: add a new aircraft to every hangar that offers its base. `autoHardpoints`: add a new weapon to every hardpoint option list that offers its base mount. `hardpoints`: explicit `{ "aircraft": "<jsonKey>", "indices": [0, 1] }` targets; the aircraft may be vanilla or a new entry in an enabled mod. |
| `assets` | Optional asset references (`path`, `role`, `sha256`, `description`). |
| `source` | Where the entry came from: game version, Unity version, game class, package version. |

### Kinds, identity fields and allowed value prefixes

| Kind | Identity field | Value prefixes | Normal game menu |
| --- | --- | --- | --- |
| `aircraft` | `definition.jsonKey` | `definition.`, `parameters.` | aircraft picker / hangars |
| `missile` | `definition.jsonKey` | `definition.` | unit picker |
| `vehicle` | `definition.jsonKey` | `definition.` | unit picker |
| `weapon` | `mount.jsonKey` | `mount.`, `weapon.` | hardpoints / loadout selector |
| `map` | `map.jsonKeyPath` | `map.`, `settings.` | map picker |
| `menu` | - | `menu.` | Xenon menu |

### Rules for overrides

- `key` must equal `basedOn`.
- Only changed fields are stored; all other fields stay vanilla.
- The identity field cannot be changed. Clone the entry as new instead.
- An override that changes no values is a warning, not an error.

### Rules for new entries

- `key` must differ from `basedOn` and use 2-64 characters: letters, digits, dot, dash or underscore (no spaces).
- `values` must contain the full value set, including the identity field equal to `key`.
- The loader clones the vanilla object named by `basedOn`, applies `values`, gives it its own prefab/definition where relevant, then registers it in the game's encyclopedia, lookups and index list.
- Aircraft clones also clone the aircraft's `AircraftParameters` and set its own prefab, rebinding `Unit.definition` references to the clone.
- Weapon clones also clone the `WeaponInfo` and the weapon prefab, rebinding `Weapon.info` / `Gun.info` on the cloned prefab to the cloned info. For bomb, missile and nuke mounts, the loader also clones the projectile prefab from `WeaponInfo.weaponPrefab`, rebinds its `Missile.definition` and `Missile.info`, and links it to a matching new missile definition from the same mod when one has the same `basedOn`. `WeaponInfo.weaponPrefab` then points at the cloned projectile prefab.
- New missile definitions are registered in the encyclopedia, `Lookup` and `IndexLookup` as before. In addition, the loader finds vanilla weapon mounts whose projectile's `Missile.definition` uses the same base missile (`basedOn`) and generates up to 8 complete loadout mount clones (a `WeaponMount`, `WeaponInfo`, mount prefab and projectile prefab wired to the new definition). They are appended to `weaponMounts`, `WeaponLookup`, `IndexLookup` and matching hardpoint options.
- Real warhead yield and penetration are the prefab's `Missile.blastYield` and `Missile.pierceDamage`. A cloned projectile keeps the base prefab's real values; `weapon.blastDamage`/`weapon.pierceDamage` are display data and are not copied into `blastYield`. To change real ordnance damage, a new entry's 3D Workshop scene can store optional `ordnance.blastYield` (kg TNT) and `ordnance.pierceDamage`; the current loader writes them to cloned prefabs that have those fields (including the cloned missile-definition prefab and its generated projectile prefabs). This needs the current loader payload and was not run in game yet.
- Gun-type clones use the cloned `WeaponInfo`. When `mount.ammo` differs from the base mount, the loader tries to mirror it into the cloned prefab's `Gun.magazineCapacity` and `Gun.magazines` fields.
- Map clones reuse the base map's scene and terrain paths (or the `map.*` values in the entry), create a new `MapDetails` key and apply `settings.*` when the map loads. If a workshop map asset is present, its latitude and map size are used only as fallbacks when entry values do not set them; scene paths from it are applied only when they are safe `Assets/...` paths without `..`.
- Clone descriptors are written under `assets/clones/<entryId>.json` with `strategy: "runtime-clone"`, `sourceKey`, `newKey` and the source model name/type/path id for reference and future asset baking. The loader clones by `basedOn` from the live encyclopedia, not from an AssetBundle.
- A new entry's `values` may include assets from the game's own prefabs only. The 3D Workshop adds mesh, material and scene assets (see `assets/` below) that the loader applies to new cloned entries. Custom textures, prefab files, terrain or scene files are still not imported by the loader; the `assets/` folder is ready for them.
- Observed in game on 2026-12-26 (installed 20:33 payload, `thatssickbro.xen`): loader startup, registration of three new GPO-N-based missile definitions, generation of 15 loadout mounts, and 3D Workshop mesh/material/part application on those cloned missile prefabs. **Still unverified in game:** new aircraft/vehicle/weapon/map clones, new weapon projectile-prefab cloning, `ordnance.blastYield`/`ordnance.pierceDamage` (the installed payload predates them), firing and damage, map hooks, `Clean unpatch` on the real folder, and the current source payload.

### Values

- Scalar only: text, number, `true` or `false`. Nested objects and arrays are rejected.
- Field paths are the same keys the scanner shows, for example `definition.mass`, `parameters.maxSpeed`, `mount.mountName`, `weapon.blastDamage`, `map.mapName`, `settings.latitude`.
- Field names are canonical lower camel case (`definition.workshopTag`, `definition.aircraftInfo.maxSpeed`).

## `menu/xenon-menu.json`

Every entry must have exactly one menu item, and its category must match the entry kind.

```json
{
  "schemaVersion": 1,
  "title": "Xenon Showcase",
  "items": [
    {
      "entryId": "aircraft.sah70-vigilant",
      "label": "SAH-70 Vigilant",
      "category": "aircraft",
      "gameMenu": "aircraft-picker",
      "order": 100,
      "description": "New aircraft based on CAS1"
    }
  ]
}
```

- Categories: `aircraft`, `missiles`, `vehicles`, `weapons`, `maps`, `menus`, `other`.
- `gameMenu` values: `aircraft-picker`, `unit-picker`, `hardpoints`, `map-picker`, `xenon`.
- `XenMenuBuilder.Auto(package)` creates the document; `XenMenuBuilder.Sync(package)` keeps custom labels and order, adds missing items and drops items for removed entries. `XenModDraft.Save` syncs it automatically.

## `assets/`

- Referenced asset paths must start with `assets/` and stay inside the archive.
- If `sha256` is set, the validator checks the bytes.
- Clone descriptors: `assets/clones/<entryId>.json` with `strategy: "runtime-clone"`.
- 3D Workshop assets (written by `Xenon.Workshop.CleanWorkshopExporter` for NEW workshop entries):
  - `assets/workshop/<entryId>.json` (`role: workshopScene`): schemaVersion 1 with `entryId`, `kind`, `contentType`, `name`, `meshName`, `meshSource`, `meshDescription`, `materialColors` (slot to `#RRGGBB` or `#RRGGBBAA`), `parts` (`id`, `label`, `partType`, `x`, `y`, `z`, `rotationX/Y/Z`, `scaleX/Y/Z`, `materialSlot`, `visible`, `options`), `hardpoints` (`name`, `x`, `y`, `z`, `weaponKey`, `index`, `aircraftKey`) optional `map` (`mapSizeX`, `mapSizeY`, `latitude`, `rootScene`, `terrainScene`) and optional `ordnance` (`blastYield`, `pierceDamage`; written only when greater than 0; real `Missile.blastYield` kg TNT / `Missile.pierceDamage` for cloned projectile prefabs, 0 keeps the base prefab value).
  - `assets/meshes/<entryId>.obj` (`role: workshopMesh`): the editable mesh as Wavefront OBJ text.
  - `assets/materials/<entryId>.json` (`role: workshopMaterials`): schemaVersion 1 with `entryId` and `colors`.
- Re-exporting a new entry replaces its own workshop assets and drops a stale mesh file. Other assets, including the clone recipe, are kept. Overrides get no workshop assets: saving an override removes any stale workshop assets on it, because the loader applies scene assets only to new entries.
- `meshSource` labels the origin: `game-mesh` (read from the installed game), `obj-import` (imported by the user), `workshop-asset` (loaded from a package), or `builtin-preview` / `procedural-map-preview` (generated preview, never applied to game models).
- The loader applies workshop assets only to **new** entries: one representative renderer mesh is replaced, cloned materials are recoloured, visible parts become child marker objects, optional `ordnance.blastYield`/`pierceDamage` are applied to cloned projectile/Missile components, and workshop map paths/latitude/size act as fallbacks for map entries that do not set `map.rootScene`/`map.additiveScene`/`settings.*` themselves. Override entries are not exported with workshop assets (stale ones are removed); their mesh and parts remain preview-only in the editor. Only one renderer is re-meshed, part markers are generated cubes, and textures are not part of the format.
- Scene map fields in the workshop JSON are synced from entry values on export; entry values remain the authority for the loader. Scene hardpoint markers are metadata except that `integration.hardpoints` on weapon entries is rebuilt from them by the editor; the loader still reads `integration.hardpoints`.
- The loader does not load custom AssetBundles, textures, prefab files, terrain or scene files yet.

## Validation

`XenValidator.Validate(package, actualGameVersion)` returns errors and warnings with stable codes. `IsValid` is true only when there are no errors. Main rule groups:

- `manifest.*`: schema, id, name, author, version, game version compatibility, dependencies.
- `entry.*`: schema, kind, id format and uniqueness, mode, keys (override same key, new key different and unique), identity field presence and match, immutable identity on overrides.
- `value.*`: path format, allowed prefix for the kind, scalar type.
- `asset.*`: path safety, duplicates, missing files, SHA-256 mismatch.
- `integration.*`: hardpoint target has an aircraft key and at least one non-negative index.
- `menu.*`: schema, missing/duplicate items, unknown categories, category mismatch, entry not found, negative order.
- Warnings: empty override, older game series, patch difference, stale `changes`, empty menu title.

Validate a file from the command line:

```bash
XenonEditor.exe --headless validate my-mod.xen --game "C:/Program Files (x86)/Steam/steamapps/common/Nuclear Option"
```

Output lines look like `ERROR [code] path: message`, then `VALID` or `INVALID`.

## Mods folder and load order

- Enabled mods: `<game>/mods/*.xen`. Disabled: `<game>/mods/*.xen.disabled`.
- `ModStore` lists and validates both, and renames files to enable/disable.
- `XenModResolver` validates each enabled mod, checks the game series, drops duplicate mod IDs, orders mods deterministically, resolves dependencies, rejects two new entries with the same kind and key, and builds the plan.
- The multiplayer signature is `xenon-1-<12 hex>` over the sorted `(id, version, sha256)` of every enabled mod. With no enabled mods it is `xenon-1-vanilla` and the game version string is left unchanged.
- Two overrides of the same value are allowed; mods load in a stable order and the later one wins. New keys colliding with vanilla or another mod are errors.

## Reliability rules in the loader

- One bad file does not stop the game: validation failures are logged, listed in the Xenon menu under Diagnostics, and skipped.
- Each entry is applied in isolation; an exception is caught per entry, logged, shown in the menu and does not stop other entries.
- Map entries are applied when `MapLoader` initializes; unit and weapon entries when `Encyclopedia.AfterLoad` runs.
