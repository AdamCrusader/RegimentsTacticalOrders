using System;
using System.Collections.Generic;
using System.IO;
using Regiments.OperationalTheater;

namespace RegimentsModSuite.Tests
{
    internal static class OperationalTheaterTests
    {
        /// <summary>
        /// Assertion 1 (Review Focus #1 — Biome Fidelity):
        /// SyncPhaseSectorWithMapDescriptor must classify the loaded ProcOpMapDescriptor name/tags into
        /// Urban, RiverCrossing, ForestHills, or OpenPlain and align the active contested 2D theater sector's
        /// biome, label, and synced descriptor so 2D theater geography and 3D map terrain never contradict.
        /// Also verifies 18-sector connected 1989 operational graphs across all 3 Cold War regions.
        /// </summary>
        public static void SyncPhaseSectorWithMapDescriptor_Aligns2DSectorBiomeToLoaded3DMap()
        {
            // Verify deterministic region selection via Math.Abs(rngSeed) % 3 across all 3 theaters.
            TheaterCampaignState fulda = TheaterGraphEngine.CreateForRun(rngSeed: 300, playerCoalition: "NATO");
            TheaterCampaignState ngp = TheaterGraphEngine.CreateForRun(rngSeed: 301, playerCoalition: "NATO");
            TheaterCampaignState hof = TheaterGraphEngine.CreateForRun(rngSeed: 302, playerCoalition: "WP");

            AssertEx.Equal(eTheaterRegion.FuldaGap, fulda.Region, "Seed % 3 == 0 must select FuldaGap.");
            AssertEx.Equal(eTheaterRegion.NorthGermanPlain, ngp.Region, "Seed % 3 == 1 must select NorthGermanPlain.");
            AssertEx.Equal(eTheaterRegion.HofCorridor, hof.Region, "Seed % 3 == 2 must select HofCorridor.");

            foreach (TheaterCampaignState campaign in new[] { fulda, ngp, hof })
            {
                AssertEx.Equal(18, campaign.Sectors.Count, $"Region {campaign.Region} must have exactly 18 sectors.");
                AssertEx.True(TheaterGraphEngine.IsGraphConnected(campaign), $"Region {campaign.Region} highway graph must be fully connected.");
                for (int i = 0; i < campaign.Sectors.Count; i++)
                {
                    TheaterSectorNode node = campaign.Sectors[i];
                    AssertEx.Equal(i, node.Id, "Sector IDs must be contiguous 0..17.");
                    AssertEx.True(node.NeighborIds.Count >= 1, $"Sector {node.Name} must have at least one highway neighbor.");
                    for (int n = 0; n < node.NeighborIds.Count; n++)
                    {
                        int neighborId = node.NeighborIds[n];
                        AssertEx.True(neighborId != node.Id, "Highway graph must not contain self-loops.");
                        AssertEx.True(
                            campaign.Sectors[neighborId].NeighborIds.Contains(node.Id),
                            $"Highway link {node.Id}->{neighborId} must be bidirectional.");
                    }
                }
            }

            // Force a known mismatch on the phase-0 contested sector, then sync with an Urban 3D map descriptor.
            TheaterSectorNode urbanSynced = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(
                fulda, phaseIndex: 0, mapDescriptorName: "Fulda_Industrial_City_North");
            AssertEx.Equal(eTheaterBiome.Urban, urbanSynced.Biome, "Industrial City map descriptor must align sector biome to Urban.");
            AssertEx.Equal("Fulda_Industrial_City_North", urbanSynced.SyncedMapDescriptor);
            AssertEx.True(urbanSynced.BiomeLabel.IndexOf("Urban", StringComparison.OrdinalIgnoreCase) >= 0, "BiomeLabel must reflect Urban.");
            AssertEx.True(urbanSynced.DisplayLabel.IndexOf("Urban", StringComparison.OrdinalIgnoreCase) >= 0, "DisplayLabel must reflect Urban.");
            AssertEx.Equal(eSectorControl.Contested, urbanSynced.Control);
            AssertEx.Equal(urbanSynced.Id, fulda.ActiveSectorId);

            // Sync phase 1 with a RiverCrossing 3D map descriptor.
            TheaterSectorNode riverSynced = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(
                fulda, phaseIndex: 1, mapDescriptorName: "Weser_Bridge_River_Crossing");
            AssertEx.Equal(eTheaterBiome.RiverCrossing, riverSynced.Biome, "Bridge/River descriptor must align sector biome to RiverCrossing.");
            AssertEx.True(riverSynced.BiomeLabel.IndexOf("River", StringComparison.OrdinalIgnoreCase) >= 0);

            // Sync phase 2 with a ForestHills 3D map descriptor.
            TheaterSectorNode forestSynced = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(
                fulda, phaseIndex: 2, mapDescriptorName: "Rhon_Forest_Highlands_Ridge");
            AssertEx.Equal(eTheaterBiome.ForestHills, forestSynced.Biome, "Forest/Ridge descriptor must align sector biome to ForestHills.");
            AssertEx.True(forestSynced.BiomeLabel.IndexOf("Forest", StringComparison.OrdinalIgnoreCase) >= 0);

            // Sync phase 3 with an OpenPlain 3D map descriptor.
            TheaterSectorNode plainSynced = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(
                fulda, phaseIndex: 3, mapDescriptorName: "Autobahn_Open_Farmland_Plain");
            AssertEx.Equal(eTheaterBiome.OpenPlain, plainSynced.Biome, "Open/Plain descriptor must align sector biome to OpenPlain.");
            AssertEx.True(plainSynced.BiomeLabel.IndexOf("Plain", StringComparison.OrdinalIgnoreCase) >= 0);

            // Re-syncing the same phase with a different descriptor overrides the previous biome cleanly.
            TheaterSectorNode resynced = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(
                fulda, phaseIndex: 0, mapDescriptorName: "Elbe_Pontoon_Canal");
            AssertEx.Equal(eTheaterBiome.RiverCrossing, resynced.Biome, "Re-syncing phase 0 must update biome to RiverCrossing.");
            AssertEx.Equal(urbanSynced.Id, resynced.Id, "Same phaseIndex must resolve the same active sector.");
        }

        /// <summary>
        /// Assertion 2 (Review Focus #2 — Anti-Snowball 1-Card Balance Cap):
        /// Even when multiple strategic advantages or penalties apply simultaneously (highway BFS encirclement +
        /// airbase superiority + SIGINT superiority), ResolveBalancedBattleModifier MUST cap to at most 1 card
        /// (MaxCards == 1, ActiveCardCount <= 1) and clamp SupplyMultiplier strictly within [0.80f, 1.20f].
        /// </summary>
        public static void ResolveBalancedBattleModifier_MultipleStrategicAdvantages_CapsToSingleModifierAndClamps80To120Percent()
        {
            AssertEx.Equal(1, SingleBattleModifier.MaxCards, "Anti-snowball cap must be strictly 1 card.");
            AssertEx.Near(0.80f, SingleBattleModifier.MinSupplyMultiplier, 1e-5f);
            AssertEx.Near(1.20f, SingleBattleModifier.MaxSupplyMultiplier, 1e-5f);

            // Case A: Player holds ALL 3 strategic advantages simultaneously on target sector 10
            // (enemy target encircled by player sectors + player owns all Airbases + player owns all SIGINT).
            TheaterCampaignState playerDominant = TheaterGraphEngine.CreateForRun(rngSeed: 700, playerCoalition: "NATO");
            int targetSectorId = 10;
            foreach (TheaterSectorNode s in playerDominant.Sectors)
            {
                if (s.Id == 17)
                {
                    s.Control = eSectorControl.Enemy; // Enemy rear hub isolated far away
                }
                else if (s.Id == targetSectorId)
                {
                    s.Control = eSectorControl.Contested;
                }
                else
                {
                    s.Control = eSectorControl.Player; // Surrounds targetSectorId + captures all airbases & SIGINT
                }
            }
            // Ensure targetSectorId has no direct neighbor that is Enemy (so enemy supply line is cut by BFS).
            foreach (int neighborId in playerDominant.Sectors[targetSectorId].NeighborIds)
                playerDominant.Sectors[neighborId].Control = eSectorControl.Player;

            SingleBattleModifier playerMod = TheaterGraphEngine.ResolveBalancedBattleModifier(playerDominant, targetSectorId);
            AssertEx.True(playerMod.EnemyEncircled, "Target sector surrounded by Player sectors must cut enemy highway supply.");
            AssertEx.False(playerMod.PlayerEncircled, "Player must remain connected to friendly SupplyHub.");
            AssertEx.True(playerMod.PlayerHasAirSuperiority, "Player controls all airbases.");
            AssertEx.True(playerMod.PlayerHasSigintAdvantage, "Player controls all SIGINT stations.");
            AssertEx.True(playerMod.QualifyingCandidatesCount >= 3, "At least 3 strategic advantages should qualify before 1-card cap.");
            AssertEx.Equal(1, playerMod.ActiveCardCount, "Must cap to at most 1 active modifier card.");
            AssertEx.Equal(eBattleModifierType.EnemyEncircled, playerMod.ModifierType, "Encirclement is highest priority.");
            AssertEx.True(
                playerMod.SupplyMultiplier >= 0.80f && playerMod.SupplyMultiplier <= 1.20f,
                $"SupplyMultiplier {playerMod.SupplyMultiplier} must stay clamped within [0.80, 1.20].");
            AssertEx.Near(1.20f, playerMod.SupplyMultiplier, 1e-5f, "Max positive modifier must never stack above 1.20x.");

            // Case B: Player is encircled AND enemy holds all Airbases AND enemy holds all SIGINT.
            // Must NEVER stack penalties below 0.80f (prevents soft-locking an encircled player).
            TheaterCampaignState enemyDominant = TheaterGraphEngine.CreateForRun(rngSeed: 701, playerCoalition: "NATO");
            int besiegedSectorId = 7;
            foreach (TheaterSectorNode s in enemyDominant.Sectors)
            {
                if (s.Id == 0)
                    s.Control = eSectorControl.Player; // Player rear hub isolated
                else if (s.Id == besiegedSectorId)
                    s.Control = eSectorControl.Contested;
                else
                    s.Control = eSectorControl.Enemy;
            }
            foreach (int neighborId in enemyDominant.Sectors[besiegedSectorId].NeighborIds)
                enemyDominant.Sectors[neighborId].Control = eSectorControl.Enemy;

            SingleBattleModifier penaltyMod = TheaterGraphEngine.ResolveBalancedBattleModifier(enemyDominant, besiegedSectorId);
            AssertEx.True(penaltyMod.PlayerEncircled, "Besieged player sector must be detected as encircled via highway BFS.");
            AssertEx.True(penaltyMod.EnemyHasAirSuperiority);
            AssertEx.True(penaltyMod.EnemyHasSigintAdvantage);
            AssertEx.True(penaltyMod.QualifyingCandidatesCount >= 3);
            AssertEx.Equal(1, penaltyMod.ActiveCardCount, "Must cap to 1 penalty card.");
            AssertEx.Equal(eBattleModifierType.EncircledSupplyCut, penaltyMod.ModifierType);
            AssertEx.Near(0.80f, penaltyMod.SupplyMultiplier, 1e-5f, "Encircled player must never be soft-locked below 0.80x.");

            // Case C: Balanced initial theater -> 0 cards, 1.00f multiplier.
            TheaterCampaignState balanced = TheaterGraphEngine.CreateForRun(rngSeed: 702, playerCoalition: "NATO");
            SingleBattleModifier neutralMod = TheaterGraphEngine.ResolveBalancedBattleModifier(balanced, balanced.ActiveSectorId);
            AssertEx.Equal(0, neutralMod.ActiveCardCount, "Symmetric initial theater should have 0 active modifier cards.");
            AssertEx.Equal(eBattleModifierType.None, neutralMod.ModifierType);
            AssertEx.Near(1.00f, neutralMod.SupplyMultiplier, 1e-5f);

            // Case D: Airbase advantage alone (no encirclement) -> FriendlyAirSuperiority (1.15f).
            TheaterCampaignState airOnly = TheaterGraphEngine.CreateForRun(rngSeed: 702, playerCoalition: "NATO");
            foreach (TheaterSectorNode s in airOnly.Sectors)
            {
                if (s.Feature == eSectorFeature.Airbase)
                    s.Control = eSectorControl.Player;
            }
            SingleBattleModifier airMod = TheaterGraphEngine.ResolveBalancedBattleModifier(airOnly, airOnly.ActiveSectorId);
            AssertEx.Equal(1, airMod.ActiveCardCount);
            AssertEx.Equal(eBattleModifierType.FriendlyAirSuperiority, airMod.ModifierType);
            AssertEx.True(airMod.SupplyMultiplier > 1.00f && airMod.SupplyMultiplier <= 1.20f);

            // Case E: SIGINT advantage alone (no encirclement, tied airbases) -> FriendlySigintAdvantage (1.10f).
            TheaterCampaignState sigintOnly = TheaterGraphEngine.CreateForRun(rngSeed: 702, playerCoalition: "NATO");
            foreach (TheaterSectorNode s in sigintOnly.Sectors)
            {
                if (s.Feature == eSectorFeature.SigintStation)
                    s.Control = eSectorControl.Player;
            }
            SingleBattleModifier sigintMod = TheaterGraphEngine.ResolveBalancedBattleModifier(sigintOnly, sigintOnly.ActiveSectorId);
            AssertEx.Equal(1, sigintMod.ActiveCardCount);
            AssertEx.Equal(eBattleModifierType.FriendlySigintAdvantage, sigintMod.ModifierType);
            AssertEx.True(sigintMod.SupplyMultiplier > 1.00f && sigintMod.SupplyMultiplier <= 1.20f);
        }

        /// <summary>
        /// Assertion 3 (Review Focus #3 — Non-Invasive Sidecar Isolation):
        /// TheaterSidecarStore persists to slot_<slotIndex>_seed_<rngSeed>.json using atomic writes, round-trips
        /// all campaign state (sectors, synced biomes, 11-nationality named commanders & citations), creates a fresh
        /// campaign when a War Paths slot is overwritten with a new rngSeed, and never touches vanilla save files.
        /// </summary>
        public static void LoadOrCreate_NewRngSeedInOverwrittenSlot_CreatesFreshCampaignAndPreservesJsonRoundTrip()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "RegimentsOperationalTheaterTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // Place a sentinel vanilla War Paths save file to prove we never touch it.
                string vanillaSavePath = Path.Combine(tempDir, "ProcOpSaveState_slot2.sav");
                const string vanillaSentinel = "VANILLA_PROCOP_SAVE_DO_NOT_TOUCH";
                File.WriteAllText(vanillaSavePath, vanillaSentinel);

                // 1. Create initial campaign in slot 2, seed 1001.
                TheaterCampaignState run1 = TheaterSidecarStore.LoadOrCreate(tempDir, slotIndex: 2, rngSeed: 1001, coalition: "NATO");
                string expectedPath1 = TheaterSidecarStore.GetSidecarPath(tempDir, slotIndex: 2, rngSeed: 1001);
                AssertEx.True(expectedPath1.EndsWith("slot_2_seed_1001.json", StringComparison.OrdinalIgnoreCase),
                    "Sidecar filename must follow slot_<slotIndex>_seed_<rngSeed>.json.");
                AssertEx.True(File.Exists(expectedPath1), "LoadOrCreate must persist the new sidecar JSON immediately.");

                // Mutate state: sync biome, change sector control, and record citations across all 11 nationalities.
                TheaterSectorNode synced = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(run1, phaseIndex: 2, mapDescriptorName: "Fulda_Bridge_River");
                synced.Control = eSectorControl.Player;
                string[] all11Nations = { "US", "FRG", "UK", "BEL", "NLD", "CAN", "FRA", "USSR", "GDR", "POL", "CSLA" };
                for (int i = 0; i < all11Nations.Length; i++)
                {
                    string nation = all11Nations[i];
                    PlatoonCommanderRecord rec = TheaterGraphEngine.RecordPlatoonCitation(
                        run1,
                        platoonKey: $"PLT_{nation}_{i}",
                        nationalityCode: nation,
                        citationText: $"Held sector against armored spearhead ({nation})",
                        battlesSurvivedDelta: 1,
                        killsDelta: 3 + i);
                    AssertEx.False(string.IsNullOrWhiteSpace(rec.CommanderName), $"Commander name must be generated for {nation}.");
                    AssertEx.Equal(nation, rec.NationalityCode);
                    AssertEx.True(rec.Citations.Count >= 1);
                }

                TheaterSidecarStore.Save(tempDir, run1);

                // Verify no leftover .tmp files exist in tempDir.
                string[] tmpFiles = Directory.GetFiles(tempDir, "*.tmp*");
                AssertEx.Equal(0, tmpFiles.Length, "Atomic sidecar save must leave zero temporary files behind.");

                // 2. Reload same (slotIndex=2, rngSeed=1001) and verify lossless JSON round-trip.
                TheaterCampaignState reloaded = TheaterSidecarStore.LoadOrCreate(tempDir, slotIndex: 2, rngSeed: 1001, coalition: "NATO");
                AssertEx.Equal(run1.SlotIndex, reloaded.SlotIndex);
                AssertEx.Equal(run1.RngSeed, reloaded.RngSeed);
                AssertEx.Equal(run1.Region, reloaded.Region);
                AssertEx.Equal(run1.PlayerCoalition, reloaded.PlayerCoalition);
                AssertEx.Equal(run1.CurrentPhaseIndex, reloaded.CurrentPhaseIndex);
                AssertEx.Equal(run1.ActiveSectorId, reloaded.ActiveSectorId);
                AssertEx.Equal(18, reloaded.Sectors.Count);
                AssertEx.Equal(eTheaterBiome.RiverCrossing, reloaded.Sectors[synced.Id].Biome);
                AssertEx.Equal("Fulda_Bridge_River", reloaded.Sectors[synced.Id].SyncedMapDescriptor);
                AssertEx.Equal(eSectorControl.Player, reloaded.Sectors[synced.Id].Control);
                AssertEx.True(reloaded.Commanders.Count >= 11, "All 11 nationality commanders must survive JSON round-trip.");
                for (int i = 0; i < all11Nations.Length; i++)
                {
                    string key = $"PLT_{all11Nations[i]}_{i}";
                    PlatoonCommanderRecord found = reloaded.FindCommander(key);
                    AssertEx.True(found != null, $"Commander {key} must survive JSON round-trip.");
                    AssertEx.Equal(3 + i, found.Kills);
                    AssertEx.True(found.Citations.Count == 1 && found.Citations[0].Contains(all11Nations[i]));
                }

                // 3. Overwrite slot 2 with a NEW rngSeed (1002): must cleanly create a fresh campaign in a distinct file.
                TheaterCampaignState run2 = TheaterSidecarStore.LoadOrCreate(tempDir, slotIndex: 2, rngSeed: 1002, coalition: "WP");
                string expectedPath2 = TheaterSidecarStore.GetSidecarPath(tempDir, slotIndex: 2, rngSeed: 1002);
                AssertEx.True(File.Exists(expectedPath2), "New rngSeed must create slot_2_seed_1002.json.");
                AssertEx.Equal(1002, run2.RngSeed);
                AssertEx.Equal("WP", run2.PlayerCoalition);
                AssertEx.True(run2.Region != run1.Region, "Adjacent seeds 1001 and 1002 must select different 1989 regions.");
                AssertEx.True(run2.FindCommander("PLT_US_0") == null, "Fresh campaign must not inherit commanders from overwritten seed.");
                AssertEx.Equal(string.Empty, run2.Sectors[synced.Id].SyncedMapDescriptor, "Fresh campaign must not inherit prior map sync.");

                // 4. Verify vanilla sentinel file is completely untouched.
                AssertEx.Equal(vanillaSentinel, File.ReadAllText(vanillaSavePath), "Vanilla War Paths save file must never be modified.");
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        /// <summary>
        /// Structural purity check: pure Core files in Regiments.OperationalTheater must use strictly System.* C#
        /// with zero UnityEngine, BepInEx, HarmonyLib, or third-party JSON dependencies.
        /// </summary>
        public static void CoreFiles_RemainPureSystemCSharp_WithZeroUnityOrThirdPartyDependencies()
        {
            string repoRoot = FindRepoRoot();
            string[] coreFiles =
            {
                Path.Combine(repoRoot, "mods", "Regiments.OperationalTheater", "Core", "TheaterGraphEngine.cs"),
                Path.Combine(repoRoot, "mods", "Regiments.OperationalTheater", "Core", "TheaterSidecarStore.cs")
            };

            foreach (string file in coreFiles)
            {
                AssertEx.True(File.Exists(file), $"Expected pure core file at {file}");
                string text = File.ReadAllText(file);
                AssertEx.False(text.Contains("using UnityEngine"), $"{Path.GetFileName(file)} must not reference UnityEngine.");
                AssertEx.False(text.Contains("using BepInEx"), $"{Path.GetFileName(file)} must not reference BepInEx.");
                AssertEx.False(text.Contains("using HarmonyLib"), $"{Path.GetFileName(file)} must not reference HarmonyLib.");
                AssertEx.False(text.Contains("Newtonsoft"), $"{Path.GetFileName(file)} must not depend on Newtonsoft.Json.");
            }
        }

        /// <summary>
        /// Runtime hygiene regression test:
        /// - Never bypass UnityEngine.Object lifetime checks with `(object)x != null` or `(object)x == null`.
        /// - Review Focus #4: TheaterMapMenuUI strictly gates Tab to active ProcOpPhaseIntroPanel / ProcOpRegimentManagerPanel.
        /// - TheaterPlugin emits startup SELF-CHECK PASS telemetry.
        /// </summary>
        public static void RuntimeFiles_NeverBypassUnityObjectLifetime_AndTabIsScopedToProcOpMenus()
        {
            string repoRoot = FindRepoRoot();
            string modRoot = Path.Combine(repoRoot, "mods", "Regiments.OperationalTheater");
            string[] runtimeFiles =
            {
                Path.Combine(modRoot, "TheaterPlugin.cs"),
                Path.Combine(modRoot, "Runtime", "TheaterBattleBridge.cs"),
                Path.Combine(modRoot, "Runtime", "TheaterMapMenuUI.cs")
            };

            foreach (string file in runtimeFiles)
            {
                AssertEx.True(File.Exists(file), $"Expected runtime file at {file}");
                string text = File.ReadAllText(file);
                AssertEx.False(
                    text.Contains("(object)"),
                    $"{Path.GetFileName(file)} must never cast UnityEngine.Object to (object) for null checks.");
            }

            string pluginText = File.ReadAllText(runtimeFiles[0]);
            AssertEx.True(pluginText.Contains("SELF-CHECK PASS"), "TheaterPlugin.cs must emit SELF-CHECK PASS telemetry.");

            string uiText = File.ReadAllText(runtimeFiles[2]);
            AssertEx.True(uiText.Contains("ProcOpPhaseIntroPanel"), "TheaterMapMenuUI.cs must gate on ProcOpPhaseIntroPanel.");
            AssertEx.True(uiText.Contains("ProcOpRegimentManagerPanel"), "TheaterMapMenuUI.cs must gate on ProcOpRegimentManagerPanel.");
            AssertEx.True(uiText.Contains("isActiveAndEnabled"), "TheaterMapMenuUI.cs must check isActiveAndEnabled.");
            AssertEx.True(uiText.Contains("IsInProcOpBattle"), "TheaterMapMenuUI.cs must block Tab/UI during 3D ProcOp battles.");
        }

        /// <summary>
        /// Fix Round 1 regression test:
        /// 1. A 0f SetSPs initialization reset must NOT consume the one-shot supply modifier; the subsequent
        ///    positive starting SP call must be scaled and then locked against double application.
        /// 2. Patch_ProcOpGameMode_Init must arm battle state in a Prefix before Init executes.
        /// 3. CompleteProcOpBattle must exit early on non-ProperFinish without mutating sector or commander citations.
        /// </summary>
        public static void FixRound1_ZeroSpGuard_InitPrefix_AndEarlyExitDoesNotAwardCitations()
        {
            // 1. Direct behavior test of TryScaleInitialSupplyValue
            bool applied = false;

            // Initial 0f reset must NOT consume the one-shot flag
            bool zeroConsumed = SingleBattleModifier.TryScaleInitialSupplyValue(0f, 1.15f, applied, out float afterZero);
            AssertEx.False(zeroConsumed, "0f initialization call must not consume one-shot supply modifier.");
            AssertEx.Near(0f, afterZero, 1e-5f);

            // Real positive starting SP (1400f) MUST scale by 1.15x -> 1610f and consume the one-shot flag
            bool firstPositiveConsumed = SingleBattleModifier.TryScaleInitialSupplyValue(1400f, 1.15f, applied, out float afterFirst);
            AssertEx.True(firstPositiveConsumed, "First positive starting SP call must apply the modifier.");
            AssertEx.Near(1610f, afterFirst, 1e-3f);
            applied = true;

            // Subsequent SetSPs call must NOT double-scale
            bool secondConsumed = SingleBattleModifier.TryScaleInitialSupplyValue(1610f, 1.15f, applied, out float afterSecond);
            AssertEx.False(secondConsumed, "One-shot guard must prevent double-scaling.");
            AssertEx.Near(1610f, afterSecond, 1e-3f);

            // Out-of-bounds multiplier must still clamp to [0.80f, 1.20f]
            bool clampedConsumed = SingleBattleModifier.TryScaleInitialSupplyValue(1000f, 2.50f, false, out float afterClamped);
            AssertEx.True(clampedConsumed);
            AssertEx.Near(1200f, afterClamped, 1e-3f, "Supply multiplier must remain clamped at 1.20x.");

            // 2 & 3. Structural verification on TheaterBattleBridge.cs
            string repoRoot = FindRepoRoot();
            string bridgePath = Path.Combine(repoRoot, "mods", "Regiments.OperationalTheater", "Runtime", "TheaterBattleBridge.cs");
            string bridgeText = File.ReadAllText(bridgePath);

            int initPatchIdx = bridgeText.IndexOf("class Patch_ProcOpGameMode_Init", StringComparison.Ordinal);
            AssertEx.True(initPatchIdx > 0, "Patch_ProcOpGameMode_Init must exist.");
            string initPatchSlice = bridgeText.Substring(initPatchIdx, Math.Min(260, bridgeText.Length - initPatchIdx));
            AssertEx.True(initPatchSlice.Contains("void Prefix("), "Patch_ProcOpGameMode_Init must arm battle state in Prefix.");

            AssertEx.True(
                bridgeText.Contains("if (endType != eSessionEndType.ProperFinish)"),
                "CompleteProcOpBattle must guard against non-ProperFinish early exits.");
            AssertEx.True(
                bridgeText.Contains("if (value <= 0f)"),
                "TryApplyBalancedSupplyModifier must guard value <= 0f before setting _supplyModifierApplied.");
        }

        private static string FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "RegimentsTacticalOrders.sln")))
                    return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new DirectoryNotFoundException("Could not locate RegimentsTacticalOrders.sln from test base directory.");
        }
    }
}
