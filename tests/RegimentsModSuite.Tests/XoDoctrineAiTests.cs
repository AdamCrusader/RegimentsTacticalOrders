using System;
using System.Collections.Generic;
using System.IO;
using Regiments.XODoctrineAI;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    internal static class XoDoctrineAiTests
    {
        /// <summary>
        /// Assertion 1 (Review Focus #1):
        /// Any manual player order (!isInternalSopOrder / !SopOrderScope.IsIssuing) on an F6 screened platoon
        /// MUST immediately detach that platoon from the SOP roster so the 2 Hz SOP loop never countermands
        /// the player, whereas internal SOP reverse orders (isInternalSopOrder: true / SopOrderScope.Enter())
        /// MUST preserve the SOP assignment.
        /// </summary>
        public static void HandleOrderIssued_ManualPlayerOrder_DetachesImmediately()
        {
            var roster = new Dictionary<int, SopPlatoonState>();
            FlankScreenSopBrain.AssignPlatoon(roster, platoonId: 101, postPos: new Float2(400f, 800f), forwardDir: new Float2(0f, 1f), nowSec: 1.0f);
            FlankScreenSopBrain.AssignPlatoon(roster, platoonId: 102, postPos: new Float2(650f, 800f), forwardDir: new Float2(0f, 1f), nowSec: 1.0f);
            AssertEx.Equal(2, roster.Count, "Both flank platoons should be registered in SOP roster.");

            // Verify SopOrderScope re-entrancy and default state.
            AssertEx.False(SopOrderScope.IsIssuing, "SopOrderScope.IsIssuing must be false outside internal SOP dispatch.");
            using (SopOrderScope.Enter())
            {
                AssertEx.True(SopOrderScope.IsIssuing, "SopOrderScope.IsIssuing must be true inside internal SOP scope.");
                using (SopOrderScope.Enter())
                {
                    AssertEx.True(SopOrderScope.IsIssuing, "Nested SopOrderScope must keep IsIssuing true.");
                }
                AssertEx.True(SopOrderScope.IsIssuing, "Outer SopOrderScope must remain active after inner scope disposes.");

                bool detachedOnInternal = FlankScreenSopBrain.HandleOrderIssued(roster, platoonId: 101, isInternalSopOrder: SopOrderScope.IsIssuing);
                AssertEx.False(detachedOnInternal, "Internal SOP reverse order must NOT detach the platoon.");
                AssertEx.True(roster.ContainsKey(101), "Platoon 101 must remain under F6 Flank Screen SOP during internal SOP order.");
            }
            AssertEx.False(SopOrderScope.IsIssuing, "SopOrderScope.IsIssuing must reset to false after disposal.");

            // Manual player right-click order detaches platoon 101 immediately while leaving platoon 102 screened.
            bool detachedOnManual = FlankScreenSopBrain.HandleOrderIssued(roster, platoonId: 101, isInternalSopOrder: SopOrderScope.IsIssuing);
            AssertEx.True(detachedOnManual, "Manual player order must immediately detach screened platoon 101.");
            AssertEx.False(roster.ContainsKey(101), "Platoon 101 must be removed from SOP roster immediately.");
            AssertEx.True(roster.ContainsKey(102), "Sibling screened platoon 102 must remain active.");
            AssertEx.Equal(1, roster.Count);

            // Repeat manual order or order on unscreened platoon is a safe no-op returning false.
            AssertEx.False(FlankScreenSopBrain.HandleOrderIssued(roster, platoonId: 101, isInternalSopOrder: false));
            AssertEx.False(FlankScreenSopBrain.HandleOrderIssued(roster, platoonId: 999, isInternalSopOrder: false));
            AssertEx.False(FlankScreenSopBrain.HandleOrderIssued(null, platoonId: 102, isInternalSopOrder: false));

            // ToggleSelection & RemovePlatoon roster lifecycle checks.
            var groupSelection = new List<(int PlatoonId, Float2 CurrentPos, Float2 ForwardDir)>
            {
                (102, new Float2(650f, 800f), new Float2(0f, 1f)),
                (103, new Float2(900f, 800f), new Float2(0f, 1f)),
            };
            AssertEx.Equal(2, FlankScreenSopBrain.ToggleSelection(roster, groupSelection, nowSec: 2.0f),
                "Mixed selection must assign unscreened platoons so all selected platoons become screened.");
            AssertEx.Equal(0, FlankScreenSopBrain.ToggleSelection(roster, groupSelection, nowSec: 3.0f),
                "Pressing F6 again when all selected platoons are already screened must toggle them off.");

            FlankScreenSopBrain.AssignPlatoon(roster, platoonId: 104, postPos: new Float2(100f, 200f), forwardDir: Float2.Zero, nowSec: 4.0f);
            AssertEx.True(FlankScreenSopBrain.RemovePlatoon(roster, platoonId: 104));
            AssertEx.Equal(0, roster.Count);
        }

        /// <summary>
        /// Assertion 2 (Review Focus #2 & #3 + Global Constraint #1):
        /// - Screened units outside a cap zone never wander offensively toward weak enemies and never rotate to supply
        ///   trucks even at 0% ammo, and never spend player Supply/TA points.
        /// - On ATGM threat/hit (or superior armor penetration) outside a cap zone, the unit pops vehicle smoke,
        ///   reverses 180m directly away from the threat vector, pings a player alert, updates its post anchor to the
        ///   new 180m fallback slot, and enters a 15.0s survival cooldown so it neither spams reverse orders at 2 Hz
        ///   nor ever walks back into the kill-zone after cooldown expiry.
        /// </summary>
        public static void EvaluatePlatoon_AtgmHitOutsideCapZone_PopsSmokeAndReverses180mAwayFromThreat_AndUpdatesAnchorSoItNeverWalksBackIntoKillZone()
        {
            var initialPost = new Float2(1000f, 2000f);
            var north = new Float2(0f, 1f);
            var state = new SopPlatoonState(platoonId: 201, anchorPos: initialPost, forwardDir: north, assignedAtSec: 0f);

            // 1. Calm / nominal screening tick even with 0% ammo and a nearby weak spotted enemy:
            // ZERO offensive wandering and ZERO supply-truck rotation!
            var calmLowAmmoSnap = new SopPlatoonSnap(
                platoonId: 201,
                currentPos: initialPost,
                forwardDir: north,
                health01: 0.90f,
                isPanicked: false,
                isUnderAtgmThreat: false,
                tookSuperiorArmorPenetration: false,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: false,
                threatOriginPos: Float2.Zero,
                isInActiveCapZone: false,
                isSoleFriendlyInCapZone: false,
                hasSmokeAvailable: true,
                ammo01: 0.0f,
                hasSpottedWeakEnemyTarget: true);

            SopDecision calmDecision = FlankScreenSopBrain.EvaluatePlatoon(state, calmLowAmmoSnap, nowSec: 5.0f);
            AssertEx.Equal(eSopReaction.HoldPost, calmDecision.Reaction, "Low ammo or weak target must never cause offensive wandering or supply rotation.");
            AssertEx.False(calmDecision.ShouldIssueReverseOrder);
            AssertEx.False(calmDecision.ShouldPopSmoke);
            AssertEx.False(calmDecision.ShouldAlertPlayer);
            AssertEx.False(calmDecision.ShouldSpendSupplyOrTacAid);
            AssertEx.Near(initialPost.X, calmDecision.DestinationPos.X, 1e-3f);
            AssertEx.Near(initialPost.Z, calmDecision.DestinationPos.Z, 1e-3f);

            // 2. ATGM launch/hit from (1300, 2400) -> 500m away along (0.6, 0.8) bearing from (1000, 2000).
            // Expected reverse vector is (-0.6, -0.8) * 180m = (-108, -144) -> fallback post (892, 1856).
            var threatPos = new Float2(1300f, 2400f);
            var atgmSnap = new SopPlatoonSnap(
                platoonId: 201,
                currentPos: initialPost,
                forwardDir: new Float2(0.6f, 0.8f),
                health01: 0.82f,
                isPanicked: false,
                isUnderAtgmThreat: true,
                tookSuperiorArmorPenetration: false,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: true,
                threatOriginPos: threatPos,
                isInActiveCapZone: false,
                isSoleFriendlyInCapZone: false,
                hasSmokeAvailable: true);

            SopDecision survivalDecision = FlankScreenSopBrain.EvaluatePlatoon(state, atgmSnap, nowSec: 10.0f);
            AssertEx.Equal(eSopReaction.PopSmokeReverse180mAndAlert, survivalDecision.Reaction);
            AssertEx.True(survivalDecision.ShouldPopSmoke, "Must pop vehicle smoke before reversing.");
            AssertEx.True(survivalDecision.ShouldIssueReverseOrder, "Must issue 180m reverse order.");
            AssertEx.True(survivalDecision.ShouldAlertPlayer, "Must alert player when flank screen falls back.");
            AssertEx.False(survivalDecision.ShouldSpendSupplyOrTacAid, "Must never spend player Supply or Tactical Aid points.");

            var expectedFallback = new Float2(892f, 1856f);
            AssertEx.Near(FlankScreenSopBrain.ReverseDistanceMeters, Float2.Distance(initialPost, survivalDecision.DestinationPos), 1e-2f,
                "Fallback destination must be exactly 180m from current position.");
            AssertEx.Near(expectedFallback.X, survivalDecision.DestinationPos.X, 1e-2f);
            AssertEx.Near(expectedFallback.Z, survivalDecision.DestinationPos.Z, 1e-2f);
            AssertEx.True(Float2.Distance(threatPos, survivalDecision.DestinationPos) > Float2.Distance(threatPos, initialPost) + 179.9f,
                "Fallback destination must move directly away from the ATGM threat vector.");

            // State anchor and 15.0s survival cooldown must update immediately.
            AssertEx.Near(expectedFallback.X, state.AnchorPos.X, 1e-2f, "Post anchor must update to fallback defilade position.");
            AssertEx.Near(expectedFallback.Z, state.AnchorPos.Z, 1e-2f, "Post anchor must update to fallback defilade position.");
            AssertEx.Near(25.0f, state.SurvivalCooldownUntilSec, 1e-3f, "15.0s survival cooldown must lock until t = 25.0s.");

            // 3. During the 15.0s cooldown window (e.g. 2 Hz ticks at t = 10.5s .. 24.9s), even if still flagged under ATGM fire,
            // it MUST NOT re-trigger duplicate smoke/reverse orders.
            var midReverseUnderFireSnap = new SopPlatoonSnap(
                platoonId: 201,
                currentPos: new Float2(946f, 1928f),
                forwardDir: new Float2(0.6f, 0.8f),
                health01: 0.82f,
                isPanicked: false,
                isUnderAtgmThreat: true,
                tookSuperiorArmorPenetration: true,
                isOutgunnedBySpottedThreat: true,
                hasThreatOrigin: true,
                threatOriginPos: threatPos,
                isInActiveCapZone: false,
                isSoleFriendlyInCapZone: false,
                hasSmokeAvailable: true);

            SopDecision cooldownTick1 = FlankScreenSopBrain.EvaluatePlatoon(state, midReverseUnderFireSnap, nowSec: 10.5f);
            SopDecision cooldownTick2 = FlankScreenSopBrain.EvaluatePlatoon(state, midReverseUnderFireSnap, nowSec: 24.9f);
            AssertEx.Equal(eSopReaction.HoldPost, cooldownTick1.Reaction, "Cooldown tick at +0.5s must not re-trigger reverse spam.");
            AssertEx.True(cooldownTick1.IsInSurvivalCooldown);
            AssertEx.False(cooldownTick1.ShouldIssueReverseOrder);
            AssertEx.False(cooldownTick1.ShouldPopSmoke);
            AssertEx.False(cooldownTick1.ShouldAlertPlayer);

            AssertEx.Equal(eSopReaction.HoldPost, cooldownTick2.Reaction, "Cooldown tick at +14.9s must still hold fallback slot.");
            AssertEx.True(cooldownTick2.IsInSurvivalCooldown);
            AssertEx.Equal(1, state.TriggerCount, "TriggerCount must remain 1 across the entire 15.0s cooldown window.");

            // 4. After 15.0s cooldown expires (t = 26.0s), settled at fallback post (892, 1856):
            // Anchor remains (892, 1856) so it NEVER walks back into the (1000, 2000) ATGM kill-zone!
            var settledAtFallbackSnap = new SopPlatoonSnap(
                platoonId: 201,
                currentPos: expectedFallback,
                forwardDir: new Float2(0.6f, 0.8f),
                health01: 0.82f,
                isPanicked: false,
                isUnderAtgmThreat: false,
                tookSuperiorArmorPenetration: false,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: false,
                threatOriginPos: Float2.Zero,
                isInActiveCapZone: false,
                isSoleFriendlyInCapZone: false,
                hasSmokeAvailable: false);

            SopDecision postCooldownDecision = FlankScreenSopBrain.EvaluatePlatoon(state, settledAtFallbackSnap, nowSec: 26.0f);
            AssertEx.Equal(eSopReaction.HoldPost, postCooldownDecision.Reaction);
            AssertEx.False(postCooldownDecision.IsInSurvivalCooldown);
            AssertEx.False(postCooldownDecision.ShouldIssueReverseOrder);
            AssertEx.Near(expectedFallback.X, postCooldownDecision.DestinationPos.X, 1e-2f,
                "After cooldown expiry, unit must hold its new fallback anchor rather than returning to old kill-zone.");
            AssertEx.Near(expectedFallback.Z, postCooldownDecision.DestinationPos.Z, 1e-2f,
                "After cooldown expiry, unit must hold its new fallback anchor rather than returning to old kill-zone.");
            AssertEx.Near(expectedFallback.X, state.AnchorPos.X, 1e-2f);
            AssertEx.Near(expectedFallback.Z, state.AnchorPos.Z, 1e-2f);
        }

        /// <summary>
        /// Assertion 3 (Review Focus #2):
        /// - When a screened platoon is the SOLE friendly unit holding an active CapturableZone with health01 >= 0.25f
        ///   and not panicked, ATGM or armor penetration triggers PopSmokeInPlaceAndAlert (zero reverse order, anchor
        ///   preserved inside the capture boundary so the zone is never surrendered on minor/moderate fire).
        /// - When health01 drops below 0.25f (or unit panics, or a second friendly platoon also holds the zone),
        ///   survival takes priority and triggers PopSmokeReverse180mAndAlert.
        /// </summary>
        public static void EvaluatePlatoon_SoleCapZoneHolderAbove25PercentHealth_PopsSmokeInPlaceWithoutSurrenderingZone()
        {
            var capZonePos = new Float2(500f, 500f);
            var north = new Float2(0f, 1f);
            var threatNorth = new Float2(500f, 950f);
            var state = new SopPlatoonState(platoonId: 301, anchorPos: capZonePos, forwardDir: north, assignedAtSec: 0f);

            // 1. Sole friendly holder at 60% health under ATGM strike -> PopSmokeInPlaceAndAlert!
            var soleHolderHealthySnap = new SopPlatoonSnap(
                platoonId: 301,
                currentPos: capZonePos,
                forwardDir: north,
                health01: 0.60f,
                isPanicked: false,
                isUnderAtgmThreat: true,
                tookSuperiorArmorPenetration: true,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: true,
                threatOriginPos: threatNorth,
                isInActiveCapZone: true,
                isSoleFriendlyInCapZone: true,
                hasSmokeAvailable: true);

            SopDecision holdZoneDecision = FlankScreenSopBrain.EvaluatePlatoon(state, soleHolderHealthySnap, nowSec: 10.0f);
            AssertEx.Equal(eSopReaction.PopSmokeInPlaceAndAlert, holdZoneDecision.Reaction,
                "Sole friendly cap-zone holder >= 25% HP must pop smoke in place instead of surrendering the capture zone.");
            AssertEx.True(holdZoneDecision.ShouldPopSmoke);
            AssertEx.True(holdZoneDecision.ShouldAlertPlayer);
            AssertEx.False(holdZoneDecision.ShouldIssueReverseOrder, "Must NOT issue a reverse order out of the sole-held capture zone.");
            AssertEx.False(holdZoneDecision.ShouldSpendSupplyOrTacAid);
            AssertEx.Near(capZonePos.X, holdZoneDecision.DestinationPos.X, 1e-3f);
            AssertEx.Near(capZonePos.Z, holdZoneDecision.DestinationPos.Z, 1e-3f);
            AssertEx.Near(capZonePos.X, state.AnchorPos.X, 1e-3f);
            AssertEx.Near(capZonePos.Z, state.AnchorPos.Z, 1e-3f);

            // 2. Exact 25% threshold boundary (health01 == 0.25f, not panicked) after cooldown -> still holds zone in place.
            var soleHolderAtExact25Snap = new SopPlatoonSnap(
                platoonId: 301,
                currentPos: capZonePos,
                forwardDir: north,
                health01: 0.25f,
                isPanicked: false,
                isUnderAtgmThreat: true,
                tookSuperiorArmorPenetration: false,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: true,
                threatOriginPos: threatNorth,
                isInActiveCapZone: true,
                isSoleFriendlyInCapZone: true,
                hasSmokeAvailable: true);

            SopDecision boundaryDecision = FlankScreenSopBrain.EvaluatePlatoon(state, soleHolderAtExact25Snap, nowSec: 26.0f);
            AssertEx.Equal(eSopReaction.PopSmokeInPlaceAndAlert, boundaryDecision.Reaction,
                "Exact 25% health threshold (health01 == 0.25f) must still hold sole-held capture zone.");
            AssertEx.False(boundaryDecision.ShouldIssueReverseOrder);

            // 3. Critical health < 25% (health01 == 0.24f) in sole-held cap zone after cooldown -> reverses 180m to survive!
            var soleHolderCriticalHpSnap = new SopPlatoonSnap(
                platoonId: 301,
                currentPos: capZonePos,
                forwardDir: north,
                health01: 0.24f,
                isPanicked: false,
                isUnderAtgmThreat: false,
                tookSuperiorArmorPenetration: true,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: true,
                threatOriginPos: threatNorth,
                isInActiveCapZone: true,
                isSoleFriendlyInCapZone: true,
                hasSmokeAvailable: true);

            SopDecision criticalReverseDecision = FlankScreenSopBrain.EvaluatePlatoon(state, soleHolderCriticalHpSnap, nowSec: 42.0f);
            AssertEx.Equal(eSopReaction.PopSmokeReverse180mAndAlert, criticalReverseDecision.Reaction,
                "Sole cap-zone holder below 25% health must reverse 180m rather than dying on the point.");
            AssertEx.True(criticalReverseDecision.ShouldIssueReverseOrder);
            AssertEx.Near(500f, criticalReverseDecision.DestinationPos.X, 1e-2f);
            AssertEx.Near(320f, criticalReverseDecision.DestinationPos.Z, 1e-2f);

            // 4. Panicked sole cap-zone holder even at 75% HP -> reverses 180m!
            var panickedState = new SopPlatoonState(platoonId: 302, anchorPos: capZonePos, forwardDir: north, assignedAtSec: 0f);
            var panickedSoleHolderSnap = new SopPlatoonSnap(
                platoonId: 302,
                currentPos: capZonePos,
                forwardDir: north,
                health01: 0.75f,
                isPanicked: true,
                isUnderAtgmThreat: true,
                tookSuperiorArmorPenetration: false,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: true,
                threatOriginPos: threatNorth,
                isInActiveCapZone: true,
                isSoleFriendlyInCapZone: true,
                hasSmokeAvailable: true);

            SopDecision panickedDecision = FlankScreenSopBrain.EvaluatePlatoon(panickedState, panickedSoleHolderSnap, nowSec: 10.0f);
            AssertEx.Equal(eSopReaction.PopSmokeReverse180mAndAlert, panickedDecision.Reaction,
                "Panicked platoon in cap zone must reverse 180m.");
            AssertEx.True(panickedDecision.ShouldIssueReverseOrder);

            // 5. Non-sole friendly in cap zone (another friendly platoon holds the zone) at 80% HP -> free to reverse 180m!
            var sharedZoneState = new SopPlatoonState(platoonId: 303, anchorPos: capZonePos, forwardDir: north, assignedAtSec: 0f);
            var sharedZoneSnap = new SopPlatoonSnap(
                platoonId: 303,
                currentPos: capZonePos,
                forwardDir: north,
                health01: 0.80f,
                isPanicked: false,
                isUnderAtgmThreat: true,
                tookSuperiorArmorPenetration: false,
                isOutgunnedBySpottedThreat: false,
                hasThreatOrigin: true,
                threatOriginPos: threatNorth,
                isInActiveCapZone: true,
                isSoleFriendlyInCapZone: false,
                hasSmokeAvailable: true);

            SopDecision sharedZoneDecision = FlankScreenSopBrain.EvaluatePlatoon(sharedZoneState, sharedZoneSnap, nowSec: 10.0f);
            AssertEx.Equal(eSopReaction.PopSmokeReverse180mAndAlert, sharedZoneDecision.Reaction,
                "Non-sole cap-zone platoon can safely reverse 180m because another friendly still holds the zone.");
            AssertEx.True(sharedZoneDecision.ShouldIssueReverseOrder);
        }

        /// <summary>
        /// Phase 2C Task 2 Assertion 1 (Review Focus #4):
        /// EnemyDoctrinePlanner.ComputeRollingBarrageAim MUST enforce >= blastRadiusMeters + 140f safety margin
        /// ahead of EVERY advancing friendly (enemy-side) swarm platoon projected forward to salvoArrivalSec,
        /// ensuring enemy artillery never shells its own advancing RoachAI vanguard.
        /// </summary>
        public static void ComputeRollingBarrageAim_Keeps140mSafetyMarginAheadOfProjectedFriendlySwarm()
        {
            // Verify required eDoctrineProfile enum ordinal contract.
            AssertEx.Equal(0, (int)eDoctrineProfile.Vanilla);
            AssertEx.Equal(1, (int)eDoctrineProfile.SovietDeepBattle);
            AssertEx.Equal(2, (int)eDoctrineProfile.NatoActiveDefense);

            // 1. Danger-close assault: fast BMP vanguard outruns centroid toward objectivePos (320m ahead).
            // Naive aim at objectivePos (2000, 1320) would strike within ~128m of projected vanguard (2116, 1266),
            // well inside blastRadius (85m) + 140m = 225m!
            var swarmCentroid = new Float2(2000f, 1000f);
            var objectivePos = new Float2(2000f, 1320f);
            var swarmVelocity = new Float2(4f, 14f);
            float blastRadius = 85f;
            float salvoArrivalSec = 9.0f;
            float requiredClearance = blastRadius + EnemyDoctrinePlanner.FriendlyFireSafetyMarginMeters;
            AssertEx.Near(225f, requiredClearance, 1e-3f);

            Float2[] friendlySwarm =
            {
                new Float2(1920f, 940f),   // 2nd echelon trailer
                new Float2(2000f, 1010f),  // main body
                new Float2(2080f, 1140f),  // fast lead RoachAI vanguard
                new Float2(1860f, 1110f),  // left flanker
            };

            RollingBarragePlan closePlan = EnemyDoctrinePlanner.ComputeRollingBarrageAim(
                swarmCentroid,
                swarmVelocity,
                objectivePos,
                friendlySwarm,
                blastRadius,
                salvoArrivalSec);

            AssertEx.Near(225f, closePlan.RequiredSafetyRadiusMeters, 1e-3f);
            AssertEx.True(closePlan.WasClampedForwardForSafety,
                "Danger-close objective must clamp rolling barrage forward to protect advancing swarm vanguard.");

            for (int i = 0; i < friendlySwarm.Length; i++)
            {
                Float2 projectedUnit = friendlySwarm[i] + swarmVelocity * salvoArrivalSec;
                float axialLead = Float2.Dot(closePlan.AimPoint - projectedUnit, closePlan.AttackDirection);
                float euclideanDist = Float2.Distance(closePlan.AimPoint, projectedUnit);
                float smokeDist = Float2.Distance(closePlan.SmokeCurtainAimPoint, projectedUnit);

                AssertEx.True(axialLead >= requiredClearance,
                    $"AimPoint axial lead ({axialLead:0.###}m) must be >= {requiredClearance}m ahead of projected unit #{i}.");
                AssertEx.True(euclideanDist >= requiredClearance,
                    $"AimPoint distance ({euclideanDist:0.###}m) must be >= {requiredClearance}m from projected unit #{i}.");
                AssertEx.True(smokeDist >= requiredClearance,
                    $"SmokeCurtainAimPoint distance ({smokeDist:0.###}m) must be >= {requiredClearance}m from projected unit #{i}.");
            }

            AssertEx.True(closePlan.MinForwardLeadAheadOfProjectedFriendliesMeters >= requiredClearance);
            AssertEx.True(closePlan.MinClearanceFromProjectedFriendliesMeters >= requiredClearance);

            // 2. High-coordinate diagonal attack axis (7450, 8120) -> (7750, 8520) (bearing (0.6, 0.8)):
            // Verifies strict float >= blastRadius + 140f holds without ULP rounding underflow.
            var diagCentroid = new Float2(7450f, 8120f);
            var diagDir = new Float2(0.6f, 0.8f);
            var diagObjective = diagCentroid + diagDir * 290f;
            var diagVel = diagDir * 15f;
            Float2[] diagSwarm =
            {
                diagCentroid - diagDir * 60f,
                diagCentroid + diagDir * 95f + new Float2(-0.8f, 0.6f) * 70f,
            };

            RollingBarragePlan diagPlan = EnemyDoctrinePlanner.ComputeRollingBarrageAim(
                diagCentroid,
                diagVel,
                diagObjective,
                diagSwarm,
                blastRadiusMeters: 90f,
                salvoArrivalSec: 8.5f);

            float diagRequired = 90f + 140f;
            for (int i = 0; i < diagSwarm.Length; i++)
            {
                Float2 projected = diagSwarm[i] + diagVel * 8.5f;
                AssertEx.True(Float2.Dot(diagPlan.AimPoint - projected, diagPlan.AttackDirection) >= diagRequired,
                    "Diagonal high-coordinate barrage must maintain strict >= blastRadius + 140m forward lead.");
                AssertEx.True(Float2.Distance(diagPlan.AimPoint, projected) >= diagRequired,
                    "Diagonal high-coordinate barrage must maintain strict >= blastRadius + 140m Euclidean clearance.");
            }

            // 3. Long approach march with null friendlySwarmPositions fallback:
            // Protects projected swarmCentroid and walks a rolling curtain ahead toward objectivePos without overshooting behind.
            var marchCentroid = new Float2(1000f, 1000f);
            var marchVel = new Float2(0f, 10f);
            var farObjective = new Float2(1000f, 2600f);
            RollingBarragePlan marchPlan = EnemyDoctrinePlanner.ComputeRollingBarrageAim(
                marchCentroid,
                marchVel,
                farObjective,
                friendlySwarmPositions: null,
                blastRadiusMeters: 75f,
                salvoArrivalSec: 10f);

            Float2 projectedCentroid = marchCentroid + marchVel * 10f; // (1000, 1100)
            AssertEx.True(marchPlan.ShouldFire);
            AssertEx.False(marchPlan.WasClampedForwardForSafety);
            AssertEx.True(Float2.Dot(marchPlan.AimPoint - projectedCentroid, marchPlan.AttackDirection) >= 75f + 140f);
            AssertEx.True(marchPlan.AimPoint.Z <= farObjective.Z,
                "Rolling curtain on a 1600m approach march should walk ahead of the swarm rather than overshooting the objective.");
        }

        /// <summary>
        /// Phase 2C Task 2 Assertion 2:
        /// EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon holds 1-2 trickling platoons at the staging
        /// line until minBreakthroughMass (3) assembles OR maxAssembleWaitSec (default 35s) expires.
        /// </summary>
        public static void ShouldHoldPiecemealSwarmForSecondEchelon_StagesMassUntilThresholdOr35sTimeout()
        {
            // 1-2 trickling platoons before 35s timeout MUST hold for 2nd echelon mass.
            AssertEx.True(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 1, minBreakthroughMass: 3, waitElapsedSec: 0f));
            AssertEx.True(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 1, minBreakthroughMass: 3, waitElapsedSec: 18.5f));
            AssertEx.True(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 2, minBreakthroughMass: 3, waitElapsedSec: 34.9f));

            // Reaching minBreakthroughMass (3+) immediately commits the coordinated assault.
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 3, minBreakthroughMass: 3, waitElapsedSec: 0f));
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 3, minBreakthroughMass: 3, waitElapsedSec: 12f));
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 5, minBreakthroughMass: 3, waitElapsedSec: 4f));

            // Reaching or exceeding the 35s default timeout releases staged units so destroyed reinforcements never deadlock AI.
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 2, minBreakthroughMass: 3, waitElapsedSec: 35f));
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 1, minBreakthroughMass: 3, waitElapsedSec: 42f));

            // Custom timeout & degenerate / Vanilla thresholds.
            AssertEx.True(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 1, minBreakthroughMass: 2, waitElapsedSec: 20f, maxAssembleWaitSec: 25f));
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 1, minBreakthroughMass: 2, waitElapsedSec: 25f, maxAssembleWaitSec: 25f));
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 0, minBreakthroughMass: 3, waitElapsedSec: 5f));
            AssertEx.False(EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: 1, minBreakthroughMass: 1, waitElapsedSec: 0f));
        }

        /// <summary>
        /// Phase 2C Task 2 Assertion 3:
        /// EnemyDoctrinePlanner.SelectHeliborneRaidCorridor routes enemy helo swarms along open flank corridors
        /// skirting known (enemy-spotted only) player AA bubbles while respecting Fog-of-War when AA is unspotted.
        /// </summary>
        public static void SelectHeliborneRaidCorridor_SkirtsKnownPlayerAaBubblesAlongOpenFlank_AndRespectsFogOfWar()
        {
            var spawnOrigin = new Float2(2000f, 300f);
            Float2[] candidateRearZones =
            {
                new Float2(2000f, 3500f), // Central rear supply/artillery zone
                new Float2(3300f, 3500f), // East rear zone
            };
            // Spotted player AA blocks direct center AND East corridor, leaving West flank open.
            Float2[] knownAa =
            {
                new Float2(2000f, 1900f),
                new Float2(3100f, 2100f),
            };
            float aaAvoidRadius = 900f;

            HeliborneRaidPlan flankPlan = EnemyDoctrinePlanner.SelectHeliborneRaidCorridor(
                spawnOrigin,
                candidateRearZones,
                knownAa,
                aaAvoidRadius);

            AssertEx.True(flankPlan.IsValid, "Raid plan should be valid when candidate rear zones exist.");
            AssertEx.True(flankPlan.IsClearOfKnownAa, "West flank corridor must skirt completely outside known 900m AA bubbles.");
            AssertEx.True(flankPlan.Waypoints != null && flankPlan.Waypoints.Length >= 3,
                "AA-blocked direct axis must produce a multi-leg flank detour polyline.");
            AssertEx.Equal(spawnOrigin, flankPlan.Waypoints[0]);
            AssertEx.Equal(flankPlan.TargetZone, flankPlan.Waypoints[flankPlan.Waypoints.Length - 1]);
            AssertEx.True(flankPlan.MinKnownAaClearanceMeters >= aaAvoidRadius,
                $"Every corridor leg must stay >= {aaAvoidRadius}m from known AA (actual {flankPlan.MinKnownAaClearanceMeters:0.#}m).");

            // Independent segment-to-point verification across every polyline leg and every known AA bubble.
            for (int seg = 0; seg < flankPlan.Waypoints.Length - 1; seg++)
            {
                Float2 a = flankPlan.Waypoints[seg];
                Float2 b = flankPlan.Waypoints[seg + 1];
                for (int k = 0; k < knownAa.Length; k++)
                {
                    float dist = EnemyDoctrinePlanner.DistancePointToSegment(knownAa[k], a, b);
                    AssertEx.True(dist >= aaAvoidRadius,
                        $"Corridor segment {seg} encroached within {dist:0.#}m (< {aaAvoidRadius}m) of known AA #{k}.");
                }
            }

            // Contested LZ avoidance: when zone 0 itself is inside a known AA bubble, selects clear zone 1.
            Float2[] aaCoveringZone0 =
            {
                new Float2(2050f, 3400f),
            };
            HeliborneRaidPlan alternateLzPlan = EnemyDoctrinePlanner.SelectHeliborneRaidCorridor(
                spawnOrigin,
                candidateRearZones,
                aaCoveringZone0,
                aaAvoidRadius);

            AssertEx.True(alternateLzPlan.IsValid);
            AssertEx.True(alternateLzPlan.IsClearOfKnownAa);
            AssertEx.Equal(1, alternateLzPlan.SelectedZoneIndex,
                "Must avoid rear zone covered by known AA in favor of uncovered rear zone.");

            // Fog-of-War fairness: when player keeps AA unspotted (empty knownPlayerAaPositions), enemy receives zero magic knowledge.
            HeliborneRaidPlan unspottedAaPlan = EnemyDoctrinePlanner.SelectHeliborneRaidCorridor(
                spawnOrigin,
                candidateRearZones,
                Array.Empty<Float2>(),
                aaAvoidRadius);

            AssertEx.True(unspottedAaPlan.IsValid);
            AssertEx.True(unspottedAaPlan.IsClearOfKnownAa);
            AssertEx.Equal(2, unspottedAaPlan.Waypoints.Length,
                "With zero spotted player AA, heliborne planner must fly direct without omniscient detours.");
            AssertEx.Equal(0, unspottedAaPlan.FlankSign);
        }

        /// <summary>
        /// Phase 2C Task 3 Assertion (Unity Object Lifetime &amp; Pure-Core Hygiene):
        /// - Zero '(object)' casts bypassing UnityEngine.Object.op_Equality / op_Inequality across all Regiments.XODoctrineAI .cs files.
        /// - Core brain files (FlankScreenSopBrain.cs, EnemyDoctrinePlanner.cs) remain 100% pure System.* C# with zero UnityEngine references.
        /// </summary>
        public static void RuntimeFiles_NeverBypassUnityObjectLifetime_AndCoreFilesRemainPure()
        {
            string cursor = AppDomain.CurrentDomain.BaseDirectory;
            string modRoot = null;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cursor); depth++)
            {
                string candidate = Path.Combine(cursor, "mods", "Regiments.XODoctrineAI");
                if (Directory.Exists(candidate))
                {
                    modRoot = candidate;
                    break;
                }
                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent != null ? parent.FullName : null;
            }

            AssertEx.True(modRoot != null, "Could not locate mods/Regiments.XODoctrineAI directory.");
            string[] csFiles = Directory.GetFiles(modRoot, "*.cs", SearchOption.AllDirectories);
            var activeSourceFiles = new List<string>(csFiles.Length);

            foreach (string file in csFiles)
            {
                string rel = file.Substring(modRoot.Length).Replace('\\', '/');
                if (rel.IndexOf("/obj/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rel.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                activeSourceFiles.Add(file);
                string[] rawLines = File.ReadAllLines(file);
                for (int lineIdx = 0; lineIdx < rawLines.Length; lineIdx++)
                {
                    string codeLine = rawLines[lineIdx];
                    int commentPos = codeLine.IndexOf("//", StringComparison.Ordinal);
                    if (commentPos >= 0)
                        codeLine = codeLine.Substring(0, commentPos);

                    AssertEx.False(codeLine.Contains("(object)"),
                        $"Forbidden '(object)' cast in {rel}:{lineIdx + 1} (must use UnityEngine.Object overloaded == / != null).");
                }
            }

            AssertEx.True(activeSourceFiles.Count >= 5,
                $"Expected at least 5 active .cs files in mods/Regiments.XODoctrineAI, found {activeSourceFiles.Count}.");

            string sopBrainText = File.ReadAllText(Path.Combine(modRoot, "Core", "FlankScreenSopBrain.cs"));
            AssertEx.False(sopBrainText.Contains("UnityEngine"),
                "FlankScreenSopBrain.cs must remain 100% pure System.* C# with zero UnityEngine references.");

            string doctrinePlannerText = File.ReadAllText(Path.Combine(modRoot, "Core", "EnemyDoctrinePlanner.cs"));
            AssertEx.False(doctrinePlannerText.Contains("UnityEngine"),
                "EnemyDoctrinePlanner.cs must remain 100% pure System.* C# with zero UnityEngine references.");
        }

        /// <summary>
        /// Phase 2C Task 3 Fix Round 1 Regression Test:
        /// 1. Per-enemy AP/range evaluation: when spotted enemy [0] is infantry (where friendly ATGM/tank-destroyer only uses
        ///    small-arms/HE with MyApVsEnemy = 1, MyRangeVsEnemy = 1100m) and spotted enemy [1] is an MBT at 2000m where our
        ///    ATGM/tank-destroyer has MyApVsEnemy = 22 and MyRangeVsEnemy = 2600m vs EnemyApVsMe = 16, [0]'s small-arms AP/range
        ///    MUST NOT leak onto [1] and falsely classify [1] as an outgunning superior threat.
        /// 2. Runtime source guards confirm FlankScreenController computes myApVsEnemy/myRangeVsEnemy per enemy and
        ///    SkitterDoctrinePatches.OnBeforeTryFormCombatSwarm never overwrites SkitterSwarmOrganizer's freeRoachCount.
        /// </summary>
        public static void FixRound1_PerEnemyApRangeEvaluation_AndPreservedFreeRoachCount()
        {
            var myPos = new Float2(1000f, 1000f);

            // [0] Spotted infantry at 750m (our small-arms/HE vs infantry has AP=1, range=1100m).
            // [1] Spotted medium tank at 2000m (our ATGM vs tank has AP=22, range=2600m; enemy tank has AP=16, range=2100m).
            // Neither outguns our tank-destroyer / ATGM platoon!
            var equalOrInferiorContacts = new List<SpottedEnemyEngagementSample>
            {
                new SpottedEnemyEngagementSample(
                    enemyPos: new Float2(1000f, 1750f),
                    enemyApVsMe: 2,
                    enemyRangeVsMe: 600f,
                    myApVsEnemy: 1,
                    myRangeVsEnemy: 1100f,
                    hasDirectLos: true),
                new SpottedEnemyEngagementSample(
                    enemyPos: new Float2(1000f, 3000f),
                    enemyApVsMe: 16,
                    enemyRangeVsMe: 2100f,
                    myApVsEnemy: 22,
                    myRangeVsEnemy: 2600f,
                    hasDirectLos: true),
            };

            bool falselyOutgunned = FlankScreenSopBrain.TrySelectClosestSuperiorSpottedThreat(
                myPos,
                isFragileReconOrLight: false,
                spottedSamples: equalOrInferiorContacts,
                out _);

            AssertEx.False(falselyOutgunned,
                "Small-arms AP=1 against spotted infantry [0] must never carry over to misclassify equal/inferior tank [1] as superior.");

            // Now add [2]: a genuinely outranging enemy heavy ATGM/MBT at 2650m (EnemyRange=2800m, EnemyAP=24, MyRange=2200m, MyAP=17).
            var mixedWithRealSuperiorThreat = new List<SpottedEnemyEngagementSample>(equalOrInferiorContacts)
            {
                new SpottedEnemyEngagementSample(
                    enemyPos: new Float2(1000f, 3650f),
                    enemyApVsMe: 24,
                    enemyRangeVsMe: 2800f,
                    myApVsEnemy: 17,
                    myRangeVsEnemy: 2200f,
                    hasDirectLos: true),
            };

            bool detectedRealThreat = FlankScreenSopBrain.TrySelectClosestSuperiorSpottedThreat(
                myPos,
                isFragileReconOrLight: false,
                spottedSamples: mixedWithRealSuperiorThreat,
                out Float2 selectedOrigin);

            AssertEx.True(detectedRealThreat, "Genuinely superior long-range heavy threat [2] must be detected.");
            AssertEx.Near(1000f, selectedOrigin.X, 1e-3f);
            AssertEx.Near(3650f, selectedOrigin.Z, 1e-3f);

            // Verify runtime source guards in FlankScreenController.cs and SkitterDoctrinePatches.cs.
            string cursor = AppDomain.CurrentDomain.BaseDirectory;
            string modRoot = null;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cursor); depth++)
            {
                string candidate = Path.Combine(cursor, "mods", "Regiments.XODoctrineAI");
                if (Directory.Exists(candidate))
                {
                    modRoot = candidate;
                    break;
                }
                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent != null ? parent.FullName : null;
            }

            AssertEx.True(modRoot != null, "Could not locate mods/Regiments.XODoctrineAI directory.");
            string controllerSource = File.ReadAllText(Path.Combine(modRoot, "Runtime", "FlankScreenController.cs"));
            AssertEx.False(controllerSource.Contains("myMaxAp == 0"),
                "FlankScreenController must not cache myMaxAp across distinct enemy targets.");
            AssertEx.True(controllerSource.Contains("FlankScreenSopBrain.IsOutgunnedBySpottedEnemy"),
                "FlankScreenController must delegate per-enemy superior-threat checks to FlankScreenSopBrain.IsOutgunnedBySpottedEnemy.");

            string skitterSource = File.ReadAllText(Path.Combine(modRoot, "Runtime", "SkitterDoctrinePatches.cs"));
            AssertEx.False(skitterSource.Contains("freeRoachCount ="),
                "SkitterDoctrinePatches must never clobber SkitterSwarmOrganizer's ref freeRoachCount.");
        }
    }
}
