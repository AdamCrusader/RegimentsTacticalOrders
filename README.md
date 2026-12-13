# Regiments Tactical Orders (v3.0.0)

A tactical QoL and map-overlay mod for **Regiments** (Steam and GOG, including *Winds of Change*). It adds a toggleable 3D vision and kill-zone overlay (with dynamic night, fog, and flare illumination contours), AirLand Battle platoon orders (Helicopter Air-Assault NOE Insertion, 300m Convoy Spacing & Road Scatter, AA No-Escape Ambush, Backlight Flare Aim-Snap, Bounding Overwatch, Masked Move, Shoot & Scoot, Resupply & Return, TOT Sync), counter-battery recon markers, and slower game speeds, all accessible from a 4x2 button deck above the command panel or rebindable hotkeys.

![Combined NATO Tactical Map, Enemy Kill-Zones, Sight-Frontier and 4x2 Tactical Orders Deck](docs/images/01_combined_nato_map.jpg)

## Installation

BepInEx 5.4.23.6 (x64) is already bundled inside `Setup.exe` and `AllInOne.zip`, so you don't need a mod manager or any separate loader. Campaign and operation saves are not modified.

### First-time install (Steam, GOG, and Steam Deck)
- **Option A (1-Click Windows Installer):** Download **`RegimentsTacticalOrders_v3.0.0_Setup.exe`** from the [Releases page](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest) and run it. It auto-detects your Steam or GOG *Regiments* folder and supports 1-click updates and uninstall.
- **Option B (All-in-One `.zip` — Manual & Steam Deck):**
  1. Download **`RegimentsTacticalOrders_v3.0.0_AllInOne.zip`** from the [Releases page](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
  2. Open your `Regiments` install folder (where `Regiments.exe` is):
     - **Steam:** Right-click *Regiments* -> **Manage -> Browse local files**.
     - **GOG Galaxy:** Right-click *Regiments* -> **Manage installation -> Show folder**.
  3. Extract everything from the zip into that folder so `winhttp.dll` and `BepInEx/` sit next to `Regiments.exe`.
  4. Launch **Regiments** normally.
     - **Steam Deck / Linux (Proton):** add this to *Properties -> General -> Launch Options*:
       ```text
       WINEDLLOVERRIDES="winhttp=n,b" %command%
       ```

### Already using BepInEx? (or updating)
Download **`RegimentsTacticalOrders_v3.0.0_PluginOnly.zip`** and extract `BepInEx/plugins/RegimentsTacticalOrders.dll` into your `Regiments` folder.

---

## Screenshots

| Bounding Overwatch (`H`) & Sight-Frontier | Time-on-Target Sync (`L`) & Crisis Alert |
|---|---|
| ![Bounding Overwatch and Sight-Frontier](docs/images/02_bounding_overwatch_combat.jpg) | ![TOT Sync and Crisis Alert](docs/images/03_tot_sync_and_crisis.jpg) |

| Artillery Fire & Displace (`Y`) | Counter-Battery CEP Estimate |
|---|---|
| ![Artillery Fire and Displace](docs/images/04_arty_fire_displace.jpg) | ![Counter-Battery CEP](docs/images/05_counter_battery_cep.jpg) |

| Single-Enemy 3D Threat Rings | LOS Tool (`C`) with Unit Ranges |
|---|---|
| ![Enemy 3D Threat Rings](docs/images/07_enemy_threat_rings.jpg) | ![LOS Tool Range Rings](docs/images/08_los_tool_range_rings.jpg) |

| In-Game Settings (`F8`) | Rebindable Keybinds |
|---|---|
| ![In-Game Settings Panel](docs/images/09_live_options_panel.jpg) | ![In-Game Keybinds Tab](docs/images/10_live_keybinds_panel.jpg) |

---

## Controls & Features

Core orders have dedicated buttons in the 4x2 deck above the bottom-right command panel, plus conflict-free default hotkeys. All 15 mod keybinds can be changed either in **Esc -> Settings -> Controls** or in the in-game **Keybinds** tab (`F8`).

| Feature | Default Key / Button | What it does |
|---|---|---|
| **Vision & Threat Overlay** | `U` *(Top row #2)* | Tap to cycle `Off -> Friendly Blind Spots -> Spotted Enemy Kill-Zones -> Combined` (live-updated for night, fog, and active flares). Hold `U` while off to peek briefly. |
| **Mod Settings & Keybinds** | `F8` or `Shift+U` *(Top row #1)* | Opens the bottom-right panel for overlay style (`Subtle`, `Bold NATO`, `Lines+Ticks`, `Soft Wash`), sliders, v3.0 AirLand Battle toggles, and all 15 rebindable keybinds. |
| **Spot & Pull Back** | `G` *(Bottom row #1)* | Moves forward until an enemy is spotted, then automatically reverses (front armor toward the threat) out of enemy range. |
| **Masked Move** | `J` *(Bottom row #2)* | Plots a 3-5 waypoint route through dead ground and forest around spotted enemy kill-zones (`Alt+Click` uses Attack-Move). |
| **Shoot & Scoot / Arty / AA Ambush** | `Y` *(Bottom row #3)* | Combat platoons: fires a short opening volley, then reverses on Hold Fire. Artillery: toggles 250-320m post-salvo displacement. Pure dedicated AA: toggles `AA AMBUSH 78%` no-escape WEZ discipline (configurable `60%–92%` in `F8`, 900m ground self-defense). |
| **Bounding Overwatch** | `H` or `Alt+Y` *(Bottom row #4)* | For 2+ combat platoons: splits them into Overwatch and Bounding elements that leapfrog along parallel rails with 3D LOS checks. Pauses swaps while suppressed or in contact. |
| **Air-Assault NOE Insertion** | `N` *(or Right-Click Unload)* | For loaded transport helicopters: plots an AA-masked treetop NOE route to a clear defilade LZ, handles >=45% suppression surprise-AA hot-aborts, orders dismounted infantry onto the objective, and evacuates along a masked NOE egress route. |
| **Convoy 300m & Road Scatter** | `;` *(2+ ground platoons)* | Paces multi-platoon road marches at 300m intervals along leader breadcrumbs and immediately scatters +/-135m off-road into `AttackMove` facing the threat bearing when hit by actual fire or damage. |
| **Backlight Flare Aim-Snap** | `M` *(or `Alt` placing Illum)* | Offsets Illumination Tactical Aid placement ~200m behind spotted enemies to silhouette them while keeping friendly non-thermal units outside the flare pool. |
| **Hull-Down Crest Snap** | Hold `Alt` + Click *(with `G` or `Y`)* | Snaps the move destination to the first firing crest / LOS keyhole along the path and shows the range delta. |
| **Resupply & Return** | `K` *(Top row #3)* | Saves the platoon's current position, rotates it to the nearest active on-map `RefitZone` (tracking moving supply trucks, never retreating off-map), and pops a Return button once refitted. |
| **Time-on-Target (TOT) Sync** | `L` *(Top row #4)* | Holds an assault move (`Attack-Move`, `Shoot & Scoot`, or `Masked Move`) so units arrive as your smoke blooms (`+4s`) or right after a friendly HE salvo finishes outside the blast radius (`+2s`). |
| **Slow-Mo & Speed Steps** | `[` / `]` / `\` | Adds `0.50x` and `0.75x` game speeds (`\` toggles `0.50x` and `1.00x`), plus an optional auto-slow on off-screen ambushes. |
| **Crisis Alert Pills** | `` ` `` *(or click pill)* | Up to 3 clickable alerts in the upper-left for off-screen ATGM/flank hits, unit loss, panic, low ammo, or finished refits. Left-click jumps the camera; right-click dismisses. |
| **Enemy 3D Threat Rings** | Click or `Alt+Hover` enemy | Shows an identified enemy's terrain-masked Gun (red), ATGM (magenta), and AA (amber) ranges plus a matchup readout. |
| **Counter-Battery & ATGM Cones** | Automatic | Draws a jittered probable origin ellipse (and minimap ring) for unspotted on-map artillery salvos, and a fixed 1600m bearing wedge for incoming unspotted ATGMs. |
| **LOS Tool Ranges** | Hold `C` *(with unit selected)* | Displays the selected platoon's actual vision and weapon range rings at the cursor (using treetop height for helicopters). |

---

## Fog-of-War & Performance Notes

- **No map-hack data:** Enemy kill-zones, Air-Assault AA avoidance, Backlight Flare Aim-Snap, AA Ambush WEZ triggers, Convoy threat-scatter bearings, and single-enemy threat rings only evaluate units your side has spotted. Counter-battery ellipses ignore off-map Tactical Aid strikes and re-jitter each salvo so you can't triangulate hidden batteries, and ATGM bearing wedges always use a fixed 1600m length so they never leak distance.
- **Low overhead:** The overlay runs on background threads (0% work while paused) and uses ~0.42 MB of VRAM. Masked Move, Air-Assault NOE, and Resupply & Return query the threat grid on demand even if you leave the visual overlay off.
- **Tested resolutions:** Verified at `1360x768`, `1920x1080`, `2560x1440`, and `3440x1440` ultrawide.

---

## Uninstalling

Delete `Regiments\BepInEx\plugins\RegimentsTacticalOrders.dll`. If you aren't using any other BepInEx mods and want to remove BepInEx completely, also delete `Regiments\BepInEx\`, `winhttp.dll`, `doorstop_config.ini`, and `.doorstop_version`.

---

## Building from Source

Requires .NET SDK 8.0+ (targeting `net472`) and a local copy of *Regiments* with BepInEx 5 in `Regiments\BepInEx\core\`:

```powershell
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false -p:GameDir="D:\SteamLibrary\steamapps\common\Regiments"
```

---

## License

- **Mod Source Code:** [MIT License](LICENSE) (`Copyright (c) 2026 AdamCrusader`).
- **Bundled Loader (`AllInOne.zip`):** Unmodified [BepInEx 5.4.23.6](https://github.com/BepInEx/BepInEx) (LGPL-2.1), UnityDoorstop, HarmonyX, MonoMod, and Mono.Cecil. See [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt).
- Fan-made mod; not affiliated with Bird's Eye Games or MicroProse.
