using System;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Thread-safe value-type snapshot of an active burning illumination flare cluster captured on the main thread
    /// and evaluated off-thread by <see cref="TacticalVisionOverlay"/> with zero UnityEngine API calls.
    /// </summary>
    internal readonly struct ActiveFlareSnapshot
    {
        public readonly Float2 Center;
        public readonly float RadiusSq;

        public ActiveFlareSnapshot(Float2 center, float radiusSq)
        {
            Center = center;
            RadiusSq = radiusSq > 0f ? radiusSq : 0f;
        }
    }

    internal enum eBacklightSnapStatus : byte
    {
        None = 0,
        SnappedPrimary = 1,
        SnappedRotated = 2,
        BlockedByFriendlyStealth = 3
    }

    /// <summary>
    /// Feature 1.3 Pure-C# Headless Math:
    /// - Evaluates Night / Fog / Active-Flare effective sight range multipliers across all 4 eNightVision tiers
    ///   (None=0, Basic=1, Advanced=2, Thermal=3).
    /// - Solves Backlight Flare Aim-Snap (offsetting 0.65 * illumRadius behind spotted enemy away from nearest
    ///   friendly observer so enemy silhouettes against the flare while friendly observers remain in darkness,
    ///   rotating +/-40 deg or refusing snap whenever a non-thermal friendly sits within illumRadius + 90m).
    /// - Zero UnityEngine dependencies so headless unit tests and background contour threads execute safely.
    /// </summary>
    internal static class NightIllumMath
    {
        public const int TierNone = 0;
        public const int TierBasic = 1;
        public const int TierAdvanced = 2;
        public const int TierThermal = 3;

        public const float NightNoneMultiplier = 0.42f;
        public const float NightBasicMultiplier = 0.62f;
        public const float NightAdvancedMultiplier = 0.82f;
        public const float NightThermalMultiplier = 0.96f;
        public const float NightIlluminatedRestoreMultiplier = 0.92f;

        public const float OpticalMaxFogAttenuation = 0.35f;
        public const float ThermalMaxFogAttenuation = 0.12f;

        public const float DefaultSnapCaptureRadiusMeters = 320f;
        public const float BacklightOffsetRadiusFraction = 0.65f;
        public const float DeepBacklightOffsetRadiusFraction = 0.82f;
        public const float NonThermalSafetyMarginMeters = 90f;
        public const float StealthAvoidanceRotationDegrees = 40f;

        private const float StealthAvoidanceRotationRadians =
            StealthAvoidanceRotationDegrees * (float)(Math.PI / 180.0);

        /// <summary>
        /// Computes effective sight range in meters given base sensor vision, eNightVision tier (0..3),
        /// night state, normalized fog factor [0..1], and whether the target cell/unit sits inside an active flare pool.
        /// </summary>
        public static float ComputeEffectiveSightRange(
            float baseVisionMeters,
            int nightVisionTier,
            bool isNight,
            float fogFactor01,
            bool targetIsIlluminated)
        {
            if (baseVisionMeters <= 0f || float.IsNaN(baseVisionMeters))
                return 0f;

            float fog = Clamp01(fogFactor01);
            bool isThermal = nightVisionTier >= TierThermal;

            float nightMult = 1.0f;
            if (isNight)
            {
                switch (nightVisionTier)
                {
                    case int t when t <= TierNone:
                        nightMult = NightNoneMultiplier;
                        break;
                    case TierBasic:
                        nightMult = NightBasicMultiplier;
                        break;
                    case TierAdvanced:
                        nightMult = NightAdvancedMultiplier;
                        break;
                    default: // TierThermal (>= 3)
                        nightMult = NightThermalMultiplier;
                        break;
                }

                if (targetIsIlluminated && nightMult < NightIlluminatedRestoreMultiplier)
                {
                    nightMult = NightIlluminatedRestoreMultiplier;
                }
            }

            float fogPenalty = isThermal ? ThermalMaxFogAttenuation : OpticalMaxFogAttenuation;
            float fogMult = 1.0f - fogPenalty * fog;

            return baseVisionMeters * nightMult * fogMult;
        }

        /// <summary>
        /// Thread-safe value-type check testing whether <paramref name="worldPos"/> lies inside any active burning flare pool.
        /// </summary>
        public static bool IsPointIlluminated(
            Float2 worldPos,
            ActiveFlareSnapshot[] activeFlares,
            int activeFlareCount)
        {
            if (activeFlares == null || activeFlareCount <= 0)
                return false;

            int limit = activeFlareCount < activeFlares.Length ? activeFlareCount : activeFlares.Length;
            for (int i = 0; i < limit; i++)
            {
                ref readonly ActiveFlareSnapshot flare = ref activeFlares[i];
                if (flare.RadiusSq > 0f && Float2.DistanceSq(worldPos, flare.Center) <= flare.RadiusSq)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Attempts to snap an Illumination Tactical Aid aim point behind the nearest spotted enemy within
        /// <paramref name="snapCaptureRadiusMeters"/> of <paramref name="cursorWorldPos"/>, offsetting
        /// <c>0.65 * illumRadiusMeters</c> (~200m) away from the nearest friendly observer while protecting
        /// any non-thermal friendly platoon within <c>illumRadiusMeters + 90m</c> (rotating +/-40 deg or returning false).
        /// </summary>
        public static bool TrySnapBacklightFlareAim(
            Float2 cursorWorldPos,
            Float2[] spottedEnemies,
            Float2[] friendlyObservers,
            Float2[] nonThermalFriendlies,
            float snapCaptureRadiusMeters,
            float illumRadiusMeters,
            out Float2 snappedAimPos)
        {
            return TrySnapBacklightFlareAim(
                cursorWorldPos,
                spottedEnemies,
                spottedEnemies != null ? spottedEnemies.Length : 0,
                friendlyObservers,
                friendlyObservers != null ? friendlyObservers.Length : 0,
                nonThermalFriendlies,
                nonThermalFriendlies != null ? nonThermalFriendlies.Length : 0,
                snapCaptureRadiusMeters,
                illumRadiusMeters,
                out snappedAimPos,
                out _,
                out _);
        }

        /// <summary>
        /// Allocation-free span-counted overload used by <see cref="NightIllumDirector"/> on the main thread
        /// with preallocated scratch arrays and detailed snap/block status telemetry.
        /// </summary>
        public static bool TrySnapBacklightFlareAim(
            Float2 cursorWorldPos,
            Float2[] spottedEnemies,
            int spottedEnemyCount,
            Float2[] friendlyObservers,
            int friendlyObserverCount,
            Float2[] nonThermalFriendlies,
            int nonThermalFriendlyCount,
            float snapCaptureRadiusMeters,
            float illumRadiusMeters,
            out Float2 snappedAimPos,
            out Float2 targetEnemyPos,
            out eBacklightSnapStatus status)
        {
            snappedAimPos = cursorWorldPos;
            targetEnemyPos = cursorWorldPos;
            status = eBacklightSnapStatus.None;

            if (spottedEnemies == null || spottedEnemyCount <= 0
                || friendlyObservers == null || friendlyObserverCount <= 0
                || snapCaptureRadiusMeters <= 0f || illumRadiusMeters <= 0f)
            {
                return false;
            }

            int enemyLimit = spottedEnemyCount < spottedEnemies.Length ? spottedEnemyCount : spottedEnemies.Length;
            int obsLimit = friendlyObserverCount < friendlyObservers.Length ? friendlyObserverCount : friendlyObservers.Length;
            int nonThermalLimit = (nonThermalFriendlies != null)
                ? (nonThermalFriendlyCount < nonThermalFriendlies.Length ? nonThermalFriendlyCount : nonThermalFriendlies.Length)
                : 0;

            // 1. Find nearest spotted enemy within snapCaptureRadiusMeters of cursor
            float maxCaptureSq = snapCaptureRadiusMeters * snapCaptureRadiusMeters;
            int bestEnemyIdx = -1;
            float bestEnemyDistSq = maxCaptureSq;

            for (int i = 0; i < enemyLimit; i++)
            {
                float dSq = Float2.DistanceSq(cursorWorldPos, spottedEnemies[i]);
                if (dSq <= maxCaptureSq && (bestEnemyIdx < 0 || dSq < bestEnemyDistSq))
                {
                    bestEnemyIdx = i;
                    bestEnemyDistSq = dSq;
                }
            }

            if (bestEnemyIdx < 0)
                return false;

            Float2 enemyPos = spottedEnemies[bestEnemyIdx];
            targetEnemyPos = enemyPos;

            // 2. Find nearest friendly observer to that spotted enemy to define the enemy's rear silhouette vector
            Float2 awayDir = Float2.Zero;
            float bestObsDistSq = float.PositiveInfinity;
            for (int i = 0; i < obsLimit; i++)
            {
                Float2 delta = enemyPos - friendlyObservers[i];
                float dSq = delta.LengthSq;
                if (dSq > 1e-4f && dSq < bestObsDistSq)
                {
                    bestObsDistSq = dSq;
                    awayDir = delta * (1f / (float)Math.Sqrt(dSq));
                }
            }

            if (awayDir.LengthSq <= 1e-6f)
                return false;

            float backlightOffset = BacklightOffsetRadiusFraction * illumRadiusMeters;
            float safeClearance = illumRadiusMeters + NonThermalSafetyMarginMeters;
            float safeClearanceSq = safeClearance * safeClearance;

            // 3. Evaluate primary 0-deg backlight candidate directly behind enemy
            Float2 primaryAim = enemyPos + awayDir * backlightOffset;
            if (IsSafeFromNonThermalFriendlies(primaryAim, nonThermalFriendlies, nonThermalLimit, safeClearanceSq, out _))
            {
                snappedAimPos = primaryAim;
                status = eBacklightSnapStatus.SnappedPrimary;
                return true;
            }

            // 4. Review Focus #4: Primary backlight pool would compromise a non-thermal friendly within (illumRadius + 90m).
            //    Test +/-40 deg rotated backlight candidates and select whichever safe option maximizes clearance from non-thermal friendlies.
            Float2 candPlus = enemyPos + awayDir.RotateRad(StealthAvoidanceRotationRadians) * backlightOffset;
            Float2 candMinus = enemyPos + awayDir.RotateRad(-StealthAvoidanceRotationRadians) * backlightOffset;

            bool plusSafe = IsSafeFromNonThermalFriendlies(candPlus, nonThermalFriendlies, nonThermalLimit, safeClearanceSq, out float plusMinDistSq);
            bool minusSafe = IsSafeFromNonThermalFriendlies(candMinus, nonThermalFriendlies, nonThermalLimit, safeClearanceSq, out float minusMinDistSq);

            if (plusSafe && minusSafe)
            {
                snappedAimPos = (plusMinDistSq >= minusMinDistSq) ? candPlus : candMinus;
                status = eBacklightSnapStatus.SnappedRotated;
                return true;
            }

            if (plusSafe)
            {
                snappedAimPos = candPlus;
                status = eBacklightSnapStatus.SnappedRotated;
                return true;
            }

            if (minusSafe)
            {
                snappedAimPos = candMinus;
                status = eBacklightSnapStatus.SnappedRotated;
                return true;
            }

            // 5. Close-range frontal contact fallback for large-radius (e.g. 900m) flares:
            //    Step farther behind the enemy (0.82 * illumRadius, still well inside the lit pool < 1.0 * illumRadius)
            //    so close-in frontal non-thermal troops stay >= (illumRadius + 90m) outside the flare pool.
            //    Algebraically guaranteed never to bypass a rear scout (since 0.82 * R < R + 90m).
            Float2 deepBacklightAim = enemyPos + awayDir * (DeepBacklightOffsetRadiusFraction * illumRadiusMeters);
            if (IsSafeFromNonThermalFriendlies(deepBacklightAim, nonThermalFriendlies, nonThermalLimit, safeClearanceSq, out _))
            {
                snappedAimPos = deepBacklightAim;
                status = eBacklightSnapStatus.SnappedPrimary;
                return true;
            }

            // All backlight candidates risk illuminating a non-thermal friendly unit -> refuse snap so friendly stealth is never compromised
            snappedAimPos = cursorWorldPos;
            status = eBacklightSnapStatus.BlockedByFriendlyStealth;
            return false;
        }

        public static bool IsSafeFromNonThermalFriendlies(
            Float2 candidateFlareCenter,
            Float2[] nonThermalFriendlies,
            int nonThermalFriendlyCount,
            float safeClearanceSq,
            out float minObservedDistSq)
        {
            minObservedDistSq = float.PositiveInfinity;
            if (nonThermalFriendlies == null || nonThermalFriendlyCount <= 0 || safeClearanceSq <= 0f)
                return true;

            int limit = nonThermalFriendlyCount < nonThermalFriendlies.Length
                ? nonThermalFriendlyCount
                : nonThermalFriendlies.Length;

            for (int i = 0; i < limit; i++)
            {
                float dSq = Float2.DistanceSq(candidateFlareCenter, nonThermalFriendlies[i]);
                if (dSq < minObservedDistSq)
                    minObservedDistSq = dSq;
                if (dSq < safeClearanceSq)
                    return false;
            }
            return true;
        }

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value <= 0f)
                return 0f;
            return value >= 1f ? 1f : value;
        }
    }
}
