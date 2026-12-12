---
name: regiments-playtest
description: Run a real-input Tier-2 live playtest of Regiments Tactical Orders inside Regiments.exe using computer-use on the clean playable mod build. Use whenever verifying HUD buttons, bottom-right Settings/Keybinds panel, native Settings -> Controls menu integration, Bounding Overwatch 3D LOS positioning, Masked Move, Shoot & Scoot, Resupply & Return, TOT Sync, 3D Threat Rings, or any player-facing UX.
---

# Regiments Live Real-Input Playtest (Tier 2)

This skill enforces **honest, real-input playtesting** inside `Regiments.exe` on the visible Windows desktop using the `computer-use` skill. It prevents false-positive PASS reports from synthetic test harnesses that bypass real mouse hit-testing, Unity UI raycasting, camera behavior, and real player controls.

## Non-Negotiable Rules

1. **Zero Cheating:** Always run against a **clean** mod build verified and deployed via `python tools/playtest_session.py prepare --no-launch`. Never inject `AutomatedInGameVerificationHarness.cs`, `LivePerfAndUiDiagnosticProbe.cs`, or `ShowcaseScreenshotDirector.cs` during a Tier-2 playtest.
2. **Real Input Only:** Every interaction must be performed with real mouse/keyboard actions via the `computer-use` skill (`move`, `click`, `drag`, `key`, `burst`).
3. **Dual-Truth Verification:** Every tested interaction requires **both**:
   - Visual inspection of the fresh `computer-use` screenshot via `read_file` (never assume an effect worked from JSON alone), AND
   - A `python tools/playtest_session.py checkpoint --label <name> --image "<cu_image_path>"` log delta confirming `0` new `[Error` / `Exception` lines in `BepInEx/LogOutput.log` and expected `[Regiments Tactical Orders]` telemetry.
4. **Honest Failure Reporting:** If a button is misaligned, doesn't light up, falls through to the terrain, fails to rebind, or parks an Overwatch tank behind trees with no LOS, report **FAIL** immediately with the archived screenshot path and log delta.

## Step-by-Step Playtest Protocol

### 1. Tier-0 Static Check (Clean Build + Unit Tests + Zero-Cheat Guard)
```powershell
python tools/playtest_session.py lint
```

### 2. Deploy Clean Mod & Initialize Session
```powershell
python tools/playtest_session.py prepare --no-launch
```
This asserts no temporary harness `.cs` files exist, compiles and deploys clean `RegimentsTacticalOrders.dll` into `Regiments\BepInEx\plugins\`, and initializes `build/playtest/<session_id>/`.

### 3. Attach `computer-use` & Launch `Regiments.exe` on Visible Desktop
Follow the `computer-use` skill (`C:\Users\horva\.gemini\config\skills\computer-use\SKILL.md`):
1. Run `cu.mjs ready --apps` once and copy `task_command_prefix` (`--task <task_token>`).
2. If `Regiments` is not already open, launch it through Steam so Steam owns the process across shell turns (ensure Steam is running first):
   ```powershell
   Start-Process 'steam://rungameid/1109680'
   ```
   Wait ~15–20 seconds for `Regiments.exe` to appear, then discover its window via `cu.mjs apps` (or `cu.mjs ready --apps`).
3. Wait for the `Regiments` main menu to load, take a `snapshot --image`, and inspect via `read_file`.

### 4. Execute the Core Interaction Matrix
Inspect each fresh screenshot with `read_file` before choosing the next pixel target, and run `python tools/playtest_session.py checkpoint --label <name> --image "<path>"` after each check:

| # | Check | Real Input Action | Visual Pass Criterion | Log Pass Criterion |
|---|-------|-------------------|-----------------------|--------------------|
| 1 | **Native Controls Menu** | Main Menu -> `Settings` -> `Controls` -> scroll to bottom | `REGIMENTS TACTICAL ORDERS (MOD)` header + all 12 clickable keybind rows visible; clicking a row waits for key & updates cleanly | `Injected 12 modifiable mod keybinds` in `LogOutput.log`, `0` errors |
| 2 | **Bottom-Right Command Deck** | Start Skirmish / Operation -> select `1` tank, then `2+` tanks | `1x3` left column (`U`, `G`, `Y`) + `5x1` top action row (`⚙`, `J`, `H`, `K`, `L`) sit cleanly above Command Panel with zero overlap; **Bounding Overwatch** lights up when `2+` combat units selected | `Injected 1x3 Tactical Orders column + 5x1 Top Action Row`, `0` errors |
| 3 | **Bottom-Right Settings & Keybinds Panel** | Click dedicated **`⚙`** button (or press `F8`) -> switch across `Visuals & Overlay`, `Tactical Features`, `Keybinds (Modifiable)` | Panel docks cleanly **between `SPEED` and the bottom-right Command Panel** (NOT top-middle!), zero overlap with Minimap or Command buttons; rebinding a key in `Keybinds` updates immediately | `0` new errors |
| 4 | **NATO Vision Overlay (`U`)** | Tap `U` through `Blind Spots -> Kill-Zones -> Combined -> Off` | Mode banner sits cleanly **above the bottom-right UI** (NOT top-middle!), crisp 3D contours + inward NATO ticks render at high FPS | `0` new errors |
| 5 | **Bounding Overwatch 3D LOS (`H`)** | Select `2+` combat platoons -> click dedicated **Bounding Overwatch** button (or `H`) -> click advance objective | Overwatch element takes a **clear-LOS firing edge** (NOT hidden behind trees); during contact, blind Overwatch units show `▶ TAKING FIRING LINE` and pull out to engage | `0` new errors |
| 6 | **Masked Move (`J`), Shoot & Scoot (`Y`), Resupply (`K`), TOT (`L`), Slow-Mo (`\`)** | Click each dedicated button / hotkey with combat units selected | Live route/crest preview renders cleanly, `SPEED < x0.50 >` toggles via `\`, tooltips display current rebindable hotkeys | `0` new errors |
| 7 | **Single-Enemy 3D Threat Inspector** | Click (or `Alt + Hover`) a spotted identified enemy platoon | 3D terrain-masked Red Gun / Magenta ATGM / Cyan AA rings + range-delta matchup badge render cleanly | `0` new errors |

### 5. Teardown & Report
```powershell
python tools/playtest_session.py teardown
```
Then call `cu.mjs end --task <task_token>`.

Finally, report a concise Pass/Fail table referencing the archived screenshots in `build/playtest/<session_id>/` and `summary.json`. If the user pressed `Esc` during `computer-use`, state so plainly and never claim a completed run.
