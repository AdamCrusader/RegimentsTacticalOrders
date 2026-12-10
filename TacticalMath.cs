using System.Collections.Generic;
using UnityEngine;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Vision;

namespace RegimentsTacticalOrders
{
    public struct KeyholeCrestResult
    {
        public bool found;
        public Vector3 crestWorldPos;
        public Vector3 threatWorldPos;
        public string threatName;
        public float distToThreat;
        public float ourEffectiveRange;
        public float enemyThreatRange;
        public float rangeAdvantage; // > 0 means we outrange enemy at crest; <= 0 means inside enemy range
    }

    public static class TacticalMath
    {
        private static readonly float[] AngleOffsets = { 0f, 20f, -20f, 40f, -40f, 65f, -65f };
        private static readonly float[] DistScales = { 1.0f, 0.8f, 0.6f, 0.4f };
        private static readonly float[] TopographicAlongFracs = { 0.72f, 0.86f, 1.00f, 1.12f };
        private static readonly float[] TopographicLatOffsets = { 0f, -45f, 45f };

        public static bool HasAnySpottedEnemy(PlatoonCore platoon)
        {
            var reportList = platoon?.vision?.platoonSensor?.reportList;
            if (reportList == null)
                return false;

            for (int i = 0; i < reportList.Count; i++)
            {
                VisibilityReport report = reportList[i];
                if (report == null || report.visEnt == null)
                    continue;

                if (report.visibility != eVisibility.DirectLOS && report.visibility != eVisibility.AssistedLOS)
                    continue;

                if (report.visEnt.spottable is ITargetable target)
                {
                    if (target is PlatoonCore enemyPlt)
                    {
                        if (!enemyPlt.isNotNull || enemyPlt.isRetreating || enemyPlt.side == platoon.side)
                            continue;
                    }
                    return true;
                }
            }
            return false;
        }

        public static void FillSpottedEnemies(PlatoonCore platoon, List<ITargetable> buffer)
        {
            buffer.Clear();
            var reportList = platoon?.vision?.platoonSensor?.reportList;
            if (reportList == null)
                return;

            for (int i = 0; i < reportList.Count; i++)
            {
                VisibilityReport report = reportList[i];
                if (report == null || report.visEnt == null)
                    continue;

                if (report.visibility != eVisibility.DirectLOS && report.visibility != eVisibility.AssistedLOS)
                    continue;

                if (report.visEnt.spottable is ITargetable target)
                {
                    if (target is PlatoonCore enemyPlt)
                    {
                        if (!enemyPlt.isNotNull || enemyPlt.isRetreating || enemyPlt.side == platoon.side)
                            continue;
                    }
                    buffer.Add(target);
                }
            }
        }

        public static List<ITargetable> GetSpottedEnemies(PlatoonCore platoon)
        {
            var result = new List<ITargetable>(8);
            FillSpottedEnemies(platoon, result);
            return result;
        }

        public static float GetEnemyThreatRange(ITargetable enemy, PlatoonCore ourPlatoon)
        {
            if (enemy is PlatoonCore enemyPlt && enemyPlt.weaponQueries != null)
            {
                float maxDirectRange = 0f;
                var links = enemyPlt.weaponQueries.allProjLinks;
                if (links != null)
                {
                    for (int i = 0; i < links.Count; i++)
                    {
                        var pl = links[i];
                        if (pl == null || pl.projectile == null || pl.projectile.values == null)
                            continue;

                        if (pl.projectile.values.isIndirect)
                            continue;

                        if (pl.IsViableVsTarget(ourPlatoon, ignoreMode: true))
                        {
                            float r = pl.projectile.values.modMaxRange;
                            if (r > maxDirectRange)
                                maxDirectRange = r;
                        }
                    }
                }

                if (maxDirectRange > 0f)
                    return maxDirectRange;

                float viable = enemyPlt.weaponQueries.GetViableMaximumRange(ourPlatoon);
                if (viable > 0f)
                    return Mathf.Min(viable, Plugin.MaxPullBackMeters.Value);
            }

            return 0f;
        }

        public static float GetOurDirectWeaponRangeVs(PlatoonCore ourPlatoon, PlatoonCore enemyPlt)
        {
            if (ourPlatoon == null || ourPlatoon.weaponQueries == null)
                return 0f;

            float maxDirect = 0f;
            var links = ourPlatoon.weaponQueries.allProjLinks;
            if (links != null)
            {
                for (int i = 0; i < links.Count; i++)
                {
                    var pl = links[i];
                    if (pl == null || pl.projectile == null || pl.projectile.values == null || pl.projectile.values.isIndirect)
                        continue;

                    bool viable = (enemyPlt != null)
                        ? pl.IsViableVsTarget(enemyPlt, ignoreMode: true)
                        : (pl.projectile.warheads != null && (pl.projectile.warheads.viableAgainst(eTargetType.Land) || pl.projectile.warheads.viableAgainst(eTargetType.Infantry)));

                    if (viable && pl.projectile.values.modMaxRange > maxDirect)
                        maxDirect = pl.projectile.values.modMaxRange;
                }
            }

            if (maxDirect <= 0f && enemyPlt != null)
            {
                maxDirect = ourPlatoon.weaponQueries.GetViableMaximumRange(enemyPlt);
            }
            return maxDirect;
        }

        /// <summary>
        /// Samples along the player's movement ray (startPos -> aimPos) to find the exact hull-down
        /// First-LOS / Firing Crest against the primary spotted enemy near/along the aim direction.
        /// Runs 28 fast value-type DDA raycasts (<0.04ms).
        /// </summary>
        public static KeyholeCrestResult FindKeyholeCrestAlongOrderRay(
            List<PlatoonCore> selectedPlatoons,
            Vector3 startPos,
            Vector3 aimPos,
            PlatoonCore hoveredSpottedEnemy,
            bool isShootAndScoot)
        {
            KeyholeCrestResult res = default;
            if (selectedPlatoons == null || selectedPlatoons.Count == 0)
                return res;
            if (LOSMap.active == null || !LOSMap.active.mapData.map.IsCreated || VisibilityManager.active == null)
                return res;

            PlatoonCore leadPlt = null;
            for (int i = 0; i < selectedPlatoons.Count; i++)
            {
                if (selectedPlatoons[i] != null && selectedPlatoons[i].isNotNull)
                {
                    leadPlt = selectedPlatoons[i];
                    break;
                }
            }
            if (leadPlt == null)
                return res;

            var player = GameQueries.activePlayer;
            if (player == null)
                return res;

            Vector3 rayDelta = new Vector3(aimPos.x - startPos.x, 0f, aimPos.z - startPos.z);
            float rayLen = rayDelta.magnitude;
            if (rayLen < 25f)
                return res;
            Vector3 rayDir = rayDelta / rayLen;

            // 1. Pick target spotted enemy: explicit hovered enemy first, otherwise closest spotted enemy in front of startPos near aimPos
            PlatoonCore targetEnemy = (hoveredSpottedEnemy != null && hoveredSpottedEnemy.isNotNull && hoveredSpottedEnemy.IsSpotted())
                ? hoveredSpottedEnemy
                : null;

            if (targetEnemy == null)
            {
                var enemies = GameQueries.GetEnemyPlatoonsFor(player);
                if (enemies != null)
                {
                    float bestScore = float.MaxValue;
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        PlatoonCore e = enemies[i];
                        if (e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                            continue;

                        Vector3 ePos = e.GetPosition();
                        Vector3 toE = new Vector3(ePos.x - startPos.x, 0f, ePos.z - startPos.z);
                        float distFromStart = toE.magnitude;
                        if (distFromStart < 20f || distFromStart > 3200f)
                            continue;

                        float forwardDot = Vector3.Dot(toE / distFromStart, rayDir);
                        if (forwardDot < 0.35f) // Must lie generally ahead of our movement vector
                            continue;

                        float distFromCursor = Vector2.Distance(new Vector2(ePos.x, ePos.z), new Vector2(aimPos.x, aimPos.z));
                        float score = distFromCursor * 0.75f + distFromStart * 0.25f - forwardDot * 200f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            targetEnemy = e;
                        }
                    }
                }
            }

            if (targetEnemy == null)
                return res;

            float ourWpnRange = GetOurDirectWeaponRangeVs(leadPlt, targetEnemy);
            float ourVisRange = (leadPlt.vision != null && leadPlt.vision.platoonSensor != null)
                ? Mathf.Clamp(leadPlt.vision.platoonSensor.GetMaxVisionRange(), 100f, VisionConsts.MaxVisionLimit)
                : 700f;

            float requiredRange = isShootAndScoot
                ? (ourWpnRange > 10f ? ourWpnRange : ourVisRange)
                : ourVisRange;

            if (requiredRange <= 20f)
                return res;

            float enemyThreatRange = GetEnemyThreatRange(targetEnemy, leadPlt);
            float ourEyeH = leadPlt.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f;
            float enemyEyeH = targetEnemy.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f;
            Vector3 enemyGround = targetEnemy.GetPosition().PositiveY();
            Vector3 enemyEye = enemyGround + Vector3.up * enemyEyeH;

            Bounds playBounds = MapInfo.GetPlayBounds();
            LOSMapData mapData = LOSMap.active.mapData;
            var obscurData = VisibilityManager.active.obscurData;
            int smokeCount = obscurData.IsCreated ? VisibilityManager.active.obscurCount : 0;
            float maxCastRange = isShootAndScoot ? Mathf.Max(ourVisRange, VisionConsts.BestSensorVision) : ourVisRange;

            const int Steps = 28;
            for (int s = 1; s <= Steps; s++)
            {
                float t = (float)s / Steps;
                Vector3 sampleXZ = new Vector3(startPos.x + rayDelta.x * t, 0f, startPos.z + rayDelta.z * t);
                if (!LOSCastUtils.IsInBounds(sampleXZ, playBounds))
                    continue;

                float groundY = MapHeightQueries.GetCoarseHeightAt(sampleXZ, onlyPositive: true);
                Vector3 candidateGround = new Vector3(sampleXZ.x, groundY, sampleXZ.z);
                Vector3 candidateEye = candidateGround + Vector3.up * ourEyeH;

                float dist3D = Vector3.Distance(candidateEye, enemyEye);
                if (dist3D > requiredRange)
                    continue;

                LOSCastNativeData cast = default;
                cast = LOSMapCasterJobs.Cast(
                    cast,
                    candidateEye,
                    enemyEye,
                    2f,
                    maxCastRange + 30f,
                    mapData,
                    playBounds,
                    obscurData,
                    smokeCount,
                    stopAtHeightBlock: true,
                    ignoreHeightDiff: false);

                if (cast.hasHardBlock)
                    continue;

                float effVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, isShootAndScoot ? VisionConsts.BestSensorVision : ourVisRange);
                if (dist3D <= VisionConsts.GuaranteedVision || dist3D <= effVis - 45f)
                {
                    // Refine 1 binary-search step backward between (s-1) and (s) for meter-accurate hill crest!
                    Vector3 prevXZ = new Vector3(startPos.x + rayDelta.x * ((s - 1f) / Steps), 0f, startPos.z + rayDelta.z * ((s - 1f) / Steps));
                    for (int b = 0; b < 3; b++)
                    {
                        Vector3 midXZ = 0.5f * (prevXZ + sampleXZ);
                        float midY = MapHeightQueries.GetCoarseHeightAt(midXZ, onlyPositive: true);
                        Vector3 midEye = new Vector3(midXZ.x, midY + ourEyeH, midXZ.z);
                        float midDist = Vector3.Distance(midEye, enemyEye);
                        bool midOk = false;
                        if (midDist <= requiredRange)
                        {
                            LOSCastNativeData mCast = default;
                            mCast = LOSMapCasterJobs.Cast(mCast, midEye, enemyEye, 2f, maxCastRange + 30f, mapData, playBounds, obscurData, smokeCount, true, false);
                            if (!mCast.hasHardBlock)
                            {
                                float mVis = LOSCastUtils.GetModifiedVisRange(mCast.visReduction, mCast.hasHedge, isShootAndScoot ? VisionConsts.BestSensorVision : ourVisRange);
                                if (midDist <= VisionConsts.GuaranteedVision || midDist <= mVis - 45f)
                                    midOk = true;
                            }
                        }
                        if (midOk)
                        {
                            sampleXZ = midXZ;
                            candidateGround = new Vector3(midXZ.x, midY, midXZ.z);
                            dist3D = midDist;
                        }
                        else
                        {
                            prevXZ = midXZ;
                        }
                    }

                    res.found = true;
                    res.crestWorldPos = candidateGround;
                    res.threatWorldPos = enemyGround;
                    res.threatName = (targetEnemy.parameters != null && !string.IsNullOrEmpty(targetEnemy.parameters.displayName))
                        ? targetEnemy.parameters.displayName
                        : targetEnemy.callsign;
                    res.distToThreat = dist3D;
                    res.ourEffectiveRange = requiredRange;
                    res.enemyThreatRange = enemyThreatRange;
                    res.rangeAdvantage = dist3D - enemyThreatRange;
                    return res;
                }
            }

            return res;
        }

        /// <summary>
        /// Topographic fallback crest & treeline solver for Bounding Overwatch (1C) when advancing into
        /// unspotted fog-of-war (no spotted enemy ahead yet). Scores candidate halt points near nominalBoundEnd
        /// by local elevation prominence, forward LOS sightline reach (>= 800m along advanceDir), and forest/urban cover edges.
        /// </summary>
        public static Vector3 FindTopographicOverwatchPoint(
            PlatoonCore samplePlatoon,
            Vector3 legStart,
            Vector3 nominalBoundEnd,
            Vector3 advanceDirXZ)
        {
            Vector3 fallback = MapHeightQueries.GetCoarseAlignedPosition(nominalBoundEnd, onlyPositive: true);
            if (LOSMap.active == null || !LOSMap.active.mapData.map.IsCreated)
                return fallback;

            if (advanceDirXZ.sqrMagnitude < 0.001f)
            {
                advanceDirXZ = (nominalBoundEnd - legStart);
                advanceDirXZ.y = 0f;
                if (advanceDirXZ.sqrMagnitude < 0.001f)
                    return fallback;
            }
            advanceDirXZ.Normalize();
            Vector3 rightXZ = new Vector3(advanceDirXZ.z, 0f, -advanceDirXZ.x);

            Bounds playBounds = MapInfo.GetPlayBounds();
            LOSMapData mapData = LOSMap.active.mapData;
            MobilityMap mobMap = MobilityMap.active;
            var obscur = VisibilityManager.active != null ? VisibilityManager.active.obscurData : default;
            int smokeCnt = (VisibilityManager.active != null && obscur.IsCreated) ? VisibilityManager.active.obscurCount : 0;

            float legLen = Vector3.Distance(legStart._XZ(), nominalBoundEnd._XZ());
            if (legLen < 80f)
                return fallback;

            Vector3 bestPos = fallback;
            float bestScore = float.NegativeInfinity;
            Vector3 secondPos = fallback;
            float secondScore = float.NegativeInfinity;

            for (int ai = 0; ai < TopographicAlongFracs.Length; ai++)
            {
                Vector3 baseAlong = legStart + advanceDirXZ * (legLen * TopographicAlongFracs[ai]);
                for (int li = 0; li < TopographicLatOffsets.Length; li++)
                {
                    Vector3 candXZ = new Vector3(
                        baseAlong.x + rightXZ.x * TopographicLatOffsets[li],
                        0f,
                        baseAlong.z + rightXZ.z * TopographicLatOffsets[li]);

                    if (!LOSCastUtils.IsInBounds(candXZ, playBounds))
                        continue;

                    // O(1) MapHeightArray height queries (0 PhysX raycasts!)
                    float hHere = MapHeightQueries.GetCoarseHeightAt(candXZ, onlyPositive: true);
                    Vector3 candWorld = new Vector3(candXZ.x, hHere, candXZ.z);

                    Vector3 probeNearXZ = candXZ + advanceDirXZ * 260f;
                    Vector3 probeFarXZ = candXZ + advanceDirXZ * 620f;
                    float hAhead = LOSCastUtils.IsInBounds(probeNearXZ, playBounds)
                        ? MapHeightQueries.GetCoarseHeightAt(probeNearXZ, onlyPositive: true)
                        : hHere;
                    float prominence = hHere - hAhead;

                    float forwardReach = 250f;
                    if (LOSCastUtils.IsInBounds(probeFarXZ, playBounds))
                    {
                        mapData.SampleCell(candXZ, 2f, out int cLev, out _);
                        Vector3 eyeFrom = new Vector3(candXZ.x, Mathf.Max(hHere, Mathf.Max(0, cLev) * 5f) + 6f, candXZ.z);

                        Vector3 target900XZ = candXZ + advanceDirXZ * 900f;
                        if (!LOSCastUtils.IsInBounds(target900XZ, playBounds))
                            target900XZ = probeFarXZ;
                        float hTgt = MapHeightQueries.GetCoarseHeightAt(target900XZ, onlyPositive: true);
                        mapData.SampleCell(target900XZ, 2f, out int tLev, out _);
                        Vector3 eyeTo = new Vector3(target900XZ.x, Mathf.Max(hTgt, Mathf.Max(0, tLev) * 5f) + 6f, target900XZ.z);

                        LOSCastNativeData cast = default;
                        cast = LOSMapCasterJobs.Cast(cast, eyeFrom, eyeTo, 2f, 950f, mapData, playBounds, obscur, smokeCnt, stopAtHeightBlock: true, ignoreHeightDiff: false);
                        forwardReach = Vector3.Distance(candXZ, new Vector3(cast.stopPos.x, 0f, cast.stopPos.z));
                    }

                    float coverBonus = 0f;
                    if (mobMap != null)
                    {
                        mobMap.GetData(candXZ, out _, out eCover cov);
                        if ((cov == eCover.Forest || cov == eCover.Urban) && forwardReach >= 420f)
                            coverBonus = 38f;
                    }

                    float distPenalty = Mathf.Abs(TopographicAlongFracs[ai] - 1.0f) * 35f + Mathf.Abs(TopographicLatOffsets[li]) * 0.15f;
                    float score = prominence * 3.2f + forwardReach * 0.11f + coverBonus - distPenalty;

                    if (score > bestScore)
                    {
                        secondScore = bestScore;
                        secondPos = bestPos;
                        bestScore = score;
                        bestPos = candWorld;
                    }
                    else if (score > secondScore)
                    {
                        secondScore = score;
                        secondPos = candWorld;
                    }
                }
            }

            // Only run UNavPathfinder.IsReachable on the top candidate (fallback to 2nd best if blocked -> cuts 12 A* pathfinds down to 1!)
            if (samplePlatoon != null && !samplePlatoon.parameters.isHelicopter && samplePlatoon.path != null)
            {
                if (samplePlatoon.path.IsReachable(bestPos))
                    return bestPos;
                if (secondScore > float.NegativeInfinity && samplePlatoon.path.IsReachable(secondPos))
                    return secondPos;
                return fallback;
            }

            return bestPos;
        }

        public static bool TryComputeSafeReversePoint(
            PlatoonCore platoon,
            List<ITargetable> enemies,
            bool forceMinPullBack,
            out Vector3 retreatPoint,
            out Quaternion facingRotation,
            out Vector3 threatPos)
        {
            retreatPoint = platoon.cachedPosition;
            facingRotation = platoon.cachedRotY;
            threatPos = platoon.cachedPosition;

            if (platoon == null || enemies == null || enemies.Count == 0)
                return false;

            float safetyBuffer = Mathf.Max(20f, Plugin.SafetyBufferMeters.Value);
            float minFallback = Mathf.Max(50f, Plugin.MinPullBackMeters.Value);
            float maxFallback = Mathf.Max(minFallback, Plugin.MaxPullBackMeters.Value);

            Vector3 myPos = platoon.cachedPosition;
            ITargetable primaryThreat = null;
            float highestNeed = float.NegativeInfinity;
            float primaryEnemyRange = 0f;
            float primaryDist = 0f;

            for (int i = 0; i < enemies.Count; i++)
            {
                ITargetable enemy = enemies[i];
                if (enemy == null) continue;

                Vector3 ePos = enemy.GetPosition();
                float dx = myPos.x - ePos.x;
                float dz = myPos.z - ePos.z;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                float eRange = GetEnemyThreatRange(enemy, platoon);

                float deficit = (eRange + safetyBuffer) - dist;
                if (deficit > highestNeed)
                {
                    highestNeed = deficit;
                    primaryThreat = enemy;
                    primaryEnemyRange = eRange;
                    primaryDist = dist;
                }
            }

            if (primaryThreat == null)
                return false;

            threatPos = primaryThreat.GetPosition();
            Vector3 away = new Vector3(myPos.x - threatPos.x, 0f, myPos.z - threatPos.z);
            if (away.sqrMagnitude < 0.01f)
            {
                away = -platoon.cachedForwardXZ;
                if (away.sqrMagnitude < 0.01f)
                    away = Vector3.back;
            }
            away.Normalize();

            float pullDistance;
            if (highestNeed > 10f)
            {
                pullDistance = highestNeed;
                if (forceMinPullBack)
                    pullDistance = Mathf.Max(pullDistance, minFallback);
            }
            else if (forceMinPullBack)
            {
                pullDistance = minFallback;
            }
            else
            {
                if (primaryEnemyRange <= 0f && primaryDist < 400f)
                {
                    pullDistance = minFallback;
                }
                else
                {
                    facingRotation = WPUtils.HorizontalLookAt(threatPos - myPos)._Y();
                    return false;
                }
            }

            pullDistance = Mathf.Clamp(pullDistance, 50f, maxFallback);

            for (int si = 0; si < DistScales.Length; si++)
            {
                float d = pullDistance * DistScales[si];
                for (int ai = 0; ai < AngleOffsets.Length; ai++)
                {
                    float angle = AngleOffsets[ai];
                    Vector3 dir = Quaternion.Euler(0f, angle, 0f) * away;
                    Vector3 candidate = myPos + dir * d;
                    candidate.y = myPos.y;

                    if (platoon.path != null && platoon.path.TryGetPathTo(candidate, out _, ePathfindingMode.Direct))
                    {
                        retreatPoint = candidate;
                        facingRotation = WPUtils.HorizontalLookAt(threatPos - retreatPoint)._Y();
                        Plugin.DebugLog($"[{platoon.callsign}] Computed safe reverse: enemyRange={primaryEnemyRange:F0}m, dist={primaryDist:F0}m, pull={d:F0}m (angle={angle:F0})");
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
