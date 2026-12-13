using System;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    internal static class AirAssaultSolverTests
    {
        private const int Res = 128;
        private static readonly Float2 MapMin = new Float2(0f, 0f);
        private static readonly Float2 MapSize = new Float2(4000f, 4000f);

        private static AirAssaultGridInput CreateOpenGrid(out byte[] staticFlags, out byte[] heloThreatFlags, out float[] heights)
        {
            int count = Res * Res;
            staticFlags = new byte[count];
            heloThreatFlags = new byte[count];
            heights = new float[count];

            for (int i = 0; i < count; i++)
            {
                staticFlags[i] = AirAssaultSolver.StaticFlag_PassableGround;
                heights[i] = 20f;
            }

            return new AirAssaultGridInput(Res, MapMin, MapSize, staticFlags, heloThreatFlags, heights);
        }

        private static void PaintCircleFlag(AirAssaultGridInput grid, byte[] targetArray, Float2 center, float radiusMeters, byte flag, bool setBit)
        {
            float radSq = radiusMeters * radiusMeters;
            for (int z = 0; z < grid.Resolution; z++)
            {
                int row = z * grid.Resolution;
                for (int x = 0; x < grid.Resolution; x++)
                {
                    Float2 wp = grid.CellToWorld(x, z);
                    if (Float2.DistanceSq(wp, center) <= radSq)
                    {
                        if (setBit)
                            targetArray[row + x] |= flag;
                        else
                            targetArray[row + x] &= unchecked((byte)~flag);
                    }
                }
            }
        }

        public static void SolvePlan_ThreadsAroundHeloAaAndSelectsDefiladeLz()
        {
            AirAssaultGridInput grid = CreateOpenGrid(out _, out byte[] heloThreat, out float[] heights);
            Float2 heloStart = new Float2(400f, 2000f);
            Float2 objective = new Float2(3400f, 2000f);

            // Central AA kill-zone blocking the direct straight-line flight corridor
            Float2 aaCenter = new Float2(1900f, 2000f);
            PaintCircleFlag(grid, heloThreat, aaCenter, 720f, AirAssaultSolver.ThreatFlag_KillZone, setBit: true);

            // Put objective itself in an enemy sightline at slightly elevated ground so a nearby defilade pad is preferred,
            // while ensuring LandingZone is clear open defilade outside KillZone.
            PaintCircleFlag(grid, heloThreat, objective, 95f, AirAssaultSolver.ThreatFlag_Sightline, setBit: true);
            for (int z = 0; z < Res; z++)
            {
                for (int x = 0; x < Res; x++)
                {
                    Float2 wp = grid.CellToWorld(x, z);
                    if (wp.Z < 1700f)
                        heights[z * Res + x] = 8f; // Low river-valley NOE corridor to the south
                }
            }

            AirAssaultPlanResult plan = AirAssaultSolver.SolvePlan(
                grid,
                heloStart,
                objective,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: 0f,
                heloSpeedMps: 60f);

            AssertEx.True(plan.IsValid, $"Expected valid Air-Assault plan, got abort: {plan.AbortReason}");
            AssertEx.Equal(0, plan.ExposedKillZoneWaypointCount, "Expected 0 ingress waypoints in ThreatFlag_KillZone.");
            AssertEx.True(plan.IngressWaypoints != null && plan.IngressWaypoints.Count >= 2, "Expected multi-leg detour around central AA kill-zone.");

            // Verify every ingress waypoint AND intermediate flight segment stays out of ThreatFlag_KillZone
            Float2 prev = heloStart;
            for (int i = 0; i < plan.IngressWaypoints.Count; i++)
            {
                Float2 wp = plan.IngressWaypoints[i];
                byte wpThreat = grid.GetHeloThreatAtWorld(wp);
                AssertEx.Equal(0, wpThreat & AirAssaultSolver.ThreatFlag_KillZone, $"Ingress waypoint {i} at {wp} entered AA KillZone.");

                const int ChordSamples = 24;
                for (int s = 1; s <= ChordSamples; s++)
                {
                    float t = (float)s / ChordSamples;
                    Float2 sample = prev + (wp - prev) * t;
                    byte sampleThreat = grid.GetHeloThreatAtWorld(sample);
                    AssertEx.Equal(0, sampleThreat & AirAssaultSolver.ThreatFlag_KillZone, $"Ingress segment {i} sample {s} at {sample} clipped AA KillZone.");
                }
                prev = wp;
            }

            // Verify LandingZone is clear, passable, open (non-forest), and defilade (outside KillZone & Sightline)
            byte lzStatic = grid.GetStaticFlagsAtWorld(plan.LandingZone);
            byte lzThreat = grid.GetHeloThreatAtWorld(plan.LandingZone);
            AssertEx.True((lzStatic & AirAssaultSolver.StaticFlag_PassableGround) != 0, "LandingZone must be on passable ground.");
            AssertEx.Equal(0, lzStatic & AirAssaultSolver.StaticFlag_StealthCover, "LandingZone must be clear open ground (not forest/urban).");
            AssertEx.Equal(0, lzThreat & AirAssaultSolver.ThreatFlag_KillZone, "LandingZone must be outside AA KillZone.");
            AssertEx.Equal(0, lzThreat & AirAssaultSolver.ThreatFlag_Sightline, "LandingZone should select defilade outside enemy sightline.");

            // Egress route must also avoid AA KillZone
            AssertEx.True(plan.EgressWaypoints != null && plan.EgressWaypoints.Count >= 1, "Expected valid masked egress route.");
            for (int i = 0; i < plan.EgressWaypoints.Count; i++)
            {
                byte egThreat = grid.GetHeloThreatAtWorld(plan.EgressWaypoints[i]);
                AssertEx.Equal(0, egThreat & AirAssaultSolver.ThreatFlag_KillZone, $"Egress waypoint {i} entered AA KillZone.");
            }
        }

        public static void SolvePlan_ForestOrWaterObjective_SpiralsToClearWalkableLzOrAbortsIfIsland()
        {
            // 1. Forested objective with an uncrossable river on the east side and contiguous open plains on the west side
            AirAssaultGridInput forestGrid = CreateOpenGrid(out byte[] forestStatic, out _, out _);
            Float2 heloStart = new Float2(500f, 2000f);
            Float2 forestObjective = new Float2(2500f, 2000f);

            // Dense 180m-radius forest around objective (passable on foot, not open for helicopter landing)
            PaintCircleFlag(forestGrid, forestStatic, forestObjective, 180f, AirAssaultSolver.StaticFlag_StealthCover, setBit: true);

            // Uncrossable north-south river east of the woods (X in [2610, 2710]) so east-bank clearings at X > 2710 have NO ground path
            for (int z = 0; z < Res; z++)
            {
                for (int x = 0; x < Res; x++)
                {
                    Float2 wp = forestGrid.CellToWorld(x, z);
                    if (wp.X >= 2610f && wp.X <= 2710f)
                        forestStatic[z * Res + x] = 0; // Deep water (impassable to infantry)
                }
            }

            AirAssaultPlanResult forestPlan = AirAssaultSolver.SolvePlan(
                forestGrid,
                heloStart,
                forestObjective,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: 0f,
                heloSpeedMps: 60f);

            AssertEx.True(forestPlan.IsValid, $"Expected spiral LZ outside forest to succeed, got: {forestPlan.AbortReason}");
            float spiralOffset = Float2.Distance(forestPlan.LandingZone, forestObjective);
            AssertEx.True(
                spiralOffset >= 80f && spiralOffset <= 480f,
                $"Expected forested objective to spiral 80m..480m to clear pad, actual offset={spiralOffset:F1}m.");

            byte padStatic = forestGrid.GetStaticFlagsAtWorld(forestPlan.LandingZone);
            AssertEx.True((padStatic & AirAssaultSolver.StaticFlag_PassableGround) != 0, "Spiraled LZ must be passable ground.");
            AssertEx.Equal(0, padStatic & AirAssaultSolver.StaticFlag_StealthCover, "Spiraled LZ must be open ground outside forest.");
            AssertEx.True(forestPlan.LandingZone.X < 2610f, "Spiraled LZ must sit on the west bank with a contiguous ground path to objective.");

            // 2. Water-locked forested island objective (open mainland exists within 300m..450m across water, but zero ground path)
            AirAssaultGridInput islandGrid = CreateOpenGrid(out byte[] islandStatic, out _, out _);
            Float2 islandObjective = new Float2(2500f, 2000f);
            // Water moat from radius 110m to 260m completely isolating the island; island interior (<= 110m) is dense forest
            for (int z = 0; z < Res; z++)
            {
                for (int x = 0; x < Res; x++)
                {
                    float d = Float2.Distance(islandGrid.CellToWorld(x, z), islandObjective);
                    if (d <= 110f)
                        islandStatic[z * Res + x] = AirAssaultSolver.StaticFlag_PassableGround | AirAssaultSolver.StaticFlag_StealthCover;
                    else if (d <= 260f)
                        islandStatic[z * Res + x] = 0; // Deep water moat
                }
            }

            AirAssaultPlanResult islandPlan = AirAssaultSolver.SolvePlan(
                islandGrid,
                heloStart,
                islandObjective,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: 0f,
                heloSpeedMps: 60f);
            AssertEx.False(islandPlan.IsValid, "Water-locked forested island with no walkable open LZ must return IsValid = false.");

            // Direct deep-water click must also return IsValid = false
            AirAssaultGridInput lakeGrid = CreateOpenGrid(out byte[] lakeStatic, out _, out _);
            PaintCircleFlag(lakeGrid, lakeStatic, islandObjective, 600f, AirAssaultSolver.StaticFlag_PassableGround, setBit: false);
            AirAssaultPlanResult lakePlan = AirAssaultSolver.SolvePlan(
                lakeGrid,
                heloStart,
                islandObjective,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: 0f,
                heloSpeedMps: 60f);
            AssertEx.False(lakePlan.IsValid, "Deep-water objective must return IsValid = false.");

            // 3. Empty transport helicopter (hasCarriedInfantry: false)
            AirAssaultGridInput openGrid = CreateOpenGrid(out _, out _, out _);
            AirAssaultPlanResult emptyPlan = AirAssaultSolver.SolvePlan(
                openGrid,
                heloStart,
                new Float2(2000f, 2000f),
                hasCarriedInfantry: false,
                activeSmokeBloomEtaSec: 0f,
                heloSpeedMps: 60f);
            AssertEx.False(emptyPlan.IsValid, "Empty transport must return IsValid = false.");
            AssertEx.Equal("TRANSPORT EMPTY", emptyPlan.AbortReason);
        }

        public static void EvaluateMidFlightHotAbort_SuppressionAtOrAbove45Percent_EmergencyDropsIfWalkableNearObjectiveElseReverses()
        {
            AirAssaultGridInput grid = CreateOpenGrid(out byte[] staticFlags, out _, out _);
            Float2 heloStart = new Float2(400f, 2000f);
            Float2 objective = new Float2(3000f, 2000f);

            // Case A: suppression = 0.50f over clear walkable ground 380m from objective (<= 550m) -> EmergencyDropHere
            Float2 nearOpenPos = new Float2(2620f, 2000f); // 380m from objective
            HotAbortDecision dropDecision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                grid,
                nearOpenPos,
                heloStart,
                objective,
                currentSuppression01: 0.50f);
            AssertEx.Equal(eHotAbortAction.EmergencyDropHere, dropDecision.Action);

            // Exact threshold boundary (0.45f) also triggers emergency drop when over clear walkable ground <= 550m
            HotAbortDecision boundaryDecision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                grid,
                nearOpenPos,
                heloStart,
                objective,
                currentSuppression01: 0.45f);
            AssertEx.Equal(eHotAbortAction.EmergencyDropHere, boundaryDecision.Action);

            // Case B: suppression = 0.30f (< 0.45f) -> ContinueMission
            HotAbortDecision continueDecision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                grid,
                nearOpenPos,
                heloStart,
                objective,
                currentSuppression01: 0.30f);
            AssertEx.Equal(eHotAbortAction.ContinueMission, continueDecision.Action);

            // Case C: suppression = 0.50f over clear ground 1400m from objective (> 550m) -> ReverseAbortToSafety
            Float2 farOpenPos = new Float2(1600f, 2000f); // 1400m from objective
            HotAbortDecision farAbortDecision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                grid,
                farOpenPos,
                heloStart,
                objective,
                currentSuppression01: 0.50f);
            AssertEx.Equal(eHotAbortAction.ReverseAbortToSafety, farAbortDecision.Action);

            // Case D: suppression = 0.50f at 380m from objective, but directly over dense forest -> ReverseAbortToSafety
            Float2 forestPos = new Float2(2620f, 2120f);
            PaintCircleFlag(grid, staticFlags, forestPos, 70f, AirAssaultSolver.StaticFlag_StealthCover, setBit: true);
            HotAbortDecision forestAbortDecision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                grid,
                forestPos,
                heloStart,
                objective,
                currentSuppression01: 0.50f);
            AssertEx.Equal(eHotAbortAction.ReverseAbortToSafety, forestAbortDecision.Action);

            // Case E: suppression = 0.50f at 380m from objective, but directly over deep water -> ReverseAbortToSafety
            Float2 waterPos = new Float2(2620f, 1880f);
            PaintCircleFlag(grid, staticFlags, waterPos, 70f, AirAssaultSolver.StaticFlag_PassableGround, setBit: false);
            HotAbortDecision waterAbortDecision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                grid,
                waterPos,
                heloStart,
                objective,
                currentSuppression01: 0.50f);
            AssertEx.Equal(eHotAbortAction.ReverseAbortToSafety, waterAbortDecision.Action);
        }

        public static void SolvePlan_SmokeEtaNearObjective_SynchronizesPreHoldSeconds()
        {
            AirAssaultGridInput grid = CreateOpenGrid(out _, out _, out _);
            Float2 heloStart = new Float2(500f, 2000f);
            Float2 objective = new Float2(1700f, 2000f); // ~1200m flight
            const float heloSpeedMps = 60f;              // ~20s flight time
            const float smokeBloomEtaSec = 28.0f;        // target touchdown = 28.0 + 2.0 = 30.0s -> ~10.0s pre-hold

            AirAssaultPlanResult plan = AirAssaultSolver.SolvePlan(
                grid,
                heloStart,
                objective,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: smokeBloomEtaSec,
                heloSpeedMps: heloSpeedMps);

            AssertEx.True(plan.IsValid, "Expected valid plan for smoke TOT synchronization test.");
            AssertEx.True(plan.PreHoldSeconds > 5.0f, $"Expected positive PreHoldSeconds delaying liftoff, got {plan.PreHoldSeconds:F2}s.");
            AssertEx.Near(
                smokeBloomEtaSec + 2.0f,
                plan.PreHoldSeconds + plan.FlightDurationSeconds,
                0.05f,
                "PreHoldSeconds + FlightDurationSeconds must match smokeBloomEtaSec + 2.0f.");
        }

        public static void SolvePlan_UnthreatenedHighRidge_PreservesValleyNoeDetourDuringStringPulling()
        {
            AirAssaultGridInput grid = CreateOpenGrid(out _, out _, out float[] heights);
            Float2 heloStart = new Float2(600f, 2000f);
            Float2 objective = new Float2(3400f, 2000f);

            // Valley floor is 15m; place an unspotted/unthreatened 140m-high ridge plateau across the direct centerline
            // (X in [1500, 2500], Z in [1650, 2350]) with low 15m river valleys flanking north and south.
            for (int z = 0; z < Res; z++)
            {
                int row = z * Res;
                for (int x = 0; x < Res; x++)
                {
                    Float2 wp = grid.CellToWorld(x, z);
                    bool onRidge = wp.X >= 1500f && wp.X <= 2500f && wp.Z >= 1650f && wp.Z <= 2350f;
                    heights[row + x] = onRidge ? 140f : 15f;
                }
            }

            AirAssaultPlanResult plan = AirAssaultSolver.SolvePlan(
                grid,
                heloStart,
                objective,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: 0f,
                heloSpeedMps: 60f);

            AssertEx.True(plan.IsValid, "Expected valid NOE plan around unthreatened high ridge.");
            AssertEx.True(
                plan.IngressWaypoints != null && plan.IngressWaypoints.Count >= 2,
                $"String-pulling must preserve valley detour waypoints instead of collapsing to 1 straight ridge-crossing chord (count={plan.IngressWaypoints?.Count ?? 0}).");

            // Sample every ingress segment and verify the flight corridor stays down in the valley below the 140m ridge crest
            Float2 prev = heloStart;
            float maxSampledTerrainHeight = 0f;
            for (int i = 0; i < plan.IngressWaypoints.Count; i++)
            {
                Float2 wp = plan.IngressWaypoints[i];
                const int Samples = 24;
                for (int s = 1; s <= Samples; s++)
                {
                    Float2 pt = prev + (wp - prev) * ((float)s / Samples);
                    grid.WorldToCell(pt, out int cx, out int cz);
                    float h = grid.GetHeightAtCell(cz * Res + cx);
                    if (h > maxSampledTerrainHeight)
                        maxSampledTerrainHeight = h;
                }
                prev = wp;
            }

            AssertEx.True(
                maxSampledTerrainHeight < 60f,
                $"Expected NOE valley route to avoid 140m ridge crest, but string-pulled chord climbed to {maxSampledTerrainHeight:F1}m.");
        }
    }
}
