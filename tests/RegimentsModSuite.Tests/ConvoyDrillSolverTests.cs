using System;
using System.Collections.Generic;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    internal static class ConvoyDrillSolverTests
    {
        /// <summary>
        /// Test Case 1:
        /// 3 followers along a bent 1200m road polyline sit at 300m, 600m, and 900m arc-length behind leader.
        /// Polyline (oldest tail -> current leader head):
        ///   Seg 1 (500m East):  (0, 0) -> (500, 0)
        ///   Seg 2 (400m North): (500, 0) -> (500, 400)
        ///   Seg 3 (300m East):  (500, 400) -> (800, 400) [Leader Head, total arc-length = 1200m]
        /// Expected follower positions behind leader (800, 400):
        ///   Follower 0 (300m behind): (500, 400)
        ///   Follower 1 (600m behind): 300m down Seg 2 from (500, 400) -> (500, 100)
        ///   Follower 2 (900m behind): 400m down Seg 2 + 200m back along Seg 1 from (500, 0) -> (300, 0)
        /// </summary>
        public static void ComputeConvoyTrailPositions_PlacesFollowersAtExact300mArcLengthIntervals()
        {
            var breadcrumbs = new List<Float2>();
            // Subdivide into 25m road breadcrumbs along the 1200m bent road
            for (int d = 0; d <= 500; d += 25)
                breadcrumbs.Add(new Float2(d, 0f));
            for (int d = 25; d <= 400; d += 25)
                breadcrumbs.Add(new Float2(500f, d));
            for (int d = 25; d <= 300; d += 25)
                breadcrumbs.Add(new Float2(500f + d, 400f));

            Float2 leaderHead = breadcrumbs[breadcrumbs.Count - 1];
            AssertEx.Near(800f, leaderHead.X, 1e-3f);
            AssertEx.Near(400f, leaderHead.Z, 1e-3f);

            Float2[] trail = ConvoyDrillSolver.ComputeConvoyTrailPositions(breadcrumbs, followerCount: 3, spacingMeters: 300f);
            AssertEx.Equal(3, trail.Length, "Should compute one slot per follower.");

            // Follower 0: 300m arc-length behind (800, 400) -> exact bend corner (500, 400)
            AssertEx.Near(500f, trail[0].X, 1e-2f, "Follower 0 X should sit at 300m arc-length corner.");
            AssertEx.Near(400f, trail[0].Z, 1e-2f, "Follower 0 Z should sit at 300m arc-length corner.");

            // Follower 1: 600m arc-length behind (800, 400) -> (500, 100)
            AssertEx.Near(500f, trail[1].X, 1e-2f, "Follower 1 X should sit at 600m arc-length.");
            AssertEx.Near(100f, trail[1].Z, 1e-2f, "Follower 1 Z should sit at 600m arc-length.");

            // Follower 2: 900m arc-length behind (800, 400) -> (300, 0)
            AssertEx.Near(300f, trail[2].X, 1e-2f, "Follower 2 X should sit at 900m arc-length.");
            AssertEx.Near(0f, trail[2].Z, 1e-2f, "Follower 2 Z should sit at 900m arc-length.");

            // Verify inverse arc-depth projection matches 300m, 600m, and 900m along the bent road
            AssertEx.Near(0f, ConvoyDrillSolver.MeasureArcDepthBehindLeader(breadcrumbs, leaderHead), 1e-2f);
            AssertEx.Near(300f, ConvoyDrillSolver.MeasureArcDepthBehindLeader(breadcrumbs, trail[0]), 1e-2f);
            AssertEx.Near(600f, ConvoyDrillSolver.MeasureArcDepthBehindLeader(breadcrumbs, trail[1]), 1e-2f);
            AssertEx.Near(900f, ConvoyDrillSolver.MeasureArcDepthBehindLeader(breadcrumbs, trail[2]), 1e-2f);

            // Also verify short initial breadcrumb trail extrapolates cleanly rearward rather than bunching on leader
            var shortTrailInput = new List<Float2>
            {
                new Float2(0f, 0f),
                new Float2(0f, 100f) // Leader moved 100m North so far
            };
            Float2[] earlySlots = ConvoyDrillSolver.ComputeConvoyTrailPositions(shortTrailInput, followerCount: 2, spacingMeters: 300f);
            AssertEx.Equal(2, earlySlots.Length);
            AssertEx.Near(0f, earlySlots[0].X, 1e-2f);
            AssertEx.Near(-200f, earlySlots[0].Z, 1e-2f, "300m behind (0,100) along +Z axis should extrapolate to (0,-200).");
            AssertEx.Near(0f, earlySlots[1].X, 1e-2f);
            AssertEx.Near(-500f, earlySlots[1].Z, 1e-2f, "600m behind (0,100) along +Z axis should extrapolate to (0,-500).");
        }

        /// <summary>
        /// Test Case 2 (Review Focus #3):
        /// Passive enemy spotting MUST NEVER scatter a road-march convoy; only actual fire (underFireStatus)
        /// or actual damage within the last 2 seconds triggers road scatter.
        /// </summary>
        public static void ShouldTriggerUnderFireScatter_IgnoresPassiveEnemySpotting_TriggersOnlyOnActualFireOrDamage()
        {
            // Calm march, no contact
            AssertEx.False(
                ConvoyDrillSolver.ShouldTriggerUnderFireScatter(
                    anyMemberUnderFireStatus: false,
                    anyMemberDamagedLast2Sec: false,
                    anyMemberMerelySpottedEnemy: false),
                "Calm march with zero contact must not scatter.");

            // Review Focus #3: Distant enemy scout passively spotted by lead vehicle, zero shots fired at convoy
            AssertEx.False(
                ConvoyDrillSolver.ShouldTriggerUnderFireScatter(
                    anyMemberUnderFireStatus: false,
                    anyMemberDamagedLast2Sec: false,
                    anyMemberMerelySpottedEnemy: true),
                "Merely spotting an enemy without taking actual fire or damage must NEVER trigger convoy scatter.");

            // Sustained / active incoming fire (status.underFireStatus.isActive) — even from unspotted shooter
            AssertEx.True(
                ConvoyDrillSolver.ShouldTriggerUnderFireScatter(
                    anyMemberUnderFireStatus: true,
                    anyMemberDamagedLast2Sec: false,
                    anyMemberMerelySpottedEnemy: false),
                "Active underFireStatus must trigger scatter even when shooter is unspotted.");

            AssertEx.True(
                ConvoyDrillSolver.ShouldTriggerUnderFireScatter(
                    anyMemberUnderFireStatus: true,
                    anyMemberDamagedLast2Sec: false,
                    anyMemberMerelySpottedEnemy: true),
                "Active underFireStatus with spotted enemy must trigger scatter.");

            // Direct or splash damage received in last 2 seconds — even before status tick or from unspotted artillery
            AssertEx.True(
                ConvoyDrillSolver.ShouldTriggerUnderFireScatter(
                    anyMemberUnderFireStatus: false,
                    anyMemberDamagedLast2Sec: true,
                    anyMemberMerelySpottedEnemy: false),
                "Recent damage within 2s must trigger scatter.");

            AssertEx.True(
                ConvoyDrillSolver.ShouldTriggerUnderFireScatter(
                    anyMemberUnderFireStatus: true,
                    anyMemberDamagedLast2Sec: true,
                    anyMemberMerelySpottedEnemy: true),
                "Combined underFireStatus and damage must trigger scatter.");
        }

        /// <summary>
        /// Test Case 3:
        /// Scatters convoy members +/-135m off the road orthogonal to incomingThreatDir, alternating left/right.
        /// </summary>
        public static void ComputeLateralScatterSlots_AlternatesLeftRightPerpendicularToThreatBearing()
        {
            Float2[] members =
            {
                new Float2(1000f, 900f),
                new Float2(1000f, 600f),
                new Float2(1000f, 300f),
                new Float2(1000f, 0f)
            };

            // Diagonal incoming threat bearing (NE: +3, +4 -> unit (0.6, 0.8))
            var threatDir = new Float2(3f, 4f);
            Float2 threatUnit = threatDir.Normalized();

            Float2[] slots = ConvoyDrillSolver.ComputeLateralScatterSlots(members, threatDir, lateralOffsetMeters: 135f);
            AssertEx.Equal(members.Length, slots.Length, "Scatter slot count must match convoy member count.");

            for (int i = 0; i < members.Length; i++)
            {
                Float2 offset = slots[i] - members[i];

                // 1. Exact 135m lateral displacement
                AssertEx.Near(135f, offset.Length, 1e-2f, $"Member {i} must displace 135m off road.");

                // 2. Strictly orthogonal to incomingThreatDir (dot == 0)
                AssertEx.Near(0f, Float2.Dot(offset, threatUnit), 1e-3f, $"Member {i} displacement must be perpendicular to threat bearing.");

                // 3. Alternating left / right sides on consecutive members
                if (i > 0)
                {
                    Float2 prevOffset = slots[i - 1] - members[i - 1];
                    AssertEx.True(
                        Float2.Dot(offset, prevOffset) < -18000f,
                        $"Consecutive members {i - 1} and {i} must scatter to opposite sides of the threat line.");
                }
            }
        }

        /// <summary>
        /// Additional solver invariant test:
        /// Verifies 25m breadcrumb recording, bounded tail pruning, and accordion-free follower speed pacing.
        /// </summary>
        public static void BreadcrumbAppendAndSpeedPacing_Records25mStepsAndPreventsAccordionBunching()
        {
            var crumbs = new List<Float2>();
            AssertEx.True(ConvoyDrillSolver.TryAppendLeaderBreadcrumb(crumbs, new Float2(0f, 0f), maxFollowers: 2, minStepMeters: 25f, spacingMeters: 300f));
            AssertEx.Equal(1, crumbs.Count);

            // Sub-25m jitter (10m) is ignored
            AssertEx.False(ConvoyDrillSolver.TryAppendLeaderBreadcrumb(crumbs, new Float2(10f, 0f), maxFollowers: 2, minStepMeters: 25f, spacingMeters: 300f));
            AssertEx.Equal(1, crumbs.Count);

            // 25m advance is recorded
            AssertEx.True(ConvoyDrillSolver.TryAppendLeaderBreadcrumb(crumbs, new Float2(25f, 0f), maxFollowers: 2, minStepMeters: 25f, spacingMeters: 300f));
            AssertEx.Equal(2, crumbs.Count);

            // Speed pacing: bunched trailer (80m behind vehicle ahead) throttles well below full speed;
            // stopped leader with close trailer commands 0 speed; lagging trailer (420m behind) runs at 1.0x.
            float bunchedMoving = ConvoyDrillSolver.ComputeFollowerSpeedFactor(gapToAheadMeters: 80f, distToSlotMeters: 220f, leaderIsMoving: true, spacingMeters: 300f);
            float bunchedHalted = ConvoyDrillSolver.ComputeFollowerSpeedFactor(gapToAheadMeters: 180f, distToSlotMeters: 120f, leaderIsMoving: false, spacingMeters: 300f);
            float onInterval = ConvoyDrillSolver.ComputeFollowerSpeedFactor(gapToAheadMeters: 300f, distToSlotMeters: 35f, leaderIsMoving: true, spacingMeters: 300f);
            float lagging = ConvoyDrillSolver.ComputeFollowerSpeedFactor(gapToAheadMeters: 420f, distToSlotMeters: 120f, leaderIsMoving: true, spacingMeters: 300f);

            AssertEx.True(bunchedMoving < 0.45f, $"Bunched moving trailer should throttle down (<0.45x), actual={bunchedMoving}.");
            AssertEx.Near(0f, bunchedHalted, 1e-4f, "Trailer inside 300m spacing behind a halted leader must stop.");
            AssertEx.True(onInterval >= 0.85f && onInterval <= 1.0f, $"On-interval trailer should cruise near 1.0x, actual={onInterval}.");
            AssertEx.Near(1.0f, lagging, 1e-4f, "Lagging trailer (>330m behind) must run at 1.0x full speed.");
        }
    }
}
