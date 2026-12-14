---
name: regiments-playtest
description: Run a real-input Tier-2 live playtest of Regiments Tactical Orders v3.0.0 and its 4 standalone Winds of Change companion mods (BlackBoxTacView, RedStormRadioNet, XODoctrineAI, OperationalTheater) inside Regiments.exe using computer-use on clean playable mod builds. Use whenever verifying HUD buttons, Controls menu integration, AirLand Battle orders (NOE Air-Assault, Convoy Spacing, Night/Flare Vision, AA Ambush), 3D TacView, VHF Radio Net, XO Doctrine AI, 1989 Operational Theater, or any player-facing UX.
---

# Regiments Live Real-Input Playtest (Tier 2)

This skill enforces **honest, real-input playtesting** inside `Regiments.exe` on the visible Windows desktop using the `computer-use` skill. It prevents false-positive PASS reports from synthetic test harnesses or paused `t=0.1s` menu-only checks.

## Non-Negotiable Rules

1. **Zero Cheating:** Always run against a **clean** mod build verified and deployed via `python tools/playtest_session.py prepare --no-launch [--plugins ...]`. Never inject temporary verification harnesses during a Tier-2 playtest.
2. **Real Input Only:** Every interaction must be performed with real mouse/keyboard actions via the `computer-use` skill (`move`, `click`, `drag`, `key`, `burst`).
3. **Dual-Truth Verification:** Every tested interaction requires **both**:
   - Visual inspection of the fresh `computer-use` screenshot via `read_file` (never assume an effect worked from JSON alone), AND
   - A `python tools/playtest_session.py checkpoint --label <name> --image "<cu_image_path>"` log delta confirming `0` new `[Error` / `Exception` lines in `BepInEx/LogOutput.log` and expected mod telemetry.
4. **Honest Failure & Real Combat Reporting:** If a button is misaligned, overlaps vanilla HUD at 4K, fails to rebind, or wasn't exercised in unpaused combat (`events == 0`), state so plainly — never claim full combat verification from a paused screen.
5. **Desktop Courtesy & Headless Fallback:** Launching `Regiments.exe` takes over the visible desktop. If the user has paused live game launches, do NOT launch Steam/`Regiments.exe`; fall back to headless Tier-0 (`python tools/verify_mod_autonomous.py --tier0-only`) + offline `MainAssembly.dll` Harmony signature checks + `scripts/build-release.ps1`.

## Step-by-Step Playtest Protocol

### 1. Tier-0 Static Check (Clean Build + Unit & Installer Tests + Zero-Cheat Guard)
```powershell
python tools/verify_mod_autonomous.py --tier0-only
```

### 1b. Optional Tier-1 Autonomous Clean-Boot & Harmony Self-Check (Single or All-5-Mods)
```powershell
python tools/verify_mod_autonomous.py --plugins `
  bin/Release/net472/RegimentsTacticalOrders.dll `
  mods/Regiments.BlackBoxTacView/bin/Release/net472/Regiments.BlackBoxTacView.dll `
  mods/Regiments.RedStormRadioNet/bin/Release/net472/Regiments.RedStormRadioNet.dll `
  mods/Regiments.XODoctrineAI/bin/Release/net472/Regiments.XODoctrineAI.dll `
  mods/Regiments.OperationalTheater/bin/Release/net472/Regiments.OperationalTheater.dll
```
Confirms `SELF-CHECK PASS` across all loaded plugins (`101` simultaneous Harmony hooks, `0` errors).

### 2. Deploy Clean Mod(s) & Initialize Session
```powershell
python tools/playtest_session.py prepare --no-launch [--plugins <dll1> <dll2> ...]
```
Asserts no temporary harness `.cs` files exist, deploys the clean DLL(s) into `Regiments\BepInEx\plugins\`, and initializes `build/playtest/<session_id>/`.

### 3. Attach `computer-use` & Launch `Regiments.exe` on Visible Desktop
Follow the `computer-use` skill (`C:\Users\horva\.gemini\config\skills\computer-use\SKILL.md`):
1. Run `cu.mjs ready --apps` once and copy `task_command_prefix` (`--task <task_token>`).
2. If `Regiments` is not already open, launch via Steam:
   ```powershell
   Start-Process 'steam://rungameid/1109680'
   ```
   Wait ~15–20 seconds for `Regiments.exe` to appear, then discover its window via `cu.mjs apps`.
3. Wait for the main menu, take a `snapshot --image`, and inspect via `read_file`.

### 4. Execute the Core & Multi-Mod Interaction Matrix
Inspect each fresh screenshot with `read_file` before choosing the next pixel target, and run `python tools/playtest_session.py checkpoint --label <name> --image "<path>"` after each check:

| # | Check | Real Input Action | Visual Pass Criterion | Log Pass Criterion |
|---|-------|-------------------|-----------------------|--------------------|
| 1 | **Native Controls Menu** | Main Menu -> `Settings` -> `Controls` -> scroll to bottom | `REGIMENTS TACTICAL ORDERS (MOD)` header + all **15** clickable keybind rows visible (incl. `N`, `;`, `M`, contextual `Y`) | `Injected 15 modifiable mod keybinds`, `0` errors |
| 2 | **Bottom-Right Command Deck** | Enter battle -> select `1`, then `2+` combat platoons | Command deck sits cleanly above Command Panel with zero overlap; Bounding Overwatch lights up for `2+` combat units | `0` errors |
| 3 | **Settings Panel (`F8` / `⚙`) & Vision Overlay (`U`)** | Toggle `F8` and cycle `U` | Docks cleanly between `SPEED` and Command Panel; zero overlap with Minimap | `0` new errors |
| 4 | **v3.0 AirLand Battle Orders (`N`, `;`, `M`, `Y`)** | Unpause and exercise Convoy Spacing (`;`), Night/Flare Snap (`M`), NOE Air-Assault (`N`), AA Ambush (`Y` on pure AA) | Live previews/toasts render cleanly without HUD collision | Expected order telemetry, `0` new errors |
| 5 | **Unpaused Firefight & Companion Mods (`F6`, `F7`, `F9`, `Tab`)** | Advance platoons into real enemy contact (`Space` unpaused) -> inspect `F9` Radio Net, `F6`/`Shift+F6` XO Doctrine, `F7`/`Shift+F7` BlackBox TacView, and `Tab` Operational Theater (in `ProcOp`) | All overlays clear Minimap, `SPEED`, `Victory Points`, `MissionTasks`; Theater Map highway lines stay inside `mapRect`; `Escape` closes mod panels without opening pause menu; `F7` shows 3D ballistic arcs | `RedStormRadioNet` clips loaded & firing, `BlackBoxTacView` `events > 0`, `XODoctrineAI` active, `0` new errors |
| 6 | **Battle #2 Scene Transition** | Exit battle and enter a second battle | Clean reload of all HUDs/overlays | `0` `MissingReferenceException` or errors |

### 5. Teardown & Report
```powershell
python tools/playtest_session.py teardown
```
Then call `cu.mjs end --task <task_token>`.

Report a concise Pass/Fail table referencing the archived screenshots in `build/playtest/<session_id>/` and `summary.json`.
