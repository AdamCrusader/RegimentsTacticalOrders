using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using birdseye.Regiments;
using birdseye.Regiments.Audio;
using birdseye.Regiments.Commanders;
using birdseye.Regiments.GameModes;
using birdseye.Regiments.GUI.PlayerGUI;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Platoons.Damage;
using birdseye.Regiments.PostBattleReports;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.SceneManagement;
using birdseye.Regiments.Units;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.Vision;
using RegimentsAudioSettings = birdseye.Regiments.Settings.AudioSettings;

namespace Regiments.RedStormRadioNet
{
    /// <summary>
    /// FoW-safe battlefield &amp; SIGINT event translators feeding RadioTrafficScheduler + RadioAudioEngine.
    /// Zero unspotted enemy telemetry leaks; zero routine frontal-bounce spam.
    /// </summary>
    internal static class BattleCommsHooks
    {
        internal static readonly AccessTools.FieldRef<PlatoonVision, float> VisionTimeSinceNoReportsRef =
            TryCreateVisionTimeSinceNoReportsRef();

        private static AccessTools.FieldRef<PlatoonVision, float> TryCreateVisionTimeSinceNoReportsRef()
        {
            try
            {
                return AccessTools.FieldRefAccess<PlatoonVision, float>("timeSinceNoReports");
            }
            catch
            {
                return null;
            }
        }

        private static int _sigintAnnouncementScopeDepth;
        private static int _sigintWaveSequence;

        internal static void EnterSigintAnnouncementScope()
        {
            _sigintAnnouncementScopeDepth++;
        }

        internal static void ExitSigintAnnouncementScope()
        {
            if (_sigintAnnouncementScopeDepth > 0)
                _sigintAnnouncementScopeDepth--;
        }

        internal static void NotifyAnnouncerMessagePosted()
        {
            if (_sigintAnnouncementScopeDepth <= 0)
                return;

            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null)
                return;

            int natId = (int)ResolvePlayerDefaultNationality();
            int waveId = ++_sigintWaveSequence;
            // Deliberately pass empty cardinalDir so hidden enemy spawn zone coordinates are never leaked beyond vanilla SIGINT.
            RadioEventInput sigintEvt = RadioEventInput.CreateSigintWarning(
                nationalityEnumId: natId,
                cardinalDir: string.Empty,
                waveId: waveId);

            engine.SubmitRadioEvent(sigintEvt, stereoPanHint: 0f);
        }

        internal static void OnPlatoonDirectDamage(
            PlatoonDamage platoonDmg,
            ProjectileAssignment assignment,
            DirectHitData hitData,
            DamageData result)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || platoonDmg == null || result == null)
                return;

            PlatoonCore plt = platoonDmg.platoon;
            if (plt == null || !plt.isNotNull || !IsFriendlyToPlayer(plt))
                return;

            eHitDirection hitDir = eHitDirection.Frontal;
            try
            {
                hitDir = ProjectileQueries.DetermineHitDirection(plt, hitData.direction);
            }
            catch { }

            bool isFrontalHit = hitDir == eHitDirection.Frontal;
            bool didPenetrate = result.didPenetrate;
            bool isAtgm = IsAtgmDirectStrike(assignment, hitData);

            // Ignore zero-effect non-penetrating plinks; frontal non-penetrating hits pass through CreateArmorHit
            // where RadioTrafficScheduler strictly drops them (Review Focus #1).
            if (!didPenetrate && !isFrontalHit && result.damage < 0.85f && !isAtgm)
                return;

            string bearing = ResolveFoWSafeIncomingBearing(plt, assignment, hitData.direction);
            eRadioStressTier stress = EvaluatePlatoonStress(plt, bonusHigh: isAtgm || (!isFrontalHit && didPenetrate));

            RadioEventInput evt = RadioEventInput.CreateArmorHit(
                platoonId: ResolvePlatoonId(plt),
                platoonOrdinal: ResolvePlatoonOrdinal(plt),
                nationalityEnumId: (int)plt.voiceNationality,
                unitShortName: ResolveUnitShortName(plt),
                stress: stress,
                cardinalDir: bearing,
                isFrontalHit: isFrontalHit,
                didPenetrate: didPenetrate,
                isAtgm: isAtgm);

            engine.SubmitRadioEvent(evt, ComputePlatoonStereoPan(plt));
        }

        internal static void OnPlatoonAreaDamage(
            PlatoonDamage platoonDmg,
            AreaDamage areaDamage,
            Vector3 impactPoint,
            DamageData result)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || platoonDmg == null || areaDamage == null || result == null)
                return;

            // Only report substantial artillery/HE strikes, never minor splash ticks.
            if (result.damage < 2.5f)
                return;

            PlatoonCore plt = platoonDmg.platoon;
            if (plt == null || !plt.isNotNull || !IsFriendlyToPlayer(plt))
                return;

            Vector3 pos = plt.cachedPosition;
            string bearing = string.Empty;
            PlatoonCore shooter = areaDamage.assignment != null ? areaDamage.assignment.shooter : areaDamage.linkedPlatoon;
            if (shooter != null && shooter.isNotNull && IsPlatoonSpottedByPlayer(shooter))
            {
                Vector3 sp = shooter.cachedPosition;
                bearing = RadioVolumeMath.ComputeCardinalBearing(pos.x, pos.z, sp.x, sp.z);
            }

            eRadioStressTier stress = EvaluatePlatoonStress(plt, bonusHigh: result.damage >= 6.0f);
            RadioEventInput evt = RadioEventInput.CreateStateTransition(
                platoonId: ResolvePlatoonId(plt),
                platoonOrdinal: ResolvePlatoonOrdinal(plt),
                nationalityEnumId: (int)plt.voiceNationality,
                unitShortName: ResolveUnitShortName(plt),
                category: eRadioEventCategory.UnderFire,
                stress: stress,
                cardinalDir: bearing);

            engine.SubmitRadioEvent(evt, ComputePlatoonStereoPan(plt));
        }

        internal static void OnPlatoonPanicked(PlatoonSuppression suppression)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || suppression == null)
                return;

            PlatoonCore plt = suppression.platoon;
            if (plt == null || !plt.isNotNull || !IsFriendlyToPlayer(plt))
                return;

            RadioEventInput evt = RadioEventInput.CreateStateTransition(
                platoonId: ResolvePlatoonId(plt),
                platoonOrdinal: ResolvePlatoonOrdinal(plt),
                nationalityEnumId: (int)plt.voiceNationality,
                unitShortName: ResolveUnitShortName(plt),
                category: eRadioEventCategory.Panic,
                stress: eRadioStressTier.Critical);

            engine.SubmitRadioEvent(evt, ComputePlatoonStereoPan(plt));
        }

        internal static void OnPlatoonAmmoCritical(PlatoonAmmo ammo)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || ammo == null)
                return;

            PlatoonCore plt = ammo.platoon;
            if (plt == null || !plt.isNotNull || !IsFriendlyToPlayer(plt))
                return;

            RadioEventInput evt = RadioEventInput.CreateStateTransition(
                platoonId: ResolvePlatoonId(plt),
                platoonOrdinal: ResolvePlatoonOrdinal(plt),
                nationalityEnumId: (int)plt.voiceNationality,
                unitShortName: ResolveUnitShortName(plt),
                category: eRadioEventCategory.AmmoCritical,
                stress: EvaluatePlatoonStress(plt, bonusHigh: false));

            engine.SubmitRadioEvent(evt, ComputePlatoonStereoPan(plt));
        }

        internal static void OnPlatoonInitialContactTransition(PlatoonVision vision)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || vision == null)
                return;

            PlatoonCore plt = vision.platoon;
            if (plt == null || !plt.isNotNull || !IsFriendlyToPlayer(plt))
                return;

            string bearing = string.Empty;
            PlatoonSensor sensor = vision.platoonSensor;
            if (sensor != null)
            {
                List<VisibilityReport> reports = sensor.reportList;
                if (reports != null)
                {
                    Vector3 myPos = plt.cachedPosition;
                    for (int i = 0; i < reports.Count; i++)
                    {
                        VisibilityReport rep = reports[i];
                        if (rep.visibility == (eVisibility)3 || rep.visEnt == null)
                            continue;

                        PlatoonCore targetPlt = rep.visEnt.spottable as PlatoonCore;
                        if (targetPlt != null && !targetPlt.isRetreating)
                        {
                            Vector3 tp = targetPlt.cachedPosition;
                            bearing = RadioVolumeMath.ComputeCardinalBearing(myPos.x, myPos.z, tp.x, tp.z);
                            break;
                        }
                    }
                }
            }

            RadioEventInput evt = RadioEventInput.CreateStateTransition(
                platoonId: ResolvePlatoonId(plt),
                platoonOrdinal: ResolvePlatoonOrdinal(plt),
                nationalityEnumId: (int)plt.voiceNationality,
                unitShortName: ResolveUnitShortName(plt),
                category: eRadioEventCategory.InitialContact,
                stress: EvaluatePlatoonStress(plt, bonusHigh: false),
                cardinalDir: bearing);

            engine.SubmitRadioEvent(evt, ComputePlatoonStereoPan(plt));
        }

        internal static void OnUnitDeath(UnitCore unit, UnitDeathEventData uded)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || unit == null)
                return;

            PlatoonCore victimPlt = unit.platoon;
            if (victimPlt == null)
                return;

            if (IsFriendlyToPlayer(victimPlt))
            {
                // If the entire platoon just died, PlatoonDeathHandler emits Tier-4 UnitLost instead.
                bool platoonWiped = victimPlt.unitCount <= 1 || (victimPlt.health != null && victimPlt.health.isDead);
                if (platoonWiped)
                    return;

                string bearing = string.Empty;
                if (uded != null && uded.killer != null && uded.killer.isNotNull && IsPlatoonSpottedByPlayer(uded.killer))
                {
                    Vector3 vp = victimPlt.cachedPosition;
                    Vector3 kp = uded.killer.cachedPosition;
                    bearing = RadioVolumeMath.ComputeCardinalBearing(vp.x, vp.z, kp.x, kp.z);
                }

                RadioEventInput casualtyEvt = RadioEventInput.CreateStateTransition(
                    platoonId: ResolvePlatoonId(victimPlt),
                    platoonOrdinal: ResolvePlatoonOrdinal(victimPlt),
                    nationalityEnumId: (int)victimPlt.voiceNationality,
                    unitShortName: ResolveUnitShortName(victimPlt),
                    category: eRadioEventCategory.CasualtyTaken,
                    stress: EvaluatePlatoonStress(victimPlt, bonusHigh: true),
                    cardinalDir: bearing);

                engine.SubmitRadioEvent(casualtyEvt, ComputePlatoonStereoPan(victimPlt));
                return;
            }

            // Friendly killer destroying a SPOTTED enemy vehicle/squad (never confirm blind unspotted kills in FoW!).
            PlatoonCore killer = uded != null ? uded.killer : null;
            if (killer != null && killer.isNotNull && IsFriendlyToPlayer(killer) && IsPlatoonSpottedByPlayer(victimPlt))
            {
                Vector3 kp = killer.cachedPosition;
                Vector3 vp = victimPlt.cachedPosition;
                string bearing = RadioVolumeMath.ComputeCardinalBearing(kp.x, kp.z, vp.x, vp.z);

                RadioEventInput killEvt = RadioEventInput.CreateStateTransition(
                    platoonId: ResolvePlatoonId(killer),
                    platoonOrdinal: ResolvePlatoonOrdinal(killer),
                    nationalityEnumId: (int)killer.voiceNationality,
                    unitShortName: ResolveUnitShortName(killer),
                    category: eRadioEventCategory.EnemyDestroyed,
                    stress: EvaluatePlatoonStress(killer, bonusHigh: false),
                    cardinalDir: bearing);

                engine.SubmitRadioEvent(killEvt, ComputePlatoonStereoPan(killer));
            }
        }

        internal static void OnPlatoonDeath(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            RadioAudioEngine engine = RadioAudioEngine.Instance;
            if (engine == null || plt == null)
                return;

            // Only emit combat destruction (ignore Retreated, Undeployed, Service Removal).
            if (pded != null && pded.eolState != ePltEOLState.Destroyed)
                return;

            if (IsFriendlyToPlayer(plt))
            {
                string bearing = string.Empty;
                if (pded != null && pded.killer != null && pded.killer.isNotNull && IsPlatoonSpottedByPlayer(pded.killer))
                {
                    Vector3 vp = plt.cachedPosition;
                    Vector3 kp = pded.killer.cachedPosition;
                    bearing = RadioVolumeMath.ComputeCardinalBearing(vp.x, vp.z, kp.x, kp.z);
                }

                RadioEventInput lostEvt = RadioEventInput.CreateStateTransition(
                    platoonId: ResolvePlatoonId(plt),
                    platoonOrdinal: ResolvePlatoonOrdinal(plt),
                    nationalityEnumId: (int)plt.voiceNationality,
                    unitShortName: ResolveUnitShortName(plt),
                    category: eRadioEventCategory.UnitLost,
                    stress: eRadioStressTier.Critical,
                    cardinalDir: bearing);

                engine.SubmitRadioEvent(lostEvt, ComputePlatoonStereoPan(plt));
                return;
            }

            PlatoonCore killer = pded != null ? pded.killer : null;
            if (killer != null && killer.isNotNull && IsFriendlyToPlayer(killer) && IsPlatoonSpottedByPlayer(plt))
            {
                Vector3 kp = killer.cachedPosition;
                Vector3 vp = plt.cachedPosition;
                string bearing = RadioVolumeMath.ComputeCardinalBearing(kp.x, kp.z, vp.x, vp.z);

                RadioEventInput killEvt = RadioEventInput.CreateStateTransition(
                    platoonId: ResolvePlatoonId(killer),
                    platoonOrdinal: ResolvePlatoonOrdinal(killer),
                    nationalityEnumId: (int)killer.voiceNationality,
                    unitShortName: ResolveUnitShortName(killer),
                    category: eRadioEventCategory.EnemyDestroyed,
                    stress: EvaluatePlatoonStress(killer, bonusHigh: false),
                    cardinalDir: bearing);

                engine.SubmitRadioEvent(killEvt, ComputePlatoonStereoPan(killer));
            }
        }

        internal static eVoiceReportNationality ResolvePlayerDefaultNationality()
        {
            PlayerCommander player = GameQueries.activePlayer;
            if (player != null)
            {
                List<PlatoonCore> sub = player.subordinatePlatoons;
                if (sub != null)
                {
                    for (int i = 0; i < sub.Count; i++)
                    {
                        PlatoonCore p = sub[i];
                        if (p != null && p.isNotNull)
                            return p.voiceNationality;
                    }
                }

                List<TaskForce> tfs = player.taskForces;
                if (tfs != null)
                {
                    for (int i = 0; i < tfs.Count; i++)
                    {
                        TaskForce tf = tfs[i];
                        if (tf != null && tf.parameters != null)
                            return tf.parameters.voiceReportNationality;
                    }
                }
            }

            return GameQueries.IsPlayerRed
                ? eVoiceReportNationality.Soviet
                : eVoiceReportNationality.American;
        }

        private static bool IsFriendlyToPlayer(PlatoonCore plt)
        {
            if (plt == null)
                return false;
            if (plt.isPlayerPlatoon)
                return true;

            eSides playerSide = GameQueries.activePlayer != null
                ? GameQueries.activePlayer.side
                : (GameQueries.IsPlayerRed ? eSides.Red : eSides.Blue);

            return plt.side == playerSide;
        }

        private static bool IsPlatoonSpottedByPlayer(PlatoonCore plt)
        {
            if (plt == null)
                return false;
            try
            {
                return plt.IsSpotted() || plt.IsVisibleToPlr();
            }
            catch
            {
                return false;
            }
        }

        private static bool IsAtgmDirectStrike(ProjectileAssignment assignment, DirectHitData hitData)
        {
            if (assignment != null && assignment.isTargetInAir)
                return false;

            ProjectileCore proj = assignment != null ? assignment.projectile : null;
            if (proj != null)
            {
                if (proj.needsActiveGuidance || proj.movement is ProjectileMover_Guided)
                    return true;
            }

            if (hitData.isHeat && hitData.AP >= 12 && proj != null && proj.distFromSpawnToInitPos >= 800f)
                return true;

            return false;
        }

        private static string ResolveFoWSafeIncomingBearing(
            PlatoonCore targetPlt,
            ProjectileAssignment assignment,
            Quaternion hitRotation)
        {
            Vector3 targetPos = targetPlt.cachedPosition;

            // Only read shooter world coordinates if the shooter is spotted by the player!
            PlatoonCore shooter = assignment != null ? assignment.shooter : null;
            if (shooter != null && shooter.isNotNull && IsPlatoonSpottedByPlayer(shooter))
            {
                Vector3 sp = shooter.cachedPosition;
                return RadioVolumeMath.ComputeCardinalBearing(targetPos.x, targetPos.z, sp.x, sp.z);
            }

            // Otherwise derive incoming direction solely from the physical impact vector on the friendly hull (zero FoW leak).
            Vector3 shotTravel = hitRotation * Vector3.forward;
            if (shotTravel.sqrMagnitude > 0.01f)
            {
                return RadioVolumeMath.ComputeCardinalBearing(
                    0f,
                    0f,
                    -shotTravel.x * 100f,
                    -shotTravel.z * 100f);
            }

            return string.Empty;
        }

        private static eRadioStressTier EvaluatePlatoonStress(PlatoonCore plt, bool bonusHigh)
        {
            float hp = 1.0f;
            if (plt.health != null)
                hp = Mathf.Clamp01(plt.health.relativeHP);

            float supp = 0f;
            eSupressionState supState = eSupressionState.Calm;
            if (plt.suppression != null)
            {
                supp = Mathf.Clamp01(plt.suppression.relativeSuppression);
                supState = plt.suppression.currentState;
            }

            if (supState == eSupressionState.Panic || hp <= 0.30f || supp >= 0.80f)
                return eRadioStressTier.Critical;

            if (bonusHigh || supState == eSupressionState.Supressed || hp <= 0.58f || supp >= 0.45f)
                return eRadioStressTier.High;

            if (hp <= 0.85f || supp >= 0.18f)
                return eRadioStressTier.Elevated;

            return eRadioStressTier.Calm;
        }

        private static int ResolvePlatoonId(PlatoonCore plt)
        {
            int raw = plt.cachedInstanceID != 0 ? plt.cachedInstanceID : plt.GetInstanceID();
            return raw >= 0 ? (raw + 1) : (Math.Abs(raw) + 1);
        }

        private static int ResolvePlatoonOrdinal(PlatoonCore plt)
        {
            if (plt.callsignID > 0)
                return ((plt.callsignID - 1) % 6) + 1;

            int id = ResolvePlatoonId(plt);
            return ((id - 1) % 6) + 1;
        }

        private static string ResolveUnitShortName(PlatoonCore plt)
        {
            if (plt == null)
                return string.Empty;

            try
            {
                if (plt.parameters != null && !string.IsNullOrWhiteSpace(plt.parameters.displayName))
                    return plt.parameters.displayName;
            }
            catch { }

            return plt.callsign ?? string.Empty;
        }

        private static float ComputePlatoonStereoPan(PlatoonCore plt)
        {
            if (plt == null)
                return 0f;

            Camera cam = Camera.main;
            if (cam == null)
                return 0f;

            Vector3 vp = cam.WorldToViewportPoint(plt.cachedPosition);
            if (vp.z <= 0f)
                return 0f;

            float pan = (vp.x - 0.5f) * 0.20f;
            return RadioVolumeMath.ClampSubtleStereoPan(pan);
        }
    }

    // =========================================================================
    // Harmony Patches [1..16] — Combat Transitions, SIGINT, Audio Mixer & HUD
    // =========================================================================

    [HarmonyPatch(typeof(PlatoonDamage), nameof(PlatoonDamage.ReceiveDamage))]
    internal static class Patch_RadioNet_PlatoonDamage_ReceiveDamage
    {
        private static void Postfix(
            PlatoonDamage __instance,
            ProjectileAssignment assignment,
            DirectHitData hitData,
            DamageData __result)
        {
            BattleCommsHooks.OnPlatoonDirectDamage(__instance, assignment, hitData, __result);
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), nameof(PlatoonDamage.ReceiveAreaDamage))]
    internal static class Patch_RadioNet_PlatoonDamage_ReceiveAreaDamage
    {
        private static void Postfix(
            PlatoonDamage __instance,
            AreaDamage areaDamage,
            Vector3 impactPoint,
            DamageData __result)
        {
            BattleCommsHooks.OnPlatoonAreaDamage(__instance, areaDamage, impactPoint, __result);
        }
    }

    [HarmonyPatch(typeof(PlatoonSuppression), "SupressedToPanic")]
    internal static class Patch_RadioNet_PlatoonSuppression_SupressedToPanic
    {
        private static void Postfix(PlatoonSuppression __instance)
        {
            BattleCommsHooks.OnPlatoonPanicked(__instance);
        }
    }

    [HarmonyPatch(typeof(PlatoonAmmo), "OnAmmoCritical")]
    internal static class Patch_RadioNet_PlatoonAmmo_OnAmmoCritical
    {
        private static void Postfix(PlatoonAmmo __instance)
        {
            BattleCommsHooks.OnPlatoonAmmoCritical(__instance);
        }
    }

    [HarmonyPatch(typeof(PlatoonVision), "Update")]
    internal static class Patch_RadioNet_PlatoonVision_Update
    {
        private static void Prefix(PlatoonVision __instance, out bool __state)
        {
            __state = false;
            var timeRef = BattleCommsHooks.VisionTimeSinceNoReportsRef;
            if (__instance != null && __instance.hasBasicSensor && timeRef != null)
            {
                float t = timeRef(__instance);
                __state = (t + Time.deltaTime) > 30.0f;
            }
        }

        private static void Postfix(PlatoonVision __instance, bool __state)
        {
            if (!__state || __instance == null)
                return;

            var timeRef = BattleCommsHooks.VisionTimeSinceNoReportsRef;
            if (timeRef == null)
                return;

            float after = timeRef(__instance);
            if (after == 0f)
            {
                BattleCommsHooks.OnPlatoonInitialContactTransition(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(KillReporter), "UnitDeathHandler")]
    internal static class Patch_RadioNet_KillReporter_UnitDeathHandler
    {
        private static void Postfix(UnitCore unit, UnitDeathEventData uded)
        {
            BattleCommsHooks.OnUnitDeath(unit, uded);
        }
    }

    [HarmonyPatch(typeof(KillReporter), "PlatoonDeathHandler")]
    internal static class Patch_RadioNet_KillReporter_PlatoonDeathHandler
    {
        private static void Postfix(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            BattleCommsHooks.OnPlatoonDeath(plt, pded);
        }
    }

    [HarmonyPatch(typeof(ProcOpSIGINTManager), "PreciseWarning")]
    internal static class Patch_RadioNet_ProcOpSIGINTManager_PreciseWarning
    {
        private static void Prefix()
        {
            BattleCommsHooks.EnterSigintAnnouncementScope();
        }

        private static Exception Finalizer(Exception __exception)
        {
            BattleCommsHooks.ExitSigintAnnouncementScope();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ProcOpSIGINTManager), "FuzzyWarning")]
    internal static class Patch_RadioNet_ProcOpSIGINTManager_FuzzyWarning
    {
        private static void Prefix()
        {
            BattleCommsHooks.EnterSigintAnnouncementScope();
        }

        private static Exception Finalizer(Exception __exception)
        {
            BattleCommsHooks.ExitSigintAnnouncementScope();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(AtkCounterAttackManager), "LaunchCounterAttack")]
    internal static class Patch_RadioNet_AtkCounterAttackManager_LaunchCounterAttack
    {
        private static void Prefix()
        {
            BattleCommsHooks.EnterSigintAnnouncementScope();
        }

        private static Exception Finalizer(Exception __exception)
        {
            BattleCommsHooks.ExitSigintAnnouncementScope();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(AnnouncerPanel), nameof(AnnouncerPanel.AddMessage), new[] { typeof(eAnnouncementType), typeof(Color), typeof(string[]) })]
    internal static class Patch_RadioNet_AnnouncerPanel_AddMessage
    {
        private static void Postfix()
        {
            BattleCommsHooks.NotifyAnnouncerMessagePosted();
        }
    }

    [HarmonyPatch(typeof(ReportsManagerBase), nameof(ReportsManagerBase.AddVoiceReport), new[] { typeof(VoiceReport) })]
    internal static class Patch_RadioNet_ReportsManagerBase_AddVoiceReport
    {
        private static bool Prefix(ReportsManagerBase __instance)
        {
            if (__instance is VoiceReportsManager
                && RadioAudioEngine.Instance != null
                && RadioAudioEngine.Instance.ShouldSuppressVanillaUnitBark())
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(AudioVolumeManager), nameof(AudioVolumeManager.UpdateAudioMixer), new[] { typeof(RegimentsAudioSettings) })]
    internal static class Patch_RadioNet_AudioVolumeManager_UpdateAudioMixer
    {
        private static void Postfix(AudioVolumeManager __instance, RegimentsAudioSettings settings)
        {
            RadioAudioEngine.Instance?.OnVanillaAudioMixerUpdated(__instance, settings);
        }
    }

    [HarmonyPatch(typeof(ToggleGUIUserAction), nameof(ToggleGUIUserAction.ApplyMode), new[] { typeof(ToggleGUIUserAction.eGUIToggleModes) })]
    internal static class Patch_RadioNet_ToggleGUIUserAction_ApplyMode
    {
        private static void Postfix(ToggleGUIUserAction.eGUIToggleModes mode)
        {
            RadioAudioEngine.Instance?.OnGuiToggleModeChanged(mode);
        }
    }

    [HarmonyPatch(typeof(MapLoadingController), nameof(MapLoadingController.UnloadActiveScene))]
    internal static class Patch_RadioNet_MapLoadingController_UnloadActiveScene
    {
        private static void Prefix()
        {
            RadioAudioEngine.Instance?.OnSceneUnloadOrEnd();
        }
    }

    [HarmonyPatch(typeof(GameController), nameof(GameController.UnloadSession))]
    internal static class Patch_RadioNet_GameController_UnloadSession
    {
        private static void Prefix()
        {
            RadioAudioEngine.Instance?.OnSceneUnloadOrEnd();
        }
    }
}
