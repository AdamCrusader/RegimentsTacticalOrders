using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Atmospehrics;
using birdseye.Regiments.Commanders;
using birdseye.Regiments.GFX;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.TacAids;
using birdseye.Regiments.UserActions;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1.3 Runtime Coordinator:
    /// 1. Samples main-thread Night state (<see cref="GameQueries.isNight"/>, <see cref="StaticAtmosphereManager"/>,
    ///    and <see cref="NightToggler"/>), <see cref="WeatherController"/> normalized fog factor, and active burning
    ///    flare pools from <see cref="IlluminationManager.active"/> into immutable value-type arrays for
    ///    <see cref="TacticalVisionOverlay"/>'s background contour worker (zero off-thread Unity API access).
    /// 2. Manages Backlight Flare Aim-Snap (<c>M</c> toggle <see cref="BacklightSnapEnabled"/> default ON, or hold <c>Alt</c>)
    ///    when the player actively targets an Illumination Tactical Aid via <see cref="BuyTacAidUserAction"/> or
    ///    <see cref="SpawnTacAidUserAction"/>, drawing a terrain-draped pale-amber <c>BACKLIGHT SNAP</c> preview ring
    ///    and offsetting placement ~200m (<c>0.65 * illumRadius</c>) behind the spotted enemy while protecting
    ///    friendly non-thermal stealth units. Never auto-buys or auto-fires Tactical Aids.
    /// </summary>
    internal class NightIllumDirector : MonoBehaviour
    {
        public const int MaxTrackedFlares = 32;
        private const int MaxSnapPlatoons = 128;
        private const int PreviewRingSegments = 72;
        private const float ClearSkyFogBaseline = 0.08f;
        private const float DefaultIllumClusterEffectiveRadiusMeters = 1000f * IlluminationManager.lightRadiusFrac; // 900m
        private const float MaxAllowedIllumRadiusMeters = 2500f;

        private struct CachedTacAidIllumInfo
        {
            public bool isIllum;
            public float illumRadiusMeters;
        }

        private static NightIllumDirector _instance;

        private static readonly FieldInfo WeatherThisDataField =
            AccessTools.Field(typeof(WeatherController), "thisData");
        private static readonly FieldInfo WeatherNextDataField =
            AccessTools.Field(typeof(WeatherController), "nextData");

        private static readonly Type AbstractWarheadType =
            AccessTools.TypeByName("birdseye.Regiments.Projectiles.Warheads.AbstractWarhead");
        private static readonly Type AirburstWarheadType =
            AccessTools.TypeByName("birdseye.Regiments.Projectiles.Warheads.AirburstWarhead");
        private static readonly FieldInfo WarheadHitEffectField =
            AbstractWarheadType != null ? AccessTools.Field(AbstractWarheadType, "hitEffect") : null;
        private static readonly FieldInfo WarheadAirHitEffectField =
            AbstractWarheadType != null ? AccessTools.Field(AbstractWarheadType, "airHitEffect") : null;
        private static readonly FieldInfo WarheadExtraEffectsField =
            AbstractWarheadType != null ? AccessTools.Field(AbstractWarheadType, "extraEffects") : null;
        private static readonly FieldInfo AirburstEffectField =
            AirburstWarheadType != null ? AccessTools.Field(AirburstWarheadType, "airburstEffect") : null;

        private static int _environmentEpoch = 1;
        private static bool _sceneNightTogglerObserved;
        private static bool _sceneNightTogglerConfirmedNight;
        private static bool _inPlayerSpawnTacAidCursor;

        private readonly Dictionary<int, CachedTacAidIllumInfo> _tacAidInfoCache =
            new Dictionary<int, CachedTacAidIllumInfo>(32);

        private readonly Float2[] _spottedEnemiesScratch = new Float2[MaxSnapPlatoons];
        private readonly Float2[] _friendlyObserversScratch = new Float2[MaxSnapPlatoons];
        private readonly Float2[] _nonThermalFriendliesScratch = new Float2[MaxSnapPlatoons];
        private readonly Vector3[] _ringPointsScratch = new Vector3[PreviewRingSegments];

        private SpawnTacAidUserAction _trackedSpawnTacAidAction;
        private int _trackedSpawnTacAidFrame = -1;

        private bool _fallbackBacklightSnapEnabled = true;

        private Material _amberLineMat;
        private LineRenderer _snapPreviewRing;
        private LineRenderer _snapLeaderLine;
        private Float2 _cachedRingCenter = new Float2(float.NaN, float.NaN);
        private float _cachedRingRadius = -1f;

        private bool _hasActiveIllumPlacement;
        private bool _isSnapArmedThisFrame;
        private bool _hasValidSnapThisFrame;
        private eBacklightSnapStatus _snapStatusThisFrame;
        private Vector3 _snappedWorldThisFrame;
        private Vector3 _targetEnemyWorldThisFrame;
        private float _activeIllumRadiusThisFrame;

        private string _toastText = string.Empty;
        private float _toastUntilUnscaled = -1f;

        private GUIStyle _pillStyle;
        private Texture2D _pillBgTex;
        private Texture2D _pillAmberBorderTex;
        private Texture2D _pillWarnBorderTex;

        public static NightIllumDirector EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_NightIllumDirector");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<NightIllumDirector>();
            }
            return _instance;
        }

        public bool BacklightSnapEnabled
        {
            get => Plugin.BacklightSnapEnabled != null
                ? Plugin.BacklightSnapEnabled.Value
                : _fallbackBacklightSnapEnabled;
            set
            {
                _fallbackBacklightSnapEnabled = value;
                if (Plugin.BacklightSnapEnabled != null)
                {
                    Plugin.BacklightSnapEnabled.Value = value;
                    Plugin.SaveConfig();
                }
            }
        }

        public static int EnvironmentEpoch => _environmentEpoch;

        internal static void BumpEnvironmentEpoch()
        {
            unchecked
            {
                _environmentEpoch++;
            }
        }

        internal static void NotifyNightTogglerSetup(NightToggler toggler)
        {
            if ((object)toggler == null)
                return;

            _sceneNightTogglerObserved = true;
            bool anySubjectActive = false;
            if (toggler.subjects != null)
            {
                for (int i = 0; i < toggler.subjects.Count; i++)
                {
                    GameObject subj = toggler.subjects[i];
                    if ((object)subj != null && subj.activeSelf)
                    {
                        anySubjectActive = true;
                        break;
                    }
                }
            }

            if (toggler.mode == NightToggler.eMode.EnableIfNight && anySubjectActive)
                _sceneNightTogglerConfirmedNight = true;
            else if (toggler.mode == NightToggler.eMode.DisableIfNight && !anySubjectActive && toggler.subjects != null && toggler.subjects.Count > 0)
                _sceneNightTogglerConfirmedNight = true;

            BumpEnvironmentEpoch();
        }

        /// <summary>
        /// Main-thread-only sampler of current Night mode, normalized WeatherController fog [0..1], and flare/night epoch.
        /// </summary>
        public static void SampleMainThreadEnvironment(out bool isNight, out float fogFactor01, out int envEpoch)
        {
            var atmoMgr = StaticAtmosphereManager.active;
            if ((object)atmoMgr != null && (object)atmoMgr.currentAtmo != null)
            {
                isNight = GameQueries.isNight || atmoMgr.currentAtmo.isNight;
            }
            else
            {
                isNight = GameQueries.isNight || (_sceneNightTogglerObserved && _sceneNightTogglerConfirmedNight);
            }

            fogFactor01 = SampleNormalizedFogMainThread();
            envEpoch = _environmentEpoch;
        }

        private static float SampleNormalizedFogMainThread()
        {
            var wc = WeatherController.active;
            if ((object)wc == null)
                return 0f;

            try
            {
                var thisData = WeatherThisDataField?.GetValue(wc) as WeatherData;
                var nextData = WeatherNextDataField?.GetValue(wc) as WeatherData;

                float rawFog;
                if ((object)thisData != null && (object)nextData != null)
                {
                    float weightSum = thisData.blendVal + nextData.blendVal;
                    if (weightSum > 0.001f)
                    {
                        float t = Mathf.Clamp01(nextData.blendVal / weightSum);
                        rawFog = Mathf.Lerp(thisData.fogDensity, nextData.fogDensity, t);
                    }
                    else
                    {
                        rawFog = thisData.fogDensity;
                    }
                }
                else if ((object)thisData != null)
                {
                    rawFog = thisData.fogDensity;
                }
                else
                {
                    return 0f;
                }

                if (rawFog <= ClearSkyFogBaseline)
                    return 0f;

                return Mathf.Clamp01((rawFog - ClearSkyFogBaseline) / (1f - ClearSkyFogBaseline));
            }
            catch
            {
                return 0f;
            }
        }

        /// <summary>
        /// Main-thread-only snapshot of active burning flare clusters from <see cref="IlluminationManager.active"/>
        /// into a preallocated value-type buffer for off-thread contour worker consumption.
        /// </summary>
        public static int CaptureActiveFlaresMainThread(ActiveFlareSnapshot[] dstBuffer)
        {
            if (dstBuffer == null || dstBuffer.Length == 0)
                return 0;

            var illumMgr = IlluminationManager.active;
            if ((object)illumMgr == null || illumMgr.illumRounds == null || illumMgr.illumRounds.Count == 0)
                return 0;

            int written = 0;
            var rounds = illumMgr.illumRounds;
            for (int i = 0; i < rounds.Count && written < dstBuffer.Length; i++)
            {
                IllumClusterController cluster = rounds[i];
                if ((object)cluster == null || !cluster.isActiveAndEnabled)
                    continue;

                float effRadius = cluster.lightRadius * IlluminationManager.lightRadiusFrac;
                if (effRadius <= 5f)
                    continue;

                Vector3 pos = cluster.transform.position;
                dstBuffer[written++] = new ActiveFlareSnapshot(new Float2(pos.x, pos.z), effRadius * effRadius);
            }
            return written;
        }

        private void Awake()
        {
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
            InitializePreviewRenderers();
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;

            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            if (_amberLineMat != null) Destroy(_amberLineMat);
            if (_pillBgTex != null) Destroy(_pillBgTex);
            if (_pillAmberBorderTex != null) Destroy(_pillAmberBorderTex);
            if (_pillWarnBorderTex != null) Destroy(_pillWarnBorderTex);
        }

        private void OnBattleSceneUnloading()
        {
            _sceneNightTogglerObserved = false;
            _sceneNightTogglerConfirmedNight = false;
            _trackedSpawnTacAidAction = null;
            _trackedSpawnTacAidFrame = -1;
            _hasActiveIllumPlacement = false;
            _hasValidSnapThisFrame = false;
            _snapStatusThisFrame = eBacklightSnapStatus.None;
            _toastText = string.Empty;
            _toastUntilUnscaled = -1f;
            HidePreviewRenderers();
            BumpEnvironmentEpoch();
        }

        private void InitializePreviewRenderers()
        {
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
            _amberLineMat = new Material(sh)
            {
                name = "Mod_BacklightSnapAmberMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3112
            };

            Color ringCol = new Color(1.00f, 0.82f, 0.42f, 0.88f);
            Color leaderCol = new Color(1.00f, 0.82f, 0.42f, 0.68f);

            _snapPreviewRing = CreateLineRenderer("Mod_BacklightSnapRing", loop: true, PreviewRingSegments, 2.25f, ringCol);
            _snapLeaderLine = CreateLineRenderer("Mod_BacklightSnapLeader", loop: false, 2, 1.65f, leaderCol);
        }

        private LineRenderer CreateLineRenderer(string name, bool loop, int posCount, float width, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
            if (ignoreRaycast >= 0) go.layer = ignoreRaycast;

            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = loop;
            lr.alignment = LineAlignment.View;
            lr.textureMode = LineTextureMode.Stretch;
            lr.numCornerVertices = 2;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.lightProbeUsage = LightProbeUsage.Off;
            lr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            lr.sharedMaterial = _amberLineMat;
            lr.widthMultiplier = width;
            lr.positionCount = posCount;
            lr.startColor = color;
            lr.endColor = color;
            lr.enabled = false;
            return lr;
        }

        private void HidePreviewRenderers()
        {
            if (_snapPreviewRing != null && _snapPreviewRing.enabled)
                _snapPreviewRing.enabled = false;
            if (_snapLeaderLine != null && _snapLeaderLine.enabled)
                _snapLeaderLine.enabled = false;
            _cachedRingRadius = -1f;
        }

        internal void NotifySpawnTacAidActionActive(SpawnTacAidUserAction action)
        {
            if ((object)action != null && action.isActive)
            {
                _trackedSpawnTacAidAction = action;
                _trackedSpawnTacAidFrame = Time.frameCount;
            }
        }

        public void ShowToast(string richMessage, float durationSec = 2.6f)
        {
            _toastText = richMessage ?? string.Empty;
            _toastUntilUnscaled = Time.unscaledTime + Mathf.Max(0.5f, durationSec);
        }

        private static bool IsGuiToggleNone()
        {
            var t = ToggleGUIUserAction.active;
            return (object)t != null && t.currentMode == ToggleGUIUserAction.eGUIToggleModes.None;
        }

        private void Update()
        {
            if (!GameQueries.isInScene || InputStateController.active == null)
            {
                _hasActiveIllumPlacement = false;
                _hasValidSnapThisFrame = false;
                HidePreviewRenderers();
                return;
            }

            bool placingIllum = TryGetActiveIllumPlacementParameters(out TacAidParametersBase activeParms, out float illumRadius);
            _hasActiveIllumPlacement = placingIllum;
            _activeIllumRadiusThisFrame = illumRadius;

            // Allow [M] to toggle BacklightSnapEnabled during active Illumination placement or normal combat play
            if (!InputStateController.active.isInputDisabled
                && !TacticalVisionOverlay.IsCapturingKeybind
                && TacticalEventBus.IsWorldGuiVisible()
                && !IsGuiToggleNone()
                && (placingIllum || TacticalEventBus.IsTacticalGameplayInputAllowed())
                && !TacticalEventBus.IsAnyModifierIncludingShiftHeld())
            {
                KeyCode snapKey = Plugin.BacklightSnapHotkey != null ? Plugin.BacklightSnapHotkey.Value : KeyCode.M;
                if (snapKey != KeyCode.None && Input.GetKeyDown(snapKey))
                {
                    bool next = !BacklightSnapEnabled;
                    BacklightSnapEnabled = next;
                    ShowToast(
                        next
                            ? $"<color=#FFD27D><b>☀ BACKLIGHT FLARE SNAP [{snapKey}]: ON</b></color>"
                            : $"<color=#CFD6E0><b>☀ BACKLIGHT FLARE SNAP [{snapKey}]: OFF (Hold ALT to Snap)</b></color>",
                        2.6f);
                    Plugin.DebugLog($"[NightIllumDirector] BacklightSnapEnabled toggled -> {next}");
                }
            }

            if (!placingIllum || !TacticalEventBus.IsWorldGuiVisible() || IsGuiToggleNone())
            {
                _hasValidSnapThisFrame = false;
                _snapStatusThisFrame = eBacklightSnapStatus.None;
                HidePreviewRenderers();
                return;
            }

            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            _isSnapArmedThisFrame = BacklightSnapEnabled || altHeld;

            if (!_isSnapArmedThisFrame || CursorData.active == null || !CursorData.active.isInPlayField)
            {
                _hasValidSnapThisFrame = false;
                _snapStatusThisFrame = eBacklightSnapStatus.None;
                HidePreviewRenderers();
                return;
            }

            Vector3 cursorPos = CursorData.active.terrainPosition;
            _hasValidSnapThisFrame = EvaluateBacklightSnapForWorldPoint(
                cursorPos,
                illumRadius,
                out _snappedWorldThisFrame,
                out _targetEnemyWorldThisFrame,
                out _snapStatusThisFrame);

            if (_hasValidSnapThisFrame)
            {
                UpdatePreviewRingGeometry(_snappedWorldThisFrame, _targetEnemyWorldThisFrame, illumRadius);
            }
            else
            {
                HidePreviewRenderers();
            }
        }

        private void UpdatePreviewRingGeometry(Vector3 snappedCenter, Vector3 enemyWorld, float illumRadius)
        {
            Float2 center2D = new Float2(snappedCenter.x, snappedCenter.z);
            bool ringDirty = _cachedRingRadius < 0f
                          || Mathf.Abs(illumRadius - _cachedRingRadius) > 0.5f
                          || Float2.DistanceSq(center2D, _cachedRingCenter) > 4.0f;

            if (ringDirty)
            {
                _cachedRingCenter = center2D;
                _cachedRingRadius = illumRadius;

                float stepRad = (Mathf.PI * 2f) / PreviewRingSegments;
                for (int i = 0; i < PreviewRingSegments; i++)
                {
                    float a = i * stepRad;
                    float wx = snappedCenter.x + Mathf.Cos(a) * illumRadius;
                    float wz = snappedCenter.z + Mathf.Sin(a) * illumRadius;
                    float wy = MapHeightQueries.GetCoarseHeightAt(new Vector3(wx, 0f, wz), onlyPositive: true) + 2.8f;
                    _ringPointsScratch[i] = new Vector3(wx, wy, wz);
                }
                _snapPreviewRing.SetPositions(_ringPointsScratch);
            }

            float enemyY = MapHeightQueries.GetCoarseHeightAt(enemyWorld, onlyPositive: true) + 3.2f;
            float snapY = MapHeightQueries.GetCoarseHeightAt(snappedCenter, onlyPositive: true) + 3.2f;
            _snapLeaderLine.SetPosition(0, new Vector3(enemyWorld.x, enemyY, enemyWorld.z));
            _snapLeaderLine.SetPosition(1, new Vector3(snappedCenter.x, snapY, snappedCenter.z));

            float widthScale = ComputeZoomWidthScale();
            _snapPreviewRing.widthMultiplier = 2.25f * widthScale;
            _snapLeaderLine.widthMultiplier = 1.65f * widthScale;

            if (!_snapPreviewRing.enabled) _snapPreviewRing.enabled = true;
            if (!_snapLeaderLine.enabled) _snapLeaderLine.enabled = true;
        }

        private static float ComputeZoomWidthScale()
        {
            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if ((object)cam == null) cam = Camera.main;
            if ((object)cam == null)
                return 1f;

            Vector3 cPos = cam.transform.position;
            float groundY = MapHeightQueries.GetCoarseHeightAt(cPos, onlyPositive: true);
            float alt = Mathf.Max(25f, cPos.y - groundY);
            return Mathf.Lerp(0.60f, 1.90f, Mathf.Clamp01((alt - 65f) / 1085f));
        }

        /// <summary>
        /// Resolves final placement world coordinates when the human player clicks to deploy an Illumination Tactical Aid.
        /// Never consumes resources or triggers strikes on its own.
        /// </summary>
        internal bool TryResolvePlacementAimPosition(
            TacAidParametersBase parms,
            Vector3 rawCursorWorldPos,
            out Vector3 resolvedWorldPos)
        {
            resolvedWorldPos = rawCursorWorldPos;
            if ((object)parms == null || !GameQueries.isInScene)
                return false;

            if (!TryGetIlluminationTacAidRadius(parms, out float illumRadius))
                return false;

            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (!BacklightSnapEnabled && !altHeld)
                return false;

            if (EvaluateBacklightSnapForWorldPoint(rawCursorWorldPos, illumRadius, out Vector3 snappedWorld, out _, out _))
            {
                resolvedWorldPos = snappedWorld;
                Plugin.DebugLog($"[NightIllumDirector] Backlight Flare Aim-Snap offset {rawCursorWorldPos} -> {resolvedWorldPos} (R={illumRadius:F0}m)");
                return true;
            }

            return false;
        }

        private bool EvaluateBacklightSnapForWorldPoint(
            Vector3 cursorWorldPos,
            float illumRadiusMeters,
            out Vector3 snappedWorldPos,
            out Vector3 targetEnemyWorldPos,
            out eBacklightSnapStatus status)
        {
            snappedWorldPos = cursorWorldPos;
            targetEnemyWorldPos = cursorWorldPos;
            status = eBacklightSnapStatus.None;

            var player = GameQueries.activePlayer;
            if ((object)player == null)
                return false;

            // Strict Fog-of-War Fairness: ONLY enemy.IsSpotted() enemy platoons are ever considered!
            int enemyCount = 0;
            List<PlatoonCore> enemies = GameQueries.GetEnemyPlatoonsFor(player);
            if (enemies != null)
            {
                for (int i = 0; i < enemies.Count && enemyCount < MaxSnapPlatoons; i++)
                {
                    PlatoonCore e = enemies[i];
                    if ((object)e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                        continue;

                    Vector3 ep = e.cachedPosition;
                    _spottedEnemiesScratch[enemyCount++] = new Float2(ep.x, ep.z);
                }
            }

            if (enemyCount == 0)
                return false;

            int observerCount = 0;
            int nonThermalCount = 0;
            List<PlatoonCore> friendlies = GameQueries.GetSameSidePlatoonsFor(player);
            if (friendlies != null)
            {
                for (int i = 0; i < friendlies.Count; i++)
                {
                    PlatoonCore f = friendlies[i];
                    if ((object)f == null || !f.isNotNull || f.isRetreating)
                        continue;

                    Vector3 fp = f.cachedPosition;
                    Float2 f2 = new Float2(fp.x, fp.z);

                    if (observerCount < MaxSnapPlatoons && f.vision != null && f.vision.platoonSensor != null)
                    {
                        _friendlyObserversScratch[observerCount++] = f2;
                    }

                    bool hasThermal = f.parameters != null
                                   && f.parameters.unitParameters != null
                                   && f.parameters.unitParameters.nightVision == eNightVision.Thermal;
                    if (!hasThermal && nonThermalCount < MaxSnapPlatoons)
                    {
                        _nonThermalFriendliesScratch[nonThermalCount++] = f2;
                    }
                }
            }

            if (observerCount == 0)
                return false;

            Float2 cursor2D = new Float2(cursorWorldPos.x, cursorWorldPos.z);
            bool ok = NightIllumMath.TrySnapBacklightFlareAim(
                cursor2D,
                _spottedEnemiesScratch,
                enemyCount,
                _friendlyObserversScratch,
                observerCount,
                _nonThermalFriendliesScratch,
                nonThermalCount,
                NightIllumMath.DefaultSnapCaptureRadiusMeters,
                illumRadiusMeters,
                out Float2 snapped2D,
                out Float2 enemy2D,
                out status);

            targetEnemyWorldPos = MapHeightQueries.GetAlignedPosition(new Vector3(enemy2D.X, 0f, enemy2D.Z), onlyPositive: true);
            if (!ok)
                return false;

            // Clamp snapped target inside playable map bounds and re-verify non-thermal friendly stealth clearance
            Bounds playBounds = MapInfo.GetPlayBounds();
            if (playBounds.size.x > 50f && playBounds.size.z > 50f)
            {
                float clampedX = Mathf.Clamp(snapped2D.X, playBounds.min.x + 15f, playBounds.max.x - 15f);
                float clampedZ = Mathf.Clamp(snapped2D.Z, playBounds.min.z + 15f, playBounds.max.z - 15f);
                snapped2D = new Float2(clampedX, clampedZ);

                float safeClearance = illumRadiusMeters + NightIllumMath.NonThermalSafetyMarginMeters;
                if (!NightIllumMath.IsSafeFromNonThermalFriendlies(
                        snapped2D,
                        _nonThermalFriendliesScratch,
                        nonThermalCount,
                        safeClearance * safeClearance,
                        out _))
                {
                    status = eBacklightSnapStatus.BlockedByFriendlyStealth;
                    return false;
                }
            }

            snappedWorldPos = MapHeightQueries.GetAlignedPosition(new Vector3(snapped2D.X, 0f, snapped2D.Z), onlyPositive: true);
            return true;
        }

        private bool TryGetActiveIllumPlacementParameters(out TacAidParametersBase parms, out float illumRadiusMeters)
        {
            parms = null;
            illumRadiusMeters = DefaultIllumClusterEffectiveRadiusMeters;

            var buyCua = InputStateController.active?.currentContext as BuyTacAidUserAction
                      ?? BuyTacAidUserAction.instance;
            if ((object)buyCua != null && buyCua.hasContext && buyCua.selectedItem != null && (object)buyCua.selectedItem.tacAidParameters != null)
            {
                TacAidParametersBase cand = buyCua.selectedItem.tacAidParameters;
                if (TryGetIlluminationTacAidRadius(cand, out illumRadiusMeters))
                {
                    parms = cand;
                    return true;
                }
            }

            if ((object)_trackedSpawnTacAidAction != null
                && _trackedSpawnTacAidAction.isActive
                && (Time.frameCount - _trackedSpawnTacAidFrame) <= 2
                && _trackedSpawnTacAidAction.tacAids != null)
            {
                int idx = _trackedSpawnTacAidAction.currentItemIndex;
                if (idx >= 0 && idx < _trackedSpawnTacAidAction.tacAids.Count)
                {
                    TacAidParametersBase cand = _trackedSpawnTacAidAction.tacAids[idx];
                    if ((object)cand != null && TryGetIlluminationTacAidRadius(cand, out illumRadiusMeters))
                    {
                        parms = cand;
                        return true;
                    }
                }
            }

            return false;
        }

        internal bool TryGetIlluminationTacAidRadius(TacAidParametersBase parms, out float illumRadiusMeters)
        {
            illumRadiusMeters = DefaultIllumClusterEffectiveRadiusMeters;
            if ((object)parms == null)
                return false;

            int id = parms.GetInstanceID();
            if (_tacAidInfoCache.TryGetValue(id, out CachedTacAidIllumInfo cached))
            {
                illumRadiusMeters = cached.illumRadiusMeters;
                return cached.isIllum;
            }

            bool isIllum = (parms.AIFlags & TacAidParametersBase.eTA_AIFlags.Illum) != 0;
            float resolvedRadius = 0f;

            IllumClusterController cluster = FindIllumClusterOnPrefabOrProjectile(parms.targetPrefab);

            if ((object)cluster == null && parms is SensorTacAidParameters sensorParms)
                cluster = FindIllumClusterOnPrefabOrProjectile(sensorParms.effectPrefab);

            if ((object)cluster == null && parms is AffectTacAidParameters affectParms)
                cluster = FindIllumClusterOnPrefabOrProjectile(affectParms.buffEffectPrefab);

            if ((object)cluster == null && parms is ArtyTacAidParameters artyParms && artyParms.projectileRecords != null)
            {
                for (int i = 0; i < artyParms.projectileRecords.Count; i++)
                {
                    var rec = artyParms.projectileRecords[i];
                    if (rec == null || (object)rec.projectileToSpawn == null)
                        continue;

                    cluster = FindIllumClusterOnPrefabOrProjectile(rec.projectileToSpawn);
                    if ((object)cluster != null)
                        break;
                }
            }

            if ((object)cluster == null
                && parms is AirStrikeTacAidParameters airParms
                && (object)airParms.airPackage != null
                && airParms.airPackage.weapons != null)
            {
                var weapons = airParms.airPackage.weapons;
                for (int i = 0; i < weapons.Count; i++)
                {
                    var w = weapons[i];
                    if (w == null || (object)w.projectilePrefab == null)
                        continue;

                    cluster = FindIllumClusterOnPrefabOrProjectile(w.projectilePrefab);
                    if ((object)cluster != null)
                        break;
                }
            }

            if ((object)cluster != null)
            {
                isIllum = true;
                resolvedRadius = cluster.lightRadius * IlluminationManager.lightRadiusFrac;
            }

            if (!isIllum)
            {
                string assetName = parms.name ?? string.Empty;
                string locId = parms.string1LocID ?? string.Empty;
                if (assetName.IndexOf("Illum", StringComparison.OrdinalIgnoreCase) >= 0
                    || assetName.IndexOf("Flare", StringComparison.OrdinalIgnoreCase) >= 0
                    || locId.IndexOf("Illum", StringComparison.OrdinalIgnoreCase) >= 0
                    || locId.IndexOf("Flare", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    isIllum = true;
                }
            }

            if (isIllum && resolvedRadius <= 25f)
            {
                float visArea = parms.visualArea;
                resolvedRadius = visArea > 90f ? visArea : DefaultIllumClusterEffectiveRadiusMeters;
            }

            float unclampedSnapRadius = resolvedRadius > 25f
                ? Mathf.Clamp(resolvedRadius, 100f, MaxAllowedIllumRadiusMeters)
                : DefaultIllumClusterEffectiveRadiusMeters;

            var info = new CachedTacAidIllumInfo
            {
                isIllum = isIllum,
                illumRadiusMeters = unclampedSnapRadius
            };
            _tacAidInfoCache[id] = info;

            illumRadiusMeters = info.illumRadiusMeters;
            return info.isIllum;
        }

        private static IllumClusterController FindIllumClusterOnPrefabOrProjectile(GameObject prefab)
        {
            if ((object)prefab == null)
                return null;

            IllumClusterController direct = prefab.GetComponentInChildren<IllumClusterController>(true);
            if ((object)direct != null)
                return direct;

            ProjectileWarheads[] warheadModules = prefab.GetComponentsInChildren<ProjectileWarheads>(true);
            if (warheadModules == null || warheadModules.Length == 0)
                return null;

            for (int i = 0; i < warheadModules.Length; i++)
            {
                ProjectileWarheads pwm = warheadModules[i];
                if ((object)pwm == null)
                    continue;

                IllumClusterController found = FindIllumClusterOnWarheadAsset(pwm.hardWarhead)
                                            ?? FindIllumClusterOnWarheadAsset(pwm.softWarhead);
                if ((object)found != null)
                    return found;

                if (pwm.warheadsAsList != null)
                {
                    for (int w = 0; w < pwm.warheadsAsList.Count; w++)
                    {
                        found = FindIllumClusterOnWarheadAsset(pwm.warheadsAsList[w]);
                        if ((object)found != null)
                            return found;
                    }
                }
            }

            return null;
        }

        private static IllumClusterController FindIllumClusterOnWarheadAsset(object warheadAsset)
        {
            if (warheadAsset == null)
                return null;

            if (WarheadHitEffectField?.GetValue(warheadAsset) is GameObject hitFx && (object)hitFx != null)
            {
                var c = hitFx.GetComponentInChildren<IllumClusterController>(true);
                if ((object)c != null)
                    return c;
            }

            if (WarheadAirHitEffectField?.GetValue(warheadAsset) is GameObject airHitFx && (object)airHitFx != null)
            {
                var c = airHitFx.GetComponentInChildren<IllumClusterController>(true);
                if ((object)c != null)
                    return c;
            }

            if (AirburstWarheadType != null
                && AirburstWarheadType.IsInstanceOfType(warheadAsset)
                && AirburstEffectField?.GetValue(warheadAsset) is GameObject airburstFx
                && (object)airburstFx != null)
            {
                var c = airburstFx.GetComponentInChildren<IllumClusterController>(true);
                if ((object)c != null)
                    return c;
            }

            if (WarheadExtraEffectsField?.GetValue(warheadAsset) is List<GameObject> extras && extras != null)
            {
                for (int i = 0; i < extras.Count; i++)
                {
                    GameObject extraFx = extras[i];
                    if ((object)extraFx == null)
                        continue;

                    var c = extraFx.GetComponentInChildren<IllumClusterController>(true);
                    if ((object)c != null)
                        return c;
                }
            }

            return null;
        }

        private void OnGUI()
        {
            if (!GameQueries.isInScene
                || Event.current.type != EventType.Repaint
                || !TacticalEventBus.IsMainHudVisible()
                || IsGuiToggleNone())
            {
                return;
            }

            bool showToast = Time.unscaledTime < _toastUntilUnscaled && !string.IsNullOrEmpty(_toastText);
            bool showCursorPill = _hasActiveIllumPlacement && CursorData.active != null && CursorData.active.isInPlayField;
            if (!showToast && !showCursorPill)
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out float scale, out float vw, out _);
            try
            {
                EnsureGuiStyles();
                KeyCode snapKey = Plugin.BacklightSnapHotkey != null ? Plugin.BacklightSnapHotkey.Value : KeyCode.M;

                if (showToast)
                {
                    float tw = 420f;
                    float ty = TacticalUiScaler.GetTopCenterToastY(isRefitToast: true) + 28f;
                    Rect tr = new Rect((vw - tw) * 0.5f, ty, tw, 24f);
                    GUI.DrawTexture(tr, _pillBgTex);
                    GUI.DrawTexture(new Rect(tr.x, tr.y, tr.width, 2f), _pillAmberBorderTex);
                    GUI.Label(tr, _toastText, _pillStyle);
                }

                if (showCursorPill)
                {
                    Camera cam = null;
                    try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
                    if ((object)cam == null) cam = Camera.main;

                    if ((object)cam != null)
                    {
                        Vector3 anchorWorld = _hasValidSnapThisFrame
                            ? (_snappedWorldThisFrame + Vector3.up * 10f)
                            : (CursorData.active.terrainPosition + Vector3.up * 10f);

                        if (TacticalUiScaler.TryProjectWorldToScaledGui(cam, anchorWorld, scale, out Vector2 gp))
                        {
                            string pillMsg;
                            Texture2D borderTex = _pillAmberBorderTex;

                            if (!_isSnapArmedThisFrame)
                            {
                                pillMsg = $"<color=#CFD6E0><b>☀ BACKLIGHT SNAP OFF</b></color>  •  <color=#AAB4C2>[{snapKey}] Enable or Hold ALT</color>";
                            }
                            else if (_hasValidSnapThisFrame)
                            {
                                int offsetMeters = Mathf.RoundToInt(
                                    Vector3.Distance(_targetEnemyWorldThisFrame._XZ(), _snappedWorldThisFrame._XZ()));
                                string angleTag = _snapStatusThisFrame == eBacklightSnapStatus.SnappedRotated
                                    ? $"±40° STEALTH-SAFE +{offsetMeters}m"
                                    : $"+{offsetMeters}m BEHIND CONTACT";
                                pillMsg = $"<color=#FFD27D><b>☀ BACKLIGHT SNAP ({angleTag})</b></color>  •  <color=#CFD6E0>[{snapKey}] Toggle</color>";
                            }
                            else if (_snapStatusThisFrame == eBacklightSnapStatus.BlockedByFriendlyStealth)
                            {
                                pillMsg = "<color=#F59B54><b>⚠ BACKLIGHT BLOCKED — Friendly Stealth Unit in Flare Zone</b></color>";
                                borderTex = _pillWarnBorderTex;
                            }
                            else
                            {
                                pillMsg = $"<color=#FFD27D><b>☀ BACKLIGHT SNAP ARMED</b></color>  •  <color=#AAB4C2>Aim ≤320m of spotted contact ([{snapKey}] Off)</color>";
                            }

                            Rect pr = TacticalUiScaler.ResolveNonOverlappingWorldPillRect(new Rect(gp.x - 220f, gp.y - 46f, 440f, 22f));
                            GUI.DrawTexture(pr, _pillBgTex);
                            GUI.DrawTexture(new Rect(pr.x, pr.y, pr.width, 1.5f), borderTex);
                            GUI.Label(pr, pillMsg, _pillStyle);
                        }
                    }
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void EnsureGuiStyles()
        {
            if (_pillBgTex == null)
            {
                _pillBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _pillBgTex.SetPixel(0, 0, new Color32(14, 16, 21, 232));
                _pillBgTex.Apply();
            }
            if (_pillAmberBorderTex == null)
            {
                _pillAmberBorderTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _pillAmberBorderTex.SetPixel(0, 0, new Color32(255, 208, 112, 235));
                _pillAmberBorderTex.Apply();
            }
            if (_pillWarnBorderTex == null)
            {
                _pillWarnBorderTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _pillWarnBorderTex.SetPixel(0, 0, new Color32(245, 146, 74, 235));
                _pillWarnBorderTex.Apply();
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

        internal static void SetInPlayerSpawnTacAidCursor(bool active)
        {
            _inPlayerSpawnTacAidCursor = active;
        }

        internal static bool IsInPlayerSpawnTacAidCursor => _inPlayerSpawnTacAidCursor;
    }

    [HarmonyPatch(typeof(NightToggler), "OnSceneSetUp")]
    internal static class NightTogglerSceneSetupPatch
    {
        private static void Postfix(NightToggler __instance)
        {
            _ = NightIllumDirector.EnsureInstance();
            NightIllumDirector.NotifyNightTogglerSetup(__instance);
        }
    }

    [HarmonyPatch(typeof(IlluminationManager), "Register")]
    internal static class IlluminationManagerRegisterPatch
    {
        private static void Postfix()
        {
            NightIllumDirector.BumpEnvironmentEpoch();
        }
    }

    [HarmonyPatch(typeof(IlluminationManager), "Unregister")]
    internal static class IlluminationManagerUnregisterPatch
    {
        private static void Postfix()
        {
            NightIllumDirector.BumpEnvironmentEpoch();
        }
    }

    [HarmonyPatch(typeof(BuyTacAidUserAction), "OnReceivedContext")]
    internal static class BuyTacAidOnReceivedContextNightSnapPatch
    {
        private static void Postfix()
        {
            _ = NightIllumDirector.EnsureInstance();
        }
    }

    [HarmonyPatch(typeof(SpawnUserAction), "SceneUpdate")]
    internal static class SpawnTacAidTrackActivePatch
    {
        private static void Postfix(SpawnUserAction __instance)
        {
            if (__instance is SpawnTacAidUserAction spawnTa && spawnTa.isActive)
            {
                NightIllumDirector.EnsureInstance().NotifySpawnTacAidActionActive(spawnTa);
            }
        }
    }

    [HarmonyPatch(typeof(SpawnTacAidUserAction), "SpawnElementUnderCursor")]
    internal static class SpawnTacAidCursorScopePatch
    {
        private static void Prefix()
        {
            NightIllumDirector.SetInPlayerSpawnTacAidCursor(true);
        }

        private static void Finalizer()
        {
            NightIllumDirector.SetInPlayerSpawnTacAidCursor(false);
        }
    }

    [HarmonyPatch(typeof(TacAidFactory), "BuyTacAid")]
    internal static class TacAidFactoryBuyBacklightSnapPatch
    {
        private static void Prefix(TacAidFactory __instance, TacAidArticleInstance taai, ref Vector3 position)
        {
            if ((object)__instance == null
                || taai == null
                || (object)taai.tacAidParameters == null
                || GameQueries.activePlayer == null
                || (object)__instance != (object)GameQueries.activePlayer.tacAidFactory)
            {
                return;
            }

            var buyCua = BuyTacAidUserAction.instance;
            if ((object)buyCua == null || !buyCua.hasContext)
                return;

            if (NightIllumDirector.EnsureInstance().TryResolvePlacementAimPosition(taai.tacAidParameters, position, out Vector3 snappedPos))
            {
                position = snappedPos;
            }
        }
    }

    [HarmonyPatch(typeof(TacAidFactory), "SpawnTacAidAtPoint")]
    internal static class TacAidFactorySpawnBacklightSnapPatch
    {
        private static void Prefix(TacAidFactory __instance, TacAidParametersBase tacAidParameters, ref Vector3 position)
        {
            if (!NightIllumDirector.IsInPlayerSpawnTacAidCursor
                || (object)__instance == null
                || (object)tacAidParameters == null
                || GameQueries.activePlayer == null
                || (object)__instance != (object)GameQueries.activePlayer.tacAidFactory)
            {
                return;
            }

            if (NightIllumDirector.EnsureInstance().TryResolvePlacementAimPosition(tacAidParameters, position, out Vector3 snappedPos))
            {
                position = snappedPos;
            }
        }
    }
}
