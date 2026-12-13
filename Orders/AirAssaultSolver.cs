using System;
using System.Collections.Generic;

namespace RegimentsTacticalOrders
{
    internal enum eHotAbortAction
    {
        ContinueMission = 0,
        EmergencyDropHere = 1,
        ReverseAbortToSafety = 2
    }

    /// <summary>
    /// Immutable value-type view over the 128x128 static mobility + helicopter AA threat grid.
    /// Zero UnityEngine dependencies so AirAssaultSolver executes identically in live gameplay and headless unit tests.
    /// </summary>
    internal readonly struct AirAssaultGridInput
    {
        public readonly int Resolution;
        public readonly Float2 BoundsMin;
        public readonly Float2 BoundsSize;
        public readonly byte[] StaticFlags;
        public readonly byte[] HeloThreatFlags;
        public readonly float[] Heights;

        public AirAssaultGridInput(
            int resolution,
            Float2 boundsMin,
            Float2 boundsSize,
            byte[] staticFlags,
            byte[] heloThreatFlags,
            float[] heights = null)
        {
            Resolution = resolution;
            BoundsMin = boundsMin;
            BoundsSize = boundsSize;
            StaticFlags = staticFlags;
            HeloThreatFlags = heloThreatFlags;
            Heights = heights;
        }

        public bool IsValid =>
            Resolution >= 4
            && BoundsSize.X > 1f
            && BoundsSize.Z > 1f
            && StaticFlags != null
            && StaticFlags.Length >= Resolution * Resolution
            && HeloThreatFlags != null
            && HeloThreatFlags.Length >= Resolution * Resolution;

        public float CellSizeMeters =>
            Resolution > 1
                ? (0.5f * (BoundsSize.X + BoundsSize.Z) / (Resolution - 1))
                : 1f;

        public void WorldToCell(Float2 world, out int cx, out int cz)
        {
            float sizeX = BoundsSize.X > 1f ? BoundsSize.X : 1f;
            float sizeZ = BoundsSize.Z > 1f ? BoundsSize.Z : 1f;
            float u = (world.X - BoundsMin.X) / sizeX;
            float v = (world.Z - BoundsMin.Z) / sizeZ;
            int maxIdx = Resolution - 1;
            cx = ClampInt((int)Math.Round(u * maxIdx), 0, maxIdx);
            cz = ClampInt((int)Math.Round(v * maxIdx), 0, maxIdx);
        }

        public Float2 CellToWorld(int cx, int cz)
        {
            float inv = Resolution > 1 ? (1f / (Resolution - 1)) : 0f;
            return new Float2(
                BoundsMin.X + cx * inv * BoundsSize.X,
                BoundsMin.Z + cz * inv * BoundsSize.Z);
        }

        public float GetHeightAtCell(int idx)
        {
            if (Heights == null || (uint)idx >= (uint)Heights.Length)
                return 0f;
            return Heights[idx];
        }

        public byte GetStaticFlagsAtWorld(Float2 world)
        {
            if (!IsValid)
                return 0;
            WorldToCell(world, out int cx, out int cz);
            return StaticFlags[cz * Resolution + cx];
        }

        public byte GetHeloThreatAtWorld(Float2 world)
        {
            if (!IsValid)
                return 0;
            WorldToCell(world, out int cx, out int cz);
            return HeloThreatFlags[cz * Resolution + cx];
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    internal readonly struct AirAssaultPlanResult
    {
        public readonly bool IsValid;
        public readonly string AbortReason;
        public readonly Float2 HeloStart;
        public readonly Float2 LandingZone;
        public readonly Float2 Objective;
        public readonly bool WasSpiraledFromObjective;
        public readonly float LzOffsetFromObjectiveMeters;
        public readonly float GroundAssaultDistanceMeters;
        public readonly float IngressDistanceMeters;
        public readonly float FlightDurationSeconds;
        public readonly float PreHoldSeconds;
        public readonly int ExposedKillZoneWaypointCount;
        public readonly IReadOnlyList<Float2> IngressWaypoints;
        public readonly IReadOnlyList<Float2> EgressWaypoints;

        public AirAssaultPlanResult(
            bool isValid,
            string abortReason,
            Float2 heloStart,
            Float2 landingZone,
            Float2 objective,
            bool wasSpiraledFromObjective,
            float lzOffsetFromObjectiveMeters,
            float groundAssaultDistanceMeters,
            float ingressDistanceMeters,
            float flightDurationSeconds,
            float preHoldSeconds,
            int exposedKillZoneWaypointCount,
            IReadOnlyList<Float2> ingressWaypoints,
            IReadOnlyList<Float2> egressWaypoints)
        {
            IsValid = isValid;
            AbortReason = abortReason ?? string.Empty;
            HeloStart = heloStart;
            LandingZone = landingZone;
            Objective = objective;
            WasSpiraledFromObjective = wasSpiraledFromObjective;
            LzOffsetFromObjectiveMeters = lzOffsetFromObjectiveMeters;
            GroundAssaultDistanceMeters = groundAssaultDistanceMeters;
            IngressDistanceMeters = ingressDistanceMeters;
            FlightDurationSeconds = flightDurationSeconds;
            PreHoldSeconds = preHoldSeconds;
            ExposedKillZoneWaypointCount = exposedKillZoneWaypointCount;
            IngressWaypoints = ingressWaypoints;
            EgressWaypoints = egressWaypoints;
        }

        public static AirAssaultPlanResult Invalid(Float2 heloStart, Float2 objective, string abortReason)
        {
            return new AirAssaultPlanResult(
                isValid: false,
                abortReason: abortReason,
                heloStart: heloStart,
                landingZone: objective,
                objective: objective,
                wasSpiraledFromObjective: false,
                lzOffsetFromObjectiveMeters: 0f,
                groundAssaultDistanceMeters: 0f,
                ingressDistanceMeters: 0f,
                flightDurationSeconds: 0f,
                preHoldSeconds: 0f,
                exposedKillZoneWaypointCount: 0,
                ingressWaypoints: Array.Empty<Float2>(),
                egressWaypoints: Array.Empty<Float2>());
        }
    }

    internal readonly struct HotAbortDecision
    {
        public readonly eHotAbortAction Action;
        public readonly Float2 TargetPosition;
        public readonly IReadOnlyList<Float2> EscapeWaypoints;
        public readonly string Reason;

        public HotAbortDecision(
            eHotAbortAction action,
            Float2 targetPosition,
            IReadOnlyList<Float2> escapeWaypoints,
            string reason)
        {
            Action = action;
            TargetPosition = targetPosition;
            EscapeWaypoints = escapeWaypoints ?? Array.Empty<Float2>();
            Reason = reason ?? string.Empty;
        }
    }

    /// <summary>
    /// Feature 1.1 Pure-C# Solver:
    /// - 8-way Nap-of-the-Earth (NOE) helicopter A* around spotted AA kill-zones & sightlines, hugging low-elevation valleys.
    /// - Spiral Defilade Landing Zone (LZ) selector (80m..480m) escaping dense forest/urban canopies and AA envelopes
    ///   while guaranteeing a contiguous walkable ground assault route for dismounted infantry to the objective.
    /// - Time-on-Target (TOT) liftoff pre-hold synchronizing touchdown to active smoke screen bloom (smokeBloomEtaSec + 2.0s).
    /// - Mid-flight Surprise-AA Hot-Abort (>= 45% suppression -> emergency hover-drop if over clear walkable ground <= 550m
    ///   from objective, else masked reverse-ingress abort to safety).
    /// </summary>
    internal static class AirAssaultSolver
    {
        // Bit-identical to TacticalThreatGridView static & threat flags (declared here to avoid UnityEngine dependency)
        public const byte StaticFlag_PassableGround = 1 << 0;
        public const byte StaticFlag_StealthCover   = 1 << 1;
        public const byte StaticFlag_Road           = 1 << 2;
        public const byte StaticFlag_Difficult      = 1 << 3;

        public const byte ThreatFlag_KillZone  = 1 << 0;
        public const byte ThreatFlag_Sightline = 1 << 1;

        public const float MinSpiralRadiusMeters = 80f;
        public const float MaxSpiralRadiusMeters = 480f;
        public const float EmergencyDropMaxObjectiveDistMeters = 550f;
        public const float DefaultHotAbortThreshold01 = 0.45f;
        public const float SmokeTouchdownBufferSeconds = 2.0f;

        private const float HeloKillZoneStepPenalty = 1200f;
        private const float HeloSightlineStepPenalty = 9.0f;
        private const float HeloElevationWeight = 0.65f;
        private const int MaxSimplifiedHeloWaypoints = 20;

        private static readonly int[] NeighborDx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] NeighborDz = { 0, 0, 1, -1, 1, -1, 1, -1 };
        private static readonly float[] NeighborStepLen =
        {
            1f, 1f, 1f, 1f, 1.41421356f, 1.41421356f, 1.41421356f, 1.41421356f
        };

        private static readonly object SolverLock = new object();

        // Reusable scratch arrays sized to 128x128 (expanded automatically if a test passes a larger grid)
        private static int _scratchCap;
        private static float[] _gScore;
        private static int[] _cameFrom;
        private static ushort[] _closedStamp;
        private static ushort[] _openStamp;
        private static ushort _stampCounter = 1;
        private static int[] _heapNodes;
        private static float[] _heapF;
        private static int _heapSize;
        private static float[] _groundDistCells;
        private static int[] _rawPathScratch;

        public static AirAssaultPlanResult SolvePlan(
            AirAssaultGridInput grid,
            Float2 heloStart,
            Float2 objective,
            bool hasCarriedInfantry,
            float activeSmokeBloomEtaSec,
            float heloSpeedMps)
        {
            if (!hasCarriedInfantry)
                return AirAssaultPlanResult.Invalid(heloStart, objective, "TRANSPORT EMPTY");

            if (!grid.IsValid)
                return AirAssaultPlanResult.Invalid(heloStart, objective, "THREAT GRID UNAVAILABLE");

            lock (SolverLock)
            {
                int nodeCount = grid.Resolution * grid.Resolution;
                EnsureScratchCapacity(nodeCount);

                grid.WorldToCell(objective, out int objX, out int objZ);
                int objNode = objZ * grid.Resolution + objX;

                // Objective itself must be standable by dismounted infantry (not deep water / impassable cliff)
                if ((grid.StaticFlags[objNode] & StaticFlag_PassableGround) == 0)
                    return AirAssaultPlanResult.Invalid(heloStart, objective, "NO WALKABLE LZ NEAR OBJECTIVE");

                // Flood-fill contiguous passable ground distances outward from objective so water-moated clearings are rejected
                float cellMeters = Math.Max(1f, grid.CellSizeMeters);
                float maxGroundSearchCells = (MaxSpiralRadiusMeters * 1.85f) / cellMeters + 4f;
                ComputeContiguousGroundDistancesFromObjective(grid, objNode, maxGroundSearchCells);

                // Select optimal clear open defilade LandingZone (either right at objective if completely clear/unthreatened,
                // or spiraled 80m..480m outward from forest/urban/AA threat)
                if (!TrySelectDefiladeLandingZone(
                    grid,
                    heloStart,
                    objective,
                    objNode,
                    cellMeters,
                    out Float2 landingZone,
                    out bool wasSpiraled,
                    out float groundWalkMeters))
                {
                    return AirAssaultPlanResult.Invalid(heloStart, objective, "NO WALKABLE LZ NEAR OBJECTIVE");
                }

                // Solve 8-way NOE helicopter ingress route (heloStart -> landingZone) avoiding ThreatFlag_KillZone
                List<Float2> ingressWaypoints = SolveNoeHeloRoute(grid, heloStart, landingZone);
                if (ingressWaypoints.Count == 0)
                    ingressWaypoints.Add(landingZone);

                // Measure ingress polyline arc length & count any waypoints forced into AA KillZone
                float ingressMeters = 0f;
                int exposedKillWpCount = 0;
                Float2 prev = heloStart;
                for (int i = 0; i < ingressWaypoints.Count; i++)
                {
                    Float2 wp = ingressWaypoints[i];
                    ingressMeters += Float2.Distance(prev, wp);
                    if ((grid.GetHeloThreatAtWorld(wp) & ThreatFlag_KillZone) != 0)
                        exposedKillWpCount++;
                    prev = wp;
                }

                // Build masked NOE egress route reversing the safe corridor back to heloStart
                var egressWaypoints = new List<Float2>(ingressWaypoints.Count);
                for (int i = ingressWaypoints.Count - 2; i >= 0; i--)
                    egressWaypoints.Add(ingressWaypoints[i]);
                if (Float2.DistanceSq(landingZone, heloStart) > 4f)
                    egressWaypoints.Add(heloStart);

                float effSpeedMps = Math.Max(1.0f, heloSpeedMps);
                float flightDurationSec = ingressMeters / effSpeedMps;
                float preHoldSec = 0f;
                if (activeSmokeBloomEtaSec > 0f)
                {
                    float desiredTouchdownSec = activeSmokeBloomEtaSec + SmokeTouchdownBufferSeconds;
                    if (desiredTouchdownSec > flightDurationSec)
                        preHoldSec = desiredTouchdownSec - flightDurationSec;
                }

                return new AirAssaultPlanResult(
                    isValid: true,
                    abortReason: string.Empty,
                    heloStart: heloStart,
                    landingZone: landingZone,
                    objective: objective,
                    wasSpiraledFromObjective: wasSpiraled,
                    lzOffsetFromObjectiveMeters: Float2.Distance(landingZone, objective),
                    groundAssaultDistanceMeters: groundWalkMeters,
                    ingressDistanceMeters: ingressMeters,
                    flightDurationSeconds: flightDurationSec,
                    preHoldSeconds: preHoldSec,
                    exposedKillZoneWaypointCount: exposedKillWpCount,
                    ingressWaypoints: ingressWaypoints,
                    egressWaypoints: egressWaypoints);
            }
        }

        public static HotAbortDecision EvaluateMidFlightHotAbort(
            AirAssaultGridInput grid,
            Float2 currentHeloPos,
            Float2 heloStart,
            Float2 objective,
            float currentSuppression01,
            float hotAbortThreshold01 = DefaultHotAbortThreshold01)
        {
            if (currentSuppression01 < hotAbortThreshold01)
            {
                return new HotAbortDecision(
                    eHotAbortAction.ContinueMission,
                    objective,
                    Array.Empty<Float2>(),
                    string.Empty);
            }

            float distToObjective = Float2.Distance(currentHeloPos, objective);
            if (grid.IsValid && distToObjective <= EmergencyDropMaxObjectiveDistMeters)
            {
                grid.WorldToCell(currentHeloPos, out int curX, out int curZ);
                int curNode = curZ * grid.Resolution + curX;
                byte curStatic = grid.StaticFlags[curNode];
                bool isOpenWalkablePad =
                    (curStatic & StaticFlag_PassableGround) != 0
                    && (curStatic & StaticFlag_StealthCover) == 0;

                if (isOpenWalkablePad)
                {
                    grid.WorldToCell(objective, out int objX, out int objZ);
                    int objNode = objZ * grid.Resolution + objX;
                    if ((grid.StaticFlags[objNode] & StaticFlag_PassableGround) != 0)
                    {
                        bool connected;
                        lock (SolverLock)
                        {
                            EnsureScratchCapacity(grid.Resolution * grid.Resolution);
                            float maxSearchCells = (EmergencyDropMaxObjectiveDistMeters * 2.2f) / Math.Max(1f, grid.CellSizeMeters) + 6f;
                            ComputeContiguousGroundDistancesFromObjective(grid, objNode, maxSearchCells);
                            connected = _groundDistCells[curNode] >= 0f;
                        }

                        if (connected)
                        {
                            return new HotAbortDecision(
                                eHotAbortAction.EmergencyDropHere,
                                currentHeloPos,
                                new[] { currentHeloPos },
                                "SURPRISE AA >= 45% — EMERGENCY HOVER-DROP");
                        }
                    }
                }
            }

            IReadOnlyList<Float2> escapeWaypoints;
            if (grid.IsValid)
            {
                lock (SolverLock)
                {
                    EnsureScratchCapacity(grid.Resolution * grid.Resolution);
                    escapeWaypoints = SolveNoeHeloRoute(grid, currentHeloPos, heloStart);
                }
            }
            else
            {
                escapeWaypoints = new[] { heloStart };
            }

            return new HotAbortDecision(
                eHotAbortAction.ReverseAbortToSafety,
                heloStart,
                escapeWaypoints,
                "SURPRISE AA >= 45% — REVERSE ABORT TO SAFETY");
        }

        private static bool TrySelectDefiladeLandingZone(
            AirAssaultGridInput grid,
            Float2 heloStart,
            Float2 objective,
            int objNode,
            float cellMeters,
            out Float2 bestLz,
            out bool wasSpiraled,
            out float bestGroundWalkMeters)
        {
            bestLz = objective;
            wasSpiraled = false;
            bestGroundWalkMeters = 0f;

            int res = grid.Resolution;
            int objX = objNode % res;
            int objZ = objNode / res;

            Float2 approachDir = (heloStart - objective).Normalized();

            // Determine local minimum terrain elevation around objective for defilade valley preference
            int cellRadius = (int)Math.Ceiling(MaxSpiralRadiusMeters / Math.Max(1f, cellMeters)) + 1;
            int minX = Math.Max(0, objX - cellRadius);
            int maxX = Math.Min(res - 1, objX + cellRadius);
            int minZ = Math.Max(0, objZ - cellRadius);
            int maxZ = Math.Min(res - 1, objZ + cellRadius);

            float minLocalHeight = float.PositiveInfinity;
            for (int z = minZ; z <= maxZ; z++)
            {
                int row = z * res;
                for (int x = minX; x <= maxX; x++)
                {
                    float h = grid.GetHeightAtCell(row + x);
                    if (h < minLocalHeight)
                        minLocalHeight = h;
                }
            }
            if (float.IsInfinity(minLocalHeight))
                minLocalHeight = 0f;

            bool foundSafeFromKillZone = false;
            float bestSafeScore = float.PositiveInfinity;
            Float2 bestSafePos = objective;
            bool bestSafeSpiraled = false;
            float bestSafeWalkM = 0f;

            bool foundFallbackInKillZone = false;
            float bestFallbackScore = float.PositiveInfinity;
            Float2 bestFallbackPos = objective;
            bool bestFallbackSpiraled = false;
            float bestFallbackWalkM = 0f;

            // 1. Evaluate direct objective landing (r = 0) ONLY when objective cell itself is clear open passable ground
            byte objStatic = grid.StaticFlags[objNode];
            bool objIsOpenPad =
                (objStatic & StaticFlag_PassableGround) != 0
                && (objStatic & StaticFlag_StealthCover) == 0;

            if (objIsOpenPad)
            {
                byte objThreat = grid.HeloThreatFlags[objNode];
                bool objInKill = (objThreat & ThreatFlag_KillZone) != 0;
                bool objInSight = (objThreat & ThreatFlag_Sightline) != 0;
                float hDelta = Math.Max(0f, grid.GetHeightAtCell(objNode) - minLocalHeight);
                float score = (objInSight ? 260f : 0f) + hDelta * 1.8f;

                if (!objInKill)
                {
                    foundSafeFromKillZone = true;
                    bestSafeScore = score;
                    bestSafePos = objective;
                    bestSafeSpiraled = false;
                    bestSafeWalkM = 0f;
                }
                else
                {
                    foundFallbackInKillZone = true;
                    bestFallbackScore = score;
                    bestFallbackPos = objective;
                    bestFallbackSpiraled = false;
                    bestFallbackWalkM = 0f;
                }
            }

            // 2. Evaluate spiral defilade rings [80m..480m] + all grid cell centers in [80m..480m]
            //    so neither narrow clearings nor exact ring radii are ever missed.
            const int AngularSpokes = 24;
            const float TwoPi = (float)(Math.PI * 2.0);
            for (float radius = MinSpiralRadiusMeters; radius <= MaxSpiralRadiusMeters + 0.5f; radius += 40f)
            {
                float clampedR = Math.Min(radius, MaxSpiralRadiusMeters);
                for (int a = 0; a < AngularSpokes; a++)
                {
                    float ang = a * (TwoPi / AngularSpokes);
                    Float2 candWorld = new Float2(
                        objective.X + (float)Math.Cos(ang) * clampedR,
                        objective.Z + (float)Math.Sin(ang) * clampedR);

                    if (!IsPointInsideBounds(grid, candWorld))
                        continue;

                    grid.WorldToCell(candWorld, out int cx, out int cz);
                    EvaluateLzCandidate(
                        grid,
                        cx,
                        cz,
                        candWorld,
                        objective,
                        approachDir,
                        cellMeters,
                        minLocalHeight,
                        ref foundSafeFromKillZone,
                        ref bestSafeScore,
                        ref bestSafePos,
                        ref bestSafeSpiraled,
                        ref bestSafeWalkM,
                        ref foundFallbackInKillZone,
                        ref bestFallbackScore,
                        ref bestFallbackPos,
                        ref bestFallbackSpiraled,
                        ref bestFallbackWalkM);
                }
            }

            for (int z = minZ; z <= maxZ; z++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    Float2 cellWorld = grid.CellToWorld(x, z);
                    float euclid = Float2.Distance(cellWorld, objective);
                    if (euclid < MinSpiralRadiusMeters || euclid > MaxSpiralRadiusMeters)
                        continue;

                    EvaluateLzCandidate(
                        grid,
                        x,
                        z,
                        cellWorld,
                        objective,
                        approachDir,
                        cellMeters,
                        minLocalHeight,
                        ref foundSafeFromKillZone,
                        ref bestSafeScore,
                        ref bestSafePos,
                        ref bestSafeSpiraled,
                        ref bestSafeWalkM,
                        ref foundFallbackInKillZone,
                        ref bestFallbackScore,
                        ref bestFallbackPos,
                        ref bestFallbackSpiraled,
                        ref bestFallbackWalkM);
                }
            }

            if (foundSafeFromKillZone)
            {
                bestLz = bestSafePos;
                wasSpiraled = bestSafeSpiraled;
                bestGroundWalkMeters = bestSafeWalkM;
                return true;
            }

            if (foundFallbackInKillZone)
            {
                bestLz = bestFallbackPos;
                wasSpiraled = bestFallbackSpiraled;
                bestGroundWalkMeters = bestFallbackWalkM;
                return true;
            }

            return false;
        }

        private static void EvaluateLzCandidate(
            AirAssaultGridInput grid,
            int cx,
            int cz,
            Float2 candWorld,
            Float2 objective,
            Float2 approachDir,
            float cellMeters,
            float minLocalHeight,
            ref bool foundSafe,
            ref float bestSafeScore,
            ref Float2 bestSafePos,
            ref bool bestSafeSpiraled,
            ref float bestSafeWalkM,
            ref bool foundFallback,
            ref float bestFallbackScore,
            ref Float2 bestFallbackPos,
            ref bool bestFallbackSpiraled,
            ref float bestFallbackWalkM)
        {
            int idx = cz * grid.Resolution + cx;
            byte sFlags = grid.StaticFlags[idx];

            // Must be clear open walkable ground (passable + NOT forest/urban)
            if ((sFlags & StaticFlag_PassableGround) == 0 || (sFlags & StaticFlag_StealthCover) != 0)
                return;

            // Must have a contiguous walkable ground route to objective
            float walkCells = _groundDistCells[idx];
            if (walkCells < 0f)
                return;

            float euclidDist = Float2.Distance(candWorld, objective);
            if (euclidDist < MinSpiralRadiusMeters || euclidDist > MaxSpiralRadiusMeters)
                return;

            float walkMeters = Math.Max(euclidDist, walkCells * cellMeters);
            byte tFlags = grid.HeloThreatFlags[idx];
            bool inKillZone = (tFlags & ThreatFlag_KillZone) != 0;
            bool inSightline = (tFlags & ThreatFlag_Sightline) != 0;
            float hDelta = Math.Max(0f, grid.GetHeightAtCell(idx) - minLocalHeight);

            Float2 fromObjDir = (candWorld - objective).Normalized();
            float approachAlignBonus = Float2.Dot(fromObjDir, approachDir) * 18f; // Prefer landing on friendly approach side

            float score = walkMeters
                        + (inSightline ? 260f : 0f)
                        + hDelta * 1.8f
                        - approachAlignBonus;

            if (!inKillZone)
            {
                if (!foundSafe || score < bestSafeScore)
                {
                    foundSafe = true;
                    bestSafeScore = score;
                    bestSafePos = candWorld;
                    bestSafeSpiraled = true;
                    bestSafeWalkM = walkMeters;
                }
            }
            else
            {
                if (!foundFallback || score < bestFallbackScore)
                {
                    foundFallback = true;
                    bestFallbackScore = score;
                    bestFallbackPos = candWorld;
                    bestFallbackSpiraled = true;
                    bestFallbackWalkM = walkMeters;
                }
            }
        }

        private static bool IsPointInsideBounds(AirAssaultGridInput grid, Float2 pt)
        {
            return pt.X >= grid.BoundsMin.X
                && pt.X <= grid.BoundsMin.X + grid.BoundsSize.X
                && pt.Z >= grid.BoundsMin.Z
                && pt.Z <= grid.BoundsMin.Z + grid.BoundsSize.Z;
        }

        private static void ComputeContiguousGroundDistancesFromObjective(
            AirAssaultGridInput grid,
            int objNode,
            float maxDistCells)
        {
            int res = grid.Resolution;
            int total = res * res;
            for (int i = 0; i < total; i++)
                _groundDistCells[i] = -1f;

            _heapSize = 0;
            _groundDistCells[objNode] = 0f;
            HeapPush(objNode, 0f);

            while (_heapSize > 0)
            {
                int cur = HeapPop(out float curDist);
                if (curDist > _groundDistCells[cur] + 1e-4f)
                    continue;
                if (curDist > maxDistCells)
                    continue;

                int cx = cur % res;
                int cz = cur / res;

                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + NeighborDx[d];
                    int nz = cz + NeighborDz[d];
                    if ((uint)nx >= (uint)res || (uint)nz >= (uint)res)
                        continue;

                    int next = nz * res + nx;
                    if ((grid.StaticFlags[next] & StaticFlag_PassableGround) == 0)
                        continue;

                    // Prevent diagonal corner-cutting across impassable water/cliffs
                    if (d >= 4)
                    {
                        int adj1 = cz * res + nx;
                        int adj2 = nz * res + cx;
                        if ((grid.StaticFlags[adj1] & StaticFlag_PassableGround) == 0
                            || (grid.StaticFlags[adj2] & StaticFlag_PassableGround) == 0)
                        {
                            continue;
                        }
                    }

                    float nd = curDist + NeighborStepLen[d];
                    if (nd <= maxDistCells && (_groundDistCells[next] < 0f || nd < _groundDistCells[next]))
                    {
                        _groundDistCells[next] = nd;
                        HeapPush(next, nd);
                    }
                }
            }
        }

        private static List<Float2> SolveNoeHeloRoute(AirAssaultGridInput grid, Float2 startWorld, Float2 goalWorld)
        {
            int res = grid.Resolution;
            int nodeCount = res * res;

            grid.WorldToCell(startWorld, out int sx, out int sz);
            grid.WorldToCell(goalWorld, out int gx, out int gz);
            int startNode = sz * res + sx;
            int goalNode = gz * res + gx;

            if (startNode == goalNode)
                return new List<Float2>(1) { goalWorld };

            // Fast check: if straight line from startWorld to goalWorld is completely free of KillZone & Sightline
            // and terrain elevation is uniform, fly direct!
            if (IsDirectWorldSegmentCompletelyClean(grid, startWorld, goalWorld))
                return new List<Float2>(1) { goalWorld };

            float minGridH = 0f;
            float invHeightSpan = 0f;
            if (grid.Heights != null && grid.Heights.Length >= nodeCount)
            {
                minGridH = float.PositiveInfinity;
                float maxGridH = float.NegativeInfinity;
                for (int i = 0; i < nodeCount; i++)
                {
                    float h = grid.Heights[i];
                    if (h < minGridH) minGridH = h;
                    if (h > maxGridH) maxGridH = h;
                }
                float span = maxGridH - minGridH;
                if (span > 5f)
                    invHeightSpan = 1f / span;
            }

            ushort stamp = NextStamp(nodeCount);
            _heapSize = 0;
            _gScore[startNode] = 0f;
            _cameFrom[startNode] = -1;
            _openStamp[startNode] = stamp;
            HeapPush(startNode, OctileHeuristic(sx, sz, gx, gz));

            bool reached = false;
            while (_heapSize > 0)
            {
                int current = HeapPop(out _);
                if (_closedStamp[current] == stamp)
                    continue;
                _closedStamp[current] = stamp;

                if (current == goalNode)
                {
                    reached = true;
                    break;
                }

                int cx = current % res;
                int cz = current / res;
                float curG = _gScore[current];

                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + NeighborDx[d];
                    int nz = cz + NeighborDz[d];
                    if ((uint)nx >= (uint)res || (uint)nz >= (uint)res)
                        continue;

                    int next = nz * res + nx;
                    if (_closedStamp[next] == stamp)
                        continue;

                    // Prevent diagonal corner-cutting across AA KillZone cells
                    if (d >= 4)
                    {
                        int adj1 = cz * res + nx;
                        int adj2 = nz * res + cx;
                        if (((grid.HeloThreatFlags[adj1] | grid.HeloThreatFlags[adj2]) & ThreatFlag_KillZone) != 0
                            && (grid.HeloThreatFlags[current] & ThreatFlag_KillZone) == 0)
                        {
                            continue;
                        }
                    }

                    float cellCost = 1.0f;
                    byte threat = grid.HeloThreatFlags[next];
                    if ((threat & ThreatFlag_KillZone) != 0)
                        cellCost += HeloKillZoneStepPenalty;
                    else if ((threat & ThreatFlag_Sightline) != 0)
                        cellCost += HeloSightlineStepPenalty;

                    if (invHeightSpan > 0f)
                    {
                        float normH = (grid.Heights[next] - minGridH) * invHeightSpan;
                        cellCost += normH * HeloElevationWeight;
                    }

                    float tentativeG = curG + NeighborStepLen[d] * cellCost;
                    if (_openStamp[next] != stamp || tentativeG < _gScore[next])
                    {
                        _gScore[next] = tentativeG;
                        _cameFrom[next] = current;
                        _openStamp[next] = stamp;
                        HeapPush(next, tentativeG + OctileHeuristic(nx, nz, gx, gz) * 0.98f);
                    }
                }
            }

            if (!reached)
                return new List<Float2>(1) { goalWorld };

            // Reconstruct raw cell path backward from goalNode to startNode
            int rawLen = 0;
            int cursor = goalNode;
            while (cursor != -1 && cursor != startNode && rawLen < _rawPathScratch.Length)
            {
                _rawPathScratch[rawLen++] = cursor;
                cursor = _cameFrom[cursor];
            }

            if (rawLen == 0)
                return new List<Float2>(1) { goalWorld };

            for (int i = 0; i < rawLen / 2; i++)
            {
                int tmp = _rawPathScratch[i];
                _rawPathScratch[i] = _rawPathScratch[rawLen - 1 - i];
                _rawPathScratch[rawLen - 1 - i] = tmp;
            }

            // String-pull intermediate waypoints ONLY across verified AA-free and ridge-free NOE chords
            var waypoints = new List<Float2>(Math.Min(MaxSimplifiedHeloWaypoints, rawLen));
            Float2 anchorWorld = startWorld;
            byte anchorThreat = grid.GetHeloThreatAtWorld(anchorWorld);
            int anchorRawIdx = -1;
            int rawIdx = 0;
            bool hasHeights = grid.Heights != null && grid.Heights.Length >= nodeCount;

            while (rawIdx < rawLen)
            {
                int furthest = rawIdx;
                for (int probe = rawLen - 1; probe > rawIdx; probe--)
                {
                    Float2 probeWorld = (probe == rawLen - 1)
                        ? goalWorld
                        : grid.CellToWorld(_rawPathScratch[probe] % res, _rawPathScratch[probe] / res);
                    byte probeThreat = grid.GetHeloThreatAtWorld(probeWorld);

                    float maxUnderlyingPathH = 0f;
                    if (hasHeights)
                    {
                        maxUnderlyingPathH = Math.Max(GetHeightAtWorld(grid, anchorWorld), GetHeightAtWorld(grid, probeWorld));
                        int startCheck = Math.Max(0, anchorRawIdx);
                        for (int k = startCheck; k <= probe; k++)
                        {
                            float cellH = grid.GetHeightAtCell(_rawPathScratch[k]);
                            if (cellH > maxUnderlyingPathH)
                                maxUnderlyingPathH = cellH;
                        }
                    }

                    if (IsHeloWorldChordSafe(grid, anchorWorld, anchorThreat, probeWorld, probeThreat, hasHeights, maxUnderlyingPathH))
                    {
                        furthest = probe;
                        break;
                    }
                }

                Float2 chosenWorld = (furthest == rawLen - 1)
                    ? goalWorld
                    : grid.CellToWorld(_rawPathScratch[furthest] % res, _rawPathScratch[furthest] / res);

                waypoints.Add(chosenWorld);
                anchorWorld = chosenWorld;
                anchorThreat = grid.GetHeloThreatAtWorld(chosenWorld);
                anchorRawIdx = furthest;
                rawIdx = furthest + 1;
            }

            if (waypoints.Count == 0 || Float2.DistanceSq(waypoints[waypoints.Count - 1], goalWorld) > 1e-3f)
                waypoints.Add(goalWorld);

            return waypoints;
        }

        private static bool IsDirectWorldSegmentCompletelyClean(AirAssaultGridInput grid, Float2 a, Float2 b)
        {
            float dist = Float2.Distance(a, b);
            int steps = Math.Max(4, (int)Math.Ceiling(dist / Math.Max(4f, grid.CellSizeMeters * 0.4f)));
            float baseH = grid.IsValid ? GetHeightAtWorld(grid, a) : 0f;

            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps;
                Float2 pt = a + (b - a) * t;
                if (grid.GetHeloThreatAtWorld(pt) != 0)
                    return false;
                if (grid.Heights != null && Math.Abs(GetHeightAtWorld(grid, pt) - baseH) > 8f)
                    return false;
            }
            return true;
        }

        private static float GetHeightAtWorld(AirAssaultGridInput grid, Float2 pt)
        {
            grid.WorldToCell(pt, out int cx, out int cz);
            return grid.GetHeightAtCell(cz * grid.Resolution + cx);
        }

        private static bool IsHeloWorldChordSafe(
            AirAssaultGridInput grid,
            Float2 a,
            byte threatA,
            Float2 b,
            byte threatB,
            bool checkTerrainElevation,
            float maxUnderlyingPathHeight)
        {
            float dist = Float2.Distance(a, b);
            int steps = Math.Max(2, (int)Math.Ceiling(dist / Math.Max(4f, grid.CellSizeMeters * 0.33f)));
            bool endpointsInKill = ((threatA & ThreatFlag_KillZone) != 0) && ((threatB & ThreatFlag_KillZone) != 0);
            bool endpointsInSight = ((threatA & (ThreatFlag_KillZone | ThreatFlag_Sightline)) != 0)
                                 && ((threatB & (ThreatFlag_KillZone | ThreatFlag_Sightline)) != 0);

            float hA = checkTerrainElevation ? GetHeightAtWorld(grid, a) : 0f;
            float hB = checkTerrainElevation ? GetHeightAtWorld(grid, b) : 0f;

            for (int s = 1; s < steps; s++)
            {
                float t = (float)s / steps;
                Float2 pt = a + (b - a) * t;
                byte thr = grid.GetHeloThreatAtWorld(pt);

                if (!endpointsInKill && (thr & ThreatFlag_KillZone) != 0)
                    return false;

                if (!endpointsInSight && (thr & ThreatFlag_Sightline) != 0)
                    return false;

                if (checkTerrainElevation)
                {
                    float sampleH = GetHeightAtWorld(grid, pt);
                    float chordLineH = hA + (hB - hA) * t;
                    // Reject shortcuts that climb over ridges higher than the A* valley path or chord baseline
                    if (sampleH > maxUnderlyingPathHeight + 10f || sampleH > chordLineH + 12f)
                        return false;
                }
            }
            return true;
        }

        private static float OctileHeuristic(int ax, int az, int bx, int bz)
        {
            int dx = Math.Abs(bx - ax);
            int dz = Math.Abs(bz - az);
            int mn = dx < dz ? dx : dz;
            int mx = dx > dz ? dx : dz;
            return (mx - mn) + mn * 1.41421356f;
        }

        private static void EnsureScratchCapacity(int nodeCount)
        {
            if (_scratchCap >= nodeCount)
                return;

            _scratchCap = Math.Max(nodeCount, 128 * 128);
            _gScore = new float[_scratchCap];
            _cameFrom = new int[_scratchCap];
            _closedStamp = new ushort[_scratchCap];
            _openStamp = new ushort[_scratchCap];
            _heapNodes = new int[_scratchCap * 2 + 4];
            _heapF = new float[_scratchCap * 2 + 4];
            _groundDistCells = new float[_scratchCap];
            _rawPathScratch = new int[_scratchCap];
            _stampCounter = 1;
        }

        private static ushort NextStamp(int nodeCount)
        {
            if (++_stampCounter >= ushort.MaxValue - 2)
            {
                Array.Clear(_closedStamp, 0, nodeCount);
                Array.Clear(_openStamp, 0, nodeCount);
                _stampCounter = 1;
            }
            return _stampCounter;
        }

        private static void HeapPush(int node, float f)
        {
            if (_heapSize + 1 >= _heapNodes.Length)
            {
                int newLen = _heapNodes.Length * 2;
                Array.Resize(ref _heapNodes, newLen);
                Array.Resize(ref _heapF, newLen);
            }

            int i = ++_heapSize;
            while (i > 1)
            {
                int p = i >> 1;
                if (_heapF[p] <= f)
                    break;
                _heapNodes[i] = _heapNodes[p];
                _heapF[i] = _heapF[p];
                i = p;
            }
            _heapNodes[i] = node;
            _heapF[i] = f;
        }

        private static int HeapPop(out float topF)
        {
            int top = _heapNodes[1];
            topF = _heapF[1];
            int lastNode = _heapNodes[_heapSize];
            float lastF = _heapF[_heapSize];
            _heapSize--;

            int i = 1;
            while ((i << 1) <= _heapSize)
            {
                int c = i << 1;
                if (c + 1 <= _heapSize && _heapF[c + 1] < _heapF[c])
                    c++;
                if (lastF <= _heapF[c])
                    break;
                _heapNodes[i] = _heapNodes[c];
                _heapF[i] = _heapF[c];
                i = c;
            }
            if (_heapSize >= 1)
            {
                _heapNodes[i] = lastNode;
                _heapF[i] = lastF;
            }
            return top;
        }
    }
}
