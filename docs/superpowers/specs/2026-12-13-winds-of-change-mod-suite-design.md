# Regiments: Winds of Change Mod Suite — Designer's Cut Architecture & Autonomous Build/Test Spec

**Date:** 2026-12-13 (v2 — Game Designer's Cut)  
**Target Game:** *Regiments* + *Winds of Change* DLC (Steam AppID `1109680` & GOG — Unity Mono x64, `net472`, `2,631` `MainAssembly.dll` types audited)  
**Mod Loader:** BepInEx `5.4.23.6` (`win_x64`) + HarmonyX (`0Harmony.dll`)  
**Worktree & Branch:** `.worktrees/winds-of-change-suite` (`feat/winds-of-change-suite`)

---

## 1. Designer's Cut Scope & Rationale

*Regiments* operates at a fast-tempo **5–9 active platoon Task Force scale** with scarce shared Tactical Aid and Supply currencies. Based on the game-design review, two high-friction traps were **cut outright**—the multi-stroke *Grease-Pencil Acetate Order Compiler* (slower and less accurate than `H` + `J` at 6-platoon scale) and the *Real-World 1989 OSM Terrain Importer* (visual/mesh desync without Unity Editor terrain/prop asset bakers)—and every remaining feature was sharpened around high-agency tactical clarity:

### Phase 1 — `RegimentsTacticalOrders` v3.0.0 ("AirLand Battle" — 4 Sharp Features)
1. **1.1 NOE Air-Assault & Hot-LZ Choreography (`N` / Right-Click `Unload`):** Nap-of-the-Earth terrain-masked helo ingress around the 3D AA threat grid, spiral defilade LZ selection, TOT smoke touchdown sync, fast infantry assault handoff, masked chopper egress, **plus Surprise-AA Hot-Abort (`>= 45%` AA suppression mid-flight -> emergency walkable hover-drop within `550m` or immediate reverse-ingress abort)**.
2. **1.2 Convoy Spacing & Under-Fire Road Scatter (`;`, `KeyCode.Semicolon`):** Keeps `2+` fast-moving road-march platoons spaced `300m` apart along highways (eliminating traffic-jam bunching under artillery) and scatters trailers into lateral hull-down firing positions **strictly when a member takes actual incoming fire (`underFireStatus.isActive`)**—dropping rigid 280m cross-country wedges that snag on bridges and swamps.
3. **1.3 Dynamic Night / Fog / Flare 3D Vision Overlay + Backlight Flare Aim-Snap (`M` / `Alt` on Illum TacAid):** Real-time 3D Sight-Frontier scaling for `eNightVision` (`None, Basic, Advanced, Thermal`), fog, and active `IlluminationManager` flare pools, paired with a **1-Click Backlight Flare Aim-Snap** (`200m` behind enemy silhouettes, strictly outside `illumRadius + 90m` of non-thermal friendly scouts)—replacing passive mortar auto-fire loops that drain scarce ammo into counter-battery.
4. **1.4 AA No-Escape Ambush Discipline (`Y` on pure AA platoons):** Context-switches `Y` on pure AA selections to hold AA fire until hostile aircraft/helicopters cross inside the `78%` no-escape kill envelope (`1.05x` re-cloak hysteresis), defeating max-range `AirUnitSuppressionController` evasion—with **zero automatic spending of player Tactical Aid points**.

### Phase 2 — 4 Standalone Companion BepInEx Mods (`mods/<ModName>/`, Zero Cross-DLL Coupling)
1. **Phase 2A — `Regiments.BlackBoxTacView` (`com.regiments.blackboxtacview`, `F7` / `Shift+F7`):** Lightweight `10 Hz` chunked `.rbb` battle telemetry recorder, **in-scene battle-end 3D TacView hook before terrain scene unload** (`[INSPECT 3D TACVIEW]`), FoW-fair mid-battle pause scrubber, ballistic penetration vectors, and a `90s` `CineCameraController` 1989 VHS highlight newsreel.
2. **Phase 2B — `Regiments.RedStormRadioNet` (`com.regiments.redstormradionet`, `F9` / `Shift+F9`):** Dry, clipped Cold War military radio brevity across all 11 *Winds of Change* nationalities with **strict scarcity (`85%` net silence, `25s` per-platoon cooldown, state-transition triggers only)**, `30s` decrypted `ProcOpSIGINTManager` / `AtkCounterAttackManager` counterattack warnings, `60 Hz` S-curve ducking, and `O(1)` RAM voice-pack indexing (`game-vo-pipeline` compliant).
3. **Phase 2C — `Regiments.XODoctrineAI` (`com.regiments.xodoctrineai`, `F6` / `Shift+F6`):** Enemy `SkitterAI` 2-echelon Soviet Deep Battle / NATO Active Defense combined-arms overhaul + Player **`F6` Flank Screen & Survive SOP** (assigned flank units hold hull-down defilade, auto-pop smoke + reverse `180m` when outgunned/ATGM'd to refuse dying, ping a Crisis Alert, detach instantly on manual player order, and **never** charge out or spend player Supply/TA points).
4. **Phase 2D — `Regiments.OperationalTheater` (`com.regiments.operationaltheater`, `Tab` in `ProcOp` menus):** Interactive 18-sector 1989 NATO Theater Map inside *War Paths* (`ProcOp*`), **strictly binding sector terrain tags (`urban`, `river`, `forest_hills`, `open_plain`) to matching `ProcOpMapList` descriptors**, capping strategic battle modifiers to **at most 1 balanced ±15–20% tactical card per battle** (preventing steamrolls and death-spirals), persisting named platoon commanders in non-invasive sidecar JSON files, and concluding with the **Full All-5-Mods Simultaneous Coexistence Playtest**.

---

## 2. Global Conflict-Free Hotkey & HUD Registry (5 Mods Total)

Verified against live *Winds of Change* `ControlsSettings.bindDict` (`W/A/S/D`, `-/+`, `LeftCtrl`, `Mouse2/3`, `Space`, `Z`, `R`, `F`, `Q`, `X`, `V`, `C`, `E`, `H`, `T`, `B`, `LeftAlt`, `I`, `O`, `F1`) and Steam (`F12`):

| Deliverable | Plugin GUID | Default Hotkey(s) | HUD / UI Surface |
|---|---|---|---|
| **1.1 NOE Air-Assault + Hot-Abort** | `com.regiments.tacticalorders` | `N` (or `Right-Click` vanilla `Unload`) | Bridge on `UnloadButtonController` + cyan NOE/LZ spline |
| **1.2 Convoy Spacing & Scatter** | `com.regiments.tacticalorders` | `;` (`KeyCode.Semicolon`) | Convoy badge on `2+` platoons (`OFF <-> CONVOY 300M`) |
| **1.3 Night Vision & Backlight Snap** | `com.regiments.tacticalorders` | `M` (toggle Backlight Aim-Snap) | Live flare/NV pools in `U` overlay + Illum cursor snap ring |
| **1.4 AA No-Escape Ambush** | `com.regiments.tacticalorders` | `Y` (on pure AA selection) | Multiplexes `Y` slot to `AA AMBUSH: 78% / OPEN` |
| **2A Black Box & TacView** | `com.regiments.blackboxtacview` | `F7` (TacView) / `Shift+F7` (90s Newsreel) | In-scene Battle-End `[INSPECT 3D TACVIEW]` + Paused timeline bar |
| **2B Red Storm Radio Net** | `com.regiments.redstormradionet` | `F9` (Radio Settings) / `Shift+F9` (Mute) | Collapsible green-phosphor VHF Comms Ticker |
| **2C Flank Screen SOP & Doctrine AI** | `com.regiments.xodoctrineai` | `F6` (Flank Screen) / `Shift+F6` (AI Panel) | Dashed teal Flank Screen arc + upper-right compact SOP pill |
| **2D Operational Theater** | `com.regiments.operationaltheater` | `Tab` (`ProcOp` campaign menu only) | `[1989 THEATER MAP]` view inside `ProcOpPhaseIntroPanel` |

---

## 3. Three-Tier Autonomous Build & Test Protocol

1. **Tier 0 — Headless Pure-C# Unit Suite (`< 3s`, every task):**
   - Pure solvers (`Core/Primitives/Float2.cs` source-linked via `<Compile Include="..." />` + `InternalsVisibleTo("RegimentsModSuite.Tests")` so every `.dll` stays 100% binary-independent) execute in `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.exe` alongside `RegimentsTacticalOrders.Installer.Tests.exe` (`16/16`).
2. **Tier 1 — Isolated Clean-Boot & Harmony Signature Verifier (`tools/verify_mod_autonomous.py`):**
   - `python tools/verify_mod_autonomous.py --plugins <DllName[,...]>` stages unselected mod `.dll`s out of `Regiments\BepInEx\plugins\`, launches *Regiments*, asserts `[<PluginName>] SELF-CHECK PASS` and `0` `[Error` / `Exception` lines in `BepInEx\LogOutput.log`, and restores staging cleanly.
3. **Tier 2 — Real-Input Live Desktop Playtest (`regiments-playtest` + `computer-use`):**
   - Enforces `python tools/playtest_session.py lint` (Zero-Cheat Guard), deploys clean `.dll`(s), drives real mouse/keyboard interactions via `cu.mjs`, inspects every fresh screenshot via `read_file`, and archives log-delta checkpoints into `build/playtest/<session_id>/summary.json`.

---

## 4. Execution Sequence

1. `docs/superpowers/plans/2026-12-13-phase1-tactical-orders-v3-airland-battle.md` (`RegimentsTacticalOrders` v3.0.0 — 6 Tasks)
2. `docs/superpowers/plans/2026-12-13-phase2a-blackbox-tacview.md` (`Regiments.BlackBoxTacView` v1.0.0 — 2 Tasks)
3. `docs/superpowers/plans/2026-12-13-phase2b-red-storm-radio-net.md` (`Regiments.RedStormRadioNet` v1.0.0 — 2 Tasks)
4. `docs/superpowers/plans/2026-12-13-phase2c-xo-doctrine-ai.md` (`Regiments.XODoctrineAI` v1.0.0 — 3 Tasks)
5. `docs/superpowers/plans/2026-12-13-phase2d-operational-theater.md` (`Regiments.OperationalTheater` v1.0.0 + Full 5-Mod Coexistence Matrix — 2 Tasks)
