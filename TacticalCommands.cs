using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.Units.WeaponSystems;
using birdseye.Regiments.Vision;

namespace RegimentsTacticalOrders
{
    public interface IActiveTacticalOrderTelemetry
    {
        PlatoonCore Platoon { get; }
        bool IsShootAndScoot { get; }
        bool IsPullingBack { get; }
        string StatusBadgeText { get; }
        Vector3 CurrentDestination { get; }
        Vector3 EstimatedFallbackPoint { get; }
    }

    internal static class ActiveTacticalOrderRegistry
    {
        private static readonly Dictionary<PlatoonCore, IActiveTacticalOrderTelemetry> ActiveOrders =
            new Dictionary<PlatoonCore, IActiveTacticalOrderTelemetry>(32);

        public static void Register(PlatoonCore plt, IActiveTacticalOrderTelemetry order)
        {
            if (plt != null && order != null)
                ActiveOrders[plt] = order;
        }

        public static void Unregister(PlatoonCore plt, IActiveTacticalOrderTelemetry order)
        {
            if (plt != null && ActiveOrders.TryGetValue(plt, out var cur) && cur == order)
                ActiveOrders.Remove(plt);
        }

        public static bool TryGet(PlatoonCore plt, out IActiveTacticalOrderTelemetry order)
        {
            if (plt != null)
                return ActiveOrders.TryGetValue(plt, out order);
            order = null;
            return false;
        }
    }

    /// <summary>
    /// Harmony hook on WeaponSystemBase.ProjectileSpawnedHandler so ShootAndScootCommand
    /// detects the exact moment any vehicle, helicopter, towed gun, or infantry squad fires.
    /// </summary>
    [HarmonyPatch(typeof(WeaponSystemBase), "ProjectileSpawnedHandler")]
    internal static class WeaponShotHook
    {
        private static readonly Dictionary<int, ShootAndScootCommand> ActiveShootCommands =
            new Dictionary<int, ShootAndScootCommand>(16);

        public static void Register(PlatoonCore platoon, ShootAndScootCommand cmd)
        {
            if ((object)platoon != null)
                ActiveShootCommands[platoon.cachedInstanceID] = cmd;
        }

        public static void Unregister(PlatoonCore platoon, ShootAndScootCommand cmd)
        {
            if ((object)platoon != null && ActiveShootCommands.TryGetValue(platoon.cachedInstanceID, out var current) && current == cmd)
                ActiveShootCommands.Remove(platoon.cachedInstanceID);
        }

        private static void Postfix(WeaponSystemBase __instance, ProjectileCore projectile)
        {
            if ((object)__instance == null)
                return;

            PlatoonCore shooter = __instance.platoon;
            if ((object)shooter == null)
                return;

            if (ActiveShootCommands.Count > 0 && ActiveShootCommands.TryGetValue(shooter.cachedInstanceID, out var cmd))
            {
                cmd.NotifyShotFired(projectile);
            }

            AcousticBearingTracker.OnProjectileSpawnedFastFilter(__instance, projectile);
        }
    }

    /// <summary>
    /// Behavior 1: Move toward a point until an enemy is spotted, then reverse outside that enemy's range.
    /// </summary>
    public class SpotAndPullBackCommand : MoveCommand, ITargetedCommand, IActiveTacticalOrderTelemetry
    {
        private enum eState
        {
            Advancing,
            PullingBack,
            Done
        }

        private eState _state;
        private Vector3 _activeTarget;
        private Vector3 _startOrigin;
        private readonly List<ITargetable> _spottedBuffer = new List<ITargetable>(8);

        public PlatoonCore Platoon => platoon;
        public bool IsShootAndScoot => false;
        public bool IsPullingBack => _state == eState.PullingBack;
        public Vector3 CurrentDestination => _activeTarget;

        public Vector3 EstimatedFallbackPoint
        {
            get
            {
                if (_state == eState.PullingBack)
                    return _activeTarget;
                Vector3 cur = platoon != null ? platoon.cachedPosition : _startOrigin;
                Vector3 back = (_startOrigin - _activeTarget);
                back.y = 0f;
                if (back.sqrMagnitude < 1f && platoon != null)
                    back = -platoon.cachedForwardXZ;
                if (back.sqrMagnitude < 0.01f)
                    back = Vector3.back;
                back.Normalize();
                float pull = Plugin.MinPullBackMeters != null ? Mathf.Max(150f, Plugin.MinPullBackMeters.Value) : 200f;
                return cur + back * pull;
            }
        }

        public string StatusBadgeText => _state == eState.PullingBack
            ? "◀ RECON PULL-BACK"
            : "◉ SPOT & PULL BACK";

        public SpotAndPullBackCommand(Vector3 point)
            : base(point)
        {
            _activeTarget = point;
        }

        public SpotAndPullBackCommand(Vector3 point, MoveCommandParameters parameters)
            : base(point, parameters)
        {
            _activeTarget = point;
        }

        public override void OnStart()
        {
            _state = eState.Advancing;
            _activeTarget = base.point;
            _startOrigin = platoon.cachedPosition;
            ActiveTacticalOrderRegistry.Register(platoon, this);
            issuedPathWalker = platoon.movement.MoveTo(base.point, base.mcp);
            Plugin.DebugLog($"[{platoon.callsign}] SpotAndPullBack started -> {base.point}");
        }

        public override void Execute(float deltaTime)
        {
            base.isExecuting = true;
            if (IsExecuted())
                return;

            switch (_state)
            {
                case eState.Advancing:
                    if (TacticalMath.HasAnySpottedEnemy(platoon))
                    {
                        TacticalMath.FillSpottedEnemies(platoon, _spottedBuffer);
                        if (_spottedBuffer.Count > 0)
                            TriggerPullBack(_spottedBuffer);
                    }
                    else if (platoon.movement.IsDestinationReached())
                    {
                        _state = eState.Done;
                    }
                    break;

                case eState.PullingBack:
                    if (platoon.movement.IsDestinationReached())
                    {
                        Plugin.DebugLog($"[{platoon.callsign}] SpotAndPullBack reached safe position.");
                        _state = eState.Done;
                    }
                    break;
            }
        }

        private void TriggerPullBack(List<ITargetable> spotted)
        {
            if (TacticalMath.TryComputeSafeReversePoint(
                platoon,
                spotted,
                forceMinPullBack: false,
                out Vector3 retreatPoint,
                out Quaternion facingRot,
                out _))
            {
                var reverseMcp = new MoveCommandParameters
                {
                    isReverse = true,
                    rotation = facingRot,
                    pfMode = ePathfindingMode.Direct
                };
                _activeTarget = retreatPoint;
                issuedPathWalker = platoon.movement.MoveTo(retreatPoint, reverseMcp);
                _state = eState.PullingBack;
                Plugin.DebugLog($"[{platoon.callsign}] Enemy spotted! Reversing to {retreatPoint}");
            }
            else
            {
                platoon.movement.Stop();
                platoon.movement.RotateTo(facingRot);
                _state = eState.Done;
                Plugin.DebugLog($"[{platoon.callsign}] Enemy spotted, already outside enemy range -> halting.");
            }
        }

        public override bool IsExecuted()
        {
            if (NullChecks.IsNull(platoon) || NullChecks.IsNull(platoon.movement))
                return true;
            return _state == eState.Done;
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
            return "Spot & Pull Back to " + _activeTarget.ToString();
        }

        public Vector3 GetCurrentTarget()
        {
            return _activeTarget;
        }
    }

    public class SpotAndPullBackOrder : AbstractMoveOrder
    {
        protected override Command IssueToPlatoon(PlatoonCore platoon)
        {
            base.IssueToPlatoon(platoon);
            int index = base.platoons.IndexOf(platoon);
            var cmd = new SpotAndPullBackCommand(movePoints[index], mcp);
            platoon.ai.AddCommand(cmd);
            return cmd;
        }
    }

    /// <summary>
    /// Behavior 2: Move to engage an enemy once (fire one volley), then reverse outside that enemy's range
    /// (temporarily holding fire while reversing to drop weapon-noise signature and break contact).
    /// </summary>
    public class ShootAndScootCommand : MoveCommand, ITargetedCommand, IActiveTacticalOrderTelemetry
    {
        private enum eState
        {
            Advancing,
            Engaging,
            FiringVolley,
            PullingBack,
            Done
        }

        private eState _state;
        private Vector3 _activeTarget;
        private Vector3 _startOrigin;
        private readonly List<ITargetable> _spottedBuffer = new List<ITargetable>(8);
        private ITargetable _explicitTarget;
        private float _firstShotTime;
        private bool _shotDetected;
        private float _repathCooldown;
        private eFireMode _priorFireMode = eFireMode.FireAtWill;
        private bool _appliedHoldFireForScoot;

        public PlatoonCore Platoon => platoon;
        public bool IsShootAndScoot => true;
        public bool IsPullingBack => _state == eState.PullingBack;
        public Vector3 CurrentDestination => _activeTarget;

        public Vector3 EstimatedFallbackPoint
        {
            get
            {
                if (_state == eState.PullingBack)
                    return _activeTarget;
                Vector3 cur = platoon != null ? platoon.cachedPosition : _startOrigin;
                Vector3 back = (_startOrigin - _activeTarget);
                back.y = 0f;
                if (back.sqrMagnitude < 1f && platoon != null)
                    back = -platoon.cachedForwardXZ;
                if (back.sqrMagnitude < 0.01f)
                    back = Vector3.back;
                back.Normalize();
                float pull = Plugin.MinPullBackMeters != null ? Mathf.Max(160f, Plugin.MinPullBackMeters.Value) : 200f;
                return cur + back * pull;
            }
        }

        private int _cachedVolleyTenths = -1;
        private string _cachedVolleyBadge = "";

        public string StatusBadgeText
        {
            get
            {
                switch (_state)
                {
                    case eState.Engaging:
                        return "⊕ AIMING VOLLEY";
                    case eState.FiringVolley:
                        float rem = Mathf.Max(0f, Mathf.Max(0.1f, Plugin.VolleyWindowSeconds.Value) - (Time.time - _firstShotTime));
                        int tenths = Mathf.RoundToInt(rem * 10f);
                        if (tenths != _cachedVolleyTenths)
                        {
                            _cachedVolleyTenths = tenths;
                            _cachedVolleyBadge = $"⚡ VOLLEY ({tenths * 0.1f:F1}s)";
                        }
                        return _cachedVolleyBadge;
                    case eState.PullingBack:
                        return _appliedHoldFireForScoot ? "◀ SCOOTING • SILENT" : "◀ SCOOTING BACK";
                    default:
                        return "⊕ SHOOT & SCOOT";
                }
            }
        }

        public ShootAndScootCommand(Vector3 point, MoveCommandParameters parameters, ITargetable explicitTarget = null, eFireMode? priorFireMode = null)
            : base(point, parameters)
        {
            _activeTarget = point;
            _explicitTarget = explicitTarget;
            _priorFireMode = priorFireMode ?? eFireMode.FireAtWill;
            _captureLiveFireModeOnStart = !priorFireMode.HasValue;
        }

        private readonly bool _captureLiveFireModeOnStart;

        public override void OnStart()
        {
            _state = eState.Advancing;
            _shotDetected = false;
            _firstShotTime = 0f;
            _repathCooldown = 0f;
            _appliedHoldFireForScoot = false;
            _cachedVolleyTenths = -1;
            _startOrigin = platoon.cachedPosition;

            // Capture live fire discipline right when ShootAndScootCommand actually begins executing
            // (so Shift-queueing Shoot & Scoot on a hidden HoldFire ambush unit never breaks ambush silence early!)
            if (_captureLiveFireModeOnStart && platoon.fireMode != null)
            {
                _priorFireMode = platoon.fireMode.currentMode;
            }

            platoon.fireMode.SwitchTo(eFireMode.FireAtWill);
            WeaponShotHook.Register(platoon, this);
            ActiveTacticalOrderRegistry.Register(platoon, this);

            if (_explicitTarget != null)
            {
                platoon.ai.SetPriorityTarget(_explicitTarget);
                _activeTarget = _explicitTarget.GetPosition();
            }
            else
            {
                _activeTarget = base.point;
            }

            if (HasEngageableTarget())
            {
                platoon.movement.Stop();
                _state = eState.Engaging;
                Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot: target already in range -> Engaging.");
            }
            else
            {
                issuedPathWalker = platoon.movement.MoveTo(_activeTarget, base.mcp);
                Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot advancing -> {_activeTarget}");
            }
        }

        public void NotifyShotFired(ProjectileCore projectile)
        {
            if (_state == eState.PullingBack || _state == eState.Done)
                return;

            if (!_shotDetected)
            {
                _shotDetected = true;
                _firstShotTime = Time.time;

                if (_state == eState.Advancing)
                {
                    platoon.movement.Stop();
                }

                _state = eState.FiringVolley;
                Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot: first shot fired! Waiting {Plugin.VolleyWindowSeconds.Value:F2}s for volley.");
            }
        }

        public override void Execute(float deltaTime)
        {
            base.isExecuting = true;
            if (IsExecuted())
                return;

            switch (_state)
            {
                case eState.Advancing:
                    if (_shotDetected)
                    {
                        _state = eState.FiringVolley;
                        break;
                    }

                    if (HasEngageableTarget())
                    {
                        platoon.movement.Stop();
                        _state = eState.Engaging;
                        Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot: engageable target found -> Engaging.");
                    }
                    else if (_explicitTarget != null)
                    {
                        if (!IsExplicitTargetStillValid())
                        {
                            _explicitTarget = null;
                            _state = eState.Done;
                            break;
                        }
                        _repathCooldown -= deltaTime;
                        if (_repathCooldown <= 0f)
                        {
                            _repathCooldown = 1.0f;
                            _activeTarget = _explicitTarget.GetPosition();
                            issuedPathWalker = platoon.movement.MoveTo(_activeTarget, base.mcp);
                        }
                    }
                    else if (platoon.movement.IsDestinationReached())
                    {
                        _state = eState.Done;
                    }
                    break;

                case eState.Engaging:
                    if (_shotDetected)
                    {
                        _state = eState.FiringVolley;
                        break;
                    }

                    if (!HasEngageableTarget())
                    {
                        if (_explicitTarget != null && !IsExplicitTargetStillValid())
                        {
                            _state = eState.Done;
                        }
                        else
                        {
                            _activeTarget = _explicitTarget != null ? _explicitTarget.GetPosition() : base.point;
                            issuedPathWalker = platoon.movement.MoveTo(_activeTarget, base.mcp);
                            _state = eState.Advancing;
                        }
                    }
                    break;

                case eState.FiringVolley:
                    float volleyWindow = Mathf.Max(0.1f, Plugin.VolleyWindowSeconds.Value);
                    if (Time.time - _firstShotTime >= volleyWindow)
                    {
                        BeginPullBack();
                    }
                    break;

                case eState.PullingBack:
                    if (platoon.movement.IsDestinationReached())
                    {
                        RestoreFireModeAfterScoot();
                        Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot completed pull-back.");
                        _state = eState.Done;
                    }
                    break;
            }
        }

        private void ApplySilentScootFireDiscipline()
        {
            if (Plugin.HoldFireDuringScoot != null && Plugin.HoldFireDuringScoot.Value && platoon != null && platoon.fireMode != null)
            {
                platoon.fireMode.SwitchTo(eFireMode.HoldFire);
                _appliedHoldFireForScoot = true;
            }
        }

        private void RestoreFireModeAfterScoot()
        {
            if (platoon != null && platoon.isNotNull && platoon.fireMode != null)
            {
                _appliedHoldFireForScoot = false;
                // Faithfully restore the unit's prior fire discipline (including HoldFire ambush units!)
                platoon.fireMode.SwitchTo(_priorFireMode);
            }
        }

        private bool IsExplicitTargetStillValid()
        {
            if (_explicitTarget == null)
                return false;
            if (_explicitTarget is PlatoonCore ep)
                return ep.isNotNull && !ep.isRetreating;
            return true;
        }

        private bool HasEngageableTarget()
        {
            if (_explicitTarget != null && IsExplicitTargetStillValid())
            {
                bool onlyKey = platoon.ammo != null && platoon.ammo.hasPrimaryAmmo && platoon.ammo.ammo01 > 0.1f;
                if (platoon.weaponQueries.IsUsableVsTarget(_explicitTarget, onlyKey))
                    return true;
            }

            var reportList = platoon?.vision?.platoonSensor?.reportList;
            if (reportList == null)
                return false;

            for (int i = 0; i < reportList.Count; i++)
            {
                VisibilityReport report = reportList[i];
                if (report != null
                    && report.visibility != eVisibility.NoLOS
                    && report.visEnt != null
                    && report.visEnt.spottable is ITargetable target
                    && platoon.weaponQueries.IsUsableVsTarget(target, onlyKeyWeapons: true))
                {
                    return true;
                }
            }
            return false;
        }

        private void BeginPullBack()
        {
            WeaponShotHook.Unregister(platoon, this);

            TacticalMath.FillSpottedEnemies(platoon, _spottedBuffer);
            if (_explicitTarget != null && IsExplicitTargetStillValid() && !_spottedBuffer.Contains(_explicitTarget))
            {
                _spottedBuffer.Add(_explicitTarget);
            }

            if (_spottedBuffer.Count > 0 && TacticalMath.TryComputeSafeReversePoint(
                platoon,
                _spottedBuffer,
                forceMinPullBack: true,
                out Vector3 retreatPoint,
                out Quaternion facingRot,
                out _))
            {
                ApplySilentScootFireDiscipline();
                var reverseMcp = new MoveCommandParameters
                {
                    isReverse = true,
                    rotation = facingRot,
                    pfMode = ePathfindingMode.Direct
                };
                _activeTarget = retreatPoint;
                issuedPathWalker = platoon.movement.MoveTo(retreatPoint, reverseMcp);
                _state = eState.PullingBack;
                Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot: volley done, reversing to {retreatPoint}");
                return;
            }

            Vector3 backDir = -platoon.cachedForwardXZ;
            if (backDir.sqrMagnitude < 0.01f) backDir = Vector3.back;
            backDir.Normalize();
            Vector3 fallbackPt = platoon.cachedPosition + backDir * Mathf.Max(100f, Plugin.MinPullBackMeters.Value);
            fallbackPt.y = platoon.cachedPosition.y;

            if (platoon.path != null && platoon.path.TryGetPathTo(fallbackPt, out _, ePathfindingMode.Direct))
            {
                ApplySilentScootFireDiscipline();
                var reverseMcp = new MoveCommandParameters
                {
                    isReverse = true,
                    rotation = platoon.cachedRotY,
                    pfMode = ePathfindingMode.Direct
                };
                _activeTarget = fallbackPt;
                issuedPathWalker = platoon.movement.MoveTo(fallbackPt, reverseMcp);
                _state = eState.PullingBack;
                Plugin.DebugLog($"[{platoon.callsign}] ShootAndScoot: target gone, fallback reverse to {fallbackPt}");
            }
            else
            {
                _state = eState.Done;
            }
        }

        public override bool IsExecuted()
        {
            if (NullChecks.IsNull(platoon) || NullChecks.IsNull(platoon.movement))
                return true;
            return _state == eState.Done;
        }

        public override void OnFinishExecution()
        {
            RestoreFireModeAfterScoot();
            WeaponShotHook.Unregister(platoon, this);
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnFinishExecution();
        }

        public override void OnAbortExecution()
        {
            RestoreFireModeAfterScoot();
            WeaponShotHook.Unregister(platoon, this);
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnAbortExecution();
        }

        public override string Info()
        {
            return "Shoot & Scoot to " + _activeTarget.ToString();
        }

        public Vector3 GetCurrentTarget()
        {
            return _activeTarget;
        }
    }

    public class ShootAndScootOrder : AbstractMoveOrder
    {
        public ITargetable explicitTarget;

        protected override Command IssueToPlatoon(PlatoonCore platoon)
        {
            base.IssueToPlatoon(platoon);
            int index = base.platoons.IndexOf(platoon);
            // Do NOT switch fireMode to FireAtWill prematurely here (would break HoldFire ambush silence on Shift-queue!);
            // ShootAndScootCommand.OnStart() captures live fireMode when execution actually begins and restores it after scooting.
            var cmd = new ShootAndScootCommand(movePoints[index], mcp, explicitTarget, priorFireMode: null);
            platoon.ai.AddCommand(cmd);
            return cmd;
        }
    }
}
