using System;
using System.Collections.Generic;
using RegimentsTacticalOrders;

namespace Regiments.XODoctrineAI
{
    /// <summary>
    /// Survival reflex action chosen by the pure-C# F6 Flank Screen &amp; Survive SOP brain.
    /// Zero offensive wandering and zero supply/Tactical Aid expenditure are permitted by design.
    /// </summary>
    internal enum eSopReaction
    {
        HoldPost = 0,
        PopSmokeInPlaceAndAlert = 1,
        PopSmokeReverse180mAndAlert = 2
    }

    /// <summary>
    /// Thread-local re-entrant scope guard used when the F6 SOP controller dispatches its own internal
    /// 180m survival reverse order so Harmony order-interception patches distinguish internal SOP orders
    /// (<see cref="IsIssuing"/> == true) from manual player orders (<see cref="IsIssuing"/> == false).
    /// </summary>
    internal readonly struct SopOrderScope : IDisposable
    {
        [ThreadStatic]
        private static int _issueDepth;

        private readonly bool _entered;

        private SopOrderScope(bool entered)
        {
            _entered = entered;
        }

        public static bool IsIssuing => _issueDepth > 0;

        public static SopOrderScope Enter()
        {
            _issueDepth++;
            return new SopOrderScope(entered: true);
        }

        public void Dispose()
        {
            if (_entered && _issueDepth > 0)
                _issueDepth--;
        }
    }

    /// <summary>
    /// Per-platoon mutable SOP state tracked in the active F6 Flank Screen roster.
    /// </summary>
    internal sealed class SopPlatoonState
    {
        public int PlatoonId { get; }
        public Float2 InitialAssignedPost { get; }
        public Float2 AnchorPos { get; set; }
        public Float2 ForwardDir { get; set; }
        public float AssignedAtSec { get; }
        public float SurvivalCooldownUntilSec { get; set; }
        public float LastAlertSec { get; set; }
        public eSopReaction LastReaction { get; set; }
        public int TriggerCount { get; set; }

        public SopPlatoonState(
            int platoonId,
            Float2 anchorPos,
            Float2 forwardDir,
            float assignedAtSec = 0f)
        {
            PlatoonId = platoonId;
            InitialAssignedPost = anchorPos;
            AnchorPos = anchorPos;
            ForwardDir = NormalizeOrDefaultNorth(forwardDir);
            AssignedAtSec = assignedAtSec;
            SurvivalCooldownUntilSec = float.NegativeInfinity;
            LastAlertSec = float.NegativeInfinity;
            LastReaction = eSopReaction.HoldPost;
            TriggerCount = 0;
        }

        internal static Float2 NormalizeOrDefaultNorth(Float2 dir)
        {
            Float2 norm = dir.Normalized();
            return norm.LengthSq > 1e-6f ? norm : new Float2(0f, 1f);
        }
    }

    /// <summary>
    /// Fog-of-War-fair point-in-time snapshot of a screened friendly platoon for 2 Hz SOP evaluation.
    /// Threat fields reflect strictly player-spotted threats or actual incoming ATGM / armor-penetrating hits
    /// experienced by this friendly platoon.
    /// </summary>
    internal readonly struct SopPlatoonSnap
    {
        public int PlatoonId { get; }
        public Float2 CurrentPos { get; }
        public Float2 ForwardDir { get; }
        public float Health01 { get; }
        public bool IsPanicked { get; }
        public bool IsUnderAtgmThreat { get; }
        public bool TookSuperiorArmorPenetration { get; }
        public bool IsOutgunnedBySpottedThreat { get; }
        public bool HasThreatOrigin { get; }
        public Float2 ThreatOriginPos { get; }
        public bool IsInActiveCapZone { get; }
        public bool IsSoleFriendlyInCapZone { get; }
        public bool HasSmokeAvailable { get; }
        public float Ammo01 { get; }
        public bool HasSpottedWeakEnemyTarget { get; }

        public SopPlatoonSnap(
            int platoonId,
            Float2 currentPos,
            Float2 forwardDir,
            float health01,
            bool isPanicked,
            bool isUnderAtgmThreat,
            bool tookSuperiorArmorPenetration,
            bool isOutgunnedBySpottedThreat,
            bool hasThreatOrigin,
            Float2 threatOriginPos,
            bool isInActiveCapZone,
            bool isSoleFriendlyInCapZone,
            bool hasSmokeAvailable = true,
            float ammo01 = 1.0f,
            bool hasSpottedWeakEnemyTarget = false)
        {
            PlatoonId = platoonId;
            CurrentPos = currentPos;
            ForwardDir = SopPlatoonState.NormalizeOrDefaultNorth(forwardDir);
            Health01 = Clamp01(health01);
            IsPanicked = isPanicked;
            IsUnderAtgmThreat = isUnderAtgmThreat;
            TookSuperiorArmorPenetration = tookSuperiorArmorPenetration;
            IsOutgunnedBySpottedThreat = isOutgunnedBySpottedThreat;
            HasThreatOrigin = hasThreatOrigin;
            ThreatOriginPos = threatOriginPos;
            IsInActiveCapZone = isInActiveCapZone;
            IsSoleFriendlyInCapZone = isSoleFriendlyInCapZone;
            HasSmokeAvailable = hasSmokeAvailable;
            Ammo01 = Clamp01(ammo01);
            HasSpottedWeakEnemyTarget = hasSpottedWeakEnemyTarget;
        }

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value < 0f)
                return 0f;
            return value > 1f ? 1f : value;
        }
    }

    /// <summary>
    /// Per-enemy engagement metrics between a screened friendly platoon and a single player-spotted enemy contact.
    /// Computed fresh per enemy because friendly AP and viable range depend on each specific enemy's target type
    /// (e.g., small-arms/HE vs. infantry versus ATGM/APFSDS vs. main battle tanks).
    /// </summary>
    internal readonly struct SpottedEnemyEngagementSample
    {
        public Float2 EnemyPos { get; }
        public int EnemyApVsMe { get; }
        public float EnemyRangeVsMe { get; }
        public int MyApVsEnemy { get; }
        public float MyRangeVsEnemy { get; }
        public bool HasDirectLos { get; }

        public SpottedEnemyEngagementSample(
            Float2 enemyPos,
            int enemyApVsMe,
            float enemyRangeVsMe,
            int myApVsEnemy,
            float myRangeVsEnemy,
            bool hasDirectLos)
        {
            EnemyPos = enemyPos;
            EnemyApVsMe = enemyApVsMe;
            EnemyRangeVsMe = enemyRangeVsMe;
            MyApVsEnemy = myApVsEnemy;
            MyRangeVsEnemy = myRangeVsEnemy;
            HasDirectLos = hasDirectLos;
        }
    }

    /// <summary>
    /// Immutable decision emitted by <see cref="FlankScreenSopBrain.EvaluatePlatoon"/>.
    /// </summary>
    internal readonly struct SopDecision
    {
        public eSopReaction Reaction { get; }
        public Float2 DestinationPos { get; }
        public Float2 NewAnchorPos { get; }
        public Float2 RetreatDirection { get; }
        public bool ShouldPopSmoke { get; }
        public bool ShouldIssueReverseOrder { get; }
        public bool ShouldAlertPlayer { get; }
        public bool ShouldSpendSupplyOrTacAid => false;
        public bool IsInSurvivalCooldown { get; }

        public SopDecision(
            eSopReaction reaction,
            Float2 destinationPos,
            Float2 newAnchorPos,
            Float2 retreatDirection,
            bool shouldPopSmoke,
            bool shouldIssueReverseOrder,
            bool shouldAlertPlayer,
            bool isInSurvivalCooldown)
        {
            Reaction = reaction;
            DestinationPos = destinationPos;
            NewAnchorPos = newAnchorPos;
            RetreatDirection = retreatDirection;
            ShouldPopSmoke = shouldPopSmoke;
            ShouldIssueReverseOrder = shouldIssueReverseOrder;
            ShouldAlertPlayer = shouldAlertPlayer;
            IsInSurvivalCooldown = isInSurvivalCooldown;
        }
    }

    /// <summary>
    /// Phase 2C Task 1 Pure-C# F6 Flank Screen &amp; Survive SOP Brain:
    /// - Zero offensive wandering and zero autonomous supply-truck rotation or Tactical Aid spending.
    /// - Instant detachment on any manual player order (<c>isInternalSopOrder == false</c>).
    /// - Contested active CapturableZone hold protection: sole friendly holder with <c>health01 &gt;= 0.25f</c>
    ///   and not panicked pops vehicle smoke in place + alerts player rather than surrendering the zone.
    /// - Outside a sole-held cap zone (or when <c>health01 &lt; 0.25f</c> or panicked), ATGM or superior armor
    ///   penetration pops smoke, reverses 180m directly away from the threat vector, alerts the player, and
    ///   re-anchors the platoon's post with a 15.0s survival cooldown so it never walks back into the kill-zone.
    /// </summary>
    internal static class FlankScreenSopBrain
    {
        public const float ReverseDistanceMeters = 180f;
        public const float SurvivalCooldownSeconds = 15.0f;
        public const float CapZoneHoldMinHealth01 = 0.25f;
        public const float ScreenArcDegrees = 120f;
        public const float EvaluationIntervalSeconds = 0.5f;

        /// <summary>
        /// Registers or refreshes a platoon in the active F6 Flank Screen SOP roster.
        /// </summary>
        public static SopPlatoonState AssignPlatoon(
            Dictionary<int, SopPlatoonState> roster,
            int platoonId,
            Float2 postPos,
            Float2 forwardDir,
            float nowSec)
        {
            if (roster == null)
                throw new ArgumentNullException(nameof(roster));

            var state = new SopPlatoonState(platoonId, postPos, forwardDir, nowSec);
            roster[platoonId] = state;
            return state;
        }

        /// <summary>
        /// Toggles F6 Flank Screen SOP across a player selection: if every selected platoon is already screened,
        /// detaches the selection; otherwise assigns any unscreened platoons in the selection to hold their current posts.
        /// Returns the updated total number of screened platoons in <paramref name="roster"/>.
        /// </summary>
        public static int ToggleSelection(
            Dictionary<int, SopPlatoonState> roster,
            IReadOnlyList<(int PlatoonId, Float2 CurrentPos, Float2 ForwardDir)> selection,
            float nowSec)
        {
            if (roster == null || selection == null || selection.Count == 0)
                return roster?.Count ?? 0;

            bool allAlreadyScreened = true;
            for (int i = 0; i < selection.Count; i++)
            {
                if (!roster.ContainsKey(selection[i].PlatoonId))
                {
                    allAlreadyScreened = false;
                    break;
                }
            }

            if (allAlreadyScreened)
            {
                for (int i = 0; i < selection.Count; i++)
                    roster.Remove(selection[i].PlatoonId);
            }
            else
            {
                for (int i = 0; i < selection.Count; i++)
                {
                    var item = selection[i];
                    if (!roster.ContainsKey(item.PlatoonId))
                        AssignPlatoon(roster, item.PlatoonId, item.CurrentPos, item.ForwardDir, nowSec);
                }
            }

            return roster.Count;
        }

        /// <summary>
        /// Removes a destroyed or despawned platoon from the SOP roster (Review Focus #5).
        /// </summary>
        public static bool RemovePlatoon(Dictionary<int, SopPlatoonState> roster, int platoonId)
        {
            return roster != null && roster.Remove(platoonId);
        }

        /// <summary>
        /// Handles any order issued to <paramref name="platoonId"/> (Review Focus #1).
        /// When <paramref name="isInternalSopOrder"/> is <c>false</c> (a manual player order), immediately removes
        /// <paramref name="platoonId"/> from <paramref name="roster"/> and returns <c>true</c> if detached.
        /// Internal SOP orders (<paramref name="isInternalSopOrder"/> == <c>true</c>) leave the SOP active and return <c>false</c>.
        /// </summary>
        public static bool HandleOrderIssued(
            Dictionary<int, SopPlatoonState> roster,
            int platoonId,
            bool isInternalSopOrder)
        {
            if (roster == null || isInternalSopOrder)
                return false;

            return roster.Remove(platoonId);
        }

        /// <summary>
        /// Evaluates one 2 Hz SOP tick for a screened platoon, enforcing zero offensive wandering, zero supply rotation,
        /// contested capture-zone hold protection, and 180m survival reverse + post re-anchoring + 15.0s cooldown.
        /// </summary>
        public static SopDecision EvaluatePlatoon(
            SopPlatoonState state,
            SopPlatoonSnap snap,
            float nowSec)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            if (snap.ForwardDir.LengthSq > 1e-6f)
                state.ForwardDir = snap.ForwardDir;

            bool inCooldown = nowSec < state.SurvivalCooldownUntilSec;
            bool allowCapZoneEmergencyEscalation =
                inCooldown &&
                state.LastReaction == eSopReaction.PopSmokeInPlaceAndAlert &&
                (snap.Health01 < CapZoneHoldMinHealth01 || snap.IsPanicked);

            if (inCooldown && !allowCapZoneEmergencyEscalation)
            {
                return new SopDecision(
                    reaction: eSopReaction.HoldPost,
                    destinationPos: state.AnchorPos,
                    newAnchorPos: state.AnchorPos,
                    retreatDirection: Float2.Zero,
                    shouldPopSmoke: false,
                    shouldIssueReverseOrder: false,
                    shouldAlertPlayer: false,
                    isInSurvivalCooldown: true);
            }

            // Strictly ignore low/empty ammo and nearby weak targets: SOP units NEVER rotate to supply trucks
            // and NEVER charge out of defilade to attack autonomously.
            bool survivalThreatActive =
                snap.IsUnderAtgmThreat ||
                snap.TookSuperiorArmorPenetration ||
                snap.IsOutgunnedBySpottedThreat;

            if (!survivalThreatActive)
            {
                state.LastReaction = eSopReaction.HoldPost;
                return new SopDecision(
                    reaction: eSopReaction.HoldPost,
                    destinationPos: state.AnchorPos,
                    newAnchorPos: state.AnchorPos,
                    retreatDirection: Float2.Zero,
                    shouldPopSmoke: false,
                    shouldIssueReverseOrder: false,
                    shouldAlertPlayer: false,
                    isInSurvivalCooldown: false);
            }

            // Contested Capture-Zone Hold Protection (Review Focus #2):
            // Sole friendly holder of an active CapturableZone with >= 25% health and not panicked pops smoke
            // in place + alerts the player rather than reversing out and surrendering the objective.
            bool holdSoleActiveCapZone =
                snap.IsInActiveCapZone &&
                snap.IsSoleFriendlyInCapZone &&
                snap.Health01 >= CapZoneHoldMinHealth01 &&
                !snap.IsPanicked;

            if (holdSoleActiveCapZone)
            {
                state.SurvivalCooldownUntilSec = nowSec + SurvivalCooldownSeconds;
                state.LastAlertSec = nowSec;
                state.LastReaction = eSopReaction.PopSmokeInPlaceAndAlert;
                state.TriggerCount++;

                return new SopDecision(
                    reaction: eSopReaction.PopSmokeInPlaceAndAlert,
                    destinationPos: snap.CurrentPos,
                    newAnchorPos: state.AnchorPos,
                    retreatDirection: Float2.Zero,
                    shouldPopSmoke: snap.HasSmokeAvailable,
                    shouldIssueReverseOrder: false,
                    shouldAlertPlayer: true,
                    isInSurvivalCooldown: false);
            }

            // Outside a sole-held cap zone (or health < 25% / panicked):
            // Pop vehicle smoke, reverse 180m directly away from the threat vector, ping crisis alert,
            // and immediately re-anchor to the 180m fallback slot with a 15.0s survival cooldown so the
            // unit holds defilade there and NEVER walks back into the kill-zone (Review Focus #2 & #3).
            Float2 retreatDir = ComputeRetreatDirection(snap, state.ForwardDir);
            Float2 fallbackPos = snap.CurrentPos + retreatDir * ReverseDistanceMeters;

            state.AnchorPos = fallbackPos;
            state.SurvivalCooldownUntilSec = nowSec + SurvivalCooldownSeconds;
            state.LastAlertSec = nowSec;
            state.LastReaction = eSopReaction.PopSmokeReverse180mAndAlert;
            state.TriggerCount++;

            return new SopDecision(
                reaction: eSopReaction.PopSmokeReverse180mAndAlert,
                destinationPos: fallbackPos,
                newAnchorPos: fallbackPos,
                retreatDirection: retreatDir,
                shouldPopSmoke: snap.HasSmokeAvailable,
                shouldIssueReverseOrder: true,
                shouldAlertPlayer: true,
                isInSurvivalCooldown: false);
        }

        public static Float2 ComputeRetreatDirection(SopPlatoonSnap snap, Float2 fallbackForwardDir)
        {
            if (snap.HasThreatOrigin)
            {
                Float2 away = (snap.CurrentPos - snap.ThreatOriginPos).Normalized();
                if (away.LengthSq > 1e-6f)
                    return away;
            }

            Float2 forward = snap.ForwardDir.LengthSq > 1e-6f
                ? snap.ForwardDir.Normalized()
                : SopPlatoonState.NormalizeOrDefaultNorth(fallbackForwardDir);
            return -forward;
        }

        /// <summary>
        /// Evaluates whether a single player-spotted enemy contact outguns or exposes a screened friendly platoon,
        /// using strictly per-enemy friendly AP (<paramref name="sample"/>.<see cref="SpottedEnemyEngagementSample.MyApVsEnemy"/>)
        /// and per-enemy viable range (<paramref name="sample"/>.<see cref="SpottedEnemyEngagementSample.MyRangeVsEnemy"/>).
        /// </summary>
        public static bool IsOutgunnedBySpottedEnemy(
            Float2 myPos,
            bool isFragileReconOrLight,
            SpottedEnemyEngagementSample sample,
            out float distanceSq)
        {
            Float2 delta = sample.EnemyPos - myPos;
            distanceSq = delta.LengthSq;
            float dist = delta.Length;

            if (!sample.HasDirectLos || sample.EnemyRangeVsMe <= 50f || dist > sample.EnemyRangeVsMe)
                return false;

            bool outrangedByHeavyThreat = sample.EnemyApVsMe >= 12
                && (sample.MyRangeVsEnemy + 150f < dist || sample.MyApVsEnemy + 4 < sample.EnemyApVsMe);
            bool fragileScoutExposed = isFragileReconOrLight
                && sample.EnemyApVsMe >= 6
                && sample.MyApVsEnemy < sample.EnemyApVsMe;

            return outrangedByHeavyThreat || fragileScoutExposed;
        }

        /// <summary>
        /// Evaluates a list of player-spotted enemy contacts independently per enemy (never caching small-arms AP/range
        /// from an infantry contact onto a subsequent armored contact) and selects the closest superior threat origin.
        /// </summary>
        public static bool TrySelectClosestSuperiorSpottedThreat(
            Float2 myPos,
            bool isFragileReconOrLight,
            IReadOnlyList<SpottedEnemyEngagementSample> spottedSamples,
            out Float2 threatOrigin)
        {
            threatOrigin = Float2.Zero;
            if (spottedSamples == null || spottedSamples.Count == 0)
                return false;

            bool found = false;
            float closestDistSq = float.PositiveInfinity;

            for (int i = 0; i < spottedSamples.Count; i++)
            {
                SpottedEnemyEngagementSample sample = spottedSamples[i];
                if (IsOutgunnedBySpottedEnemy(myPos, isFragileReconOrLight, sample, out float distSq)
                    && distSq < closestDistSq)
                {
                    closestDistSq = distSq;
                    threatOrigin = sample.EnemyPos;
                    found = true;
                }
            }

            return found;
        }
    }
}
