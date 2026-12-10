# Regiments Tactical Orders — `v2.3` to `v2.5` Tactical Expansion Design & Implementation Plan (v2 — Hardened Audit Revision)

**Date:** 2026-12-10  
**Baseline Version:** `v2.2.1`  
**Scope:** Categories 1, 2, and 3 (9 Features across Smart Orders, Battle Pacing & Command Alerts, and Cold War Recon & Fire Coordination)  
**Audit Status:** Phase 0 Decompilation Verified (`85+` `MainAssembly.dll` reference files in gitignored `decompiled/`) + All 15 Gameplay, Keybind, Threading, and Engine Lifecycle Audit Fixes Incorporated  
**Code Status:** Design & Implementation Plan Only (Zero C# gameplay code modified yet)

---

## 0. Phase 0 Engine Verification Summary (`MainAssembly.dll` Audit Findings)

Decompiling the exact target classes in `MainAssembly.dll` uncovered five critical engine behaviors that directly shape this v2 architecture:

1. **Vanilla `TimeScalePanel.cs` Off-by-One Desync Bug:**
   - Vanilla `TimeScalePanel` *already* declares `private float[] values = new float[6] { 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f };` and sets `TimeScaleController.active.customTimeScale = values[index]`.
   - **Bug in Vanilla (`TimeScalePanel.cs:15,23`):** `private int index = 2;` points to `0.75f` while `OnEnable()` hardcodes `value.text = "x1.00"` (`1f` is actually `index = 3`!), and Unity scene/prefab serialization can override `values` on the HUD prefab instance. Furthermore, `ControlsSettings.cs` has **zero** keyboard hotkeys for game speed (`TimeScaleUserAction` only handles `Hotkey_Pause`).
2. **TacAid Buy vs. Spawn Hook (`TacAidFactory.cs` + `ArtyTacAidController.cs`):**
   - Player UI purchases call `TacAidFactory.BuyTacAid(TacAidArticleInstance taai, Vector3 position)` -> `taai.CallTacAidAtPoint(commander, position)`, **not** `SpawnTacAidAtPoint`! Hooking `AbstractTacAidController.StartTacAid()` (specifically `ArtyTacAidController.StartTacAid` and `AirStrikeTacAidController.StartTacAid`) catches **100%** of player and friendly Tactical Aids regardless of entry path.
   - `ArtyTacAidController.SpawnProjectiles` spawns shells over `burstCount * (projectilesCount * projectileDelay + burstDelay)` *after* `warmUpTime`, plus ballistic flight time (`ProjectileMover_TAArtyBallistic`). Syncing armor to `warmUpTime` on an HE barrage would walk friendly tanks straight under 15–30 seconds of friendly shells!
3. **`CommandStream.cs` Queue Invariant (`CommandStream.cs:43-51, 67-71`):**
   - `AddCommand(Command)` assigns `command.platoon = platoon` and appends to `commands`, while `OnUpdate()` executes `activeCommand = commands[0]` and calls `commands.RemoveAt(0)` on finish. Never call `commands.Insert(0, ...)` while `state == eState.Executing` (which leaves `command.platoon == null` and causes `RemoveAt(0)` to delete the wrong command!).
4. **Refit & Supply Points Architecture (`PlatoonRefit.cs`, `RefitZone.cs`, `SupplyPointsController.cs`):**
   - `PlatoonRefit` requires `10s` stationary (`actualSpeed < 1f`, `!underFireStatus.isActive`, `!attackingStatus.isActive`) inside `ZoneManager.active.refitZones.FindContainingZone(platoon)`.
   - `RefitZone` is **either** a mobile Supply Platoon (`refitZone.pltSupply != null`, which moves and has finite `TryConsumeRefitPoints`) **or** a static Supply Hub (`GameQueries.activePlayer.supplyPoints.currentSPs`). Off-map `RetreatButtonController` triggers `ePltMode.Retreat` (`RetreatFinalize`), which permanently despawns the `PlatoonCore` into the Regiment pool—so `1D` must **never** trigger off-map `Retreat`.
5. **HUD Visibility & Mid-Battle Serialization (`ToggleGUIUserAction.cs`, `MapLoadingController.cs`):**
   - Pressing `I` (`Hotkey_ToggleGUI`) cycles `ToggleGUIUserAction.currentMode` (`All` -> `None` -> `OnlyWorldGUI`) by disabling `eCameraMarkers.MainUI` / `WorldspaceUI` and setting shader global `_DrawWorldGUI = 0f`. Any mod `IMGUI` (`OnGUI`) or custom world `LineRenderer` must check `ToggleGUIUserAction.active.currentMode` so screenshot mode hides mod UI cleanly.
   - `MainAssembly.dll` has **no mid-battle tactical save serializer** (Operations save only between phases via `GarrisonSave` / `WreckSaveState`), meaning custom `Command` subclasses in `CommandStream` carry **zero** save-corruption risk.

---

## 1. Design Philosophy & Core Guardrails

*Regiments* sits in a sweet spot between arcade RTS and ultra-click-heavy tactical wargames (*Wargame* / *WARNO* / *Steel Division*). Every feature in this expansion follows four hard rules:

1. **Command Agency, Never Autopilot:** Features automate *tedious mechanical babysitting* (re-clicking artillery after every salvo, spamming Spacebar pause every 3 seconds, losing an off-screen flank unit without warning, manually Shift-clicking 7 valley waypoints, remembering which treeline gap a refitted tank platoon came from) while leaving **every tactical decision** 100% in the player's hands.
2. **Strict Fog-of-War Fairness (Zero Map-Hacking):**
   - Masked Move (`1A`), Bounding Overwatch (`1C`), and Single-Enemy Threat Inspector (`3B`) evaluate **only enemies currently spotted by player sensors** (`enemy.IsSpotted()`) and only reveal exact weapon envelopes when `enemy.cachedIsIdentified == true` (`eIdentification.Full`).
   - Counter-Battery & Unspotted ATGM Origin Cones (`3A`) enforce acoustic/ballistic range limits (`<= 2.5 km` for direct-fire plumes, on-map `MapInfo.GetPlayBounds()` check to ignore off-map `ServiceAI` TacAids), **fixed-length (`1,600m`) bearing wedges** (never leaking exact distance!), and **non-collinear re-jittered CEP ellipses** so two salvos can never be ray-extrapolated to a hidden unit's exact coordinates.
3. **Zero HUD Bloat & Zero Keybind Collisions:** Every shortcut is verified against `decompiled/ControlsSettings.cs` (`LeftCtrl` = `Hotkey_CamRotation`, `Mouse2` = `Hotkey_CamRotation2`, `Space` = `Hotkey_Pause`, `R` = `Hotkey_Reverse`, `Q` = `Hotkey_Retreat`, `I` = `Hotkey_ToggleGUI`) so **no mod action ever collides with camera rotation, pause, or vanilla orders**.
4. **Main-Thread Safety & `<0.25 ms` Frame Budget:** Unity Physics/NavMesh APIs (`MapHeightQueries.GetHeightAt`, `PlatoonPathController.TryGetPathTo`) are **strictly called on the main thread only**; background `LowPriorityWorkerPool` threads operate exclusively on pre-baked immutable value-type snapshots with zero per-frame GC allocations.

---

## 2. Unified Control & Conflict-Free UX Map

All shortcuts below were audited against `decompiled/ControlsSettings.cs` and `CommandButtonController.Update()` to guarantee **zero collisions**:

| # | Feature | Category | Conflict-Free Trigger & UX | New HUD Button? |
|---|---|---|---|---|
| **2A** | **Tactical Slow-Mo (`0.25x`–`2.0x`) + Ambush Auto-Slow** | Pacing | Fixes vanilla `TimeScalePanel` `<` / `>` widget + adds **`[`** (slower), **`]`** (faster), and **`\`** (1-key `0.5x <-> 1.0x` Slow-Mo Toggle) + opt-in Ambush Auto-Slow banner | **No** (extends vanilla speed widget) |
| **2B** | **Clickable Crisis & Flank Alert Pills** | Awareness | Max-3 **uGUI** raycast-blocking pills on upper-left HUD; **Left-Click** pill (or press **`` ` `` Backquote / `Home`**) jumps camera to crisis; **Right-Click** pill dismisses (or triggers Refit Return) | **No** (auto-expiring uGUI toast pills) |
| **3B** | **Single-Enemy Threat Inspector** | Recon | **Left-Click any spotted enemy** (`refOnlySelection`, compares vs. `_lastSelectedFriendlyPlatoon`) **or hold `Alt` while hovering an enemy** (compares vs. live selection) | **No** (uses enemy click / `Alt`-hover) |
| **3A** | **Counter-Battery & ATGM Origin Cones** | Recon | Passive NATO cartography layer on terrain + minimap when unspotted on-map artillery or hidden ATGMs fire (toggle in `F8` / `Shift+U` Options) | **No** (overlay layer) |
| **1B** | **Artillery "Fire & Displace" (Auto-Scoot)** | Smart Order | When **all selected platoons are pure indirect artillery**, the **`Y`** slot switches to **`[Y] FIRE & DISPLACE: ON/OFF`** (mixed/hybrid selections keep *Shoot & Scoot*) | **No** (contextual `Y` slot reuse) |
| **1D** | **Resupply & Return to Frontline Post** | Smart Order | **`K` Key** (configurable) **or Right-Click vanilla `Retreat` HUD button** -> disengages safely to nearest active `RefitZone`, refills, and pops Return Pill | **No** (extends vanilla Retreat button + `K`) |
| **1A** | **Covered / Dead-Ground Route ("Masked Move")** | Smart Order | **`J` Key** (configurable) **or Right-Click *Spot & Pull Back (`G`)* HUD button** -> previews green/amber/red masked route; Left-Click issues (`Shift+Click` queues) | **No** (`J` hotkey + Right-Click `G` button) |
| **1C** | **Multi-Platoon Bounding Overwatch** | Smart Order | Select **2+ combat platoons** and press **`Alt + Y`** (or **Right-Click *Shoot & Scoot (`Y`)* HUD button**); `TacticalModButtonBase` guards modifiers so plain `Y` never double-fires | **No** (`Alt+Y` / Right-Click `Y` button) |
| **3C** | **Time-on-Target (TOT) Smoke & Assault Sync** | Fire Coord | Press **`T` Toggle while plotting** `Attack-Move` / `Assault` / `Y` (`⏱ TOT SYNC: ARMED`), **or `Alt + Left-Click`** within `300m` of an active friendly strike marker | **No** (in-mode `T` toggle / `Alt`-snap) |

> **Modifier Guard Fix (`CommandPanelInjector.cs`):** Update `TacticalModButtonBase.Update()` (and prefix vanilla `CommandButtonController.Update()` only when a mod chord is active) so pressing `Alt + Y` never invokes plain `Y`, and **never** use `LeftCtrl + MouseMove` (reserved by vanilla `Hotkey_CamRotation`).

---

## 3. Detailed Feature Plans & Hardened Technical Specifications

---

### Feature 2A: Tactical Slow-Mo (`0.25x` / `0.5x` / `0.75x`), Speed Hotkeys & Ambush Auto-Slow

#### 1. Feature & UX Specification
- **Vanilla `TimeScalePanel` Bugfix & Prefab Verification:**
  - Ensures the runtime `TimeScalePanel` speed ladder always contains **`0.25x` (optional via config, default `0.50x` floor) -> `0.50x` -> `0.75x` -> `1.00x` -> `1.50x` -> `2.00x`**, and fixes vanilla's `index = 2` off-by-one bug so `index` is synchronized to `1.00x` (`TimeScaleController.active.customTimeScale == 1f`) at battle start—eliminating the vanilla bug where clicking `<` from `"x1.00"` jumped straight to `0.50x` or desynced the label!
- **Missing Keyboard Speed Controls (New to *Regiments*):**
  - **`[`** (`KeyCode.LeftBracket`): Step speed down one notch.
  - **`]`** (`KeyCode.RightBracket`): Step speed up one notch.
  - **`\`** (`KeyCode.Backslash`): **1-Key Tactical Slow-Mo Toggle** — instantly toggles between `0.50x` (configurable `0.50x` or `0.75x`) and your normal cruising speed (`1.00x`), while leaving `Space` (`PauseManager`) untouched.
- **Smart Auto-Slow ("Ambush Reflex" — Opt-In, Default `OFF`):**
  - When enabled in `F8` Options and playing unpaused at `customTimeScale >= 1.0f`, if an **off-screen** friendly platoon suffers **Side/Rear armor penetration**, **ATGM impact**, **Unit Loss**, or enters **Panic**, sets `customTimeScale` via `TimeScalePanel` to `0.50x` for **`6.0s` of real wall-clock time (`Time.unscaledTime`)** with a top toast: `⏱ AUTO-SLOW (0.50x): 2/T-72M1 ambushed on flank`.
  - **Pause & Input Guards:** Never overrides `PauseManager.active.isPaused == true` (if the player slams `Space` during auto-slow, the game stays paused; unpausing restores the player's pre-ambush `customTimeScale` cleanly), only runs hotkey checks when `InputStateController.active.isNormal`, and enforces a **`12s` real-time cooldown** (`Time.unscaledTime`).

#### 2. Technical Architecture & Verified `MainAssembly.dll` Hooks
- **Verified Classes:** `decompiled/TimeScalePanel.cs`, `decompiled/TimeScaleController.cs`, `decompiled/PauseManager.cs`, `decompiled/TimeScaleUserAction.cs`.
  - `TimeScaleController.active.customTimeScale` controls `Time.timeScale` whenever `!PauseManager.active.isPaused`, and `PauseManager.Pause()` / `Unpause()` automatically restores `TimeScaleController.active.customTimeScale`!
  - **`[HarmonyPatch(typeof(TimeScalePanel), "OnEnable")]` (Postfix):**
    - Validates/replaces `___values` (`float[]`) on the live MonoBehaviour instance (`{ 0.5f, 0.75f, 1f, 1.5f, 2f }` by default, or `{ 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f }` if `IncludeQuarterSpeed` is enabled), sets `___index = Array.IndexOf(___values, 1f)`, and syncs `___value.text = $"x{___values[___index]:0.00}"`.
  - **Manual Override Cancellation:** Hooking `TimeScalePanel.ChangeTimeScale` (`Prefix`/`Postfix`) detects any manual player click on `<` / `>` (or `[` / `]`) during an active Auto-Slow window and immediately cancels the auto-restore timer so the player's manual choice wins.

---

### Feature 2B: Clickable Crisis & Flank Alert Pills (uGUI Raycast-Safe)

#### 1. Feature & UX Specification
- **Visual Design:** Up to **3 compact NATO-styled uGUI pills** (`250x34 px`) anchored on the upper-left HUD Canvas (`HUDStructure`), auto-fading after `7.0s` (`Time.unscaledDeltaTime`, so pills remain readable and clickable even while paused!):
  - **Red Pill (`⚠ FLANK / ATGM` or `☠ UNIT LOST`):** Off-screen player platoon taking side/rear penetration, guided ATGM hit, or vehicle/squad death (`⚠ 2/T-72M1: Flank Hit!`).
  - **Amber Pill (`⚡ PANIC` or `⛽ BINGO AMMO`):** Player platoon crossing into `eSupressionState.Panic` (`PlatoonSuppression.cs:81`) or firing `PlatoonAmmo.OnAmmoCritical` (`PlatoonAmmo.cs:156`).
  - **Green/Cyan Pill (`✓ REFIT COMPLETE`):** Player platoon at a `RefitZone` reaching `IsRefitComplete()` (`✓ 1/M1A1 Refitted — [R-Click] Return to Post`).
- **Safe, Leak-Free Interaction:**
  - Built as real **Unity uGUI (`CanvasRenderer` + `Image` + `Button` + `IPointerClickHandler`)** children inside the `MainUI` Canvas—**never raw `OnGUI` rects**—so `EventSystem.current.IsPointerOverGameObject()` automatically blocks battlefield raycasts! Clicking a Crisis Pill will **never** accidentally issue a `Move` order onto the terrain behind the pill.
  - **Left-Click on Pill (or press `` ` `` Backquote / `Home`):** Centers camera via `RegimentsCameraController.active.CenterCameraOnPos(plt.cachedPosition)` and selects the platoon (`Shift + Left-Click` centers camera *without* dropping your current unit selection).
  - **Right-Click on Pill:** Dismisses immediately (or, if the pill has an attached `SavedPostRecord` from `1D`, dispatches the refitted platoon back to its frontline post!).
  - **HUD Visibility Sync:** Automatically hides with `MainUI` camera when `ToggleGUIUserAction.active.currentMode != eGUIToggleModes.All` (`I` key).

#### 2. Technical Architecture & Verified `MainAssembly.dll` Hooks
- Driven by `TacticalEventBus` hooks on:
  - `[HarmonyPatch(typeof(PlatoonDamage), "ReceiveDamage")]` (`decompiled/PlatoonDamage.cs:29`) — inspects `ProjectileQueries.DetermineHitDirection(plt, hitData.direction)` (`Side`/`Rear`), `dmgData.didPenetrate`, and `assignment.projectile.values` (`isGuided` / ATGM).
  - `PlatoonEvents.UnitRemoved` (`decompiled/PlatoonAmmo.cs:49`) — detects `uded != null && uded.loss.platoon.isPlayerPlatoon`.
  - `[HarmonyPatch(typeof(PlatoonSuppression), "SupressedToPanic")]` (`decompiled/PlatoonSuppression.cs:81`) & `[HarmonyPatch(typeof(PlatoonAmmo), "OnAmmoCritical")]` (`decompiled/PlatoonAmmo.cs:156`).
- **Frustum Check & Cooldown:** Combat alerts only trigger if `Camera.main.WorldToViewportPoint(plt.cachedPosition)` is outside `[0.08..0.92, 0.12..0.88]`; `15s` `unscaledTime` cooldown per `(platoonId, CrisisCategory)` prevents autocannon bursts from spamming pills.

---

### Feature 3B: Single-Enemy Threat Inspector

#### 1. Feature & UX Specification
- **Two Seamless Inspection Modes (Solving the Selection-Clear Problem):**
  - *Engine Fact (`PlatoonCore.cs:199`):* Left-clicking a spotted enemy sets `GameQueries.activePlayer.refOnlySelection = enemyPlatoon` and **clears** `activePlayer.selection`.
  - **Mode A — `Alt + Hover` Enemy Platoon (While Your Friendly Platoon Is Selected):** Keeps your friendly platoon selected and draws the hovered enemy's isolated 3D weapon envelopes + a live matchup pill comparing **your currently selected platoon** against that enemy!
  - **Mode B — Left-Click Spotted Enemy (`refOnlySelection`):** Locks the 3D weapon envelopes onto that clicked enemy while you pan around the terrain, and compares its ranges against **`_lastSelectedFriendlyPlatoon`** (explicitly labeled: `vs. last selected 1/M1A1: +150m Gun | -350m ATGM`) until you click empty ground or select another unit.
- **3D Isolated Envelopes (Terrain-LOS Masked):**
  - **Solid Red Ring:** Max Direct-Fire Gun Kill-Zone (terrain & forest LOS-masked).
  - **Dashed Magenta-Red Ring (+ Min-Range Inner Ring):** ATGM Envelope (e.g., `2,600m` max / `100m–300m` minimum arming dead-zone!).
  - **Cyan-Red Dashed Ring:** Anti-Helicopter / AA Envelope evaluated at helicopter altitude (`GLOBALS` helo height) whenever the enemy carries AA weapons (Shilka, Tunguska, Strela, Gepard).
- **Strict Fog-of-War Rule:**
  - Requires `enemy.IsSpotted() == true`.
  - If `enemy.cachedIsIdentified == false` (`?` unidentified contact), draws **zero weapon rings and zero unit names**—displaying only `[? UNIDENTIFIED CONTACT — Move Recon closer to ID weapons]`.

#### 2. Technical Architecture & Verified `MainAssembly.dll` Hooks
- **Polar Radial Raycast Solver (`< 0.15 ms`):** Instead of a 2D cartesian grid, uses the same **polar radial ray-march (`180` azimuths x radial steps)** pattern as vanilla `LOSToolRadialMesh.cs` against our cached main-thread terrain/cover array, producing smooth closed `LineRenderer` rings in `< 0.15 ms` on a worker thread and caching the mesh until `enemy.cachedPositionXZ` moves `> 8m`.
- Respects `ToggleGUIUserAction.active.currentMode != eGUIToggleModes.None` (`_DrawWorldGUI`).

---

### Feature 3A: Counter-Battery & Unspotted ATGM Origin Bearing Cones ("Sound & Flash Fixing")

#### 1. Feature & UX Specification
- **Case 1 — Unspotted On-Map Enemy Artillery / Mortar / MLRS Salvos:**
  - When an unspotted **on-map** enemy indirect-fire platoon fires `>= 3` rounds in a salvo, fades in a NATO dashed orange-red **Probable Artillery Origin Ellipse** (`~450m x 320m` CEP initially) on the 3D terrain (`[? ARTY ORIGIN • ±380m]`).
  - If the battery stays put and fires subsequent salvos, the uncertainty radius tightens (`450m -> 280m -> 175m` floor), fading out `45s` after its last shot.
- **Case 2 — Unspotted Hidden ATGM / Direct-Fire Ambush on a Friendly Platoon:**
  - When an unspotted enemy within **`<= 2,500m`** fires a guided ATGM or heavy direct-fire cannon (`reload >= 1.5s`) at a player platoon (or within `800m` of a friendly Recon sensor), draws a `4.5s` fading **directional smoke-trail bearing wedge (`±8°` angular sector)** pointing back along the incoming azimuth.

#### 2. Anti-Map-Hack Hardening (Audit Fixes)
1. **Fixed-Length Bearing Wedges (Zero Range Leak):** Direct-fire / ATGM bearing wedges **always render at a fixed visual length of `1,600m`** (fading to `0` alpha over the outer `400m`)—**never** `dist + 200m`, which would allow a player to read the exact distance to the hidden ATGM team from the tip of the cone!
2. **Non-Collinear Re-Jittered Salvo Ellipses (Zero Ray-Extrapolation):** On Salvo `k`, the displayed ellipse center is sampled independently from a 2D uniform disk inside `0.65 * CEP_k` around `trueOrigin` using a fresh per-salvo hash (`Hash(platoonId, salvoIndex)`), **never** shrinking collinearly along a single vector toward `trueOrigin`. `trueOrigin` never leaves internal memory and always remains inside the drawn ellipse, while drawing a line through Salvo 1's center and Salvo 2's center points in a random direction!
3. **Off-Map TacAid Exclusion:** Checks `shooterPlatoon != null && MapInfo.GetPlayBounds().Contains(shooterPlatoon.cachedPosition)` so off-map AI Tactical Aid spawns (`ArtyTacAidController.GetSpawnPosition` at `spawnOffset = 750m`) never generate fake counter-battery circles in empty off-map borderlands.
4. **Zero-Overhead Hot-Path Guard in `WeaponShotHook`:** The very first line of our `ProjectileSpawnedHandler` postfix checks:
   ```csharp
   if (!weapon.isIndirect && !projValues.isGuided && weapon.reloadTime < 1.5f) return;
   ```
   skipping 95%+ of machine-gun, rifle, and autocannon rounds in **`< 15 ns`** with zero allocations.

---

### Feature 1B: Artillery "Fire & Displace" (Context-Sensitive `[Y]` Auto-Scoot)

#### 1. Feature & UX Specification
- **Strict Selection Gating on the `[Y]` HUD Button:**
  - Switches the `[Y]` mod button to **`[Y] FIRE & DISPLACE: ON / OFF`** (updating both `TacticalIconFactory` icon and `CmdButtonTooltipCaller` localized tooltip dynamically on selection change) **only when 100% of currently selected platoons are pure indirect-fire units** (SPGs, MLRS, mortar carriers).
  - **Mixed selections** (e.g. Tanks + Mortars) and **hybrid direct/indirect vehicles** (e.g. `2S9 Nona` / direct-fire assault guns) keep standard **`[Y]` Shoot & Scoot** so direct-fire behavior is never lost.
  - **Towed Artillery Guard:** Defaults to **`OFF`** for `platoon.parameters.isTowed == true` (preventing a 35-second pack/unpack paralysis loop on towed howitzers unless explicitly toggled `ON` by the player).
- **Execution & Battery Anchor Rules:**
  1. When toggled `ON` (or whenever the player manually issues a normal `MoveCommand` that finishes at a new battery position!), updates `anchorPos = platoon.cachedPositionXZ`.
  2. When `ArtilleryAttackCommand` finishes (`platoon.events.CommandExecutionFinish`), checks `platoon.ai.commandStream.commands.Count == 0` (respecting any player `Shift`-queued strike or move!).
  3. Waits a **`1.8s` post-salvo settle grace timer** (so turret traverse / MLRS tube settle finishes cleanly and the player can cancel if desired), then picks a displacement point `240m–330m` from the vacated firing spot and `<= 400m` from `anchorPos`.
  4. **Supply & Rear-Bias Scoring:** Candidate points are scored on the main thread via `platoon.path.IsReachable(pt)` (`decompiled/PlatoonPathController.cs:23`):
     - **+50 bonus** if `ZoneManager.active.refitZones.FindContainingZone(pt)` matches the battery's current `RefitZone` (so batteries parked next to a Supply Hub stay inside the supply radius if the zone is wide enough, or orbit right along its safe rim!).
     - **Rearward bias** toward the friendly `SpawnZone` direction (`ZoneManager.active.spawnZones`) and **hard reject** on any cell inside spotted enemy direct-fire LOS or steep slopes.

---

### Feature 1A: Covered / Dead-Ground Route Plotter ("Masked Move")

#### 1. Feature & UX Specification
- **Conflict-Free Controls:**
  - Select 1+ friendly platoons and press **`J`** (configurable) **or Right-Click the *Spot & Pull Back (`G`)* HUD button** to enter `MaskedMoveUserAction`.
  - **Live Multi-Segment Preview:** As you move the cursor, renders a 2–6 waypoint path color-coded by exposure:
    - **Cyan-Green:** Terrain dead-ground / reverse-slope masked from all spotted enemies.
    - **Amber Dashed:** Concealed inside forest/urban cover (`stealth` masked, but terrain LOS exists).
    - **Red Warning:** Unavoidable open exposure crossing a spotted enemy's sightline/kill-zone (`✓ 100% MASKED (+380m)` or `⚠ 160m EXPOSED CROSSING`).
  - **Order Modifiers Inside Mode:**
    - **Left-Click:** Issue Masked Move (`MoveCommand` chain).
    - **`Shift + Left-Click`:** Append Masked Move chain from the platoon's **final queued waypoint** (`additiveCommand = true`).
    - **Hold `Alt` at Click:** Use `AttackMoveCommand` (combat posture) instead of pure `MoveCommand` on each leg.

#### 2. Thread-Safe Architecture & Multi-Platoon Handling (Audit Fixes)
1. **Strict Main-Thread Unity API Isolation:**
   - **Never** call `MapHeightQueries.GetHeightAt` (`Physics.Raycast`) or `PlatoonPathController.TryGetPathTo` (`UNavPathfinder`) from `LowPriorityWorkerPool`!
   - On `MapLoadingController.ScenePostSetUp` (`decompiled/MapLoadingController.cs:33`), bake a lightweight **`128x128` Static Terrain & Nav Passability Snapshot** (`64 KB`: elevation `float`, cover byte, slope/water impassable bit probed via `UNavPathfinder` on the main thread across `2` startup frames).
2. **On-Demand Domain-Matched Headless Threat Pass:**
   - Works **even when `TacticalVisionOverlay` is `Off`**! Entering `MaskedMoveUserAction` triggers an on-demand headless `128x128` enemy threat/LOS pass matched to the selected unit's domain (**Ground altitude `+2.2m`** for vehicles/infantry vs. **Helicopter hover altitude** if `parameters.isHelicopter == true`, so helicopters don't route around tank obstacles while ignoring AA envelopes!).
3. **Worker A\* + Main-Thread `UNav` Verification:**
   - Pre-allocated 8-neighbor A\* + Douglas-Peucker string-pulling runs on `LowPriorityWorkerPool` (`~0.35 ms` at `12 Hz`), capping max detour at `<= 1.85x` Euclidean distance.
   - Back on the main thread, before rendering/issuing, validates the `2–6` simplified waypoints with `platoon.path.TryGetPathTo` (`decompiled/PlatoonPathController.cs:29`) so bridges, rivers, and steep cliffs are 100% passable to *Regiments*' native `UNavPathfinder`.
   - For **multi-platoon selections** (excluding `platoon.isSlave` company sub-elements), solves the centerline path for the selection's center of mass and fans out the final waypoint destinations using `new GroupDestinationMaker().GetDestinations(...)` (`decompiled/GroupDestinationMaker.cs:55`) so 3 tank platoons never stack onto a single pixel!

---

### Feature 1D: Resupply & Return to Frontline Post

#### 1. Feature & UX Specification
- **Conflict-Free Trigger:**
  - Press **`K`** (configurable) **or Right-Click the vanilla `RetreatButtonController` HUD button** (`IPointerClickHandler` catching `PointerEventData.InputButton.Right` — never triggering vanilla Left-Click / `Q` off-map evacuation!).
- **5 Hardened Safety Guards (Audit Fixes):**
  1. **Never Triggers Off-Map Evacuation:** Checks `ZoneManager.active.refitZones` (`decompiled/RefitZone.cs:29`). If **no** friendly `RefitZone` exists on the map, displays an amber HUD warning (`⚠ No active Supply Zone on map — deploy a Supply Truck first`) and **aborts** rather than despawning the platoon off-map!
  2. **Supply Points Dry Check:** Checks `refitZone.pltSupply` remaining capacity or `GameQueries.activePlayer.supplyPoints.currentSPs` (`decompiled/SupplyPointsController.cs:12`). If supply points are `<= 5`, warns `⚠ Supply Points depleted (0 SP) — refit will wait on SP income`.
  3. **Entrenchment Guard:** If `platoon.trench.state == eTrenchState.Prepared` (`decompiled/PlatoonDamage.cs:165`), requires a confirmation double-tap within `2.0s` (`⚠ Platoon is entrenched — press [K] / Right-Click again to leave trench & resupply`).
  4. **Auto-Mount Dismounted Mech Infantry & Threat-Safe Disengagement:**
     - Saves `SavedPostRecord { platoonId, pos, rot, fireMode, wasDismounted }`.
     - Reverses the first `180m` out of direct enemy LOS.
     - If `platoon.parameters.hasInfantry` and currently dismounted (`platoon.modes.currentMode == ePltMode.Special`), sets `MoveCommandParams.doMounted = true` so infantry mount their IFVs/APCs instead of walking `1.5 km` on foot at `12 km/h`!
     - Routes around spotted enemy kill-zones (`TacticalPathfinder` coarse 2-waypoint skirt) until `> 600m` clear of spotted enemies before switching to road `FastMove` (`ePathfindingMode.Road`).
  5. **Moving Supply Truck Tracking (`1 Hz`):** If the target `RefitZone` belongs to a mobile Supply Platoon (`targetZone.pltSupply != null`) and that truck moves `> 80m` while our platoon is inbound (or is destroyed), automatically repaths to the truck's updated position (or next nearest `RefitZone`).
- **Refit Completion & Safe Return:**
  - Once `platoon.refit.IsRefitComplete(0.99f, 0.99f)` (`decompiled/PlatoonRefit.cs:42`) returns `true`:
  - **Default (`Confirm Pill`):** Pops a green uGUI Crisis Pill (`✓ 1/T-72M1 Refitted — [Right-Click] Return to Saved Post` — or warns `⚠ Enemy spotted near Saved Post!` if threat grid shows enemy presence within `300m` of `SavedPostRecord.pos`).
  - **Return Leg:** Fast-moves to `250m` behind `SavedPostRecord.pos`, switches to `AttackMove` (re-dismounting infantry if `wasDismounted`) into the exact hull-down post and facing rotation!

---

### Feature 1C: Multi-Platoon Bounding Overwatch (Leapfrog Advance)

#### 1. Feature & UX Specification
- **Controls:**
  - Select **2 or more non-slave combat platoons** (`!plt.isSlave`, ignoring artillery/supply trucks) and press **`Alt + Y`** (or **Right-Click the *Shoot & Scoot (`Y`)* HUD button**), then click the target objective.
- **How `2+` Platoon Leapfrog Works (Audit Fixes):**
  1. **Supports `2, 3, 4+` Platoons Cleanly:** Partitions selected combat platoons into **Element A** and **Element B** (e.g. `3` platoons -> `2` bounding + `1` long-range tank/ATGM overwatch; `4` platoons -> `2 + 2`), using `GroupDestinationMaker` (`decompiled/GroupDestinationMaker.cs:55`) lateral spacing (`110m–150m`) within each element so units never stack on a single artillery target.
  2. **Dual Crest Solver (Enemy-Relative + Topographic Fallback):**
     - Divides the axis into `350m–500m` bounds.
     - If spotted enemies exist ahead within `3,200m`, snaps bound halts to `TacticalMath.FindKeyholeCrestAlongOrderRay` hull-down firing crests.
     - **If NO enemies are spotted ahead yet** (advancing into fog-of-war!), uses a new **Topographic Crest & Treeline Solver** (`TacticalMath.FindTopographicOverwatchPoint`) that scores local elevation ridges (with forward sightline `>= 900m` along the advance vector) and forest/urban forward edges so bounds still snap to real military cover rather than stopping in open valley bottoms!
  3. **Combat & Suppression Freeze Guard:**
     - Before swapping roles (`Overwatch -> Bound`), checks both elements: if **either** element is currently suppressed (`suppression.currentState >= eSupressionState.Supressed`, `decompiled/PlatoonSuppression.cs:29`) or actively exchanging direct fire (`status.underFireStatus.isActive || status.attackingStatus.isActive`), **freezes the bound advance** so the stationary overwatch element keeps firing with full stationary accuracy until the threat is suppressed/destroyed (or the player intervenes)!
  4. **Instant Manual Override:** Any manual player order on any participating platoon fires `PlatoonEventsController.CommandsCleared` and cleanly dissolves the `BoundingSession` without stranding its partner.

---

### Feature 3C: Time-on-Target (TOT) Smoke & Assault Synchronization

#### 1. Feature & UX Specification
- **Conflict-Free Controls (Zero `Ctrl` Camera-Rotation Conflict):**
  1. Call in any friendly **Tactical Aid strike** (Smoke, HE Artillery, Cluster, Air Strike) or on-map **`ArtilleryAttackOrder`**.
  2. Select 1+ assault platoons (`300m–1,500m` away) and enter `Attack-Move` (`F` / `E`), `Assault`, or `Shoot & Scoot` (`Y`).
  3. **Arm TOT Sync** either by pressing **`T`** while aiming (`⏱ TOT SYNC: ARMED` badge on cursor, automatically locking onto the nearest active friendly strike within `450m` of your clicked destination) **or** holding **`Alt` while clicking within `300m`** of an active strike's 3D `TacAidTargetVisuals` ring.
  4. Supports **`Shift`-queued waypoints**: if `Shift` is held (`additiveCommand = true`), measures travel distance from the platoon's **last queued waypoint position**, not its current position!

#### 2. Strike-Type Friendly-Fire Protection & Real Path Travel Math (Audit Fixes)
Decompiling `ArtyTacAidController.cs:138-155` and `AirStrikeTacAidParameters.cs:25` proved that Smoke and HE strikes require **two distinct TOT synchronization formulas** so we never march friendly troops under our own shells:

1. **Smoke Barrage (`(parameters.AIFlags & eTA_AIFlags.Smoke) != 0` or `prepType == eTAPrepType.PrepSmoke`):**
   - **Goal:** Cross the open kill-zone *under cover of freshly bloomed smoke*.
   - **`T_targetArrival`:** `T_firstShellImpact + 4.0s` (allowing `TacAidSmokeColliderController` LOS-blocking colliders to bloom).
   - **Sync Point:** Entry into the last `250m` exposed approach before the smoke screen center.
2. **Lethal HE / Cluster / Air Strike (`ArtyTacAidParameters` without `Smoke` flag, `AirStrikeTacAidParameters`, or on-map HE `ArtilleryAttackOrder`):**
   - **Goal:** Hit the stunned/panicked enemy *2 seconds after the last friendly bomb/shell explodes*—**never** while shells are still falling!
   - **`T_salvoDuration` Calculation (`ArtyTacAidController.cs:144-153`):**
     $$\text{T\_salvoEnd} = \text{warmUpTime} + \max_{r}\Big(r.\text{burstCount} \times (r.\text{projectilesCount} \times r.\text{projectileDelay} + r.\text{burstDelay})\Big) + \text{T\_ballisticFlight}$$
   - **`T_targetArrival`:** `T_salvoEnd + 2.0s` at the **Blast Safe Line** (`strikePos` minus `affectedArea + 120m` safety standoff along the approach path!). Even if `T_travel > T_firstImpact`, `WaitForTotCommand` holds the platoon short/at departure so it **never crosses inside `affectedArea + 120m` before `T_salvoEnd + 2.0s`**.
3. **True Path Polyline Travel-Time Estimator:**
   - Computes real path length $L = \sum \|\mathbf{p}_{i+1} - \mathbf{p}_i\|$ from `platoon.path.TryGetPathTo(syncPoint, out path)` (`decompiled/PlatoonPathController.cs:29`) on the main thread (never straight-line Euclidean distance across rivers/woods!).
   - Uses actual mode-adjusted speed (checking dismounted `ePltMode.Special` vs. mounted vehicle speed + off-road terrain factor $\approx 0.78$) so mixed T-72 + BMP-2 platoons stagger their departure countdowns and hit the objective line simultaneously!
4. **Safe `CommandStream.AddCommand` Enqueueing:**
   - Inside `Order.IssueToPlatoon(PlatoonCore platoon)` (after `base.IssueToPlatoon` clears non-additive streams), calls:
     ```csharp
     if (holdSeconds > 0.25f)
         platoon.ai.AddCommand(new WaitForTotCommand(strikeId, holdSeconds, syncLabel));
     platoon.ai.AddCommand(assaultOrMoveCommand);
     ```
   - Zero `commands.Insert(0, ...)` mutation; `WaitForTotCommand.platoon` is properly initialized by `CommandStream.AddCommand` (`decompiled/CommandStream.cs:67`).

---

## 4. Shared Technical Infrastructure, Lifecycle & Performance Budget

```text
RegimentsTacticalOrders/
├── Core/
│   ├── TacticalEventBus.cs          # Scene-lifecycle-safe hub over PlatoonEvents, PlatoonDamage, PlatoonAmmo, AbstractTacAidController
│   └── TacticalThreatGridView.cs    # Main-thread static terrain/UNav bake + domain-matched (Ground/Helo) 128x128 threat snapshot
├── Pacing/
│   ├── TacticalTimeController.cs    # Feature 2A: TimeScalePanel index=2 bugfix, [ / ] / \ hotkeys, unscaledTime Ambush Auto-Slow
│   └── TacticalCrisisAlertsHUD.cs   # Feature 2B: uGUI raycast-blocking crisis pills, camera jump, ToggleGUIUserAction sync
├── Recon/
│   ├── EnemyThreatInspector.cs      # Feature 3B: Polar-radial single-enemy 3D Gun/ATGM/AA envelopes + _lastSelectedFriendly cache
│   └── AcousticBearingTracker.cs    # Feature 3A: Non-collinear CEP artillery ellipses + fixed-1600m ATGM wedges + <15ns shot filter
└── Orders/
    ├── TacticalPathfinder.cs        # Feature 1A: Worker 128x128 A* + main-thread TryGetPathTo & GroupDestinationMaker spread
    ├── FireAndDisplaceManager.cs    # Feature 1B: Pure-artillery [Y] context switch, 1.8s grace, RefitZone/rearward anchor scoring
    ├── BoundingOverwatchSession.cs  # Feature 1C: 2+ platoon TeamA/TeamB leapfrog, topographic fallback, suppression freeze guard
    ├── RefitRotationManager.cs      # Feature 1D: Saved post, auto-mount, threat-safe route, 1Hz mobile truck tracking, SP/trench guards
    └── TotSyncCommand.cs            # Feature 3C: StartTacAid registry, Smoke vs HE salvo-end safety math, WaitForTotCommand
```

### Scene Lifecycle & Memory-Leak Hardening (`TacticalEventBus.cs`)
- **`PlatoonEvents.Awake` Re-Subscription:** Because `PlatoonEvents.Awake()` reallocates all static `EventList<...>` fields when a new battle initializes, `TacticalEventBus` hooks `[HarmonyPatch(typeof(PlatoonEvents), "Awake")]` (`Postfix`) to attach its static handlers cleanly once per battle.
- **Deterministic Teardown:** Hooks `MapLoadingController.SceneUnloading` (`decompiled/MapLoadingController.cs:36`) and `PlatoonEvents.PlatoonRemoved` to purge every static dictionary (`ActiveStrikesRegistry`, `FireAndDisplaceRegistry`, `BoundingSession`, `RefitRotationManager`, `AcousticBearingTracker`, `_lastSelectedFriendlyPlatoon`) so restarting a skirmish or advancing across multi-phase Operations leaks **zero** stale `PlatoonCore` references.
- **HUD Toggle Compliance:** Every custom uGUI element, `OnGUI` options window, and world-space `LineRenderer` checks `ToggleGUIUserAction.active?.currentMode` (`All` / `OnlyWorldGUI` / `None`) so pressing `I` for clean screenshots hides all mod UI alongside vanilla UI.

### Strict Performance & Memory Budget
| Subsystem | CPU Cost (Main Thread) | Worker Thread Cost | Extra RAM / VRAM |
|---|---|---|---|
| Slow-Mo + uGUI Crisis Pills (`2A`, `2B`) | `< 0.04 ms/frame` (event-driven, uGUI canvas) | `0 ms` | `< 32 KB` |
| Polar Enemy Inspector + Bearing Cones (`3A`, `3B`) | `< 0.06 ms/frame` (`<15 ns` MG shot skip) | `~0.15 ms` polar LOS when inspected enemy moves | `< 64 KB` |
| Masked Move A\* + `UNav` Validation (`1A`) | `< 0.05 ms/frame` (2–6 pt `TryGetPathTo` check) | `~0.35 ms` at `12 Hz` *only while aiming `J`* | `~128 KB` (static bake + A\* buffers) |
| Fire & Displace + Refit + TOT + Bounding (`1B–1D`, `3C`) | `< 0.05 ms/frame` (native `CommandStream` tick) | `0 ms` | `< 48 KB` |
| **Total Expansion Overhead (`v2.3–v2.5`)** | **`< 0.20 ms/frame` (`0` GC allocs/frame)** | **On-demand only (`0%` when paused)** | **`< 0.28 MB` total** |

---

## 5. Phased Implementation Roadmap (`v2.3` -> `v2.4` -> `v2.5`)

### Milestone 1 — `v2.3.0`: Command Pacing, Battlefield Awareness, Artillery Survival & Threat Inspection
*Immediate every-battle impact with zero multi-waypoint pathing complexity.*
1. **Core:** `TacticalEventBus.cs` (`PlatoonEvents.Awake` + `MapLoadingController.SceneUnloading` lifecycle, `ToggleGUIUserAction` visibility helper, modifier-key guard on `TacticalModButtonBase`).
2. **Feature 2A (`TacticalTimeController.cs`):** Fix vanilla `TimeScalePanel` `index = 2` desync bug, verify `{ 0.5x, 0.75x, 1.0x, 1.5x, 2.0x }` (optional `0.25x`), add `[` / `]` / `\` speed hotkeys, and opt-in `Time.unscaledTime` Ambush Auto-Slow respecting `PauseManager`.
3. **Feature 2B (`TacticalCrisisAlertsHUD.cs`):** uGUI raycast-blocking off-screen Crisis Pills (Flank/ATGM penetration, Unit Lost, Panic, Critical Ammo, Refit Complete) + Left-Click / `` ` `` camera jump.
4. **Feature 1B (`FireAndDisplaceManager.cs`):** Pure-indirect selection switch on `[Y]` (*Fire & Displace ON/OFF*, default `OFF` for `isTowed`), `1.8s` post-salvo settle grace, `RefitZone`-preserving & rearward-biased displacement around `anchorPos`.
5. **Feature 3B (`EnemyThreatInspector.cs`):** Polar-radial 3D Gun / ATGM / Helo-AA envelopes on enemy click (`refOnlySelection` vs. `_lastSelectedFriendlyPlatoon`) and `Alt + Hover` (vs. live selection), respecting `cachedIsIdentified`.

### Milestone 2 — `v2.4.0`: Terrain-Smart Maneuver & Safe Logistics Rotation
*Turns the terrain/threat snapshot into 1-click defilade routing and safe frontline rotation.*
1. **Core:** `TacticalThreatGridView.cs` (2-frame startup main-thread height/water/`UNav` bake + on-demand Ground vs. Helo headless threat evaluation even when `TacticalVisionOverlay` is `Off`).
2. **Feature 1A (`TacticalPathfinder.cs`):** Masked Move (`J` or Right-Click `G` button) with `128x128` worker A\*, `<= 1.85x` detour cap, main-thread `TryGetPathTo` validation, `GroupDestinationMaker` multi-platoon spread, and `Shift`/`Alt` support.
3. **Feature 1D (`RefitRotationManager.cs`):** Resupply & Return (`K` or Right-Click `Retreat` button) with zero off-map retreat risk, SP/entrenchment checks, `doMounted = true` mech-infantry auto-mount, threat-avoiding disengagement, `1 Hz` moving Supply Truck tracking, and Confirm/Auto Return Pill.

### Milestone 3 — `v2.5.0`: Combined-Arms Synchronization & Cold War Recon Intelligence
*Peak Cold War combined-arms depth—acoustic/flash bearing fixes, TOT fire-and-maneuver, and multi-platoon leapfrogging.*
1. **Feature 3A (`AcousticBearingTracker.cs`):** `<15 ns` filtered `WeaponShotHook` salvo clustering, `MapInfo.GetPlayBounds()` on-map check, non-collinear re-jittered CEP artillery ellipses, and fixed-`1,600m` incoming ATGM smoke-trail bearing wedges.
2. **Feature 3C (`TotSyncCommand.cs`):** `AbstractTacAidController.StartTacAid` + `ArtilleryAttackOrder` strike registry, `T` in-mode toggle / `Alt`-snap, split Smoke (`T_firstImpact + 4s`) vs. HE/Air (`T_salvoEnd + 2s` outside blast radius) friendly-fire protection, polyline `TryGetPathTo` travel math, and `CommandStream.AddCommand(WaitForTotCommand)`.
3. **Feature 1C (`BoundingOverwatchSession.cs`):** `2+` platoon (`TeamA` / `TeamB` + `GroupDestinationMaker`) leapfrog on `Alt + Y` / Right-Click `Y`, dual enemy-crest + topographic-ridge solver, and suppression/active-combat freeze guard.

---

## 6. Risk Matrix & Audit Verification Checklist

| # | Audit Risk Identified | Hardened v2 Resolution |
|---|---|---|
| 1 | `Ctrl` / `Space` / `Mouse2` / `Alt+Y` keybind collisions | Zero `Ctrl+Mouse` (`CamRotation`), zero `Space` (`Pause`), zero `Mouse2` (`CamRotation2`); `J`/`K`/`T`/`[`/`]`/`\`/`` ` `` + modifier guard on `TacticalModButtonBase` |
| 2 | `TimeScalePanel` prefab values & `index = 2` bug | Syncs `values` array & `index = Array.IndexOf(values, 1f)` in `OnEnable`; `Time.unscaledTime` Auto-Slow yields to `PauseManager` and manual `<`/`>` clicks |
| 3 | `3C` HE barrage killing friendly TOT-synced troops | Splits Smoke (`T_firstImpact + 4s`) from Lethal HE/Air (`T_salvoEnd + 2s` at `affectedArea + 120m` safe line) using exact `ArtyTAProjRecord` burst duration |
| 4 | `3C` `commands.Insert(0)` corrupting `CommandStream` | Enqueues `WaitForTotCommand` via `CommandStream.AddCommand` inside `IssueToPlatoon` ahead of assault command (`Shift`-queue aware) |
| 5 | `1D` despawning units off-map or walking dismounts 1.5 km | Never invokes `ePltMode.Retreat`; aborts if no `RefitZone`; checks `currentSPs` & `eTrenchState.Prepared`; sets `doMounted = true`; tracks moving Supply Trucks at `1 Hz` |
| 6 | `1B` hijacking `[Y]` on mixed/towed/hybrid units | Pure-indirect selection gate, dynamic tooltip/icon, default `OFF` for `isTowed`, `1.8s` grace timer, `RefitZone` retention & rearward displacement scoring |
| 7 | `1C` failing in unspotted fog-of-war or advancing while pinned | Topographic ridge/treeline solver when `targetEnemy == null`; freezes role-swap while either element is `Supressed` or actively engaging; supports `2+` platoons |
| 8 | `3A` leaking hidden ATGM range or collinear CEP ray-hack | Fixed `1,600m` bearing wedge length; independent 2D disk re-jitter per salvo; `MapInfo.GetPlayBounds()` off-map filter; `<15 ns` MG early-out |
| 9 | `3B` losing friendly comparison on enemy click | Caches `_lastSelectedFriendlyPlatoon` for `refOnlySelection` click-inspect; uses live selection on `Alt + Hover`; polar radial LOS rays (`<0.15 ms`) |
| 10 | `1A` calling `Physics.Raycast` / `UNav` off main thread | 2-frame main-thread terrain/`UNav` startup bake; pure-array worker A\*; on-demand Ground/Helo headless threat pass; main-thread `TryGetPathTo` validation |
| 11 | `2B` clicks leaking through HUD or breaking `I` screenshot mode | Built as uGUI raycast-blocking buttons inside `MainUI` Canvas; all mod overlays/HUD respect `ToggleGUIUserAction.active.currentMode` |
| 12 | Static event leaks across Skirmish restarts / Operations phases | Re-subscribes on `PlatoonEvents.Awake` Postfix and purges all static registries on `MapLoadingController.SceneUnloading` + `PlatoonEvents.PlatoonRemoved` |
