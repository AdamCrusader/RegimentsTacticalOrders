# Regiments Tactical Orders & NATO Vision Overlay (`v2.2.1`)

A lightweight, zero-bloat tactical QoL, 3D situational-awareness, and platoon order-automation mod for **Regiments** (Steam & GOG).

![NATO Tactical Vision & Stealth Cover Contours over Mühlhausen](docs/images/01_combined_nato_map.jpg)

---

## Quick Installation (No Mod Manager or Extra Downloads Required!)

Pick whichever way you prefer—**BepInEx 5.4.23.6 (x64) is already bundled inside both downloads**, and your campaign/operational save files are never modified:

### Option A — 1-Click Windows Installer & Uninstaller *(Easiest)*
1. Download **`RegimentsTacticalOrders_v2.2.1_Setup.exe`** from the [**Releases page**](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
2. Run `RegimentsTacticalOrders_v2.2.1_Setup.exe`.
   - *Note:* Because this is a free open-source community tool without a paid Microsoft EV certificate, Windows SmartScreen may show *"Windows protected your PC"*. Click **More info -> Run anyway** *(or use **Option B**'s plain `.zip` below if you prefer never running `.exe` installers)*.
3. Setup automatically finds your **Steam** or **GOG** `Regiments` folder across all drives. Click **Install Mod**.
4. Launch **Regiments** normally! *(Run `Setup.exe` again anytime to **Update** or **Uninstall** in one click.)*

![1-Click Offline Windows Setup & Uninstaller](docs/images/06_setup_installer.png)

### Option B — Single Drop-In `.zip` *(No `.exe` / Manual / Steam Deck)*
1. Download **`RegimentsTacticalOrders_v2.2.1_AllInOne.zip`** from the [**Releases page**](https://github.com/AdamCrusader/RegimentsTacticalOrders/releases/latest).
2. Open your `Regiments` installation folder (where `Regiments.exe` sits):
   - **Steam:** Right-click *Regiments* in your Library -> **Manage -> Browse local files**.
   - **GOG Galaxy:** Right-click *Regiments* -> **Manage installation -> Show folder**.
3. Extract **all files** from `RegimentsTacticalOrders_v2.2.1_AllInOne.zip` directly into that `Regiments` folder (so `winhttp.dll` and `BepInEx\` sit right next to `Regiments.exe`).
4. Launch **Regiments**!
   - **Steam Deck / Linux (Proton) users:** Add this one line under *Regiments -> Properties -> General -> Launch Options*:
     ```text
     WINEDLLOVERRIDES="winhttp=n,b" %command%
     ```

### Already Using BepInEx?
Download **`RegimentsTacticalOrders_v2.2.1_PluginOnly.zip`** and extract `BepInEx/plugins/RegimentsTacticalOrders.dll` into your `Regiments` directory.

---

## Screenshots

| Bold NATO Contours & HUD Buttons | Subtle `Lines+Ticks` (0% Fill) Combat Style |
|---|---|
| ![Combined Closeup & HUD Buttons](docs/images/02_combined_closeup.jpg) | ![Lines and Ticks Combat Mode](docs/images/04_friendly_blindspots.jpg) |

| Spotted Enemy Kill-Zones (`Soft Wash` Style) | Live In-Game Overlay & UX Settings (`Shift+U` / `F8`) |
|---|---|
| ![Enemy Kill-Zones](docs/images/03_enemy_killzones.jpg) | ![In-Game Settings Panel](docs/images/05_live_options_panel.jpg) |

---

## Features & Controls

| Action | Default Input | What It Does |
|---|---|---|
| **Cycle NATO Vision & Threat Map** | Tap **`U`** *(or Top Mod HUD Button)* | Cycles `Off -> Friendly Blind Spots -> Spotted Enemy Kill-Zones -> Combined NATO Map` |
| **Momentary Map Peek** | Hold **`U`** *(while Off)* | Peeks your preferred tactical map while held and auto-hides the instant you release `U` |
| **Live Overlay & UX Options** | **`Shift + U`** / **`F8`** / *Right-Click Overlay Button* | Opens live 1-click styles (`Subtle`, `Bold NATO`, `Lines+Ticks`, `Soft Wash`), sliders, and toggles |
| **Spot & Pull Back** | **`G`** *(or Middle Mod HUD Button)* | Advances until an enemy is spotted, then automatically **reverses** (frontal armor forward) outside enemy range + safety buffer |
| **Shoot & Scoot ("Silent Scoot")** | **`Y`** *(or Bottom Mod HUD Button)* | Advances to engage, completes a `1.5s` opening platoon volley, then switches to *Hold Fire* while reversing to break contact |
| **Hull-Down Firing Crest Snap** | Hold **`Alt` + Click** *(while aiming `Y` or `G`)* | Marks and snaps destination onto the exact first hill crest / LOS keyhole along your path (with `+m` / `-m` range-advantage readout) |
| **LOS Tool Unit Range Rings** | Hold **`C`** *(with platoon selected)* | Carries your selected platoon's actual Vision & Weapon Range circles onto your cursor (at treetop altitude for helicopters) |

### 1. True-Vector NATO Tactical Vision & Threat Map (`U`)
Evaluates the game's real 3D terrain elevation, forest/urban cover thickness, hedgerow LOS penalties, night-vision ratings, and active smoke screens:
- **Zero Close-Up Pixelation:** Contours are rendered as **true 3D vector curves** (bicubic-subdivided Marching-Triangles + zoom-adaptive hairline thinning), and diagonal hatching uses a world-tiled `256x256` repeating texture (`~58,000 x 58,000` effective map resolution in just **`0.42 MB` VRAM**).
- **Cold War Cartography Details:**
  - **Camera-Focus Tactical Spotlight:** Fades distant horizon contours smoothly beyond your active view radius (`1,850m` default) to eliminate horizon clutter.
  - **NATO Inward Tick Marks ("Hachures"):** Crisp inward ticks let your eye read inside vs. outside immediately—even at `0%` interior fill (`Lines+Ticks`).
  - **Solid vs. Dashed Coding:** Solid lines mark hard boundaries (**Blue Sight Frontier** & **Red Direct-Fire Kill-Zones**); dashed lines mark soft boundaries (**Amber Unverified Stealth Cover** & **Orange Enemy Sightlines**).
  - **Context-Aware Helicopter AA Envelopes:** Selecting any friendly **Helicopter** automatically switches Red Kill-Zones to map **Spotted Enemy AA / SAM envelopes at treetop altitude**.
  - **Optional Order-Assist Auto-Dim:** Keeps contours whisper-faint (`25%`) during combat viewing and brightens to `100%` automatically while plotting an order.

### 2. Performance & Low-Spec PC Friendly
- **`0.42 MB` VRAM Footprint** across all quality presets.
- **Hardware-Adaptive Presets (`Auto`, `Low`, `Medium`, `High`, `Ultra`):** Scales background raycast grid (`128x128` to `208x208`) on `BelowNormal`-priority worker threads.
- **`0%` Background CPU When Paused or Stationary:** Background scanning sleeps automatically when paused or idle while visual sliders still update live at 120+ FPS.

---

## Uninstallation

- **If you used `Setup.exe` (Option A):** Run `RegimentsTacticalOrders_v2.2.1_Setup.exe` and click **Uninstall Mod**. It removes the mod cleanly (and removes BepInEx automatically if no other plugins are installed).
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
