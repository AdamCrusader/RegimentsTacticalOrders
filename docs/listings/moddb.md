<!--
HOW TO PUBLISH ON MODDB (LIVE TODAY, ZERO APPROVAL WAIT FOR GAME HUB):
1. Go to https://www.moddb.com/games/regiments/mods and click "Add Mod".
2. Title: Regiments Tactical Orders & NATO Vision Overlay
3. Summary: 3D Vector NATO Vision & Threat Map, Masked Move, Bounding Overwatch, TOT Assault Sync, Resupply & Return, Tactical Slow-Mo, Crisis Alerts, Shoot & Scoot, and Counter-Battery Recon — with 1-Click Offline Installer & All-in-One ZIP.
4. Upload the 5 screenshots from docs/images/01..05_*.jpg.
5. Under Downloads -> Add File, upload:
   - RegimentsTacticalOrders_v2.5.0_Setup.exe
   - RegimentsTacticalOrders_v2.5.0_AllInOne.zip
6. Paste the description below into the Mod Profile / Description box.
-->

# Regiments Tactical Orders & NATO Vision Overlay (v2.5.0)

A lightweight, performance-engineered tactical QoL, 3D Cold War situational-awareness, combined-arms synchronization, and platoon maneuver-automation mod for **Regiments** (Steam & GOG).

---

## 1-Minute Installation (No Separate BepInEx Download Needed!)

**BepInEx 5.4.23.6 (x64)** is bundled inside both downloads, and your save files are never touched:

### Option A — 1-Click Windows Setup & Uninstaller (Easiest)
1. Download **`RegimentsTacticalOrders_v2.5.0_Setup.exe`** and run it. *(If Windows SmartScreen appears on the unsigned open-source `.exe`, click **More info -> Run anyway**, or use Option B's `.zip` below.)*
2. Setup auto-detects your Steam or GOG *Regiments* folder across all drives. Click **Install Mod**.
3. Launch **Regiments** normally! Run `Setup.exe` again anytime to **Update** or **Uninstall** cleanly.

### Option B — Single All-in-One `.zip` (No `.exe` / Manual / Steam Deck)
1. Download **`RegimentsTacticalOrders_v2.5.0_AllInOne.zip`**.
2. Extract all files directly into your `Regiments` game folder (where `Regiments.exe` is located).
3. **Steam Deck / Linux Proton:** Add `WINEDLLOVERRIDES="winhttp=n,b" %command%` to *Regiments -> Properties -> Launch Options*.

---

## Features & Hotkeys (`v2.5.0`)

- **`U` (Tap to Cycle / Hold to Peek) — True-Vector NATO Tactical Vision & Threat Map:**
  Maps real 3D elevation, forest/urban cover thickness, hedgerow penalties, night vision, and active smoke screens as crisp 3D vector contour lines with NATO inward tick marks, world-tiled diagonal stealth hatching, camera spotlighting, and automatic Helicopter treetop AA threat envelopes (`0.42 MB` VRAM, `0%` CPU when paused).
- **`Shift + U` / `F8` / Right-Click Overlay Button — Live In-Game Settings Panel:**
  1-click visual presets (*Subtle*, *Bold NATO*, *Lines+Ticks 0% Fill*, *Soft Wash*) plus live sliders and toggles for every tactical module.
- **`J` (or Right-Click `G` Button) — Masked Move (Dead-Ground Route Plotter):**
  Plots a `3–5` waypoint terrain-masked route around spotted enemy kill-zones and sightlines (`<=1.85x` detour cap; `Alt+Click` = Attack-Move posture).
- **`Y` — Shoot & Scoot ("Silent Scoot") & Artillery Fire & Displace:**
  Combat units fire a `1.5s` opening volley then reverse silently under *Hold Fire* to break contact. Selecting pure indirect artillery turns `Y` into a **Fire & Displace** toggle (auto-scoots `250–320m` after each completed salvo while staying inside `RefitZone` supply coverage).
- **`Alt + Y` (or Right-Click `Y` Button with `2+` units) — Multi-Platoon Bounding Overwatch:**
  Splits `2+` combat platoons into Overwatch and Bounding elements that leapfrog crest-to-crest along offset firing rails, freezing swaps automatically while suppressed or engaged.
- **`G` — Spot & Pull Back + `Alt + Click` Hull-Down Firing Crest Snap:**
  Advances until an enemy is spotted, then reverses outside enemy direct-fire range + safety buffer (`180m`). Holding `Alt` snaps `G`/`Y` orders onto the exact first hill crest with LOS & range.
- **`T` (or `Alt` near Strike Ring) — Time-on-Target (TOT) Smoke & Assault Sync:**
  Holds assaulting platoons in cover so they hit Smoke screens right as smoke blooms (`T_impact + 4s`) or cross the HE Blast Safe Line `2s` after the last friendly shell detonates.
- **`K` (or Right-Click Retreat Button) — Resupply & Return Rotation:**
  Saves your frontline post, safely disengages to the nearest active on-map `RefitZone` (zero off-map retreat risk, tracks moving Supply Trucks), and pops a 1-click **Return Pill** when refitted.
- **`[` / `]` / `\` — Tactical Slow-Mo (`0.50x` / `0.75x`) & `` ` `` Off-Screen Crisis Alert Pills:**
  Unlocks `0.50x` & `0.75x` slow-motion (`\` toggles `0.50x <-> 1.00x`) and clickable upper-left NATO alert pills for off-screen ATGM/flank hits, unit loss, panic, low ammo, and refit completion.
- **Enemy Click / `Alt+Hover` 3D Threat Inspector, Counter-Battery CEP Ellipses & `C` LOS Unit Ranges:**
  Inspect any identified enemy's 3D Gun/ATGM/AA envelopes and range-delta matchup; track unspotted on-map enemy artillery salvos via jittered CEP ellipses and incoming ATGMs via fixed-`1,600m` bearing wedges; and carry unit ranges onto the `C` LOS tool.

---

## Source Code & License

Open-source under the MIT License (with unmodified LGPL-2.1 / MIT BepInEx 5.4.23.6 bundled for offline convenience):
https://github.com/AdamCrusader/RegimentsTacticalOrders
