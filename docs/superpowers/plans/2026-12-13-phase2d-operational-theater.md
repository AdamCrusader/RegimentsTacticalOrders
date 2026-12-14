# Regiments: Operational Theater — War Paths Overhaul (Phase 2D Standalone Mod & 5-Mod Coexistence — Designer's Cut) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build `Regiments.OperationalTheater.dll` (`com.regiments.operationaltheater`), a standalone BepInEx mod adding an interactive 1989 NATO Operational Theater Map (`Tab` inside *War Paths* `ProcOp` menus) whose sectors **strictly bind to matching `ProcOpMapList` terrain biomes**, cap strategic consequences to **at most 1 balanced ±15–20% tactical condition per battle**, persist named platoon commanders in non-invasive sidecar JSON files, and finish with the **Full All-5-Mods Simultaneous Coexistence Playtest**.

**Architecture:** Standalone `net472` plugin under `mods/Regiments.OperationalTheater/`. `TheaterGraphEngine.cs` generates an 18-sector 1989 Fulda / North-German / Hof operational graph directly seeded from the active `ProcOpMapDescriptor` biome pool so clicking an urban/river/hill sector always matches the actual 3D battlefield loaded by *War Paths*, while enforcing a single-modifier cap to prevent campaign steamrolls or death-spirals. Sidecar JSON (`BepInEx/data/OperationalTheater/slot_<N>_seed_<S>.json`) leaves vanilla `ProcOpSaveManager` files 100% untouched.

**Tech Stack:** C# (`net472`), BepInEx `5.4.23.6`, HarmonyX (`0Harmony`), `MainAssembly.dll` (`ProcOpSaveManager`, `ProcOpSaveState`, `ProcOpMapList`, `ProcOpMapDescriptor`, `ProcOpPhaseIntroPanel`, `ProcOpRegimentManagerPanel`, `EventCardExecutor`, `ProcOpSIGINTManager`, `KillReporter`).

**Spec:** `docs/superpowers/specs/2026-12-13-winds-of-change-mod-suite-design.md`

## Global Constraints

- Standalone plugin: `GUID = "com.regiments.operationaltheater"`, `Version = "1.0.0"`, zero DLL dependency on other mods.
- Vanilla Save Safety Invariant: never alter `ProcOpSaveState` serialization schemas; store all theater data in sidecar `BepInEx/data/OperationalTheater/slot_<slot>_seed_<rngSeed>.json`.
- Biome Fidelity Rule: derive the active phase's contested operational sector terrain classification from `ProcOp`'s actual scheduled `ProcOpMapDescriptor` (`Urban`, `RiverCrossing`, `ForestHills`, `OpenPlain`) so 2D theater geography and 3D battle terrain never contradict.
- Anti-Snowball Balance Cap: apply **at most 1** strategic `EventCard` / resource modifier (`±15%..20%` amplitude max) per battle—never stacking `NoSupplies + Interdiction + AirSuperiority` together, and never soft-locking an encircled player below `0.80x` baseline supply.
- Menu-Scoped Hotkey: `Tab` toggles `[1989 THEATER MAP]` strictly while `ProcOpPhaseIntroPanel` or `ProcOpRegimentManagerPanel` is active and visible.

## Review Focus

1. **2D Sector Biome Contradicting Loaded 3D Map:** `TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor` must classify the actual `ProcOpMapDescriptor` name/tags and assign/label the contested theater sector to match that exact biome (`0` urban-label-into-pine-forest mismatches).
2. **Snowball Steamrolls & Player Death-Spirals:** Capturing both an airfield and cutting a highway must select **only the single highest-priority tactical modifier** (`MaxAppliedCards == 1`, amplitude clamped `[0.80f .. 1.20f]`).
3. **Overwriting a *War Paths* Save Slot (`slot1`) With a New Run:** Sidecar lookup by `(slotIndex, rngSeed)` creates a clean theater state whenever `rngSeed` changes, and removing the `.dll` leaves vanilla *War Paths* saves 100% playable.
4. **`Tab` Key Leaking Into 3D Battles:** `TheaterMapMenuUI` consumes `Tab` only when `ProcOp` campaign panels are `isActiveAndEnabled`.
5. **All-5-Mods Simultaneous Coexistence (`v3.0` + `2A..2D`):** Loading `RegimentsTacticalOrders.dll` v3.0.0 alongside `Regiments.BlackBoxTacView.dll`, `Regiments.RedStormRadioNet.dll`, `Regiments.XODoctrineAI.dll`, and `Regiments.OperationalTheater.dll` yields `0` keybind collisions, `0` HUD overlaps, and `0` `LogOutput.log` errors.

---

## File Structure

- Create: `mods/Regiments.OperationalTheater/Regiments.OperationalTheater.csproj`
- Modify: `RegimentsTacticalOrders.sln` & `scripts/build-release.ps1`
- Create: `mods/Regiments.OperationalTheater/TheaterPlugin.cs`
- Create: `mods/Regiments.OperationalTheater/Core/TheaterGraphEngine.cs`
- Create: `mods/Regiments.OperationalTheater/Core/TheaterSidecarStore.cs`
- Create: `mods/Regiments.OperationalTheater/Runtime/TheaterMapMenuUI.cs`
- Create: `mods/Regiments.OperationalTheater/Runtime/TheaterBattleBridge.cs`
- Create: `tests/RegimentsModSuite.Tests/OperationalTheaterTests.cs`

---

### Task 1: Pure Biome-Matched 1989 Theater Graph, 1-Card Anti-Snowball Resolver & Sidecar Store

**Files:**
- Create: `mods/Regiments.OperationalTheater/Regiments.OperationalTheater.csproj`
- Modify: `RegimentsTacticalOrders.sln`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `mods/Regiments.OperationalTheater/Core/TheaterGraphEngine.cs`
- Create: `mods/Regiments.OperationalTheater/Core/TheaterSidecarStore.cs`
- Create: `tests/RegimentsModSuite.Tests/OperationalTheaterTests.cs`

**Interfaces:**
- Produces:
  - `TheaterCampaignState TheaterGraphEngine.CreateForRun(int rngSeed, string playerCoalition)`
  - `TheaterSectorNode TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(TheaterCampaignState state, int phaseIndex, string mapDescriptorName)`
  - `SingleBattleModifier TheaterGraphEngine.ResolveBalancedBattleModifier(TheaterCampaignState state, int sectorId)` (`MaxCards = 1`, `SupplyMultiplier` clamped `[0.80f, 1.20f]`)
  - `TheaterSidecarStore.LoadOrCreate(string dir, int slotIndex, int rngSeed, string coalition) -> TheaterCampaignState`

- [ ] **Step 1: Write failing tests in `OperationalTheaterTests.cs` (covering Review Focus #1, #2, #3)**

Assertions:
1. `SyncPhaseSectorWithMapDescriptor_Aligns2DSectorBiomeToLoaded3DMap` *(Review Focus #1)*.
2. `ResolveBalancedBattleModifier_MultipleStrategicAdvantages_CapsToSingleModifierAndClamps80To120Percent` *(Review Focus #2)*.
3. `LoadOrCreate_NewRngSeedInOverwrittenSlot_CreatesFreshCampaignAndPreservesJsonRoundTrip` *(Review Focus #3)*.

- [ ] **Step 2: Run build to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`TheaterGraphEngine` missing).

- [ ] **Step 3: Scaffold `Regiments.OperationalTheater.csproj` and implement `TheaterGraphEngine.cs` + `TheaterSidecarStore.cs`**

Implement 18-sector 1989 Cold War operational graphs (Fulda Gap, North German Plain, Hof Corridor), biome descriptor matcher, highway BFS encirclement check, 1-card anti-snowball clamp, 11-nationality named platoon commander citation tracker, and atomic sidecar JSON persistence.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add RegimentsTacticalOrders.sln mods/Regiments.OperationalTheater tests/RegimentsModSuite.Tests
git commit -m "feat(theater): implement biome-synced 1989 theater graph, 1-card balance cap, and sidecar persistence"
```

---

### Task 2: `ProcOp` 1989 Theater Map UI, Battle Bridge & Final All-5-Mods Coexistence Verification

**Files:**
- Create: `mods/Regiments.OperationalTheater/TheaterPlugin.cs`
- Create: `mods/Regiments.OperationalTheater/Runtime/TheaterMapMenuUI.cs`
- Create: `mods/Regiments.OperationalTheater/Runtime/TheaterBattleBridge.cs`
- Modify: `scripts/build-release.ps1`

**Interfaces:**
- Consumes: `TheaterGraphEngine`, `TheaterSidecarStore`, `ProcOpSaveManager`, `ProcOpMapList`, `ProcOpPhaseIntroPanel`, `ProcOpRegimentManagerPanel`, `EventCardExecutor`, `KillReporter`.
- Produces: `Regiments.OperationalTheater.dll`, all 5 standalone mod release packages in `Release/`, and final 5-mod coexistence `build/playtest/<session_id>/summary.json`.

- [ ] **Step 1: Implement `TheaterPlugin.cs`, `TheaterMapMenuUI.cs` (Review Focus #4), and `TheaterBattleBridge.cs`**

Inject `[1989 THEATER MAP (TAB)]` button and NATO operational map view inside `ProcOpPhaseIntroPanel` / `ProcOpRegimentManagerPanel` (strictly gating `Tab` to active `ProcOp` menu panels); apply the single balanced modifier on `ProcOp` battle start and record post-battle commander citations on `ProcOpResults`.

- [ ] **Step 2: Run Tier-0 + Full Release Build + Isolated Tier-1 Clean-Boot**

Run:
```powershell
python tools/verify_mod_autonomous.py --tier0-only
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
python tools/verify_mod_autonomous.py --plugins Regiments.OperationalTheater.dll
```
Expected: All 5 `.dll`s and release `.zip`s build cleanly; standalone `Regiments.OperationalTheater.dll` boots with `SELF-CHECK PASS` and `0` errors.

- [ ] **Step 3: Run Isolated Tier-2 Check + Full All-5-Mods Coexistence Playtest *(Review Focus #5)***

1. **All-5-Mods Tier-1 Boot Audit:**
   ```powershell
   python tools/verify_mod_autonomous.py --plugins RegimentsTacticalOrders.dll,Regiments.BlackBoxTacView.dll,Regiments.RedStormRadioNet.dll,Regiments.XODoctrineAI.dll,Regiments.OperationalTheater.dll
   ```
2. **All-5-Mods Live Real-Input Playtest (`computer-use` + `playtest_session.py`):**
   ```powershell
   python tools/playtest_session.py prepare --plugins RegimentsTacticalOrders.dll,Regiments.BlackBoxTacView.dll,Regiments.RedStormRadioNet.dll,Regiments.XODoctrineAI.dll,Regiments.OperationalTheater.dll --no-launch
   ```
   - Open **War Paths** (`ProcOp`) -> toggle `[1989 THEATER MAP (TAB)]` -> inspect 18-sector NATO map & Task Force Commander Dossier (`checkpoint --label all5_theater_map`).
   - Launch phase battle -> verify `4x2` Tactical Orders Deck, `U` Night/Flare Vision Overlay, `N` NOE Air-Assault, `;` Convoy Spacing, and `Y` AA Ambush (`Phase 1`) running cleanly alongside `F6` Flank Screen SOP (`2C`), live VHF Radio Comms Ticker + `F9` (`2B`), and `F7` / `Shift+F7` 3D Black-Box TacView & VHS Newsreel (`2A`) (`checkpoint --label all5_battle_coexistence`).
   - Teardown session and confirm `0` `[Error` / `Exception` lines in `BepInEx/LogOutput.log`.

- [ ] **Step 4: Commit**

```powershell
git add mods/Regiments.OperationalTheater scripts/build-release.ps1
git commit -m "feat(theater): complete 1989 Operational Theater mod and verify full 5-mod coexistence"
```
