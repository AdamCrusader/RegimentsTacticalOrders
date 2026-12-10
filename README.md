# Regiments Tactical Orders & NATO Vision Overlay (`v2.5.1`)

A lightweight, zero-bloat tactical QoL, 3D Cold War situational-awareness, combined-arms synchronization, and platoon maneuver-automation mod for **Regiments** (Steam & GOG).

![Combined NATO Vision & Threat Map, Crisis Alert Pills & Tactical Orders HUD](docs/images/01_combined_nato_map.jpg)

---

## Quick Installation (No Mod Manager or Extra Downloads Required!)

Pick whichever way you prefer—**BepInEx 5.4.23.6 (x64) is already bundled inside both downloads**, and your campaign/operational save files are never modified:

### Option A — 1-Click Windows Installer & Uninstaller *(Easiest)*
1. Download **`RegimentsTacticalOrders_v2.5.1_Setup.exe`** from the [**Releases page**](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
2. Run `RegimentsTacticalOrders_v2.5.1_Setup.exe`.
   - *Note:* Because this is a free open-source community tool without a paid Microsoft EV certificate, Windows SmartScreen may show *"Windows protected your PC"*. Click **More info -> Run anyway** *(or use **Option B**'s plain `.zip` below if you prefer never running `.exe` installers)*.
3. Setup automatically finds your **Steam** or **GOG** `Regiments` folder across all drives. Click **Install Mod**.
4. Launch **Regiments** normally! *(Run `Setup.exe` again anytime to **Update** or **Uninstall** in one click.)*

![1-Click Offline Windows Setup & Uninstaller](docs/images/06_setup_installer.png)

### Option B — Single Drop-In `.zip` *(No `.exe` / Manual / Steam Deck)*
1. Download **`RegimentsTacticalOrders_v2.5.1_AllInOne.zip`** from the [**Releases page**](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
2. Open your `Regiments` installation folder (where `Regiments.exe` sits):
   - **Steam:** Right-click *Regiments* in your Library -> **Manage -> Browse local files**.
   - **GOG Galaxy:** Right-click *Regiments* -> **Manage installation -> Show folder**.
3. Extract **all files** from `RegimentsTacticalOrders_v2.5.1_AllInOne.zip` directly into that `Regiments` folder (so `winhttp.dll` and `BepInEx\` sit right next to `Regiments.exe`).
4. Launch **Regiments**!
   - **Steam Deck / Linux (Proton) users:** Add this one line under *Regiments -> Properties -> General -> Launch Options*:
     ```text
     WINEDLLOVERRIDES="winhttp=n,b" %command%
     ```

### Already Using BepInEx?
Download **`RegimentsTacticalOrders_v2.5.1_PluginOnly.zip`** and extract `BepInEx/plugins/RegimentsTacticalOrders.dll` into your `Regiments` directory.

---

## Screenshots

| Single-Enemy 3D Threat Rings & Bounding Overwatch | Subtle `Lines+Ticks` (0% Fill) Combat Style |
|---|---|
| ![3D Enemy Threat Rings & Bounding Overwatch](docs/images/02_combined_closeup.jpg) | ![Lines and Ticks Combat Mode](docs/images/04_friendly_blindspots.jpg) |

| Enemy Kill-Zones (`Soft Wash`), Counter-Battery CEP & `0.50x` Slow-Mo | Live `v2.5.1` Overlay & UX Settings (`Shift+U` / `F8`) |
|---|---|
| ![Enemy Kill-Zones & Counter-Battery Recon](docs/images/03_enemy_killzones.jpg) | ![In-Game Settings Panel](docs/images/05_live_options_panel.jpg) |

---

## Complete Features & Conflict-Free Controls (`v2.5.1`)

Every hotkey is carefully chosen so it never conflicts with vanilla *Regiments* controls (`WASD`, `Q/E/Z/X/R/F/V/B/N/M`, `C`, `Tab`, `Space`, `1-0`, `F1-F4`):

| Action | Default Input | What It Does |
|---|---|---|
| **Cycle NATO Vision & Threat Map** | Tap **`U`** *(or Top Mod HUD Button)* | Cycles `Off -> Friendly Blind Spots -> Spotted Enemy Kill-Zones -> Combined NATO Map` |
| **Momentary Map Peek** | Hold **`U`** *(while Off)* | Peeks your preferred tactical map while held and auto-hides the instant you release `U` |
| **Live Overlay & UX Options** | **`Shift + U`** / **`F8`** / *Right-Click Overlay Button* | Opens live 1-click styles (`Subtle`, `Bold NATO`, `Lines+Ticks`, `Soft Wash`), sliders, and feature toggles |
| **Spot & Pull Back** | **`G`** *(or Left-Click Middle Mod Button)* | Advances until an enemy is spotted, then automatically **reverses** (frontal armor forward) outside enemy range + safety buffer |
| **Masked Move (Dead-Ground Route)** | **`J`** *(or Right-Click Middle Mod Button)* | Plots a `3–5` waypoint dead-ground / forest-masked route around spotted enemy kill-zones & sightlines (`<=1.85x` detour cap; `Alt+Click` = Attack-Move) |
| **Shoot & Scoot ("Silent Scoot")** | **`Y`** *(or Left-Click Bottom Mod Button)* | Combat units: fires a `1.5s` opening volley, then switches to *Hold Fire* while reversing to break contact |
| **Artillery Fire & Displace** | **`Y`** *(when pure Artillery selected)* | Toggles automatic `250–320m` counter-battery scoot after each completed salvo (defaults ON for SPGs/MLRS, OFF for towed guns; preserves `RefitZone` coverage) |
| **Multi-Platoon Bounding Overwatch** | **`Alt + Y`** *(or Right-Click Bottom Mod Button, `2+` units)* | Splits `2+` combat platoons into Overwatch & Bounding elements that leapfrog crest-to-crest along offset firing rails (freezes swaps while suppressed/engaged) |
| **Hull-Down Firing Crest Snap** | Hold **`Alt` + Click** *(while aiming `Y` or `G`)* | Marks and snaps destination onto the exact first hill crest / LOS keyhole along your path (with `+m` / `-m` range-advantage readout) |
| **Time-on-Target (TOT) Assault Sync** | Press **`L`** *(or Hold `Alt` with Attack-Move near strike ring)* | Synchronizes `Attack-Move` / `Shoot & Scoot` / `Masked Move` departure to arrive at **Smoke bloom** (`T_impact + 4s`) or outside the **HE Blast Safe Line** (`T_salvoEnd + 2s`) |
| **Resupply & Return Rotation** | **`K`** *(or Right-Click Retreat Button)* | Saves your frontline post, safely disengages to the nearest active on-map `RefitZone` (zero off-map retreat risk, tracks moving Supply Trucks), and pops a 1-click **Return Pill** when refitted |
| **Tactical Slow-Mo & Speed Step** | **`[`** / **`]`** / **`\`** *(or HUD `-` / `+` buttons)* | Unlocks `0.50x` & `0.75x` tactical slow-motion (`\` toggles `0.50x <-> 1.00x` in one key) + optional off-screen Ambush Auto-Slow |
| **Off-Screen Crisis Alert Pills** | **` ` `** *(Tilde)* / *Click Upper-Left Pill* | Up to 3 clickable NATO pills for off-screen ATGM/flank hits, unit loss, panic, `<15%` ammo, and refit completion (`Left-Click` jumps camera; `Right-Click` dismisses / confirms Refit Return) |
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

- **If you used `Setup.exe` (Option A):** Run `RegimentsTacticalOrders_v2.5.1_Setup.exe` and click **Uninstall Mod**. It removes the mod cleanly (and removes BepInEx automatically if no other plugins are installed).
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
