# Regiments Tactical Orders — Developer Handover & Architecture Guide

**Current Version:** `2.2.1` (single-sourced via `Directory.Build.props`)  
**Target Game:** *Regiments* (Steam AppID `1109680` & GOG — Unity Mono x64, `net472`)  
**Mod Loader:** BepInEx `5.4.23.6` (`win_x64`) + HarmonyX (`0Harmony.dll`)  
**Repository Status:** Local `main` branch only (**do not push/publish to GitHub until explicitly instructed by the owner**).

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
├── TacticalMath.cs                   # LOS/cover/range queries, reverse fallback vector math, firing-crest ray walk
├── CommandPanelInjector.cs           # Injects 3 custom command buttons + procedural icons into Regiments HUD
├── LOSToolRangeCarrier.cs            # Carries selected platoon Vision & Weapon Range circles onto [C] LOS tool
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
│       └── Program.cs                # Zero-NuGet offline net472 unit & integration test suite
├── scripts/
│   └── build-release.ps1             # Verifies BepInEx SHA-256, runs tests, builds Setup.exe + zips + smoke tests
├── docs/
│   ├── images/                       # 5 optimized 1080p JPEG showcase captures (01..05)
│   ├── listings/                     # Ready-to-paste copy: nexusmods.bbcode, moddb.md, steam_guide.bbcode
│   └── superpowers/                  # Design spec & implementation plan history
├── decompiled/                       # [GITIGNORED] 54 decompiled MainAssembly.dll C# reference files (read-only ref)
├── vendor/                           # [GITIGNORED] Pinned BepInEx_win_x64_5.4.23.6.zip cache
└── Release/                          # [GITIGNORED] Built Setup.exe, AllInOne.zip, PluginOnly.zip, SHA256SUMS.txt
```

> **Strict Copyright Guardrail:** Never commit `decompiled/`, `vendor/`, or any proprietary *Regiments* / Unity `.dll` (`MainAssembly.dll`, `UnityEngine*.dll`, `Sirenix.Serialization.dll`) to Git.

---

## 2. In-Game Mod Architecture & Harmony Hooks

### 2.1 Entry Point & Configuration (`Plugin.cs`)
- GUID: `com.regiments.tacticalorders` (`BepInEx\config\com.regiments.tacticalorders.cfg`).
- Binds hotkeys (`G` Spot & Pull Back, `Y` Shoot & Scoot, `U` Vision Overlay cycle/hold-to-peek, `F8` / `Shift+U` Options Panel), tactical distances (`SafetyBufferMeters = 180m`, `MinPullBackMeters = 200m`, `MaxPullBackMeters = 1200m`, `VolleyWindowSeconds = 1.5s`), and all live overlay visual/UX toggles.
- Calls `new Harmony(PluginGuid).PatchAll()` in `Awake()`.

### 2.2 HUD Integration & Custom Orders (`CommandPanelInjector.cs`, `TacticalUserActions.cs`, `TacticalCommands.cs`)
- **`[HarmonyPatch(typeof(CommandPanel), "OnEnable")]` (`CommandPanelInjector`):**
  - Clones existing command buttons inside the *Regiments* bottom-right `CommandPanel` to inject a dedicated 3-button tactical column (`ModColumnAligner`):
    1. **Top Button (`VisionOverlayButtonController`):** Left-click cycles `eTacticalOverlayMode`; Right-click toggles the live Overlay & UX Settings panel.Also bootstraps `TacticalVisionOverlay` and `TacticalOrderWorldHUD` MonoBehaviours into the battle scene.
    2. **Middle Button (`SpotAndPullBackButtonController`, `G`):** Activates `SpotAndPullBackUserAction`.
    3. **Bottom Button (`ShootAndScootButtonController`, `Y`):** Activates `ShootAndScootUserAction`.
  - Icons are procedurally rasterized in `TacticalIconFactory` so zero external asset bundles are needed.
- **Order Plotting & Keyhole Firing Crest (`TacticalUserActions.cs` + `TacticalMath.cs`):**
  - `TacticalMoveUserActionBase` subclasses `ContextualMoveUserAction` (see `decompiled/ContextualMoveUserAction.cs` and `decompiled/AttackMoveUserAction.cs`).
  - While aiming `G` or `Y` toward spotted enemies, `TacticalMath` ray-walks the movement path against terrain elevation + cover to locate the **first military hull-down firing crest** where the platoon gains LOS and weapon range, showing `+m` / `-m` range margin vs. the threat. Holding **`Alt` + Click** snaps the order destination directly onto that crest.
- **State-Machine Execution (`TacticalCommands.cs`):**
  - `SpotAndPullBackCommand` (`SpotAndPullBackOrder : AbstractMoveOrder`): advances along path until an enemy threat is spotted/in sight, computes a safe reverse point (`enemyMaxDirectRange + SafetyBufferMeters`, clamped to `[MinPullBackMeters, MaxPullBackMeters]`), and issues a **reverse move** (frontal armor kept toward the threat).
  - `ShootAndScootCommand` (`ShootAndScootOrder : AbstractMoveOrder`) + **`[HarmonyPatch(typeof(WeaponSystemBase), "ProjectileSpawnedHandler")]` (`WeaponShotHook`)**:
    - Ensures Fire-at-Will while advancing to firing position.
    - The instant `WeaponShotHook` observes the platoon's first projectile spawn, starts `VolleyWindowSeconds` (`1.5s` default) so remaining vehicles in the platoon finish their opening salvo.
    - When reversing (`Scooting`), if `HoldFireDuringScoot` (*Silent Scoot*) is enabled, temporarily switches the platoon to **Hold Fire** so weapon-noise stealth penalty clears immediately and breaks enemy contact, restoring the player's prior fire state on arrival.
  - `TacticalOrderWorldHUD` draws a non-intrusive status pill (`⊕ AIMING VOLLEY`, `⚡ VOLLEY`, `◀ SCOOTING • SILENT`) and dashed 3D fallback vector for selected platoons.

### 2.3 LOS Tool Unit-Range Rings (`LOSToolRangeCarrier.cs`)
- **`[HarmonyPatch(typeof(DisplayRangesUserAction), "SceneUpdate")]`** & **`[HarmonyPatch(typeof(DisplayRadialLOSUserAction), "Display")]`**:
  - When holding `C` (the vanilla radial LOS tool) while one or more friendly platoons are selected, queries the selected platoon's real effective Vision and Weapon system ranges (at treetop altitude if a helicopter is selected; see `decompiled/PlatoonVision.cs`, `decompiled/PlatoonWeaponQueries.cs`, `decompiled/DisplayRadialLOSUserAction.cs`) and projects labeled range rings directly onto the cursor position.

### 2.4 True-Vector 3D NATO Tactical Vision & Threat Overlay (`TacticalVisionOverlay.cs`)
- **Background LOS Evaluation (`LowPriorityWorkerPool`):**
  - Uses `BelowNormal`-priority background threads to sample terrain elevation, forest/urban cover density, hedgerow penalties, night-vision ratings, and active smoke screens (matching `decompiled/LOSMapCaster.cs`, `LOSMapCasterJobs.cs`, `VisionConsts.cs`).
  - Hardware-adaptive presets (`Auto`, `Low` `128x128` .. `Ultra` `208x208`). Automatically **sleeps at `0%` CPU** when the battle is paused and camera/selection haven't changed.
- **Zero-Pixelation GPU Rendering (`0.42 MB` VRAM):**
  - **3D Vector Contours:** Extracts iso-contours via Marching-Triangles with bicubic smoothing, zoom-adaptive world-space ribbon thickness, solid vs. dashed hard/soft threat coding, and **NATO inward hachure ticks** (note `v2.2.1` fix: avoid double-multiplying vertex alpha with material alpha on `_tickFillMaterial` so inward ticks remain crisp on `Lines+Ticks` 0%-fill mode).
  - **World-Tiled Diagonal Hatching:** Uses a procedural `256x256` repeating texture in world UV coordinates (`~58,000 x 58,000` effective map crispness without multi-megapixel render textures) plus radial camera spotlight falloff (`1,850m` default) so distant 4 km flanks don't glow on the horizon.

---

## 3. Decompiled Reference Guide (`decompiled/`)

Key decompiled *Regiments* (`MainAssembly.dll`) files in `decompiled/` for future modding:
- **Orders & Movement:** `Command.cs`, `CommandStream.cs`, `AbstractMoveOrder.cs`, `AttackMoveCommand.cs`, `AttackMoveOrder.cs`, `PlatoonMovement.cs`, `PlatoonSAMovementController.cs`, `ReverseMoveUserAction.cs`
- **User Actions & Input:** `UserAction.cs`, `InputStateController.cs`, `ContextualMoveUserAction.cs`, `AttackMoveUserAction.cs`, `ControlsSettings.cs`
- **Vision, Sensors & LOS:** `LOSMapCaster.cs`, `LOSMapCasterJobs.cs`, `LOSMapMultiCaster.cs`, `LOSCastResult.cs`, `LOSToolRadialMesh.cs`, `DisplayLOSToolUserAction.cs`, `DisplayRadialLOSUserAction.cs`, `DisplayRangesUserAction.cs`, `BaseSensor.cs`, `PlatoonSensor.cs`, `PlatoonVision.cs`, `VisionConsts.cs`
- **Weapons & Platoon State:** `PlatoonCore.cs`, `PlatoonEvents.cs`, `PlatoonWeaponController.cs`, `PlatoonWeaponQueries.cs`, `UnitWeapon.cs`, `WeaponSystemBase.cs`, `CommandersManager.cs`, `GameQueries.cs`
- **HUD & Command Panel:** `HUDStructure.cs`, `CommandPanel.cs`, `CommandPanelSwitcher.cs`, `CommandButtonController.cs`, `RestrictedButtonController.cs`, `AttackButtonController.cs`, `ReverseButtonController.cs`, `CmdButtonTooltipCaller.cs`, `UILineWithLabel.cs`

---

## 4. Installer & Release Packaging Architecture

### 4.1 Dual Player Install Options
1. **Option A (`RegimentsTacticalOrders_v<ver>_Setup.exe`):**
   - Standalone `.NET Framework 4.7.2` WinForms executable (`~725 KB`, zero external dependencies, inbox on Windows 10/11).
   - Embeds `payload.zip` (`BepInEx 5.4.23.6 win_x64` + `RegimentsTacticalOrders.dll` + `THIRD_PARTY_LICENSES.txt`) as an assembly manifest resource.
   - `GameLocator.cs`: Discovers *Regiments* via Steam Registry -> `libraryfolders.vdf` -> `appmanifest_1109680.acf`, Steam Uninstall Registry, GOG Registry (iterating all subkeys and checking `HasCompleteGameSignature`), and fixed-drive fallbacks. Normalizes accidental selections of `Regiments.exe`, `Regiments_Data\Managed`, or `BepInEx\plugins` up to 3 parent folders.
   - `ModInstallerService.cs`: Refuses modifications if `Regiments.exe` is running; probes write permissions (`asInvoker` manifest, offering 1-click `runas` UAC relaunch via `CliRunner.FormatElevatedArguments` only when `Program Files` blocks writes); clears `ReadOnly` attributes before overwriting; preserves `BepInEx\config\*.cfg` and non-BepInEx `changelog.txt`; verifies exact extracted byte sizes post-install; and on uninstall preserves `BepInEx` whenever any third-party `.dll` exists under `BepInEx\plugins\**` or `BepInEx\patchers\**`.
2. **Option B (`RegimentsTacticalOrders_v<ver>_AllInOne.zip`):**
   - Single `~687 KB` archive built with POSIX forward-slash entry paths (`New-NormalizedZip`) so unzip works identically on Windows and Steam Deck / Linux (`WINEDLLOVERRIDES="winhttp=n,b" %command%`).
3. **Existing BepInEx Update (`RegimentsTacticalOrders_v<ver>_PluginOnly.zip`) + `SHA256SUMS.txt` + `release_notes_v<ver>.md`.**

### 4.2 Everyday Commands

```powershell
# 1. Fast dev build & deploy straight into local Steam Regiments\BepInEx\plugins\
dotnet build RegimentsTacticalOrders.csproj -c Release

# 2. Build entire solution offline without touching local game folder + run unit tests
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe

# 3. Build & smoke-test full distributable Release/ artifacts
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

### 4.3 Version Bumping (1-Line Change)
Update `<ModReleaseVersion>` in `Directory.Build.props` (and `Plugin.PluginVersion` in `Plugin.cs` — `scripts/build-release.ps1` verifies both match and fails fast if out of sync; `ModInstallerService` reads its bundled version directly from Assembly metadata).

### 4.4 Future Public Release Checklist (ONLY When Owner Gives Green Light)
1. Run `powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1` and confirm clean `git status`.
2. Create public GitHub repo & upload release:
   ```powershell
   gh repo create AdamCrusader/RegimentsTacticalOrders --public --source . --remote origin --description "Tactical QoL, 3D Vector NATO Vision & Threat Overlay, Shoot & Scoot, and Hull-Down Firing Crest mod for Regiments" --push
   gh release create v2.2.1 "Release\RegimentsTacticalOrders_v2.2.1_Setup.exe" "Release\RegimentsTacticalOrders_v2.2.1_AllInOne.zip" "Release\RegimentsTacticalOrders_v2.2.1_PluginOnly.zip" "Release\SHA256SUMS.txt" --title "Regiments Tactical Orders & NATO Vision Overlay v2.2.1" --notes-file "Release\release_notes_v2.2.1.md"
   ```
3. Paste `docs/listings/nexusmods.bbcode` (via Nexus *"Add a new game: Regiments"*), `docs/listings/moddb.md` (`moddb.com/games/regiments/mods`), and `docs/listings/steam_guide.bbcode` (Steam Guides -> *Modding or Configuration*) with the 5 screenshots in `docs/images/`.
