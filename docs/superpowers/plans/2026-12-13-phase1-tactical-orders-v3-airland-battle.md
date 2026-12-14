# Regiments Tactical Orders v3.0 ("AirLand Battle" — Designer's Cut) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Upgrade `RegimentsTacticalOrders` to `v3.0.0` with 4 sharpened *Winds of Change* combined-arms features—NOE Air-Assault with Surprise-AA Hot-Abort (`N` / Right-Click `Unload`), Road-March Convoy Spacing & Under-Fire Scatter (`;`), Dynamic Night/Fog/Flare 3D Vision Overlay with Backlight Flare Aim-Snap (`M`), and AA No-Escape Ambush Discipline (`Y` on pure AA platoons)—plus the 3-tier autonomous verification harness.

**Architecture:** Every feature splits into a zero-Unity pure-C# solver (`*Solver.cs` / `*Math.cs` / `*Logic.cs`, linked into `tests/RegimentsModSuite.Tests.csproj`) and a thin main-thread Unity/Harmony adapter hooking verified *Winds of Change* classes (`PlatoonCarryModule`, `UnloadCommand`, `IlluminationManager`, `NightToggler`, `WeatherController`, `AirUnitCore`, `PlatoonFireModes`). Existing HUD slots are context-multiplexed for zero UI bloat.

**Tech Stack:** C# (`LangVersion=latest`, `net472`), BepInEx `5.4.23.6`, HarmonyX (`0Harmony`), `MainAssembly.dll`, Python 3.11+ (`tools/verify_mod_autonomous.py` & `tools/playtest_session.py`), `computer-use` (`cu.mjs`).

**Spec:** `docs/superpowers/specs/2026-12-13-winds-of-change-mod-suite-design.md`

## Global Constraints

- Target framework: `net472`, `<ModReleaseVersion>3.0.0</ModReleaseVersion>` in `Directory.Build.props`, offline NuGet (`<clear />` — zero external NuGet packages).
- Strict Fog-of-War Fairness: never query unspotted enemy positions (`!enemy.IsSpotted()`) or weapon ranges of unidentified contacts (`!enemy.cachedIsIdentified`).
- Engine LOS Grid Invariant: always pass `step = 2f` to `LOSMapCasterJobs.Cast`.
- `CommandStream` Queue Invariant: always enqueue commands via `platoon.ai.AddCommand(...)`; never mutate `commands.Insert(0, ...)` while `state == eState.Executing`.
- Zero Resource Theft: never automatically spend player Tactical Aid points or Supply Points without an explicit player purchase click.
- HUD Screenshot Hygiene: hide all mod `OnGUI`, uGUI panels, and world `LineRenderer`s when `ToggleGUIUserAction.active.currentMode == eGUIToggleModes.None` (`I` key).
- Zero-Collision Default Hotkeys: `N` (NOE Air-Assault), `;` (`KeyCode.Semicolon`, Convoy Spacing & Scatter), `M` (Backlight Flare Aim-Snap toggle), contextual `Y` on pure AA platoons (AA No-Escape Ambush).

## Review Focus

1. **Mid-Flight Surprise AA During NOE Air-Assault:** If an unspotted Shilka/Strela opens fire mid-flight and drives transport helicopter suppression `>= 0.45f`, `AirAssaultSolver.EvaluateMidFlightHotAbort` must immediately command an emergency walkable hover-drop (if over passable non-forest ground within `550m` of objective) or reverse-ingress abort to safety rather than flying blindly to the original LZ.
2. **Hot-LZ Surrounded by Forests/Water (`UnloadCommand.failedToFindLandingSpot`) & Empty Transports:** Clicking an Air-Assault objective inside dense forest/urban terrain must spiral outward (`80m..480m`) to clear open ground with contiguous ground walkability to the objective (or cleanly abort if none exists, or if `carryModule.carryPlt == null`).
3. **Convoy Scatter Hair-Triggering on Stray Recon Spotting:** `ConvoyDrillSolver.ShouldTriggerUnderFireScatter` must scatter a fast road-march column **only** when `anyMemberUnderActualFireOrHit == true` (sustained `underFireStatus` or recent damage), **never** merely because a distant enemy scout spotted the lead vehicle.
4. **Backlight Flare Aim-Snap Illuminating Friendly Non-Thermal Scouts:** Snapping an Illumination Tactical Aid `200m` behind a spotted enemy must reject/rotate any candidate flare center within `illumRadius + 90m` of *any* non-thermal friendly platoon.
5. **Mixed Selection in Contextual `Y` Slot (Tanks + AA + Artillery):** `Y` switches to `AA AMBUSH: 78%` **only** when 100% of selected platoons are dedicated AA units (carrying anti-air capability without primary MBT/ATGM anti-armor role and not pure indirect artillery); mixed tank + AA selections keep `Y` as *Shoot & Scoot*.

---

## File Structure

- Modify: `Directory.Build.props` — bump `<ModReleaseVersion>` to `3.0.0`.
- Create: `Core/Primitives/Float2.cs` — `internal readonly struct Float2` (`X, Z`, vector math) source-linked across projects + `InternalsVisibleTo("RegimentsModSuite.Tests")`.
- Create: `Core/HarmonyPatchSelfCheck.cs` — startup Harmony patch audit logging `[Regiments Tactical Orders] SELF-CHECK PASS (<N>/<N> hooks bound)`.
- Create: `Core/ModHotkeyRegistry.cs` — canonical conflict-free default hotkey table across all 5 Designer's Cut mods vs. vanilla `ControlsSettings`.
- Create: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj` & `Program.cs` — zero-NuGet `net472` offline test runner.
- Modify: `tools/playtest_session.py` — add `--plugins` isolated plugin staging/restoration.
- Create: `tools/verify_mod_autonomous.py` — Tier-0 (`dotnet build` + both test suites + Zero-Cheat Guard) + Tier-1 (isolated boot & `LogOutput.log` `SELF-CHECK PASS` verifier).
- Modify: `Plugin.cs` — add `AirAssaultHotkey` (`N`), `ConvoyDrillHotkey` (`Semicolon`), `BacklightSnapHotkey` (`M`), `AaAmbushEngageFraction` (`0.78f`), and feature toggles.
- Create: `Orders/AirAssaultSolver.cs` & `Orders/AirAssaultManager.cs` — NOE Helo A*, spiral defilade LZ, TOT touchdown hold, egress route, Surprise-AA `>= 45%` Hot-Abort, and `UnloadButtonController` Right-Click bridge.
- Create: `Orders/ConvoyDrillSolver.cs` & `Orders/ConvoySpacingManager.cs` — `300m` road-march convoy breadcrumb spacing + under-actual-fire lateral hull-down scatter (`;`).
- Create: `Recon/NightIllumMath.cs` & `Recon/NightIllumDirector.cs` + Modify `TacticalVisionOverlay.cs` — live `eNightVision` + `IlluminationManager` 3D Sight-Frontier scaling + Illumination TacAid `200m` backlight aim-snap (`M` / `Alt`).
- Create: `Orders/AaAmbushLogic.cs` & `Orders/AaAmbushController.cs` + Modify `CommandPanelInjector.cs` — `0.78x` engage / `1.05x` re-cloak AA fire-discipline hysteresis multiplexed onto `Y` for pure AA selections.

---

### Task 1: `Float2` Primitive, Mod-Suite Test Runner, Autonomous Tier-1 Verifier & v3.0 Config Scaffolding

**Files:**
- Modify: `Directory.Build.props`
- Modify: `RegimentsTacticalOrders.sln`
- Modify: `RegimentsTacticalOrders.csproj`
- Modify: `Plugin.cs`
- Create: `Core/Primitives/Float2.cs`
- Create: `Core/HarmonyPatchSelfCheck.cs`
- Create: `Core/ModHotkeyRegistry.cs`
- Create: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `tests/RegimentsModSuite.Tests/Program.cs`
- Modify: `tools/playtest_session.py`
- Create: `tools/verify_mod_autonomous.py`

**Interfaces:**
- Produces:
  - `Core/Primitives/Float2.cs`: `internal readonly struct Float2` (`float X, Z`, `+`, `-`, `*`, `Length`, `LengthSq`, `Normalized()`, `Distance(Float2, Float2)`, `Dot(Float2, Float2)`, `RotateRad(float)`)
  - `[assembly: InternalsVisibleTo("RegimentsModSuite.Tests")]`
  - `RegimentsModSuite.Tests.AssertEx` (`Equal`, `True`, `False`, `Near`)
  - `HarmonyPatchSelfCheck.VerifyAndLog(Harmony harmony, ManualLogSource log, string pluginLabel, int expectedMinPatches) -> bool`
  - `Plugin.AirAssaultHotkey` (`KeyCode.N`), `Plugin.ConvoyDrillHotkey` (`KeyCode.Semicolon`), `Plugin.BacklightSnapHotkey` (`KeyCode.M`), `Plugin.AaAmbushEngageFraction` (`0.78f`)
  - CLI: `python tools/verify_mod_autonomous.py --tier0-only` & `python tools/verify_mod_autonomous.py --plugins RegimentsTacticalOrders.dll`

- [ ] **Step 1: Write `RegimentsModSuite.Tests` project and failing tests for `Float2` and `ModHotkeyRegistry`**

Create `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj` (`net472`, `<OutputType>Exe</OutputType>`) and `Program.cs` testing `Float2.RotateRad` / `Distance` and asserting that Designer's Cut hotkeys (`N`, `;`, `M`, `F6`, `F7`, `F9`) have zero overlap with the 25 vanilla `ControlsSettings` keys (`W,A,S,D,Minus,Plus,LeftControl,Mouse2,Mouse3,Space,Z,R,F,Q,X,V,C,E,H,T,B,LeftAlt,I,O,F1`), Steam `F12`, or existing v2.5 keys (`G,J,Y,K,L,U,F8,LeftBracket,RightBracket,Backslash,BackQuote`).

- [ ] **Step 2: Run build to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`Float2` and `ModHotkeyRegistry` missing).

- [ ] **Step 3: Implement `Float2.cs`, `ModHotkeyRegistry.cs`, `HarmonyPatchSelfCheck.cs`, `Plugin.cs` v3.0.0 bindings, and `tools/verify_mod_autonomous.py`**

Bump `Directory.Build.props` `<ModReleaseVersion>` to `3.0.0`, add `InternalsVisibleTo("RegimentsModSuite.Tests")`, register `RegimentsModSuite.Tests.csproj` in `RegimentsTacticalOrders.sln`, extend `tools/playtest_session.py` with `--plugins` staging to `build/plugin_staging/`, and implement `tools/verify_mod_autonomous.py` running Tier-0 (`dotnet build -p:DeployToGame=false` + both test executables + Zero-Cheat check) and optional Tier-1 (`--plugins` boot & `LogOutput.log` audit).

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: `TIER-0 PASS` (solution builds with `0` errors, `RegimentsModSuite.Tests` PASS, `Installer.Tests` `16/16` PASS).

- [ ] **Step 5: Commit**

```powershell
git add Directory.Build.props RegimentsTacticalOrders.sln RegimentsTacticalOrders.csproj Plugin.cs Core/Primitives/Float2.cs Core/HarmonyPatchSelfCheck.cs Core/ModHotkeyRegistry.cs tests/RegimentsModSuite.Tests tools/playtest_session.py tools/verify_mod_autonomous.py
git commit -m "chore(v3.0): add Float2, RegimentsModSuite.Tests runner, Tier-1 autonomous verifier, and v3.0 config"
```

---

### Task 2: Feature 1.1 — NOE Air-Assault, Defilade LZ & Surprise-AA Hot-Abort (`N` / Right-Click `Unload`)

**Files:**
- Create: `Orders/AirAssaultSolver.cs`
- Create: `Orders/AirAssaultManager.cs`
- Modify: `CommandPanelInjector.cs`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `tests/RegimentsModSuite.Tests/AirAssaultSolverTests.cs`

**Interfaces:**
- Consumes: `Float2`, `TacticalThreatGridView` (`_heloThreatFront`, `_staticFlags`, `_heights`), `TotSyncCommand`, `PlatoonCarryModule` (`carryPlt`, `UnloadDone`), `UnloadCommand`, `HeloRetreatCommand`, `PlatoonSuppression`.
- Produces:
  - `AirAssaultSolver.SolvePlan(AirAssaultGridInput grid, Float2 heloStart, Float2 objective, bool hasCarriedInfantry, float activeSmokeBloomEtaSec, float heloSpeedMps) -> AirAssaultPlanResult`
  - `AirAssaultSolver.EvaluateMidFlightHotAbort(AirAssaultGridInput grid, Float2 currentHeloPos, Float2 heloStart, Float2 objective, float currentSuppression01, float hotAbortThreshold01 = 0.45f) -> HotAbortDecision`
  - `enum eHotAbortAction { ContinueMission = 0, EmergencyDropHere = 1, ReverseAbortToSafety = 2 }`

- [ ] **Step 1: Write failing tests in `AirAssaultSolverTests.cs` (covering Review Focus #1 and #2)**

Test cases:
1. `SolvePlan_ThreadsAroundHeloAaAndSelectsDefiladeLz`: central AA kill-zone between `heloStart` and `objective` yields `0` ingress waypoints in `ThreatFlag_KillZone` and clear defilade `LandingZone`.
2. `SolvePlan_ForestOrWaterObjective_SpiralsToClearWalkableLzOrAbortsIfIsland` *(Review Focus #2)*: forested objective spirals `80m..480m` to open passable pad with contiguous ground path to objective; water-locked objective returns `IsValid = false`; `hasCarriedInfantry: false` returns `IsValid = false, AbortReason = "TRANSPORT EMPTY"`.
3. `EvaluateMidFlightHotAbort_SuppressionAtOrAbove45Percent_EmergencyDropsIfWalkableNearObjectiveElseReverses` *(Review Focus #1)*: at `suppression = 0.50f` over clear walkable ground `380m` from objective (`<= 550m`), returns `EmergencyDropHere`; over forest/water or `1400m` away, returns `ReverseAbortToSafety`; at `0.30f`, returns `ContinueMission`.
4. `SolvePlan_SmokeEtaNearObjective_SynchronizesPreHoldSeconds`: delays liftoff so touchdown matches `smokeBloomEtaSec + 2.0f`.

- [ ] **Step 2: Run tests to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`AirAssaultSolver` missing).

- [ ] **Step 3: Implement `AirAssaultSolver.cs`, `AirAssaultManager.cs`, and `UnloadButtonController` Right-Click bridge**

Implement pure 8-way NOE A* + spiral defilade LZ + `EvaluateMidFlightHotAbort` in `AirAssaultSolver.cs`; implement `AirAssaultUserAction` (cyan NOE ingress curve + green LZ pad + dashed infantry assault arrow) and `AirAssaultCommand : Command` (monitoring `platoon.supression` every tick for `EvaluateMidFlightHotAbort`, delegating landing to `UnloadCommand`, hooking `carryModule.UnloadDone` to enqueue `AttackMoveCommand(objective)` on unloaded infantry, and issuing masked `EgressWaypoints` / `HeloRetreatCommand` to the empty chopper); bridge `N` + Right-Click on `UnloadButtonController` in `CommandPanelInjector.cs`.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add Orders/AirAssaultSolver.cs Orders/AirAssaultManager.cs CommandPanelInjector.cs tests/RegimentsModSuite.Tests
git commit -m "feat(v3.0): add NOE Air-Assault with defilade LZ solver and surprise-AA hot-abort"
```

---

### Task 3: Feature 1.2 — Convoy Spacing & Under-Actual-Fire Road Scatter (`;`)

**Files:**
- Create: `Orders/ConvoyDrillSolver.cs`
- Create: `Orders/ConvoySpacingManager.cs`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `tests/RegimentsModSuite.Tests/ConvoyDrillSolverTests.cs`

**Interfaces:**
- Consumes: `Float2`, `PlatoonStatuses` (`underFireStatus`), `PlatoonDamage`, `PlatoonPathController`.
- Produces:
  - `ConvoyDrillSolver.ComputeConvoyTrailPositions(IReadOnlyList<Float2> leaderBreadcrumbs, int followerCount, float spacingMeters = 300f) -> Float2[]`
  - `ConvoyDrillSolver.ShouldTriggerUnderFireScatter(bool anyMemberUnderFireStatus, bool anyMemberDamagedLast2Sec, bool anyMembermerelySpottedEnemy) -> bool`
  - `ConvoyDrillSolver.ComputeLateralScatterSlots(Float2[] currentMemberPositions, Float2 incomingThreatDir, float lateralOffsetMeters = 135f) -> Float2[]`

- [ ] **Step 1: Write failing tests in `ConvoyDrillSolverTests.cs` (covering Review Focus #3)**

Test cases:
1. `ComputeConvoyTrailPositions_PlacesFollowersAtExact300mArcLengthIntervals`: 3 followers along a bent `1200m` road polyline sit at `300m`, `600m`, and `900m` arc-length behind leader.
2. `ShouldTriggerUnderFireScatter_IgnoresPassiveEnemySpotting_TriggersOnlyOnActualFireOrDamage` *(Review Focus #3)*: `(underFire: false, damaged: false, merelySpottedEnemy: true)` returns `false`; `(underFire: true, ...)` or `(damaged: true, ...)` returns `true`.
3. `ComputeLateralScatterSlots_AlternatesLeftRightPerpendicularToThreatBearing`: scatters trailers `±135m` off the road orthogonal to `incomingThreatDir`.

- [ ] **Step 2: Run tests to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`ConvoyDrillSolver` missing).

- [ ] **Step 3: Implement `ConvoyDrillSolver.cs` and `ConvoySpacingManager.cs`**

Pressing `;` (`Plugin.ConvoyDrillHotkey`) with `2+` friendly ground platoons selected toggles `CONVOY 300M` mode on that group: records leader `25m` breadcrumbs, paces trailer speeds/waypoints at `300m` intervals so fast-moving columns never accordion-bunch into artillery magnets, and the instant `PlatoonDamage.ReceiveDamage` or `status.underFireStatus.isActive` fires on any member, cancels fast-move, dispatches `AttackMoveCommand` into validated `PlatoonPathController.IsReachable` lateral scatter slots facing the threat, and auto-dissolves convoy lock with a HUD toast.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add Orders/ConvoyDrillSolver.cs Orders/ConvoySpacingManager.cs tests/RegimentsModSuite.Tests
git commit -m "feat(v3.0): add 300m Convoy Spacing and Under-Actual-Fire road scatter"
```

---

### Task 4: Feature 1.3 — Dynamic Night / Fog / Flare 3D Vision Overlay & Backlight Flare Aim-Snap (`M`)

**Files:**
- Create: `Recon/NightIllumMath.cs`
- Create: `Recon/NightIllumDirector.cs`
- Modify: `TacticalVisionOverlay.cs`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `tests/RegimentsModSuite.Tests/NightIllumMathTests.cs`

**Interfaces:**
- Consumes: `Float2`, `NightToggler`, `IlluminationManager.active`, `eNightVision` (`None=0, Basic=1, Advanced=2, Thermal=3`), `WeatherController.active`, `SpawnTacAidUserAction` / `BuyTacAidUserAction`.
- Produces:
  - `NightIllumMath.ComputeEffectiveSightRange(float baseVisionMeters, int nightVisionTier, bool isNight, float fogFactor01, bool targetIsIlluminated) -> float`
  - `NightIllumMath.TrySnapBacklightFlareAim(Float2 cursorWorldPos, Float2[] spottedEnemies, Float2[] friendlyObservers, Float2[] nonThermalFriendlies, float snapCaptureRadiusMeters, float illumRadiusMeters, out Float2 snappedAimPos) -> bool`

- [ ] **Step 1: Write failing tests in `NightIllumMathTests.cs` (covering Review Focus #4)**

Test cases:
1. `ComputeEffectiveSightRange_NightAndFlarePools_AttenuatesNonThermalAndRestoresWhenBacklit`: at night (`fog=0`), `None=0.42x`, `Basic=0.62x`, `Advanced=0.82x`, `Thermal=0.96x`; when `targetIsIlluminated == true`, `None` & `Basic` jump to `0.92x`.
2. `TrySnapBacklightFlareAim_Offsets200mBehindEnemyAndProtectsFriendlyNonThermalScouts` *(Review Focus #4)*: cursor within `320m` of spotted enemy snaps `200m` (`0.65 * illumRadius`) behind enemy away from nearest observer; if a non-thermal friendly scout sits within `illumRadius + 90m` behind the enemy, rotates `±40°` or returns `false` so friendly stealth is never compromised.

- [ ] **Step 2: Run tests to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`NightIllumMath` missing).

- [ ] **Step 3: Implement `NightIllumMath.cs`, `NightIllumDirector.cs`, and `TacticalVisionOverlay` night/flare snapshot integration**

Sample active `NightToggler` mode, `WeatherController.active` fog factor, and `IlluminationManager.active` burning flare clusters into an immutable main-thread array passed to `TacticalVisionOverlay`'s background contour worker so Blue Sight-Frontier contours dynamically bloom around active flares and contract in darkness/fog. In `NightIllumDirector`, when `M` (`BacklightSnapEnabled`, default `ON`) or `Alt` is active while placing an Illumination Tactical Aid, draw a pale-amber `BACKLIGHT SNAP` preview circle and offset target placement to `snappedAimPos`.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add Recon/NightIllumMath.cs Recon/NightIllumDirector.cs TacticalVisionOverlay.cs tests/RegimentsModSuite.Tests
git commit -m "feat(v3.0): integrate dynamic Night/Fog/Flare 3D vision contours and Backlight Flare aim-snap"
```

---

### Task 5: Feature 1.4 — AA No-Escape Ambush Discipline (`Y` on Pure AA Selections)

**Files:**
- Create: `Orders/AaAmbushLogic.cs`
- Create: `Orders/AaAmbushController.cs`
- Modify: `CommandPanelInjector.cs`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `tests/RegimentsModSuite.Tests/AaAmbushLogicTests.cs`

**Interfaces:**
- Consumes: `PlatoonCore`, `PlatoonFireModes`, `AirUnitCore`, `ProjectileValues` (`antiAirMult`, `modMaxRange`).
- Produces:
  - `AaAmbushLogic.ShouldOpenFire(bool currentlyOpenFire, float nearestHostileAirDistMeters, float maxAaRangeMeters, float engageFrac = 0.78f, float reholdFrac = 1.05f) -> bool`
  - `AaAmbushLogic.IsPureDedicatedAaSelection(int totalSelected, int dedicatedAaCount) -> bool`
  - `AaAmbushController.IsCurrentSelectionPureDedicatedAa() -> bool`

- [ ] **Step 1: Write failing tests in `AaAmbushLogicTests.cs` (covering Review Focus #5)**

Test cases:
1. `ShouldOpenFire_HoldsUntil78PercentNoEscapeAndReholdsBeyond105Percent`: holds fire at `0.85 * range`, opens fire at `0.76 * range` (`<= 0.78`), stays open at `0.92 * range`, and returns to hold-fire at `1.06 * range`.
2. `IsPureDedicatedAaSelection_MixedTanksAndAa_ReturnsFalse` *(Review Focus #5)*: `(totalSelected: 2, dedicatedAaCount: 1)` -> `false`; `(totalSelected: 2, dedicatedAaCount: 2)` -> `true`.

- [ ] **Step 2: Run tests to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`AaAmbushLogic` missing).

- [ ] **Step 3: Implement `AaAmbushLogic.cs`, `AaAmbushController.cs`, and `ShootAndScootButtonController` AA Ambush mode**

When `AaAmbushController.IsCurrentSelectionPureDedicatedAa()` is `true` (all selected platoons have primary AA weapons `antiAirMult > 0.5f` and are not pure indirect artillery or MBTs), `ShootAndScootButtonController` (`Y`) switches to a procedural AA-crosshair icon (`AA AMBUSH 78%: ON / OFF`). Active AA Ambush units stay on `HoldFire` unless a spotted hostile `AirUnitCore` or enemy helicopter enters `<= 0.78 * maxAaRange` (or a spotted enemy ground unit closes within `900m` self-defense range!), opening lethal point-blank fire before strike jets can abort via max-range `AirUnitSuppressionController` suppression. Zero Tactical Aid points are ever spent automatically.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add Orders/AaAmbushLogic.cs Orders/AaAmbushController.cs CommandPanelInjector.cs tests/RegimentsModSuite.Tests
git commit -m "feat(v3.0): add AA No-Escape 78% Ambush Discipline multiplexed onto contextual Y slot"
```

---

### Task 6: Native Controls / `F8` Settings Wiring, Release Packaging & Autonomous Tier-1 + Tier-2 Live Verification

**Files:**
- Modify: `TacticalVisionOverlay.cs`
- Modify: `README.md` & `HANDOVER.md`

**Interfaces:**
- Consumes: Tasks 1–5.
- Produces: Verified `Release/RegimentsTacticalOrders_v3.0.0_Setup.exe`, `AllInOne.zip`, `PluginOnly.zip`, and Tier-2 `build/playtest/<session_id>/summary.json`.

- [ ] **Step 1: Expose `N`, `;`, `M` rebindable hotkeys and v3.0 feature toggles in `F8` Settings/Keybinds and native `Esc -> Settings -> Controls`**

Add the 3 new rebindable hotkeys (`15` total rows) and v3.0 feature toggles (`AA Ambush Engage %`, `Backlight Flare Aim-Snap`, `Convoy Spacing`) to `TacticalVisionOverlay.cs`, and update `README.md` / `HANDOVER.md` to `v3.0.0`.

- [ ] **Step 2: Run Tier-0 + Release Packaging Smoke Test**

Run:
```powershell
python tools/verify_mod_autonomous.py --tier0-only
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```
Expected: All unit tests PASS, `v3.0.0` `Setup.exe` and `.zip` packages built cleanly.

- [ ] **Step 3: Run Tier-1 Isolated Clean-Boot & Harmony Self-Check**

Run: `python tools/verify_mod_autonomous.py --plugins RegimentsTacticalOrders.dll`
Expected: `[Regiments Tactical Orders] SELF-CHECK PASS`, `0` `LogOutput.log` errors.

- [ ] **Step 4: Run Tier-2 Real-Input Desktop Playtest (`regiments-playtest` + `computer-use`)**

1. `python tools/playtest_session.py lint` & `python tools/playtest_session.py prepare --plugins RegimentsTacticalOrders.dll --no-launch`
2. Attach `computer-use` (`cu.mjs`), verify `Esc -> Settings -> Controls` shows all 15 rebindable mod rows (`checkpoint --label v3_controls`).
3. Start a *Winds of Change* battle with heliborne infantry, dedicated AA, and armor:
   - Select heliborne carrier -> press `N` -> verify cyan NOE route + green defilade LZ preview (`checkpoint --label v3_air_assault`).
   - Select dedicated AA platoon -> verify `Y` switches to `AA AMBUSH 78%` and toggles cleanly; select tank + AA -> verify `Y` reverts to `Shoot & Scoot` (`checkpoint --label v3_aa_ambush`).
   - Select `2+` vehicles -> press `;` -> verify `CONVOY 300M` mode toggles cleanly (`checkpoint --label v3_convoy`).
   - Cycle `U` Vision Overlay & `F8` panel -> verify Night/Flare settings and `0` `LogOutput.log` errors (`checkpoint --label v3_overlay_f8`).
4. Run `python tools/playtest_session.py teardown` and `cu.mjs end`.

- [ ] **Step 5: Commit**

```powershell
git add TacticalVisionOverlay.cs README.md HANDOVER.md
git commit -m "feat(v3.0): wire Controls/F8 settings and complete Tier-2 AirLand Battle verification"
```
