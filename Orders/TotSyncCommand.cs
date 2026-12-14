using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.TacAids;
using birdseye.Regiments.UserActions;

namespace RegimentsTacticalOrders
{
    internal enum eTotStrikeCategory
    {
        SmokeScreen,
        LethalExplosiveOrAir
    }

    internal sealed class ActiveFriendlyStrikeRecord
    {
        public int strikeId;
        public string label;
        public eTotStrikeCategory category;
        public Vector3 targetWorldPos;
        public float blastRadiusMeters;
        public float safeStandOffRadiusMeters; // 0m for Smoke; affectedArea + 120m for Lethal HE/Cluster/Air!
        public float spawnGameTime;
        public float firstImpactGameTime;
        public float salvoEndGameTime;
        public float targetSyncArrivalGameTime; // T_firstImpact + 4.0s (Smoke) OR T_salvoEnd + 2.0s (Lethal HE/Air)!
        public float expireGameTime;
    }

    /// <summary>
    /// Feature 3C: Native CommandStream pre-hold command that keeps an assault platoon stationary in cover
    /// until the exact departure second needed to hit the Smoke bloom (T_firstImpact + 4.0s) or
    /// Blast Safe Line after the last friendly HE shell explodes (T_salvoEnd + 2.0s).
    /// Enqueued cleanly via CommandStream.AddCommand inside AbstractOrder.IssueToPlatoon Postfix!
    /// </summary>
    public class WaitForTotCommand : Command, IActiveTacticalOrderTelemetry
    {
        private float _remainingHoldSeconds;
        private readonly Vector3 _assaultGoal;
        private readonly string _strikeLabel;
        private readonly bool _isSmoke;
        private int _cachedTenths = -1;
        private string _cachedBadgeText = "";

        public PlatoonCore Platoon => platoon;
        public bool IsShootAndScoot => false;
        public bool IsPullingBack => false;
        public Vector3 CurrentDestination => _assaultGoal;
        public Vector3 EstimatedFallbackPoint => _assaultGoal;

        public string StatusBadgeText
        {
            get
            {
                int tenths = Mathf.Max(0, Mathf.RoundToInt(_remainingHoldSeconds * 10f));
                if (tenths != _cachedTenths)
                {
                    _cachedTenths = tenths;
                    _cachedBadgeText = _isSmoke
                        ? $"⏱ TOT SMOKE ({tenths * 0.1f:F1}s)"
                        : $"⏱ TOT SAFE HOLD ({tenths * 0.1f:F1}s)";
                }
                return _cachedBadgeText;
            }
        }

        public float RemainingHoldSeconds => _remainingHoldSeconds;

        public WaitForTotCommand(float holdSeconds, Vector3 assaultGoal, string strikeLabel, bool isSmoke)
        {
            _remainingHoldSeconds = Mathf.Max(0f, holdSeconds);
            _assaultGoal = assaultGoal;
            _strikeLabel = strikeLabel ?? "Strike";
            _isSmoke = isSmoke;
        }

        public override void OnStart()
        {
            isExecuting = true;
            if (platoon != null && platoon.isNotNull)
            {
                platoon.movement?.Stop();
                ActiveTacticalOrderRegistry.Register(platoon, this);
                Plugin.DebugLog($"[{platoon.callsign}] WaitForTotCommand holding {_remainingHoldSeconds:F1}s for {_strikeLabel}");
            }
        }

        public override void Execute(float deltaTime)
        {
            isExecuting = true;
            _remainingHoldSeconds -= deltaTime;
        }

        public override bool IsExecuted()
        {
            if (NullChecks.IsNull(platoon) || platoon.isRetreating)
                return true;
            return _remainingHoldSeconds <= 0f;
        }

        public override void OnFinishExecution()
        {
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnFinishExecution();
        }

        public override void OnAbortExecution()
        {
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnAbortExecution();
        }

        public override string Info()
        {
            return $"TOT Sync Hold ({_remainingHoldSeconds:F1}s) -> {_assaultGoal}";
        }
    }

    /// <summary>
    /// Feature 3C Coordinator: Tracks active friendly Tactical Aids (ArtyTacAidController.StartTacAid,
    /// AirStrikeTacAidController.StartTacAid) and on-map ArtilleryAttackOrders, manages the conflict-free
    /// [T] TOT Arm Toggle (plus Alt-click snap within 300m of an active strike ring), and computes
    /// polyline TryGetPathTo travel times with strict Smoke vs. Lethal HE friendly-fire protection!
    /// </summary>
    internal class TotSyncManager : MonoBehaviour
    {
        private static TotSyncManager _instance;

        private static readonly FieldInfo ArtyParamsField = AccessTools.Field(typeof(ArtyTacAidController), "parameters");
        private static readonly FieldInfo AirParamsField = AccessTools.Field(typeof(AirStrikeTacAidController), "parameters");
        private static readonly FieldInfo AdditiveCmdField = AccessTools.Field(typeof(AbstractOrder), "additiveCommand");
        private static readonly FieldInfo MovePointsField = AccessTools.Field(typeof(AbstractMoveOrder), "movePoints");
        private static readonly FieldInfo AssaultTargetField = AccessTools.Field(typeof(AssaultOrder), "target");
        private static readonly FieldInfo ArtyOrderPosField = AccessTools.Field(typeof(ArtilleryAttackOrder), "position");

        private readonly List<ActiveFriendlyStrikeRecord> _strikes = new List<ActiveFriendlyStrikeRecord>(16);
        private int _nextStrikeId = 1;
        private bool _totArmedToggle;

        private GUIStyle _pillStyle;
        private Texture2D _pillBgTex;
        private Texture2D _pillBorderTex;

        public static TotSyncManager EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_TotSyncManager");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TotSyncManager>();
            }
            return _instance;
        }

        public bool IsTotArmed
        {
            get => _totArmedToggle;
            set => _totArmedToggle = value;
        }

        public IReadOnlyList<ActiveFriendlyStrikeRecord> ActiveStrikes => _strikes;

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += ClearAll;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.BattleSceneUnloading -= ClearAll;
            if (_pillBgTex != null) Destroy(_pillBgTex);
            if (_pillBorderTex != null) Destroy(_pillBorderTex);
        }

        private void ClearAll()
        {
            _strikes.Clear();
            _totArmedToggle = false;
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            if (Plugin.EnableTotSync != null && !Plugin.EnableTotSync.Value)
            {
                _totArmedToggle = false;
                return;
            }

            // Prune expired strikes
            float now = Time.time;
            for (int i = _strikes.Count - 1; i >= 0; i--)
            {
                if (now > _strikes[i].expireGameTime)
                    _strikes.RemoveAt(i);
            }

            bool aimingCompatibleCua = IsCompatibleAssaultOrMoveCuaActive();
            if (!aimingCompatibleCua && _totArmedToggle)
            {
                // Auto-disarm when exiting the order plotting mode
                _totArmedToggle = false;
            }

            if (aimingCompatibleCua
                && InputStateController.active != null
                && !InputStateController.active.isInputDisabled
                && TacticalEventBus.IsMainHudVisible()
                && !TacticalEventBus.IsAnyModifierIncludingShiftHeld())
            {
                KeyCode totKey = Plugin.TotSyncArmHotkey != null ? Plugin.TotSyncArmHotkey.Value : KeyCode.L;
                if (totKey != KeyCode.None && Input.GetKeyDown(totKey))
                {
                    _totArmedToggle = !_totArmedToggle;
                    Plugin.DebugLog($"[TotSync] Toggled TOT Sync Armed -> {_totArmedToggle}");
                }
            }
        }

        internal static bool IsCompatibleAssaultOrMoveCuaActive()
        {
            if (!GameQueries.isInScene)
                return false;
            if (ShootAndScootUserAction.PeekInstance != null && ShootAndScootUserAction.PeekInstance.hasContext)
                return true;
            if (MaskedMoveUserAction.PeekInstance != null && MaskedMoveUserAction.PeekInstance.hasContext)
                return true;
            var am = InputStateController.active?.currentContext as AttackMoveUserAction;
            if ((object)am != null && am.hasContext)
                return true;
            return false;
        }

        private static bool IsAltTotSnapAllowedOnCurrentMode()
        {
            // Alt-click TOT snap is ONLY allowed on vanilla Attack-Move/Assault where Alt has NO competing meaning
            // (never on Shoot & Scoot where Alt = Hull-Down Firing Crest Snap, or Masked Move where Alt = Attack-Move posture!)
            if (ShootAndScootUserAction.PeekInstance != null && ShootAndScootUserAction.PeekInstance.hasContext)
                return false;
            if (MaskedMoveUserAction.PeekInstance != null && MaskedMoveUserAction.PeekInstance.hasContext)
                return false;
            return true;
        }

        public ActiveFriendlyStrikeRecord RegisterArtyTacAid(ArtyTacAidController ctrl)
        {
            if (ctrl == null || ctrl.caller == null || GameQueries.activePlayer == null)
                return null;
            if (ctrl.caller.side != GameQueries.activePlayer.side)
                return null;

            var parms = ArtyParamsField?.GetValue(ctrl) as ArtyTacAidParameters;
            if (parms == null)
                return null;

            bool isSmoke = (parms.AIFlags & TacAidParametersBase.eTA_AIFlags.Smoke) != 0
                        || parms.prepType == TacAidParametersBase.eTAPrepType.PrepSmoke;

            float warmUp = ctrl.doInstant ? 0.1f : parms.warmUpTime;

            // Compute exact multi-record burst duration from ArtyTacAidController.SpawnProjectiles!
            float maxSalvoSpan = 0f;
            float estBallisticFlight = 3.6f;
            if (parms.projectileRecords != null)
            {
                for (int i = 0; i < parms.projectileRecords.Count; i++)
                {
                    var r = parms.projectileRecords[i];
                    if (r == null) continue;
                    float span = r.burstCount * (r.projectilesCount * r.projectileDelay + r.burstDelay);
                    if (span > maxSalvoSpan)
                        maxSalvoSpan = span;

                    if (r.projectileToSpawn != null)
                    {
                        var mover = r.projectileToSpawn.GetComponent<ProjectileMover_TAArtyBallistic>();
                        if (mover != null && mover.maxSpeed > 5f)
                            estBallisticFlight = Mathf.Clamp(parms.spawnOffset / mover.maxSpeed, 1.5f, 8.0f);
                    }
                }
            }

            return AddStrikeRecord(
                label: isSmoke ? "Smoke Barrage" : "Artillery Barrage",
                category: isSmoke ? eTotStrikeCategory.SmokeScreen : eTotStrikeCategory.LethalExplosiveOrAir,
                targetPos: ctrl.transform.position,
                blastRadius: Mathf.Max(45f, parms.affectedArea),
                firstImpactDelay: warmUp + estBallisticFlight,
                salvoEndDelay: warmUp + maxSalvoSpan + estBallisticFlight);
        }

        public ActiveFriendlyStrikeRecord RegisterAirStrikeTacAid(AirStrikeTacAidController ctrl)
        {
            if (ctrl == null || ctrl.caller == null || GameQueries.activePlayer == null)
                return null;
            if (ctrl.caller.side != GameQueries.activePlayer.side)
                return null;

            var parms = AirParamsField?.GetValue(ctrl) as AirStrikeTacAidParameters;
            if (parms == null)
                return null;

            bool isSmoke = (parms.AIFlags & TacAidParametersBase.eTA_AIFlags.Smoke) != 0
                        || parms.prepType == TacAidParametersBase.eTAPrepType.PrepSmoke;

            float firstImpact = ctrl.doInstant ? 3.5f : parms.timeOnTarget;
            float waveSpan = Mathf.Max(0, parms.numberOfAirUnits - 1) * parms.timeBetweenSpawn + 3.0f;

            return AddStrikeRecord(
                label: "Air Strike",
                category: isSmoke ? eTotStrikeCategory.SmokeScreen : eTotStrikeCategory.LethalExplosiveOrAir,
                targetPos: ctrl.transform.position,
                blastRadius: Mathf.Max(60f, parms.affectedArea),
                firstImpactDelay: firstImpact,
                salvoEndDelay: firstImpact + waveSpan);
        }

        public ActiveFriendlyStrikeRecord RegisterOnMapArtilleryOrder(PlatoonCore battery, Vector3 targetPos)
        {
            if (battery == null || GameQueries.activePlayer == null || battery.side != GameQueries.activePlayer.side)
                return null;

            // Avoid creating duplicate records for multi-battery group strikes on the same coordinates within 1s
            float now = Time.time;
            for (int i = 0; i < _strikes.Count; i++)
            {
                if ((now - _strikes[i].spawnGameTime) < 1.0f
                    && Vector3.Distance(_strikes[i].targetWorldPos._XZ(), targetPos._XZ()) < 35f)
                {
                    return _strikes[i];
                }
            }

            float aimDelay = 7.0f;
            float salvoSpan = 10.0f;
            float dispersion = 65f;

            var links = battery.weaponQueries?.allProjLinks;
            if (links != null)
            {
                for (int i = 0; i < links.Count; i++)
                {
                    var pl = links[i];
                    if (pl?.projectile == null) continue;
                    var vals = pl.projectile.values != null ? pl.projectile.values : pl.projectile.GetComponent<ProjectileValues>();
                    if (vals != null && vals.isIndirect)
                    {
                        aimDelay = Mathf.Max(2.5f, vals.aimingTime);
                        salvoSpan = Mathf.Max(4.0f, vals.burstLength * Mathf.Max(0.25f, vals.inBurstDelay) + 2.5f);
                        dispersion = Mathf.Max(45f, vals.accuracyToArtyOffset);
                        break;
                    }
                }
            }

            float dist = Vector3.Distance(battery.cachedPositionXZ, targetPos._XZ());
            float flight = Mathf.Clamp(dist / 260f, 2.0f, 9.0f);

            return AddStrikeRecord(
                label: $"{battery.callsign} Arty Salvo",
                category: eTotStrikeCategory.LethalExplosiveOrAir,
                targetPos: targetPos,
                blastRadius: dispersion,
                firstImpactDelay: aimDelay + flight,
                salvoEndDelay: aimDelay + salvoSpan + flight);
        }

        public ActiveFriendlyStrikeRecord AddStrikeRecord(
            string label,
            eTotStrikeCategory category,
            Vector3 targetPos,
            float blastRadius,
            float firstImpactDelay,
            float salvoEndDelay)
        {
            float now = Time.time;
            float firstImpact = now + Mathf.Max(0.1f, firstImpactDelay);
            float salvoEnd = now + Mathf.Max(firstImpactDelay, salvoEndDelay);

            // Audit Fix #1:
            // - Smoke Screen syncs arrival to T_firstImpact + 4.0s (smoke bloom) with 0m blast standoff!
            // - Lethal HE / Cluster / Air syncs entry into (blastRadius + 120m) Blast Safe Line to T_salvoEnd + 2.0s!
            float syncArrivalTime = category == eTotStrikeCategory.SmokeScreen
                ? (firstImpact + 4.0f)
                : (salvoEnd + 2.0f);

            float safeStandOff = category == eTotStrikeCategory.SmokeScreen
                ? 0f
                : (blastRadius + 120f);

            var rec = new ActiveFriendlyStrikeRecord
            {
                strikeId = _nextStrikeId++,
                label = label,
                category = category,
                targetWorldPos = MapHeightQueries.GetAlignedPosition(targetPos, onlyPositive: true),
                blastRadiusMeters = blastRadius,
                safeStandOffRadiusMeters = safeStandOff,
                spawnGameTime = now,
                firstImpactGameTime = firstImpact,
                salvoEndGameTime = salvoEnd,
                targetSyncArrivalGameTime = syncArrivalTime,
                expireGameTime = syncArrivalTime + 8.0f
            };

            _strikes.Insert(0, rec);
            return rec;
        }

        public ActiveFriendlyStrikeRecord FindMatchingStrikeNear(Vector3 orderGoal, float maxSnapDist)
        {
            float now = Time.time;
            ActiveFriendlyStrikeRecord best = null;
            float bestDist = maxSnapDist;

            for (int i = 0; i < _strikes.Count; i++)
            {
                var s = _strikes[i];
                if (now >= s.targetSyncArrivalGameTime)
                    continue;

                float d = Vector3.Distance(orderGoal._XZ(), s.targetWorldPos._XZ());
                float limit = Mathf.Max(maxSnapDist, s.blastRadiusMeters + 140f);
                if (d <= limit && (best == null || d < bestDist))
                {
                    best = s;
                    bestDist = d;
                }
            }
            return best;
        }

        /// <summary>
        /// Computes exact hold countdown for platoon approaching strike from departureWorldPos,
        /// using real PlatoonPathController.TryGetPathTo polyline length and mode-adjusted speed!
        /// </summary>
        public static float ComputePlatoonHoldSecondsForStrike(
            PlatoonCore platoon,
            Vector3 departureWorldPos,
            Vector3 orderGoalWorldPos,
            ActiveFriendlyStrikeRecord strike)
        {
            if (platoon == null || strike == null)
                return 0f;

            float remainingUntilSync = strike.targetSyncArrivalGameTime - Time.time;
            if (remainingUntilSync <= 0.35f)
                return 0f;

            // Determine synchronization point along approach:
            // - For Smoke: approach point 180m short of smoke center (or orderGoal if closer).
            // - For Lethal HE/Air: the Blast Safe Line (blastRadius + 120m outside strike center) so friendly units NEVER enter falling shells!
            Vector3 strikeXZ = strike.targetWorldPos._XZ();
            Vector3 depXZ = departureWorldPos._XZ();
            Vector3 toStrike = strikeXZ - depXZ;
            float distToStrikeCenter = toStrike.magnitude;

            float standOff = strike.category == eTotStrikeCategory.SmokeScreen
                ? 140f
                : strike.safeStandOffRadiusMeters;

            Vector3 syncPointWorld;
            if (distToStrikeCenter <= standOff + 15f)
            {
                // Already standing right at the Blast Safe Line / smoke edge -> hold entire remainingUntilSync!
                return remainingUntilSync;
            }
            else
            {
                Vector3 dir = toStrike / distToStrikeCenter;
                Vector3 syncXZ = strikeXZ - dir * standOff;
                // Don't measure past the player's actual clicked destination if they clicked short of the safe line
                float distToGoal = Vector3.Distance(depXZ, orderGoalWorldPos._XZ());
                if (distToGoal < (distToStrikeCenter - standOff))
                    syncPointWorld = orderGoalWorldPos;
                else
                    syncPointWorld = MapHeightQueries.GetAlignedPosition(syncXZ, onlyPositive: true);
            }

            // Measure real path polyline length via PlatoonPathController.TryGetPathTo on the main thread!
            float pathMeters = Vector3.Distance(depXZ, syncPointWorld._XZ());
            if (!platoon.parameters.isHelicopter && platoon.path != null
                && platoon.path.TryGetPathTo(syncPointWorld, out List<Vector3> pathPts, ePathfindingMode.Direct)
                && pathPts != null && pathPts.Count >= 2)
            {
                float polyLen = 0f;
                for (int i = 0; i < pathPts.Count - 1; i++)
                {
                    polyLen += Vector3.Distance(pathPts[i]._XZ(), pathPts[i + 1]._XZ());
                }
                if (polyLen > pathMeters * 0.9f)
                    pathMeters = polyLen;
            }

            float speedMps = EstimateEffectivePlatoonSpeedMps(platoon);
            float travelSeconds = pathMeters / Mathf.Max(2.0f, speedMps);

            float holdSeconds = remainingUntilSync - travelSeconds;
            return holdSeconds > 0.25f ? holdSeconds : 0f;
        }

        public static float EstimateEffectivePlatoonSpeedMps(PlatoonCore platoon)
        {
            if (platoon == null)
                return 10f;

            // Dismounted infantry or foot-only squads move much slower than mounted vehicles!
            bool onFoot = platoon.parameters.isInfOnly
                       || (platoon.parameters.hasInfantry && platoon.mode != null && platoon.mode.currentMode == ePltMode.Special);

            float rawMax = (platoon.movement?.mover != null && platoon.movement.mover.allowedMaxSpeed > 1f)
                ? platoon.movement.mover.allowedMaxSpeed
                : (onFoot ? 4.2f : 14.0f);

            if (onFoot)
                return Mathf.Min(rawMax, 4.8f);

            if (platoon.parameters.isHelicopter)
                return rawMax * 0.90f;

            // Cross-country off-road acceleration + terrain drag factor (~0.78 of theoretical road maxSpeed)
            return Mathf.Max(3.5f, rawMax * 0.78f);
        }

        internal void TryEnqueueWaitForTotBeforeOrder(AbstractOrder order, PlatoonCore platoon)
        {
            if (Plugin.EnableTotSync != null && !Plugin.EnableTotSync.Value)
                return;
            if (order == null || platoon == null || !platoon.isNotNull || !platoon.isPlayerPlatoon)
                return;

            // Only apply to AttackMoveOrder, MoveToContactOrder, AssaultOrder, and ShootAndScootOrder
            bool isSupportedOrder = order is AttackMoveOrder
                                 || order is MoveToContactOrder
                                 || order is AssaultOrder
                                 || order is ShootAndScootOrder;
            if (!isSupportedOrder)
                return;

            // Only allow passive Alt-click TOT on AttackMove/MoveToContact/Assault (NEVER on ShootAndScootOrder where Alt = Firing Crest Snap!)
            bool altSnapAllowed = !(order is ShootAndScootOrder) && IsAltTotSnapAllowedOnCurrentMode();
            bool altHeld = altSnapAllowed && (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt));
            if (!_totArmedToggle && !altHeld)
                return;

            if (!TryExtractOrderGoalForPlatoon(order, platoon, out Vector3 orderGoal))
                return;

            float snapRadius = _totArmedToggle ? 460f : 300f;
            ActiveFriendlyStrikeRecord strike = FindMatchingStrikeNear(orderGoal, snapRadius);
            if (strike == null)
                return;

            bool isAdditive = AdditiveCmdField != null && (bool)AdditiveCmdField.GetValue(order);
            Vector3 departurePos = TacticalPathfinder.GetPlatoonDeparturePoint(platoon, isAdditive);

            float holdSec = ComputePlatoonHoldSecondsForStrike(platoon, departurePos, orderGoal, strike);
            if (holdSec > 0.25f)
            {
                bool isSmoke = strike.category == eTotStrikeCategory.SmokeScreen;
                platoon.ai.AddCommand(new WaitForTotCommand(holdSec, orderGoal, strike.label, isSmoke));
            }

            // Disarm one-shot toggle after the last platoon in this order batch is processed
            if (_totArmedToggle && order.platoons != null && order.platoons.Count > 0 && order.platoons[order.platoons.Count - 1] == platoon)
            {
                _totArmedToggle = false;
            }
        }

        /// <summary>
        /// Enqueues WaitForTotCommand ahead of Masked Move waypoints (which bypass AbstractOrder) when TOT Sync ([L]) is armed!
        /// Uses the actual masked detour route length so dead-ground detours arrive right on time.
        /// </summary>
        internal void TryEnqueueWaitForTotOnMaskedRoute(
            List<PlatoonCore> validPlatoons,
            Vector3 clickedGoalWorld,
            MaskedRouteResult route,
            bool isAdditive)
        {
            if (Plugin.EnableTotSync != null && !Plugin.EnableTotSync.Value)
                return;
            if (!_totArmedToggle || validPlatoons == null || validPlatoons.Count == 0 || !route.valid || route.waypoints == null || route.waypoints.Count == 0)
                return;

            Vector3 finalGoal = route.waypoints[route.waypoints.Count - 1].worldPos;
            ActiveFriendlyStrikeRecord strike = FindMatchingStrikeNear(clickedGoalWorld, 460f)
                                             ?? FindMatchingStrikeNear(finalGoal, 460f);
            _totArmedToggle = false;
            if (strike == null)
                return;

            float remainingUntilSync = strike.targetSyncArrivalGameTime - Time.time;
            if (remainingUntilSync <= 0.35f)
                return;

            float standOff = strike.category == eTotStrikeCategory.SmokeScreen ? 140f : strike.safeStandOffRadiusMeters;
            float effectiveRouteMeters = Mathf.Max(0f, route.totalDistanceMeters - standOff);
            bool isSmoke = strike.category == eTotStrikeCategory.SmokeScreen;

            for (int i = 0; i < validPlatoons.Count; i++)
            {
                PlatoonCore plt = validPlatoons[i];
                if ((object)plt == null || !plt.isNotNull) continue;

                float speedMps = EstimateEffectivePlatoonSpeedMps(plt);
                float travelSec = effectiveRouteMeters / Mathf.Max(2.0f, speedMps);
                float holdSec = remainingUntilSync - travelSec;
                if (holdSec > 0.25f)
                {
                    plt.ai.AddCommand(new WaitForTotCommand(holdSec, finalGoal, strike.label, isSmoke));
                }
            }
        }

        private static bool TryExtractOrderGoalForPlatoon(AbstractOrder order, PlatoonCore platoon, out Vector3 goal)
        {
            goal = Vector3.zero;
            if (order is AbstractMoveOrder moveOrd && MovePointsField != null)
            {
                var pts = MovePointsField.GetValue(moveOrd) as List<Vector3>;
                if (pts != null && pts.Count > 0)
                {
                    int idx = order.platoons != null ? order.platoons.IndexOf(platoon) : 0;
                    if (idx < 0 || idx >= pts.Count) idx = 0;
                    goal = pts[idx];
                    return true;
                }
            }
            else if (order is AssaultOrder)
            {
                var tgt = AssaultTargetField?.GetValue(order) as ITargetable;
                if (tgt != null)
                {
                    goal = tgt.GetPosition();
                    return true;
                }
            }
            return false;
        }

        private void OnGUI()
        {
            if (Plugin.EnableTotSync != null && !Plugin.EnableTotSync.Value)
                return;
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint || !TacticalEventBus.IsMainHudVisible())
                return;

            if (!IsCompatibleAssaultOrMoveCuaActive() || CursorData.active == null || !CursorData.active.isInPlayField)
                return;

            ActiveFriendlyStrikeRecord nearStrike = FindMatchingStrikeNear(
                CursorData.active.terrainPosition,
                _totArmedToggle ? 460f : 310f);

            if (!_totArmedToggle && nearStrike == null)
                return;

            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if ((object)cam == null) cam = Camera.main;
            if ((object)cam == null) return;

            float scale = TacticalUiScaler.GetScale();
            if (!TacticalUiScaler.TryProjectWorldToScaledGui(cam, CursorData.active.terrainPosition + Vector3.up * 8f, scale, out Vector2 gp))
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out _, out _);
            try
            {
                EnsureStyles();
                KeyCode totKey = Plugin.TotSyncArmHotkey != null ? Plugin.TotSyncArmHotkey.Value : KeyCode.L;
                string msg;
                if (nearStrike != null)
                {
                    float rem = Mathf.Max(0f, nearStrike.targetSyncArrivalGameTime - Time.time);
                    string kindTag = nearStrike.category == eTotStrikeCategory.SmokeScreen ? "SMOKE BLOOM" : "HE SAFE END";
                    string prompt = IsAltTotSnapAllowedOnCurrentMode()
                        ? $"<color=#F5BC54><b>[Press {totKey} or Hold ALT = TOT Sync]</b></color>"
                        : $"<color=#F5BC54><b>[Press {totKey} = TOT Sync]</b></color>";
                    string armTag = _totArmedToggle ? "<color=#6CE89E><b>⏱ TOT ARMED</b></color>" : prompt;
                    msg = $"{armTag}  •  <color=#CFD6E0>{nearStrike.label} ({kindTag} in {rem:F1}s)</color>";
                }
                else
                {
                    msg = $"<color=#6CE89E><b>⏱ TOT SYNC ARMED ([{totKey}] to Disarm)</b></color>  •  <color=#AAB4C2>Aim near an active strike ring</color>";
                }

                Rect r = TacticalUiScaler.ResolveNonOverlappingWorldPillRect(new Rect(gp.x - 210f, gp.y - 54f, 420f, 22f));
                GUI.DrawTexture(r, _pillBgTex);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), _pillBorderTex);
                GUI.Label(r, msg, _pillStyle);
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void EnsureStyles()
        {
            if (_pillBgTex == null)
            {
                _pillBgTex = new Texture2D(1, 1);
                _pillBgTex.SetPixel(0, 0, new Color32(13, 16, 21, 232));
                _pillBgTex.Apply();
            }
            if (_pillBorderTex == null)
            {
                _pillBorderTex = new Texture2D(1, 1);
                _pillBorderTex.SetPixel(0, 0, new Color32(108, 232, 158, 220));
                _pillBorderTex.Apply();
            }
            if (_pillStyle == null)
            {
                _pillStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    richText = true
                };
                _pillStyle.normal.textColor = Color.white;
            }
        }
    }

    [HarmonyPatch(typeof(ArtyTacAidController), "StartTacAid")]
    internal static class ArtyTacAidTotRegisterPatch
    {
        private static void Postfix(ArtyTacAidController __instance)
        {
            TotSyncManager.EnsureInstance().RegisterArtyTacAid(__instance);
        }
    }

    [HarmonyPatch(typeof(AirStrikeTacAidController), "StartTacAid")]
    internal static class AirStrikeTacAidTotRegisterPatch
    {
        private static void Postfix(AirStrikeTacAidController __instance)
        {
            TotSyncManager.EnsureInstance().RegisterAirStrikeTacAid(__instance);
        }
    }

    [HarmonyPatch(typeof(ArtilleryAttackOrder), "IssueToPlatoon")]
    internal static class ArtilleryOrderTotRegisterPatch
    {
        private static readonly FieldInfo PosField = AccessTools.Field(typeof(ArtilleryAttackOrder), "position");

        private static void Postfix(ArtilleryAttackOrder __instance, PlatoonCore platoon)
        {
            if (__instance == null || platoon == null || PosField == null)
                return;
            Vector3 pos = (Vector3)PosField.GetValue(__instance);
            TotSyncManager.EnsureInstance().RegisterOnMapArtilleryOrder(platoon, pos);
        }
    }

    [HarmonyPatch(typeof(AbstractOrder), "IssueToPlatoon")]
    internal static class AbstractOrderTotPreEnqueuePatch
    {
        private static void Postfix(AbstractOrder __instance, PlatoonCore platoon)
        {
            // Runs right after ClearCommands(platoon) and right BEFORE concrete Order subclasses call platoon.ai.AddCommand(cmd)!
            TotSyncManager.EnsureInstance().TryEnqueueWaitForTotBeforeOrder(__instance, platoon);
        }
    }

    [HarmonyPatch(typeof(birdseye.Regiments.GUI.PlayerGUI.Command.CommandButtonController), "Update")]
    internal static class TotSyncBlockConflictingButtonHotkeyPatch
    {
        private static bool Prefix(birdseye.Regiments.GUI.PlayerGUI.Command.CommandButtonController __instance)
        {
            // Safeguard: If a user manually binds TotSyncArmHotkey to a key shared by a CommandPanel button (e.g. T = ArtyAttack),
            // prevent that CommandButtonController from stealing the keypress while actively plotting a TOT-compatible move/assault order!
            if ((object)__instance != null
                && Plugin.TotSyncArmHotkey != null
                && __instance.hotkeyCode != KeyCode.None
                && __instance.hotkeyCode == Plugin.TotSyncArmHotkey.Value
                && TotSyncManager.IsCompatibleAssaultOrMoveCuaActive()
                && Input.GetKeyDown(__instance.hotkeyCode))
            {
                return false;
            }
            return true;
        }
    }
}
