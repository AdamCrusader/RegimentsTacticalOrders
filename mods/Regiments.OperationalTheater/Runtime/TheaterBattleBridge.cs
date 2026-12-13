using System;
using System.Collections.Generic;
using System.Text;
using birdseye.Regiments;
using birdseye.Regiments.Commanders;
using birdseye.Regiments.GameModes;
using birdseye.Regiments.Menu.GUI.CampaignMenu;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.PostBattleReports;
using birdseye.Regiments.SaveStates;
using birdseye.Regiments.SceneManagement;
using HarmonyLib;
using UnityEngine;

namespace Regiments.OperationalTheater
{
    /// <summary>
    /// Bridges vanilla War Paths (ProcOp) menu panels, save slots, battle start/end, supply points,
    /// event cards, and kill reports to the pure TheaterGraphEngine + TheaterSidecarStore without ever
    /// mutating vanilla ProcOpSaveState serialized fields.
    /// </summary>
    public sealed class TheaterBattleBridge : MonoBehaviour
    {
        public static TheaterBattleBridge Instance { get; private set; }

        public static TheaterCampaignState CurrentCampaign { get; private set; }
        public static SingleBattleModifier ActiveModifier { get; private set; }
        public static bool IsInProcOpBattle { get; private set; }
        public static string LastOutcomeSummary { get; private set; } = string.Empty;

        private static eSides _playerSide = eSides.Blue;
        private static bool _supplyModifierApplied;
        private static readonly Dictionary<string, PlatoonBattleTally> _battleTallies =
            new Dictionary<string, PlatoonBattleTally>(StringComparer.OrdinalIgnoreCase);

        private sealed class PlatoonBattleTally
        {
            public string NationalityCode;
            public int Kills;
        }

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        internal static void SyncFromMenuSlot(
            ProcOpSaveSlotRecord slotRecord,
            ProcOpPhaseSaveState phaseSave,
            int phaseID)
        {
            try
            {
                if (slotRecord == null || slotRecord.procOpSave == null)
                    return;

                int slotIndex = (int)slotRecord.saveSlot + 1;
                int rngSeed = slotRecord.procOpSave.rngSeed;
                string coalition = ResolveCoalitionString(slotRecord.runData);
                int effectivePhase = phaseID >= 0 ? phaseID : slotRecord.procOpSave.phaseProgress;

                TheaterCampaignState state = TheaterSidecarStore.LoadOrCreate(
                    TheaterPlugin.SidecarDirectory,
                    slotIndex,
                    rngSeed,
                    coalition);

                ProcOpPhaseSaveState effectivePhaseSave = phaseSave ?? TryResolvePhaseSave(slotRecord, effectivePhase);
                string mapDescriptorHint = ExtractMapDescriptorHint(effectivePhaseSave);
                if (!string.IsNullOrEmpty(mapDescriptorHint))
                {
                    TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(state, effectivePhase, mapDescriptorHint);
                }
                else
                {
                    state.CurrentPhaseIndex = effectivePhase < 0 ? 0 : effectivePhase;
                }

                SingleBattleModifier modifier = TheaterGraphEngine.ResolveBalancedBattleModifier(state, state.ActiveSectorId);
                CurrentCampaign = state;
                ActiveModifier = modifier;

                TheaterSidecarStore.Save(TheaterPlugin.SidecarDirectory, state);
                TheaterPlugin.DebugLog(
                    $"Menu sync slot={slotIndex} seed={rngSeed} region={state.Region} phase={effectivePhase} " +
                    $"sector={state.ActiveSectorId} map='{mapDescriptorHint}' mod={modifier.ModifierType} ({modifier.SupplyMultiplier:0.00}x)");
            }
            catch (Exception ex)
            {
                TheaterPlugin.Log?.LogWarning($"[{TheaterPlugin.PluginName}] Menu sync warning: {ex.Message}");
            }
        }

        internal static void BeginProcOpBattle(ProcOpGameModeSetup setup)
        {
            try
            {
                IsInProcOpBattle = true;
                _supplyModifierApplied = false;
                _battleTallies.Clear();

                if (setup == null || setup.procOpSave == null)
                    return;

                int slotIndex = (int)setup.saveSlotToUse + 1;
                int rngSeed = setup.procOpSave.rngSeed;
                string coalition = ResolveCoalitionString(setup.procOpSave.runData);
                _playerSide = setup.procOpSave.runData != null ? setup.procOpSave.runData.side : eSides.Blue;

                TheaterCampaignState state = TheaterSidecarStore.LoadOrCreate(
                    TheaterPlugin.SidecarDirectory,
                    slotIndex,
                    rngSeed,
                    coalition);

                string mapDescriptorHint = ExtractMapDescriptorHint(setup.phaseSave);
                TheaterSectorNode sector = TheaterGraphEngine.SyncPhaseSectorWithMapDescriptor(
                    state,
                    setup.phaseID,
                    mapDescriptorHint);

                SingleBattleModifier modifier = TheaterGraphEngine.ResolveBalancedBattleModifier(state, sector.Id);

                CurrentCampaign = state;
                ActiveModifier = modifier;
                TheaterSidecarStore.Save(TheaterPlugin.SidecarDirectory, state);

                TheaterPlugin.Log?.LogInfo(
                    $"[{TheaterPlugin.PluginName}] ProcOp battle started: {state.RegionTitle} | Sector '{sector.DisplayLabel}' " +
                    $"| Modifier: {modifier.Title} ({modifier.SupplyMultiplier:0.00}x, cards={modifier.ActiveCardCount})");
            }
            catch (Exception ex)
            {
                TheaterPlugin.Log?.LogWarning($"[{TheaterPlugin.PluginName}] BeginProcOpBattle warning: {ex.Message}");
            }
        }

        internal static void TryApplyBalancedSupplyModifier(SupplyPointsController controller, ref float value)
        {
            if (!IsInProcOpBattle || _supplyModifierApplied || ActiveModifier == null)
                return;
            if (TheaterPlugin.ApplyBattleModifiers != null && !TheaterPlugin.ApplyBattleModifiers.Value)
                return;
            if (controller == null)
                return;

            Commander cmdr = controller.commander;
            if (cmdr == null || cmdr.side != _playerSide)
                return;

            // Do not consume the one-shot modifier on a 0f initialization reset before real starting SP is set.
            if (value <= 0f)
                return;

            float original = value;
            if (!SingleBattleModifier.TryScaleInitialSupplyValue(original, ActiveModifier.SupplyMultiplier, _supplyModifierApplied, out float scaled))
                return;

            if (Mathf.Abs(scaled - original) > 0.001f)
            {
                value = scaled;
                float mult = SingleBattleModifier.ClampSupply(ActiveModifier.SupplyMultiplier);
                TheaterPlugin.Log?.LogInfo(
                    $"[{TheaterPlugin.PluginName}] Applied 1-card battle modifier '{ActiveModifier.Title}' " +
                    $"({mult:0.00}x): initial SP {original:0.#} -> {value:0.#}");
            }

            _supplyModifierApplied = true;
        }

        internal static void RecordBattleUnitKill(UnitDeathEventData uded)
        {
            if (!IsInProcOpBattle || uded == null)
                return;

            PlatoonCore killer = uded.killer;
            if (killer == null || !killer.isPlayerPlatoon)
                return;

            string key = !string.IsNullOrWhiteSpace(killer.callsign)
                ? killer.callsign.Trim()
                : $"PLT-{killer.callsignID}";
            string nation = MapNationalityCode(killer.voiceNationality);

            if (!_battleTallies.TryGetValue(key, out PlatoonBattleTally tally))
            {
                tally = new PlatoonBattleTally { NationalityCode = nation, Kills = 0 };
                _battleTallies[key] = tally;
            }
            tally.Kills++;
        }

        internal static void CompleteProcOpBattle(ProcOpGameMode mode, eSessionEndType endType)
        {
            try
            {
                if (!IsInProcOpBattle || CurrentCampaign == null)
                    return;

                // Aborted or restarted battles must never mutate sector ownership or award BattlesSurvived/kills.
                if (endType != eSessionEndType.ProperFinish)
                {
                    TheaterPlugin.DebugLog(
                        $"ProcOp battle ended early ({endType}); discarding provisional tallies without mutating theater state.");
                    EndProcOpBattleSession();
                    return;
                }

                TheaterCampaignState state = CurrentCampaign;
                int sectorId = state.ActiveSectorId;
                if (sectorId < 0 || sectorId >= state.Sectors.Count)
                    sectorId = 0;

                TheaterSectorNode sector = state.Sectors[sectorId];
                eSides winningSide = eSides.White;
                eGameResult gameResult = eGameResult.Draw;
                if (mode != null)
                {
                    mode.GetOutcome(out winningSide, out gameResult);
                }

                bool playerWon = winningSide == _playerSide && gameResult != eGameResult.Draw;
                bool enemyWon = winningSide != _playerSide && winningSide != eSides.White && gameResult != eGameResult.Draw;

                if (playerWon)
                {
                    sector.Control = eSectorControl.Player;
                    LastOutcomeSummary = $"Victory at {sector.Name} ({gameResult})";
                }
                else if (enemyWon)
                {
                    sector.Control = eSectorControl.Enemy;
                    LastOutcomeSummary = $"Setback at {sector.Name} ({gameResult})";
                }
                else
                {
                    sector.Control = eSectorControl.Contested;
                    LastOutcomeSummary = $"Contested action at {sector.Name}";
                }

                string citation = $"{LastOutcomeSummary} [Phase {state.CurrentPhaseIndex + 1}]";
                foreach (KeyValuePair<string, PlatoonBattleTally> kv in _battleTallies)
                {
                    TheaterGraphEngine.RecordPlatoonCitation(
                        state,
                        kv.Key,
                        kv.Value.NationalityCode,
                        citation,
                        battlesSurvivedDelta: 1,
                        killsDelta: kv.Value.Kills);
                }

                // Ensure at least one Task Force HQ citation exists when a proper phase finishes cleanly.
                if (_battleTallies.Count == 0)
                {
                    string hqNation = string.Equals(state.PlayerCoalition, "WP", StringComparison.OrdinalIgnoreCase) ? "USSR" : "US";
                    TheaterGraphEngine.RecordPlatoonCitation(
                        state,
                        "TF-HQ",
                        hqNation,
                        citation,
                        battlesSurvivedDelta: 1,
                        killsDelta: 0);
                }

                ActiveModifier = TheaterGraphEngine.ResolveBalancedBattleModifier(state, sectorId);
                TheaterSidecarStore.Save(TheaterPlugin.SidecarDirectory, state);

                TheaterPlugin.Log?.LogInfo(
                    $"[{TheaterPlugin.PluginName}] Recorded post-battle theater state: {LastOutcomeSummary}, " +
                    $"commanders={state.Commanders.Count}");
            }
            catch (Exception ex)
            {
                TheaterPlugin.Log?.LogWarning($"[{TheaterPlugin.PluginName}] CompleteProcOpBattle warning: {ex.Message}");
            }
        }

        internal static void EndProcOpBattleSession()
        {
            IsInProcOpBattle = false;
            _supplyModifierApplied = false;
            _battleTallies.Clear();
        }

        internal static void FlushActiveSidecar()
        {
            try
            {
                if (CurrentCampaign != null)
                {
                    TheaterSidecarStore.Save(TheaterPlugin.SidecarDirectory, CurrentCampaign);
                }
            }
            catch (Exception ex)
            {
                TheaterPlugin.Log?.LogWarning($"[{TheaterPlugin.PluginName}] Sidecar flush warning: {ex.Message}");
            }
        }

        private static string ResolveCoalitionString(ProcOpRunDataSaveState runData)
        {
            if (runData != null && runData.side == eSides.Red)
                return "WP";
            return "NATO";
        }

        private static ProcOpPhaseSaveState TryResolvePhaseSave(ProcOpSaveSlotRecord slotRecord, int phaseID)
        {
            if (slotRecord == null)
                return null;

            if (slotRecord.adjPhaseSaves != null && phaseID >= 0 && phaseID < slotRecord.adjPhaseSaves.Count && slotRecord.adjPhaseSaves[phaseID] != null)
                return slotRecord.adjPhaseSaves[phaseID];

            if (slotRecord.srcPhaseSaves != null && phaseID >= 0 && phaseID < slotRecord.srcPhaseSaves.Count && slotRecord.srcPhaseSaves[phaseID] != null)
                return slotRecord.srcPhaseSaves[phaseID];

            if (slotRecord.finalSave != null)
                return slotRecord.finalSave;

            return null;
        }

        private static string ExtractMapDescriptorHint(ProcOpPhaseSaveState phaseSave)
        {
            if (phaseSave == null)
                return string.Empty;

            try
            {
                ProcOpMapDescriptor poMap = phaseSave.GetPOMapDesc();
                if (poMap == null)
                    return string.Empty;

                var sb = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(poMap.name))
                    sb.Append(poMap.name);

                MapDescriptor md = poMap.mapDesc;
                if (md != null)
                {
                    if (!string.IsNullOrWhiteSpace(md.internalName))
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(md.internalName);
                    }
                    if (!string.IsNullOrWhiteSpace(md.nameLocID))
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(md.nameLocID);
                    }
                    if (!string.IsNullOrWhiteSpace(md.terrainHintLocID))
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(md.terrainHintLocID);
                    }
                    if (!string.IsNullOrWhiteSpace(md.designersHint))
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(md.designersHint);
                    }
                }

                return sb.ToString().Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        internal static string MapNationalityCode(eVoiceReportNationality nat)
        {
            switch (nat)
            {
                case eVoiceReportNationality.American: return "US";
                case eVoiceReportNationality.German: return "FRG";
                case eVoiceReportNationality.British: return "UK";
                case eVoiceReportNationality.Belgian: return "BEL";
                case eVoiceReportNationality.Dutch: return "NLD";
                case eVoiceReportNationality.Canadian: return "CAN";
                case eVoiceReportNationality.French: return "FRA";
                case eVoiceReportNationality.Soviet: return "USSR";
                case eVoiceReportNationality.EGerman: return "GDR";
                case eVoiceReportNationality.Polish: return "POL";
                case eVoiceReportNationality.Czech: return "CSLA";
                default: return "US";
            }
        }
    }

    // -------------------------------------------------------------------------
    // Verified Harmony Patches (10 hooks total, matching ExpectedHarmonyHookCount)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(ProcOpPhaseIntroPanel), nameof(ProcOpPhaseIntroPanel.Init))]
    internal static class Patch_ProcOpPhaseIntroPanel_Init
    {
        private static void Postfix(ProcOpSaveSlotRecord slotRecord, int phaseID)
        {
            TheaterBattleBridge.SyncFromMenuSlot(slotRecord, null, phaseID);
        }
    }

    [HarmonyPatch(typeof(ProcOpRegimentManagerPanel), nameof(ProcOpRegimentManagerPanel.Init))]
    internal static class Patch_ProcOpRegimentManagerPanel_Init
    {
        private static void Postfix(ProcOpSaveSlotRecord slotRecord, ProcOpPhaseSaveState phaseSave, int phaseID)
        {
            TheaterBattleBridge.SyncFromMenuSlot(slotRecord, phaseSave, phaseID);
        }
    }

    [HarmonyPatch(typeof(ProcOpResults), nameof(ProcOpResults.Init))]
    internal static class Patch_ProcOpResults_Init
    {
        private static void Postfix(ProcOpSaveSlotRecord slotRecord)
        {
            if (slotRecord != null && slotRecord.procOpSave != null)
            {
                TheaterBattleBridge.SyncFromMenuSlot(slotRecord, slotRecord.finalSave, slotRecord.procOpSave.phaseProgress);
            }
        }
    }

    [HarmonyPatch(typeof(ProcOpSaveManager), nameof(ProcOpSaveManager.SaveWFState))]
    internal static class Patch_ProcOpSaveManager_SaveWFState
    {
        private static void Postfix()
        {
            TheaterBattleBridge.FlushActiveSidecar();
        }
    }

    [HarmonyPatch(typeof(ProcOpGameMode), nameof(ProcOpGameMode.Init))]
    internal static class Patch_ProcOpGameMode_Init
    {
        private static void Prefix(ProcOpGameModeSetup gmSetup)
        {
            TheaterBattleBridge.BeginProcOpBattle(gmSetup);
        }
    }

    [HarmonyPatch(typeof(ProcOpGameMode), nameof(ProcOpGameMode.OnSessionEnd))]
    internal static class Patch_ProcOpGameMode_OnSessionEnd
    {
        private static void Prefix(ProcOpGameMode __instance, eSessionEndType endType)
        {
            TheaterBattleBridge.CompleteProcOpBattle(__instance, endType);
        }
    }

    [HarmonyPatch(typeof(ProcOpGameMode), nameof(ProcOpGameMode.OnSessionUnloading))]
    internal static class Patch_ProcOpGameMode_OnSessionUnloading
    {
        private static void Postfix()
        {
            TheaterBattleBridge.EndProcOpBattleSession();
        }
    }

    [HarmonyPatch(typeof(SupplyPointsController), nameof(SupplyPointsController.SetSPs))]
    internal static class Patch_SupplyPointsController_SetSPs
    {
        private static void Prefix(SupplyPointsController __instance, ref float value)
        {
            TheaterBattleBridge.TryApplyBalancedSupplyModifier(__instance, ref value);
        }
    }

    [HarmonyPatch(typeof(EventCardExecutor), nameof(EventCardExecutor.Play))]
    internal static class Patch_EventCardExecutor_Play
    {
        private static void Postfix()
        {
            if (TheaterBattleBridge.IsInProcOpBattle && TheaterBattleBridge.ActiveModifier != null)
            {
                TheaterPlugin.DebugLog(
                    $"EventCardExecutor.Play active theater modifier: {TheaterBattleBridge.ActiveModifier.Title} " +
                    $"({TheaterBattleBridge.ActiveModifier.SupplyMultiplier:0.00}x)");
            }
        }
    }

    [HarmonyPatch(typeof(KillReporter), "UnitDeathHandler")]
    internal static class Patch_KillReporter_UnitDeathHandler
    {
        private static void Postfix(UnitDeathEventData uded)
        {
            TheaterBattleBridge.RecordBattleUnitKill(uded);
        }
    }
}
