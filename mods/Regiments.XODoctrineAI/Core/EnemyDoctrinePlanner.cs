using System;
using RegimentsTacticalOrders;

namespace Regiments.XODoctrineAI
{
    /// <summary>
    /// Cold War enemy <c>SkitterAI</c> combined-arms doctrine profile selectable via <c>Shift+F6</c>.
    /// </summary>
    internal enum eDoctrineProfile
    {
        Vanilla = 0,
        SovietDeepBattle = 1,
        NatoActiveDefense = 2
    }

    /// <summary>
    /// Pure-C# doctrine tuning parameters consumed by <c>SkitterDoctrinePatches</c> for each <see cref="eDoctrineProfile"/>.
    /// </summary>
    internal readonly struct DoctrineProfileConfig
    {
        public eDoctrineProfile Profile { get; }
        public string DisplayName { get; }
        public int MinBreakthroughMass { get; }
        public float MaxAssembleWaitSeconds { get; }
        public bool EnableRollingBarrage { get; }
        public bool EnableHeliborneFlankRaids { get; }
        public float DefaultAaAvoidRadiusMeters { get; }

        public DoctrineProfileConfig(
            eDoctrineProfile profile,
            string displayName,
            int minBreakthroughMass,
            float maxAssembleWaitSeconds,
            bool enableRollingBarrage,
            bool enableHeliborneFlankRaids,
            float defaultAaAvoidRadiusMeters)
        {
            Profile = profile;
            DisplayName = displayName ?? profile.ToString();
            MinBreakthroughMass = minBreakthroughMass;
            MaxAssembleWaitSeconds = maxAssembleWaitSeconds;
            EnableRollingBarrage = enableRollingBarrage;
            EnableHeliborneFlankRaids = enableHeliborneFlankRaids;
            DefaultAaAvoidRadiusMeters = defaultAaAvoidRadiusMeters;
        }
    }

    /// <summary>
    /// Friendly-safe rolling HE + smoke curtain fire-mission plan computed ahead of an advancing enemy swarm.
    /// Guarantees <c>&gt;= blastRadiusMeters + 140m</c> forward and Euclidean clearance from every projected
    /// friendly (enemy-side) swarm platoon at salvo impact time (Review Focus #4).
    /// </summary>
    internal readonly struct RollingBarragePlan
    {
        public bool ShouldFire { get; }
        public Float2 AimPoint { get; }
        public Float2 SmokeCurtainAimPoint { get; }
        public Float2 AttackDirection { get; }
        public float RequiredSafetyRadiusMeters { get; }
        public float MinForwardLeadAheadOfProjectedFriendliesMeters { get; }
        public float MinClearanceFromProjectedFriendliesMeters { get; }
        public bool WasClampedForwardForSafety { get; }

        public RollingBarragePlan(
            bool shouldFire,
            Float2 aimPoint,
            Float2 smokeCurtainAimPoint,
            Float2 attackDirection,
            float requiredSafetyRadiusMeters,
            float minForwardLeadAheadOfProjectedFriendliesMeters,
            float minClearanceFromProjectedFriendliesMeters,
            bool wasClampedForwardForSafety)
        {
            ShouldFire = shouldFire;
            AimPoint = aimPoint;
            SmokeCurtainAimPoint = smokeCurtainAimPoint;
            AttackDirection = attackDirection;
            RequiredSafetyRadiusMeters = requiredSafetyRadiusMeters;
            MinForwardLeadAheadOfProjectedFriendliesMeters = minForwardLeadAheadOfProjectedFriendliesMeters;
            MinClearanceFromProjectedFriendliesMeters = minClearanceFromProjectedFriendliesMeters;
            WasClampedForwardForSafety = wasClampedForwardForSafety;
        }
    }

    /// <summary>
    /// FoW-fair heliborne flank raid corridor skirting strictly enemy-spotted player AA bubbles.
    /// </summary>
    internal readonly struct HeliborneRaidPlan
    {
        public bool IsValid { get; }
        public bool IsClearOfKnownAa { get; }
        public int SelectedZoneIndex { get; }
        public Float2 TargetZone { get; }
        public Float2[] Waypoints { get; }
        public int FlankSign { get; }
        public float MinKnownAaClearanceMeters { get; }
        public float TotalRouteLengthMeters { get; }

        public HeliborneRaidPlan(
            bool isValid,
            bool isClearOfKnownAa,
            int selectedZoneIndex,
            Float2 targetZone,
            Float2[] waypoints,
            int flankSign,
            float minKnownAaClearanceMeters,
            float totalRouteLengthMeters)
        {
            IsValid = isValid;
            IsClearOfKnownAa = isClearOfKnownAa;
            SelectedZoneIndex = selectedZoneIndex;
            TargetZone = targetZone;
            Waypoints = waypoints ?? Array.Empty<Float2>();
            FlankSign = flankSign;
            MinKnownAaClearanceMeters = minKnownAaClearanceMeters;
            TotalRouteLengthMeters = totalRouteLengthMeters;
        }

        public static HeliborneRaidPlan Invalid(Float2 origin)
        {
            return new HeliborneRaidPlan(
                isValid: false,
                isClearOfKnownAa: false,
                selectedZoneIndex: -1,
                targetZone: origin,
                waypoints: Array.Empty<Float2>(),
                flankSign: 0,
                minKnownAaClearanceMeters: 0f,
                totalRouteLengthMeters: 0f);
        }
    }

    /// <summary>
    /// Phase 2C Task 2 Pure-C# Cold War Enemy <c>SkitterAI</c> Doctrine Planner:
    /// - Anti-trickle 2-echelon mass staging (<see cref="ShouldHoldPiecemealSwarmForSecondEchelon"/>).
    /// - Friendly-safe rolling HE/smoke barrage aim solver (<see cref="ComputeRollingBarrageAim"/>) keeping every
    ///   advancing enemy <c>RoachAI</c> unit <c>&gt;= blastRadiusMeters + 140m</c> behind salvo impact at arrival time.
    /// - FoW-fair heliborne flank raid corridor selector (<see cref="SelectHeliborneRaidCorridor"/>) skirting
    ///   strictly enemy-spotted player AA bubbles.
    /// </summary>
    internal static class EnemyDoctrinePlanner
    {
        public const float FriendlyFireSafetyMarginMeters = 140f;
        public const float DefaultMaxAssembleWaitSeconds = 35f;
        public const float RollingCurtainMaxExtraLeadMeters = 320f;
        public const float SmokeCurtainLeadOffsetMeters = 60f;
        public const float HeliborneFlankSkirtBufferMeters = 120f;
        public const float MinHeliborneFlankOffsetMeters = 450f;

        private const float FloatSafetyNudgeMeters = 0.05f;

        public static DoctrineProfileConfig GetProfileConfig(eDoctrineProfile profile)
        {
            switch (profile)
            {
                case eDoctrineProfile.SovietDeepBattle:
                    return new DoctrineProfileConfig(
                        profile: eDoctrineProfile.SovietDeepBattle,
                        displayName: "Soviet Deep Battle",
                        minBreakthroughMass: 3,
                        maxAssembleWaitSeconds: DefaultMaxAssembleWaitSeconds,
                        enableRollingBarrage: true,
                        enableHeliborneFlankRaids: true,
                        defaultAaAvoidRadiusMeters: 1650f);

                case eDoctrineProfile.NatoActiveDefense:
                    return new DoctrineProfileConfig(
                        profile: eDoctrineProfile.NatoActiveDefense,
                        displayName: "NATO Active Defense",
                        minBreakthroughMass: 2,
                        maxAssembleWaitSeconds: 25f,
                        enableRollingBarrage: true,
                        enableHeliborneFlankRaids: true,
                        defaultAaAvoidRadiusMeters: 1850f);

                default:
                    return new DoctrineProfileConfig(
                        profile: eDoctrineProfile.Vanilla,
                        displayName: "Vanilla SkitterAI",
                        minBreakthroughMass: 1,
                        maxAssembleWaitSeconds: 0f,
                        enableRollingBarrage: false,
                        enableHeliborneFlankRaids: false,
                        defaultAaAvoidRadiusMeters: 0f);
            }
        }

        public static eDoctrineProfile CycleProfile(eDoctrineProfile current)
        {
            switch (current)
            {
                case eDoctrineProfile.Vanilla:
                    return eDoctrineProfile.SovietDeepBattle;
                case eDoctrineProfile.SovietDeepBattle:
                    return eDoctrineProfile.NatoActiveDefense;
                default:
                    return eDoctrineProfile.Vanilla;
            }
        }

        /// <summary>
        /// Prevents piecemeal 1-by-1 platoon trickling by holding early arrivals at the assembly line until
        /// <paramref name="readyCombatPlatoons"/> reaches <paramref name="minBreakthroughMass"/> or
        /// <paramref name="waitElapsedSec"/> reaches <paramref name="maxAssembleWaitSec"/> (default 35s).
        /// </summary>
        public static bool ShouldHoldPiecemealSwarmForSecondEchelon(
            int readyCombatPlatoons,
            int minBreakthroughMass,
            float waitElapsedSec,
            float maxAssembleWaitSec = DefaultMaxAssembleWaitSeconds)
        {
            if (readyCombatPlatoons <= 0 || minBreakthroughMass <= 1)
                return false;

            if (readyCombatPlatoons >= minBreakthroughMass)
                return false;

            if (float.IsNaN(waitElapsedSec) || float.IsNaN(maxAssembleWaitSec) || maxAssembleWaitSec <= 0f)
                return false;

            if (waitElapsedSec >= maxAssembleWaitSec)
                return false;

            return true;
        }

        /// <summary>
        /// Computes a friendly-safe rolling HE and smoke curtain aim point along the swarm's attack axis toward
        /// <paramref name="objectivePos"/>, enforcing <c>&gt;= blastRadiusMeters + 140f</c> safety margin ahead of
        /// every friendly (enemy-side) swarm platoon projected forward by <c>swarmVelocity * salvoArrivalSec</c>
        /// (Review Focus #4).
        /// </summary>
        public static RollingBarragePlan ComputeRollingBarrageAim(
            Float2 swarmCentroid,
            Float2 swarmVelocity,
            Float2 objectivePos,
            Float2[] friendlySwarmPositions,
            float blastRadiusMeters,
            float salvoArrivalSec)
        {
            float safeBlast = SanitizeNonNegative(blastRadiusMeters);
            float safeArrival = SanitizeNonNegative(salvoArrivalSec);
            float requiredSafetyRadius = safeBlast + FriendlyFireSafetyMarginMeters;

            Float2 cleanVelocity = IsFinite(swarmVelocity) ? swarmVelocity : Float2.Zero;
            Float2 displacement = cleanVelocity * safeArrival;

            Float2 toObjective = objectivePos - swarmCentroid;
            Float2 attackDir;
            if (toObjective.LengthSq > 1e-6f)
            {
                attackDir = toObjective.Normalized();
            }
            else if (cleanVelocity.LengthSq > 1e-6f)
            {
                attackDir = cleanVelocity.Normalized();
            }
            else
            {
                attackDir = new Float2(0f, 1f);
            }

            bool hasSwarmArray = friendlySwarmPositions != null && friendlySwarmPositions.Length > 0;
            int unitCount = hasSwarmArray ? friendlySwarmPositions.Length : 1;
            bool protectUnmovedAgainstReverse = Float2.Dot(displacement, attackDir) < 0f;

            float maxProjectedAxial = float.NegativeInfinity;
            for (int i = 0; i < unitCount; i++)
            {
                Float2 basePos = hasSwarmArray ? friendlySwarmPositions[i] : swarmCentroid;
                Float2 projectedPos = basePos + displacement;
                float projAxial = Float2.Dot(projectedPos - swarmCentroid, attackDir);
                if (projAxial > maxProjectedAxial)
                    maxProjectedAxial = projAxial;

                if (protectUnmovedAgainstReverse)
                {
                    float currentAxial = Float2.Dot(basePos - swarmCentroid, attackDir);
                    if (currentAxial > maxProjectedAxial)
                        maxProjectedAxial = currentAxial;
                }
            }

            float objectiveAxial = Float2.Dot(toObjective, attackDir);
            float minSafeAxial = maxProjectedAxial + requiredSafetyRadius;
            bool wasClampedForward = objectiveAxial < minSafeAxial;

            float rollingCapAxial = minSafeAxial + RollingCurtainMaxExtraLeadMeters;
            float desiredAxial = Math.Min(objectiveAxial, rollingCapAxial);
            float aimAxial = Math.Max(minSafeAxial, desiredAxial);

            Float2 aimPoint = EnforceStrictSafetyAlongAxis(
                swarmCentroid,
                attackDir,
                aimAxial,
                friendlySwarmPositions,
                displacement,
                requiredSafetyRadius,
                out float verifiedAimAxial);

            float smokeTargetAxial = Math.Max(minSafeAxial, Math.Min(verifiedAimAxial, minSafeAxial + SmokeCurtainLeadOffsetMeters));
            Float2 smokeAimPoint = EnforceStrictSafetyAlongAxis(
                swarmCentroid,
                attackDir,
                smokeTargetAxial,
                friendlySwarmPositions,
                displacement,
                requiredSafetyRadius,
                out _);

            float minForwardLead = float.PositiveInfinity;
            float minEuclideanClearance = float.PositiveInfinity;
            for (int i = 0; i < unitCount; i++)
            {
                Float2 basePos = hasSwarmArray ? friendlySwarmPositions[i] : swarmCentroid;
                Float2 projectedPos = basePos + displacement;

                float lead = Float2.Dot(aimPoint - projectedPos, attackDir);
                if (lead < minForwardLead)
                    minForwardLead = lead;

                float dist = Float2.Distance(aimPoint, projectedPos);
                if (dist < minEuclideanClearance)
                    minEuclideanClearance = dist;
            }

            bool shouldFire = maxProjectedAxial <= objectiveAxial + requiredSafetyRadius;

            return new RollingBarragePlan(
                shouldFire: shouldFire,
                aimPoint: aimPoint,
                smokeCurtainAimPoint: smokeAimPoint,
                attackDirection: attackDir,
                requiredSafetyRadiusMeters: requiredSafetyRadius,
                minForwardLeadAheadOfProjectedFriendliesMeters: minForwardLead,
                minClearanceFromProjectedFriendliesMeters: minEuclideanClearance,
                wasClampedForwardForSafety: wasClampedForward);
        }

        /// <summary>
        /// Selects a FoW-fair heliborne raid target and flight corridor from <paramref name="spawnOrigin"/> to one of
        /// <paramref name="candidateRearZones"/>, skirting outside <paramref name="aaAvoidRadiusMeters"/> of strictly
        /// enemy-spotted player AA positions (<paramref name="knownPlayerAaPositions"/>).
        /// </summary>
        public static HeliborneRaidPlan SelectHeliborneRaidCorridor(
            Float2 spawnOrigin,
            Float2[] candidateRearZones,
            Float2[] knownPlayerAaPositions,
            float aaAvoidRadiusMeters)
        {
            if (candidateRearZones == null || candidateRearZones.Length == 0)
                return HeliborneRaidPlan.Invalid(spawnOrigin);

            float avoidRadius = SanitizeNonNegative(aaAvoidRadiusMeters);
            bool hasKnownAa = knownPlayerAaPositions != null && knownPlayerAaPositions.Length > 0 && avoidRadius > 0f;

            bool hasBest = false;
            bool bestRouteClear = false;
            bool bestLzClear = false;
            float bestMinClearance = -1f;
            float bestLength = float.PositiveInfinity;
            int bestZoneIndex = -1;
            int bestFlankSign = 0;
            Float2[] bestWaypoints = null;

            for (int zIdx = 0; zIdx < candidateRearZones.Length; zIdx++)
            {
                Float2 targetZone = candidateRearZones[zIdx];
                bool lzClear = !hasKnownAa || ComputePointMinDistanceToSet(targetZone, knownPlayerAaPositions) >= avoidRadius;

                // 1. Direct corridor candidate (selected automatically when zero known AA blocks the axis).
                Float2[] directRoute = { spawnOrigin, targetZone };
                EvaluateCorridorCandidate(
                    directRoute,
                    zIdx,
                    flankSign: 0,
                    lzClear,
                    hasKnownAa,
                    knownPlayerAaPositions,
                    avoidRadius,
                    ref hasBest,
                    ref bestRouteClear,
                    ref bestLzClear,
                    ref bestMinClearance,
                    ref bestLength,
                    ref bestZoneIndex,
                    ref bestFlankSign,
                    ref bestWaypoints);

                if (!hasKnownAa)
                    continue;

                Float2 axis = targetZone - spawnOrigin;
                float axisDist = axis.Length;
                if (axisDist <= 1e-3f)
                    continue;

                Float2 forward = axis / axisDist;
                float safeSkirtRadius = avoidRadius + HeliborneFlankSkirtBufferMeters;

                // 2. Evaluate Left (+1) and Right (-1) flank corridors around known player AA bubbles.
                for (int sideIdx = 0; sideIdx < 2; sideIdx++)
                {
                    int flankSign = sideIdx == 0 ? 1 : -1;
                    Float2 sideNormal = flankSign > 0
                        ? new Float2(-forward.Z, forward.X)
                        : new Float2(forward.Z, -forward.X);

                    float requiredLateral = MinHeliborneFlankOffsetMeters;
                    for (int k = 0; k < knownPlayerAaPositions.Length; k++)
                    {
                        Float2 rel = knownPlayerAaPositions[k] - spawnOrigin;
                        float along = Float2.Dot(rel, forward);
                        if (along < -safeSkirtRadius || along > axisDist + safeSkirtRadius)
                            continue;

                        float lat = Float2.Dot(rel, sideNormal);
                        if (lat + safeSkirtRadius > requiredLateral)
                            requiredLateral = lat + safeSkirtRadius;
                    }

                    for (int tier = 0; tier < 2; tier++)
                    {
                        float lateralOffset = requiredLateral + tier * 250f;

                        float minSweepAlong = axisDist * 0.25f;
                        float maxSweepAlong = axisDist * 0.75f;
                        bool anySweepThreat = false;

                        for (int k = 0; k < knownPlayerAaPositions.Length; k++)
                        {
                            Float2 rel = knownPlayerAaPositions[k] - spawnOrigin;
                            float along = Float2.Dot(rel, forward);
                            float lat = Float2.Dot(rel, sideNormal);
                            if (lat >= -safeSkirtRadius && lat <= lateralOffset + safeSkirtRadius)
                            {
                                if (!anySweepThreat)
                                {
                                    minSweepAlong = along - safeSkirtRadius;
                                    maxSweepAlong = along + safeSkirtRadius;
                                    anySweepThreat = true;
                                }
                                else
                                {
                                    if (along - safeSkirtRadius < minSweepAlong)
                                        minSweepAlong = along - safeSkirtRadius;
                                    if (along + safeSkirtRadius > maxSweepAlong)
                                        maxSweepAlong = along + safeSkirtRadius;
                                }
                            }
                        }

                        // Variant A: Tight longitudinal skirt box [spawn -> entryFlank -> exitFlank -> target].
                        float entryAlong = Clamp(minSweepAlong, 0f, axisDist);
                        float exitAlong = Clamp(maxSweepAlong, entryAlong, axisDist);
                        Float2 wpEntry = spawnOrigin + forward * entryAlong + sideNormal * lateralOffset;
                        Float2 wpExit = spawnOrigin + forward * exitAlong + sideNormal * lateralOffset;
                        Float2[] tightBoxRoute = { spawnOrigin, wpEntry, wpExit, targetZone };

                        EvaluateCorridorCandidate(
                            tightBoxRoute,
                            zIdx,
                            flankSign,
                            lzClear,
                            hasKnownAa: true,
                            knownPlayerAaPositions,
                            avoidRadius,
                            ref hasBest,
                            ref bestRouteClear,
                            ref bestLzClear,
                            ref bestMinClearance,
                            ref bestLength,
                            ref bestZoneIndex,
                            ref bestFlankSign,
                            ref bestWaypoints);

                        // Variant B: Full-depth lateral box [spawn -> spawnFlank -> targetFlank -> target]
                        // for AA forward near spawn or deep near the rear LZ.
                        Float2[] wideBoxRoute =
                        {
                            spawnOrigin,
                            spawnOrigin + sideNormal * lateralOffset,
                            targetZone + sideNormal * lateralOffset,
                            targetZone
                        };

                        EvaluateCorridorCandidate(
                            wideBoxRoute,
                            zIdx,
                            flankSign,
                            lzClear,
                            hasKnownAa: true,
                            knownPlayerAaPositions,
                            avoidRadius,
                            ref hasBest,
                            ref bestRouteClear,
                            ref bestLzClear,
                            ref bestMinClearance,
                            ref bestLength,
                            ref bestZoneIndex,
                            ref bestFlankSign,
                            ref bestWaypoints);

                        // Variant C: Back-stepped deep flank box when AA sits slightly ahead of spawn.
                        Float2 backOriginFlank = spawnOrigin - forward * (safeSkirtRadius * 0.5f) + sideNormal * lateralOffset;
                        Float2 deepTargetFlank = targetZone + forward * (safeSkirtRadius * 0.5f) + sideNormal * lateralOffset;
                        Float2[] deepBoxRoute = { spawnOrigin, backOriginFlank, deepTargetFlank, targetZone };

                        EvaluateCorridorCandidate(
                            deepBoxRoute,
                            zIdx,
                            flankSign,
                            lzClear,
                            hasKnownAa: true,
                            knownPlayerAaPositions,
                            avoidRadius,
                            ref hasBest,
                            ref bestRouteClear,
                            ref bestLzClear,
                            ref bestMinClearance,
                            ref bestLength,
                            ref bestZoneIndex,
                            ref bestFlankSign,
                            ref bestWaypoints);

                        // Variant D: Single-apex flank arc [spawn -> midApex -> target] for compact single-bubble detours.
                        Float2 midApex = spawnOrigin + forward * (axisDist * 0.5f) + sideNormal * (lateralOffset * 1.25f);
                        Float2[] apexRoute = { spawnOrigin, midApex, targetZone };

                        EvaluateCorridorCandidate(
                            apexRoute,
                            zIdx,
                            flankSign,
                            lzClear,
                            hasKnownAa: true,
                            knownPlayerAaPositions,
                            avoidRadius,
                            ref hasBest,
                            ref bestRouteClear,
                            ref bestLzClear,
                            ref bestMinClearance,
                            ref bestLength,
                            ref bestZoneIndex,
                            ref bestFlankSign,
                            ref bestWaypoints);
                    }
                }
            }

            if (!hasBest || bestZoneIndex < 0)
                return HeliborneRaidPlan.Invalid(spawnOrigin);

            return new HeliborneRaidPlan(
                isValid: true,
                isClearOfKnownAa: bestRouteClear,
                selectedZoneIndex: bestZoneIndex,
                targetZone: candidateRearZones[bestZoneIndex],
                waypoints: bestWaypoints,
                flankSign: bestFlankSign,
                minKnownAaClearanceMeters: bestMinClearance,
                totalRouteLengthMeters: bestLength);
        }

        /// <summary>
        /// Exact Euclidean distance from <paramref name="point"/> to closed segment <c>[segStart, segEnd]</c>.
        /// </summary>
        public static float DistancePointToSegment(Float2 point, Float2 segStart, Float2 segEnd)
        {
            Float2 ab = segEnd - segStart;
            float abLenSq = ab.LengthSq;
            if (abLenSq <= 1e-12f)
                return Float2.Distance(point, segStart);

            float t = Float2.Dot(point - segStart, ab) / abLenSq;
            if (t < 0f)
                t = 0f;
            else if (t > 1f)
                t = 1f;

            Float2 closest = segStart + ab * t;
            return Float2.Distance(point, closest);
        }

        private static Float2 EnforceStrictSafetyAlongAxis(
            Float2 origin,
            Float2 unitAxis,
            float initialAxial,
            Float2[] friendlySwarmPositions,
            Float2 displacement,
            float requiredSafetyRadius,
            out float finalAxial)
        {
            finalAxial = initialAxial;
            Float2 point = origin + unitAxis * finalAxial;

            bool hasSwarmArray = friendlySwarmPositions != null && friendlySwarmPositions.Length > 0;
            int unitCount = hasSwarmArray ? friendlySwarmPositions.Length : 1;

            for (int pass = 0; pass < 4; pass++)
            {
                float maxDeficit = 0f;
                for (int i = 0; i < unitCount; i++)
                {
                    Float2 basePos = hasSwarmArray ? friendlySwarmPositions[i] : origin;
                    Float2 projectedPos = basePos + displacement;

                    float axialLead = Float2.Dot(point - projectedPos, unitAxis);
                    if (axialLead < requiredSafetyRadius)
                    {
                        float deficit = requiredSafetyRadius - axialLead;
                        if (deficit > maxDeficit)
                            maxDeficit = deficit;
                    }

                    float dist = Float2.Distance(point, projectedPos);
                    if (dist < requiredSafetyRadius)
                    {
                        float deficit = requiredSafetyRadius - dist;
                        if (deficit > maxDeficit)
                            maxDeficit = deficit;
                    }
                }

                if (maxDeficit <= 0f)
                    break;

                finalAxial += maxDeficit + FloatSafetyNudgeMeters;
                point = origin + unitAxis * finalAxial;
            }

            return point;
        }

        private static void EvaluateCorridorCandidate(
            Float2[] candidateWaypoints,
            int zoneIndex,
            int flankSign,
            bool lzClear,
            bool hasKnownAa,
            Float2[] knownAaPositions,
            float avoidRadius,
            ref bool hasBest,
            ref bool bestRouteClear,
            ref bool bestLzClear,
            ref float bestMinClearance,
            ref float bestLength,
            ref int bestZoneIndex,
            ref int bestFlankSign,
            ref Float2[] bestWaypoints)
        {
            float minClearance = hasKnownAa
                ? ComputePolylineMinClearance(candidateWaypoints, knownAaPositions)
                : float.PositiveInfinity;
            bool routeClear = !hasKnownAa || minClearance >= avoidRadius;
            float routeLength = ComputePolylineLength(candidateWaypoints);

            if (!IsBetterCorridor(
                hasBest,
                routeClear,
                lzClear,
                minClearance,
                routeLength,
                zoneIndex,
                bestRouteClear,
                bestLzClear,
                bestMinClearance,
                bestLength,
                bestZoneIndex))
            {
                return;
            }

            hasBest = true;
            bestRouteClear = routeClear;
            bestLzClear = lzClear;
            bestMinClearance = minClearance;
            bestLength = routeLength;
            bestZoneIndex = zoneIndex;
            bestFlankSign = flankSign;
            bestWaypoints = candidateWaypoints;
        }

        private static bool IsBetterCorridor(
            bool hasBest,
            bool candidateRouteClear,
            bool candidateLzClear,
            float candidateMinClearance,
            float candidateLength,
            int candidateZoneIndex,
            bool bestRouteClear,
            bool bestLzClear,
            float bestMinClearance,
            float bestLength,
            int bestZoneIndex)
        {
            if (!hasBest)
                return true;

            if (candidateRouteClear != bestRouteClear)
                return candidateRouteClear;

            if (candidateRouteClear)
            {
                if (Math.Abs(candidateLength - bestLength) > 1e-2f)
                    return candidateLength < bestLength;
                return candidateZoneIndex < bestZoneIndex;
            }

            if (candidateLzClear != bestLzClear)
                return candidateLzClear;

            if (Math.Abs(candidateMinClearance - bestMinClearance) > 1e-2f)
                return candidateMinClearance > bestMinClearance;

            return candidateLength < bestLength;
        }

        private static float ComputePolylineMinClearance(Float2[] waypoints, Float2[] threats)
        {
            if (threats == null || threats.Length == 0 || waypoints == null || waypoints.Length == 0)
                return float.PositiveInfinity;

            if (waypoints.Length == 1)
                return ComputePointMinDistanceToSet(waypoints[0], threats);

            float minDist = float.PositiveInfinity;
            for (int seg = 0; seg < waypoints.Length - 1; seg++)
            {
                Float2 a = waypoints[seg];
                Float2 b = waypoints[seg + 1];
                for (int k = 0; k < threats.Length; k++)
                {
                    float d = DistancePointToSegment(threats[k], a, b);
                    if (d < minDist)
                        minDist = d;
                }
            }
            return minDist;
        }

        private static float ComputePointMinDistanceToSet(Float2 point, Float2[] threats)
        {
            if (threats == null || threats.Length == 0)
                return float.PositiveInfinity;

            float minDist = float.PositiveInfinity;
            for (int i = 0; i < threats.Length; i++)
            {
                float d = Float2.Distance(point, threats[i]);
                if (d < minDist)
                    minDist = d;
            }
            return minDist;
        }

        private static float ComputePolylineLength(Float2[] waypoints)
        {
            if (waypoints == null || waypoints.Length < 2)
                return 0f;

            float total = 0f;
            for (int i = 0; i < waypoints.Length - 1; i++)
                total += Float2.Distance(waypoints[i], waypoints[i + 1]);
            return total;
        }

        private static float SanitizeNonNegative(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                return 0f;
            return value;
        }

        private static bool IsFinite(Float2 v)
        {
            return !float.IsNaN(v.X) && !float.IsInfinity(v.X)
                && !float.IsNaN(v.Z) && !float.IsInfinity(v.Z);
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min)
                return min;
            return value > max ? max : value;
        }
    }
}
