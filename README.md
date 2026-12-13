# Regiments Tactical Orders — NATO Vision, Maneuver & Combined-Arms Suite (`v2.5.2`)

A lightweight, zero-bloat Cold War tactical QoL, 3D NATO situational-awareness, combined-arms synchronization, and platoon maneuver-automation mod for **Regiments** (Steam & GOG) — featuring a native **`4×2` Tactical Orders HUD Deck**, live **in-game & native `Settings -> Controls` rebindable keybinds**, and strict Fog-of-War fairness.

![Combined NATO Tactical Map, Enemy Kill-Zones, Sight-Frontier & 4x2 Tactical Orders Deck](docs/images/01_combined_nato_map.jpg)

---

## Quick Installation (No Mod Manager or Extra Downloads Required!)

Pick whichever way you prefer—**BepInEx 5.4.23.6 (x64) is already bundled inside both downloads**, and your campaign/operational save files are never modified:

### Option A — 1-Click Windows Installer & Uninstaller *(Easiest)*
1. Download **`RegimentsTacticalOrders_v2.5.2_Setup.exe`** from the [**Releases page**](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
2. Run `RegimentsTacticalOrders_v2.5.2_Setup.exe`.
   - *Note:* Because this is a free open-source community tool without a paid Microsoft EV certificate, Windows SmartScreen may show *"Windows protected your PC"*. Click **More info -> Run anyway** *(or use **Option B**'s plain `.zip` below if you prefer never running `.exe` installers)*.
3. Setup automatically finds your **Steam** or **GOG** `Regiments` folder across all drives. Click **Install Mod**.
4. Launch **Regiments** normally! *(Run `Setup.exe` again anytime to **Update** or **Uninstall** in one click.)*

![1-Click Offline Windows Setup & Uninstaller](docs/images/06_setup_installer.png)

### Option B — Single Drop-In `.zip` *(No `.exe` / Manual / Steam Deck)*
1. Download **`RegimentsTacticalOrders_v2.5.2_AllInOne.zip`** from the [**Releases page**](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
2. Open your `Regiments` installation folder (where `Regiments.exe` sits):
   - **Steam:** Right-click *Regiments* in your Library -> **Manage -> Browse local files**.
   - **GOG Galaxy:** Right-click *Regiments* -> **Manage installation -> Show folder**.
3. Extract **all files** from `RegimentsTacticalOrders_v2.5.2_AllInOne.zip` directly into that `Regiments` folder (so `winhttp.dll` and `BepInEx\` sit right next to `Regiments.exe`).
4. Launch **Regiments**!
   - **Steam Deck / Linux (Proton) users:** Add this one line under *Regiments -> Properties -> General -> Launch Options*:
     ```text
     WINEDLLOVERRIDES="winhttp=n,b" %command%
     ```

### Already Using BepInEx?
Download **`RegimentsTacticalOrders_v2.5.2_PluginOnly.zip`** and extract `BepInEx/plugins/RegimentsTacticalOrders.dll` into your `Regiments` directory.

---

## Screenshots

| Multi-Platoon Bounding Overwatch (`H`) & Recon Sight-Frontier | Time-on-Target (TOT) Assault Sync (`L`) & Crisis Alert Pills |
|---|---|
| ![Bounding Overwatch & Sight-Frontier](docs/images/02_bounding_overwatch_combat.jpg) | ![TOT Assault Sync & Crisis Alerts](docs/images/03_tot_sync_and_crisis.jpg) |

| Artillery `Fire & Displace: ON` (`Y`) & Dedicated `4×2` Deck | Counter-Battery Acoustic Radar (`? ARTY ORIGIN ±450m CEP`) |
|---|---|
| ![Artillery Fire & Displace](docs/images/04_arty_fire_displace.jpg) | ![Counter-Battery CEP Radar](docs/images/05_counter_battery_cep.jpg) |

| Single-Enemy 3D Terrain-Masked Threat Rings | Enhanced LOS Tool (`C`) with Platoon Vision & Weapon Ranges |
|---|---|
| ![Single-Enemy 3D Threat Rings](docs/images/07_enemy_threat_rings.jpg) | ![LOS Tool Range Rings](docs/images/08_los_tool_range_rings.jpg) |

| Bottom-Right Live Visuals & Overlay Settings (`F8` / `⚙`) | Live Rebindable Keybinds (In-Game + Native `Settings -> Controls`) |
|---|---|
| ![Bottom-Right Mod Settings Panel](docs/images/09_live_options_panel.jpg) | ![Live Modifiable Keybinds Tab](docs/images/10_live_keybinds_panel.jpg) |

---

## Complete Features & Rebindable Controls (`v2.5.2`)

Every tactical action has **both** a dedicated 1-click button in the **`4×2` Tactical Orders Deck** (stacked cleanly above the bottom-right Command Panel, tested across `1360×768`, `1920×1080`, `2560×1440`, and `3440×1440`) **and** a conflict-free default hotkey that can be rebound anytime in **Esc -> Settings -> Controls** or the in-game **`Keybinds (Modifiable)`** tab:

| Action | Default Key & HUD Button | What It Does |
|---|---|---|
| **Cycle NATO Vision & Threat Map** | **`U`** *(Top Row #2)* | Cycles `Off -> Friendly Blind Spots -> Spotted Enemy Kill-Zones -> Combined NATO Map`; **hold `U`** while Off for momentary peek |
| **Mod Settings, Features & Keybinds** | **`F8`** / **`Shift+U`** *(Top Row #1 `⚙`)* | Opens the bottom-right 3-tab panel (`Visuals & Overlay`, `Tactical Features`, `Keybinds (Modifiable)`) |
| **Spot & Pull Back** | **`G`** *(Bottom Row #1)* | Advances until an enemy is spotted, then automatically **reverses** (frontal armor forward) outside enemy range + safety buffer |
| **Masked Move (Dead-Ground Route)** | **`J`** *(Bottom Row #2)* | Plots a `3–5` waypoint dead-ground & forest-masked route around spotted enemy kill-zones (`<=1.85x` detour cap; `Alt+Click` = Attack-Move) |
| **Shoot & Scoot / Arty Fire & Displace** | **`Y`** *(Bottom Row #3)* | Combat units: fires a `1.5s` opening volley then silently reverses; pure Artillery: toggles automatic `250–320m` post-salvo counter-battery displacement |
| **Bounding Overwatch (`2+` Units)** | **`H`** / **`Alt+Y`** *(Bottom Row #4)* | Splits `2+` combat platoons into Overwatch & Bounding elements that leapfrog crest-to-crest along verified 3D LOS firing rails (freezes swaps while suppressed/engaged) |
| **Hull-Down Firing Crest Snap** | Hold **`Alt` + Click** *(while aiming `Y` or `G`)* | Marks and snaps destination onto the exact first hill crest / LOS keyhole along your path with `+m` / `-m` range-advantage readout |
| **Resupply & Return Rotation** | **`K`** *(Top Row #3)* | Saves your frontline post, safely disengages to the nearest active on-map `RefitZone` (zero off-map retreat risk, tracks moving Supply Trucks), and pops a 1-click **Return Pill** when refitted |
| **Time-on-Target (TOT) Assault Sync** | **`L`** *(Top Row #4, or `Alt` near strike ring)* | Synchronizes `Attack-Move` / `Shoot & Scoot` / `Masked Move` departure to arrive at **Smoke bloom** (`T_impact + 4s`) or outside the **HE Blast Safe Line** (`T_salvoEnd + 2s`) |
| **Tactical Slow-Mo & Speed Step** | **`[`** / **`]`** / **`\`** *(or HUD `<` `>`)* | Unlocks `0.50x` & `0.75x` tactical slow-motion (`\` toggles `0.50x <-> 1.00x` in one key) + optional off-screen Ambush Auto-Slow |
| **Off-Screen Crisis Alert Pills** | **` ` `** *(Tilde)* / *Click Upper-Left Pill* | Up to 3 clickable NATO pills for off-screen ATGM/flank hits, unit loss, panic, `<15%` ammo, and refit completion (`Left-Click` jumps camera; `Right-Click` dismisses / confirms Return) |
| **Single-Enemy 3D Threat Inspector** | **Click Enemy** / **`Alt + Hover` Enemy** | Renders an identified enemy's 3D terrain-masked Gun (red), ATGM max/min (magenta), and AA (amber) envelopes + live range-delta matchup badge |
| **Counter-Battery & ATGM Cones** | *Automatic (Passive Recon)* | Displays jittered Probable Artillery Origin CEP ellipses (+ minimap rings) for unspotted on-map artillery salvos and fixed-`1,600m` bearing wedges for incoming unspotted ATGMs |
| **LOS Tool Unit Range Rings** | Hold **`C`** *(with platoon selected)* | Carries your selected platoon's actual Vision & Weapon Range circles onto your cursor (at treetop altitude for helicopters) |

---

## Highlights & Tactical Fair-Play Design

1. **True-Vector NATO Tactical Vision & Threat Map (`U`):**
   - Renders bicubic-smoothed 3D vector contours, NATO inward hachure ticks, world-tiled diagonal stealth cover hatching, camera spotlighting, and context-aware Helicopter treetop AA envelopes in **`0.42 MB` VRAM** (`0%` background CPU while paused).
   - `TacticalThreatGridView` also runs headlessly on demand so **Masked Move (`J`)** and **Resupply & Return (`K`)** route around enemy kill-zones even when the visual overlay is turned `Off`.
2. **Strict Fog-of-War Fairness (Zero Map-Hack Cheats):**
   - Single-enemy weapon rings require full combat identification (`cachedIsIdentified`).
   - Counter-battery ellipses ignore off-map `ServiceAI` strikes and re-sample independent non-collinear disk offsets per salvo so ray-extrapolation can never pinpoint hidden batteries, while incoming ATGM bearing wedges use a strictly fixed `1,600m` length (zero range leak).
   - Bounding Overwatch falls back automatically to a topographic ridge & treeline solver in unspotted fog-of-war.

---

## Uninstallation

- **If you used `Setup.exe` (Option A):** Run `RegimentsTacticalOrders_v2.5.2_Setup.exe` and click **Uninstall Mod**. It removes the mod cleanly (and removes BepInEx automatically if no other plugins are installed).
- **Manual removal (Option B):** Delete `Regiments\BepInEx\plugins\RegimentsTacticalOrders.dll` (and to remove BepInEx entirely, delete `Regiments\BepInEx\`, `winhttp.dll`, `doorstop_config.ini`, and `.doorstop_version`).

---

## Building from Source

Requires `.NET SDK 8.0+` (targeting `net472`) and a local installation of *Regiments* with BepInEx 5 in `Regiments\BepInEx\core\`:

```powershell
# Build mod + installer + run offline unit tests (override GameDir if installed in a custom path)
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false -p:GameDir="D:\SteamLibrary\steamapps\common\Regiments"
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe

# Build full release packages (Setup.exe, AllInOne.zip, PluginOnly.zip, SHA256SUMS.txt) + smoke test
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

---

## License & Credits

- **Mod & Standalone Installer Source Code:** [MIT License](LICENSE) (`Copyright (c) 2026 AdamCrusader`).
- **Bundled Loader (`AllInOne.zip` & `Setup.exe`):** Bundles unmodified [BepInEx 5.4.23.6](https://github.com/BepInEx/BepInEx) (LGPL-2.1), UnityDoorstop (CC0/MIT), HarmonyX, MonoMod, and Mono.Cecil (MIT). See [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt) for full notices and upstream source links.
- Unofficial fan project; not affiliated with Bird's Eye Games or MicroProse Software.
