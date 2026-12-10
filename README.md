# Regiments Tactical Orders & NATO Vision Overlay (`v2.2.0`)

A lightweight, performance-engineered tactical QoL, situational-awareness, and order-automation mod for **Regiments** (BepInEx 5 x64).

---

## Features

### 1. True-Vector NATO Tactical Vision & Threat Map (`U` Key + Top Mod Button)
Cycles through four tactical terrain layers using the game's authentic 3D elevation, forest/urban cover thickness, hedgerow penalties, night-vision ratings, and active smoke screens:
- **Tap `U`:** Cycles `Off -> Friendly Blind Spots -> Spotted Enemy Kill-Zones -> Combined NATO Tactical Map`.
- **Hold `U` (while Off):** Momentarily **Peeks** your preferred tactical map and auto-hides the instant you release `U`.
- **Infinite Close-Up Crispness (Zero Pixelation):** Contour lines are rendered as **true 3D vector curves** (bicubic-subdivided Marching-Triangles + zoom-adaptive hairline thinning), and diagonal hatching uses a world-tiled `256x256` repeating texture (`~58,000 x 58,000` effective map resolution in just `0.4 MB` VRAM).
- **Cold War NATO Cartography Details:**
  - **Camera-Focus Tactical Spotlight:** Smoothly fades out distant 3–4 km horizon contours beyond your active view radius (`1,850m` default, adjustable slider) so far-off flanks never clutter the horizon.
  - **NATO Inward Tick Marks ("Hachures"):** Subtle inward-pointing ticks along contours let your eye read inside vs. outside immediately—even with interior fill set to `0% (Lines+Ticks)`.
  - **Solid vs. Dashed Threat Coding:** Solid vector lines mark hard boundaries (**Red Kill-Zones** & **Blue Sight Frontier**); fine dashed lines mark soft/potential boundaries (**Amber Unverified Stealth Cover** & **Orange Enemy Sightline**).
  - **Context-Aware Helicopter AA Envelopes:** Selecting any friendly **Helicopter** automatically switches Red Kill-Zones to map **Spotted Enemy Anti-Air / SAM Kill-Zones at treetop altitude** (`[HELO AA @ TREETOP]`).
  - **Optional Order-Assist Auto-Dim:** Keep the overlay whisper-faint (`25%`) during combat viewing and automatically brighten to `100%` whenever plotting an order (`G`, `Y`, `Attack-Move`, `C`, or `Shift`).

### 2. Live In-Game Overlay & UX Settings Panel (`Shift + U` / `F8` / Right-Click Overlay Button / `⚙ Options` on Banner)
Customize every visual, UX, and performance attribute live in battle with instant GPU feedback:
- **1-Click Quick Styles:** `Subtle` (default for continuous play), `Bold NATO`, `Lines+Ticks` (0% interior fill), and `Soft Wash`.
- **Live Sliders:** `Line Thickness`, `Line Opacity`, `Color Brightness` (anti-glare), `Hatch & Fill Opacity`, `Blind-Spot Shade`, `Hatch Line Spacing`, and `Spotlight Radius`.
- **UX & Cartography Toggles:** `Camera Spotlight`, `Auto-Dim Until Plotting Order`, `NATO Inward Tick Marks`, `Dashed Soft / Solid Hard Lines`, `Auto-Thin Lines on Close Zoom`, `Helo Selection -> AA Threats`, `Firing Crest Helper`, `Silent Scoot + Order HUD`, `Selected Platoons Only`, and individual layer filters.

### 3. Hull-Down Firing Crest ("Keyhole") Assistant (`Alt` + Click to Snap)
While aiming **Shoot & Scoot (`Y`)** or **Spot & Pull Back (`G`)** toward spotted enemies:
- Automatically finds and marks the **exact first hull-down hill crest / LOS point** along your movement path where your platoon gains line-of-sight and range.
- Displays whether you **outrange** the threat at that crest (`✓ OUTRANGES T-72 (+240m)`) or enter their return-fire envelope (`⚠ IN RANGE (-180m)`).
- **Hold `Alt` while clicking** to snap your platoon's destination directly onto that exact military crest.

### 4. Spot & Pull Back (`G` Key + Middle Mod Button) & Shoot & Scoot (`Y` Key + Bottom Mod Button)
- **Spot & Pull Back (`G`):** Advances until an enemy is spotted, then automatically **reverses** (keeping frontal armor toward the threat) outside enemy direct-fire range + safety buffer (`180m` default).
- **Shoot & Scoot (`Y`):** Switches to Fire at Will, advances until engageable, waits `1.5s` after the first shot so the platoon completes its opening volley, then **temporarily switches to Hold Fire ("Silent Scoot")** while reversing so weapon-noise stealth recovers immediately to break enemy contact—restoring your fire mode on arrival.
- **Live Selected-Unit Order HUD:** Selected platoons executing `G` or `Y` display a subtle status pill (`⊕ AIMING VOLLEY`, `⚡ VOLLEY (1.1s)`, `◀ SCOOTING • SILENT`) and a 3D dashed reverse-fallback vector preview.

### 5. LOS Tool (`C` Key) Carries Selected Unit Ranges
Holding `C` while one or more platoons are selected carries the unit's actual labeled **Vision** and **Weapon Range** circles directly onto your cursor alongside the radial terrain LOS fan (at treetop altitude when a helicopter is selected).

---

## Performance & Low-Spec PC Support

- **Tiny `0.42 MB` VRAM Footprint:** Eliminating multi-megapixel bitmap baking keeps VRAM usage under half a megabyte across all presets.
- **Hardware-Adaptive Quality Presets (`Auto`, `Low`, `Medium`, `High`, `Ultra`):** Scales LOS raycast grid density (`128x128` on Low up to `208x208` on Ultra) and `BelowNormal`-priority background worker threads automatically.
- **Zero Updates When Paused or Stationary:** Background LOS scanning sleeps (`0%` CPU) while paused or stationary, while all visual sliders still preview live at 120+ FPS.

---

## Installation

1. **Install BepInEx 5 (x64):**
   - Download `BepInEx_win_x64_5.4.23.x.zip` from the [official BepInEx releases page](https://github.com/BepInEx/BepInEx/releases) and extract into your `Regiments` game directory (`C:\Program Files (x86)\Steam\steamapps\common\Regiments\`).
2. **Install Regiments Tactical Orders:**
   - Extract `RegimentsTacticalOrders_v2.2.0.zip` into your `Regiments` game directory so `RegimentsTacticalOrders.dll` sits inside `Regiments\BepInEx\plugins\RegimentsTacticalOrders.dll`.
3. Launch **Regiments** through Steam.

---

## Uninstallation

Delete `Regiments\BepInEx\plugins\RegimentsTacticalOrders.dll` (and optionally `Regiments\BepInEx\config\com.regiments.tacticalorders.cfg`). Your save files are never modified by this mod.
