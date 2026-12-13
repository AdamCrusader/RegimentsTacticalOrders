using System;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    internal static class AaAmbushLogicTests
    {
        /// <summary>
        /// Test Case 1 (Task 5 Brief):
        /// Holds fire at 0.85 * range, opens fire at 0.76 * range (<= 0.78),
        /// stays open at 0.92 * range (hysteresis up to 1.05 * range),
        /// and returns to hold-fire at 1.06 * range (> 1.05 * range).
        /// </summary>
        public static void ShouldOpenFire_HoldsUntil78PercentNoEscapeAndReholdsBeyond105Percent()
        {
            const float maxRange = 3000f;

            // 1. Approaching jet at 0.85 * range (2550m) while holding fire -> keep holding fire
            bool openAt85Pct = AaAmbushLogic.ShouldOpenFire(
                currentlyOpenFire: false,
                nearestHostileAirDistMeters: 0.85f * maxRange,
                maxAaRangeMeters: maxRange,
                engageFrac: 0.78f,
                reholdFrac: 1.05f);
            AssertEx.False(openAt85Pct, "AA Ambush must hold fire at 0.85 * maxRange (outside 78% no-escape WEZ).");

            // Exact boundary check at 0.78 * range (2340m) -> opens fire
            bool openAtExact78Pct = AaAmbushLogic.ShouldOpenFire(
                currentlyOpenFire: false,
                nearestHostileAirDistMeters: 0.78f * maxRange,
                maxAaRangeMeters: maxRange,
                engageFrac: 0.78f,
                reholdFrac: 1.05f);
            AssertEx.True(openAtExact78Pct, "AA Ambush must open fire at exact 0.78 * maxRange boundary.");

            // 2. Jet penetrates to 0.76 * range (2280m, <= 0.78) -> unmask and open fire!
            bool openAt76Pct = AaAmbushLogic.ShouldOpenFire(
                currentlyOpenFire: false,
                nearestHostileAirDistMeters: 0.76f * maxRange,
                maxAaRangeMeters: maxRange,
                engageFrac: 0.78f,
                reholdFrac: 1.05f);
            AssertEx.True(openAt76Pct, "AA Ambush must open fire at 0.76 * maxRange (inside 78% no-escape WEZ).");

            // 3. Evading jet climbs/turns out to 0.92 * range (2760m) while already firing -> stay open fire!
            bool stayOpenAt92Pct = AaAmbushLogic.ShouldOpenFire(
                currentlyOpenFire: true,
                nearestHostileAirDistMeters: 0.92f * maxRange,
                maxAaRangeMeters: maxRange,
                engageFrac: 0.78f,
                reholdFrac: 1.05f);
            AssertEx.True(stayOpenAt92Pct, "Once unmasked, AA Ambush must stay open at 0.92 * maxRange to finish evading aircraft.");

            // 4. Jet escapes beyond 1.05 * range to 1.06 * range (3180m) -> return to silent HoldFire!
            bool reholdAt106Pct = AaAmbushLogic.ShouldOpenFire(
                currentlyOpenFire: true,
                nearestHostileAirDistMeters: 1.06f * maxRange,
                maxAaRangeMeters: maxRange,
                engageFrac: 0.78f,
                reholdFrac: 1.05f);
            AssertEx.False(reholdAt106Pct, "AA Ambush must return to HoldFire at 1.06 * maxRange (> 1.05 rehold threshold).");

            // 5. Degenerate / no spotted air contact inputs (PositiveInfinity, NaN, negative, zero range) -> HoldFire
            AssertEx.False(
                AaAmbushLogic.ShouldOpenFire(true, float.PositiveInfinity, maxRange),
                "No spotted air contact (+Inf distance) must return to HoldFire.");
            AssertEx.False(
                AaAmbushLogic.ShouldOpenFire(true, float.NaN, maxRange),
                "NaN distance must safely return HoldFire.");
            AssertEx.False(
                AaAmbushLogic.ShouldOpenFire(false, -10f, maxRange),
                "Negative sentinel distance must safely return HoldFire.");
            AssertEx.False(
                AaAmbushLogic.ShouldOpenFire(false, 500f, 0f),
                "Zero AA range must safely return HoldFire.");
        }

        /// <summary>
        /// Test Case 2 (Review Focus #5):
        /// Mixed Tank + AA selection MUST return false so standard Shoot & Scoot / Bounding Overwatch
        /// remain available; ONLY a 100% dedicated AA selection switches Y into AA Ambush mode.
        /// </summary>
        public static void IsPureDedicatedAaSelection_MixedTanksAndAa_ReturnsFalse()
        {
            // Empty selection -> false
            AssertEx.False(
                AaAmbushLogic.IsPureDedicatedAaSelection(totalSelected: 0, dedicatedAaCount: 0),
                "Empty selection must not activate AA Ambush context.");

            // Mixed 1 Tank + 1 AA -> false (Review Focus #5)
            AssertEx.False(
                AaAmbushLogic.IsPureDedicatedAaSelection(totalSelected: 2, dedicatedAaCount: 1),
                "Mixed tank + AA selection (2 selected, 1 AA) must return false.");

            // Pure 2 AA platoons -> true (Review Focus #5)
            AssertEx.True(
                AaAmbushLogic.IsPureDedicatedAaSelection(totalSelected: 2, dedicatedAaCount: 2),
                "Pure dedicated AA selection (2 selected, 2 AA) must return true.");

            // Single dedicated AA platoon -> true
            AssertEx.True(
                AaAmbushLogic.IsPureDedicatedAaSelection(totalSelected: 1, dedicatedAaCount: 1),
                "Single dedicated AA selection (1 selected, 1 AA) must return true.");

            // Defensive guard if counts are invalid/mismatched
            AssertEx.False(
                AaAmbushLogic.IsPureDedicatedAaSelection(totalSelected: -1, dedicatedAaCount: -1),
                "Negative totalSelected must return false.");
            AssertEx.False(
                AaAmbushLogic.IsPureDedicatedAaSelection(totalSelected: 2, dedicatedAaCount: 3),
                "Mismatched dedicatedAaCount > totalSelected must return false.");
        }

        /// <summary>
        /// Test Case 3:
        /// Verifies 900m ground self-defense override & dedicated AA unit profile classification
        /// (rejecting MBTs/IFVs with roof 12.7mm pintle MGs, artillery, supply, and helicopters while
        /// accepting dedicated SHORAD / SPAAG / SAM / SAMCompany batteries).
        /// </summary>
        public static void GroundSelfDefenseAndUnitClassification_ProtectsAt900mAndRejectsPintleMgTanks()
        {
            // No air threats, enemy tank at 1200m -> stays on HoldFire
            AssertEx.False(
                AaAmbushLogic.ShouldOpenFireWithSelfDefense(
                    currentlyOpenFire: false,
                    nearestHostileAirDistMeters: float.PositiveInfinity,
                    maxAaRangeMeters: 2800f,
                    nearestHostileGroundDistMeters: 1200f),
                "Spotted ground enemy at 1200m (> 900m) must not break AA radar/fire silence.");

            // No air threats, enemy recon/tank closes within 880m (<= 900m self-defense) -> opens fire!
            AssertEx.True(
                AaAmbushLogic.ShouldOpenFireWithSelfDefense(
                    currentlyOpenFire: false,
                    nearestHostileAirDistMeters: float.PositiveInfinity,
                    maxAaRangeMeters: 2800f,
                    nearestHostileGroundDistMeters: 880f),
                "Spotted ground enemy within 900m (880m) must open self-defense fire.");

            // Hysteresis on ground self-defense: stays open at 930m (<= 900 * 1.05 = 945m), re-holds at 960m
            AssertEx.True(
                AaAmbushLogic.ShouldOpenFireWithSelfDefense(
                    currentlyOpenFire: true,
                    nearestHostileAirDistMeters: float.PositiveInfinity,
                    maxAaRangeMeters: 2800f,
                    nearestHostileGroundDistMeters: 930f),
                "Ground self-defense hysteresis must hold open fire up to 945m (1.05 * 900m).");
            AssertEx.False(
                AaAmbushLogic.ShouldOpenFireWithSelfDefense(
                    currentlyOpenFire: true,
                    nearestHostileAirDistMeters: float.PositiveInfinity,
                    maxAaRangeMeters: 2800f,
                    nearestHostileGroundDistMeters: 960f),
                "Ground self-defense must return to HoldFire once ground threat retreats past 945m.");

            // Unit classification: Shilka / Tunguska / Gepard / Roland / Strela (isAaRole = true, antiAirMult = 1.2f > 0.5f)
            AssertEx.True(
                AaAmbushLogic.IsDedicatedAaPlatoonProfile(
                    isAaDisplayRole: true,
                    isPureArtillery: false,
                    isSupply: false,
                    isHelicopter: false,
                    isHq: false,
                    hasPrimaryAaWeapon: true,
                    maxAaMultiplier: 1.2f),
                "Dedicated SPAAG/SAM with isAA role and primary AA weapon (antiAirMult > 0.5) must classify as dedicated AA.");

            // MBT (T-80BV / M1A1) with 12.7mm roof pintle MG (isAaDisplayRole = false, even if pintle MG has antiAirMult = 1.0f!)
            AssertEx.False(
                AaAmbushLogic.IsDedicatedAaPlatoonProfile(
                    isAaDisplayRole: false,
                    isPureArtillery: false,
                    isSupply: false,
                    isHelicopter: false,
                    isHq: false,
                    hasPrimaryAaWeapon: true,
                    maxAaMultiplier: 1.0f),
                "MBT or IFV with roof 12.7mm pintle MG (isAaDisplayRole = false) must NEVER classify as dedicated AA.");

            // Attack Helicopter carrying AAMs -> false
            AssertEx.False(
                AaAmbushLogic.IsDedicatedAaPlatoonProfile(
                    isAaDisplayRole: true,
                    isPureArtillery: false,
                    isSupply: false,
                    isHelicopter: true,
                    isHq: false,
                    hasPrimaryAaWeapon: true,
                    maxAaMultiplier: 1.2f),
                "Helicopters must never classify as ground AA Ambush units.");

            // Weak/non-AA multiplier (<= 0.5f) -> false
            AssertEx.False(
                AaAmbushLogic.IsDedicatedAaPlatoonProfile(
                    isAaDisplayRole: true,
                    isPureArtillery: false,
                    isSupply: false,
                    isHelicopter: false,
                    isHq: false,
                    hasPrimaryAaWeapon: true,
                    maxAaMultiplier: 0.5f),
                "Unit whose max antiAirMult is <= 0.5f must not classify as dedicated AA.");
        }
    }
}
