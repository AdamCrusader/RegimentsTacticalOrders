using System;
using System.Collections.Generic;
using System.Reflection;
using birdseye;
using birdseye.Regiments;
using birdseye.Regiments.AI.Roach;
using birdseye.Regiments.AI.Skitter;
using birdseye.Regiments.AI.Swarm;
using birdseye.Regiments.Commanders;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.TacAids;
using birdseye.Regiments.Zones;
using HarmonyLib;
using RegimentsTacticalOrders;
using UnityEngine;

namespace Regiments.XODoctrineAI
{
    /// <summary>
    /// Runtime Harmony hooks wiring <see cref="EnemyDoctrinePlanner"/> into enemy <c>SkitterAI</c>:
    /// 1. Anti-trickle 2nd-echelon mass staging (<c>SkitterSwarmOrganizer.TryFormCombatSwarm</c>).
    /// 2. Friendly-safe rolling HE &amp; smoke curtain barrages (<c>SkitterAI.OnFireMissionLoop</c>,
    ///    <c>FireMissionLoopStep.ComputeTargetLead</c>, <c>StrikeTargeter.GetTargetingProposal</c>).
    /// 3. Strict Fog-of-War-fair heliborne flank raids skirting ONLY enemy-spotted player AA bubbles
    ///    (<c>SkitterSwarmOrganizer.TryFormHeloSwarm</c>, <c>RoachHeloSupportLoop.ConsiderPosition</c>,
    ///    <c>RoachHeloIdleLoop.OnStart</c>).
    /// </summary>
    internal static class SkitterDoctrinePatches
    {
        private static readonly FieldInfo FiFireMissionEmittingRoach =
            typeof(FireMissionLoopStep).GetField("emittingRoach", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo FiFireMissionEngagementRadius =
            typeof(FireMissionLoopStep).GetField("engagementZoneRadius", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo FiFireMissionProjectile =
            typeof(FireMissionLoopStep).GetField("projectileToUse", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo FiTaTargeterSkitter =
            typeof(TATargeterBase).GetField("skitter", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo FiRoachLoopRoach =
            typeof(RoachLoopBase).GetField("roach", BindingFlags.Instance | BindingFlags.NonPublic);

        private const float MaxAssistingSwarmDistanceMeters = 1900f;
        private const float EstimatedAssaultAdvanceSpeedMps = 9.5f;
        private const float HeliborneRaidCooldownSeconds = 42.0f;

        private static readonly Dictionary<int, float> StagingWaitStartBySkitterId = new Dictionary<int, float>(8);
        private static readonly Dictionary<int, float> NextHeloRaidAllowedByPlatoonId = new Dictionary<int, float>(16);

        internal static void ResetSessionState()
        {
            StagingWaitStartBySkitterId.Clear();
            NextHeloRaidAllowedByPlatoonId.Clear();
        }

        internal static void NotifyPlatoonRemoved(PlatoonCore plt)
        {
            if (plt == null)
                return;

            int id = FlankScreenController.ResolvePlatoonId(plt);
            NextHeloRaidAllowedByPlatoonId.Remove(id);
        }

        internal static bool TryGetActiveDoctrineForSkitter(SkitterAI skitter, out DoctrineProfileConfig cfg)
        {
            cfg = EnemyDoctrinePlanner.GetProfileConfig(eDoctrineProfile.Vanilla);
            if (skitter == null || !IsEnemySkitter(skitter))
                return false;

            eDoctrineProfile profile = XoPlugin.GetActiveDoctrineProfile();
            if (profile == eDoctrineProfile.Vanilla)
                return false;

            cfg = EnemyDoctrinePlanner.GetProfileConfig(profile);
            return true;
        }

        private static bool IsEnemySkitter(SkitterAI skitter)
        {
            if (skitter == null)
                return false;

            eSides playerSide = GameQueries.activePlayer != null
                ? GameQueries.activePlayer.side
                : (GameQueries.IsPlayerRed ? eSides.Red : eSides.Blue);

            return skitter.side != playerSide;
        }

        /// <summary>
        /// Strict Fog-of-War check from the enemy AI's perspective:
        /// In Regiments' 2-sided vision system, <c>PlatoonCore.SetVisibility(sensorSide, visibility)</c> activates
        /// <c>spottedStatus</c> (<c>IsSpotted()</c>) ONLY when <c>sensorSide != target.side</c> has active line-of-sight.
        /// Never reads unspotted player <c>PlatoonCore</c> positions!
        /// </summary>
        internal static bool IsPlayerPlatoonSpottedByEnemySide(PlatoonCore playerPlt, eSides enemySide)
        {
            if (!FlankScreenController.IsLivePlatoon(playerPlt) || playerPlt.side == enemySide)
                return false;

            try
            {
                return playerPlt.IsSpotted();
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPlayerAaPlatoon(PlatoonCore plt)
        {
            if (plt == null || plt.parameters == null)
                return false;

            return plt.parameters.isAA || plt.parameters.isHeavyAA || plt.parameters.isSAM;
        }

        internal static bool OnBeforeTryFormCombatSwarm(
            SkitterSwarmOrganizer organizer,
            ref int freeRoachCount,
            ref int maxRoachCount)
        {
            if (organizer == null || !TryGetActiveDoctrineForSkitter(organizer.skitter, out DoctrineProfileConfig cfg))
                return true;

            List<RoachAI> subRoaches = organizer.roachLister != null ? organizer.roachLister.subordinateRoaches : null;
            if (subRoaches == null)
                return true;

            int readyCombatRoaches = 0;
            for (int i = 0; i < subRoaches.Count; i++)
            {
                RoachAI roach = subRoaches[i];
                if (roach != null && RoachUtils.IsFreeRoach(roach) && RoachUtils.IsCombatRoach(roach))
                {
                    readyCombatRoaches++;
                }
            }

            freeRoachCount = readyCombatRoaches;
            int skitterKey = organizer.skitter.GetInstanceID();

            if (readyCombatRoaches <= 0)
            {
                StagingWaitStartBySkitterId.Remove(skitterKey);
                return true;
            }

            float now = Time.time;
            if (!StagingWaitStartBySkitterId.TryGetValue(skitterKey, out float waitStart))
            {
                waitStart = now;
                StagingWaitStartBySkitterId[skitterKey] = waitStart;
            }

            float waitElapsed = Mathf.Max(0f, now - waitStart);
            if (EnemyDoctrinePlanner.ShouldHoldPiecemealSwarmForSecondEchelon(
                readyCombatPlatoons: readyCombatRoaches,
                minBreakthroughMass: cfg.MinBreakthroughMass,
                waitElapsedSec: waitElapsed,
                maxAssembleWaitSec: cfg.MaxAssembleWaitSeconds))
            {
                XoPlugin.DebugLog(
                    $"[{cfg.DisplayName}] Holding {readyCombatRoaches}/{cfg.MinBreakthroughMass} staged combat platoons for 2nd echelon ({waitElapsed:0.0}s/{cfg.MaxAssembleWaitSeconds:0}s).");
                return false;
            }

            StagingWaitStartBySkitterId.Remove(skitterKey);
            if (maxRoachCount < cfg.MinBreakthroughMass + 1)
            {
                maxRoachCount = cfg.MinBreakthroughMass + 1;
            }

            return true;
        }

        internal static void OnAfterFireMissionLoop(SkitterAI skitter)
        {
            if (!TryGetActiveDoctrineForSkitter(skitter, out DoctrineProfileConfig cfg) || !cfg.EnableRollingBarrage)
                return;

            MBTimer timer = skitter.artyDistributionTimer;
            if (timer == null || timer.isDone || timer.timeLeft <= 12f)
                return;

            // Coordinate multi-battery rolling barrages ahead of active breakthrough swarms.
            if (!HasActiveAdvancingCombatSwarm(skitter))
                return;

            float cadenceScale = cfg.Profile == eDoctrineProfile.SovietDeepBattle ? 0.65f : 0.80f;
            float adjustedSec = Mathf.Max(10f, timer.timeLeft * cadenceScale);
            timer.Start(adjustedSec);
        }

        internal static void AdjustOnMapArtilleryLeadForRollingSafety(
            FireMissionLoopStep step,
            PlatoonCore target,
            ref Vector3 aimWorldPos)
        {
            if (step == null || FiFireMissionEmittingRoach == null)
                return;

            RoachAI artyRoach = FiFireMissionEmittingRoach.GetValue(step) as RoachAI;
            if (artyRoach == null || !TryGetActiveDoctrineForSkitter(artyRoach.skitter, out DoctrineProfileConfig cfg) || !cfg.EnableRollingBarrage)
                return;

            Float2 objectivePos = new Float2(aimWorldPos.x, aimWorldPos.z);
            if (!TryFindAssistingCombatSwarm(
                artyRoach.skitter,
                objectivePos,
                out Float2 centroid,
                out Float2 velocity,
                out Float2[] swarmPositions))
            {
                return;
            }

            float blastRadius = 75f;
            if (FiFireMissionEngagementRadius != null)
            {
                float ezr = (float)FiFireMissionEngagementRadius.GetValue(step);
                if (ezr > 1f && !float.IsNaN(ezr))
                    blastRadius = Mathf.Max(65f, ezr);
            }

            float arrivalSec = EstimateArtilleryArrivalSeconds(step, artyRoach, target);
            RollingBarragePlan plan = EnemyDoctrinePlanner.ComputeRollingBarrageAim(
                swarmCentroid: centroid,
                swarmVelocity: velocity,
                objectivePos: objectivePos,
                friendlySwarmPositions: swarmPositions,
                blastRadiusMeters: blastRadius,
                salvoArrivalSec: arrivalSec);

            if (!plan.ShouldFire)
                return;

            Vector3 safeWorld = new Vector3(plan.AimPoint.X, aimWorldPos.y, plan.AimPoint.Z);
            aimWorldPos = MapHeightQueries.GetAlignedPosition(safeWorld, false);
        }

        internal static void AdjustTacAidProposalForRollingDoctrine(
            StrikeTargeter targeter,
            ref TATargetingProposal proposal)
        {
            if (targeter == null || proposal == null || proposal.taai == null || FiTaTargeterSkitter == null)
                return;

            bool isObscurantSmoke = targeter is ObscurantsTargeter;
            bool isDirectStrike = targeter.GetType() == typeof(StrikeTargeter);
            if (!isObscurantSmoke && !isDirectStrike)
                return;

            SkitterAI skitter = FiTaTargeterSkitter.GetValue(targeter) as SkitterAI;
            if (!TryGetActiveDoctrineForSkitter(skitter, out DoctrineProfileConfig cfg) || !cfg.EnableRollingBarrage)
                return;

            Float2 rawAim = new Float2(proposal.position.x, proposal.position.z);
            if (!TryFindAssistingCombatSwarm(
                skitter,
                rawAim,
                out Float2 centroid,
                out Float2 velocity,
                out Float2[] swarmPositions))
            {
                return;
            }

            TacAidParametersBase taParams = proposal.taai.tacAidParameters;
            float blastRadius = taParams != null ? Mathf.Max(65f, taParams.affectedArea) : 85f;
            float arrivalSec = taParams != null ? Mathf.Max(4.5f, taParams.timeOnTarget) : 9.0f;

            RollingBarragePlan plan = EnemyDoctrinePlanner.ComputeRollingBarrageAim(
                swarmCentroid: centroid,
                swarmVelocity: velocity,
                objectivePos: rawAim,
                friendlySwarmPositions: swarmPositions,
                blastRadiusMeters: blastRadius,
                salvoArrivalSec: arrivalSec);

            if (!plan.ShouldFire)
            {
                proposal = null;
                return;
            }

            Float2 chosenPoint = isObscurantSmoke ? plan.SmokeCurtainAimPoint : plan.AimPoint;
            Vector3 aligned = MapHeightQueries.GetAlignedPosition(
                new Vector3(chosenPoint.X, proposal.position.y, chosenPoint.Z),
                false);
            proposal.position = aligned;

            if (isObscurantSmoke)
            {
                proposal.rating *= 1.25f;
            }
        }

        internal static bool EvaluateFoWFairHeloAttackPosition(
            RoachHeloSupportLoop heloLoop,
            Vector3 candidateWorldPos,
            ref bool isSafeResult)
        {
            if (heloLoop == null || FiRoachLoopRoach == null)
                return true;

            RoachAI roach = FiRoachLoopRoach.GetValue(heloLoop) as RoachAI;
            if (roach == null || !TryGetActiveDoctrineForSkitter(roach.skitter, out DoctrineProfileConfig cfg) || !cfg.EnableHeliborneFlankRaids)
                return true;

            PlatoonCore heloPlt = roach.platoon;
            if (!FlankScreenController.IsLivePlatoon(heloPlt) || heloPlt.commander == null)
                return true;

            List<PlatoonCore> enemies = GameQueries.GetEnemyPlatoonsFor(heloPlt.commander);
            if (enemies == null || enemies.Count == 0)
            {
                isSafeResult = true;
                return false;
            }

            eSides mySide = roach.side;
            float aaDangerAccum = 0f;
            for (int i = 0; i < enemies.Count; i++)
            {
                PlatoonCore enemy = enemies[i];
                // STRICT FoW FAIRNESS: Enemy helos only avoid player AA platoons that the enemy side has SPOTTED!
                if (!IsPlayerPlatoonSpottedByEnemySide(enemy, mySide) || !IsPlayerAaPlatoon(enemy))
                    continue;

                float viableAaRange = cfg.DefaultAaAvoidRadiusMeters;
                if (enemy.weaponQueries != null)
                {
                    try
                    {
                        float r = enemy.weaponQueries.GetViableMaximumRange(eTargetType.Helo) * 1.10f;
                        if (r > viableAaRange)
                            viableAaRange = r;
                    }
                    catch { }
                }

                if (enemy.DistanceTo(candidateWorldPos) <= viableAaRange)
                {
                    float suppressFactor = (enemy.suppression != null && enemy.suppression.currentState == eSupressionState.Panic)
                        ? 0.25f
                        : 1.0f;
                    aaDangerAccum += enemy.unitCount * suppressFactor;
                    if (aaDangerAccum > 1.5f)
                    {
                        isSafeResult = false;
                        return false;
                    }
                }
            }

            isSafeResult = true;
            return false;
        }

        internal static void OnAfterTryFormHeloSwarm(SkitterSwarmOrganizer organizer)
        {
            if (organizer == null || !TryGetActiveDoctrineForSkitter(organizer.skitter, out DoctrineProfileConfig cfg) || !cfg.EnableHeliborneFlankRaids)
                return;

            List<SwarmAI> swarms = organizer.swarmLister != null ? organizer.swarmLister.swarms : null;
            if (swarms == null)
                return;

            for (int i = 0; i < swarms.Count; i++)
            {
                SwarmAI swarm = swarms[i];
                if (swarm == null || swarm.swarmType != eSwarmType.Helo || swarm.roachLister == null)
                    continue;

                RoachAI leader = swarm.roachLister.leaderRoach;
                if (leader != null)
                {
                    TryDispatchFoWFairHeliborneRaid(leader, cfg);
                }
            }
        }

        internal static void OnAfterHeloIdleStart(RoachHeloIdleLoop idleLoop)
        {
            if (idleLoop == null || FiRoachLoopRoach == null)
                return;

            RoachAI roach = FiRoachLoopRoach.GetValue(idleLoop) as RoachAI;
            if (roach == null || !TryGetActiveDoctrineForSkitter(roach.skitter, out DoctrineProfileConfig cfg) || !cfg.EnableHeliborneFlankRaids)
                return;

            TryDispatchFoWFairHeliborneRaid(roach, cfg);
        }

        private static void TryDispatchFoWFairHeliborneRaid(RoachAI heloRoach, DoctrineProfileConfig cfg)
        {
            if (heloRoach == null || heloRoach.skitter == null)
                return;

            PlatoonCore heloPlt = heloRoach.platoon;
            if (!FlankScreenController.IsLivePlatoon(heloPlt) || heloPlt.isRetreating)
                return;

            if (heloPlt.health != null && heloPlt.health.relativeHP < 0.50f)
                return;

            if (heloPlt.ammo != null && heloPlt.ammo.ammoCritical)
                return;

            if (heloPlt.status != null && heloPlt.status.underFireStatus != null && heloPlt.status.underFireStatus.isActive)
                return;

            int pltId = FlankScreenController.ResolvePlatoonId(heloPlt);
            float now = Time.time;
            if (NextHeloRaidAllowedByPlatoonId.TryGetValue(pltId, out float nextAllowed) && now < nextAllowed)
                return;

            Float2[] candidateRearZones = CollectCandidateHeliborneRaidZones(heloRoach.skitter, heloPlt.commander);
            if (candidateRearZones.Length == 0)
                return;

            Float2[] knownSpottedPlayerAa = CollectStrictlyEnemySpottedPlayerAa(heloPlt.commander, heloRoach.side);
            Vector3 cur = heloPlt.cachedPosition;
            Float2 origin = new Float2(cur.x, cur.z);

            HeliborneRaidPlan raidPlan = EnemyDoctrinePlanner.SelectHeliborneRaidCorridor(
                spawnOrigin: origin,
                candidateRearZones: candidateRearZones,
                knownPlayerAaPositions: knownSpottedPlayerAa,
                aaAvoidRadiusMeters: cfg.DefaultAaAvoidRadiusMeters);

            if (!raidPlan.IsValid || raidPlan.Waypoints == null || raidPlan.Waypoints.Length < 2)
                return;

            NextHeloRaidAllowedByPlatoonId[pltId] = now + HeliborneRaidCooldownSeconds;

            for (int w = 1; w < raidPlan.Waypoints.Length; w++)
            {
                Float2 wp = raidPlan.Waypoints[w];
                Vector3 target3 = MapHeightQueries.GetAlignedPosition(new Vector3(wp.X, cur.y, wp.Z), false);
                bool additive = w > 1;
                bool isFinalLeg = w == raidPlan.Waypoints.Length - 1;

                if (isFinalLeg)
                {
                    var atkOrder = new AttackMoveOrder();
                    atkOrder.Init(heloPlt, target3, additiveCommand: additive, mcp: null);
                    atkOrder.Issue();
                }
                else
                {
                    var legOrder = new MoveOrder();
                    legOrder.Init(heloPlt, target3, additiveCommand: additive, mcp: null);
                    legOrder.Issue();
                }
            }

            XoPlugin.DebugLog(
                $"[{cfg.DisplayName}] Heliborne flank raid dispatched ({raidPlan.Waypoints.Length - 1} legs, knownSpottedAA={knownSpottedPlayerAa.Length}, clear={raidPlan.IsClearOfKnownAa}).");
        }

        private static Float2[] CollectStrictlyEnemySpottedPlayerAa(Commander enemyCommander, eSides enemySide)
        {
            if (enemyCommander == null)
                return Array.Empty<Float2>();

            List<PlatoonCore> opponents = GameQueries.GetEnemyPlatoonsFor(enemyCommander);
            if (opponents == null || opponents.Count == 0)
                return Array.Empty<Float2>();

            var knownAa = new List<Float2>(8);
            for (int i = 0; i < opponents.Count; i++)
            {
                PlatoonCore opp = opponents[i];
                // STRICT FoW FAIRNESS: Never read unspotted player AA coordinates!
                if (!IsPlayerPlatoonSpottedByEnemySide(opp, enemySide) || !IsPlayerAaPlatoon(opp))
                    continue;

                Vector3 pos = opp.cachedPosition;
                knownAa.Add(new Float2(pos.x, pos.z));
            }

            return knownAa.Count == 0 ? Array.Empty<Float2>() : knownAa.ToArray();
        }

        private static Float2[] CollectCandidateHeliborneRaidZones(SkitterAI skitter, Commander enemyCommander)
        {
            var candidates = new List<Float2>(8);
            eSides mySide = skitter.side;

            // 1. Enemy-spotted player rear high-value targets (artillery / HQ / supply).
            if (enemyCommander != null)
            {
                List<PlatoonCore> opponents = GameQueries.GetEnemyPlatoonsFor(enemyCommander);
                if (opponents != null)
                {
                    for (int i = 0; i < opponents.Count; i++)
                    {
                        PlatoonCore opp = opponents[i];
                        if (!IsPlayerPlatoonSpottedByEnemySide(opp, mySide) || opp.parameters == null)
                            continue;

                        if (opp.parameters.isArtillery || opp.parameters.isHQ || opp.parameters.isSupply)
                        {
                            Vector3 p = opp.cachedPosition;
                            candidates.Add(new Float2(p.x, p.z));
                        }
                    }
                }
            }

            // 2. Unowned active objective zones (map landmarks visible to both commanders).
            ZoneManager zm = ZoneManager.active;
            if (zm != null && zm.objZones != null)
            {
                for (int i = 0; i < zm.objZones.Count; i++)
                {
                    ObjectiveZone oz = zm.objZones[i];
                    if (oz == null || oz.core == null || !oz.core.isActive)
                        continue;

                    if (oz.currentSide == mySide)
                        continue;

                    Vector3 zp = oz.core.position;
                    candidates.Add(new Float2(zp.x, zp.z));
                }
            }

            return candidates.Count == 0 ? Array.Empty<Float2>() : candidates.ToArray();
        }

        private static bool HasActiveAdvancingCombatSwarm(SkitterAI skitter)
        {
            List<SwarmAI> swarms = skitter != null && skitter.swarmLister != null ? skitter.swarmLister.swarms : null;
            if (swarms == null)
                return false;

            for (int i = 0; i < swarms.Count; i++)
            {
                SwarmAI swarm = swarms[i];
                if (swarm != null && swarm.swarmType == eSwarmType.Combat && swarm.hasMission && swarm.roachCount >= 2)
                    return true;
            }

            return false;
        }

        private static bool TryFindAssistingCombatSwarm(
            SkitterAI skitter,
            Float2 targetPos,
            out Float2 centroid,
            out Float2 velocity,
            out Float2[] friendlyPositions)
        {
            centroid = Float2.Zero;
            velocity = Float2.Zero;
            friendlyPositions = null;

            List<SwarmAI> swarms = skitter != null && skitter.swarmLister != null ? skitter.swarmLister.swarms : null;
            if (swarms == null || swarms.Count == 0)
                return false;

            SwarmAI bestSwarm = null;
            float bestDist = MaxAssistingSwarmDistanceMeters;

            for (int i = 0; i < swarms.Count; i++)
            {
                SwarmAI s = swarms[i];
                if (s == null || s.swarmType != eSwarmType.Combat || s.roachLister == null || s.roachCount <= 0)
                    continue;

                Vector3 com = s.centerOfMass;
                float dist = Float2.Distance(new Float2(com.x, com.z), targetPos);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestSwarm = s;
                }
            }

            if (bestSwarm == null)
                return false;

            List<PlatoonCore> platoons = bestSwarm.roachLister.platoons;
            var posList = new List<Float2>(platoons != null ? platoons.Count : 4);
            int movingCount = 0;

            if (platoons != null)
            {
                for (int i = 0; i < platoons.Count; i++)
                {
                    PlatoonCore p = platoons[i];
                    if (!FlankScreenController.IsLivePlatoon(p))
                        continue;

                    Vector3 wp = p.cachedPosition;
                    posList.Add(new Float2(wp.x, wp.z));

                    if (p.status != null && p.status.nonRotMoveStatus != null && p.status.nonRotMoveStatus.isActive)
                    {
                        movingCount++;
                    }
                }
            }

            if (posList.Count == 0)
                return false;

            Vector3 c = bestSwarm.centerOfMass;
            centroid = new Float2(c.x, c.z);

            Float2 toTarget = (targetPos - centroid).Normalized();
            Vector3 fwd3 = bestSwarm.forward;
            Float2 fwd = new Float2(fwd3.x, fwd3.z).Normalized();
            Float2 moveAxis = toTarget.LengthSq > 1e-6f ? toTarget : fwd;

            float speed = movingCount > 0 ? EstimatedAssaultAdvanceSpeedMps : (EstimatedAssaultAdvanceSpeedMps * 0.45f);
            velocity = moveAxis * speed;
            friendlyPositions = posList.ToArray();
            return true;
        }

        private static float EstimateArtilleryArrivalSeconds(FireMissionLoopStep step, RoachAI artyRoach, PlatoonCore target)
        {
            float arrival = 9.0f;
            if (FiFireMissionProjectile == null || artyRoach == null || target == null)
                return arrival;

            try
            {
                ProjectileCore proj = FiFireMissionProjectile.GetValue(step) as ProjectileCore;
                if (proj != null && proj.values != null && proj.movement != null && proj.movement.maxSpeed > 1f)
                {
                    float flightSec = target.DistanceTo(artyRoach.position) / proj.movement.maxSpeed;
                    arrival = Mathf.Clamp(proj.values.aimingTime + flightSec + 1.0f, 3.0f, 28.0f);
                }
            }
            catch { }

            return arrival;
        }
    }

    // =========================================================================
    // Harmony Patches [9..15] — SkitterAI Echelon Massing, Barrages & Helo Raids
    // =========================================================================

    [HarmonyPatch(typeof(SkitterSwarmOrganizer), "TryFormCombatSwarm")]
    internal static class Patch_Xo_SkitterSwarmOrganizer_TryFormCombatSwarm
    {
        private static bool Prefix(
            SkitterSwarmOrganizer __instance,
            ref int freeRoachCount,
            ref int maxRoachCount,
            ref bool __result)
        {
            if (!SkitterDoctrinePatches.OnBeforeTryFormCombatSwarm(__instance, ref freeRoachCount, ref maxRoachCount))
            {
                __result = false;
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(SkitterSwarmOrganizer), "TryFormHeloSwarm")]
    internal static class Patch_Xo_SkitterSwarmOrganizer_TryFormHeloSwarm
    {
        private static void Postfix(SkitterSwarmOrganizer __instance)
        {
            SkitterDoctrinePatches.OnAfterTryFormHeloSwarm(__instance);
        }
    }

    [HarmonyPatch(typeof(SkitterAI), nameof(SkitterAI.OnFireMissionLoop))]
    internal static class Patch_Xo_SkitterAI_OnFireMissionLoop
    {
        private static void Postfix(SkitterAI __instance)
        {
            SkitterDoctrinePatches.OnAfterFireMissionLoop(__instance);
        }
    }

    [HarmonyPatch(typeof(FireMissionLoopStep), "ComputeTargetLead", new[] { typeof(PlatoonCore) })]
    internal static class Patch_Xo_FireMissionLoopStep_ComputeTargetLead
    {
        private static void Postfix(FireMissionLoopStep __instance, PlatoonCore target, ref Vector3 __result)
        {
            SkitterDoctrinePatches.AdjustOnMapArtilleryLeadForRollingSafety(__instance, target, ref __result);
        }
    }

    [HarmonyPatch(typeof(StrikeTargeter), nameof(StrikeTargeter.GetTargetingProposal), new[] { typeof(List<TacAidArticleInstance>) })]
    internal static class Patch_Xo_StrikeTargeter_GetTargetingProposal
    {
        private static void Postfix(StrikeTargeter __instance, ref TATargetingProposal __result)
        {
            SkitterDoctrinePatches.AdjustTacAidProposalForRollingDoctrine(__instance, ref __result);
        }
    }

    [HarmonyPatch(typeof(RoachHeloSupportLoop), "ConsiderPosition", new[] { typeof(Vector3) })]
    internal static class Patch_Xo_RoachHeloSupportLoop_ConsiderPosition
    {
        private static bool Prefix(RoachHeloSupportLoop __instance, Vector3 pos, ref bool __result)
        {
            return SkitterDoctrinePatches.EvaluateFoWFairHeloAttackPosition(__instance, pos, ref __result);
        }
    }

    [HarmonyPatch(typeof(RoachHeloIdleLoop), nameof(RoachHeloIdleLoop.OnStart))]
    internal static class Patch_Xo_RoachHeloIdleLoop_OnStart
    {
        private static void Postfix(RoachHeloIdleLoop __instance)
        {
            SkitterDoctrinePatches.OnAfterHeloIdleStart(__instance);
        }
    }
}
