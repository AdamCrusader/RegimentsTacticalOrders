using System;
using System.Collections.Generic;
using System.Reflection;
using birdseye;
using birdseye.Regiments;
using birdseye.Regiments.Cameras;
using birdseye.Regiments.Commanders;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Platoons.Damage;
using birdseye.Regiments.Platoons.Modules;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.SceneManagement;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.Zones;
using HarmonyLib;
using RegimentsTacticalOrders;
using UnityEngine;

namespace Regiments.XODoctrineAI
{
    /// <summary>
    /// Runtime F6 Flank Screen &amp; Survive SOP controller, pooled 3D 120-degree teal forward-screen arc renderer,
    /// upper-right clickable [FLANK SCREEN: N PLTS] status pill + contact crisis flash, and Shift+F6 Enemy Doctrine UI.
    /// Enforces strict Fog-of-War fairness and clean lifecycle teardown on platoon removal / scene unload (Review Focus #5).
    /// </summary>
    public sealed class FlankScreenController : MonoBehaviour
    {
        private struct RecentThreatHit
        {
            public float RecordedAtSec;
            public bool IsAtgmThreat;
            public bool IsArmorPenetration;
            public bool HasThreatOrigin;
            public Float2 ThreatOriginPos;
        }

        private struct FlankAlertFlash
        {
            public bool Active;
            public int PlatoonId;
            public string Callsign;
            public string Summary;
            public float ExpiresAtUnscaledSec;
        }

        public static FlankScreenController Instance { get; private set; }

        private static readonly FieldInfo FiSmokeProtectionTimer =
            typeof(PlatoonSmokeCoverModule).GetField("protectionTimer", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly MethodInfo MiSmokeOnModeChange =
            typeof(PlatoonSmokeCoverModule).GetMethod("OnModeChange", BindingFlags.Instance | BindingFlags.NonPublic);

        private const int MaxPooledScreenArcs = 32;
        private const int ScreenArcCurveSubdivisions = 19;
        private const int ScreenArcVertexCount = ScreenArcCurveSubdivisions + 2; // left wing tick + 19 arc points + right wing tick
        private const float WingTickLengthMeters = 36f;
        private const float RecentHitMemorySeconds = 3.5f;
        private const float VehicleSmokeCooldownSeconds = 30.0f;
        private const float AlertBannerDurationSeconds = 6.5f;
        private const float ArcPulseDurationSeconds = 4.5f;

        private static readonly Color ScreenTealColor = new Color(0.10f, 0.88f, 0.82f, 0.88f);
        private static readonly Color ScreenAlertAmberColor = new Color(1.00f, 0.44f, 0.16f, 0.96f);

        private readonly Dictionary<int, SopPlatoonState> _sopRoster = new Dictionary<int, SopPlatoonState>(32);
        private readonly Dictionary<int, PlatoonCore> _platoonById = new Dictionary<int, PlatoonCore>(32);
        private readonly Dictionary<int, RecentThreatHit> _recentHitsByPlatoon = new Dictionary<int, RecentThreatHit>(32);
        private readonly Dictionary<int, float> _smokeCooldownUntilByPlatoon = new Dictionary<int, float>(32);
        private readonly List<int> _evalIdScratch = new List<int>(32);
        private readonly List<(int PlatoonId, Float2 CurrentPos, Float2 ForwardDir)> _selectionScratch =
            new List<(int PlatoonId, Float2 CurrentPos, Float2 ForwardDir)>(16);

        private GameObject _worldArcPoolRoot;
        private Material _arcMaterial;
        private readonly List<LineRenderer> _arcPool = new List<LineRenderer>(MaxPooledScreenArcs);
        private readonly Vector3[] _arcVerticesScratch = new Vector3[ScreenArcVertexCount];

        private float _battleClockSec;
        private float _evalAccumulatorSec;
        private bool _wasInActiveScene;
        private bool _isDoctrinePanelOpen;
        private static int _lastEscapeConsumedFrame = -1;
        private ToggleGUIUserAction.eGUIToggleModes _guiToggleMode = ToggleGUIUserAction.eGUIToggleModes.All;
        private FlankAlertFlash _activeAlert;
        private float _statusToastUntilUnscaledSec;
        private string _statusToastMessage = string.Empty;

        // Cached IMGUI resources
        private Texture2D _whiteTex;
        private GUIStyle _pillBtnStyle;
        private GUIStyle _alertBtnStyle;
        private GUIStyle _panelHeaderStyle;
        private GUIStyle _panelDescStyle;
        private GUIStyle _optionBtnStyle;
        private GUIStyle _activeOptionBtnStyle;
        private GUIStyle _toastStyle;

        internal int ActiveScreenedCount => _sopRoster.Count;
        internal bool IsDoctrinePanelOpen => _isDoctrinePanelOpen;

        private void Awake()
        {
            useGUILayout = false;
            Instance = this;
            EnsureWorldArcPool();
        }

        private void OnDestroy()
        {
            ClearAllSessionState();

            if (_worldArcPoolRoot != null)
            {
                Destroy(_worldArcPoolRoot);
                _worldArcPoolRoot = null;
            }

            if (_arcMaterial != null)
            {
                Destroy(_arcMaterial);
                _arcMaterial = null;
            }

            if (_whiteTex != null)
            {
                Destroy(_whiteTex);
                _whiteTex = null;
            }

            if (Instance == this)
                Instance = null;
        }

        private void Update()
        {
            bool inScene = GameQueries.isInScene && GameQueries.isSceneSetupDone;
            bool isUnloading = MapLoadingController.active != null && MapLoadingController.active.isUnloading;

            if (!inScene || isUnloading)
            {
                if (_wasInActiveScene || _sopRoster.Count > 0)
                {
                    ClearAllSessionState();
                    SkitterDoctrinePatches.ResetSessionState();
                }
                _wasInActiveScene = false;
                return;
            }

            if (!_wasInActiveScene)
            {
                _wasInActiveScene = true;
                _guiToggleMode = ToggleGUIUserAction.active != null
                    ? ToggleGUIUserAction.active.currentMode
                    : ToggleGUIUserAction.eGUIToggleModes.All;
            }

            HandleHotkeys();

            bool isPaused = PauseManager.active != null && PauseManager.active.isPaused;
            if (!isPaused && !GameQueries.isInDeployment)
            {
                float dt = Time.deltaTime;
                if (dt > 0f && !float.IsNaN(dt))
                {
                    _battleClockSec += dt;
                    _evalAccumulatorSec = Mathf.Min(_evalAccumulatorSec + dt, FlankScreenSopBrain.EvaluationIntervalSeconds * 2f);
                    while (_evalAccumulatorSec >= FlankScreenSopBrain.EvaluationIntervalSeconds)
                    {
                        _evalAccumulatorSec -= FlankScreenSopBrain.EvaluationIntervalSeconds;
                        EvaluateAllScreenedPlatoonsTick();
                    }
                }
            }

            Update3DScreenArcs();
        }

        public void ClearAllSessionState()
        {
            _sopRoster.Clear();
            _platoonById.Clear();
            _recentHitsByPlatoon.Clear();
            _smokeCooldownUntilByPlatoon.Clear();
            _evalIdScratch.Clear();
            _selectionScratch.Clear();
            _activeAlert = default;
            _isDoctrinePanelOpen = false;
            _statusToastUntilUnscaledSec = 0f;
            _statusToastMessage = string.Empty;
            _battleClockSec = 0f;
            _evalAccumulatorSec = 0f;
            HideAllPooledArcs();
        }

        internal void OnGuiToggleModeChanged(ToggleGUIUserAction.eGUIToggleModes mode)
        {
            _guiToggleMode = mode;
            if (mode != ToggleGUIUserAction.eGUIToggleModes.All)
            {
                _isDoctrinePanelOpen = false;
            }

            if (mode == ToggleGUIUserAction.eGUIToggleModes.None)
            {
                HideAllPooledArcs();
            }
        }

        internal void NotifyPlatoonRemoved(PlatoonCore plt)
        {
            if (plt == null)
                return;

            int id = ResolvePlatoonId(plt);
            RemovePlatoonById(id);
        }

        private void RemovePlatoonById(int platoonId)
        {
            FlankScreenSopBrain.RemovePlatoon(_sopRoster, platoonId);
            _platoonById.Remove(platoonId);
            _recentHitsByPlatoon.Remove(platoonId);
            _smokeCooldownUntilByPlatoon.Remove(platoonId);

            if (_activeAlert.Active && _activeAlert.PlatoonId == platoonId)
            {
                _activeAlert.Active = false;
            }
        }

        internal void NotifyOrderIssued(PlatoonCore plt, bool isInternalSopOrder)
        {
            if (plt == null || _sopRoster.Count == 0 || !IsPlayerControlledPlatoon(plt))
                return;

            int platoonId = ResolvePlatoonId(plt);
            if (FlankScreenSopBrain.HandleOrderIssued(_sopRoster, platoonId, isInternalSopOrder))
            {
                _platoonById.Remove(platoonId);
                _recentHitsByPlatoon.Remove(platoonId);
                XoPlugin.DebugLog($"[{ResolveCallsign(plt)}] Detached from F6 Flank Screen SOP on manual player order.");
            }
        }

        internal void NotifyPlatoonDirectDamage(
            PlatoonDamage platoonDmg,
            ProjectileAssignment assignment,
            DirectHitData hitData,
            DamageData result)
        {
            if (_sopRoster.Count == 0 || platoonDmg == null || result == null)
                return;

            PlatoonCore plt = platoonDmg.platoon;
            if (!IsLivePlatoon(plt) || !IsPlayerControlledPlatoon(plt))
                return;

            int platoonId = ResolvePlatoonId(plt);
            if (!_sopRoster.ContainsKey(platoonId))
                return;

            bool isAtgm = IsAtgmDirectStrike(assignment, hitData);
            bool isArmorPen = result.didPenetrate || result.damage >= 3.0f;
            if (!isAtgm && !isArmorPen)
                return;

            bool hasOrigin = TryResolveFoWSafeDirectThreatOrigin(plt, assignment, hitData.direction, out Float2 originPos);
            RecordRecentThreat(platoonId, isAtgm, isArmorPen, hasOrigin, originPos);
        }

        internal void NotifyPlatoonAreaDamage(
            PlatoonDamage platoonDmg,
            AreaDamage areaDamage,
            Vector3 impactPoint,
            DamageData result)
        {
            if (_sopRoster.Count == 0 || platoonDmg == null || areaDamage == null || result == null)
                return;

            // Only react to heavy artillery / rocket / mortar direct hits, never minor splash scratches.
            if (result.damage < 4.0f)
                return;

            PlatoonCore plt = platoonDmg.platoon;
            if (!IsLivePlatoon(plt) || !IsPlayerControlledPlatoon(plt))
                return;

            int platoonId = ResolvePlatoonId(plt);
            if (!_sopRoster.ContainsKey(platoonId))
                return;

            Float2 originPos;
            PlatoonCore shooter = areaDamage.assignment != null
                ? areaDamage.assignment.shooter
                : areaDamage.linkedPlatoon;

            if (IsLivePlatoon(shooter) && IsEnemySpottedByPlayer(shooter))
            {
                Vector3 sp = shooter.cachedPosition;
                originPos = new Float2(sp.x, sp.z);
            }
            else
            {
                // Strictly physical impact point on friendly hull (zero unspotted shooter leak).
                originPos = new Float2(impactPoint.x, impactPoint.z);
            }

            RecordRecentThreat(platoonId, isAtgm: false, isArmorPen: true, hasOrigin: true, originPos);
        }

        private void RecordRecentThreat(
            int platoonId,
            bool isAtgm,
            bool isArmorPen,
            bool hasOrigin,
            Float2 originPos)
        {
            if (_recentHitsByPlatoon.TryGetValue(platoonId, out RecentThreatHit existing)
                && (_battleClockSec - existing.RecordedAtSec) <= RecentHitMemorySeconds)
            {
                existing.RecordedAtSec = _battleClockSec;
                existing.IsAtgmThreat |= isAtgm;
                existing.IsArmorPenetration |= isArmorPen;
                if (hasOrigin)
                {
                    existing.HasThreatOrigin = true;
                    existing.ThreatOriginPos = originPos;
                }
                _recentHitsByPlatoon[platoonId] = existing;
                return;
            }

            _recentHitsByPlatoon[platoonId] = new RecentThreatHit
            {
                RecordedAtSec = _battleClockSec,
                IsAtgmThreat = isAtgm,
                IsArmorPenetration = isArmorPen,
                HasThreatOrigin = hasOrigin,
                ThreatOriginPos = originPos
            };
        }

        private void HandleHotkeys()
        {
            if (GameController.active != null && GameController.active.isEndOfSession)
            {
                if (_isDoctrinePanelOpen)
                    _isDoctrinePanelOpen = false;
                return;
            }

            if (_isDoctrinePanelOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                _isDoctrinePanelOpen = false;
                _lastEscapeConsumedFrame = Time.frameCount;
                return;
            }

            if (InputStateController.active != null && InputStateController.active.isInputDisabled)
                return;

            KeyCode sopKey = XoPlugin.FlankScreenHotkey != null ? XoPlugin.FlankScreenHotkey.Value : KeyCode.F6;
            KeyCode docKey = XoPlugin.DoctrineSelectorHotkey != null ? XoPlugin.DoctrineSelectorHotkey.Value : KeyCode.F6;

            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrlOrAlt = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

            if (ctrlOrAlt)
                return;

            bool doctrinePressed = (docKey == sopKey)
                ? (shiftHeld && Input.GetKeyDown(docKey))
                : Input.GetKeyDown(docKey);

            if (doctrinePressed)
            {
                _isDoctrinePanelOpen = !_isDoctrinePanelOpen;
                return;
            }

            if (!shiftHeld && Input.GetKeyDown(sopKey))
            {
                ToggleFlankScreenOnCurrentSelection();
            }
        }

        internal static bool ShouldConsumeBattleEscape()
        {
            if (_lastEscapeConsumedFrame == Time.frameCount)
                return true;

            if (Instance != null && Instance._isDoctrinePanelOpen)
            {
                Instance._isDoctrinePanelOpen = false;
                _lastEscapeConsumedFrame = Time.frameCount;
                return true;
            }

            return false;
        }

        private void ToggleFlankScreenOnCurrentSelection()
        {
            _selectionScratch.Clear();
            PlayerCommander player = GameQueries.activePlayer;
            List<PlatoonCore> selectedList = player != null && player.selection != null
                ? player.selection.list
                : null;

            var validPlatoons = new List<PlatoonCore>(16);
            if (selectedList != null)
            {
                for (int i = 0; i < selectedList.Count; i++)
                {
                    PlatoonCore plt = selectedList[i];
                    if (!IsEligibleForFlankScreen(plt))
                        continue;

                    int id = ResolvePlatoonId(plt);
                    Vector3 pos = plt.cachedPosition;
                    Vector3 fwd = plt.cachedForwardXZ;
                    _selectionScratch.Add((id, new Float2(pos.x, pos.z), new Float2(fwd.x, fwd.z)));
                    validPlatoons.Add(plt);
                }
            }

            if (_selectionScratch.Count == 0)
            {
                ShowToast(_sopRoster.Count > 0
                    ? $"FLANK SCREEN ACTIVE ({_sopRoster.Count} PLT{(_sopRoster.Count == 1 ? "" : "S")}) — SELECT UNITS TO TOGGLE"
                    : "SELECT FRIENDLY GROUND PLATOONS TO ASSIGN F6 FLANK SCREEN SOP");
                return;
            }

            int beforeCount = _sopRoster.Count;
            int afterCount = FlankScreenSopBrain.ToggleSelection(_sopRoster, _selectionScratch, _battleClockSec);

            for (int i = 0; i < validPlatoons.Count; i++)
            {
                PlatoonCore plt = validPlatoons[i];
                int id = ResolvePlatoonId(plt);
                if (_sopRoster.ContainsKey(id))
                {
                    _platoonById[id] = plt;
                }
                else
                {
                    _platoonById.Remove(id);
                    _recentHitsByPlatoon.Remove(id);
                }
            }

            if (afterCount >= beforeCount)
            {
                ShowToast($"FLANK SCREEN SOP ENGAGED ({afterCount} PLT{(afterCount == 1 ? "" : "S")})");
                XoPlugin.DebugLog($"F6 Flank Screen SOP engaged on selection -> {afterCount} screened platoons.");
            }
            else
            {
                ShowToast(afterCount > 0
                    ? $"DETACHED SELECTION — {afterCount} PLT{(afterCount == 1 ? "" : "S")} STILL SCREENING"
                    : "FLANK SCREEN SOP DISENGAGED");
                XoPlugin.DebugLog($"F6 Flank Screen SOP toggled off selection -> {afterCount} screened platoons.");
            }
        }

        private void EvaluateAllScreenedPlatoonsTick()
        {
            if (_sopRoster.Count == 0)
                return;

            _evalIdScratch.Clear();
            foreach (KeyValuePair<int, SopPlatoonState> kv in _sopRoster)
            {
                _evalIdScratch.Add(kv.Key);
            }

            for (int i = 0; i < _evalIdScratch.Count; i++)
            {
                int platoonId = _evalIdScratch[i];
                if (!_sopRoster.TryGetValue(platoonId, out SopPlatoonState state))
                    continue;

                if (!_platoonById.TryGetValue(platoonId, out PlatoonCore plt) || !IsEligibleForFlankScreen(plt))
                {
                    RemovePlatoonById(platoonId);
                    continue;
                }

                SopPlatoonSnap snap = BuildFoWSafeSnapshot(platoonId, plt);
                SopDecision decision = FlankScreenSopBrain.EvaluatePlatoon(state, snap, _battleClockSec);
                if (decision.Reaction == eSopReaction.HoldPost)
                    continue;

                // Clear consumed hit trigger once acted upon so post-cooldown ticks evaluate fresh state.
                _recentHitsByPlatoon.Remove(platoonId);
                ExecuteSurvivalDecision(platoonId, plt, state, decision);
            }
        }

        private SopPlatoonSnap BuildFoWSafeSnapshot(int platoonId, PlatoonCore plt)
        {
            Vector3 pos3 = plt.cachedPosition;
            Vector3 fwd3 = plt.cachedForwardXZ;
            Float2 curPos = new Float2(pos3.x, pos3.z);
            Float2 fwdDir = new Float2(fwd3.x, fwd3.z);

            float health01 = plt.health != null ? Mathf.Clamp01(plt.health.relativeHP) : 1.0f;
            bool isPanicked = plt.suppression != null && plt.suppression.currentState == eSupressionState.Panic;
            float ammo01 = plt.ammo != null ? Mathf.Clamp01(plt.ammo.minAmmo01) : 1.0f;
            bool hasSmoke = IsVehicleSmokeReady(platoonId, plt);

            bool isUnderAtgm = false;
            bool tookArmorPen = false;
            bool hasOrigin = false;
            Float2 threatOrigin = Float2.Zero;

            if (_recentHitsByPlatoon.TryGetValue(platoonId, out RecentThreatHit hit))
            {
                if ((_battleClockSec - hit.RecordedAtSec) <= RecentHitMemorySeconds)
                {
                    isUnderAtgm = hit.IsAtgmThreat;
                    tookArmorPen = hit.IsArmorPenetration;
                    hasOrigin = hit.HasThreatOrigin;
                    threatOrigin = hit.ThreatOriginPos;
                }
                else
                {
                    _recentHitsByPlatoon.Remove(platoonId);
                }
            }

            bool isOutgunned = EvaluateSpottedSuperiorThreat(plt, curPos, out bool hasSpottedOrigin, out Float2 spottedThreatPos);
            if (!hasOrigin && hasSpottedOrigin)
            {
                hasOrigin = true;
                threatOrigin = spottedThreatPos;
            }

            EvaluateCapturableZoneHoldStatus(plt, out bool isInActiveCapZone, out bool isSoleFriendlyInCapZone);

            return new SopPlatoonSnap(
                platoonId: platoonId,
                currentPos: curPos,
                forwardDir: fwdDir,
                health01: health01,
                isPanicked: isPanicked,
                isUnderAtgmThreat: isUnderAtgm,
                tookSuperiorArmorPenetration: tookArmorPen,
                isOutgunnedBySpottedThreat: isOutgunned,
                hasThreatOrigin: hasOrigin,
                threatOriginPos: threatOrigin,
                isInActiveCapZone: isInActiveCapZone,
                isSoleFriendlyInCapZone: isSoleFriendlyInCapZone,
                hasSmokeAvailable: hasSmoke,
                ammo01: ammo01,
                hasSpottedWeakEnemyTarget: false);
        }

        private bool EvaluateSpottedSuperiorThreat(
            PlatoonCore plt,
            Float2 myPos,
            out bool hasThreatOrigin,
            out Float2 threatOrigin)
        {
            hasThreatOrigin = false;
            threatOrigin = Float2.Zero;

            if (plt == null || plt.commander == null)
                return false;

            List<PlatoonCore> enemies = GameQueries.GetEnemyPlatoonsFor(plt.commander);
            if (enemies == null || enemies.Count == 0)
                return false;

            float baseMyGroundRange = 0f;
            if (plt.weaponQueries != null)
            {
                try
                {
                    baseMyGroundRange = plt.weaponQueries.GetViableMaximumRange(plt.targetType);
                }
                catch { }
            }

            bool isFragileReconOrLight = plt.parameters != null
                && (plt.parameters.isLandRecon || plt.parameters.isUnarmed || plt.parameters.isCarrier);

            float closestThreatDistSq = float.PositiveInfinity;

            for (int i = 0; i < enemies.Count; i++)
            {
                PlatoonCore enemy = enemies[i];
                // STRICT FOG-OF-WAR GATE: never inspect unspotted enemy platoons!
                if (!IsLivePlatoon(enemy) || enemy.isRetreating || !IsEnemySpottedByPlayer(enemy))
                    continue;

                if (enemy.parameters != null && (enemy.parameters.isUnarmed || enemy.parameters.isSupply || enemy.parameters.isArtillery))
                    continue;

                Vector3 ep = enemy.cachedPosition;
                Float2 enemyPos = new Float2(ep.x, ep.z);

                float enemyRangeVsMe = 0f;
                int enemyApVsMe = 0;
                if (enemy.weaponQueries != null)
                {
                    try
                    {
                        enemyRangeVsMe = enemy.weaponQueries.GetViableMaximumRange(plt);
                        enemyApVsMe = enemy.weaponQueries.GetMaximumAP(plt);
                    }
                    catch { }
                }

                // Compute friendly AP and viable range fresh per enemy target (never cache across different enemy target types!).
                int myApVsEnemy = 0;
                float myRangeVsEnemy = baseMyGroundRange;
                if (plt.weaponQueries != null)
                {
                    try
                    {
                        myApVsEnemy = plt.weaponQueries.GetMaximumAP(enemy);
                        myRangeVsEnemy = Mathf.Max(myRangeVsEnemy, plt.weaponQueries.GetViableMaximumRange(enemy));
                    }
                    catch { }
                }

                bool hasDirectLos = false;
                if (plt.vision != null)
                {
                    try
                    {
                        hasDirectLos = plt.vision.HasLOS(enemy);
                    }
                    catch { }
                }

                var sample = new SpottedEnemyEngagementSample(
                    enemyPos: enemyPos,
                    enemyApVsMe: enemyApVsMe,
                    enemyRangeVsMe: enemyRangeVsMe,
                    myApVsEnemy: myApVsEnemy,
                    myRangeVsEnemy: myRangeVsEnemy,
                    hasDirectLos: hasDirectLos);

                if (FlankScreenSopBrain.IsOutgunnedBySpottedEnemy(myPos, isFragileReconOrLight, sample, out float dSq)
                    && dSq < closestThreatDistSq)
                {
                    closestThreatDistSq = dSq;
                    hasThreatOrigin = true;
                    threatOrigin = enemyPos;
                }
            }

            return hasThreatOrigin;
        }

        private static void EvaluateCapturableZoneHoldStatus(
            PlatoonCore plt,
            out bool isInActiveCapZone,
            out bool isSoleFriendlyInCapZone)
        {
            isInActiveCapZone = false;
            isSoleFriendlyInCapZone = false;

            ZoneManager zm = ZoneManager.active;
            if (zm == null || zm.objZones == null || plt == null)
                return;

            if (plt == null || !CanPlatoonCaptureZone(plt))
                return;

            ZoneList<ObjectiveZone> objZones = zm.objZones;
            for (int i = 0; i < objZones.Count; i++)
            {
                ObjectiveZone zone = objZones[i];
                if (zone == null || zone.core == null || !zone.core.isActive)
                    continue;

                if (!zone.IsCapturableBy(plt.side))
                    continue;

                ZonePlatoonLister lister = zone.core.pltLister;
                List<PlatoonCore> platoonsInZone = lister != null ? lister.platoons : null;
                if (platoonsInZone == null || !platoonsInZone.Contains(plt))
                    continue;

                isInActiveCapZone = true;
                int friendlyHolders = 0;
                for (int k = 0; k < platoonsInZone.Count; k++)
                {
                    PlatoonCore occupant = platoonsInZone[k];
                    if (!IsLivePlatoon(occupant) || occupant.isRetreating || occupant.side != plt.side)
                        continue;

                    if (CanPlatoonCaptureZone(occupant))
                        friendlyHolders++;
                }

                if (friendlyHolders <= 1)
                {
                    isSoleFriendlyInCapZone = true;
                    return;
                }
            }
        }

        private static bool CanPlatoonCaptureZone(PlatoonCore plt)
        {
            if (plt == null || plt.disableCapPoints || plt.parameters == null)
                return false;

            if (plt.parameters.isHelicopter || plt.parameters.isSupply || (int)plt.parameters.displayType == 15)
                return false;

            return true;
        }

        private void ExecuteSurvivalDecision(
            int platoonId,
            PlatoonCore plt,
            SopPlatoonState state,
            SopDecision decision)
        {
            if (decision.ShouldPopSmoke)
            {
                TryTriggerVehicleSmokeCover(platoonId, plt);
            }

            if (decision.ShouldIssueReverseOrder)
            {
                IssueInternalReverseMoveOrder(plt, state, decision);
            }

            if (decision.ShouldAlertPlayer)
            {
                string callsign = ResolveCallsign(plt);
                string actionLabel = decision.Reaction == eSopReaction.PopSmokeInPlaceAndAlert
                    ? "HOLDING CAP ZONE IN SMOKE"
                    : "SMOKE + 180M DEFILADE REVERSE";

                _activeAlert = new FlankAlertFlash
                {
                    Active = true,
                    PlatoonId = platoonId,
                    Callsign = callsign,
                    Summary = $"FLANK CONTACT: {callsign} — {actionLabel}",
                    ExpiresAtUnscaledSec = Time.unscaledTime + AlertBannerDurationSeconds
                };

                XoPlugin.DebugLog($"[{callsign}] SOP Reaction -> {decision.Reaction} (newAnchor={state.AnchorPos.X:0},{state.AnchorPos.Z:0})");
            }
        }

        private bool IsVehicleSmokeReady(int platoonId, PlatoonCore plt)
        {
            if (plt == null || plt.parameters == null || plt.parameters.unitParameters == null)
                return false;

            if (plt.parameters.unitParameters.retreatEffect == null)
                return false;

            if (_smokeCooldownUntilByPlatoon.TryGetValue(platoonId, out float cdUntil) && _battleClockSec < cdUntil)
                return false;

            PlatoonSmokeCoverModule smokeModule = plt.GetComponent<PlatoonSmokeCoverModule>();
            if (smokeModule == null)
                return false;

            if (FiSmokeProtectionTimer != null)
            {
                MBTimer timer = FiSmokeProtectionTimer.GetValue(smokeModule) as MBTimer;
                if (timer != null && !timer.isDone)
                    return false;
            }

            return true;
        }

        private void TryTriggerVehicleSmokeCover(int platoonId, PlatoonCore plt)
        {
            if (!IsVehicleSmokeReady(platoonId, plt) || MiSmokeOnModeChange == null)
                return;

            PlatoonSmokeCoverModule smokeModule = plt.GetComponent<PlatoonSmokeCoverModule>();
            if (smokeModule == null)
                return;

            try
            {
                // Activates vehicle smoke launchers + temporary retreat-smoke concealment affect via PlatoonSmokeCoverModule
                // without switching PlatoonModes into off-map ePltMode.Retreat.
                MiSmokeOnModeChange.Invoke(smokeModule, new object[] { ePltMode.Retreat, false });
                _smokeCooldownUntilByPlatoon[platoonId] = _battleClockSec + VehicleSmokeCooldownSeconds;
            }
            catch (Exception ex)
            {
                XoPlugin.DebugLog($"Smoke trigger warning on {ResolveCallsign(plt)}: {ex.Message}");
            }
        }

        private static void IssueInternalReverseMoveOrder(PlatoonCore plt, SopPlatoonState state, SopDecision decision)
        {
            if (!IsLivePlatoon(plt))
                return;

            Vector3 curPos = plt.cachedPosition;
            Vector3 rawDest = new Vector3(decision.DestinationPos.X, curPos.y, decision.DestinationPos.Z);
            Vector3 alignedDest = MapHeightQueries.GetAlignedPosition(rawDest, false);

            // Keep frontal armor oriented toward the threat vector while reversing 180m into defilade.
            Vector3 faceThreatVec = new Vector3(-decision.RetreatDirection.X, 0f, -decision.RetreatDirection.Z);
            Quaternion facingRot = faceThreatVec.sqrMagnitude > 1e-4f
                ? Quaternion.LookRotation(faceThreatVec.normalized, Vector3.up)
                : plt.cachedRotY;

            if (faceThreatVec.sqrMagnitude > 1e-4f)
            {
                Vector3 fn = faceThreatVec.normalized;
                state.ForwardDir = new Float2(fn.x, fn.z);
            }

            var reverseMcp = new MoveCommandParameters
            {
                isReverse = true,
                rotation = facingRot,
                pfMode = ePathfindingMode.Direct
            };

            var moveOrder = new MoveOrder();
            moveOrder.Init(plt, alignedDest, additiveCommand: false, mcp: reverseMcp);

            using (SopOrderScope.Enter())
            {
                moveOrder.Issue();
            }
        }

        private void EnsureWorldArcPool()
        {
            if (_worldArcPoolRoot != null)
                return;

            _worldArcPoolRoot = new GameObject("RegimentsXoFlankScreenArcPool");
            DontDestroyOnLoad(_worldArcPoolRoot);

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");

            if (shader != null)
            {
                _arcMaterial = new Material(shader)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
        }

        private LineRenderer AcquirePooledArc(int index)
        {
            EnsureWorldArcPool();
            while (_arcPool.Count <= index)
            {
                var go = new GameObject($"FlankScreenArc_{_arcPool.Count}");
                go.transform.SetParent(_worldArcPoolRoot.transform, worldPositionStays: false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.loop = false;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.alignment = LineAlignment.View;
                lr.numCornerVertices = 2;
                lr.numCapVertices = 2;
                lr.widthMultiplier = 2.4f;
                if (_arcMaterial != null)
                {
                    lr.sharedMaterial = _arcMaterial;
                }
                lr.enabled = false;
                _arcPool.Add(lr);
            }

            return _arcPool[index];
        }

        private void HideAllPooledArcs()
        {
            for (int i = 0; i < _arcPool.Count; i++)
            {
                LineRenderer lr = _arcPool[i];
                if (lr != null)
                {
                    lr.enabled = false;
                }
            }
        }

        private void Update3DScreenArcs()
        {
            bool allowArcs = XoPlugin.ShowScreenArcs == null || XoPlugin.ShowScreenArcs.Value;
            if (!allowArcs || _sopRoster.Count == 0 || _guiToggleMode == ToggleGUIUserAction.eGUIToggleModes.None)
            {
                HideAllPooledArcs();
                return;
            }

            float radius = XoPlugin.ScreenArcRadiusMeters != null
                ? Mathf.Clamp(XoPlugin.ScreenArcRadiusMeters.Value, 100f, 450f)
                : 220f;
            float halfArcRad = (FlankScreenSopBrain.ScreenArcDegrees * 0.5f) * Mathf.Deg2Rad;

            int activeArcIdx = 0;
            foreach (KeyValuePair<int, SopPlatoonState> kv in _sopRoster)
            {
                if (activeArcIdx >= MaxPooledScreenArcs)
                    break;

                if (!_platoonById.TryGetValue(kv.Key, out PlatoonCore plt) || !IsLivePlatoon(plt))
                    continue;

                SopPlatoonState state = kv.Value;
                Vector3 center = plt.cachedPosition;
                Vector3 fwd3 = plt.cachedForwardXZ;
                Float2 fwd = fwd3.sqrMagnitude > 1e-4f
                    ? new Float2(fwd3.x, fwd3.z).Normalized()
                    : state.ForwardDir;

                bool recentlyTriggered = (_battleClockSec - state.LastAlertSec) <= ArcPulseDurationSeconds;
                Color arcColor = recentlyTriggered
                    ? Color.Lerp(ScreenTealColor, ScreenAlertAmberColor, 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 9f))
                    : ScreenTealColor;

                Float2 leftDir = fwd.RotateRad(halfArcRad);
                Float2 rightDir = fwd.RotateRad(-halfArcRad);

                float innerWingRadius = Mathf.Max(40f, radius - WingTickLengthMeters);
                _arcVerticesScratch[0] = SampleTerrainPoint(center, leftDir * innerWingRadius);

                for (int s = 0; s < ScreenArcCurveSubdivisions; s++)
                {
                    float t = s / (float)(ScreenArcCurveSubdivisions - 1);
                    float angleRad = Mathf.Lerp(halfArcRad, -halfArcRad, t);
                    Float2 ray = fwd.RotateRad(angleRad);
                    _arcVerticesScratch[s + 1] = SampleTerrainPoint(center, ray * radius);
                }

                _arcVerticesScratch[ScreenArcVertexCount - 1] = SampleTerrainPoint(center, rightDir * innerWingRadius);

                LineRenderer lr = AcquirePooledArc(activeArcIdx++);
                lr.positionCount = ScreenArcVertexCount;
                lr.SetPositions(_arcVerticesScratch);
                lr.startColor = arcColor;
                lr.endColor = arcColor;
                lr.widthMultiplier = plt.isSelected ? 3.1f : 2.2f;
                lr.enabled = true;
            }

            for (int i = activeArcIdx; i < _arcPool.Count; i++)
            {
                LineRenderer lr = _arcPool[i];
                if (lr != null)
                    lr.enabled = false;
            }
        }

        private static Vector3 SampleTerrainPoint(Vector3 origin, Float2 offset)
        {
            Vector3 world = new Vector3(origin.x + offset.X, origin.y, origin.z + offset.Z);
            try
            {
                world.y = MapHeightQueries.GetCoarseHeightAt(world) + 2.0f;
            }
            catch
            {
                world.y = origin.y + 2.0f;
            }
            return world;
        }

        private void OnGUI()
        {
            if (!_wasInActiveScene || _guiToggleMode != ToggleGUIUserAction.eGUIToggleModes.All)
                return;

            bool showHud = XoPlugin.ShowSopHudPill == null || XoPlugin.ShowSopHudPill.Value;
            if (!showHud && !_isDoctrinePanelOpen)
                return;

            EnsureGuiStyles();

            float uiScale = Mathf.Clamp(Screen.height / 1080f, 0.5f, 2.5f);
            float vw = Screen.width / uiScale;
            Matrix4x4 prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));

            try
            {
                float rightMargin = 16f;
                // Positioned strictly below top-right Minimap + SPEED (TimeScalePanel) band in virtual 1080p coordinates
                float cursorY = 430f;

                // 1. Right-side clickable [FLANK SCREEN: N PLTS] SOP status pill
                if (showHud && _sopRoster.Count > 0)
                {
                    int n = _sopRoster.Count;
                    string pillLabel = n == 1
                        ? "[FLANK SCREEN: 1 PLT]"
                        : $"[FLANK SCREEN: {n} PLTS]";

                    Rect pillRect = new Rect(vw - 236f - rightMargin, cursorY, 236f, 28f);
                    DrawPanelFrame(pillRect, new Color(0.04f, 0.11f, 0.13f, 0.90f), ScreenTealColor);

                    if (GUI.Button(pillRect, pillLabel, _pillBtnStyle))
                    {
                        SelectAndFocusScreenedPlatoons();
                    }

                    cursorY += 34f;
                }

                // 2. Pulsing contact crisis alert flash when a screened flank takes ATGM / armor contact
                if (showHud && _activeAlert.Active)
                {
                    if (Time.unscaledTime >= _activeAlert.ExpiresAtUnscaledSec)
                    {
                        _activeAlert.Active = false;
                    }
                    else
                    {
                        float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 10f);
                        Color border = new Color(1.00f, 0.46f * pulse + 0.18f, 0.14f, 0.96f);
                        Rect alertRect = new Rect(vw - 332f - rightMargin, cursorY, 332f, 30f);
                        DrawPanelFrame(alertRect, new Color(0.20f, 0.06f, 0.03f, 0.93f), border);

                        if (GUI.Button(alertRect, _activeAlert.Summary, _alertBtnStyle))
                        {
                            FocusSingleScreenedPlatoon(_activeAlert.PlatoonId);
                        }

                        cursorY += 36f;
                    }
                }

                // 3. Brief status feedback toast on F6 toggle
                if (showHud && Time.unscaledTime < _statusToastUntilUnscaledSec && !string.IsNullOrEmpty(_statusToastMessage))
                {
                    Rect toastRect = new Rect(vw - 332f - rightMargin, cursorY, 332f, 24f);
                    DrawPanelFrame(toastRect, new Color(0.05f, 0.09f, 0.11f, 0.86f), new Color(0.20f, 0.72f, 0.70f, 0.70f));
                    GUI.Label(toastRect, _statusToastMessage, _toastStyle);
                    cursorY += 30f;
                }

                // 4. Shift+F6 Cold War Enemy Doctrine Selector panel (top-center below clock & VHF ticker, clear of F8 on right and F9 on left)
                if (_isDoctrinePanelOpen)
                {
                    DrawEnemyDoctrineSelectorPanel((vw - 324f) * 0.5f, 114f);
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void DrawEnemyDoctrineSelectorPanel(float x, float y)
        {
            Rect panelRect = new Rect(x, y, 324f, 188f);
            DrawPanelFrame(panelRect, new Color(0.05f, 0.08f, 0.11f, 0.95f), new Color(0.24f, 0.78f, 0.76f, 0.90f));

            GUI.Label(new Rect(x + 10f, y + 7f, 274f, 20f), "ENEMY SKITTER-AI DOCTRINE [SHIFT+F6]", _panelHeaderStyle);
            if (GUI.Button(new Rect(x + 292f, y + 6f, 24f, 20f), "X", _optionBtnStyle))
            {
                _isDoctrinePanelOpen = false;
                return;
            }

            eDoctrineProfile activeProfile = XoPlugin.GetActiveDoctrineProfile();
            DrawDoctrineOptionRow(
                new Rect(x + 10f, y + 34f, 304f, 44f),
                eDoctrineProfile.SovietDeepBattle,
                activeProfile,
                "Soviet Deep Battle",
                "3-plt 2nd-echelon massing, rolling HE/smoke, flank helos");

            DrawDoctrineOptionRow(
                new Rect(x + 10f, y + 83f, 304f, 44f),
                eDoctrineProfile.NatoActiveDefense,
                activeProfile,
                "NATO Active Defense",
                "2-plt rapid counter-mass, safe fire-support lead, AA skirt");

            DrawDoctrineOptionRow(
                new Rect(x + 10f, y + 132f, 304f, 44f),
                eDoctrineProfile.Vanilla,
                activeProfile,
                "Vanilla SkitterAI",
                "Default unmodded enemy swarm & artillery behavior");
        }

        private void DrawDoctrineOptionRow(
            Rect rowRect,
            eDoctrineProfile option,
            eDoctrineProfile activeProfile,
            string title,
            string subtitle)
        {
            bool isSelected = option == activeProfile;
            Color bg = isSelected
                ? new Color(0.08f, 0.24f, 0.24f, 0.95f)
                : new Color(0.09f, 0.12f, 0.15f, 0.88f);
            Color border = isSelected
                ? ScreenTealColor
                : new Color(0.26f, 0.34f, 0.40f, 0.75f);

            DrawPanelFrame(rowRect, bg, border);

            string label = isSelected ? $"●  {title}  [ACTIVE]" : $"○  {title}";
            if (GUI.Button(rowRect, string.Empty, GUIStyle.none))
            {
                XoPlugin.SetActiveDoctrineProfile(option);
                ShowToast($"ENEMY DOCTRINE: {title.ToUpperInvariant()}");
            }

            GUI.Label(
                new Rect(rowRect.x + 8f, rowRect.y + 4f, rowRect.width - 16f, 18f),
                label,
                isSelected ? _activeOptionBtnStyle : _optionBtnStyle);
            GUI.Label(
                new Rect(rowRect.x + 22f, rowRect.y + 22f, rowRect.width - 28f, 18f),
                subtitle,
                _panelDescStyle);
        }

        private void SelectAndFocusScreenedPlatoons()
        {
            if (_activeAlert.Active && _platoonById.ContainsKey(_activeAlert.PlatoonId))
            {
                FocusSingleScreenedPlatoon(_activeAlert.PlatoonId);
                return;
            }

            PlayerCommander player = GameQueries.activePlayer;
            if (player == null || player.selection == null)
                return;

            PlatoonCore firstLive = null;
            var toSelect = new List<PlatoonCore>(_platoonById.Count);
            foreach (KeyValuePair<int, PlatoonCore> kv in _platoonById)
            {
                if (IsLivePlatoon(kv.Value))
                {
                    toSelect.Add(kv.Value);
                    if (firstLive == null)
                        firstLive = kv.Value;
                }
            }

            if (toSelect.Count == 0)
                return;

            player.selection.Clear();
            player.selection.AddRange(toSelect, additive: false);

            if (firstLive != null && RegimentsCameraFocus.active != null)
            {
                RegimentsCameraFocus.active.SetPlatoonFocus(firstLive);
            }
        }

        private void FocusSingleScreenedPlatoon(int platoonId)
        {
            if (!_platoonById.TryGetValue(platoonId, out PlatoonCore plt) || !IsLivePlatoon(plt))
                return;

            PlayerCommander player = GameQueries.activePlayer;
            if (player != null && player.selection != null)
            {
                player.selection.Clear();
                player.selection.Add(plt, additive: false);
            }

            if (RegimentsCameraFocus.active != null)
            {
                RegimentsCameraFocus.active.SetPlatoonFocus(plt);
            }
        }

        private void ShowToast(string message, float durationSec = 3.2f)
        {
            _statusToastMessage = message ?? string.Empty;
            _statusToastUntilUnscaledSec = Time.unscaledTime + durationSec;
        }

        private void EnsureGuiStyles()
        {
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, mipChain: false)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply();
            }

            if (_pillBtnStyle != null)
                return;

            _pillBtnStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold,
                fontSize = 12
            };
            _pillBtnStyle.normal.textColor = new Color(0.58f, 0.99f, 0.94f, 1f);

            _alertBtnStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _alertBtnStyle.normal.textColor = new Color(1.00f, 0.84f, 0.55f, 1f);

            _panelHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _panelHeaderStyle.normal.textColor = new Color(0.62f, 0.98f, 0.94f, 1f);

            _panelDescStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontStyle = FontStyle.Normal,
                fontSize = 10
            };
            _panelDescStyle.normal.textColor = new Color(0.75f, 0.83f, 0.88f, 0.95f);

            _optionBtnStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _optionBtnStyle.normal.textColor = new Color(0.86f, 0.91f, 0.94f, 1f);

            _activeOptionBtnStyle = new GUIStyle(_optionBtnStyle);
            _activeOptionBtnStyle.normal.textColor = new Color(0.42f, 1.00f, 0.92f, 1f);

            _toastStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold,
                fontSize = 10
            };
            _toastStyle.normal.textColor = new Color(0.84f, 0.96f, 0.96f, 0.96f);
        }

        private void DrawPanelFrame(Rect rect, Color fillColor, Color borderColor)
        {
            Color prev = GUI.color;
            GUI.color = fillColor;
            GUI.DrawTexture(rect, _whiteTex);

            GUI.color = borderColor;
            GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 1.5f), _whiteTex);
            GUI.DrawTexture(new Rect(rect.x, rect.yMax - 1.5f, rect.width, 1.5f), _whiteTex);
            GUI.DrawTexture(new Rect(rect.x, rect.y, 2.5f, rect.height), _whiteTex);
            GUI.DrawTexture(new Rect(rect.xMax - 1.5f, rect.y, 1.5f, rect.height), _whiteTex);
            GUI.color = prev;
        }

        private static bool TryResolveFoWSafeDirectThreatOrigin(
            PlatoonCore victim,
            ProjectileAssignment assignment,
            Quaternion hitRotation,
            out Float2 originPos)
        {
            Vector3 vp = victim.cachedPosition;
            Float2 victimPos = new Float2(vp.x, vp.z);

            // Strictly check IsEnemySpottedByPlayer before reading shooter position (zero FoW leak).
            PlatoonCore shooter = assignment != null ? assignment.shooter : null;
            if (IsLivePlatoon(shooter) && IsEnemySpottedByPlayer(shooter))
            {
                Vector3 sp = shooter.cachedPosition;
                originPos = new Float2(sp.x, sp.z);
                return true;
            }

            // Unspotted shooter fallback: derive incoming direction strictly from physical hull impact rotation.
            Vector3 shotTravel = hitRotation * Vector3.forward;
            shotTravel.y = 0f;
            if (shotTravel.sqrMagnitude > 1e-4f)
            {
                Float2 travelDir = new Float2(shotTravel.x, shotTravel.z).Normalized();
                originPos = victimPos - travelDir * 600f;
                return true;
            }

            originPos = Float2.Zero;
            return false;
        }

        private static bool IsAtgmDirectStrike(ProjectileAssignment assignment, DirectHitData hitData)
        {
            if (assignment != null && assignment.isTargetInAir)
                return false;

            ProjectileCore proj = assignment != null ? assignment.projectile : null;
            if (proj != null && (proj.needsActiveGuidance || proj.movement is ProjectileMover_Guided))
                return true;

            if (hitData.isHeat && hitData.AP >= 12 && proj != null && proj.distFromSpawnToInitPos >= 800f)
                return true;

            return false;
        }

        private static bool IsEligibleForFlankScreen(PlatoonCore plt)
        {
            if (!IsLivePlatoon(plt) || plt.isRetreating || !IsPlayerControlledPlatoon(plt))
                return false;

            if (plt.parameters != null && (plt.parameters.isHelicopter || plt.parameters.isSupply))
                return false;

            return true;
        }

        internal static bool IsLivePlatoon(PlatoonCore plt)
        {
            if (plt == null || !plt.isNotNull)
                return false;

            if (plt.health != null && plt.health.isDead)
                return false;

            return true;
        }

        private static bool IsPlayerControlledPlatoon(PlatoonCore plt)
        {
            if (plt == null)
                return false;

            if (plt.isPlayerPlatoon)
                return true;

            return GameQueries.activePlayer != null && plt.commander == GameQueries.activePlayer;
        }

        private static bool IsEnemySpottedByPlayer(PlatoonCore enemy)
        {
            if (enemy == null)
                return false;

            try
            {
                return enemy.IsSpotted() && enemy.IsVisibleToPlr();
            }
            catch
            {
                return false;
            }
        }

        internal static int ResolvePlatoonId(PlatoonCore plt)
        {
            int raw = plt.cachedInstanceID != 0 ? plt.cachedInstanceID : plt.GetInstanceID();
            return raw >= 0 ? (raw + 1) : (Math.Abs(raw) + 1);
        }

        private static string ResolveCallsign(PlatoonCore plt)
        {
            if (plt == null)
                return "FLANK";

            if (!string.IsNullOrWhiteSpace(plt.callsign))
                return plt.callsign;

            if (plt.parameters != null && !string.IsNullOrWhiteSpace(plt.parameters.displayName))
                return plt.parameters.displayName;

            return $"PLT-{ResolvePlatoonId(plt)}";
        }
    }

    // =========================================================================
    // Harmony Patches [1..8] — Manual Order Detach, Damage, Removal & Lifecycle
    // =========================================================================

    [HarmonyPatch(typeof(AbstractOrder), nameof(AbstractOrder.Issue))]
    internal static class Patch_Xo_AbstractOrder_Issue
    {
        private static void Prefix(AbstractOrder __instance)
        {
            FlankScreenController ctrl = FlankScreenController.Instance;
            if (ctrl == null || ctrl.ActiveScreenedCount == 0 || __instance == null)
                return;

            List<PlatoonCore> platoons = __instance.platoons;
            if (platoons == null)
                return;

            bool isInternal = SopOrderScope.IsIssuing;
            for (int i = 0; i < platoons.Count; i++)
            {
                ctrl.NotifyOrderIssued(platoons[i], isInternal);
            }
        }
    }

    [HarmonyPatch(typeof(AbstractOrder), "IssueToPlatoon", new[] { typeof(PlatoonCore) })]
    internal static class Patch_Xo_AbstractOrder_IssueToPlatoon
    {
        private static void Prefix(PlatoonCore platoon)
        {
            FlankScreenController ctrl = FlankScreenController.Instance;
            if (ctrl == null || ctrl.ActiveScreenedCount == 0)
                return;

            ctrl.NotifyOrderIssued(platoon, SopOrderScope.IsIssuing);
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), nameof(PlatoonDamage.ReceiveDamage))]
    internal static class Patch_Xo_PlatoonDamage_ReceiveDamage
    {
        private static void Postfix(
            PlatoonDamage __instance,
            ProjectileAssignment assignment,
            DirectHitData hitData,
            DamageData __result)
        {
            FlankScreenController.Instance?.NotifyPlatoonDirectDamage(__instance, assignment, hitData, __result);
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), nameof(PlatoonDamage.ReceiveAreaDamage))]
    internal static class Patch_Xo_PlatoonDamage_ReceiveAreaDamage
    {
        private static void Postfix(
            PlatoonDamage __instance,
            AreaDamage areaDamage,
            Vector3 impactPoint,
            DamageData __result)
        {
            FlankScreenController.Instance?.NotifyPlatoonAreaDamage(__instance, areaDamage, impactPoint, __result);
        }
    }

    [HarmonyPatch(typeof(PlatoonCore), "RemovePlt")]
    internal static class Patch_Xo_PlatoonCore_RemovePlt
    {
        private static void Postfix(PlatoonCore __instance)
        {
            FlankScreenController.Instance?.NotifyPlatoonRemoved(__instance);
            SkitterDoctrinePatches.NotifyPlatoonRemoved(__instance);
        }
    }

    [HarmonyPatch(typeof(ToggleGUIUserAction), nameof(ToggleGUIUserAction.ApplyMode), new[] { typeof(ToggleGUIUserAction.eGUIToggleModes) })]
    internal static class Patch_Xo_ToggleGUIUserAction_ApplyMode
    {
        private static void Postfix(ToggleGUIUserAction.eGUIToggleModes mode)
        {
            FlankScreenController.Instance?.OnGuiToggleModeChanged(mode);
        }
    }

    [HarmonyPatch(typeof(MapLoadingController), nameof(MapLoadingController.UnloadActiveScene))]
    internal static class Patch_Xo_MapLoadingController_UnloadActiveScene
    {
        private static void Prefix()
        {
            FlankScreenController.Instance?.ClearAllSessionState();
            SkitterDoctrinePatches.ResetSessionState();
        }
    }

    [HarmonyPatch(typeof(GameController), nameof(GameController.UnloadSession))]
    internal static class Patch_Xo_GameController_UnloadSession
    {
        private static void Prefix()
        {
            FlankScreenController.Instance?.ClearAllSessionState();
            SkitterDoctrinePatches.ResetSessionState();
        }
    }

    [HarmonyPatch(typeof(PlatoonEventsController), nameof(PlatoonEventsController.OnCommandsCleared))]
    internal static class Patch_Xo_PlatoonEventsController_OnCommandsCleared
    {
        private static void Postfix(PlatoonEventsController __instance)
        {
            FlankScreenController ctrl = FlankScreenController.Instance;
            if (ctrl == null || ctrl.ActiveScreenedCount == 0 || __instance == null)
                return;

            PlatoonCore plt = __instance.platoon;
            if (plt != null && plt.isPlayerPlatoon && !SopOrderScope.IsIssuing)
            {
                ctrl.NotifyOrderIssued(plt, isInternalSopOrder: false);
            }
        }
    }

    [HarmonyPatch(typeof(SessionMenuUserAction), "ProcessEscape")]
    internal static class Patch_Xo_SessionMenuUserAction_ProcessEscape
    {
        private static bool Prefix()
        {
            return !FlankScreenController.ShouldConsumeBattleEscape();
        }
    }
}
