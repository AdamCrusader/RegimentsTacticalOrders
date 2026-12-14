using System;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    internal static class NightIllumMathTests
    {
        /// <summary>
        /// Test Case 1:
        /// Verifies Night / Fog / Flare effective sight range multipliers across all 4 eNightVision tiers
        /// (None=0, Basic=1, Advanced=2, Thermal=3):
        /// - At night with fog=0 and unilluminated target:
        ///     None     (0) -> 0.42x
        ///     Basic    (1) -> 0.62x
        ///     Advanced (2) -> 0.82x
        ///     Thermal  (3) -> 0.96x
        /// - When targetIsIlluminated == true at night (fog=0):
        ///     None & Basic jump to 0.92x (and Thermal remains 0.96x).
        /// - Daytime clear weather returns 1.00x across all tiers; fog contracts optical sight more than Thermal.
        /// - ActiveFlareSnapshot pool hit-testing matches flare radius envelope cleanly.
        /// </summary>
        public static void ComputeEffectiveSightRange_NightAndFlarePools_AttenuatesNonThermalAndRestoresWhenBacklit()
        {
            const float baseVis = 1000f;

            // Daytime clear weather (isNight=false, fog=0): full 1.00x base vision
            AssertEx.Near(1000f, NightIllumMath.ComputeEffectiveSightRange(baseVis, 0, isNight: false, fogFactor01: 0f, targetIsIlluminated: false), 1e-2f);
            AssertEx.Near(1000f, NightIllumMath.ComputeEffectiveSightRange(baseVis, 3, isNight: false, fogFactor01: 0f, targetIsIlluminated: false), 1e-2f);

            // Night clear weather (isNight=true, fog=0, targetIsIlluminated=false):
            // None=0.42x, Basic=0.62x, Advanced=0.82x, Thermal=0.96x
            float nightNone = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 0, isNight: true, fogFactor01: 0f, targetIsIlluminated: false);
            float nightBasic = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 1, isNight: true, fogFactor01: 0f, targetIsIlluminated: false);
            float nightAdv = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 2, isNight: true, fogFactor01: 0f, targetIsIlluminated: false);
            float nightThermal = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 3, isNight: true, fogFactor01: 0f, targetIsIlluminated: false);

            AssertEx.Near(420f, nightNone, 1e-2f, "Night None (tier 0) must attenuate to 0.42x.");
            AssertEx.Near(620f, nightBasic, 1e-2f, "Night Basic (tier 1) must attenuate to 0.62x.");
            AssertEx.Near(820f, nightAdv, 1e-2f, "Night Advanced (tier 2) must attenuate to 0.82x.");
            AssertEx.Near(960f, nightThermal, 1e-2f, "Night Thermal (tier 3) must retain 0.96x.");

            // Night with burning flare illuminating target (targetIsIlluminated=true, fog=0):
            // None & Basic jump to 0.92x; Advanced rises to 0.92x; Thermal retains 0.96x.
            float litNone = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 0, isNight: true, fogFactor01: 0f, targetIsIlluminated: true);
            float litBasic = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 1, isNight: true, fogFactor01: 0f, targetIsIlluminated: true);
            float litAdv = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 2, isNight: true, fogFactor01: 0f, targetIsIlluminated: true);
            float litThermal = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 3, isNight: true, fogFactor01: 0f, targetIsIlluminated: true);

            AssertEx.Near(920f, litNone, 1e-2f, "Illuminated Night None (tier 0) must jump to 0.92x.");
            AssertEx.Near(920f, litBasic, 1e-2f, "Illuminated Night Basic (tier 1) must jump to 0.92x.");
            AssertEx.Near(920f, litAdv, 1e-2f, "Illuminated Night Advanced (tier 2) must be at least 0.92x.");
            AssertEx.Near(960f, litThermal, 1e-2f, "Illuminated Night Thermal (tier 3) must remain 0.96x.");

            // Heavy fog attenuation (fogFactor01 = 1.0): contracts optical sight more strongly than Thermal FLIR
            float fogNightNone = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 0, isNight: true, fogFactor01: 1.0f, targetIsIlluminated: false);
            float fogNightThermal = NightIllumMath.ComputeEffectiveSightRange(baseVis, nightVisionTier: 3, isNight: true, fogFactor01: 1.0f, targetIsIlluminated: false);
            AssertEx.True(fogNightNone < nightNone, "Fog must contract unilluminated optical sight range.");
            AssertEx.True(fogNightThermal < nightThermal, "Fog must mildly attenuate thermal sight range.");
            AssertEx.True((fogNightThermal / nightThermal) > (fogNightNone / nightNone), "Thermal optics must retain a higher fraction of range in fog than non-thermal optics.");

            // Immutable flare snapshot pool hit-testing
            ActiveFlareSnapshot[] flares =
            {
                new ActiveFlareSnapshot(new Float2(500f, 800f), 300f * 300f)
            };
            AssertEx.True(NightIllumMath.IsPointIlluminated(new Float2(500f, 1050f), flares, 1), "Point 250m from 300m flare center must be illuminated.");
            AssertEx.False(NightIllumMath.IsPointIlluminated(new Float2(500f, 1150f), flares, 1), "Point 350m from 300m flare center must remain dark.");
        }

        /// <summary>
        /// Test Case 2 (Review Focus #4):
        /// - Cursor within 320m of a spotted enemy snaps ~200m (0.65 * illumRadius) behind the enemy away from
        ///   the nearest friendly observer so the enemy is silhouetted while friendly observers stay in darkness.
        /// - Cursor outside 320m capture radius does not snap (returns false).
        /// - If a non-thermal friendly scout sits within (illumRadius + 90m) behind the enemy:
        ///     (a) Rotates +/-40 deg around the enemy when a 40-deg rotated backlight position keeps the scout
        ///         safely outside (illumRadius + 90m), OR
        ///     (b) Returns false when all backlight angles would expose a non-thermal friendly scout, guaranteeing
        ///         friendly night stealth is NEVER compromised.
        /// </summary>
        public static void TrySnapBacklightFlareAim_Offsets200mBehindEnemyAndProtectsFriendlyNonThermalScouts()
        {
            const float snapCaptureRadius = 320f;
            const float illumRadius = 200f / 0.65f; // ~307.6923m -> 0.65 * illumRadius == exact 200.0m offset
            float safeClearance = illumRadius + 90f; // ~397.6923m

            Float2[] spottedEnemies = { new Float2(1000f, 1000f) };
            // Nearest friendly observer sits 700m due South of the spotted enemy -> awayDir is due North (0, +1)
            Float2[] friendlyObservers =
            {
                new Float2(1000f, 300f),
                new Float2(200f, 200f)
            };

            // 1. Unobstructed backlight snap: cursor 140m from spotted enemy (<= 320m) snaps 200m due North behind enemy
            Float2 cursorNearEnemy = new Float2(1080f, 900f);
            Float2[] distantNonThermalFriendlies = { new Float2(1000f, 300f) }; // 900m from (1000, 1200) > safeClearance
            bool snapped = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                friendlyObservers,
                distantNonThermalFriendlies,
                snapCaptureRadius,
                illumRadius,
                out Float2 aimPos);

            AssertEx.True(snapped, "Cursor within 320m of spotted enemy must snap behind enemy.");
            AssertEx.Near(1000f, aimPos.X, 1e-2f, "Primary snap X must align behind enemy away from nearest observer.");
            AssertEx.Near(1200f, aimPos.Z, 1e-2f, "Primary snap Z must sit 200m (0.65 * illumRadius) behind enemy.");
            AssertEx.True(Float2.Distance(aimPos, spottedEnemies[0]) < illumRadius, "Spotted enemy must lie inside flare illumination pool.");

            // 2. Cursor outside 320m capture radius (380m away): must NOT snap
            Float2 cursorFar = new Float2(1380f, 1000f);
            bool snappedFar = NightIllumMath.TrySnapBacklightFlareAim(
                cursorFar,
                spottedEnemies,
                friendlyObservers,
                distantNonThermalFriendlies,
                snapCaptureRadius,
                illumRadius,
                out Float2 farAimPos);
            AssertEx.False(snappedFar, "Cursor beyond 320m capture radius must not snap.");
            AssertEx.Equal(cursorFar, farAimPos);

            // 3. Review Focus #4a: Non-thermal friendly scout infiltrating behind enemy on the NE flank (1240, 1430):
            //    - Distance to primary 0-deg aim (1000, 1200) is sqrt(240^2 + 230^2) = 332.4m < (illumRadius + 90m = 397.7m) -> BLOCKED!
            //    - Rotating +40 deg CCW shifts aim to West-North-West rear (~871.4, 1153.2), distance to scout = 461.0m > 397.7m -> SAFE!
            Float2 flankScout = new Float2(1240f, 1430f);
            Float2[] flankScoutNonThermals = { new Float2(1000f, 300f), flankScout };
            bool snappedRotated = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                friendlyObservers,
                flankScoutNonThermals,
                snapCaptureRadius,
                illumRadius,
                out Float2 rotatedAimPos);

            AssertEx.True(snappedRotated, "Should succeed by rotating 40 degrees away from flank non-thermal scout.");
            AssertEx.Near(200f, Float2.Distance(rotatedAimPos, spottedEnemies[0]), 1e-2f, "Rotated snap must preserve 0.65 * illumRadius distance behind enemy.");

            Float2 rotatedDir = (rotatedAimPos - spottedEnemies[0]).Normalized();
            float cos40 = (float)Math.Cos(40.0 * Math.PI / 180.0);
            AssertEx.Near(cos40, Float2.Dot(rotatedDir, new Float2(0f, 1f)), 1e-3f, "Rotated snap direction must be +/-40 degrees from primary awayDir.");
            AssertEx.True(
                Float2.Distance(rotatedAimPos, flankScout) >= safeClearance,
                $"Rotated flare center must keep non-thermal scout outside illumRadius+90m ({safeClearance:F1}m), actual={Float2.Distance(rotatedAimPos, flankScout):F1}m.");

            // 4. Review Focus #4b: Non-thermal friendly scout directly behind enemy at (1000, 1260):
            //    All 0 deg and +/-40 deg backlight positions lie within ~166m < 397.7m of the scout -> MUST return false!
            Float2 closeRearScout = new Float2(1000f, 1260f);
            Float2[] closeRearNonThermals = { new Float2(1000f, 300f), closeRearScout };
            bool snappedCompromised = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                friendlyObservers,
                closeRearNonThermals,
                snapCaptureRadius,
                illumRadius,
                out Float2 unsnappedPos);

            AssertEx.False(snappedCompromised, "Must refuse snap (return false) when +/-40 deg rotation still risks illuminating a non-thermal friendly scout.");
            AssertEx.Equal(cursorNearEnemy, unsnappedPos, "Rejected snap must leave aim position at original cursorWorldPos.");
        }

        /// <summary>
        /// Test Case 3 (Fix Round 1 — Real 900m IllumClusterController effective radius = 1000m * 0.9f):
        /// Verifies unclamped 900m flare illumination radius enforces full 990m (900m + 90m) non-thermal stealth
        /// clearance (preventing exposure in the 570m..900m band), rotates +/-40 deg around flank scouts, refuses
        /// snap when a rear scout sits 665m behind primary center, and steps back to 0.82 * R (738m) on close-range
        /// 320m frontal contacts so the enemy stays lit (< 900m) while frontal non-thermal troops stay >= 990m dark.
        /// </summary>
        public static void TrySnapBacklightFlareAim_Full900mIllumClusterRadius_Enforces990mStealthClearanceAndKeepsEnemyLit()
        {
            const float snapCaptureRadius = 320f;
            const float illumRadius = 900f; // IllumClusterController.lightRadius (1000m) * IlluminationManager.lightRadiusFrac (0.9f)
            const float safeClearance = 990f; // 900m + 90m

            Float2 enemy = new Float2(1000f, 1000f);
            Float2[] spottedEnemies = { enemy };
            Float2 cursorNearEnemy = new Float2(1050f, 940f);

            // 1. Standard 600m night engagement (observer at (1000, 400)):
            //    Primary 0-deg offset = 0.65 * 900 = 585m -> (1000, 1585).
            //    Observer distance = 1185m >= 990m (dark); enemy distance = 585m < 900m (lit).
            Float2[] standardObserver = { new Float2(1000f, 400f) };
            bool okStandard = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                standardObserver,
                standardObserver,
                snapCaptureRadius,
                illumRadius,
                out Float2 aimStandard);

            AssertEx.True(okStandard, "600m frontal engagement with 900m flare must snap cleanly.");
            AssertEx.Near(1000f, aimStandard.X, 1e-2f);
            AssertEx.Near(1585f, aimStandard.Z, 1e-2f, "900m flare primary snap must sit 585m (0.65 * 900m) behind enemy.");
            AssertEx.True(Float2.Distance(aimStandard, enemy) < illumRadius, "Enemy must sit inside 900m lit pool.");
            AssertEx.True(Float2.Distance(aimStandard, standardObserver[0]) >= safeClearance, "Observer must sit >= 990m from flare center.");

            // 2. Flank non-thermal scout in the 570m..900m danger zone (at (1680, 1900), 749.4m from primary (1000, 1585)):
            //    Must NOT accept primary (749.4m < 990m would illuminate scout!), must rotate +40 deg to WNW rear
            //    (~624.0, 1448.1) where scout is 1148.7m >= 990m away and enemy remains 585m < 900m lit.
            Float2 flankScout750 = new Float2(1680f, 1900f);
            Float2[] withFlankScout = { standardObserver[0], flankScout750 };
            bool okFlank = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                standardObserver,
                withFlankScout,
                snapCaptureRadius,
                illumRadius,
                out Float2 aimFlankRotated);

            AssertEx.True(okFlank, "900m flare must rotate 40 deg away from flank scout sitting 749m from primary center.");
            AssertEx.True(
                Float2.Distance(aimFlankRotated, flankScout750) >= safeClearance,
                $"Rotated 900m flare must keep flank scout >= 990m clear, actual={Float2.Distance(aimFlankRotated, flankScout750):F1}m.");
            AssertEx.True(Float2.Distance(aimFlankRotated, enemy) < illumRadius, "Enemy must remain inside rotated 900m flare pool.");

            // 3. Rear non-thermal scout directly behind enemy in the 570m..900m danger zone (at (1000, 2250),
            //    665m from primary (1000, 1585) and < 990m from all +/-40 deg / deep-offset candidates):
            //    Must refuse snap (return false) so the scout is never lit up.
            Float2 rearScout665 = new Float2(1000f, 2250f);
            Float2[] withRearScout = { standardObserver[0], rearScout665 };
            bool okRearBlocked = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                standardObserver,
                withRearScout,
                snapCaptureRadius,
                illumRadius,
                out Float2 aimRearBlocked);

            AssertEx.False(okRearBlocked, "Must refuse 900m flare snap when rear scout sits 665m (< 990m) behind primary flare center.");
            AssertEx.Equal(cursorNearEnemy, aimRearBlocked);

            // 4. Close-range 320m frontal contact (non-thermal observer at (1000, 680), no rear scouts):
            //    Primary 585m offset would be only 905m (< 990m) from frontal observer; deep-backlight fallback
            //    (0.82 * 900m = 738m -> (1000, 1738)) keeps enemy lit (738m < 900m) and observer dark (1058m >= 990m).
            Float2[] closeFrontalObserver = { new Float2(1000f, 680f) };
            bool okCloseFrontal = NightIllumMath.TrySnapBacklightFlareAim(
                cursorNearEnemy,
                spottedEnemies,
                closeFrontalObserver,
                closeFrontalObserver,
                snapCaptureRadius,
                illumRadius,
                out Float2 aimDeepBacklight);

            AssertEx.True(okCloseFrontal, "Close-range 320m frontal engagement must succeed via deep-backlight offset.");
            AssertEx.True(Float2.Distance(aimDeepBacklight, enemy) < illumRadius, "Enemy must remain inside 900m lit circle.");
            AssertEx.True(
                Float2.Distance(aimDeepBacklight, closeFrontalObserver[0]) >= safeClearance,
                $"Frontal non-thermal observer must remain >= 990m outside flare center, actual={Float2.Distance(aimDeepBacklight, closeFrontalObserver[0]):F1}m.");
        }

        public static void NightIllumDirector_NeverBypassesUnityObjectLifetimeWithObjectCast()
        {
            string repoRoot = FindRepoRoot();
            string[] v3RuntimeFiles =
            {
                System.IO.Path.Combine(repoRoot, "Recon", "NightIllumDirector.cs"),
                System.IO.Path.Combine(repoRoot, "Orders", "AirAssaultManager.cs"),
                System.IO.Path.Combine(repoRoot, "Orders", "ConvoySpacingManager.cs"),
                System.IO.Path.Combine(repoRoot, "Orders", "AaAmbushController.cs"),
            };
            foreach (string path in v3RuntimeFiles)
            {
                AssertEx.True(System.IO.File.Exists(path), $"Expected v3 runtime file at {path}");
                string src = System.IO.File.ReadAllText(path);
                AssertEx.False(
                    src.Contains("(object)"),
                    $"{System.IO.Path.GetFileName(path)} must never cast UnityEngine.Object to (object) for null/equality checks (bypasses m_CachedPtr destruction check).");
            }
        }

        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "RegimentsTacticalOrders.csproj")))
                    return dir;
                dir = System.IO.Path.GetDirectoryName(dir);
            }
            throw new InvalidOperationException("Could not locate RegimentsTacticalOrders repo root from test binary directory.");
        }
    }
}
