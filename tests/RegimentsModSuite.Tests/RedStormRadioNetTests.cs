using System;
using System.Collections.Generic;
using System.IO;
using Regiments.RedStormRadioNet;

namespace RegimentsModSuite.Tests
{
    internal static class RedStormRadioNetTests
    {
        /// <summary>
        /// Assertion 1 (Review Focus #1):
        /// Protracted tank duel anti-bark-fatigue test:
        /// - 40 non-penetrating frontal armor bounces over 60 seconds MUST all be ignored (0 UnderFire calls).
        /// - Repeated non-transition contact ticks MUST be ignored; two platoons trading 40 frontal bounces
        ///   over 60s emit at most 1 initial contact report.
        /// - < 65 ms duplicate bursts from the same platoon MUST be dropped.
        /// - Penetrating hits / flank hits ARE accepted, and a strict 25.0s per-platoon-category cooldown
        ///   blocks repeat calls until >= 25.0s have elapsed.
        /// </summary>
        public static void TrySubmitEvent_NonPenetratingFrontalBouncesIgnored_And25sCooldownEnforced()
        {
            var scheduler = new RadioTrafficScheduler();

            // 1. Initial contact state transition at t = 0.0s succeeds once.
            var initialContact = RadioEventInput.CreateStateTransition(
                platoonId: 101,
                platoonOrdinal: 1,
                nationalityEnumId: (int)eRadioNationality.American,
                unitShortName: "M1A1",
                category: eRadioEventCategory.InitialContact,
                stress: eRadioStressTier.Calm,
                cardinalDir: "EAST");

            AssertEx.True(scheduler.TrySubmitEvent(initialContact, nowUnscaledSec: 0.0f),
                "First initial contact state transition at t=0.0s must be accepted.");

            // Pop the initial contact report immediately so we isolate submission behavior across the 60s duel.
            AssertEx.True(scheduler.TryPopNextReady(nowUnscaledSec: 0.0f, out QueuedRadioMessage firstMsg),
                "Initial contact report at t=0.0s must pop immediately when net is clear.");
            AssertEx.Equal(eRadioEventCategory.InitialContact, firstMsg.Category);

            // 2. Simulate 40 routine non-penetrating frontal bounces across 60 seconds (every 1.5s)
            // plus ongoing non-transition contact ticks: ZERO additional messages may be accepted!
            int acceptedDuringFrontalBounceDuel = 0;
            for (int i = 0; i < 40; i++)
            {
                float t = 1.0f + i * 1.45f; // spans t = 1.0s .. 57.55s

                var ongoingNonTransitionContact = new RadioEventInput(
                    platoonId: 101,
                    platoonOrdinal: 1,
                    nationalityEnumId: (int)eRadioNationality.American,
                    unitShortName: "M1A1",
                    category: eRadioEventCategory.InitialContact,
                    stress: eRadioStressTier.Calm,
                    cardinalDir: "EAST",
                    eventCode: "CONTACT",
                    isStateTransition: false,
                    isFrontalHit: false,
                    didPenetrate: true);

                if (scheduler.TrySubmitEvent(ongoingNonTransitionContact, t))
                    acceptedDuringFrontalBounceDuel++;

                var frontalBounce = RadioEventInput.CreateArmorHit(
                    platoonId: 101,
                    platoonOrdinal: 1,
                    nationalityEnumId: (int)eRadioNationality.American,
                    unitShortName: "M1A1",
                    stress: eRadioStressTier.Elevated,
                    cardinalDir: "EAST",
                    isFrontalHit: true,
                    didPenetrate: false,
                    isAtgm: false);

                if (scheduler.TrySubmitEvent(frontalBounce, t + 0.1f))
                    acceptedDuringFrontalBounceDuel++;
            }

            AssertEx.Equal(0, acceptedDuringFrontalBounceDuel,
                "40 frontal armor bounces and non-transition ticks over 60s must emit 0 follow-up barks.");
            AssertEx.False(scheduler.TryPopNextReady(nowUnscaledSec: 59.0f, out _),
                "Queue must remain completely empty after 40 non-penetrating frontal bounces.");

            // 3. Real penetrating flank hit on Platoon 202 at t = 60.0s MUST be accepted.
            var penetratingFlankHit = RadioEventInput.CreateArmorHit(
                platoonId: 202,
                platoonOrdinal: 2,
                nationalityEnumId: (int)eRadioNationality.German,
                unitShortName: "Leo 2A4",
                stress: eRadioStressTier.High,
                cardinalDir: "NORTH",
                isFrontalHit: false,
                didPenetrate: true,
                isAtgm: false);

            AssertEx.True(scheduler.TrySubmitEvent(penetratingFlankHit, nowUnscaledSec: 60.0f),
                "Penetrating flank hit must be accepted.");

            // 4. < 65 ms duplicate burst from same platoon (e.g. +0.030s later) MUST be dropped,
            // even for a different routine/combat category on the same platoon.
            var sameFrameDuplicateCasualty = RadioEventInput.CreateStateTransition(
                platoonId: 202,
                platoonOrdinal: 2,
                nationalityEnumId: (int)eRadioNationality.German,
                unitShortName: "Leo 2A4",
                category: eRadioEventCategory.CasualtyTaken,
                stress: eRadioStressTier.High,
                cardinalDir: "NORTH");

            AssertEx.False(scheduler.TrySubmitEvent(sameFrameDuplicateCasualty, nowUnscaledSec: 60.040f),
                "Sub-65ms same-platoon burst (+40ms) must be dropped.");

            // 5. Repeat FlankPenetration on Platoon 202 at +10.0s and +24.9s MUST be rejected by 25.0s cooldown.
            AssertEx.False(scheduler.TrySubmitEvent(penetratingFlankHit, nowUnscaledSec: 70.0f),
                "25.0s per-platoon-category cooldown must block repeat flank hit at +10.0s.");
            AssertEx.False(scheduler.TrySubmitEvent(penetratingFlankHit, nowUnscaledSec: 84.95f),
                "25.0s per-platoon-category cooldown must block repeat flank hit at +24.95s.");

            // Different category on Platoon 202 well after 65ms (e.g. t = 61.0s) is allowed,
            // and repeat FlankPenetration at >= 25.0s (t = 85.0s) is allowed again.
            AssertEx.True(scheduler.TrySubmitEvent(sameFrameDuplicateCasualty, nowUnscaledSec: 61.0f),
                "Different category on same platoon after 65ms dedup window must be accepted.");
            AssertEx.True(scheduler.TrySubmitEvent(penetratingFlankHit, nowUnscaledSec: 85.0f),
                "Repeat flank penetration at exact +25.0s boundary must pass cooldown.");
        }

        /// <summary>
        /// Assertion 2 (Review Focus #1 & #5):
        /// - Global 4.5s radio silence gap enforced between routine/contact/combat calls.
        /// - Max queue depth capped at 2 (overflow evicts stale low-priority items).
        /// - Queued messages older than 5.0s TTL expire silently without ever playing.
        /// - Tier-4 critical calls (SIGINT, UnitLost, Panic) preempt the 4.5s global silence gap immediately.
        /// </summary>
        public static void TryPopNextReady_DropsStaleMessagesOlderThan5Seconds_AndRespects4p5sSilenceGap()
        {
            var scheduler = new RadioTrafficScheduler();

            var p1Contact = RadioEventInput.CreateStateTransition(
                platoonId: 1,
                platoonOrdinal: 1,
                nationalityEnumId: (int)eRadioNationality.British,
                unitShortName: "Chieftain",
                category: eRadioEventCategory.InitialContact,
                stress: eRadioStressTier.Calm,
                cardinalDir: "NORTH-EAST");

            var p2Flank = RadioEventInput.CreateArmorHit(
                platoonId: 2,
                platoonOrdinal: 2,
                nationalityEnumId: (int)eRadioNationality.British,
                unitShortName: "Warrior",
                stress: eRadioStressTier.High,
                cardinalDir: "EAST",
                isFrontalHit: false,
                didPenetrate: true,
                isAtgm: false);

            var p3Contact = RadioEventInput.CreateStateTransition(
                platoonId: 3,
                platoonOrdinal: 3,
                nationalityEnumId: (int)eRadioNationality.British,
                unitShortName: "Challenger",
                category: eRadioEventCategory.InitialContact,
                stress: eRadioStressTier.Calm,
                cardinalDir: "SOUTH");

            // Pop p1Contact at t = 0.0s to start the 4.5s global silence timer.
            AssertEx.True(scheduler.TrySubmitEvent(p1Contact, nowUnscaledSec: 0.0f));
            AssertEx.True(scheduler.TryPopNextReady(nowUnscaledSec: 0.0f, out QueuedRadioMessage msg1));
            AssertEx.Equal(1, msg1.PlatoonId);

            // Enqueue p2Flank (Tier-3) at t = 0.2s and p3Contact (Tier-2) at t = 0.3s -> queue depth = 2.
            AssertEx.True(scheduler.TrySubmitEvent(p2Flank, nowUnscaledSec: 0.2f));
            AssertEx.True(scheduler.TrySubmitEvent(p3Contact, nowUnscaledSec: 0.3f));
            AssertEx.Equal(2, scheduler.QueuedCount);

            // Enqueue a 3rd queued item (p4Atgm, Tier-3) at t = 0.4s -> queue depth MUST remain capped at 2,
            // evicting lower-priority p3Contact (Tier-2).
            var p4Atgm = RadioEventInput.CreateArmorHit(
                platoonId: 4,
                platoonOrdinal: 4,
                nationalityEnumId: (int)eRadioNationality.British,
                unitShortName: "Striker",
                stress: eRadioStressTier.High,
                cardinalDir: "EAST",
                isFrontalHit: true,
                didPenetrate: true,
                isAtgm: true);

            AssertEx.True(scheduler.TrySubmitEvent(p4Atgm, nowUnscaledSec: 0.4f));
            AssertEx.Equal(RadioTrafficScheduler.MaxQueueDepth, scheduler.QueuedCount,
                "Queue depth must never exceed MaxQueueDepth (2).");

            // Before 4.5s silence gap elapses (t = 2.0s and t = 4.49s), routine/combat calls MUST wait.
            AssertEx.False(scheduler.TryPopNextReady(nowUnscaledSec: 2.0f, out _),
                "4.5s global silence gap must hold non-Tier-4 traffic at t=2.0s.");
            AssertEx.False(scheduler.TryPopNextReady(nowUnscaledSec: 4.49f, out _),
                "4.5s global silence gap must hold non-Tier-4 traffic at t=4.49s.");

            // At t = 4.5s, p2Flank (enqueued at 0.2s -> age 4.3s <= 5.0s TTL) pops cleanly!
            AssertEx.True(scheduler.TryPopNextReady(nowUnscaledSec: 4.5f, out QueuedRadioMessage msg2),
                "Message aged 4.3s must pop once 4.5s silence gap elapses.");
            AssertEx.Equal(2, msg2.PlatoonId);

            // Next routine silence window opens at t = 4.5 + 4.5 = 9.0s.
            // By t = 9.0s, p4Atgm (enqueued at 0.4s) is 8.6s old (> 5.0s TTL) and MUST expire silently!
            AssertEx.False(scheduler.TryPopNextReady(nowUnscaledSec: 9.0f, out _),
                "Stale message aged 8.6s (> 5.0s TTL) must be dropped silently rather than played late.");
            AssertEx.Equal(0, scheduler.QueuedCount, "Expired message must be purged from queue.");

            // Direct 5.0s TTL boundary check when idle: enqueue at t = 20.0s, check at t = 25.05s (> 5.0s) -> dropped!
            var p5Ammo = RadioEventInput.CreateStateTransition(
                platoonId: 5,
                platoonOrdinal: 1,
                nationalityEnumId: (int)eRadioNationality.Canadian,
                unitShortName: "Leopard C1",
                category: eRadioEventCategory.AmmoCritical,
                stress: eRadioStressTier.Elevated,
                cardinalDir: "");

            AssertEx.True(scheduler.TrySubmitEvent(p5Ammo, nowUnscaledSec: 20.0f));
            AssertEx.False(scheduler.TryPopNextReady(nowUnscaledSec: 25.05f, out _),
                "Message older than 5.0s TTL (5.05s) must expire silently even if radio net is otherwise clear.");

            // Tier-4 Preemption check: pop a routine call at t = 30.0s, then submit Tier-4 SIGINT at t = 31.0s (+1.0s < 4.5s).
            var p6Contact = RadioEventInput.CreateStateTransition(
                platoonId: 6,
                platoonOrdinal: 2,
                nationalityEnumId: (int)eRadioNationality.American,
                unitShortName: "M2 Bradley",
                category: eRadioEventCategory.InitialContact,
                stress: eRadioStressTier.Calm,
                cardinalDir: "WEST");

            AssertEx.True(scheduler.TrySubmitEvent(p6Contact, nowUnscaledSec: 30.0f));
            AssertEx.True(scheduler.TryPopNextReady(nowUnscaledSec: 30.0f, out _));

            var sigintAlert = RadioEventInput.CreateSigintWarning(
                nationalityEnumId: (int)eRadioNationality.American,
                cardinalDir: "NORTH-WEST");

            AssertEx.True(scheduler.TrySubmitEvent(sigintAlert, nowUnscaledSec: 31.0f));
            AssertEx.True(scheduler.TryPopNextReady(nowUnscaledSec: 31.0f, out QueuedRadioMessage sigintMsg),
                "Tier-4 SIGINT warning must preempt the 4.5s global silence gap immediately.");
            AssertEx.Equal(eRadioEventCategory.SigintWarning, sigintMsg.Category);
            AssertEx.Equal(eRadioPriorityTier.Tier4Critical, sigintMsg.Priority);
        }

        /// <summary>
        /// Assertion 3 (Review Focus #2):
        /// - When isMuted == true OR effectiveVoiceVolume <= 0.001f, MusicGain and AmbientGain stay 1.0f (never duck).
        /// - Active audible voice ramps smoothly at 60 Hz via SmoothStep S-curve to MusicGain = 0.68f, AmbientGain = 0.84f.
        /// - Alt-Tab focus loss (!appIsFocused) freezes ducking gains strictly in place.
        /// </summary>
        public static void RadioDuckingCurve_MutedOrZeroVoiceVolume_NeverDucks_AndFreezesOnFocusLoss()
        {
            const float dt60Hz = 1.0f / 60.0f;
            RadioDuckState state = RadioDuckState.Unducked;
            AssertEx.Near(1.0f, state.MusicGain);
            AssertEx.Near(1.0f, state.AmbientGain);

            // 1. Muted (Shift+F9) with full voice volume & active playback -> NEVER ducks.
            for (int i = 0; i < 60; i++)
            {
                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: true,
                    effectiveVoiceVolume: 1.0f,
                    isMuted: true,
                    appIsFocused: true,
                    unscaledDt: dt60Hz);
                AssertEx.Near(1.0f, state.MusicGain, 1e-5f, "Muted radio net must never duck music.");
                AssertEx.Near(1.0f, state.AmbientGain, 1e-5f, "Muted radio net must never duck ambience.");
            }

            // 2. Voices slider at 0% (0.0f) and threshold boundary (0.001f) -> NEVER ducks.
            for (int i = 0; i < 60; i++)
            {
                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: true,
                    effectiveVoiceVolume: 0.0f,
                    isMuted: false,
                    appIsFocused: true,
                    unscaledDt: dt60Hz);
                AssertEx.Near(1.0f, state.MusicGain, 1e-5f, "0% voice volume must never duck music.");
                AssertEx.Near(1.0f, state.AmbientGain, 1e-5f, "0% voice volume must never duck ambience.");

                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: true,
                    effectiveVoiceVolume: 0.001f,
                    isMuted: false,
                    appIsFocused: true,
                    unscaledDt: dt60Hz);
                AssertEx.Near(1.0f, state.MusicGain, 1e-5f, "Voice volume <= 0.001f must never duck music.");
                AssertEx.Near(1.0f, state.AmbientGain, 1e-5f, "Voice volume <= 0.001f must never duck ambience.");
            }

            // 3. Audible active voice at 60 Hz steps down smoothly (monotonically non-increasing) via SmoothStep.
            state = RadioDuckState.Unducked;
            state = RadioDuckingCurve.Step(
                state,
                isVoicePlaying: true,
                effectiveVoiceVolume: 0.85f,
                isMuted: false,
                appIsFocused: true,
                unscaledDt: dt60Hz);
            AssertEx.True(state.MusicGain < 1.0f && state.MusicGain > 0.68f,
                "First 60Hz duck step must produce smooth intermediate MusicGain between 1.0 and 0.68.");
            AssertEx.True(state.AmbientGain < 1.0f && state.AmbientGain > 0.84f,
                "First 60Hz duck step must produce smooth intermediate AmbientGain between 1.0 and 0.84.");

            // Advance 3 more frames at 60 Hz so we are mid-ramp, then lose application focus (Alt-Tab).
            for (int i = 0; i < 3; i++)
            {
                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: true,
                    effectiveVoiceVolume: 0.85f,
                    isMuted: false,
                    appIsFocused: true,
                    unscaledDt: dt60Hz);
            }

            float frozenMusic = state.MusicGain;
            float frozenAmbient = state.AmbientGain;
            AssertEx.True(frozenMusic < 0.99f && frozenMusic > 0.68f, "Expected mid-ramp MusicGain before Alt-Tab.");

            // 4. While !appIsFocused, gain MUST freeze strictly in place whether voice is playing, stopped, or muted.
            for (int i = 0; i < 120; i++)
            {
                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: (i % 2) == 0,
                    effectiveVoiceVolume: 0.85f,
                    isMuted: false,
                    appIsFocused: false,
                    unscaledDt: dt60Hz);
                AssertEx.Near(frozenMusic, state.MusicGain, 1e-6f, "MusicGain must freeze while !appIsFocused.");
                AssertEx.Near(frozenAmbient, state.AmbientGain, 1e-6f, "AmbientGain must freeze while !appIsFocused.");
            }

            // 5. Regain focus and complete attack ramp to exact 0.68f / 0.84f targets.
            float prevMusic = state.MusicGain;
            for (int i = 0; i < 60; i++)
            {
                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: true,
                    effectiveVoiceVolume: 0.85f,
                    isMuted: false,
                    appIsFocused: true,
                    unscaledDt: dt60Hz);
                AssertEx.True(state.MusicGain <= prevMusic + 1e-6f, "Attack ramp must decrease monotonically.");
                prevMusic = state.MusicGain;
            }
            AssertEx.Near(0.68f, state.MusicGain, 1e-4f, "Full duck MusicGain must converge to 0.68f.");
            AssertEx.Near(0.84f, state.AmbientGain, 1e-4f, "Full duck AmbientGain must converge to 0.84f.");

            // 6. Voice stops -> smooth 60 Hz release back to 1.0f / 1.0f.
            for (int i = 0; i < 60; i++)
            {
                state = RadioDuckingCurve.Step(
                    state,
                    isVoicePlaying: false,
                    effectiveVoiceVolume: 0.85f,
                    isMuted: false,
                    appIsFocused: true,
                    unscaledDt: dt60Hz);
            }
            AssertEx.Near(1.0f, state.MusicGain, 1e-4f, "Released MusicGain must return to 1.0f.");
            AssertEx.Near(1.0f, state.AmbientGain, 1e-4f, "Released AmbientGain must return to 1.0f.");
        }

        /// <summary>
        /// Assertion 4 (Review Focus #4 & Pure System.* Isolation):
        /// - All 11 Winds of Change eVoiceReportNationality enum IDs (0..10: American, Soviet, German,
        ///   EGerman, British, Belgian, French, Polish, Czech, Canadian, Dutch) produce distinct,
        ///   restrained, clipped Cold War military callsigns and VHF transcripts without throwing.
        /// - Unknown/out-of-range enum IDs (-1, 11, 999) fall back cleanly without throwing.
        /// - RadioTrafficScheduler.cs remains 100% pure System.* C# (zero UnityEngine dependencies).
        /// </summary>
        public static void FormatBrevity_All11NationalitiesAndUnknownId_ProducesClippedMilitaryCallsigns()
        {
            var distinctCallsignsAtOrdinal1 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var distinctTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] expectedFactionOrder =
            {
                "American",  // 0
                "Soviet",    // 1
                "German",    // 2
                "EGerman",   // 3
                "British",   // 4
                "Belgian",   // 5
                "French",    // 6
                "Polish",    // 7
                "Czech",     // 8
                "Canadian",  // 9
                "Dutch"      // 10
            };

            for (int natId = 0; natId < expectedFactionOrder.Length; natId++)
            {
                AssertEx.Equal(expectedFactionOrder[natId], ((eRadioNationality)natId).ToString(),
                    $"eRadioNationality value {natId} must match MainAssembly.dll eVoiceReportNationality order.");

                FormattedRadioLine line = NationalityCallsignFormatter.FormatBrevity(
                    nationalityEnumId: natId,
                    platoonOrdinal: 1,
                    unitShortName: "MBT",
                    stress: eRadioStressTier.Elevated,
                    cardinalDir: "NORTH",
                    eventCode: "CONTACT");

                AssertEx.False(line.UsedFallbackNationality,
                    $"Known nationality {natId} ({expectedFactionOrder[natId]}) must not use fallback.");
                AssertEx.False(string.IsNullOrWhiteSpace(line.Callsign), "Callsign must be non-empty.");
                AssertEx.False(string.IsNullOrWhiteSpace(line.NationalityTag), "NationalityTag must be non-empty.");
                AssertEx.False(string.IsNullOrWhiteSpace(line.Transcript), "Transcript must be non-empty.");
                AssertEx.False(string.IsNullOrWhiteSpace(line.TickerText), "TickerText must be non-empty.");
                AssertEx.False(string.IsNullOrWhiteSpace(line.VoicePackKey), "VoicePackKey must be non-empty.");

                // Dry, clipped military brevity: zero theatrical exclamation marks, concise length (< 110 chars).
                AssertEx.False(line.Transcript.Contains("!"),
                    $"Transcript for {expectedFactionOrder[natId]} must stay dry and restrained (no '!'): {line.Transcript}");
                AssertEx.True(line.Transcript.Length <= 110,
                    $"Transcript for {expectedFactionOrder[natId]} must stay clipped (<= 110 chars): {line.Transcript}");
                AssertEx.True(line.Transcript.IndexOf(line.Callsign, StringComparison.OrdinalIgnoreCase) >= 0,
                    "Transcript must contain the formatted platoon callsign.");
                AssertEx.True(line.Transcript.IndexOf("NORTH", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Transcript must include cardinal bearing when provided.");

                distinctCallsignsAtOrdinal1.Add(line.Callsign);
                distinctTags.Add(line.NationalityTag);
            }

            AssertEx.Equal(11, distinctCallsignsAtOrdinal1.Count,
                "All 11 Winds of Change nationalities must have distinct military callsign stems.");
            AssertEx.Equal(11, distinctTags.Count,
                "All 11 Winds of Change nationalities must have distinct faction ticker tags.");

            // Unknown / out-of-range nationality enum IDs (-1, 11, 999) + edge-case empty/negative inputs.
            foreach (int unknownId in new[] { -1, 11, 999 })
            {
                FormattedRadioLine fallback = NationalityCallsignFormatter.FormatBrevity(
                    nationalityEnumId: unknownId,
                    platoonOrdinal: 0,
                    unitShortName: null,
                    stress: eRadioStressTier.Critical,
                    cardinalDir: "",
                    eventCode: null);

                AssertEx.True(fallback.UsedFallbackNationality,
                    $"Unknown nationality ID {unknownId} must set UsedFallbackNationality = true.");
                AssertEx.False(string.IsNullOrWhiteSpace(fallback.Callsign),
                    "Unknown nationality fallback must still produce a valid military callsign.");
                AssertEx.False(string.IsNullOrWhiteSpace(fallback.Transcript),
                    "Unknown nationality fallback must still produce a valid clipped transcript.");
                AssertEx.False(fallback.Transcript.Contains("!"),
                    "Fallback transcript must also stay dry and clipped without exclamation marks.");
            }

            // Guardrail: RadioTrafficScheduler.cs must remain 100% pure System.* C# (zero engine dependencies).
            string cursor = AppDomain.CurrentDomain.BaseDirectory;
            string schedulerSourcePath = null;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cursor); depth++)
            {
                string candidate = Path.Combine(cursor, "mods", "Regiments.RedStormRadioNet", "Core", "RadioTrafficScheduler.cs");
                if (File.Exists(candidate))
                {
                    schedulerSourcePath = candidate;
                    break;
                }
                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent != null ? parent.FullName : null;
            }

            AssertEx.True(schedulerSourcePath != null,
                $"Could not locate mods/Regiments.RedStormRadioNet/Core/RadioTrafficScheduler.cs from '{AppDomain.CurrentDomain.BaseDirectory}'.");
            string sourceText = File.ReadAllText(schedulerSourcePath);
            AssertEx.False(sourceText.Contains("UnityEngine"),
                "RadioTrafficScheduler.cs must remain 100% pure System.* C# with zero UnityEngine references.");
        }

        /// <summary>
        /// Assertion 5 (Review Focus #3):
        /// - Missing or empty BepInEx/plugins/RedStormRadioNet/packs/ folder indexes 0 clips cleanly with 0 exceptions.
        /// - Populated packs/ folder indexes nested, pack-prefixed, flat, and stress-agnostic .ogg/.wav stems once into RAM,
        ///   rotates multi-take stems round-robin, and resolves stress-agnostic fallbacks in O(1).
        /// </summary>
        public static void VoicePackCatalog_EmptyMissingAndMultiTakePacks_IndexesOnceInRamWithRoundRobinAndFallback()
        {
            var catalog = new VoicePackCatalog();

            string nonExistent = Path.Combine(Path.GetTempPath(), "redstorm_missing_" + Guid.NewGuid().ToString("N"));
            AssertEx.Equal(0, catalog.IndexDirectory(nonExistent), "Missing packs/ directory must index 0 clips cleanly.");
            AssertEx.False(catalog.HasAnyClips);
            AssertEx.False(catalog.TryResolveClip("us/contact_elevated", out _), "Empty catalog must return false cleanly.");

            string tempRoot = Path.Combine(Path.GetTempPath(), "redstorm_packs_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                AssertEx.Equal(0, catalog.IndexDirectory(tempRoot), "Empty packs/ directory must index 0 clips cleanly.");
                AssertEx.False(catalog.TryResolveClip("us/contact_elevated", out _));

                string usDir = Path.Combine(tempRoot, "us");
                string subPackFrgDir = Path.Combine(tempRoot, "breeze_pack_v1", "frg");
                string ukDir = Path.Combine(tempRoot, "uk");
                Directory.CreateDirectory(usDir);
                Directory.CreateDirectory(subPackFrgDir);
                Directory.CreateDirectory(ukDir);

                File.WriteAllBytes(Path.Combine(usDir, "contact_elevated_01.ogg"), new byte[] { 0x4F, 0x67, 0x67, 0x53 });
                File.WriteAllBytes(Path.Combine(usDir, "contact_elevated_02.ogg"), new byte[] { 0x4F, 0x67, 0x67, 0x53 });
                File.WriteAllBytes(Path.Combine(subPackFrgDir, "flank_hit_high_01.ogg"), new byte[] { 0x4F, 0x67, 0x67, 0x53 });
                File.WriteAllBytes(Path.Combine(tempRoot, "ussr_sigint_critical_01.wav"), new byte[] { 0x52, 0x49, 0x46, 0x46 });
                File.WriteAllBytes(Path.Combine(ukDir, "ammo_low.ogg"), new byte[] { 0x4F, 0x67, 0x67, 0x53 });
                File.WriteAllText(Path.Combine(tempRoot, "README.txt"), "non-audio file ignored");

                int indexed = catalog.IndexDirectory(tempRoot);
                AssertEx.Equal(5, indexed, "Must index all 5 .ogg/.wav files and ignore README.txt.");
                AssertEx.True(catalog.HasAnyClips);

                // Round-robin rotation across _01 and _02 takes
                AssertEx.True(catalog.TryResolveClip("us/contact_elevated", out VoiceClipEntry takeA));
                AssertEx.True(catalog.TryResolveClip("us/contact_elevated", out VoiceClipEntry takeB));
                AssertEx.True(takeA.FullPath != takeB.FullPath, "Consecutive lookups on multi-take stem must rotate takes.");
                AssertEx.Equal(eRadioPackAudioFormat.OggVorbis, takeA.Format);
                AssertEx.True(takeA.FileUri.StartsWith("file:///", StringComparison.OrdinalIgnoreCase));

                // Sub-pack prefix stripping ("breeze_pack_v1/frg/flank_hit_high_01.ogg" -> "frg/flank_hit_high")
                AssertEx.True(catalog.TryResolveClip("frg/flank_hit_high", out VoiceClipEntry frgEntry));
                AssertEx.Equal(eRadioPackAudioFormat.OggVorbis, frgEntry.Format);

                // Flat file prefix normalization ("ussr_sigint_critical_01.wav" -> "ussr/sigint_critical")
                AssertEx.True(catalog.TryResolveClip("ussr/sigint_critical", out VoiceClipEntry ussrEntry));
                AssertEx.Equal(eRadioPackAudioFormat.Wav, ussrEntry.Format);

                // Stress-agnostic fallback ("uk/ammo_low_high" -> "uk/ammo_low")
                AssertEx.True(catalog.TryResolveClip("uk/ammo_low_high", out VoiceClipEntry ukFallback));
                AssertEx.True(ukFallback.FullPath.EndsWith("ammo_low.ogg", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        /// <summary>
        /// Assertion 6 (Review Focus #2 + Regiments AudioLevelToDB 0.1f floor):
        /// - Regiments AudioSettings sliders at <= 0.1f (-80 dB floor in AudioVolumeManager) yield 0.0f effective voice volume
        ///   so RadioDuckingCurve never ducks music or ambience when Master or Voice slider is dragged to bottom.
        /// - Verifies mixer dB offsets for 0.68x Music (-3.3498 dB) and 0.84x Ambient (-1.5144 dB), stereo pan clamp, and 8-sector bearings.
        /// </summary>
        public static void RadioVolumeMath_RegimentsSliderSilenceFloor_DbOffsets_And8SectorBearings()
        {
            AssertEx.Near(0.0f, RadioVolumeMath.ComputeEffectiveVoiceVolume(1.0f, 0.0f, 1.0f), 1e-6f);
            AssertEx.Near(0.0f, RadioVolumeMath.ComputeEffectiveVoiceVolume(1.0f, 0.1f, 1.0f), 1e-6f,
                "Regiments VoiceVolume slider at 0.1f (-80 dB floor) must map to 0.0f audible volume.");
            AssertEx.Near(0.0f, RadioVolumeMath.ComputeEffectiveVoiceVolume(0.1f, 1.0f, 1.0f), 1e-6f,
                "Regiments MasterVolume slider at 0.1f (-80 dB floor) must map to 0.0f audible volume.");
            AssertEx.Near(1.0f, RadioVolumeMath.ComputeEffectiveVoiceVolume(1.0f, 1.0f, 1.0f), 1e-5f);

            float silentEff = RadioVolumeMath.ComputeEffectiveVoiceVolume(1.0f, 0.1f, 1.0f);
            RadioDuckState duck = RadioDuckingCurve.Step(
                RadioDuckState.Unducked,
                isVoicePlaying: true,
                effectiveVoiceVolume: silentEff,
                isMuted: false,
                appIsFocused: true,
                unscaledDt: 1.0f / 60.0f);
            AssertEx.Near(1.0f, duck.MusicGain, 1e-6f, "0.1f Regiments VoiceVolume slider must suppress ducking.");
            AssertEx.Near(1.0f, duck.AmbientGain, 1e-6f, "0.1f Regiments VoiceVolume slider must suppress ambient ducking.");

            AssertEx.Near(0.0f, RadioVolumeMath.GainMultiplierToDbOffset(1.0f), 1e-5f);
            AssertEx.Near(-3.3498f, RadioVolumeMath.GainMultiplierToDbOffset(RadioDuckingCurve.DuckedMusicGain), 1e-3f);
            AssertEx.Near(-1.5144f, RadioVolumeMath.GainMultiplierToDbOffset(RadioDuckingCurve.DuckedAmbientGain), 1e-3f);

            AssertEx.Near(0.10f, RadioVolumeMath.ClampSubtleStereoPan(0.45f), 1e-6f);
            AssertEx.Near(-0.10f, RadioVolumeMath.ClampSubtleStereoPan(-0.80f), 1e-6f);

            AssertEx.Equal("NORTH", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, 0f, 100f));
            AssertEx.Equal("NORTH-EAST", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, 100f, 100f));
            AssertEx.Equal("EAST", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, 100f, 0f));
            AssertEx.Equal("SOUTH-EAST", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, 100f, -100f));
            AssertEx.Equal("SOUTH", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, 0f, -100f));
            AssertEx.Equal("SOUTH-WEST", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, -100f, -100f));
            AssertEx.Equal("WEST", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, -100f, 0f));
            AssertEx.Equal("NORTH-WEST", RadioVolumeMath.ComputeCardinalBearing(0f, 0f, -100f, 100f));
        }

        /// <summary>
        /// Assertion 7 (Unity Object Lifetime & Zero Hot-Loop Disk Syscall Hygiene):
        /// - Zero '(object)' casts bypassing UnityEngine.Object.op_Equality / op_Inequality across all RedStormRadioNet .cs files.
        /// - Zero File.Exists calls in runtime/plugin/hook files (all pack indexing happens once in VoicePackCatalog.IndexDirectory).
        /// </summary>
        public static void RuntimeFiles_NeverBypassUnityObjectLifetime_AndZeroHotLoopDiskChecks()
        {
            string cursor = AppDomain.CurrentDomain.BaseDirectory;
            string modRoot = null;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cursor); depth++)
            {
                string candidate = Path.Combine(cursor, "mods", "Regiments.RedStormRadioNet");
                if (Directory.Exists(candidate))
                {
                    modRoot = candidate;
                    break;
                }
                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent != null ? parent.FullName : null;
            }

            AssertEx.True(modRoot != null, "Could not locate mods/Regiments.RedStormRadioNet directory.");
            string[] csFiles = Directory.GetFiles(modRoot, "*.cs", SearchOption.AllDirectories);
            AssertEx.True(csFiles.Length >= 5, "Expected at least 5 .cs files in mods/Regiments.RedStormRadioNet.");

            foreach (string file in csFiles)
            {
                string rel = file.Substring(modRoot.Length).Replace('\\', '/');
                if (rel.IndexOf("/obj/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rel.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                string[] rawLines = File.ReadAllLines(file);
                for (int lineIdx = 0; lineIdx < rawLines.Length; lineIdx++)
                {
                    string codeLine = rawLines[lineIdx];
                    int commentPos = codeLine.IndexOf("//", StringComparison.Ordinal);
                    if (commentPos >= 0)
                        codeLine = codeLine.Substring(0, commentPos);

                    AssertEx.False(codeLine.Contains("(object)"),
                        $"Forbidden '(object)' cast in {rel}:{lineIdx + 1} (must use UnityEngine.Object overloaded == / != null).");
                    AssertEx.False(codeLine.Contains("File.Exists"),
                        $"Forbidden File.Exists call in {rel}:{lineIdx + 1} (voice packs must be indexed once into RAM at startup).");
                }
            }

            string catalogText = File.ReadAllText(Path.Combine(modRoot, "Core", "RadioAudioCatalogAndMath.cs"));
            AssertEx.False(catalogText.Contains("UnityEngine"),
                "RadioAudioCatalogAndMath.cs must remain 100% pure System.* C# with zero UnityEngine references.");
        }

        public static void HasQueuedTier4Critical_OnlyTrueForNonExpiredTier4()
        {
            var sched = new RadioTrafficScheduler();
            // Routine Tier-3 flank hit must NOT report Tier-4 preemption
            var flankHit = RadioEventInput.CreateArmorHit(
                platoonId: 101,
                platoonOrdinal: 1,
                nationalityEnumId: 0,
                unitShortName: "M1A1",
                stress: eRadioStressTier.High,
                cardinalDir: "North",
                isFrontalHit: false,
                didPenetrate: true,
                isAtgm: false);
            AssertEx.True(sched.TrySubmitEvent(flankHit, 10.0f));
            AssertEx.False(sched.HasQueuedTier4Critical(10.5f), "Queued Tier-3 hit must not trigger Tier-4 preemption.");

            // Tier-4 SIGINT warning must report true while fresh, then false once >5.0s TTL expires
            var sigint = RadioEventInput.CreateSigintWarning(nationalityEnumId: 0, cardinalDir: string.Empty, waveId: 1);
            AssertEx.True(sched.TrySubmitEvent(sigint, 11.0f));
            AssertEx.True(sched.HasQueuedTier4Critical(12.0f), "Fresh Tier-4 SIGINT warning must report Tier-4 preemption.");
            AssertEx.False(sched.HasQueuedTier4Critical(17.5f), "Expired Tier-4 SIGINT warning (>5s TTL) must be purged and return false.");
        }
    }
}
