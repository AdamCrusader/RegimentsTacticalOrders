# Regiments: Red Storm Radio Net (Phase 2B Standalone Mod — Designer's Cut) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build `Regiments.RedStormRadioNet.dll` (`com.regiments.redstormradionet`), a standalone BepInEx mod delivering **dry, clipped, scarce Cold War VHF platoon radio comms** across all 11 *Winds of Change* nationalities, `30s` decrypted SIGINT counterattack warnings, `60 Hz` S-curve music/ambience ducking, a collapsible green-phosphor VHF Comms Ticker (`F9`), and `O(1)` zero-hitch `.ogg`/`.wav` voice-pack playback (`game-vo-pipeline` compliant).

**Architecture:** Standalone `net472` plugin under `mods/Regiments.RedStormRadioNet/`. To prevent bark fatigue over 2-hour *War Paths* runs, `RadioTrafficScheduler.cs` enforces **strict scarcity (`25.0s` per-platoon cooldown, `4.5s` global net silence gap, state-transition triggers only—ignoring routine front-armor bounces)** and restrained military brevity across all 11 `eVoiceReportNationality` values. `RadioAudioEngine.cs` indexes external `.ogg`/`.wav` stems once at startup (`0` render-thread disk syscalls) and runs `100%` standalone out-of-the-box using VHF squelch framing + native `VoiceReportsManager` + live VHF ticker when no external voice pack is installed.

**Tech Stack:** C# (`net472`), BepInEx `5.4.23.6`, HarmonyX (`0Harmony`), `MainAssembly.dll` (`VoiceReportsManager`, `VoiceReportPlayer`, `eVoiceReportNationality`, `ProcOpSIGINTManager`, `AtkCounterAttackManager`, `PlatoonDamage`, `PlatoonSuppression`), `UnityEngine.AudioModule`, `UnityEngine.UnityWebRequestAudioModule`, optional WSL Breeze (`tools/generate_redstorm_vo_pack.py`).

**Spec:** `docs/superpowers/specs/2026-12-13-winds-of-change-mod-suite-design.md`

## Global Constraints

- Standalone plugin: `GUID = "com.regiments.redstormradionet"`, `Version = "1.0.0"`, zero DLL dependency on other mods.
- Default hotkeys: `F9` (Toggle VHF Radio Net Settings & Comms Log), `Shift+F9` (Mute/Unmute Radio Net).
- Anti-Bark-Fatigue Scarcity Law: ignore non-penetrating routine frontal hits; enforce `< 65 ms` duplicate drop, `25.0s` per-platoon-category cooldown, `4.5s` global radio silence gap between routine/contact calls (preempted only by Tier-4 `SIGINT` / `UnitLost` / `Panic`), and max queue depth `2` (dropping stale low-priority traffic rather than playing 15-second-old reports).
- Zero Render-Thread Disk I/O & Ducking Rules (`game-vo-pipeline`): `O(1)` startup RAM dictionary for `BepInEx/plugins/RedStormRadioNet/packs/`; `60 Hz` `SmoothStep` ducking (`Music 0.68x`, `Ambient 0.84x`), suppressed when effective voice volume `<= 0.001f` and frozen while `!Application.isFocused`.
- VO Safety & Git Hygiene: never write to `E:\VO Database` or Steam folders; use shared GPU lock `E:\Banner Saga VA\vo-project\build\locks\` (`regiments-radio`); keep generated line manifests under gitignored `build/radio_vo/`.

## Review Focus

1. **Bark Fatigue During Protracted Tank Duels:** Two tank platoons trading 40 frontal bounces over 60 seconds must emit **at most 1** initial contact report (zero `UnderFire` spam on non-penetrating frontal hits, `25.0s` per-platoon cooldown, `4.5s` global net breath gap).
2. **`0%` Voices Slider or `Shift+F9` Mute Still Ducking Game Music:** When effective voice volume `<= 0.001f` or muted, `RadioDuckingCurve.Step` keeps `MusicGain = 1.0f` and `AmbientGain = 1.0f`; Alt-Tab focus loss freezes ducking gain in place.
3. **Fresh Install With Zero External `.ogg` Voice Pack Files:** Must boot and play cleanly with `0` errors—framing native `VoiceReportsManager` squelches and updating the green-phosphor NATO VHF Comms Ticker.
4. **All 11 *Winds of Change* Nationalities + Unknown Enum Fallback:** `American, Soviet, German, EGerman, British, Belgian, French, Polish, Czech, Canadian, Dutch` (plus out-of-range enum fallback) must format dry, restrained military callsigns and brevity transcripts without throwing.
5. **Stale Queued Radio Calls Playing Long After Event Ended:** Queued transmissions older than `5.0s` must expire silently from the queue so a platoon never reports "Taking fire!" 12 seconds after combat ended.

---

## File Structure

- Create: `mods/Regiments.RedStormRadioNet/Regiments.RedStormRadioNet.csproj`
- Modify: `RegimentsTacticalOrders.sln` & `scripts/build-release.ps1`
- Create: `mods/Regiments.RedStormRadioNet/RadioNetPlugin.cs`
- Create: `mods/Regiments.RedStormRadioNet/Core/RadioTrafficScheduler.cs`
- Create: `mods/Regiments.RedStormRadioNet/Runtime/RadioAudioEngine.cs`
- Create: `mods/Regiments.RedStormRadioNet/Runtime/BattleCommsHooks.cs`
- Create: `tools/generate_redstorm_vo_pack.py`
- Create: `tests/RegimentsModSuite.Tests/RedStormRadioNetTests.cs`

---

### Task 1: Pure Anti-Fatigue VHF Scheduler, 11-Nationality Military Brevity & 60 Hz Ducking Curve

**Files:**
- Create: `mods/Regiments.RedStormRadioNet/Regiments.RedStormRadioNet.csproj`
- Modify: `RegimentsTacticalOrders.sln`
- Modify: `tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj`
- Create: `mods/Regiments.RedStormRadioNet/Core/RadioTrafficScheduler.cs`
- Create: `tests/RegimentsModSuite.Tests/RedStormRadioNetTests.cs`

**Interfaces:**
- Produces:
  - `RadioTrafficScheduler.TrySubmitEvent(RadioEventInput evt, float nowUnscaledSec) -> bool`
  - `RadioTrafficScheduler.TryPopNextReady(float nowUnscaledSec, out QueuedRadioMessage msg) -> bool`
  - `RadioDuckingCurve.Step(RadioDuckState state, bool isVoicePlaying, float effectiveVoiceVolume, bool isMuted, bool appIsFocused, float unscaledDt) -> RadioDuckState`
  - `NationalityCallsignFormatter.FormatBrevity(int nationalityEnumId, int platoonOrdinal, string unitShortName, eRadioStressTier stress, string cardinalDir, string eventCode) -> FormattedRadioLine`

- [ ] **Step 1: Write failing tests in `RedStormRadioNetTests.cs` (covering Review Focus #1, #2, #4, #5)**

Assertions:
1. `TrySubmitEvent_NonPenetratingFrontalBouncesIgnored_And25sCooldownEnforced` *(Review Focus #1)*.
2. `TryPopNextReady_DropsStaleMessagesOlderThan5Seconds_AndRespects4p5sSilenceGap` *(Review Focus #1 & #5)*.
3. `RadioDuckingCurve_MutedOrZeroVoiceVolume_NeverDucks_AndFreezesOnFocusLoss` *(Review Focus #2)*.
4. `FormatBrevity_All11NationalitiesAndUnknownId_ProducesClippedMilitaryCallsigns` *(Review Focus #4)*.

- [ ] **Step 2: Run build to verify RED failure**

Run: `dotnet build tests/RegimentsModSuite.Tests/RegimentsModSuite.Tests.csproj -c Release`
Expected: FAIL (`RadioTrafficScheduler` missing).

- [ ] **Step 3: Create `Regiments.RedStormRadioNet.csproj` and implement `RadioTrafficScheduler.cs`**

Implement state-transition filtering, `25.0s` cooldowns, `4.5s` global silence spacing, `5.0s` TTL expiration, `60 Hz` `SmoothStep` ducking, and dry military callsign templates for all 11 *Winds of Change* factions.

- [ ] **Step 4: Run Tier-0 verification**

Run: `python tools/verify_mod_autonomous.py --tier0-only`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add RegimentsTacticalOrders.sln mods/Regiments.RedStormRadioNet tests/RegimentsModSuite.Tests
git commit -m "feat(radio-net): implement scarce anti-fatigue VHF scheduler, 11-nationality brevity, and 60Hz ducking"
```

---

### Task 2: Zero-Hitch Audio Engine, SIGINT Warnings, `F9` Ticker & Breeze Pack Script (Tier-1 & Tier-2 Verified)

**Files:**
- Create: `mods/Regiments.RedStormRadioNet/RadioNetPlugin.cs`
- Create: `mods/Regiments.RedStormRadioNet/Runtime/RadioAudioEngine.cs`
- Create: `mods/Regiments.RedStormRadioNet/Runtime/BattleCommsHooks.cs`
- Create: `tools/generate_redstorm_vo_pack.py`
- Modify: `scripts/build-release.ps1`

**Interfaces:**
- Consumes: `RadioTrafficScheduler`, `VoiceReportsManager`, `ProcOpSIGINTManager`, `AtkCounterAttackManager`, `PlatoonDamage`, `PlatoonSuppression`.
- Produces: `Regiments.RedStormRadioNet.dll`, `Release/RegimentsRedStormRadioNet_v1.0.0_PluginOnly.zip`.

- [ ] **Step 1: Implement `RadioNetPlugin.cs`, `RadioAudioEngine.cs` (Review Focus #3), `BattleCommsHooks.cs`, and `tools/generate_redstorm_vo_pack.py`**

Index `BepInEx/plugins/RedStormRadioNet/packs/` once at `Awake()` into RAM; play VHF squelch + pack clip (or fallback cleanly to squelch + native `VoiceReportsManager` + live VHF Comms Ticker when `packs/` is empty); hook flank/ATGM penetrations, unit casualties, panic transitions, and `ProcOpSIGINTManager` / `AtkCounterAttackManager` counterattack warnings; add `--dry-run` manifest mode to `tools/generate_redstorm_vo_pack.py` outputting strictly to gitignored `build/radio_vo/`.

- [ ] **Step 2: Run Tier-0 + VO `--dry-run` + Isolated Tier-1 Clean-Boot**

Run:
```powershell
python tools/verify_mod_autonomous.py --tier0-only
python tools/generate_redstorm_vo_pack.py --dry-run
python tools/verify_mod_autonomous.py --plugins Regiments.RedStormRadioNet.dll
```
Expected: `0` tracked game prose, standalone boot `[Regiments Red Storm Radio Net] SELF-CHECK PASS`, `0` errors.

- [ ] **Step 3: Run Tier-2 Real-Input Playtest (`computer-use` + `playtest_session.py`)**

1. `python tools/playtest_session.py prepare --plugins Regiments.RedStormRadioNet.dll --no-launch`
2. Launch Skirmish with a *Winds of Change* regiment via `computer-use` -> enter combat -> verify live nationality VHF Comms Ticker & scarce callout pacing (`checkpoint --label radio_ticker`).
3. Press `F9` -> verify Radio Net Settings panel & `Shift+F9` mute toggle (`checkpoint --label radio_f9_panel`).
4. Teardown session.

- [ ] **Step 4: Commit**

```powershell
git add mods/Regiments.RedStormRadioNet tools/generate_redstorm_vo_pack.py scripts/build-release.ps1
git commit -m "feat(radio-net): wire zero-hitch VHF audio engine, SIGINT intercepts, F9 ticker, and Breeze VO script"
```
