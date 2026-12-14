using System;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1.4 Pure-C# Headless Solver: AA No-Escape Ambush Discipline (WEZ).
    /// - Keeps dedicated SHORAD / SPAAG / SAM units silent on HoldFire until a spotted hostile fixed-wing
    ///   aircraft or helicopter enters &lt;= 78% of max AA weapon range (preventing max-range suppression aborts),
    ///   holding open fire with hysteresis until the air target escapes beyond 105% of max AA range.
    /// - Provides a 900m spotted hostile ground self-defense override (with 105% re-hold hysteresis) so
    ///   ambushing AA vehicles never die passively to close-in recon/tanks.
    /// - Pure System.* implementation (zero UnityEngine dependencies) linked directly into RegimentsModSuite.Tests.
    /// </summary>
    internal static class AaAmbushLogic
    {
        public const float DefaultEngageFraction = 0.78f;
        public const float DefaultReholdFraction = 1.05f;
        public const float DefaultGroundSelfDefenseRangeMeters = 900f;
        public const float MinAaWeaponMultiplier = 0.5f;

        /// <summary>
        /// Evaluates WEZ hysteresis for a single air target domain (fixed-wing aircraft or helicopter):
        /// - When currently holding fire (<paramref name="currentlyOpenFire"/> == false), opens fire only when
        ///   <paramref name="nearestHostileAirDistMeters"/> &lt;= <paramref name="engageFrac"/> * <paramref name="maxAaRangeMeters"/>.
        /// - When already firing (<paramref name="currentlyOpenFire"/> == true), stays open while
        ///   <paramref name="nearestHostileAirDistMeters"/> &lt;= <paramref name="reholdFrac"/> * <paramref name="maxAaRangeMeters"/>,
        ///   returning to HoldFire once the target exits beyond <paramref name="reholdFrac"/>.
        /// </summary>
        public static bool ShouldOpenFire(
            bool currentlyOpenFire,
            float nearestHostileAirDistMeters,
            float maxAaRangeMeters,
            float engageFrac = DefaultEngageFraction,
            float reholdFrac = DefaultReholdFraction)
        {
            if (float.IsNaN(maxAaRangeMeters) || float.IsInfinity(maxAaRangeMeters) || maxAaRangeMeters <= 0f)
                return false;

            if (float.IsNaN(nearestHostileAirDistMeters) || float.IsInfinity(nearestHostileAirDistMeters) || nearestHostileAirDistMeters < 0f)
                return false;

            float clampedEngage = ClampEngageFraction(engageFrac);
            float effectiveRehold = float.IsNaN(reholdFrac) || float.IsInfinity(reholdFrac)
                ? DefaultReholdFraction
                : Math.Max(clampedEngage, reholdFrac);

            float thresholdMeters = (currentlyOpenFire ? effectiveRehold : clampedEngage) * maxAaRangeMeters;
            return nearestHostileAirDistMeters <= thresholdMeters + 1e-3f;
        }

        /// <summary>
        /// Combines air WEZ hysteresis with the 900m spotted-ground-threat self-defense override.
        /// </summary>
        public static bool ShouldOpenFireWithSelfDefense(
            bool currentlyOpenFire,
            float nearestHostileAirDistMeters,
            float maxAaRangeMeters,
            float nearestHostileGroundDistMeters,
            float engageFrac = DefaultEngageFraction,
            float reholdFrac = DefaultReholdFraction,
            float selfDefenseGroundRangeMeters = DefaultGroundSelfDefenseRangeMeters)
        {
            if (ShouldOpenFire(currentlyOpenFire, nearestHostileAirDistMeters, maxAaRangeMeters, engageFrac, reholdFrac))
                return true;

            if (selfDefenseGroundRangeMeters > 0f
                && !float.IsNaN(nearestHostileGroundDistMeters)
                && !float.IsInfinity(nearestHostileGroundDistMeters)
                && nearestHostileGroundDistMeters >= 0f)
            {
                float clampedEngage = ClampEngageFraction(engageFrac);
                float effectiveRehold = float.IsNaN(reholdFrac) || float.IsInfinity(reholdFrac)
                    ? DefaultReholdFraction
                    : Math.Max(clampedEngage, reholdFrac);

                float groundThreshold = currentlyOpenFire
                    ? (selfDefenseGroundRangeMeters * effectiveRehold)
                    : selfDefenseGroundRangeMeters;

                if (nearestHostileGroundDistMeters <= groundThreshold + 1e-3f)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Review Focus #5: Returns true ONLY when 1+ valid platoons are selected and 100% of them are
        /// dedicated AA units (never hijacking Shoot &amp; Scoot / Bounding Overwatch on mixed tank + AA groups).
        /// </summary>
        public static bool IsPureDedicatedAaSelection(int totalSelected, int dedicatedAaCount)
        {
            return totalSelected > 0 && dedicatedAaCount == totalSelected;
        }

        /// <summary>
        /// Classifies whether a platoon's role and weapon profile represent a dedicated ground AA battery
        /// (SPAAG / SHORAD / SAM / SAMCompany), strictly excluding MBTs/IFVs with roof 12.7mm pintle MGs,
        /// pure indirect artillery, supply trucks, HQ units, and helicopters.
        /// </summary>
        public static bool IsDedicatedAaPlatoonProfile(
            bool isAaDisplayRole,
            bool isPureArtillery,
            bool isSupply,
            bool isHelicopter,
            bool isHq,
            bool hasPrimaryAaWeapon,
            float maxAaMultiplier)
        {
            if (!isAaDisplayRole || isPureArtillery || isSupply || isHelicopter || isHq)
                return false;

            if (!hasPrimaryAaWeapon || float.IsNaN(maxAaMultiplier) || maxAaMultiplier <= MinAaWeaponMultiplier)
                return false;

            return true;
        }

        public static float ClampEngageFraction(float rawFraction)
        {
            if (float.IsNaN(rawFraction) || float.IsInfinity(rawFraction))
                return DefaultEngageFraction;
            if (rawFraction < 0.50f)
                return 0.50f;
            if (rawFraction > 0.95f)
                return 0.95f;
            return rawFraction;
        }
    }
}
