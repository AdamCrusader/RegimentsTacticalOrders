<!--
HOW TO PUBLISH ON MODDB (LIVE TODAY, ZERO APPROVAL WAIT FOR GAME HUB):
1. Go to https://www.moddb.com/games/regiments/mods and click "Add Mod".
2. Title: Regiments Tactical Orders & NATO Vision Overlay
3. Summary: 3D Vector NATO Vision & Threat Map, Shoot & Scoot, Spot & Pull Back, Hull-Down Firing Crest Assistant, and LOS Range Rings — with 1-Click Offline Installer & All-in-One ZIP.
4. Upload the 5 screenshots from docs/images/01..05_*.jpg.
5. Under Downloads -> Add File, upload:
   - RegimentsTacticalOrders_v2.2.1_Setup.exe
   - RegimentsTacticalOrders_v2.2.1_AllInOne.zip
6. Paste the description below into the Mod Profile / Description box.
-->

# Regiments Tactical Orders & NATO Vision Overlay (v2.2.1)

A lightweight, performance-engineered tactical QoL, 3D situational-awareness, and platoon order-automation mod for **Regiments** (Steam & GOG).

---

## 1-Minute Installation (No Separate BepInEx Download Needed!)

**BepInEx 5.4.23.6 (x64)** is bundled inside both downloads, and your save files are never touched:

### Option A — 1-Click Windows Setup & Uninstaller (Easiest)
1. Download **`RegimentsTacticalOrders_v2.2.1_Setup.exe`** and run it. *(If Windows SmartScreen appears on the unsigned open-source `.exe`, click **More info -> Run anyway**, or use Option B's `.zip` below.)*
2. Setup auto-detects your Steam or GOG *Regiments* folder across all drives. Click **Install Mod**.
3. Launch **Regiments** normally! Run `Setup.exe` again anytime to **Update** or **Uninstall** cleanly.

### Option B — Single All-in-One `.zip` (No `.exe` / Manual / Steam Deck)
1. Download **`RegimentsTacticalOrders_v2.2.1_AllInOne.zip`**.
2. Extract all files directly into your `Regiments` game folder (where `Regiments.exe` is located).
3. **Steam Deck / Linux Proton:** Add `WINEDLLOVERRIDES="winhttp=n,b" %command%` to *Regiments -> Properties -> Launch Options*.

---

## Features & Hotkeys

- **`U` (Tap to Cycle / Hold to Peek) — True-Vector NATO Tactical Vision & Threat Map:**
  Maps real 3D elevation, forest/urban cover thickness, hedgerow penalties, night vision, and active smoke screens as crisp 3D vector contour lines with NATO inward tick marks, world-tiled diagonal stealth hatching, camera spotlighting, and automatic Helicopter treetop AA threat envelopes (`0.42 MB` VRAM, `0%` CPU when paused).
- **`Shift + U` / `F8` / Right-Click HUD Button — Live In-Game Settings Panel:**
  1-click visual presets (*Subtle*, *Bold NATO*, *Lines+Ticks 0% Fill*, *Soft Wash*) plus live sliders for line thickness, brightness, opacity, spotlight radius, auto-dim, and performance presets.
- **`Y` — Shoot & Scoot ("Silent Scoot"):**
  Advances to engage, completes a `1.5s` opening platoon volley, then temporarily switches to *Hold Fire* while reversing (frontal armor forward) so weapon-noise stealth recovers immediately to break contact.
- **`G` — Spot & Pull Back:**
  Advances until an enemy is spotted, then automatically reverses outside enemy direct-fire range + safety buffer (`180m` default).
- **`Alt + Click` — Hull-Down Firing Crest ("Keyhole") Assistant:**
  Marks the exact first hill crest where your platoon gains LOS & range (showing `+m` / `-m` range margin) and snaps your movement order directly onto that crest when holding `Alt`.
- **`C` — LOS Tool Carries Unit Ranges:**
  Carries your selected platoon's actual Vision and Weapon Range circles onto your cursor alongside the radial terrain LOS fan.

---

## Source Code & License

Open-source under the MIT License (with unmodified LGPL-2.1 / MIT BepInEx 5.4.23.6 bundled for offline convenience):
https://github.com/AdamCrusader/RegimentsTacticalOrders
