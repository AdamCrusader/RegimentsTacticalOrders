using System;
using System.Collections.Generic;
using RegimentsTacticalOrders;

namespace RegimentsModSuite.Tests
{
    public sealed class AssertionFailedException : Exception
    {
        public AssertionFailedException(string message) : base(message) { }
    }

    public static class AssertEx
    {
        public static void True(bool condition, string message = "Expected condition to be true.")
        {
            if (!condition)
                throw new AssertionFailedException(message);
        }

        public static void False(bool condition, string message = "Expected condition to be false.")
        {
            if (condition)
                throw new AssertionFailedException(message);
        }

        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                string detail = $"Expected <{expected}>, actual <{actual}>.";
                throw new AssertionFailedException(string.IsNullOrEmpty(message) ? detail : $"{message} {detail}");
            }
        }

        public static void Near(float expected, float actual, float tolerance = 1e-4f, string message = null)
        {
            if (float.IsNaN(actual) || float.IsInfinity(actual) || Math.Abs(expected - actual) > tolerance)
            {
                string detail = $"Expected <{expected}> +/- {tolerance}, actual <{actual}>.";
                throw new AssertionFailedException(string.IsNullOrEmpty(message) ? detail : $"{message} {detail}");
            }
        }
    }

    internal static class Program
    {
        private static int Main()
        {
            var tests = new List<(string Name, Action Body)>
            {
                ("Test_AssertEx_PrimitivesAndNearTolerance", Test_AssertEx_PrimitivesAndNearTolerance),
                ("Test_Float2_ArithmeticLengthNormalizeDotAndDistance", Test_Float2_ArithmeticLengthNormalizeDotAndDistance),
                ("Test_Float2_RotateRad_OrthogonalHalfTurnAndNormPreservation", Test_Float2_RotateRad_OrthogonalHalfTurnAndNormPreservation),
                ("Test_ModHotkeyRegistry_DesignersCutHotkeys_ZeroOverlapWithVanillaSteamAndV25", Test_ModHotkeyRegistry_DesignersCutHotkeys_ZeroOverlapWithVanillaSteamAndV25),
                ("Test_ModHotkeyRegistry_FindConflicts_DetectsCollisionsAndDuplicates", Test_ModHotkeyRegistry_FindConflicts_DetectsCollisionsAndDuplicates),
                ("AirAssaultSolverTests.SolvePlan_ThreadsAroundHeloAaAndSelectsDefiladeLz", AirAssaultSolverTests.SolvePlan_ThreadsAroundHeloAaAndSelectsDefiladeLz),
                ("AirAssaultSolverTests.SolvePlan_ForestOrWaterObjective_SpiralsToClearWalkableLzOrAbortsIfIsland", AirAssaultSolverTests.SolvePlan_ForestOrWaterObjective_SpiralsToClearWalkableLzOrAbortsIfIsland),
                ("AirAssaultSolverTests.EvaluateMidFlightHotAbort_SuppressionAtOrAbove45Percent_EmergencyDropsIfWalkableNearObjectiveElseReverses", AirAssaultSolverTests.EvaluateMidFlightHotAbort_SuppressionAtOrAbove45Percent_EmergencyDropsIfWalkableNearObjectiveElseReverses),
                ("AirAssaultSolverTests.SolvePlan_SmokeEtaNearObjective_SynchronizesPreHoldSeconds", AirAssaultSolverTests.SolvePlan_SmokeEtaNearObjective_SynchronizesPreHoldSeconds),
                ("AirAssaultSolverTests.SolvePlan_UnthreatenedHighRidge_PreservesValleyNoeDetourDuringStringPulling", AirAssaultSolverTests.SolvePlan_UnthreatenedHighRidge_PreservesValleyNoeDetourDuringStringPulling),
                ("ConvoyDrillSolverTests.ComputeConvoyTrailPositions_PlacesFollowersAtExact300mArcLengthIntervals", ConvoyDrillSolverTests.ComputeConvoyTrailPositions_PlacesFollowersAtExact300mArcLengthIntervals),
                ("ConvoyDrillSolverTests.ShouldTriggerUnderFireScatter_IgnoresPassiveEnemySpotting_TriggersOnlyOnActualFireOrDamage", ConvoyDrillSolverTests.ShouldTriggerUnderFireScatter_IgnoresPassiveEnemySpotting_TriggersOnlyOnActualFireOrDamage),
                ("ConvoyDrillSolverTests.ComputeLateralScatterSlots_AlternatesLeftRightPerpendicularToThreatBearing", ConvoyDrillSolverTests.ComputeLateralScatterSlots_AlternatesLeftRightPerpendicularToThreatBearing),
                ("ConvoyDrillSolverTests.BreadcrumbAppendAndSpeedPacing_Records25mStepsAndPreventsAccordionBunching", ConvoyDrillSolverTests.BreadcrumbAppendAndSpeedPacing_Records25mStepsAndPreventsAccordionBunching),
                ("NightIllumMathTests.ComputeEffectiveSightRange_NightAndFlarePools_AttenuatesNonThermalAndRestoresWhenBacklit", NightIllumMathTests.ComputeEffectiveSightRange_NightAndFlarePools_AttenuatesNonThermalAndRestoresWhenBacklit),
                ("NightIllumMathTests.TrySnapBacklightFlareAim_Offsets200mBehindEnemyAndProtectsFriendlyNonThermalScouts", NightIllumMathTests.TrySnapBacklightFlareAim_Offsets200mBehindEnemyAndProtectsFriendlyNonThermalScouts),
                ("NightIllumMathTests.TrySnapBacklightFlareAim_Full900mIllumClusterRadius_Enforces990mStealthClearanceAndKeepsEnemyLit", NightIllumMathTests.TrySnapBacklightFlareAim_Full900mIllumClusterRadius_Enforces990mStealthClearanceAndKeepsEnemyLit),
                ("NightIllumMathTests.NightIllumDirector_NeverBypassesUnityObjectLifetimeWithObjectCast", NightIllumMathTests.NightIllumDirector_NeverBypassesUnityObjectLifetimeWithObjectCast),
                ("AaAmbushLogicTests.ShouldOpenFire_HoldsUntil78PercentNoEscapeAndReholdsBeyond105Percent", AaAmbushLogicTests.ShouldOpenFire_HoldsUntil78PercentNoEscapeAndReholdsBeyond105Percent),
                ("AaAmbushLogicTests.IsPureDedicatedAaSelection_MixedTanksAndAa_ReturnsFalse", AaAmbushLogicTests.IsPureDedicatedAaSelection_MixedTanksAndAa_ReturnsFalse),
                ("AaAmbushLogicTests.GroundSelfDefenseAndUnitClassification_ProtectsAt900mAndRejectsPintleMgTanks", AaAmbushLogicTests.GroundSelfDefenseAndUnitClassification_ProtectsAt900mAndRejectsPintleMgTanks),
                ("BlackBoxTacViewTests.SampleFrameAt_MidBattleMasksUnspottedEnemiesAndOrigins_PostBattleRevealsAll", BlackBoxTacViewTests.SampleFrameAt_MidBattleMasksUnspottedEnemiesAndOrigins_PostBattleRevealsAll),
                ("BlackBoxTacViewTests.ReadAllValidChunks_TruncatedTailBytes_RecoversAllComplete5sChunksCleanly", BlackBoxTacViewTests.ReadAllValidChunks_TruncatedTailBytes_RecoversAllComplete5sChunksCleanly),
                ("BlackBoxTacViewTests.EncodeChunk_30Minute80PlatoonBattle_CompressesUnder4MB", BlackBoxTacViewTests.EncodeChunk_30Minute80PlatoonBattle_CompressesUnder4MB),
                ("BlackBoxTacViewTests.BuildHighlightCuts_SelectsNonOverlappingPeakActionCutsUnder90Seconds", BlackBoxTacViewTests.BuildHighlightCuts_SelectsNonOverlappingPeakActionCutsUnder90Seconds),
                ("BlackBoxTacViewTests.RecorderUpdateLifecycle_PostPhaseMenuAfterUnloadSession_HoldsChunksAndNeverRestarts", BlackBoxTacViewTests.RecorderUpdateLifecycle_PostPhaseMenuAfterUnloadSession_HoldsChunksAndNeverRestarts),
                ("BlackBoxTacViewTests.TacViewReentrancyAndInjectedButtonVisibility_BlocksDoubleEnterAndSyncsWithFadeGroupAndHudHide", BlackBoxTacViewTests.TacViewReentrancyAndInjectedButtonVisibility_BlocksDoubleEnterAndSyncsWithFadeGroupAndHudHide),
                ("BlackBoxTacViewTests.RuntimeFiles_NeverBypassUnityObjectLifetimeWithObjectCast", BlackBoxTacViewTests.RuntimeFiles_NeverBypassUnityObjectLifetimeWithObjectCast),
                ("RedStormRadioNetTests.TrySubmitEvent_NonPenetratingFrontalBouncesIgnored_And25sCooldownEnforced", RedStormRadioNetTests.TrySubmitEvent_NonPenetratingFrontalBouncesIgnored_And25sCooldownEnforced),
                ("RedStormRadioNetTests.TryPopNextReady_DropsStaleMessagesOlderThan5Seconds_AndRespects4p5sSilenceGap", RedStormRadioNetTests.TryPopNextReady_DropsStaleMessagesOlderThan5Seconds_AndRespects4p5sSilenceGap),
                ("RedStormRadioNetTests.RadioDuckingCurve_MutedOrZeroVoiceVolume_NeverDucks_AndFreezesOnFocusLoss", RedStormRadioNetTests.RadioDuckingCurve_MutedOrZeroVoiceVolume_NeverDucks_AndFreezesOnFocusLoss),
                ("RedStormRadioNetTests.FormatBrevity_All11NationalitiesAndUnknownId_ProducesClippedMilitaryCallsigns", RedStormRadioNetTests.FormatBrevity_All11NationalitiesAndUnknownId_ProducesClippedMilitaryCallsigns),
                ("RedStormRadioNetTests.VoicePackCatalog_EmptyMissingAndMultiTakePacks_IndexesOnceInRamWithRoundRobinAndFallback", RedStormRadioNetTests.VoicePackCatalog_EmptyMissingAndMultiTakePacks_IndexesOnceInRamWithRoundRobinAndFallback),
                ("RedStormRadioNetTests.RadioVolumeMath_RegimentsSliderSilenceFloor_DbOffsets_And8SectorBearings", RedStormRadioNetTests.RadioVolumeMath_RegimentsSliderSilenceFloor_DbOffsets_And8SectorBearings),
                ("RedStormRadioNetTests.RuntimeFiles_NeverBypassUnityObjectLifetime_AndZeroHotLoopDiskChecks", RedStormRadioNetTests.RuntimeFiles_NeverBypassUnityObjectLifetime_AndZeroHotLoopDiskChecks),
                ("RedStormRadioNetTests.HasQueuedTier4Critical_OnlyTrueForNonExpiredTier4", RedStormRadioNetTests.HasQueuedTier4Critical_OnlyTrueForNonExpiredTier4),
                ("XoDoctrineAiTests.HandleOrderIssued_ManualPlayerOrder_DetachesImmediately", XoDoctrineAiTests.HandleOrderIssued_ManualPlayerOrder_DetachesImmediately),
                ("XoDoctrineAiTests.EvaluatePlatoon_AtgmHitOutsideCapZone_PopsSmokeAndReverses180mAwayFromThreat_AndUpdatesAnchorSoItNeverWalksBackIntoKillZone", XoDoctrineAiTests.EvaluatePlatoon_AtgmHitOutsideCapZone_PopsSmokeAndReverses180mAwayFromThreat_AndUpdatesAnchorSoItNeverWalksBackIntoKillZone),
                ("XoDoctrineAiTests.EvaluatePlatoon_SoleCapZoneHolderAbove25PercentHealth_PopsSmokeInPlaceWithoutSurrenderingZone", XoDoctrineAiTests.EvaluatePlatoon_SoleCapZoneHolderAbove25PercentHealth_PopsSmokeInPlaceWithoutSurrenderingZone),
                ("XoDoctrineAiTests.ComputeRollingBarrageAim_Keeps140mSafetyMarginAheadOfProjectedFriendlySwarm", XoDoctrineAiTests.ComputeRollingBarrageAim_Keeps140mSafetyMarginAheadOfProjectedFriendlySwarm),
                ("XoDoctrineAiTests.ShouldHoldPiecemealSwarmForSecondEchelon_StagesMassUntilThresholdOr35sTimeout", XoDoctrineAiTests.ShouldHoldPiecemealSwarmForSecondEchelon_StagesMassUntilThresholdOr35sTimeout),
                ("XoDoctrineAiTests.SelectHeliborneRaidCorridor_SkirtsKnownPlayerAaBubblesAlongOpenFlank_AndRespectsFogOfWar", XoDoctrineAiTests.SelectHeliborneRaidCorridor_SkirtsKnownPlayerAaBubblesAlongOpenFlank_AndRespectsFogOfWar),
                ("XoDoctrineAiTests.RuntimeFiles_NeverBypassUnityObjectLifetime_AndCoreFilesRemainPure", XoDoctrineAiTests.RuntimeFiles_NeverBypassUnityObjectLifetime_AndCoreFilesRemainPure),
                ("XoDoctrineAiTests.FixRound1_PerEnemyApRangeEvaluation_AndPreservedFreeRoachCount", XoDoctrineAiTests.FixRound1_PerEnemyApRangeEvaluation_AndPreservedFreeRoachCount),
                ("OperationalTheaterTests.SyncPhaseSectorWithMapDescriptor_Aligns2DSectorBiomeToLoaded3DMap", OperationalTheaterTests.SyncPhaseSectorWithMapDescriptor_Aligns2DSectorBiomeToLoaded3DMap),
                ("OperationalTheaterTests.ResolveBalancedBattleModifier_MultipleStrategicAdvantages_CapsToSingleModifierAndClamps80To120Percent", OperationalTheaterTests.ResolveBalancedBattleModifier_MultipleStrategicAdvantages_CapsToSingleModifierAndClamps80To120Percent),
                ("OperationalTheaterTests.LoadOrCreate_NewRngSeedInOverwrittenSlot_CreatesFreshCampaignAndPreservesJsonRoundTrip", OperationalTheaterTests.LoadOrCreate_NewRngSeedInOverwrittenSlot_CreatesFreshCampaignAndPreservesJsonRoundTrip),
                ("OperationalTheaterTests.CoreFiles_RemainPureSystemCSharp_WithZeroUnityOrThirdPartyDependencies", OperationalTheaterTests.CoreFiles_RemainPureSystemCSharp_WithZeroUnityOrThirdPartyDependencies),
                ("OperationalTheaterTests.RuntimeFiles_NeverBypassUnityObjectLifetime_AndTabIsScopedToProcOpMenus", OperationalTheaterTests.RuntimeFiles_NeverBypassUnityObjectLifetime_AndTabIsScopedToProcOpMenus),
                ("OperationalTheaterTests.FixRound1_ZeroSpGuard_InitPrefix_AndEarlyExitDoesNotAwardCitations", OperationalTheaterTests.FixRound1_ZeroSpGuard_InitPrefix_AndEarlyExitDoesNotAwardCitations),
            };

            int passed = 0;
            int failed = 0;

            foreach (var (name, body) in tests)
            {
                try
                {
                    body();
                    Console.WriteLine($"[PASS] {name}");
                    passed++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                    failed++;
                }
            }

            Console.WriteLine($"Summary: {passed}/{tests.Count} passed, {failed} failed.");
            return failed == 0 ? 0 : 1;
        }

        private static void Test_AssertEx_PrimitivesAndNearTolerance()
        {
            AssertEx.True(true);
            AssertEx.False(false);
            AssertEx.Equal(42, 40 + 2);
            AssertEx.Near(1.0f, 1.00005f, 1e-4f);

            bool threw = false;
            try
            {
                AssertEx.Near(1.0f, 1.01f, 1e-4f);
            }
            catch (AssertionFailedException)
            {
                threw = true;
            }
            AssertEx.True(threw, "AssertEx.Near should throw when difference exceeds tolerance.");
        }

        private static void Test_Float2_ArithmeticLengthNormalizeDotAndDistance()
        {
            var a = new Float2(1f, 2f);
            var b = new Float2(4f, 6f);

            Float2 sum = a + b;
            AssertEx.Near(5f, sum.X);
            AssertEx.Near(8f, sum.Z);

            Float2 diff = b - a;
            AssertEx.Near(3f, diff.X);
            AssertEx.Near(4f, diff.Z);
            AssertEx.Near(25f, diff.LengthSq);
            AssertEx.Near(5f, diff.Length);

            Float2 scaledRight = diff * 2f;
            Float2 scaledLeft = 2f * diff;
            AssertEx.Near(6f, scaledRight.X);
            AssertEx.Near(8f, scaledRight.Z);
            AssertEx.Equal(scaledRight, scaledLeft);

            AssertEx.Near(5f, Float2.Distance(a, b));
            AssertEx.Near(16f, Float2.Dot(a, b)); // 1*4 + 2*6 = 16

            Float2 unit = diff.Normalized();
            AssertEx.Near(0.6f, unit.X);
            AssertEx.Near(0.8f, unit.Z);
            AssertEx.Near(1f, unit.Length);

            Float2 zeroNorm = Float2.Zero.Normalized();
            AssertEx.Near(0f, zeroNorm.X);
            AssertEx.Near(0f, zeroNorm.Z);
        }

        private static void Test_Float2_RotateRad_OrthogonalHalfTurnAndNormPreservation()
        {
            var east = new Float2(1f, 0f);
            float halfPi = (float)(Math.PI * 0.5);
            float pi = (float)Math.PI;

            Float2 north = east.RotateRad(halfPi);
            AssertEx.Near(0f, north.X, 1e-5f);
            AssertEx.Near(1f, north.Z, 1e-5f);
            AssertEx.Near(0f, Float2.Dot(east, north), 1e-5f);

            Float2 west = east.RotateRad(pi);
            AssertEx.Near(-1f, west.X, 1e-5f);
            AssertEx.Near(0f, west.Z, 1e-5f);

            var v = new Float2(3f, 4f);
            Float2 rotated = v.RotateRad(0.73f);
            AssertEx.Near(v.Length, rotated.Length, 1e-4f);
            AssertEx.Near(0f, Float2.Distance(v, rotated.RotateRad(-0.73f)), 1e-4f);
        }

        private static void Test_ModHotkeyRegistry_DesignersCutHotkeys_ZeroOverlapWithVanillaSteamAndV25()
        {
            string[] expectedVanilla =
            {
                "W", "A", "S", "D", "Minus", "Plus", "LeftControl", "Mouse2", "Mouse3", "Space",
                "Z", "R", "F", "Q", "X", "V", "C", "E", "H", "T",
                "B", "LeftAlt", "I", "O", "F1"
            };
            string[] expectedV25 =
            {
                "G", "J", "Y", "K", "L", "U", "F8", "LeftBracket", "RightBracket", "Backslash", "BackQuote"
            };
            string[] expectedDesignersCut =
            {
                "N", "Semicolon", "M", "F6", "F7", "F9"
            };

            AssertEx.Equal(25, ModHotkeyRegistry.VanillaControlsSettingsKeys.Count);
            AssertEx.Equal(1, ModHotkeyRegistry.SteamReservedKeys.Count);
            AssertEx.Equal("F12", ModHotkeyRegistry.SteamReservedKeys[0]);
            AssertEx.Equal(11, ModHotkeyRegistry.ExistingV25Keys.Count);
            AssertEx.Equal(6, ModHotkeyRegistry.DesignersCutKeys.Count);
            AssertEx.Equal("F6", ModHotkeyRegistry.XoDoctrineKey);
            AssertEx.Equal("F7", ModHotkeyRegistry.BlackBoxTacViewKey);
            AssertEx.Equal("F9", ModHotkeyRegistry.RedStormRadioNetKey);
            AssertEx.Equal("Tab", ModHotkeyRegistry.OperationalTheaterMenuKey);

            var vanillaSet = new HashSet<string>(ModHotkeyRegistry.VanillaControlsSettingsKeys, StringComparer.Ordinal);
            foreach (string k in expectedVanilla)
                AssertEx.True(vanillaSet.Contains(k), $"Missing vanilla ControlsSettings key '{k}'.");

            var v25Set = new HashSet<string>(ModHotkeyRegistry.ExistingV25Keys, StringComparer.Ordinal);
            foreach (string k in expectedV25)
                AssertEx.True(v25Set.Contains(k), $"Missing existing v2.5 key '{k}'.");

            var dcSet = new HashSet<string>(ModHotkeyRegistry.DesignersCutKeys, StringComparer.Ordinal);
            AssertEx.Equal(expectedDesignersCut.Length, dcSet.Count, "Designer's Cut hotkeys must contain no duplicates.");
            foreach (string k in expectedDesignersCut)
            {
                AssertEx.True(dcSet.Contains(k), $"Missing Designer's Cut key '{k}'.");
                AssertEx.False(vanillaSet.Contains(k), $"Designer's Cut key '{k}' collides with vanilla ControlsSettings.");
                AssertEx.False(string.Equals(k, "F12", StringComparison.Ordinal), $"Designer's Cut key '{k}' collides with Steam F12.");
                AssertEx.False(v25Set.Contains(k), $"Designer's Cut key '{k}' collides with existing v2.5 hotkey.");
                AssertEx.False(ModHotkeyRegistry.IsReservedOrExistingKey(k), $"IsReservedOrExistingKey('{k}') should be false.");
            }

            AssertEx.True(ModHotkeyRegistry.ValidateDesignersCutHotkeys(out IReadOnlyList<string> conflicts));
            AssertEx.Equal(0, conflicts.Count);
        }

        private static void Test_ModHotkeyRegistry_FindConflicts_DetectsCollisionsAndDuplicates()
        {
            AssertEx.True(ModHotkeyRegistry.IsReservedOrExistingKey("W"));
            AssertEx.True(ModHotkeyRegistry.IsReservedOrExistingKey("F12"));
            AssertEx.True(ModHotkeyRegistry.IsReservedOrExistingKey("G"));

            IReadOnlyList<string> conflicts = ModHotkeyRegistry.FindConflicts(new[] { "N", "W", "F12", "G", "N" });
            AssertEx.Equal(4, conflicts.Count);
        }
    }
}
