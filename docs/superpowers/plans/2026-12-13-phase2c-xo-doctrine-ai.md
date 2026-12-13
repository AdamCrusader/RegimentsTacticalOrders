# Regiments: Flank Screen SOP & Doctrine AI (Phase 2C Standalone Mod — Designer's Cut) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build `Regiments.XODoctrineAI.dll` (`com.regiments.xodoctrineai`), a standalone BepInEx mod upgrading enemy `SkitterAI` with coordinated 2-echelon Cold War combined-arms doctrine (rolling smoke/HE curtains + echeloned breakthroughs + AA-skirted heliborne raids) while giving the player a tightly scoped **`F6` Flank Screen & Survive SOP** (assigned flank units hold hull-down defilade, auto-pop smoke + reverse `180m` if outgunned/ATGM'd to refuse dying, ping an alert, and never charge out or spend player Supply/TA points).

**Architecture:** Standalone `net472` plugin under `mods/Regiments.XODoctrineAI/` source-linking only `Core/Primitives/Float2.cs`. Resolves the 7-platoon "AI playing my army" paradox by scoping player delegation strictly to a defensive survival reflex (`FlankScreenSopBrain.cs`), paired with `EnemyDoctrinePlanner.cs` driving `SkitterAI.OnFireMissionLoop` and `SkitterSwarmOrganizer`.

**Tech Stack:** C# (`net472`), BepInEx `5.4.23.6`, HarmonyX (`0Harmony`), `MainAssembly.dll` (`SkitterAI`, `SkitterSwarmOrganizer`, `PlatoonSmokeCoverModule`, `AbstractOrder`, `CommandStream`, `CapturableZone`).

**Spec:** `docs/superpowers/specs/2026-12-13-winds-of-change-mod-suite-design.md`

## Global Constraints

- Standalone plugin: `GUID = "com.regiments.xodoctrineai"`, `Version = "1.0.0"`, zero DLL dependency on other mods.
- Default hotkeys: `F6` (Toggle/Assign *Flank Screen & Survive SOP* on selected platoons), `Shift+F6` (Toggle Doctrine & Flank SOP Panel).
- Strict Player-Agency Rules for `F6` Flank Screen SOP:
  1. **Zero Supply/TA Spending & Zero Autonomous Attacks:** SOP units **never** leave their assigned screen post to attack or rotate to supply trucks; they hold defilade and refuse to die.
  2. **Instant Manual Release:** Any manual player order on a screened platoon immediately detaches it from `F6` SOP.
  3. **Contested Cap-Zone Hold Option:** If a screened platoon is the **sole** friendly unit holding an active `CapturableZone`, it pops vehicle smoke (`PlatoonSmokeCoverModule`) in place rather than reversing outside the capture boundary unless health `< 25%` or panicked.
- Strict Fog-of-War Fairness: Player SOP sees only player-spotted enemies; Enemy `SkitterAI` doctrine sees only enemy-spotted targets.

## Review Focus

1. **Instant Detach on Manual Player Order:** Box-selecting an `F6` screened platoon and issuing any manual order (`!SopOrderScope.IsIssuing`) detaches it immediately so the `2 Hz` SOP loop never countermands the player.
2. **Reversing Out of a Sole-Held Capture Zone on Minor Fire:** When `isSoleFriendlyInCapZone == true` and `health01 >= 0.25f`, `FlankScreenSopBrain` triggers `PopSmokeInPlace` + `AlertPlayer` instead of backing off the objective; when outside a cap zone (or `health01 < 0.25f`) and hit by ATGM / superior armor penetration, triggers `PopSmokeAndReverse180m`.
3. **SOP Re-Trigger Loop Spam:** After executing a `180m` survival reverse, the platoon holds its fallback defilade slot (`15.0s` survival cooldown) instead of walking back into the exact ATGM kill-zone it just escaped.
4. **Enemy Doctrine Rolling Barrage Shelling Own Advancing Swarm:** `EnemyDoctrinePlanner.ComputeRollingBarrageAim` keeps barrage center `>= shellBlastRadius + 140m` ahead of every advancing enemy `RoachAI` unit projected to salvo arrival time.
5. **Platoon Death / Scene Unload Cleanup:** Subscribes to `PlatoonEvents.PlatoonRemoved` and scene unload to clear SOP assignments with `0` stale references.

---

## File Structure

- Create: `mods/Regiments.XODoctrineAI/Regiments.XODoctrineAI.csproj`
- Modify: `RegimentsTacticalOrders.sln` & `scripts/build-release.ps1`
- Create: `mods/Regiments.XODoctrineAI/XoPlugin.cs`
- Create: `mods/Regiments.XODoctrineAI/Core/FlankScreenSopBrain.cs`
- Create: `mods/Regiments.XODoctrineAI/Core/EnemyDoctrinePlanner.cs`
- Create: `mods/Regiments.XODoctrineAI/Runtime/FlankScreenController.cs`
- Create: `mods/Regiments.XODoctrineAI/Runtime/SkitterDoctrinePatches.cs`
- Create: `tests/RegimentsModSuite.Tests/XoDoctrineAiTests.cs`

---

### Task 1: Pure `F6` Flank Screen & Survive SOP Brain (`FlankScreenSopBrain.cs`)

**Files:**
- Create: `mods/Regiments.XODoctrineAI/Regiments.XODoctrineAI.csproj`
- Modify: `RegimentsTacticalOrders.sln`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `mods/Regiments.XODoctrineAI/Core/FlankScreenSopBrain.cs`
- Create: `tests/RegimentsModSuite.Tests/XoDoctrineAiTests.cs`

**Interfaces:**
- Consumes: `Core/Primitives/Float2.cs` (source-linked).
- Produces:
  - `enum eSopReaction { HoldPost = 0, PopSmokeInPlaceAndAlert = 1, PopSmokeReverse180mAndAlert = 2 }`
  - `FlankScreenSopBrain.EvaluatePlatoon(SopPlatoonState state, SopPlatoonSnap snap, float nowSec) -> SopDecision`
  - `FlankScreenSopBrain.HandleOrderIssued(Dictionary<int, SopPlatoonState> roster, int platoonId, bool isInternalSopOrder) -> bool`

- [ ] **Step 1: Write failing tests in `XoDoctrineAiTests.cs` (covering Review Focus #1, #2, #3)**

Assertions:
1. `HandleOrderIssued_ManualPlayerOrder_DetachesImmediately` *(Review Focus #1)*.
2. `EvaluatePlatoon_AtgmHitOutsideCapZone_PopsSmokeAndReverses180mAwayFromThreat_AndUpdatesAnchorSoItNeverWalksBackIntoKillZone` *(Review Focus #2 & #3)*.
3. `EvaluatePlatoon_SoleCapZoneHolderAbove25PercentHealth_PopsSmokeInPlaceWithoutSurrenderingZone` *(Review Focus #2)*.

- [ ] **Step 2: Run build to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`FlankScreenSopBrain` missing).

- [ ] **Step 3: Scaffold `Regiments.XODoctrineAI.csproj` and implement `FlankScreenSopBrain.cs`**

Implement survival reflex state machine with zero offensive wandering, zero supply-truck rotation, `15.0s` fallback post re-anchoring, and cap-zone hold protection.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add RegimentsTacticalOrders.sln mods/Regiments.XODoctrineAI tests/RegimentsModSuite.Tests
git commit -m "feat(xo-ai): scaffold Regiments.XODoctrineAI and pure Flank Screen & Survive SOP brain"
```

---

### Task 2: Pure Cold War Enemy `SkitterAI` Doctrine Planner (`EnemyDoctrinePlanner.cs`)

**Files:**
- Create: `mods/Regiments.XODoctrineAI/Core/EnemyDoctrinePlanner.cs`
- Modify: `tests/RegimentsModSuite.Tests/XoDoctrineAiTests.cs`

**Interfaces:**
- Produces:
  - `enum eDoctrineProfile { Vanilla = 0, SovietDeepBattle = 1, NatoActiveDefense = 2 }`
  - `EnemyDoctrinePlanner.ComputeRollingBarrageAim(Float2 swarmCentroid, Float2 swarmVelocity, Float2 objectivePos, Float2[] friendlySwarmPositions, float blastRadiusMeters, float salvoArrivalSec) -> RollingBarragePlan`
  - `EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(int readyCombatPlatoons, int minBreakthroughMass, float waitElapsedSec, float maxAssembleWaitSec = 35f) -> bool`

- [ ] **Step 1: Write failing tests in `XoDoctrineAiTests.cs` (covering Review Focus #4)**

Assertions:
1. `ComputeRollingBarrageAim_Keeps140mSafetyMarginAheadOfProjectedFriendlySwarm` *(Review Focus #4)*.
2. `ShouldHoldPiecemealSwarmForSecondEchelon_StagesMassUntilThresholdOr35sTimeout`: holds `1–2` trickling platoons until `minBreakthroughMass` (`3`) assembles or `35s` timeout expires.

- [ ] **Step 2: Run build to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`EnemyDoctrinePlanner` missing).

- [ ] **Step 3: Implement `EnemyDoctrinePlanner.cs`**

Implement anti-trickle 2-echelon staging, friendly-safe rolling smoke/HE curtains, and AA-skirted heliborne flank corridor selection.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add mods/Regiments.XODoctrineAI/Core/EnemyDoctrinePlanner.cs tests/RegimentsModSuite.Tests/XoDoctrineAiTests.cs
git commit -m "feat(xo-ai): implement anti-trickle 2-echelon enemy doctrine and rolling barrage planner"
```

---

### Task 3: Runtime `F6` Flank Screen UI, `SkitterAI` Harmony Patches & Live Verification

**Files:**
- Create: `mods/Regiments.XODoctrineAI/XoPlugin.cs`
- Create: `mods/Regiments.XODoctrineAI/Runtime/FlankScreenController.cs`
- Create: `mods/Regiments.XODoctrineAI/Runtime/SkitterDoctrinePatches.cs`
- Modify: `scripts/build-release.ps1`

**Interfaces:**
- Consumes: `FlankScreenSopBrain`, `EnemyDoctrinePlanner`, `AbstractOrder.IssueToPlatoon`, `PlatoonSmokeCoverModule`, `SkitterAI.OnFireMissionLoop`, `SkitterSwarmOrganizer`.
- Produces: `Regiments.XODoctrineAI.dll`, `Release/RegimentsXODoctrineAI_v1.0.0_PluginOnly.zip`.

- [ ] **Step 1: Implement `XoPlugin.cs`, `FlankScreenController.cs` (Review Focus #5), and `SkitterDoctrinePatches.cs`**

Pressing `F6` toggles `FLANK SCREEN SOP` on selected platoons (rendering a crisp teal 120° forward-screen arc + upper-right clickable SOP status pill `[FLANK SCREEN: N PLTS]` + alert flash when a screened flank takes contact); manual orders detach instantly; `SkitterDoctrinePatches` stages enemy swarms and coordinates pre-assault smoke/HE rolling barrages.

- [ ] **Step 2: Run Tier-0 + Isolated Tier-1 Clean-Boot**

Run:
```powershell
python tools/verify_mod_autonomous.py --tier0-only
python tools/verify_mod_autonomous.py --plugins Regiments.XODoctrineAI.dll
```
Expected: Standalone boot `[Regiments Flank Screen & Doctrine AI] SELF-CHECK PASS`, `0` errors.

- [ ] **Step 3: Run Tier-2 Real-Input Playtest (`computer-use` + `playtest_session.py`)**

1. `python tools/playtest_session.py prepare --plugins Regiments.XODoctrineAI.dll --no-launch`
2. Launch Skirmish via `computer-use`, select `2` flank platoons, press `F6` -> confirm teal Flank Screen arc + upper-right SOP pill (`checkpoint --label xo_flank_screen`).
3. Issue a manual right-click move to `1` screened platoon -> confirm pill immediately updates to `1 PLT` (`checkpoint --label xo_manual_detach`).
4. Press `Shift+F6` -> verify Enemy Doctrine selector (`Soviet Deep Battle` / `NATO Active Defense`) -> teardown session (`checkpoint --label xo_doctrine_ui`).

- [ ] **Step 4: Commit**

```powershell
git add mods/Regiments.XODoctrineAI scripts/build-release.ps1
git commit -m "feat(xo-ai): wire F6 Flank Screen SOP, SkitterAI doctrine patches, and Tier-2 verification"
```
