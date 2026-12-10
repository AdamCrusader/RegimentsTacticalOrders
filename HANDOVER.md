# Regiments Tactical Orders — Developer Handover & Architecture Guide

**Current Version:** `2.5.1` (single-sourced via `Directory.Build.props`)  
**Target Game:** *Regiments* (Steam AppID `1109680` & GOG — Unity Mono x64, `net472`)  
**Mod Loader:** BepInEx `5.4.23.6` (`win_x64`) + HarmonyX (`0Harmony.dll`)  
**Repository Status:** Private GitHub repository `https://github.com/AdamCrusader/RegimentsTacticalOrders` (**keep PRIVATE until explicitly instructed by the owner**).

---

## 1. Workspace & Directory Map

```text
c:\Antigravity\RegimentsTacticalOrders\
├── Directory.Build.props             # Single source of truth for <Version>, <AssemblyVersion>, <FileVersion>
├── NuGet.config                      # Offline-only restore (<clear />) — zero external NuGet dependencies
├── RegimentsTacticalOrders.sln       # Solution: Mod DLL + WinForms Installer + Offline Test Runner
├── RegimentsTacticalOrders.csproj    # Mod DLL project (auto-detects Steam/GOG GameDir; deploys when DeployToGame!=false)
├── Plugin.cs                         # BepInEx entry point, ConfigEntry bindings, Harmony.PatchAll()
├── TacticalVisionOverlay.cs          # 3D vector NATO contours, world-tiled hatching, spotlight, options IMGUI/UI
├── TacticalCommands.cs               # SpotAndPullBackCommand/Order, ShootAndScootCommand/Order, WeaponShotHook
├── TacticalUserActions.cs            # Cursor order plotting, Alt-snap Hull-Down Firing Crest helper, world order HUD
├── TacticalMath.cs                   # LOS/cover/range queries, reverse fallback vector math, dual enemy/topographic crest solvers
├── CommandPanelInjector.cs           # Injects 3 custom command buttons + procedural icons + Right-Click bridges & Arty [Y] switch
├── LOSToolRangeCarrier.cs            # Carries selected platoon Vision & Weapon Range circles onto [C] LOS tool
├── Core/
│   ├── TacticalEventBus.cs           # Scene-lifecycle-safe event hub, modal/HUD occlusion checks, Virtual-1080p DPI scaler
│   └── TacticalThreatGridView.cs     # v2.4: Progressive coarse-height/UNav bake + parallelized headless Ground/Helo threat snapshots
├── Pacing/
│   ├── TacticalTimeController.cs     # v2.3 (2A): TimeScalePanel index=2 fix, [ / ] / \ speed hotkeys, Ambush Auto-Slow
│   └── TacticalCrisisAlertsHUD.cs    # v2.3 (2B): Raycast-blocking uGUI Crisis Alert Pills + Left-Click / ` camera jump & Refit Return
├── Orders/
│   ├── FireAndDisplaceManager.cs     # v2.3 (1B): Context-sensitive [Y] Artillery auto-displace around anchor area
│   ├── TacticalPathfinder.cs         # v2.4 (1A): Masked Move [J / Right-Click G] 128x128 A* dead-ground route plotter (<=1.85x cap)
│   ├── RefitRotationManager.cs       # v2.4 (1D): Resupply & Return [K / Right-Click Retreat] with saved post, guards & 1Hz truck tracking
│   ├── TotSyncCommand.cs             # v2.5 (3C): Time-on-Target [L / Alt] Smoke bloom vs. Lethal HE Blast Safe Line synchronization
│   └── BoundingOverwatchSession.cs   # v2.5 (1C): Multi-platoon [Alt+Y / Right-Click Y] TeamA/TeamB leapfrog with combat freeze guard
├── Recon/
│   ├── EnemyThreatInspector.cs       # v2.3 (3B): 96-ray polar-radial single-enemy 3D Gun/ATGM/AA rings + range-delta badge
│   └── AcousticBearingTracker.cs     # v2.5 (3A): ~2ns filtered unspotted Counter-Battery non-collinear CEP ellipses & 1600m ATGM wedges
├── installer/                        # Option A: 1-Click Offline .NET 4.7.2 WinForms Setup & Uninstaller
│   ├── RegimentsTacticalOrders.Installer.csproj
│   ├── app.manifest                  # asInvoker (on-demand UAC relaunch) + PerMonitorV2/SystemAware DPI
│   ├── Program.cs                    # GUI default + headless CLI (--status / --install / --uninstall / --dir)
│   ├── CliRunner.cs                  # Argument parser, Win32-safe UAC quoting, headless exit codes (0..4)
│   ├── GameLocator.cs                # Steam VDF/ACF + Registry + GOG multi-key Registry + 3-level path normalizer
│   ├── ModInstallerService.cs        # Payload extraction, byte-size verification, config preservation, safe uninstall
│   └── InstallerForm.cs              # NATO dark-slate WinForms dialog + procedural vector window icon
├── tests/
│   └── RegimentsTacticalOrders.Installer.Tests/
│       ├── RegimentsTacticalOrders.Installer.Tests.csproj
│       └── Program.cs                # Zero-NuGet offline net472 unit & integration test suite (16/16 tests)
├── scripts/
│   └── build-release.ps1             # Verifies BepInEx SHA-256, runs tests, builds Setup.exe + zips + smoke tests
├── docs/
│   ├── images/                       # Showcase captures (01..06)
│   ├── listings/                     # Ready-to-paste copy: nexusmods.bbcode, moddb.md, steam_guide.bbcode
│   └── superpowers/                  # Hardened v2.3-v2.5 design spec & implementation plan history
├── decompiled/                       # [GITIGNORED] 105+ decompiled MainAssembly.dll C# reference files (read-only ref)
├── vendor/                           # [GITIGNORED] Pinned BepInEx_win_x64_5.4.23.6.zip cache
└── Release/                          # [GITIGNORED] Built Setup.exe, AllInOne.zip, PluginOnly.zip, SHA256SUMS.txt
```

> **Strict Copyright Guardrail:** Never commit `decompiled/`, `vendor/`, or any proprietary *Regiments* / Unity `.dll` (`MainAssembly.dll`, `UnityEngine*.dll`, `Sirenix.Serialization.dll`) to Git.

---

## 2. In-Game Mod Architecture & Harmony Hooks

### 2.1 Entry Point & Configuration (`Plugin.cs`)
- GUID: `com.regiments.tacticalorders` (`BepInEx\config\com.regiments.tacticalorders.cfg`).
- Binds conflict-free hotkeys (`G` Spot & Pull Back, `J` Masked Move, `Y` Shoot & Scoot / Artillery Fire & Displace, `Alt+Y` Bounding Overwatch, `K` Resupply & Return, `L` TOT Sync Arm in-mode toggle, `U` Vision Overlay cycle/hold-to-peek, `F8` / `Shift+U` Options Panel, `[` / `]` / `\` Tactical Slow-Mo & Speed Step, `` ` `` Crisis Jump) and all live visual/UX settings.
- Calls `TacticalEventBus.EnsureInitialized()` and `new Harmony(PluginGuid).PatchAll()` in `Awake()`.

### 2.2 HUD Integration & Context-Multiplexed Command Buttons (`CommandPanelInjector.cs`)
- **`[HarmonyPatch(typeof(CommandPanel), "OnEnable")]` (`CommandPanelInjector`):**
  - Injects a dedicated 1x3 tactical column (`ModColumnAligner`) immediately left of the vanilla Stop column (automatically shifting left of Skirmish reinforcement buttons when present) plus a `RetreatButtonRightClickBridge` on vanilla `retreatModCmdButton`:
    1. **Top Button (`VisionOverlayButtonController`, `U`):** Left-click cycles `eTacticalOverlayMode`; Right-click toggles the live Overlay & UX Settings panel.
    2. **Middle Button (`SpotAndPullBackButtonController`, `G` / Right-Click = `J`):** Left-click activates `SpotAndPullBackUserAction`; Right-click activates `MaskedMoveUserAction` (Dead-Ground Route Plotter).
    3. **Bottom Button (`ShootAndScootButtonController`, `Y` / Right-Click = `Alt+Y`):**
       - Combat unit(s): Left-click activates `ShootAndScootUserAction`; Right-click (with `2+` combat platoons selected) activates `BoundingOverwatchUserAction`.
       - Pure indirect artillery selection: Switches icon & tooltip to **Fire & Displace: ON/OFF** (`FireAndDisplaceManager`).
    4. **Vanilla Retreat Button (`RetreatButtonRightClickBridge`, Right-Click = `K`):** Right-clicking triggers **Resupply & Return** (`RefitRotationManager`) with zero off-map despawn risk.

### 2.3 Smart Tactical Orders (`TacticalCommands.cs`, `Orders/*`, `TacticalMath.cs`)
- **Spot & Pull Back (`G`) & Shoot & Scoot (`Y`):** Advance to spot or fire a `1.5s` opening volley (`WeaponShotHook`), switch to *Hold Fire* (*Silent Scoot*) to shed weapon-noise stealth penalty, and reverse frontal-armor-first outside enemy range + `SafetyBufferMeters`. Includes **Hull-Down Firing Crest (`Alt+Click`)** ray-walk assistant.
- **Artillery Fire & Displace (`1B`, `Orders/FireAndDisplaceManager.cs`):** Defaults ON for self-propelled artillery/MLRS/mortars and OFF for towed guns (`parameters.isTowed`). After `ArtilleryAttackCommand` finishes (`commands.Count == 0` so Shift-queues are never clobbered), waits `1.8s` and displaces `250–320m` around the battery's initial anchor (preferring points inside an active `RefitZone` and never closer to spotted enemies).
- **Masked Move (`1A`, `Orders/TacticalPathfinder.cs` + `Core/TacticalThreatGridView.cs`):** Zero-allocation `128x128` 8-way octile A\* + line-of-cost string-pulling (`<= 1.85x` detour cap, `3–5` waypoints) over `TacticalThreatGridView`'s headless Ground vs. Helo threat snapshot (works even when `TacticalVisionOverlay` is `Off`). Validates waypoints on the main thread via `PlatoonPathController.IsReachable`, spreads multi-platoon groups via `GroupDestinationMaker`, and supports `Shift` queueing + `Alt` `AttackMoveCommand` posture.
- **Resupply & Return (`1D`, `Orders/RefitRotationManager.cs`):** Saves frontline position & facing, enforces 5 safety guards (no-RefitZone abort, `<15` SP warning, Prepared/Fortified trench double-tap confirmation, `ChangeModeCommand(ePltMode.Standard)` dismounted mech-infantry auto-mount, reverse-first + threat-skirt disengagement), tracks moving Supply Trucks at `1 Hz`, and pops a clickable green **Return to Saved Post** Crisis Pill on refit completion.
- **Time-on-Target Smoke & Assault Sync (`3C`, `Orders/TotSyncCommand.cs`):** Hooks `ArtyTacAidController.StartTacAid`, `AirStrikeTacAidController.StartTacAid`, and `ArtilleryAttackOrder.IssueToPlatoon`. Splits **Smoke** (`T_firstImpact + 4.0s` smoke bloom, `0m` blast standoff) vs. **Lethal HE/Cluster/Air** (`T_salvoEnd + 2.0s` outside `affectedArea + 120m` Blast Safe Line so friendly assault troops never advance into their own falling shells). Uses `PlatoonPathController.TryGetPathTo` polyline length and mode-adjusted speed, and enqueues `WaitForTotCommand` cleanly via `platoon.ai.AddCommand` inside `AbstractOrder.IssueToPlatoon` Postfix.
- **Multi-Platoon Bounding Overwatch (`1C`, `Orders/BoundingOverwatchSession.cs`):** Partitions `2+` selected combat platoons into `Element B` (longer-range initial Overwatch) and `Element A` (initial Bounders), solves `~420m` bounds via dual Enemy-Crest + Topographic-Ridge/Treeline solver (works in 100% unspotted fog-of-war), spaces multi-platoon elements via `GroupDestinationMaker` along offset `±58m` firing rails, freezes role-swaps while any element is `Supressed` or actively engaged, and dissolves cleanly to `AttackMoveCommand` if a platoon is manually overridden.

### 2.4 Command Pacing & Battlefield Recon (`Pacing/*`, `Recon/*`, `TacticalVisionOverlay.cs`)
- **Tactical Slow-Mo & Ambush Auto-Slow (`2A`, `Pacing/TacticalTimeController.cs`):** Fixes vanilla `TimeScalePanel`'s hardcoded `index = 2` desync bug via Harmony reflection sync, unlocks `0.50x / 0.75x / 1.00x / 1.50x / 2.00x` (plus optional `0.25x`), adds `[` / `]` / `\` speed hotkeys, and drives `Time.unscaledTime` Ambush Auto-Slow respecting manual `PauseManager` pause.
- **Clickable Off-Screen Crisis Alert Pills (`2B`, `Pacing/TacticalCrisisAlertsHUD.cs`):** Raycast-blocking uGUI pills parented under `GameHUDCanvas` (`<= 3` concurrent, per-platoon cooldown, off-screen camera frustum filter) for ATGM/flank hits, unit losses, panic, `<15%` critical ammo, and refit completion. Left-click / `` ` `` jumps camera (`Shift+Click` preserves selection); Right-click dismisses (or dispatches Refit Return).
- **Single-Enemy 3D Threat & LOS Envelope Inspector (`3B`, `Recon/EnemyThreatInspector.cs`):** Clicking a spotted enemy (`refOnlySelection`) or holding `Alt + Hover` casts a `96`-ray polar-radial LOS fan (`LOSMapCasterJobs.Cast` with `step = 2f`) to render 3D terrain-masked Gun (red), ATGM max + dead-zone min (magenta), and Helo-AA (amber) envelopes plus a live range-delta matchup badge against `_lastSelectedFriendlyPlatoon`. Strictly respects `cachedIsIdentified` fog-of-war fairness.
- **Counter-Battery & Unspotted ATGM Origin Cones (`3A`, `Recon/AcousticBearingTracker.cs`):** `<15 ns` fast filter in `WeaponShotHook` skips small arms/MGs/autocannons (`!isIndirect && !isGuided && reloadTime < 1.5f`), checks `MapInfo.GetPlayBounds()` to ignore off-map `ServiceAI` emitters, renders non-collinear re-jittered CEP ellipses (`Hash2D(shooterId, salvoIndex)`) + minimap rings for unspotted on-map artillery salvos (`>= 3` shells), and renders strictly fixed-`1,600m` azimuth-jittered bearing wedges for incoming unspotted ATGM/cannon fire (`<= 2,500m`, zero range leak).
- **True-Vector 3D NATO Tactical Vision & Threat Overlay (`TacticalVisionOverlay.cs`) & LOS Tool Range Rings (`LOSToolRangeCarrier.cs`):** `0.42 MB` VRAM bicubic Marching-Triangles 3D contours, NATO inward hachure ticks, world-tiled diagonal cover hatching, radial camera spotlight, context-aware Helicopter AA switching, and `0%` background CPU while paused.

---

## 3. Decompiled Reference Guide (`decompiled/`)

Key decompiled *Regiments* (`MainAssembly.dll`) files in `decompiled/` (`105+` classes):
- **Orders & Movement:** `AbstractOrder.cs`, `Command.cs`, `CommandStream.cs`, `MoveCommand.cs`, `AbstractMoveOrder.cs`, `AttackMoveCommand.cs`, `AttackMoveOrder.cs`, `AssaultCommand.cs`, `ArtilleryAttackCommand.cs`, `ArtilleryAttackOrder.cs`, `GroupDestinationMaker.cs`, `PlatoonMovement.cs`, `PlatoonSAMovementController.cs`, `PlatoonPathController.cs`, `MobilityMap.cs`, `ReverseMoveUserAction.cs`
- **User Actions, Time & Scene Lifecycle:** `UserAction.cs`, `InputStateController.cs`, `ContextualMoveUserAction.cs`, `AttackMoveUserAction.cs`, `SelectionUserAction.cs`, `ToggleGUIUserAction.cs`, `TimeScalePanel.cs`, `TimeScaleController.cs`, `TimeScaleUserAction.cs`, `PauseManager.cs`, `MapLoadingController.cs`, `ControlsSettings.cs`
- **Vision, Sensors & LOS:** `LOSMapCaster.cs`, `LOSMapCasterJobs.cs`, `LOSMapData.cs`, `LOSMapMultiCaster.cs`, `LOSCastResult.cs`, `LOSToolRadialMesh.cs`, `DisplayLOSToolUserAction.cs`, `DisplayRadialLOSUserAction.cs`, `DisplayRangesUserAction.cs`, `BaseSensor.cs`, `PlatoonSensor.cs`, `PlatoonVision.cs`, `VisionConsts.cs`
- **Weapons, Damage, Refit & Tactical Aids:** `PlatoonCore.cs`, `PlatoonEvents.cs`, `PlatoonEventsController.cs`, `PlatoonDamage.cs`, `PlatoonAmmo.cs`, `PlatoonSuppression.cs`, `PlatoonTrench.cs`, `PlatoonModes.cs`, `PlatoonRefit.cs`, `PlatoonSupplyModule.cs`, `RefitZone.cs`, `GameplayZoneBase.cs`, `ZoneManager.cs`, `SupplyPointsController.cs`, `PlatoonWeaponController.cs`, `PlatoonWeaponQueries.cs`, `ProjectileCore.cs`, `WeaponSystemBase.cs`, `TacAidFactory.cs`, `ArtyTacAidController.cs`, `ArtyTacAidParameters.cs`, `AirStrikeTacAidController.cs`, `AirStrikeTacAidParameters.cs`, `MinimapDynamic.cs`

> **Engine Pitfall Note (`LOSMapCasterJobs.Cast`):** Always pass `step = 2f` (never `2.5f`) to `LOSMapCasterJobs.Cast`, because `LOSMapData.SampleCell` divides world coordinates directly by `step` as the `2m` LOS grid cell size.

---

## 4. Installer & Release Packaging Architecture

### 4.1 Dual Player Install Options
1. **Option A (`RegimentsTacticalOrders_v2.5.1_Setup.exe`):** Standalone `.NET Framework 4.7.2` WinForms executable (`~740 KB`, zero external dependencies) embedding `BepInEx 5.4.23.6 win_x64` + `RegimentsTacticalOrders.dll` + `THIRD_PARTY_LICENSES.txt`, with Steam/GOG multi-drive discovery, on-demand UAC relaunch, exact post-install byte-size verification, config preservation, and shared-BepInEx-safe uninstallation.
2. **Option B (`RegimentsTacticalOrders_v2.5.1_AllInOne.zip`):** Single archive with POSIX forward-slash entry paths (`New-NormalizedZip`) for Windows & Steam Deck / Linux Proton (`WINEDLLOVERRIDES="winhttp=n,b" %command%`).
3. **Existing BepInEx Update (`RegimentsTacticalOrders_v2.5.1_PluginOnly.zip`) + `SHA256SUMS.txt` + `release_notes_v2.5.1.md`.**

### 4.2 Everyday Commands

```powershell
# 1. Fast dev build & deploy straight into local Steam Regiments\BepInEx\plugins\
dotnet build RegimentsTacticalOrders.csproj -c Release

# 2. Build entire solution offline without touching local game folder + run 16/16 unit tests
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe

# 3. Build & smoke-test full distributable Release/ artifacts
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```
