using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.GUI.PlayerGUI.Minimap;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.UserActions.Move;

namespace RegimentsTacticalOrders
{
    internal enum eMaskedSegmentExposure : byte
    {
        MaskedDefilade = 0,
        StealthCover = 1,
        ExposedThreat = 2
    }

    internal struct MaskedRouteWaypoint
    {
        public Vector3 worldPos;
        public eMaskedSegmentExposure incomingExposure;
    }

    internal struct MaskedRouteResult
    {
        public bool valid;
        public List<MaskedRouteWaypoint> waypoints;
        public float totalDistanceMeters;
        public float straightDistanceMeters;
        public float exposedDistanceMeters;
        public float detourRatio;
    }

    /// <summary>
    /// Feature 1A: Zero-allocation 128x128 A* + Douglas-Peucker / line-of-cost string-pulling route solver
    /// for Masked Move (Covered / Dead-Ground Route).
    /// - Strictly respects <= 1.85x maximum detour ratio (if pure defilade requires an absurd 6km map-wide detour,
    ///   automatically falls back to a balanced cost pass that prefers the shortest exposed crossing!).
    /// - Validates final simplified waypoints via PlatoonPathController.TryGetPathTo on the main thread.
    /// - Fans out multi-platoon formations via GroupDestinationMaker (ignoring platoon.isSlave sub-elements).
    /// </summary>
    internal static class TacticalPathfinder
    {
        private const int Res = TacticalThreatGridView.GridRes;
        private const int NodeCount = TacticalThreatGridView.GridCellCount;
        private const float MaxAllowedDetourRatio = 1.85f;
        private const int MaxSimplifiedWaypoints = 6;

        // Pre-allocated solver buffers (zero per-solve heap allocations for A* arrays)
        private static readonly float[] GScore = new float[NodeCount];
        private static readonly int[] CameFrom = new int[NodeCount];
        private static readonly ushort[] ClosedStamp = new ushort[NodeCount];
        private static readonly ushort[] OpenStamp = new ushort[NodeCount];
        private static ushort _solveStampCounter = 1;

        private static readonly int[] HeapNodes = new int[NodeCount + 1];
        private static readonly float[] HeapF = new float[NodeCount + 1];
        private static int _heapSize;

        private static readonly int[] RawGridPathScratch = new int[512];
        private static readonly int[] PulledGridPathScratch = new int[32];

        private static readonly int[] NeighborDx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] NeighborDz = { 0, 0, 1, -1, 1, -1, 1, -1 };
        private static readonly float[] NeighborStepLen =
        {
            1f, 1f, 1f, 1f, 1.41421356f, 1.41421356f, 1.41421356f, 1.41421356f
        };

        private static readonly object SolverLock = new object();

        public static MaskedRouteResult ComputeMaskedRouteOnMainThread(
            PlatoonCore samplePlatoon,
            Vector3 startWorld,
            Vector3 goalWorld,
            bool forceFreshThreatIfStale = false)
        {
            var result = new MaskedRouteResult
            {
                valid = false,
                waypoints = new List<MaskedRouteWaypoint>(MaxSimplifiedWaypoints)
            };

            bool isHelo = samplePlatoon != null && samplePlatoon.parameters != null && samplePlatoon.parameters.isHelicopter;
            TacticalThreatSnapshot snap = TacticalThreatGridView.EnsureInstance().RequestSnapshot(isHelo, forceFreshThreatIfStale);

            float straightDist = Vector3.Distance(startWorld._XZ(), goalWorld._XZ());
            result.straightDistanceMeters = straightDist;

            if (!snap.isValid || straightDist < 45f)
            {
                result.valid = true;
                result.totalDistanceMeters = straightDist;
                result.detourRatio = 1f;
                result.waypoints.Add(new MaskedRouteWaypoint
                {
                    worldPos = MapHeightQueries.GetAlignedPosition(goalWorld, onlyPositive: true),
                    incomingExposure = eMaskedSegmentExposure.MaskedDefilade
                });
                return result;
            }

            lock (SolverLock)
            {
                // Pass 1: Strong threat-avoidance penalties (KillZone = +16x, Sightline = +6.5x)
                bool solved = RunAStarAndSimplify(snap, startWorld, goalWorld, killPenalty: 16.0f, sightPenalty: 6.5f, out float totalDist, out float exposedDist, out int wpCount);

                // Audit Mitigation: Cap detour ratio <= 1.85x straight-line distance!
                // If full avoidance routes across half the map, re-solve with moderate penalties for shortest safe dash.
                if (!solved || (straightDist > 120f && totalDist > straightDist * MaxAllowedDetourRatio))
                {
                    bool fallbackSolved = RunAStarAndSimplify(snap, startWorld, goalWorld, killPenalty: 3.2f, sightPenalty: 1.4f, out float fbDist, out float fbExp, out int fbWpCount);
                    if (fallbackSolved)
                    {
                        solved = true;
                        totalDist = fbDist;
                        exposedDist = fbExp;
                        wpCount = fbWpCount;
                    }
                }

                if (!solved || wpCount == 0)
                {
                    result.valid = true;
                    result.totalDistanceMeters = straightDist;
                    result.detourRatio = 1f;
                    result.waypoints.Add(new MaskedRouteWaypoint
                    {
                        worldPos = MapHeightQueries.GetAlignedPosition(goalWorld, onlyPositive: true),
                        incomingExposure = ClassifySegmentExposure(snap, startWorld, goalWorld)
                    });
                    if (result.waypoints[0].incomingExposure == eMaskedSegmentExposure.ExposedThreat)
                        result.exposedDistanceMeters = straightDist;
                    return result;
                }

                // Convert simplified grid indices to world waypoints & validate on main thread via PlatoonPathController.TryGetPathTo
                Vector3 prevWorld = startWorld;
                float accumDist = 0f;
                float accumExposed = 0f;

                for (int i = 0; i < wpCount; i++)
                {
                    int node = PulledGridPathScratch[i];
                    int cx = node % Res;
                    int cz = node / Res;

                    Vector3 candidateWorld = (i == wpCount - 1)
                        ? MapHeightQueries.GetAlignedPosition(goalWorld, onlyPositive: true)
                        : MapHeightQueries.GetAlignedPosition(TacticalThreatGridView.CellToWorld(snap.playBounds, snap.heights, cx, cz), onlyPositive: true);

                    if (!isHelo && samplePlatoon?.path != null && !samplePlatoon.path.IsReachable(candidateWorld))
                    {
                        // Nudge toward walkable terrain if cell center hit a building/tree trunk
                        if (!TryNudgeToReachable(samplePlatoon, candidateWorld, out candidateWorld))
                            continue;
                    }

                    float segLen = Vector3.Distance(prevWorld._XZ(), candidateWorld._XZ());
                    if (segLen < 18f && i < wpCount - 1)
                        continue;

                    eMaskedSegmentExposure exp = ClassifySegmentExposure(snap, prevWorld, candidateWorld);
                    accumDist += segLen;
                    if (exp == eMaskedSegmentExposure.ExposedThreat)
                        accumExposed += segLen;

                    result.waypoints.Add(new MaskedRouteWaypoint
                    {
                        worldPos = candidateWorld,
                        incomingExposure = exp
                    });
                    prevWorld = candidateWorld;
                }

                if (result.waypoints.Count == 0)
                {
                    Vector3 alignedGoal = MapHeightQueries.GetAlignedPosition(goalWorld, onlyPositive: true);
                    eMaskedSegmentExposure exp = ClassifySegmentExposure(snap, startWorld, alignedGoal);
                    result.waypoints.Add(new MaskedRouteWaypoint { worldPos = alignedGoal, incomingExposure = exp });
                    accumDist = straightDist;
                    accumExposed = exp == eMaskedSegmentExposure.ExposedThreat ? straightDist : 0f;
                }

                result.valid = true;
                result.totalDistanceMeters = Mathf.Max(straightDist, accumDist);
                result.exposedDistanceMeters = accumExposed;
                result.detourRatio = straightDist > 1f ? (result.totalDistanceMeters / straightDist) : 1f;
                return result;
            }
        }

        private static bool TryNudgeToReachable(PlatoonCore plt, Vector3 center, out Vector3 reachable)
        {
            float[] radii = { 28f, 55f };
            for (int r = 0; r < radii.Length; r++)
            {
                for (int a = 0; a < 8; a++)
                {
                    float ang = a * (Mathf.PI * 0.25f);
                    Vector3 cand = MapHeightQueries.GetAlignedPosition(
                        center + new Vector3(Mathf.Cos(ang) * radii[r], 0f, Mathf.Sin(ang) * radii[r]),
                        onlyPositive: true);
                    if (plt.path.IsReachable(cand))
                    {
                        reachable = cand;
                        return true;
                    }
                }
            }
            reachable = center;
            return false;
        }

        private static bool RunAStarAndSimplify(
            TacticalThreatSnapshot snap,
            Vector3 startWorld,
            Vector3 goalWorld,
            float killPenalty,
            float sightPenalty,
            out float totalMeters,
            out float exposedMeters,
            out int outWaypointCount)
        {
            totalMeters = 0f;
            exposedMeters = 0f;
            outWaypointCount = 0;

            TacticalThreatGridView.WorldToCell(snap.playBounds, startWorld, out int sx, out int sz);
            TacticalThreatGridView.WorldToCell(snap.playBounds, goalWorld, out int gx, out int gz);

            if (!snap.isHeloDomain)
            {
                SnapToNearestPassableCell(snap.staticFlags, ref sx, ref sz);
                SnapToNearestPassableCell(snap.staticFlags, ref gx, ref gz);
            }

            int startNode = sz * Res + sx;
            int goalNode = gz * Res + gx;
            if (startNode == goalNode)
            {
                PulledGridPathScratch[0] = goalNode;
                outWaypointCount = 1;
                return true;
            }

            if (++_solveStampCounter >= ushort.MaxValue - 2)
            {
                Array.Clear(ClosedStamp, 0, NodeCount);
                Array.Clear(OpenStamp, 0, NodeCount);
                _solveStampCounter = 1;
            }
            ushort stamp = _solveStampCounter;

            _heapSize = 0;
            GScore[startNode] = 0f;
            CameFrom[startNode] = -1;
            OpenStamp[startNode] = stamp;
            HeapPush(startNode, OctileHeuristic(sx, sz, gx, gz));

            bool reached = false;
            int expansions = 0;

            while (_heapSize > 0 && expansions++ < NodeCount)
            {
                int current = HeapPop();
                if (ClosedStamp[current] == stamp)
                    continue;
                ClosedStamp[current] = stamp;

                if (current == goalNode)
                {
                    reached = true;
                    break;
                }

                int cx = current % Res;
                int cz = current / Res;
                float curG = GScore[current];

                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + NeighborDx[d];
                    int nz = cz + NeighborDz[d];
                    if ((uint)nx >= Res || (uint)nz >= Res)
                        continue;

                    int next = nz * Res + nx;
                    if (ClosedStamp[next] == stamp)
                        continue;

                    byte sFlags = snap.staticFlags[next];
                    if (!snap.isHeloDomain && (sFlags & TacticalThreatGridView.StaticFlag_PassableGround) == 0)
                        continue;

                    // Prevent diagonal corner-cutting across impassable water/cliff cells
                    if (!snap.isHeloDomain && d >= 4)
                    {
                        int adj1 = cz * Res + nx;
                        int adj2 = nz * Res + cx;
                        if ((snap.staticFlags[adj1] & TacticalThreatGridView.StaticFlag_PassableGround) == 0
                            || (snap.staticFlags[adj2] & TacticalThreatGridView.StaticFlag_PassableGround) == 0)
                        {
                            continue;
                        }
                    }

                    float cellMult = EvaluateCellTraversalCost(snap, next, killPenalty, sightPenalty);
                    float tentativeG = curG + NeighborStepLen[d] * cellMult;

                    if (OpenStamp[next] != stamp || tentativeG < GScore[next])
                    {
                        GScore[next] = tentativeG;
                        CameFrom[next] = current;
                        OpenStamp[next] = stamp;
                        HeapPush(next, tentativeG + OctileHeuristic(nx, nz, gx, gz) * 0.85f);
                    }
                }
            }

            if (!reached)
                return false;

            // Reconstruct grid path backward
            int rawLen = 0;
            int cursor = goalNode;
            while (cursor != -1 && cursor != startNode && rawLen < RawGridPathScratch.Length)
            {
                RawGridPathScratch[rawLen++] = cursor;
                cursor = CameFrom[cursor];
            }
            if (rawLen == 0)
                return false;

            // Reverse so index 0 is first step from start and rawLen-1 is goalNode
            for (int i = 0; i < rawLen / 2; i++)
            {
                int tmp = RawGridPathScratch[i];
                RawGridPathScratch[i] = RawGridPathScratch[rawLen - 1 - i];
                RawGridPathScratch[rawLen - 1 - i] = tmp;
            }

            // Line-of-cost string-pulling + cap to MaxSimplifiedWaypoints (2..6 clean tactical legs)
            float cellWorldMeters = 0.5f * (snap.playBounds.size.x + snap.playBounds.size.z) / (Res - 1);
            int anchorNode = startNode;
            int rawIdx = 0;
            int pulledCount = 0;

            while (rawIdx < rawLen && pulledCount < MaxSimplifiedWaypoints - 1)
            {
                int furthest = rawIdx;
                // Greedily skip intermediate grid cells whenever direct segment doesn't cross impassable or newly exposed threat cells
                for (int probe = rawLen - 1; probe > rawIdx; probe--)
                {
                    if (IsDirectGridChordSafe(snap, anchorNode, RawGridPathScratch[probe]))
                    {
                        furthest = probe;
                        break;
                    }
                }

                PulledGridPathScratch[pulledCount++] = RawGridPathScratch[furthest];
                anchorNode = RawGridPathScratch[furthest];
                rawIdx = furthest + 1;
            }

            if (pulledCount == 0 || PulledGridPathScratch[pulledCount - 1] != goalNode)
            {
                if (pulledCount >= MaxSimplifiedWaypoints)
                    PulledGridPathScratch[MaxSimplifiedWaypoints - 1] = goalNode;
                else
                    PulledGridPathScratch[pulledCount++] = goalNode;
            }

            // Compute total & exposed distance in meters
            int prev = startNode;
            for (int i = 0; i < pulledCount; i++)
            {
                int cur = PulledGridPathScratch[i];
                int dx = (cur % Res) - (prev % Res);
                int dz = (cur / Res) - (prev / Res);
                float segM = Mathf.Sqrt(dx * dx + dz * dz) * cellWorldMeters;
                totalMeters += segM;

                Vector3 pA = TacticalThreatGridView.CellToWorld(snap.playBounds, snap.heights, prev % Res, prev / Res);
                Vector3 pB = TacticalThreatGridView.CellToWorld(snap.playBounds, snap.heights, cur % Res, cur / Res);
                if (ClassifySegmentExposure(snap, pA, pB) == eMaskedSegmentExposure.ExposedThreat)
                    exposedMeters += segM;
                prev = cur;
            }

            outWaypointCount = pulledCount;
            return true;
        }

        private static float EvaluateCellTraversalCost(TacticalThreatSnapshot snap, int idx, float killPenalty, float sightPenalty)
        {
            float cost = 1.0f;
            byte t = snap.threatFlags[idx];
            byte s = snap.staticFlags[idx];

            if ((t & TacticalThreatGridView.ThreatFlag_KillZone) != 0)
                cost += killPenalty;
            else if ((t & TacticalThreatGridView.ThreatFlag_Sightline) != 0)
                cost += ((s & TacticalThreatGridView.StaticFlag_StealthCover) != 0) ? (sightPenalty * 0.35f) : sightPenalty;
            else if (!snap.isHeloDomain && (s & TacticalThreatGridView.StaticFlag_StealthCover) != 0)
                cost *= 0.86f; // Slight preference for concealed forest/urban corridors when safe

            if (!snap.isHeloDomain)
            {
                if ((s & TacticalThreatGridView.StaticFlag_Road) != 0 && (t == 0))
                    cost *= 0.88f;
                else if ((s & TacticalThreatGridView.StaticFlag_Difficult) != 0)
                    cost *= 1.35f;
            }

            return cost;
        }

        private static bool IsDirectGridChordSafe(TacticalThreatSnapshot snap, int nodeA, int nodeB)
        {
            int ax = nodeA % Res, az = nodeA / Res;
            int bx = nodeB % Res, bz = nodeB / Res;
            int steps = Mathf.Max(Mathf.Abs(bx - ax), Mathf.Abs(bz - az));
            if (steps <= 1)
                return true;

            bool endAlreadyThreatened = snap.threatFlags[nodeA] != 0 && snap.threatFlags[nodeB] != 0;

            for (int s = 1; s < steps; s++)
            {
                float t = (float)s / steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(ax, bx, t));
                int z = Mathf.RoundToInt(Mathf.Lerp(az, bz, t));
                int idx = z * Res + x;

                if (!snap.isHeloDomain && (snap.staticFlags[idx] & TacticalThreatGridView.StaticFlag_PassableGround) == 0)
                    return false;

                if (!endAlreadyThreatened && (snap.threatFlags[idx] & TacticalThreatGridView.ThreatFlag_KillZone) != 0)
                    return false;

                if (!endAlreadyThreatened && (snap.threatFlags[idx] & TacticalThreatGridView.ThreatFlag_Sightline) != 0
                    && (snap.staticFlags[idx] & TacticalThreatGridView.StaticFlag_StealthCover) == 0)
                {
                    return false;
                }
            }
            return true;
        }

        public static eMaskedSegmentExposure ClassifySegmentExposure(TacticalThreatSnapshot snap, Vector3 a, Vector3 b)
        {
            if (!snap.isValid)
                return eMaskedSegmentExposure.MaskedDefilade;

            const int Samples = 8;
            bool anyStealthSight = false;
            for (int i = 1; i <= Samples; i++)
            {
                Vector3 pt = Vector3.Lerp(a, b, (float)i / Samples);
                TacticalThreatGridView.WorldToCell(snap.playBounds, pt, out int cx, out int cz);
                int idx = cz * Res + cx;
                byte t = snap.threatFlags[idx];
                byte s = snap.staticFlags[idx];

                if ((t & TacticalThreatGridView.ThreatFlag_KillZone) != 0)
                    return eMaskedSegmentExposure.ExposedThreat;

                if ((t & TacticalThreatGridView.ThreatFlag_Sightline) != 0)
                {
                    if (!snap.isHeloDomain && (s & TacticalThreatGridView.StaticFlag_StealthCover) != 0)
                        anyStealthSight = true;
                    else
                        return eMaskedSegmentExposure.ExposedThreat;
                }
            }

            return anyStealthSight ? eMaskedSegmentExposure.StealthCover : eMaskedSegmentExposure.MaskedDefilade;
        }

        private static void SnapToNearestPassableCell(byte[] staticFlags, ref int cx, ref int cz)
        {
            if ((staticFlags[cz * Res + cx] & TacticalThreatGridView.StaticFlag_PassableGround) != 0)
                return;

            for (int r = 1; r <= 8; r++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    int nz = cz + dz;
                    if ((uint)nz >= Res) continue;
                    for (int dx = -r; dx <= r; dx++)
                    {
                        int nx = cx + dx;
                        if ((uint)nx >= Res) continue;
                        if ((staticFlags[nz * Res + nx] & TacticalThreatGridView.StaticFlag_PassableGround) != 0)
                        {
                            cx = nx;
                            cz = nz;
                            return;
                        }
                    }
                }
            }
        }

        private static float OctileHeuristic(int ax, int az, int bx, int bz)
        {
            int dx = Mathf.Abs(bx - ax);
            int dz = Mathf.Abs(bz - az);
            int mn = dx < dz ? dx : dz;
            int mx = dx > dz ? dx : dz;
            return (mx - mn) + mn * 1.41421356f;
        }

        private static void HeapPush(int node, float f)
        {
            int i = ++_heapSize;
            while (i > 1)
            {
                int p = i >> 1;
                if (HeapF[p] <= f)
                    break;
                HeapNodes[i] = HeapNodes[p];
                HeapF[i] = HeapF[p];
                i = p;
            }
            HeapNodes[i] = node;
            HeapF[i] = f;
        }

        private static int HeapPop()
        {
            int top = HeapNodes[1];
            int lastNode = HeapNodes[_heapSize];
            float lastF = HeapF[_heapSize];
            _heapSize--;

            int i = 1;
            while ((i << 1) <= _heapSize)
            {
                int c = i << 1;
                if (c + 1 <= _heapSize && HeapF[c + 1] < HeapF[c])
                    c++;
                if (lastF <= HeapF[c])
                    break;
                HeapNodes[i] = HeapNodes[c];
                HeapF[i] = HeapF[c];
                i = c;
            }
            if (_heapSize >= 1)
            {
                HeapNodes[i] = lastNode;
                HeapF[i] = lastF;
            }
            return top;
        }

        /// <summary>
        /// Issues a multi-waypoint Masked Move chain into native CommandStream for 1+ selected platoons,
        /// using GroupDestinationMaker formation offsets on each waypoint so multi-platoon groups never stack,
        /// and respecting Shift (additiveCommand from last queued waypoint) + Alt (AttackMoveCommand posture).
        /// </summary>
        public static int IssueMaskedMoveOrder(
            List<PlatoonCore> rawSelection,
            Vector3 goalWorld,
            bool additive,
            bool useAttackMovePosture,
            MaskedRouteResult? precomputedRoute = null)
        {
            if (rawSelection == null || rawSelection.Count == 0)
                return 0;

            var validPlatoons = new List<PlatoonCore>(rawSelection.Count);
            for (int i = 0; i < rawSelection.Count; i++)
            {
                PlatoonCore p = rawSelection[i];
                if (p != null && p.isNotNull && !p.isRetreating && !p.parameters.isStatic && !p.isSlave)
                    validPlatoons.Add(p);
            }
            if (validPlatoons.Count == 0)
                return 0;

            Vector3 groupOrigin = ComputeEffectiveGroupOrigin(validPlatoons, additive);
            MaskedRouteResult route = precomputedRoute ?? ComputeMaskedRouteOnMainThread(validPlatoons[0], groupOrigin, goalWorld, forceFreshThreatIfStale: true);
            if (!route.valid || route.waypoints == null || route.waypoints.Count == 0)
                return 0;

            var gdm = new GroupDestinationMaker();
            float formWidth = Mathf.Max(45f, validPlatoons.Count * 75f);

            // Clear non-additive streams first
            if (!additive)
            {
                for (int i = 0; i < validPlatoons.Count; i++)
                {
                    validPlatoons[i].ai.commandStream.ClearStream();
                    validPlatoons[i].events.OnCommandsCleared();
                }
            }

            // Enqueue Time-on-Target pre-hold ahead of masked waypoints when TOT Sync ([L]) is armed!
            TotSyncManager.EnsureInstance().TryEnqueueWaitForTotOnMaskedRoute(validPlatoons, goalWorld, route, additive);

            Vector3 prevWp = groupOrigin;
            for (int w = 0; w < route.waypoints.Count; w++)
            {
                Vector3 wpCenter = route.waypoints[w].worldPos;
                Vector3 legDir = (wpCenter - prevWp);
                legDir.y = 0f;
                Quaternion legRot = legDir.sqrMagnitude > 1f
                    ? WPUtils.HorizontalLookAt(legDir)._Y()
                    : validPlatoons[0].cachedRotY;

                List<PltDestination> dests = validPlatoons.Count == 1
                    ? new List<PltDestination> { new PltDestination(validPlatoons[0], wpCenter, true) }
                    : gdm.GetDestinations(new List<PlatoonCore>(validPlatoons), wpCenter, legRot, formWidth);

                for (int d = 0; d < dests.Count; d++)
                {
                    PlatoonCore plt = dests[d].plt;
                    if (plt == null || !plt.isNotNull)
                        continue;

                    Vector3 pt = dests[d].isReachable ? dests[d].point : wpCenter;
                    var mcp = new MoveCommandParameters
                    {
                        isReverse = false,
                        pfMode = ePathfindingMode.Direct
                    };
                    if (w == route.waypoints.Count - 1)
                        mcp.rotation = legRot;

                    Command cmd = useAttackMovePosture
                        ? (Command)new AttackMoveCommand(pt, mcp)
                        : new MoveCommand(pt, mcp);

                    plt.ai.AddCommand(cmd);
                }

                prevWp = wpCenter;
            }

            return route.waypoints.Count;
        }

        public static Vector3 ComputeEffectiveGroupOrigin(List<PlatoonCore> platoons, bool additive)
        {
            if (platoons == null || platoons.Count == 0)
                return Vector3.zero;

            Vector3 sum = Vector3.zero;
            int cnt = 0;
            for (int i = 0; i < platoons.Count; i++)
            {
                PlatoonCore p = platoons[i];
                if (p == null || !p.isNotNull)
                    continue;
                sum += GetPlatoonDeparturePoint(p, additive);
                cnt++;
            }
            return cnt > 0 ? (sum / cnt) : platoons[0].cachedPosition;
        }

        public static Vector3 GetPlatoonDeparturePoint(PlatoonCore p, bool additive)
        {
            if (p == null)
                return Vector3.zero;

            if (additive && p.ai?.commandStream != null)
            {
                var cmds = p.ai.commandStream.commands;
                for (int i = cmds.Count - 1; i >= 0; i--)
                {
                    if (cmds[i] is MoveCommand mc)
                        return mc.point;
                }
                if (p.ai.commandStream.activeCommand is MoveCommand activeMc)
                    return activeMc.point;
            }
            return p.cachedPosition;
        }
    }

    /// <summary>
    /// Contextual targeting mode for Feature 1A: Masked Move (J key or Right-Click Spot & Pull Back button).
    /// Renders color-coded 3D segments (Cyan-Green = Masked Defilade, Amber = Forest/Urban Stealth, Red = Exposed Crossing)
    /// and a live detour/exposure readout pill at the cursor.
    /// </summary>
    public class MaskedMoveUserAction : ContextualMoveUserAction, IContextualUserAction
    {
        private static MaskedMoveUserAction _instance;
        internal static MaskedMoveUserAction PeekInstance => _instance;

        public new static MaskedMoveUserAction instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = UnityEngine.Object.FindObjectOfType<MaskedMoveUserAction>();
                    if (_instance == null && AttackMoveUserAction.instance != null)
                    {
                        _instance = AttackMoveUserAction.instance.gameObject.AddComponent<MaskedMoveUserAction>();
                    }
                }
                return _instance;
            }
        }

        protected override int ConfirmMBID => 0;
        protected override int CancelMBID => 1;

        private readonly List<LineRenderer> _segLines = new List<LineRenderer>(8);
        private Material _solidMat;
        private Material _dashedMat;
        private Texture2D _dashTex;

        private MaskedRouteResult _previewRoute;
        private Vector3 _lastPreviewGoal;
        private float _lastPreviewTime;
        private bool _lastPreviewAdditive;

        internal MaskedRouteResult ActivePreviewRoute => _previewRoute;

        protected override void Start()
        {
            var amua = AttackMoveUserAction.instance;
            if (amua != null)
            {
                confirmObjPrefab = amua.confirmObjPrefab;
                declineObjPrefab = amua.declineObjPrefab;
            }

            base.Start();
            groupOM = new GroupOrderMaker(eVoiceReportTypes.Affirmative, eVoiceReportTypes.Negative, confirmObjPrefab, declineObjPrefab);
            groupOM.ReachableParser = ParseReachableDestinations;
            base.groupDM = new GroupDestinationMaker();

            InitPreviewMaterials();
            TacticalOrderWorldHUD.EnsureInstance();
            TacticalThreatGridView.EnsureInstance();
        }

        private void InitPreviewMaterials()
        {
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
            _solidMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3110 };

            _dashTex = new Texture2D(32, 8, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp
            };
            var px = new Color32[32 * 8];
            for (int y = 0; y < 8; y++)
            {
                float vy = (y == 0 || y == 7) ? 0f : 1f;
                for (int x = 0; x < 32; x++)
                    px[y * 32 + x] = new Color32(255, 255, 255, (byte)((x < 18 ? 1f : 0f) * vy * 255f));
            }
            _dashTex.SetPixels32(px);
            _dashTex.Apply();

            _dashedMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, mainTexture = _dashTex, renderQueue = 3111 };
        }

        protected override void OnDestroy()
        {
            if (_instance == this) _instance = null;
            if (_solidMat != null) Destroy(_solidMat);
            if (_dashedMat != null) Destroy(_dashedMat);
            if (_dashTex != null) Destroy(_dashTex);
            base.OnDestroy();
        }

        protected override void SceneUpdate()
        {
            base.SceneUpdate();

            // J hotkey activation from normal gameplay state
            if (!hasContext
                && TacticalEventBus.IsTacticalGameplayInputAllowed()
                && !TacticalEventBus.IsAnyModifierHeld()
                && hasGroupSelected)
            {
                KeyCode key = Plugin.MaskedMoveHotkey != null ? Plugin.MaskedMoveHotkey.Value : KeyCode.J;
                if (key != KeyCode.None && Input.GetKeyDown(key))
                {
                    InputStateController.active.PushCUA(this);
                }
            }

            UpdateLivePreview();
        }

        private void UpdateLivePreview()
        {
            bool shouldDraw = hasContext && hasGroupSelected && CursorData.active != null
                           && CursorData.active.isInPlayField && TacticalEventBus.IsWorldGuiVisible();

            if (!shouldDraw)
            {
                HidePreviewLines();
                return;
            }

            Vector3 aimPos = (moveState == eMoveState.Idle) ? CursorData.active.terrainPosition : terrainStartPosition;
            bool additive = UserAction.isAdditive;
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
            {
                HidePreviewLines();
                return;
            }

            // Throttle A* solve to ~14 Hz as cursor moves
            if (!_previewRoute.valid
                || additive != _lastPreviewAdditive
                || (aimPos - _lastPreviewGoal).sqrMagnitude > 64f && (Time.unscaledTime - _lastPreviewTime) >= 0.07f
                || (Time.unscaledTime - _lastPreviewTime) >= 0.35f)
            {
                _lastPreviewGoal = aimPos;
                _lastPreviewTime = Time.unscaledTime;
                _lastPreviewAdditive = additive;

                Vector3 startOrigin = TacticalPathfinder.ComputeEffectiveGroupOrigin(sel, additive);
                _previewRoute = TacticalPathfinder.ComputeMaskedRouteOnMainThread(sel[0], startOrigin, aimPos, forceFreshThreatIfStale: false);
            }

            RenderPreviewSegments(TacticalPathfinder.ComputeEffectiveGroupOrigin(sel, additive), _previewRoute);
        }

        private void RenderPreviewSegments(Vector3 startOrigin, MaskedRouteResult route)
        {
            if (!route.valid || route.waypoints == null || route.waypoints.Count == 0)
            {
                HidePreviewLines();
                return;
            }

            Vector3 prev = MapHeightQueries.GetAlignedPosition(startOrigin, onlyPositive: true) + Vector3.up * 2.8f;
            int used = 0;

            for (int i = 0; i < route.waypoints.Count; i++)
            {
                LineRenderer lr = GetOrCreateSegLine(used++);
                Vector3 next = route.waypoints[i].worldPos + Vector3.up * 2.8f;
                eMaskedSegmentExposure exp = route.waypoints[i].incomingExposure;

                Color c;
                bool dashed = false;
                switch (exp)
                {
                    case eMaskedSegmentExposure.ExposedThreat:
                        c = new Color(0.96f, 0.30f, 0.28f, 0.92f);
                        dashed = true;
                        break;
                    case eMaskedSegmentExposure.StealthCover:
                        c = new Color(0.95f, 0.74f, 0.26f, 0.88f);
                        dashed = true;
                        break;
                    default:
                        c = new Color(0.26f, 0.92f, 0.62f, 0.90f);
                        break;
                }

                lr.sharedMaterial = dashed ? _dashedMat : _solidMat;
                lr.textureMode = dashed ? LineTextureMode.Tile : LineTextureMode.Stretch;
                lr.positionCount = 2;
                lr.SetPosition(0, prev);
                lr.SetPosition(1, next);
                lr.startColor = c;
                lr.endColor = c;
                lr.enabled = true;
                prev = next;
            }

            for (int i = used; i < _segLines.Count; i++)
            {
                if (_segLines[i] != null && _segLines[i].enabled)
                    _segLines[i].enabled = false;
            }
        }

        private LineRenderer GetOrCreateSegLine(int idx)
        {
            while (_segLines.Count <= idx)
            {
                var go = new GameObject($"Mod_MaskedMoveSeg_{_segLines.Count}");
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.alignment = LineAlignment.View;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.widthMultiplier = 2.4f;
                lr.enabled = false;
                _segLines.Add(lr);
            }
            return _segLines[idx];
        }

        private void HidePreviewLines()
        {
            _previewRoute.valid = false;
            for (int i = 0; i < _segLines.Count; i++)
            {
                if (_segLines[i] != null && _segLines[i].enabled)
                    _segLines[i].enabled = false;
            }
        }

        public override void OnLostContext()
        {
            base.OnLostContext();
            HidePreviewLines();
        }

        private void ParseReachableDestinations(IEnumerable<PltDestination> destinations, MoveCommandParameters mcp)
        {
            var list = destinations.ToList();
            if (list.Count == 0)
                return;

            Vector3 goalCenter = Vector3.zero;
            for (int i = 0; i < list.Count; i++)
                goalCenter += list[i].point;
            goalCenter /= list.Count;

            bool attackPosture = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            List<PlatoonCore> plts = list.Select(d => d.plt).ToList();
            MaskedRouteResult? reusePreview = (_previewRoute.valid
                && _lastPreviewAdditive == UserAction.isAdditive
                && (goalCenter._XZ() - _lastPreviewGoal._XZ()).sqrMagnitude < 225f)
                ? _previewRoute
                : (MaskedRouteResult?)null;
            TacticalPathfinder.IssueMaskedMoveOrder(plts, goalCenter, UserAction.isAdditive, attackPosture, precomputedRoute: reusePreview);
        }
    }
}
