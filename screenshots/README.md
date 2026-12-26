# Xenon showcase screenshots

10 screenshots of Xenon in use: 7 in the desktop apps, 3 in a modded Nuclear Option session. All images are real window captures (`computer_get_window_state`), not renders or mock-ups. Dates: 2026-12-26.

## What the in-game screens show

Screenshots 08-10 come from the owner's live Nuclear Option 0.35.4 game, patched with XenonPatcher (BepInEx 5.4.23.6, 20:33 payload) and launched with one mod in `mods/`: `thatssickbro.xen` (id `com.xenon.example.a19-tuned`, 1 override and 3 new missile definitions based on the GPO-N (250kt)). In the game log (`BepInEx/LogOutput.log`, 67 lines, no warnings or errors):

- `Enabled mods: 1 | disabled: 0 | failed: 0`
- `Multiplayer signature: xenon-1-46bac5750d77 (overrides: 1, new entries: 3)`
- `Registered new missile 'gpo-boost-x' (GPO-N (250kt) Mk II)`, `'nuclearBomb1_strategic_2'` and `'nuclearBomb1_strategic_WS'`
- workshop mesh `nuclearBomb1` (2922 vertices, 974 triangles) applied with 1 material recolour and 6 part markers on the cloned prefab and generated projectiles
- `Encyclopedia ready: 1 overrides applied, 3 new entries registered, 15 loadout mounts generated for new missiles, 6 workshop scenes applied (meshes 6, parts 36)`

**Not shown in these screens (not yet verified in game):** firing or damage, an explosion, the 3D mesh in flight, new aircraft/vehicle/weapon/map clones, the `ordnance.blastYield` field from the newest loader (the installed 20:33 payload ignores it, so the 50 Mt value in `thatssickbro.xen` was not applied), and clean unpatch. See [docs/VERIFICATION.md](../docs/VERIFICATION.md).

## In-app screens (1-7)

| # | File | What it shows |
| --- | --- | --- |
| 01 | [01-editor-showcase-mod.png](01-editor-showcase-mod.png) | **Xenon Editor.** Real 0.35.4 scan (320 entries, read-only). `Xenon Showcase 1.0.0` is open (6 entries, `Mod is valid.`): new SAH-70 Vigilant selected, 85 fields / 12 changed, with its key/name and value table. |
| 02 | [02-workshop-plane.png](02-workshop-plane.png) | **3D Workshop - plane.** SAH-70 Vigilant (new, based on `CAS1`). Real game mesh `CAS1_fuselage_F` (5,458 vertices / 4,988 triangles), part markers, hardpoints and stat presets. |
| 03 | [03-workshop-missile.png](03-workshop-missile.png) | **3D Workshop - missile.** PAB-125HDX (new, based on `bomb_125_HD`, mass 135). Real game mesh `bomb_125_HD_body` (630 vertices / 652 triangles), parts and stats. |
| 04 | [04-workshop-nuke.png](04-workshop-nuke.png) | **3D Workshop - nuke.** GPO-N (250kt) Workshop (new, based on `nuclearBomb1_strategic`). Real game mesh `nuclearBomb1` (858 vertices / 974 triangles). The **Real prefab warhead** group shows `ordnance.blastYield` set to `20000000` (20 kt in kg TNT) and material colours. This is an editor value; applying it in game needs the current loader payload and is not verified yet. |
| 05 | [05-workshop-car.png](05-workshop-car.png) | **3D Workshop - car / ground vehicle.** AFV6 AA Workshop (new, based on `6x6_1_AA`). Real game mesh `6x6_1_chassis` (2,936 vertices / 2,009 triangles), scene parts (hull, wheels, turret), hardpoints (turret, roof) and preset/stats panel. |
| 06 | [06-workshop-map.png](06-workshop-map.png) | **3D Workshop - map.** Heartland Workshop (new, based on `Heartland`). Labelled 3D preview of the map: 32x32 grid (1,089 vertices / 2,048 triangles) with airbase and marker labels; map identity/scene fields and environment settings on the right. The footer states this is a procedural preview, not the game's terrain. |
| 07 | [07-patcher.png](07-patcher.png) | **XenonPatcher.** Real install detected: `Nuclear Option 0.35.4 (Unity 6000.3.28f1, build 11f64f2adfb3) - Supported version.`, **1. Patch game** tab showing `PATCHED` and `XenonPatcher 1.0.0 with BepInEx 5.4.23.6 is installed for game 0.35.4.`, with **Clean unpatch**. Captured from a fresh background Patcher instance while the owner's patched install existed. |

Screens 01-06 were captured from fresh background `XenonEditor.exe` instances with a working copy of `examples/xenon-showcase.xen` (so the owner's open editor draft was not touched). PAB-125HDX (03) is an entry already in the example file. The nuke, car and map copies (GPO-N (250kt) Workshop, AFV6 AA Workshop, Heartland Workshop) were created with **Open copy as new entry** inside the Workshop; those extra entries exist only in the screenshot session's copy, not in the example file.

## In-game screens (8-10)

| # | File | What it shows |
| --- | --- | --- |
| 08 | [08-in-game-xenon-menu-added-content.png](08-in-game-xenon-menu-added-content.png) | **F8 Xenon menu, Added content tab, over a hangar.** Shows `[CHANGE] A-19 Brawler (6 values)` and three `[NEW]` missiles from `thatssickbro.xen`, with the workshop summary (`3D workshop: mesh 'nuclearBomb1' (game-mesh), 7 part(s), 0 hardpoint(s), 13 colour(s)`). This is the mod menu drawing inside the live game. |
| 09 | [09-in-game-cockpit-modded-weapon.png](09-in-game-cockpit-modded-weapon.png) | **Cockpit on the runway with the F8 Added content tab open.** The weapon HUD shows a modded `GPO-N (250kt)` loadout option; the overlay documents the added content. |
| 10 | [10-in-game-loadout-generated-mounts.png](10-in-game-loadout-generated-mounts.png) | **Hangar weapon selector.** The loadout dropdown lists repeated generated `GPO-N (250kt)` / `GPO-N (250kt) x2` mounts created by the loader from the new missile definitions, with the F8 Added content tab on top. Shows both the feature and a known cosmetic issue: generated mounts repeat names. |

## Source-vs-installed note

The app screenshots show the Release builds that were running when they were captured. After the capture, `XenonEditor.exe` in `src/Xenon.Editor/bin/Release/net8.0` was rebuilt with the final UI text, and `src/Xenon.Patcher/Payload` was refreshed at 21:18. `XenonPatcher.exe` in its bin folder is still the earlier build because the owner's running `XenonPatcher.exe` held those files; its source compiled cleanly to a temporary output folder. The game screens used the installed 20:33 loader payload, which is older than the current payload folder. Close `XenonPatcher.exe`, run `dotnet build XENON.sln -c Release -v q -nologo`, and re-patch to install the newest loader.
