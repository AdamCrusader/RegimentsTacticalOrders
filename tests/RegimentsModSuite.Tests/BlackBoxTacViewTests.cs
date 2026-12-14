using System;
using System.Collections.Generic;
using System.IO;
using Regiments.BlackBoxTacView;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    internal static class BlackBoxTacViewTests
    {
        /// <summary>
        /// Assertion 1 (Review Focus #2):
        /// Mid-battle F7 (revealUnspottedEnemies: false) MUST strip unspotted enemy tracks
        /// (WasSpottedByPlayerAtTick == false), omit hits on unspotted enemy targets, and mask
        /// shooter origin coordinates (HasShooterOrigin == false, ShooterPos == Zero, ShooterUnitId == -1)
        /// when an unspotted enemy shoots a friendly/spotted unit.
        /// Post-battle TacView (revealUnspottedEnemies: true) MUST reveal full two-sided Red + Blue tracks
        /// and exact shooter origins.
        /// </summary>
        public static void SampleFrameAt_MidBattleMasksUnspottedEnemiesAndOrigins_PostBattleRevealsAll()
        {
            const int tickCount = 50;
            const float dt = 0.1f;

            var blueTankTicks = new RbbTickPose[tickCount];
            var spottedRedBmpTicks = new RbbTickPose[tickCount];
            var hiddenRedAtgmTicks = new RbbTickPose[tickCount];

            for (int t = 0; t < tickCount; t++)
            {
                blueTankTicks[t] = new RbbTickPose(
                    position: new Float2(1000f + t * 1.5f, 2000f),
                    altitudeMeters: 42.0f,
                    headingDeg: 90f,
                    healthRatio: t >= 20 ? 0.75f : 1.0f,
                    suppressionRatio: t >= 20 ? 0.30f : 0.0f,
                    wasSpottedByPlayerAtTick: true,
                    isAlive: true);

                spottedRedBmpTicks[t] = new RbbTickPose(
                    position: new Float2(1800f - t * 1.0f, 2050f),
                    altitudeMeters: 45.0f,
                    headingDeg: 270f,
                    healthRatio: 0.80f,
                    suppressionRatio: 0.20f,
                    wasSpottedByPlayerAtTick: true,
                    isAlive: true);

                // Hidden Red ATGM team sitting in a treeline, never spotted during this 5s chunk
                hiddenRedAtgmTicks[t] = new RbbTickPose(
                    position: new Float2(2650f, 2400f),
                    altitudeMeters: 68.5f,
                    headingDeg: 255f,
                    healthRatio: 1.0f,
                    suppressionRatio: 0.0f,
                    wasSpottedByPlayerAtTick: false,
                    isAlive: true);
            }

            var tracks = new List<RbbUnitTrack>
            {
                new RbbUnitTrack(101, "1/A M1A1", isFriendlyToPlayer: true, eRbbUnitRole.Tank, isAirUnit: false, blueTankTicks),
                new RbbUnitTrack(201, "2-MSV BMP-2", isFriendlyToPlayer: false, eRbbUnitRole.MechanizedInfantry, isAirUnit: false, spottedRedBmpTicks),
                new RbbUnitTrack(202, "Konkurs ATGM", isFriendlyToPlayer: false, eRbbUnitRole.Atgm, isAirUnit: false, hiddenRedAtgmTicks),
            };

            var events = new List<RbbCombatEvent>
            {
                // Unspotted Red ATGM hits friendly Blue M1A1 from hidden treeline (2650, 2400)
                new RbbCombatEvent(
                    timeSec: 2.0f,
                    kind: eRbbCombatEventKind.DamageHit,
                    ballisticCategory: eRbbBallisticCategory.Atgm,
                    shooterUnitId: 202,
                    targetUnitId: 101,
                    isShooterFriendlyToPlayer: false,
                    isTargetFriendlyToPlayer: true,
                    wasShooterSpotted: false,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: new Float2(2650f, 2400f),
                    shooterAltMeters: 68.5f,
                    targetPos: new Float2(1030f, 2000f),
                    targetAltMeters: 42.0f,
                    damageAmount: 25f),

                // Spotted Red BMP-2 exchanges fire with friendly Blue M1A1
                new RbbCombatEvent(
                    timeSec: 2.2f,
                    kind: eRbbCombatEventKind.DamageHit,
                    ballisticCategory: eRbbBallisticCategory.KineticSabot,
                    shooterUnitId: 201,
                    targetUnitId: 101,
                    isShooterFriendlyToPlayer: false,
                    isTargetFriendlyToPlayer: true,
                    wasShooterSpotted: true,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: new Float2(1778f, 2050f),
                    shooterAltMeters: 45.0f,
                    targetPos: new Float2(1033f, 2000f),
                    targetAltMeters: 42.0f,
                    damageAmount: 10f),

                // Friendly blind artillery splashes unspotted Red ATGM team in FoW (must not leak hit-confirm mid-battle!)
                new RbbCombatEvent(
                    timeSec: 2.4f,
                    kind: eRbbCombatEventKind.ArtilleryImpact,
                    ballisticCategory: eRbbBallisticCategory.HighExplosive,
                    shooterUnitId: 105,
                    targetUnitId: 202,
                    isShooterFriendlyToPlayer: true,
                    isTargetFriendlyToPlayer: false,
                    wasShooterSpotted: true,
                    wasTargetSpotted: false,
                    hasShooterOrigin: true,
                    shooterPos: new Float2(-500f, 1200f),
                    shooterAltMeters: 35.0f,
                    targetPos: new Float2(2650f, 2400f),
                    targetAltMeters: 68.5f,
                    damageAmount: 18f),
            };

            var chunk = new RbbKeyframeChunk(
                chunkIndex: 0,
                startTimeSec: 0f,
                tickIntervalSec: dt,
                tickCount: tickCount,
                tracks: tracks,
                events: events);

            List<RbbKeyframeChunk> decoded;
            using (var ms = new MemoryStream())
            {
                RbbTelemetryCodec.EncodeChunk(chunk, ms);
                ms.Position = 0;
                decoded = RbbTelemetryCodec.ReadAllValidChunks(ms);
            }

            AssertEx.Equal(1, decoded.Count, "Single encoded chunk must round-trip cleanly.");

            // 1. Mid-battle query (revealUnspottedEnemies: false)
            RbbFrameSnapshot midBattle = RbbReplayQuery.SampleFrameAt(decoded, timeSec: 2.5f, revealUnspottedEnemies: false);
            AssertEx.False(midBattle.RevealsUnspottedEnemies, "Mid-battle snapshot must report RevealsUnspottedEnemies == false.");
            AssertEx.Equal(2, midBattle.Units.Count, "Mid-battle FoW filter must strip unspotted enemy ATGM track (unit 202).");

            bool foundBlue = false;
            bool foundSpottedRed = false;
            foreach (RbbUnitPoseSnapshot u in midBattle.Units)
            {
                AssertEx.True(u.UnitId != 202, "Unspotted enemy unit 202 must NEVER appear in mid-battle F7 snapshot.");
                if (u.UnitId == 101) foundBlue = true;
                if (u.UnitId == 201) foundSpottedRed = true;
            }
            AssertEx.True(foundBlue && foundSpottedRed, "Friendly and spotted enemy tracks must remain visible mid-battle.");

            // Blind hit on unspotted enemy 202 must be stripped; unspotted shooter 202 origin must be masked!
            AssertEx.Equal(2, midBattle.Events.Count, "Blind hit on unspotted enemy target must be stripped mid-battle.");
            RbbCombatEvent maskedAtgmHit = default;
            RbbCombatEvent visibleBmpHit = default;
            foreach (RbbCombatEvent ev in midBattle.Events)
            {
                AssertEx.True(ev.TargetUnitId != 202, "Impact on unspotted enemy target 202 must not leak mid-battle.");
                if (ev.BallisticCategory == eRbbBallisticCategory.Atgm)
                    maskedAtgmHit = ev;
                else if (ev.BallisticCategory == eRbbBallisticCategory.KineticSabot)
                    visibleBmpHit = ev;
            }

            AssertEx.False(maskedAtgmHit.HasShooterOrigin, "Unspotted shooter origin flag must be false mid-battle.");
            AssertEx.Equal(-1, maskedAtgmHit.ShooterUnitId, "Unspotted shooter unit ID must be masked (-1) mid-battle.");
            AssertEx.Near(0f, maskedAtgmHit.ShooterPos.X, 1e-3f, "Unspotted shooter X coordinate must be zeroed mid-battle.");
            AssertEx.Near(0f, maskedAtgmHit.ShooterPos.Z, 1e-3f, "Unspotted shooter Z coordinate must be zeroed mid-battle.");
            AssertEx.Near(0f, maskedAtgmHit.ShooterAltMeters, 1e-3f, "Unspotted shooter altitude must be zeroed mid-battle.");
            AssertEx.Near(1030f, maskedAtgmHit.TargetPos.X, 0.5f, "Friendly target impact position remains intact.");

            AssertEx.True(visibleBmpHit.HasShooterOrigin, "Spotted enemy shooter origin must remain visible mid-battle.");
            AssertEx.Equal(201, visibleBmpHit.ShooterUnitId);
            AssertEx.Near(1778f, visibleBmpHit.ShooterPos.X, 0.5f);

            // 2. Post-battle query (revealUnspottedEnemies: true)
            RbbFrameSnapshot postBattle = RbbReplayQuery.SampleFrameAt(decoded, timeSec: 2.5f, revealUnspottedEnemies: true);
            AssertEx.True(postBattle.RevealsUnspottedEnemies, "Post-battle snapshot must report RevealsUnspottedEnemies == true.");
            AssertEx.Equal(3, postBattle.Units.Count, "Post-battle God's-Eye TacView must reveal all 3 tracks (including hidden unit 202).");
            AssertEx.Equal(3, postBattle.Events.Count, "Post-battle God's-Eye TacView must reveal all 3 combat events.");

            bool revealedHiddenTrack = false;
            foreach (RbbUnitPoseSnapshot u in postBattle.Units)
            {
                if (u.UnitId == 202)
                {
                    revealedHiddenTrack = true;
                    AssertEx.Near(2650f, u.Position.X, 0.5f);
                    AssertEx.Near(2400f, u.Position.Z, 0.5f);
                }
            }
            AssertEx.True(revealedHiddenTrack, "Hidden ATGM unit 202 must be revealed post-battle.");

            bool revealedHiddenAtgmOrigin = false;
            foreach (RbbCombatEvent ev in postBattle.Events)
            {
                if (ev.BallisticCategory == eRbbBallisticCategory.Atgm)
                {
                    revealedHiddenAtgmOrigin = true;
                    AssertEx.True(ev.HasShooterOrigin, "Post-battle ATGM event must reveal shooter origin.");
                    AssertEx.Equal(202, ev.ShooterUnitId);
                    AssertEx.Near(2650f, ev.ShooterPos.X, 0.5f);
                    AssertEx.Near(2400f, ev.ShooterPos.Z, 0.5f);
                    AssertEx.Near(68.5f, ev.ShooterAltMeters, 0.2f);
                }
            }
            AssertEx.True(revealedHiddenAtgmOrigin, "Post-battle ATGM event origin must be fully restored.");
        }

        /// <summary>
        /// Assertion 2 (Review Focus #3):
        /// Simulates an Alt+F4 / crash mid-flush by truncating trailing bytes (as well as corrupting a trailing
        /// CRC payload) after writing 6 complete 5.0s chunks; verifies ReadAllValidChunks recovers all 5 complete
        /// preceding chunks cleanly with zero exceptions.
        /// </summary>
        public static void ReadAllValidChunks_TruncatedTailBytes_RecoversAllComplete5sChunksCleanly()
        {
            byte[] fiveChunksBytes;
            byte[] sixChunksBytes;

            using (var ms = new MemoryStream())
            {
                for (int c = 0; c < 5; c++)
                {
                    RbbTelemetryCodec.EncodeChunk(BuildSyntheticChunk(c, platoonCount: 12), ms);
                }
                fiveChunksBytes = ms.ToArray();

                RbbTelemetryCodec.EncodeChunk(BuildSyntheticChunk(5, platoonCount: 12), ms);
                sixChunksBytes = ms.ToArray();
            }

            AssertEx.True(sixChunksBytes.Length > fiveChunksBytes.Length + 20, "6th chunk must append header + compressed payload bytes.");

            // Case A: Truncate halfway through the 6th chunk's compressed payload
            int midSixthPayloadLen = fiveChunksBytes.Length + ((sixChunksBytes.Length - fiveChunksBytes.Length) / 2);
            using (var truncatedPayloadStream = new MemoryStream(sixChunksBytes, 0, midSixthPayloadLen, writable: false))
            {
                List<RbbKeyframeChunk> recovered = RbbTelemetryCodec.ReadAllValidChunks(truncatedPayloadStream);
                AssertEx.Equal(5, recovered.Count, "Truncated 6th chunk payload must recover all 5 complete 5s chunks cleanly.");
                AssertEx.Near(0f, recovered[0].StartTimeSec, 1e-4f);
                AssertEx.Near(20f, recovered[4].StartTimeSec, 1e-4f);
            }

            // Case B: Truncate 5 bytes into the 6th chunk's 13-byte frame header
            int midSixthHeaderLen = fiveChunksBytes.Length + 5;
            using (var truncatedHeaderStream = new MemoryStream(sixChunksBytes, 0, midSixthHeaderLen, writable: false))
            {
                List<RbbKeyframeChunk> recovered = RbbTelemetryCodec.ReadAllValidChunks(truncatedHeaderStream);
                AssertEx.Equal(5, recovered.Count, "Truncated 6th chunk header must recover all 5 complete 5s chunks cleanly.");
            }

            // Case C: Flip a bit inside the 6th chunk's compressed payload (CRC32 mismatch)
            byte[] corruptedTail = (byte[])sixChunksBytes.Clone();
            corruptedTail[corruptedTail.Length - 3] ^= 0x5A;
            using (var crcMismatchStream = new MemoryStream(corruptedTail, writable: false))
            {
                List<RbbKeyframeChunk> recovered = RbbTelemetryCodec.ReadAllValidChunks(crcMismatchStream);
                AssertEx.Equal(5, recovered.Count, "CRC32 mismatch on corrupted 6th chunk must stop cleanly after chunk 4.");
            }
        }

        /// <summary>
        /// Assertion 3:
        /// Encodes a full 30-minute (360 chunks x 5.0s = 18,000 ticks at 10 Hz) 80-platoon synthetic battle
        /// with realistic mix of maneuvering assault echelons, stationary defilade/artillery batteries, and
        /// regular combat events; verifies compressed .rbb output is strictly under 4 MB (4,194,304 bytes).
        /// </summary>
        public static void EncodeChunk_30Minute80PlatoonBattle_CompressesUnder4MB()
        {
            const int totalChunks = 360; // 360 * 5.0s = 1,800s = 30.0 minutes (18,000 ticks at 10 Hz)
            const int platoonCount = 80;
            const long maxAllowedBytes = 4L * 1024L * 1024L; // 4 MB strict ceiling

            using (var ms = new MemoryStream(capacity: 2 * 1024 * 1024))
            {
                for (int c = 0; c < totalChunks; c++)
                {
                    RbbKeyframeChunk chunk = BuildSyntheticChunk(c, platoonCount);
                    RbbTelemetryCodec.EncodeChunk(chunk, ms);
                }

                long compressedBytes = ms.Length;
                AssertEx.True(compressedBytes > 1024, "Encoded 30-minute stream must be non-trivial.");
                AssertEx.True(
                    compressedBytes < maxAllowedBytes,
                    $"30-minute 80-platoon .rbb size ({compressedBytes} bytes) must stay strictly under 4 MB ({maxAllowedBytes} bytes).");

                // Verify RBB1 magic header on output stream and spot-check round-trip decoding of first & last chunks
                ms.Position = 0;
                AssertEx.Equal((int)'R', ms.ReadByte());
                AssertEx.Equal((int)'B', ms.ReadByte());
                AssertEx.Equal((int)'B', ms.ReadByte());
                AssertEx.Equal((int)'1', ms.ReadByte());

                ms.Position = 0;
                List<RbbKeyframeChunk> decoded = RbbTelemetryCodec.ReadAllValidChunks(ms);
                AssertEx.Equal(totalChunks, decoded.Count, "All 360 chunks (18,000 ticks) must decode cleanly.");

                RbbFrameSnapshot lateFrame = RbbReplayQuery.SampleFrameAt(decoded, timeSec: 1797.5f, revealUnspottedEnemies: true);
                AssertEx.Equal(platoonCount, lateFrame.Units.Count, "All 80 platoons must be recoverable near the 30-minute mark.");
            }
        }

        /// <summary>
        /// Assertion 4:
        /// Feeds 25 minutes of sporadic low-intensity skirmish hits mixed with 4 dense high-intensity combat spikes
        /// (including closely spaced multi-kill clusters within 1-2s of each other) into NewsreelDirectorLogic;
        /// verifies non-overlapping cuts ordered chronologically, capturing the peak kills/wipes, and staying
        /// strictly <= 90.0s total duration.
        /// </summary>
        public static void BuildHighlightCuts_SelectsNonOverlappingPeakActionCutsUnder90Seconds()
        {
            var events = new List<RbbCombatEvent>();

            // 80 sporadic low-intensity rifle/autocannon scratches every 18s over 1,440s (24 min)
            for (int i = 0; i < 80; i++)
            {
                float t = 10f + i * 18f;
                events.Add(new RbbCombatEvent(
                    timeSec: t,
                    kind: eRbbCombatEventKind.DamageHit,
                    ballisticCategory: eRbbBallisticCategory.SmallArms,
                    shooterUnitId: 101,
                    targetUnitId: 201,
                    isShooterFriendlyToPlayer: true,
                    isTargetFriendlyToPlayer: false,
                    wasShooterSpotted: true,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: new Float2(500f, 500f),
                    shooterAltMeters: 30f,
                    targetPos: new Float2(750f, 520f),
                    targetAltMeters: 31f,
                    damageAmount: 1.5f));
            }

            // 4 massive combined-arms combat spikes (each with dense overlapping bursts inside 2.5 seconds)
            float[] spikeTimes = { 185f, 520f, 940f, 1315f };
            Float2[] spikeLocations =
            {
                new Float2(1400f, -600f),
                new Float2(-950f, 1820f),
                new Float2(2200f, 1100f),
                new Float2(310f, 2750f),
            };

            for (int s = 0; s < spikeTimes.Length; s++)
            {
                float baseT = spikeTimes[s];
                Float2 loc = spikeLocations[s];

                events.Add(new RbbCombatEvent(
                    timeSec: baseT,
                    kind: eRbbCombatEventKind.UnitKill,
                    ballisticCategory: eRbbBallisticCategory.KineticSabot,
                    shooterUnitId: 10 + s,
                    targetUnitId: 210 + s,
                    isShooterFriendlyToPlayer: true,
                    isTargetFriendlyToPlayer: false,
                    wasShooterSpotted: true,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: loc + new Float2(-800f, -200f),
                    shooterAltMeters: 45f,
                    targetPos: loc,
                    targetAltMeters: 40f,
                    damageAmount: 40f));

                events.Add(new RbbCombatEvent(
                    timeSec: baseT + 0.8f,
                    kind: s == 1 ? eRbbCombatEventKind.AirDowned : eRbbCombatEventKind.UnitKill,
                    ballisticCategory: s == 1 ? eRbbBallisticCategory.AntiAir : eRbbBallisticCategory.Atgm,
                    shooterUnitId: 20 + s,
                    targetUnitId: 220 + s,
                    isShooterFriendlyToPlayer: true,
                    isTargetFriendlyToPlayer: false,
                    wasShooterSpotted: true,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: loc + new Float2(-650f, 150f),
                    shooterAltMeters: 48f,
                    targetPos: loc + new Float2(25f, -15f),
                    targetAltMeters: s == 1 ? 140f : 41f,
                    damageAmount: 55f));

                events.Add(new RbbCombatEvent(
                    timeSec: baseT + 1.6f,
                    kind: eRbbCombatEventKind.PlatoonWiped,
                    ballisticCategory: eRbbBallisticCategory.HighExplosive,
                    shooterUnitId: 30 + s,
                    targetUnitId: 230 + s,
                    isShooterFriendlyToPlayer: true,
                    isTargetFriendlyToPlayer: false,
                    wasShooterSpotted: true,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: loc + new Float2(-1200f, 0f),
                    shooterAltMeters: 52f,
                    targetPos: loc + new Float2(10f, 12f),
                    targetAltMeters: 40f,
                    damageAmount: 80f));
            }

            List<NewsreelCut> cuts = NewsreelDirectorLogic.BuildHighlightCuts(events, maxTotalSeconds: 90f);
            AssertEx.True(cuts.Count >= 4, "Highlight reel must include at least the 4 major combat spikes.");

            float totalDuration = 0f;
            for (int i = 0; i < cuts.Count; i++)
            {
                NewsreelCut cut = cuts[i];
                AssertEx.True(cut.DurationSec > 0f, "Each newsreel cut must have positive duration.");
                AssertEx.True(cut.StartTimeSec >= 0f, "Newsreel cut StartTimeSec must be >= 0.");
                AssertEx.True(cut.IntensityScore > 0f, "Newsreel cut IntensityScore must be positive.");
                totalDuration += cut.DurationSec;

                if (i > 0)
                {
                    AssertEx.True(
                        cuts[i - 1].EndTimeSec <= cut.StartTimeSec + 1e-4f,
                        $"Newsreel cuts must be non-overlapping and chronological: cut[{i - 1}] ended at {cuts[i - 1].EndTimeSec}, cut[{i}] started at {cut.StartTimeSec}.");
                }
            }

            AssertEx.True(
                totalDuration <= 90.001f,
                $"Total newsreel highlight duration ({totalDuration:0.###}s) must never exceed 90.0s.");

            // Verify every one of the 4 major spikes is covered by exactly one non-overlapping cut with world-space focus near the action
            for (int s = 0; s < spikeTimes.Length; s++)
            {
                float spikeT = spikeTimes[s] + 0.8f;
                int coveringCuts = 0;
                foreach (NewsreelCut cut in cuts)
                {
                    if (spikeT >= cut.StartTimeSec - 1e-3f && spikeT <= cut.EndTimeSec + 1e-3f)
                    {
                        coveringCuts++;
                        float focusDist = Float2.Distance(cut.FocusPosition, spikeLocations[s]);
                        AssertEx.True(
                            focusDist < 80f,
                            $"Spike {s} focus position {cut.FocusPosition} must track world-space combat coordinates {spikeLocations[s]} (dist={focusDist:0.1f}m).");
                    }
                }
                AssertEx.Equal(1, coveringCuts, $"Major combat spike at t={spikeTimes[s]}s must be covered by exactly 1 cut.");
            }

            // Also verify tight budget cap (e.g. 15s cap selects only top peak cuts <= 15s)
            List<NewsreelCut> tightCuts = NewsreelDirectorLogic.BuildHighlightCuts(events, maxTotalSeconds: 15f);
            float tightTotal = 0f;
            foreach (NewsreelCut c in tightCuts)
                tightTotal += c.DurationSec;
            AssertEx.True(tightCuts.Count >= 2, "15s tight budget should fit at least 2 high-intensity cuts.");
            AssertEx.True(tightTotal <= 15.001f, $"Tight budget total ({tightTotal:0.###}s) must stay <= 15s.");
        }

        /// <summary>
        /// Assertion 5 (Fix Round 1 — Finding 1):
        /// In Campaign / Procedural Operations (skipPostBattleScreen == true), GameController.EndSession sets
        /// isEndOfSession = true and calls GameController.UnloadSession(), which closes recording (isSessionRecording = false)
        /// and shows PostPhaseMenu while keeping the 3D scene loaded (isInScene == true, isSceneSetupDone == true).
        /// Verifies EvaluateRecorderUpdateLifecycle holds ended/unloading state and NEVER calls StartNewSession
        /// while isEndOfSession or isMapUnloading is true.
        /// </summary>
        public static void RecorderUpdateLifecycle_PostPhaseMenuAfterUnloadSession_HoldsChunksAndNeverRestarts()
        {
            // Active battle, recording already closed by UnloadSession on PostPhaseMenu (isEndOfSession == true)
            eRecorderUpdateAction postPhaseAction = BlackBoxLifecycleGuards.EvaluateRecorderUpdateLifecycle(
                isInScene: true,
                isSceneSetupDone: true,
                isEndOfSession: true,
                isMapUnloading: false,
                isSessionRecording: false,
                isPaused: true,
                isTacViewActive: false);
            AssertEx.Equal(
                eRecorderUpdateAction.HoldEndedOrUnloading,
                postPhaseAction,
                "PostPhaseMenu after UnloadSession (isEndOfSession=true, isSessionRecording=false) must hold chunks and never restart session.");

            // Map unloading transition with isSessionRecording == false must also hold and never restart
            eRecorderUpdateAction unloadingAction = BlackBoxLifecycleGuards.EvaluateRecorderUpdateLifecycle(
                isInScene: true,
                isSceneSetupDone: true,
                isEndOfSession: false,
                isMapUnloading: true,
                isSessionRecording: false,
                isPaused: false,
                isTacViewActive: false);
            AssertEx.Equal(
                eRecorderUpdateAction.HoldEndedOrUnloading,
                unloadingAction,
                "Active map unloading must never start a spurious 0.0s recording session.");

            // Genuine new battle scene (isInScene=true, isSceneSetupDone=true, !isEndOfSession, !isMapUnloading, !isSessionRecording)
            eRecorderUpdateAction freshBattleAction = BlackBoxLifecycleGuards.EvaluateRecorderUpdateLifecycle(
                isInScene: true,
                isSceneSetupDone: true,
                isEndOfSession: false,
                isMapUnloading: false,
                isSessionRecording: false,
                isPaused: true,
                isTacViewActive: false);
            AssertEx.Equal(
                eRecorderUpdateAction.StartNewSession,
                freshBattleAction,
                "Fresh loaded battle scene with isEndOfSession=false and isMapUnloading=false must start recording.");
        }

        /// <summary>
        /// Assertion 6 (Fix Round 1 — Finding 2):
        /// Verifies EnterTacView blocks re-entrant calls while IsTacViewActive is true (preventing _savedCamera
        /// and _hidPostBattleFadeGroup / _hidPostPhaseFadeGroup clobbering), allows transitioning to Newsreel
        /// when requested inside active TacView, and hides injected end-of-battle uGUI buttons whenever
        /// IsTacViewActive, IsHudHiddenByPlayer ('I' key), !isEndOfSession, or !isParentPanelVisible.
        /// </summary>
        public static void TacViewReentrancyAndInjectedButtonVisibility_BlocksDoubleEnterAndSyncsWithFadeGroupAndHudHide()
        {
            AssertEx.Equal(
                eEnterTacViewDecision.EnterFresh,
                BlackBoxLifecycleGuards.EvaluateEnterTacViewRequest(
                    isInScene: true,
                    isSceneSetupDone: true,
                    hasRecorder: true,
                    isTacViewActive: false,
                    isNewsreelActive: false,
                    startNewsreel: false));

            AssertEx.Equal(
                eEnterTacViewDecision.AlreadyActiveNoOp,
                BlackBoxLifecycleGuards.EvaluateEnterTacViewRequest(
                    isInScene: true,
                    isSceneSetupDone: true,
                    hasRecorder: true,
                    isTacViewActive: true,
                    isNewsreelActive: false,
                    startNewsreel: false),
                "Re-clicking [INSPECT 3D TACVIEW (F7)] while IsTacViewActive==true must be a strict no-op.");

            AssertEx.Equal(
                eEnterTacViewDecision.AlreadyActiveStartNewsreel,
                BlackBoxLifecycleGuards.EvaluateEnterTacViewRequest(
                    isInScene: true,
                    isSceneSetupDone: true,
                    hasRecorder: true,
                    isTacViewActive: true,
                    isNewsreelActive: false,
                    startNewsreel: true),
                "Requesting startNewsreel while TacView scrubber is open should start newsreel without re-entering TacView.");

            AssertEx.Equal(
                eEnterTacViewDecision.AlreadyActiveNoOp,
                BlackBoxLifecycleGuards.EvaluateEnterTacViewRequest(
                    isInScene: true,
                    isSceneSetupDone: true,
                    hasRecorder: true,
                    isTacViewActive: true,
                    isNewsreelActive: true,
                    startNewsreel: true));

            // Injected uGUI button visibility truth table
            AssertEx.True(
                BlackBoxLifecycleGuards.ShouldShowInjectedEndOfBattleButton(
                    isInScene: true,
                    isEndOfSession: true,
                    isTacViewActive: false,
                    isHudHidden: false,
                    isParentPanelVisible: true),
                "Button must show on visible end-of-battle results panel when TacView is closed and HUD is visible.");

            AssertEx.False(
                BlackBoxLifecycleGuards.ShouldShowInjectedEndOfBattleButton(
                    isInScene: true,
                    isEndOfSession: true,
                    isTacViewActive: true,
                    isHudHidden: false,
                    isParentPanelVisible: true),
                "Button must hide while IsTacViewActive is true.");

            AssertEx.False(
                BlackBoxLifecycleGuards.ShouldShowInjectedEndOfBattleButton(
                    isInScene: true,
                    isEndOfSession: true,
                    isTacViewActive: false,
                    isHudHidden: true,
                    isParentPanelVisible: true),
                "Button must hide when player toggles HUD off via 'I' key (eGUIToggleModes.None).");

            AssertEx.False(
                BlackBoxLifecycleGuards.ShouldShowInjectedEndOfBattleButton(
                    isInScene: true,
                    isEndOfSession: true,
                    isTacViewActive: false,
                    isHudHidden: false,
                    isParentPanelVisible: false),
                "Button must hide when PostPhaseMenu.Hide() or PostBattleStats FadeGroup is hidden.");
        }

        /// <summary>
        /// Assertion 7 (Fix Round 2 — UnityEngine.Object Lifetime Guard):
        /// Verifies no runtime source file in mods/Regiments.BlackBoxTacView/ bypasses Unity's overloaded
        /// UnityEngine.Object == / != null check via raw (object) reference casts (which evaluate non-null
        /// on destroyed scene objects and throw MissingReferenceException after battle scene unload).
        /// </summary>
        public static void RuntimeFiles_NeverBypassUnityObjectLifetimeWithObjectCast()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cursor = baseDir;
            string modDir = null;

            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cursor); depth++)
            {
                string candidate = Path.Combine(cursor, "mods", "Regiments.BlackBoxTacView");
                if (Directory.Exists(candidate))
                {
                    modDir = candidate;
                    break;
                }
                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent != null ? parent.FullName : null;
            }

            AssertEx.True(modDir != null, $"Could not locate mods/Regiments.BlackBoxTacView from test base directory '{baseDir}'.");

            string[] csFiles = Directory.GetFiles(modDir, "*.cs", SearchOption.AllDirectories);
            AssertEx.True(csFiles.Length >= 4, "Expected at least 4 C# source files under mods/Regiments.BlackBoxTacView.");

            foreach (string file in csFiles)
            {
                string text = File.ReadAllText(file);
                AssertEx.False(
                    text.Contains("(object)"),
                    $"File '{Path.GetFileName(file)}' contains '(object)' cast which can bypass UnityEngine.Object m_CachedPtr lifetime checks.");
            }
        }

        private static RbbKeyframeChunk BuildSyntheticChunk(int chunkIndex, int platoonCount)
        {
            const int tickCount = 50;
            const float dt = 0.1f;
            float chunkStartSec = chunkIndex * 5.0f;

            var tracks = new List<RbbUnitTrack>(platoonCount);
            for (int p = 0; p < platoonCount; p++)
            {
                bool isFriendly = p < (platoonCount / 2);
                // Realistic battle tempo: ~45% maneuvering platoons in any given 5s window, ~55% holding defilade/overwatch/artillery
                bool isMovingThisChunk = ((p + chunkIndex) % 9) < 4;
                eRbbUnitRole role = (eRbbUnitRole)((p % 8) + 1);
                bool isAir = role == eRbbUnitRole.Helicopter || role == eRbbUnitRole.FixedWing;

                float baseX = -3500f + (p % 10) * 720f + (isMovingThisChunk ? chunkIndex * 4.5f : 0f);
                float baseZ = (isFriendly ? -2200f : 2200f) + (p / 10) * 380f;
                float vx = isMovingThisChunk ? (isFriendly ? 1.1f : -1.1f) : 0f;
                float vz = isMovingThisChunk ? (isFriendly ? 1.4f : -1.4f) : 0f;
                float heading = isFriendly ? 35f : 215f;
                float alt = isAir ? 120f : 38f;
                bool spotted = isFriendly || ((p + chunkIndex) % 3 == 0);

                var ticks = new RbbTickPose[tickCount];
                for (int t = 0; t < tickCount; t++)
                {
                    ticks[t] = new RbbTickPose(
                        position: new Float2(baseX + vx * t, baseZ + vz * t),
                        altitudeMeters: alt,
                        headingDeg: heading,
                        healthRatio: 0.85f,
                        suppressionRatio: isMovingThisChunk ? 0.15f : 0f,
                        wasSpottedByPlayerAtTick: spotted,
                        isAlive: true);
                }

                tracks.Add(new RbbUnitTrack(
                    unitId: 1000 + p,
                    callsign: isFriendly ? $"B-{p:D2}" : $"R-{p:D2}",
                    isFriendlyToPlayer: isFriendly,
                    role: role,
                    isAirUnit: isAir,
                    ticks: ticks));
            }

            var events = new List<RbbCombatEvent>(2)
            {
                new RbbCombatEvent(
                    timeSec: chunkStartSec + 1.8f,
                    kind: (chunkIndex % 15 == 0) ? eRbbCombatEventKind.UnitKill : eRbbCombatEventKind.DamageHit,
                    ballisticCategory: (eRbbBallisticCategory)(chunkIndex % 4),
                    shooterUnitId: 1000 + (chunkIndex % (platoonCount / 2)),
                    targetUnitId: 1000 + (platoonCount / 2) + (chunkIndex % (platoonCount / 2)),
                    isShooterFriendlyToPlayer: true,
                    isTargetFriendlyToPlayer: false,
                    wasShooterSpotted: true,
                    wasTargetSpotted: true,
                    hasShooterOrigin: true,
                    shooterPos: new Float2(-1200f, -800f),
                    shooterAltMeters: 40f,
                    targetPos: new Float2(400f, 650f),
                    targetAltMeters: 42f,
                    damageAmount: 22f),
            };

            return new RbbKeyframeChunk(
                chunkIndex: chunkIndex,
                startTimeSec: chunkStartSec,
                tickIntervalSec: dt,
                tickCount: tickCount,
                tracks: tracks,
                events: events);
        }
    }
}
