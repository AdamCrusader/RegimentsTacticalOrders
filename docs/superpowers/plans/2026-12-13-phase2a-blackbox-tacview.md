# Regiments: Black Box & TacView (Phase 2A Standalone Mod — Designer's Cut) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build `Regiments.BlackBoxTacView.dll` (`com.regiments.blackboxtacview`), a standalone BepInEx mod recording every battle at `10 Hz` into a `<4 MB` `.rbb` telemetry file and providing an **in-scene battle-end 3D TacView scrubber (`F7`) while the 3D terrain is still loaded**, ballistic sabot/ATGM/artillery kill-vector lines, and a 90-second `CineCameraController` 1989 VHS highlight newsreel (`Shift+F7`).

**Architecture:** Standalone `net472` plugin under `mods/Regiments.BlackBoxTacView/` source-linking only `Core/Primitives/Float2.cs` (zero binary dependency on `RegimentsTacticalOrders.dll`). `RbbTelemetryCodec.cs` writes CRC-framed `5.0s` compressed delta chunks (`BepInEx/data/BlackBoxReplays/*.rbb`), `NewsreelDirectorLogic.cs` ranks peak 90s action cuts, and `TacViewScrubberUI.cs` hooks **both** mid-battle pause (`FoW-masked`) and the **in-scene end-of-battle UI overlay before `MapScenesUnloader` unloads the 3D terrain** (`God's-Eye Two-Sided TacView`).

**Tech Stack:** C# (`net472`), BepInEx `5.4.23.6`, HarmonyX (`0Harmony`), `MainAssembly.dll` (`PlatoonCore`, `AirUnitCore`, `PlatoonDamage`, `KillReporter`, `CineCameraController`, `PauseManager`, `MapScenesUnloader`), `System.IO.Compression.DeflateStream`.

**Spec:** `docs/superpowers/specs/2026-12-13-winds-of-change-mod-suite-design.md`

## Global Constraints

- Standalone plugin: `GUID = "com.regiments.blackboxtacview"`, `Version = "1.0.0"`, zero DLL dependency on other mods.
- Default hotkeys: `F7` (Toggle 3D TacView Timeline Scrubber & Kill-Vectors), `Shift+F7` (Play/Stop 90-Second VHS Highlight Newsreel).
- In-Scene Battle-End Hook: inject `[INSPECT 3D TACVIEW (F7)]` on the end-of-battle results screen **before** `MapScenesUnloader` tears down the 3D map, holding scene unload while TacView inspection is open.
- Strict Mid-Battle Fog-of-War Fairness: opening `F7` while a battle is still active masks unspotted enemy tracks (`WasSpottedByPlayerAtTick == false`); full Two-Sided Red+Blue tracks unlock only once battle end triggers.
- Performance & Disk Caps: `< 0.08 ms` per `10 Hz` capture tick, `< 4 MB` `.rbb` per 30-minute battle, auto-prune `BepInEx/data/BlackBoxReplays/` to 25 files.

## Review Focus

1. **Post-Battle Terrain Unloading Before TacView Opens:** Hooking after `MapScenesUnloader` would render ghosts in empty black space; `TacViewScrubberUI` must hook the in-scene end-of-battle results overlay while the 3D map scene is still loaded and block map unload while `IsTacViewActive`.
2. **Mid-Battle `F7` Leaking Unspotted Enemy Positions:** `RbbReplayQuery.SampleFrameAt(..., revealUnspottedEnemies: false)` must strip unspotted enemy poses and unspotted shooter origin coordinates until `isBattleEnded == true`.
3. **Truncated `.rbb` File on Alt+F4 / Crash:** `RbbTelemetryCodec.ReadAllValidChunks` must verify per-chunk payload length + CRC32 so an incomplete trailing chunk stops cleanly at the last flushed `5s` boundary with `0` exceptions.
4. **Live Orders or Simulation Advancing While Scrubbing Mid-Battle:** Entering `F7` mid-battle locks `PauseManager.active.Pause()`, blocks battlefield order clicks, and restores the exact pre-TacView camera transform on exit.
5. **Newsreel Camera Dereferencing Despawned `PlatoonCore` Transforms:** `CineCamNewsreelPlayer` interpolates world-space `.rbb` positions (`Float2` + sampled terrain height) rather than live `PlatoonCore.transform` references that may have died mid-battle.

---

## File Structure

- Create: `mods/Regiments.BlackBoxTacView/Regiments.BlackBoxTacView.csproj`
- Modify: `RegimentsTacticalOrders.sln` & `scripts/build-release.ps1`
- Create: `mods/Regiments.BlackBoxTacView/BlackBoxPlugin.cs`
- Create: `mods/Regiments.BlackBoxTacView/Core/RbbTelemetryCodec.cs`
- Create: `mods/Regiments.BlackBoxTacView/Core/NewsreelDirectorLogic.cs`
- Create: `mods/Regiments.BlackBoxTacView/Runtime/BattleRecorderService.cs`
- Create: `mods/Regiments.BlackBoxTacView/Runtime/TacViewScrubberUI.cs`
- Create: `tests/RegimentsModSuite.Tests/BlackBoxTacViewTests.cs`

---

### Task 1: Pure `.rbb` Chunked Delta Codec, Mid-Battle FoW Filter & 90s Newsreel Scorer

**Files:**
- Create: `mods/Regiments.BlackBoxTacView/Regiments.BlackBoxTacView.csproj`
- Modify: `RegimentsTacticalOrders.sln`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `mods/Regiments.BlackBoxTacView/Core/RbbTelemetryCodec.cs`
- Create: `mods/Regiments.BlackBoxTacView/Core/NewsreelDirectorLogic.cs`
- Create: `tests/RegimentsModSuite.Tests/BlackBoxTacViewTests.cs`

**Interfaces:**
- Consumes: `Core/Primitives/Float2.cs` (source-linked).
- Produces:
  - `RbbTelemetryCodec.EncodeChunk(RbbKeyframeChunk chunk, Stream output)` & `RbbTelemetryCodec.ReadAllValidChunks(Stream input) -> List<RbbKeyframeChunk>`
  - `RbbReplayQuery.SampleFrameAt(IReadOnlyList<RbbKeyframeChunk> chunks, float timeSec, bool revealUnspottedEnemies) -> RbbFrameSnapshot`
  - `NewsreelDirectorLogic.BuildHighlightCuts(IReadOnlyList<RbbCombatEvent> events, float maxTotalSeconds = 90f) -> List<NewsreelCut>`

- [ ] **Step 1: Write failing tests in `BlackBoxTacViewTests.cs` (covering Review Focus #2 and #3)**

Assertions:
1. `SampleFrameAt_MidBattleMasksUnspottedEnemiesAndOrigins_PostBattleRevealsAll` *(Review Focus #2)*.
2. `ReadAllValidChunks_TruncatedTailBytes_RecoversAllComplete5sChunksCleanly` *(Review Focus #3)*.
3. `EncodeChunk_30Minute80PlatoonBattle_CompressesUnder4MB`.
4. `BuildHighlightCuts_SelectsNonOverlappingPeakActionCutsUnder90Seconds`.

- [ ] **Step 2: Run build to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`RbbTelemetryCodec` missing).

- [ ] **Step 3: Create `Regiments.BlackBoxTacView.csproj` and implement `RbbTelemetryCodec.cs` + `NewsreelDirectorLogic.cs`**

Use magic `RBB1` + `5.0s` `DeflateStream` chunks with CRC32 validation, `uint16` quantized XZ coordinates, stationary delta-skipping, FoW track masking, and non-overlapping combat-intensity cut selection.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add RegimentsTacticalOrders.sln mods/Regiments.BlackBoxTacView tests/RegimentsModSuite.Tests
git commit -m "feat(blackbox): implement chunked .rbb telemetry codec, FoW track filter, and 90s newsreel scorer"
```

---

### Task 2: `10 Hz` Battle Recorder, In-Scene Battle-End 3D TacView Scrubber & VHS Newsreel (Tier-1 & Tier-2 Verified)

**Files:**
- Create: `mods/Regiments.BlackBoxTacView/BlackBoxPlugin.cs`
- Create: `mods/Regiments.BlackBoxTacView/Runtime/BattleRecorderService.cs`
- Create: `mods/Regiments.BlackBoxTacView/Runtime/TacViewScrubberUI.cs`
- Modify: `scripts/build-release.ps1`

**Interfaces:**
- Consumes: `RbbTelemetryCodec`, `NewsreelDirectorLogic`, `PlatoonDamage.ReceiveDamage`, `KillReporter`, `PauseManager`, `MapScenesUnloader`, `CineCameraController`.
- Produces: `Regiments.BlackBoxTacView.dll`, `Release/RegimentsBlackBoxTacView_v1.0.0_PluginOnly.zip`.

- [ ] **Step 1: Implement `BlackBoxPlugin.cs`, `BattleRecorderService.cs`, and `TacViewScrubberUI.cs` (covering Review Focus #1, #4, #5)**

Hook `10 Hz` pose snapshots + `PlatoonDamage.ReceiveDamage` + `KillReporter` losses; inject `[INSPECT 3D TACVIEW (F7)]` onto the in-scene end-of-battle results overlay while the 3D terrain remains loaded *(Review Focus #1)*; lock `PauseManager` during mid-battle `F7` inspection *(Review Focus #4)*; render pooled 3D NATO unit markers + color-coded ballistic kill-lines (Sabot cyan, ATGM magenta, HE orange, AA amber); and drive `Shift+F7` 90s VHS Newsreel camera cuts purely from world-space `.rbb` coordinates *(Review Focus #5)*.

- [ ] **Step 2: Run Tier-0 + Isolated Tier-1 Clean-Boot Self-Check**

Run:
```powershell
python tools/verify_mod_autonomous.py --tier0-only
python tools/verify_mod_autonomous.py --plugins Regiments.BlackBoxTacView.dll
```
Expected: Standalone boot `[Regiments Black Box & TacView] SELF-CHECK PASS`, `0` errors.

- [ ] **Step 3: Run Tier-2 Real-Input Playtest (`computer-use` + `playtest_session.py`)**

1. `python tools/playtest_session.py prepare --plugins Regiments.BlackBoxTacView.dll --no-launch`
2. Launch Skirmish via `computer-use`, engage in 30–45s of combat, press `F7` -> inspect screenshot confirming paused TacView timeline scrubber & 3D ballistic kill-lines (`checkpoint --label blackbox_scrubber`).
3. Press `Shift+F7` -> inspect screenshot confirming ground-level 1989 VHS Newsreel camera cut (`checkpoint --label blackbox_newsreel`).
4. Exit with `Esc`, verify `.rbb` replay saved under `BepInEx/data/BlackBoxReplays/`, teardown session.

- [ ] **Step 4: Commit**

```powershell
git add mods/Regiments.BlackBoxTacView scripts/build-release.ps1
git commit -m "feat(blackbox): wire 10Hz recorder, in-scene F7 3D TacView scrubber, and Shift+F7 VHS newsreel"
```
