using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using birdseye;
using birdseye.Regiments;
using birdseye.Regiments.Aircraft;
using birdseye.Regiments.Audio;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Projectiles;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1.4 Runtime Coordinator: AA No-Escape Ambush Discipline (<c>Y</c> on Pure Dedicated AA Selections).
    /// - Multiplexes onto the contextual <c>Y</c> slot ONLY when 100% of selected valid platoons are dedicated
    ///   ground AA / SHORAD / SPAAG / SAM batteries (never hijacking Shoot &amp; Scoot on tanks, IFVs with roof
    ///   12.7mm pintle MGs, mixed tank+AA groups, helicopters, or pure indirect artillery).
    /// - Keeps armed AA Ambush batteries on <see cref="eFireMode.HoldFire"/> until a spotted hostile
    ///   <see cref="AirUnitCore"/> (tracked in O(1) via <see cref="GameQueries.airUnits"/>) or spotted hostile
    ///   helicopter enters &lt;= 78% (<see cref="Plugin.AaAmbushEngageFraction"/>) of live AA weapon range, or a
    ///   spotted hostile ground platoon closes within 900m self-defense range.
    /// - Uses 105% re-hold hysteresis (<see cref="AaAmbushLogic.ShouldOpenFire"/>) so unmasked batteries finish
    ///   evading aircraft before returning to silent <see cref="eFireMode.HoldFire"/>.
    /// - Automatically disables AA Ambush on any platoon whose fire mode is manually toggled by the player via
    ///   vanilla <see cref="ChangeFireModeOrder"/> (<c>H</c> / HUD FireMode button), and never spends Tactical Aid
    ///   or Supply points.
    /// </summary>
    internal class AaAmbushController : MonoBehaviour
    {
        private const float EvalIntervalSeconds = 0.25f; // 4 Hz main-thread budget (< 0.05 ms/tick)
        private const int MaxScratchContacts = 128;

        private sealed class AmbushUnitState
        {
            public PlatoonCore platoon;
            public bool enabled;
            public bool currentlyOpenFire;
        }

        private sealed class AmbushTelemetryProxy : IActiveTacticalOrderTelemetry
        {
            public PlatoonCore Platoon { get; set; }
            public bool IsShootAndScoot => false;
            public bool IsPullingBack => true;
            public string StatusBadgeText { get; set; }
            public Vector3 CurrentDestination { get; set; }
            public Vector3 EstimatedFallbackPoint { get; set; }
        }

        private static AaAmbushController _instance;
        private static bool _isInternalFireModeSwitch;
        private static int _lastToggleFrame = -1;

        private readonly Dictionary<int, AmbushUnitState> _states = new Dictionary<int, AmbushUnitState>(32);
        private readonly List<int> _activeIds = new List<int>(16);
        private readonly Dictionary<int, AmbushTelemetryProxy> _telemetry = new Dictionary<int, AmbushTelemetryProxy>(16);
        private readonly HashSet<int> _toggleVisitedIds = new HashSet<int>();

        private readonly Vector3[] _hostileJetPositions = new Vector3[MaxScratchContacts];
        private readonly Vector3[] _hostileHeloPositions = new Vector3[MaxScratchContacts];
        private readonly Vector3[] _hostileGroundPositions = new Vector3[MaxScratchContacts];

        private float _nextEvalTime;
        private int _lastObservedAirUnitCount;

        private int _cachedBadgePct = -1;
        private string _cachedHoldBadge = "⌖ AA AMBUSH 78% • HOLD";
        private string _cachedOpenBadge = "⚡ AA AMBUSH 78% • OPEN";

        private string _toastText = string.Empty;
        private float _toastUntilUnscaled = -1f;
        private bool _toastIsActiveState;
        private GUIStyle _toastStyle;
        private Texture2D _toastBgTex;
        private Texture2D _toastBorderCyanTex;
        private Texture2D _toastBorderMutedTex;

        internal static bool IsInternalFireModeSwitch => _isInternalFireModeSwitch;

        public static AaAmbushController EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_AaAmbushController");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<AaAmbushController>();
            }
            return _instance;
        }

        private void Awake()
        {
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;

            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;

            if (_toastBgTex != null) Destroy(_toastBgTex);
            if (_toastBorderCyanTex != null) Destroy(_toastBorderCyanTex);
            if (_toastBorderMutedTex != null) Destroy(_toastBorderMutedTex);
        }

        private void OnBattleSceneUnloading()
        {
            _states.Clear();
            _activeIds.Clear();
            _telemetry.Clear();
            _toggleVisitedIds.Clear();
            _nextEvalTime = 0f;
            _lastObservedAirUnitCount = 0;
            _toastText = string.Empty;
            _toastUntilUnscaled = -1f;
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if ((object)plt == null)
                return;

            int id = plt.cachedInstanceID;
            _states.Remove(id);
            _activeIds.Remove(id);
            ClearTelemetry(plt, id);
        }

        public static float GetConfiguredEngageFraction()
        {
            float raw = Plugin.AaAmbushEngageFraction != null
                ? Plugin.AaAmbushEngageFraction.Value
                : AaAmbushLogic.DefaultEngageFraction;
            return AaAmbushLogic.ClampEngageFraction(raw);
        }

        public static int GetConfiguredEngagePercentInt()
        {
            return Mathf.RoundToInt(GetConfiguredEngageFraction() * 100f);
        }

        /// <summary>
        /// True ONLY for dedicated ground AA / SHORAD / SPAAG / SAM / SAMCompany platoons with primary
        /// anti-air weapons (<c>antiAirMult &gt; 0.5f</c>), strictly excluding MBTs/IFVs with roof 12.7mm
        /// pintle MGs, pure indirect artillery, supply units, HQ units, and helicopters.
        /// </summary>
        public static bool IsDedicatedAaPlatoon(PlatoonCore plt)
        {
            if ((object)plt == null || !plt.isNotNull || plt.isRetreating || (object)plt.parameters == null)
                return false;

            PlatoonParameters prm = plt.parameters;
            bool isPureArty = prm.isArtillery || FireAndDisplaceManager.IsPureIndirectArtilleryPlatoon(plt);
            bool isSupply = prm.isSupply;
            bool isHelo = prm.isHelicopter;
            bool isHq = prm.isHQ;

            bool isAaRole = prm.isAA
                || (prm.displayType == eDisplayType.Radar
                    && (object)plt.coyLeader != null
                    && plt.coyLeader.isNotNull
                    && (object)plt.coyLeader.parameters != null
                    && plt.coyLeader.parameters.isAA);

            if (!isAaRole || isPureArty || isSupply || isHelo || isHq)
                return false;

            ExtractAaWeaponProfile(
                plt,
                requireAvailableAmmo: false,
                out bool hasPrimaryAaWeapon,
                out float maxAaMult,
                out _,
                out _);

            return AaAmbushLogic.IsDedicatedAaPlatoonProfile(
                isAaRole,
                isPureArty,
                isSupply,
                isHelo,
                isHq,
                hasPrimaryAaWeapon,
                maxAaMult);
        }

        /// <summary>
        /// True when 1+ valid platoons are selected and EVERY selected platoon is a dedicated AA unit.
        /// </summary>
        public static bool IsCurrentSelectionPureDedicatedAa()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            int totalValid = 0;
            int dedicatedAa = 0;
            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if ((object)p == null || !p.isNotNull || p.isRetreating)
                    continue;

                totalValid++;
                if (IsDedicatedAaPlatoon(p))
                    dedicatedAa++;
            }

            return AaAmbushLogic.IsPureDedicatedAaSelection(totalValid, dedicatedAa);
        }

        public static bool IsAnySelectedAaAmbushEnabled()
        {
            if (_instance == null)
                return false;

            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if ((object)p != null && p.isNotNull && IsDedicatedAaPlatoon(p) && _instance.IsEnabledForPlatoonOrCompany(p))
                    return true;
            }
            return false;
        }

        public static void ToggleForCurrentSelection()
        {
            if (Time.frameCount == _lastToggleFrame)
                return;

            var mgr = EnsureInstance();
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return;

            _lastToggleFrame = Time.frameCount;
            bool targetState = !IsAnySelectedAaAmbushEnabled();
            mgr._toggleVisitedIds.Clear();

            PlatoonCore voicePlatoon = null;
            int affectedBatteries = 0;

            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if ((object)p == null || !p.isNotNull || p.isRetreating || !IsDedicatedAaPlatoon(p))
                    continue;

                if ((object)voicePlatoon == null)
                    voicePlatoon = p;

                if (mgr.SetAmbushStateForBatteryGroup(p, targetState, restoreOpenFireOnDisable: true))
                    affectedBatteries++;
            }

            if (affectedBatteries <= 0)
                return;

            int pct = GetConfiguredEngagePercentInt();
            if (targetState)
            {
                TacticalOrderWorldHUD.EnsureInstance();
                mgr._nextEvalTime = 0f;
                mgr.EvaluateAllActiveUnits();
                if ((object)voicePlatoon != null)
                    VoiceReportsManager.active?.AddVoiceReport(eVoiceReportTypes.Affirmative, voicePlatoon.voiceNationality);

                mgr.ShowToast(
                    $"<color=#6CCDF5><b>⌖ AA AMBUSH {pct}%: ON</b></color> <color=#CFD6E0>(HOLD FIRE UNTIL <= {pct}% WEZ OR 900M SELF-DEFENSE)</color>",
                    activeState: true,
                    durationSec: 3.1f);
            }
            else
            {
                mgr.ShowToast(
                    $"<color=#CFD6E0><b>⌖ AA AMBUSH {pct}%: OFF — STANDARD FIRE AT WILL RESTORED</b></color>",
                    activeState: false,
                    durationSec: 2.6f);
            }

            Plugin.DebugLog($"[AaAmbush] Selection toggled -> {(targetState ? "ON" : "OFF")} ({pct}% WEZ, units={mgr._activeIds.Count})");
        }

        internal void NotifyManualFireModeOrder(PlatoonCore plt)
        {
            if (_isInternalFireModeSwitch || (object)plt == null || !plt.isNotNull || !plt.isPlayerPlatoon)
                return;

            if (!IsEnabledForPlatoonOrCompany(plt))
                return;

            _toggleVisitedIds.Clear();
            SetAmbushStateForBatteryGroup(plt, enable: false, restoreOpenFireOnDisable: false);

            int pct = GetConfiguredEngagePercentInt();
            ShowToast(
                $"<color=#CFD6E0><b>⌖ AA AMBUSH {pct}%: OFF</b> ({TacticalEventBus.FormatPlatoonShortName(plt)} • Manual Fire Mode)</color>",
                activeState: false,
                durationSec: 2.4f);
            Plugin.DebugLog($"[AaAmbush] Disabled on '{plt.callsign}' due to manual ChangeFireModeOrder.");
        }

        public bool IsEnabledForPlatoon(PlatoonCore plt)
        {
            if ((object)plt == null || !plt.isNotNull)
                return false;
            return _states.TryGetValue(plt.cachedInstanceID, out AmbushUnitState st) && st.enabled;
        }

        private bool IsEnabledForPlatoonOrCompany(PlatoonCore plt)
        {
            if (IsEnabledForPlatoon(plt))
                return true;

            if ((object)plt.coyLeader != null && IsEnabledForPlatoon(plt.coyLeader))
                return true;

            var slaves = plt.leaderModule?.slavePlts;
            if (slaves != null)
            {
                for (int i = 0; i < slaves.Count; i++)
                {
                    if (IsEnabledForPlatoon(slaves[i]))
                        return true;
                }
            }

            return false;
        }

        private bool SetAmbushStateForBatteryGroup(PlatoonCore root, bool enable, bool restoreOpenFireOnDisable)
        {
            bool anyTouched = false;
            PlatoonCore leader = (root.isSlave && (object)root.coyLeader != null && root.coyLeader.isNotNull && IsDedicatedAaPlatoon(root.coyLeader))
                ? root.coyLeader
                : root;

            if (ApplyStateToSinglePlatoon(leader, enable, restoreOpenFireOnDisable))
                anyTouched = true;

            var slaves = leader.leaderModule?.slavePlts;
            if (slaves != null)
            {
                for (int i = 0; i < slaves.Count; i++)
                {
                    PlatoonCore slave = slaves[i];
                    if ((object)slave != null && slave.isNotNull && !slave.isRetreating)
                    {
                        if (ApplyStateToSinglePlatoon(slave, enable, restoreOpenFireOnDisable))
                            anyTouched = true;
                    }
                }
            }

            return anyTouched;
        }

        private bool ApplyStateToSinglePlatoon(PlatoonCore plt, bool enable, bool restoreOpenFireOnDisable)
        {
            if ((object)plt == null || !plt.isNotNull || !_toggleVisitedIds.Add(plt.cachedInstanceID))
                return false;

            int id = plt.cachedInstanceID;
            if (!_states.TryGetValue(id, out AmbushUnitState st))
            {
                if (!enable)
                    return false;

                st = new AmbushUnitState { platoon = plt };
                _states[id] = st;
            }

            st.platoon = plt;
            st.enabled = enable;

            if (enable)
            {
                st.currentlyOpenFire = false;
                if (!_activeIds.Contains(id))
                    _activeIds.Add(id);

                // Immediately silence battery on arming; EvaluateAllActiveUnits() will unmask on the same frame
                // if a hostile aircraft/helo is already inside <= 78% WEZ or ground threat <= 900m.
                SetPlatoonFireModeInternal(plt, eFireMode.HoldFire);
                RefreshCachedBadgeStrings();
                UpdateTelemetry(plt, id, _cachedHoldBadge);
            }
            else
            {
                st.currentlyOpenFire = false;
                _activeIds.Remove(id);
                ClearTelemetry(plt, id);

                if (restoreOpenFireOnDisable && (object)plt.fireMode != null && plt.fireMode.currentMode == eFireMode.HoldFire)
                {
                    SetPlatoonFireModeInternal(plt, eFireMode.FireAtWill);
                }
            }

            return true;
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            // Allow pre-arming with Y during Deployment phase or when CommandPanel button is hidden
            bool handledByHudButton = ShootAndScootButtonController.IsAnyActiveInHud
                                   && TacticalEventBus.IsTacticalGameplayInputAllowed();
            if (!handledByHudButton
                && TacticalEventBus.IsOverlayHotkeyInputAllowed()
                && !TacticalEventBus.IsAnyModifierIncludingShiftHeld())
            {
                KeyCode yKey = Plugin.ShootAndScootHotkey != null ? Plugin.ShootAndScootHotkey.Value : KeyCode.Y;
                if (yKey != KeyCode.None
                    && Input.GetKeyDown(yKey)
                    && !FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery()
                    && IsCurrentSelectionPureDedicatedAa())
                {
                    ToggleForCurrentSelection();
                }
            }

            if (_activeIds.Count == 0)
                return;

            // Strict 0% main-thread evaluation work while game simulation is paused
            if (Time.timeScale <= 0.0001f || Time.deltaTime <= 0f)
                return;

            int curAirCount = GameQueries.airUnits != null ? GameQueries.airUnits.Count : 0;
            if (curAirCount > _lastObservedAirUnitCount)
            {
                // Wake immediately on the exact frame a new AirUnitCore enters the airspace
                _nextEvalTime = 0f;
            }
            _lastObservedAirUnitCount = curAirCount;

            float now = Time.time;
            if (now < _nextEvalTime)
                return;

            _nextEvalTime = now + EvalIntervalSeconds;
            EvaluateAllActiveUnits();
        }

        private void EvaluateAllActiveUnits()
        {
            var player = GameQueries.activePlayer;
            if (player == null || _activeIds.Count == 0)
                return;

            RefreshCachedBadgeStrings();
            float engageFrac = GetConfiguredEngageFraction();

            // 1. Gather spotted hostile AirUnitCore contacts in O(1) from GameQueries.airUnits (zero FindObjectsOfType!)
            int jetCount = 0;
            var airList = GameQueries.airUnits;
            if (airList != null)
            {
                eSides playerSide = player.side;
                for (int i = 0; i < airList.Count && jetCount < MaxScratchContacts; i++)
                {
                    AirUnitCore air = airList[i];
                    if ((object)air == null || !air.coreInit)
                        continue;
                    if ((object)air.damage != null && air.damage.isDead)
                        continue;
                    if ((object)air.taController == null || (object)air.taController.caller == null)
                        continue;
                    if (air.side == playerSide)
                        continue;

                    // Strict Fog-of-War Fairness: only evaluate spotted & player-visible hostile aircraft
                    if (!air.IsSpotted() || !air.IsVisibleToPlr())
                        continue;

                    _hostileJetPositions[jetCount++] = air.GetPosition();
                }
            }

            // 2. Gather spotted hostile helicopters & ground threats from GameQueries.GetEnemyPlatoonsFor(player)
            int heloCount = 0;
            int groundCount = 0;
            var enemies = GameQueries.GetEnemyPlatoonsFor(player);
            if (enemies != null)
            {
                for (int i = 0; i < enemies.Count; i++)
                {
                    PlatoonCore enemy = enemies[i];
                    if ((object)enemy == null || !enemy.isNotNull || enemy.isRetreating || (object)enemy.parameters == null)
                        continue;

                    // Strict Fog-of-War Fairness: never unmask or react to unspotted enemies
                    if (!enemy.IsSpotted())
                        continue;

                    if (enemy.parameters.isHelicopter)
                    {
                        if (heloCount < MaxScratchContacts)
                            _hostileHeloPositions[heloCount++] = enemy.GetPosition();
                    }
                    else
                    {
                        if (groundCount < MaxScratchContacts)
                            _hostileGroundPositions[groundCount++] = enemy.GetPosition();
                    }
                }
            }

            // 3. Evaluate each active AA Ambush platoon
            for (int i = _activeIds.Count - 1; i >= 0; i--)
            {
                int id = _activeIds[i];
                if (!_states.TryGetValue(id, out AmbushUnitState st) || !st.enabled)
                {
                    _activeIds.RemoveAt(i);
                    continue;
                }

                PlatoonCore plt = st.platoon;
                if ((object)plt == null || !plt.isNotNull || plt.isRetreating)
                {
                    _activeIds.RemoveAt(i);
                    _states.Remove(id);
                    if ((object)plt != null)
                        ClearTelemetry(plt, id);
                    continue;
                }

                Command activeCmd = plt.ai?.commandStream?.activeCommand;
                if (activeCmd is ShootAndScootCommand)
                    continue;

                Vector3 pltPos = plt.GetPosition();

                // Extract live ammo-aware AA ranges for this platoon (or its SAMCompany launchers if leader is Radar)
                ExtractAaWeaponProfile(
                    plt,
                    requireAvailableAmmo: true,
                    out bool hasLiveAaAmmo,
                    out _,
                    out float maxAircraftRange,
                    out float maxHeloRange);

                if (!hasLiveAaAmmo)
                {
                    ExtractAaWeaponProfile(
                        plt,
                        requireAvailableAmmo: false,
                        out _,
                        out _,
                        out maxAircraftRange,
                        out maxHeloRange);
                }

                float nearestJetDist = FindNearestDistance3D(pltPos, _hostileJetPositions, jetCount);
                float nearestHeloDist = FindNearestDistance3D(pltPos, _hostileHeloPositions, heloCount);
                float nearestGroundDist = FindNearestDistance3D(pltPos, _hostileGroundPositions, groundCount);

                bool openForJet = maxAircraftRange > 0f && AaAmbushLogic.ShouldOpenFire(
                    st.currentlyOpenFire,
                    nearestJetDist,
                    maxAircraftRange,
                    engageFrac,
                    AaAmbushLogic.DefaultReholdFraction);

                bool openForHeloOrGround = AaAmbushLogic.ShouldOpenFireWithSelfDefense(
                    st.currentlyOpenFire,
                    nearestHeloDist,
                    maxHeloRange,
                    nearestGroundDist,
                    engageFrac,
                    AaAmbushLogic.DefaultReholdFraction,
                    AaAmbushLogic.DefaultGroundSelfDefenseRangeMeters);

                // Respect explicit player Right-Click target attack order (AttackCommand, distinct from AttackMoveCommand)
                bool explicitDirectTargetAttack = activeCmd != null && activeCmd.GetType() == typeof(AttackCommand);

                bool shouldOpen = openForJet || openForHeloOrGround || explicitDirectTargetAttack;
                st.currentlyOpenFire = shouldOpen;

                eFireMode desiredMode = shouldOpen ? eFireMode.FireAtWill : eFireMode.HoldFire;
                if ((object)plt.fireMode != null && plt.fireMode.currentMode != desiredMode)
                {
                    SetPlatoonFireModeInternal(plt, desiredMode);
                }

                UpdateTelemetry(plt, id, shouldOpen ? _cachedOpenBadge : _cachedHoldBadge);
            }
        }

        private static float FindNearestDistance3D(Vector3 origin, Vector3[] targets, int count)
        {
            if (count <= 0)
                return float.PositiveInfinity;

            float bestSq = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                Vector3 d = targets[i] - origin;
                float sq = d.x * d.x + d.y * d.y + d.z * d.z;
                if (sq < bestSq)
                    bestSq = sq;
            }

            return float.IsInfinity(bestSq) ? float.PositiveInfinity : Mathf.Sqrt(bestSq);
        }

        private static void ExtractAaWeaponProfile(
            PlatoonCore plt,
            bool requireAvailableAmmo,
            out bool hasPrimaryAaWeapon,
            out float maxAaMult,
            out float maxAircraftRange,
            out float maxHeloRange)
        {
            hasPrimaryAaWeapon = false;
            maxAaMult = 0f;
            maxAircraftRange = 0f;
            maxHeloRange = 0f;

            AccumulatePlatoonAaLinks(
                plt,
                requireAvailableAmmo,
                ref hasPrimaryAaWeapon,
                ref maxAaMult,
                ref maxAircraftRange,
                ref maxHeloRange);

            var slaves = plt.leaderModule?.slavePlts;
            if (slaves != null)
            {
                for (int i = 0; i < slaves.Count; i++)
                {
                    PlatoonCore slave = slaves[i];
                    if ((object)slave != null && slave.isNotNull && !slave.isRetreating)
                    {
                        AccumulatePlatoonAaLinks(
                            slave,
                            requireAvailableAmmo,
                            ref hasPrimaryAaWeapon,
                            ref maxAaMult,
                            ref maxAircraftRange,
                            ref maxHeloRange);
                    }
                }
            }
        }

        private static void AccumulatePlatoonAaLinks(
            PlatoonCore plt,
            bool requireAvailableAmmo,
            ref bool hasPrimaryAaWeapon,
            ref float maxAaMult,
            ref float maxAircraftRange,
            ref float maxHeloRange)
        {
            var links = plt.weaponQueries?.allProjLinks;
            if (links == null)
                return;

            for (int i = 0; i < links.Count; i++)
            {
                ProjectileLink pl = links[i];
                if (pl == null || (object)pl.projectile == null)
                    continue;

                if (requireAvailableAmmo && !pl.IsAmmoAvailable())
                    continue;

                ProjectileValues vals = (object)pl.projectile.values != null
                    ? pl.projectile.values
                    : pl.projectile.GetComponent<ProjectileValues>();
                ProjectileWarheads wh = (object)pl.projectile.warheads != null
                    ? pl.projectile.warheads
                    : pl.projectile.GetComponent<ProjectileWarheads>();

                if ((object)vals == null || (object)wh == null || vals.isIndirect)
                    continue;

                float range = vals.modMaxRange;
                if (range <= 400f || vals.antiAirMult <= AaAmbushLogic.MinAaWeaponMultiplier)
                    continue;

                bool hitsAircraft = wh.viableAgainst(eTargetType.Aircraft);
                bool hitsHelo = wh.viableAgainst(eTargetType.Helo);
                if (!hitsAircraft && !hitsHelo)
                    continue;

                hasPrimaryAaWeapon = true;
                if (vals.antiAirMult > maxAaMult)
                    maxAaMult = vals.antiAirMult;
                if (hitsAircraft && range > maxAircraftRange)
                    maxAircraftRange = range;
                if (hitsHelo && range > maxHeloRange)
                    maxHeloRange = range;
            }
        }

        private static void SetPlatoonFireModeInternal(PlatoonCore plt, eFireMode targetMode)
        {
            if ((object)plt == null || !plt.isNotNull || (object)plt.fireMode == null)
                return;

            _isInternalFireModeSwitch = true;
            try
            {
                plt.fireMode.SwitchTo(targetMode);
                if (targetMode == eFireMode.HoldFire)
                {
                    plt.ai?.SetPriorityTarget(null);
                    plt.attack?.AbortRequests();
                }
            }
            finally
            {
                _isInternalFireModeSwitch = false;
            }
        }

        private void RefreshCachedBadgeStrings()
        {
            int pct = GetConfiguredEngagePercentInt();
            if (pct == _cachedBadgePct)
                return;

            _cachedBadgePct = pct;
            _cachedHoldBadge = $"⌖ AA AMBUSH {pct}% • HOLD";
            _cachedOpenBadge = $"⚡ AA AMBUSH {pct}% • OPEN";
        }

        private void UpdateTelemetry(PlatoonCore plt, int id, string badgeText)
        {
            if (!_telemetry.TryGetValue(id, out AmbushTelemetryProxy proxy))
            {
                proxy = new AmbushTelemetryProxy();
                _telemetry[id] = proxy;
            }

            Vector3 pos = plt.cachedPosition;
            proxy.Platoon = plt;
            proxy.StatusBadgeText = badgeText;
            proxy.CurrentDestination = pos;
            proxy.EstimatedFallbackPoint = pos;
            ActiveTacticalOrderRegistry.Register(plt, proxy);
        }

        private void ClearTelemetry(PlatoonCore plt, int id)
        {
            if (_telemetry.TryGetValue(id, out AmbushTelemetryProxy proxy))
            {
                if ((object)plt != null)
                    ActiveTacticalOrderRegistry.Unregister(plt, proxy);
                _telemetry.Remove(id);
            }
        }

        private void ShowToast(string richText, bool activeState, float durationSec)
        {
            _toastText = richText ?? string.Empty;
            _toastIsActiveState = activeState;
            _toastUntilUnscaled = Time.unscaledTime + Mathf.Max(0.5f, durationSec);
        }

        private void OnGUI()
        {
            if (string.IsNullOrEmpty(_toastText) || Time.unscaledTime > _toastUntilUnscaled)
                return;

            // Strict HUD Screenshot Hygiene: hide all overlays when ToggleGUIUserAction is None or main HUD is hidden
            if (!GameQueries.isInScene
                || Event.current.type != EventType.Repaint
                || !TacticalEventBus.IsMainHudVisible()
                || !TacticalEventBus.IsWorldGuiVisible())
            {
                return;
            }

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out float virtualW, out _);
            try
            {
                EnsureToastStyles();
                const float w = 520f;
                const float h = 24f;
                float y = TacticalUiScaler.GetTopCenterToastY(isRefitToast: true) + 28f;
                Rect r = new Rect((virtualW - w) * 0.5f, y, w, h);

                Texture2D border = _toastIsActiveState ? _toastBorderCyanTex : _toastBorderMutedTex;
                GUI.DrawTexture(r, _toastBgTex);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), border);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 1.5f, r.width, 1.5f), border);
                GUI.Label(r, _toastText, _toastStyle);
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void EnsureToastStyles()
        {
            if (_toastBgTex == null)
            {
                _toastBgTex = new Texture2D(1, 1);
                _toastBgTex.SetPixel(0, 0, new Color(0.04f, 0.06f, 0.09f, 0.88f));
                _toastBgTex.Apply();
            }
            if (_toastBorderCyanTex == null)
            {
                _toastBorderCyanTex = new Texture2D(1, 1);
                _toastBorderCyanTex.SetPixel(0, 0, new Color32(108, 205, 245, 220));
                _toastBorderCyanTex.Apply();
            }
            if (_toastBorderMutedTex == null)
            {
                _toastBorderMutedTex = new Texture2D(1, 1);
                _toastBorderMutedTex.SetPixel(0, 0, new Color32(180, 192, 208, 175));
                _toastBorderMutedTex.Apply();
            }
            if (_toastStyle == null)
            {
                _toastStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    richText = true
                };
                _toastStyle.normal.textColor = Color.white;
            }
        }
    }

    /// <summary>
    /// Automatically disarms AA Ambush on any player platoon when the player manually clicks the vanilla
    /// Hold-Fire / Fire-At-Will button or presses the vanilla FireMode hotkey (<see cref="ChangeFireModeOrder"/>),
    /// ensuring the mod never overrides an explicit player fire-discipline decision.
    /// </summary>
    [HarmonyPatch(typeof(ChangeFireModeOrder), "IssueToPlatoon")]
    internal static class ChangeFireModeOrderManualRespectPatch
    {
        private static void Postfix(PlatoonCore platoon)
        {
            if (AaAmbushController.IsInternalFireModeSwitch || (object)platoon == null || !platoon.isPlayerPlatoon)
                return;

            AaAmbushController.EnsureInstance().NotifyManualFireModeOrder(platoon);
        }
    }
}
