using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using birdseye;
using birdseye.Fadeables;
using birdseye.Regiments;
using birdseye.Regiments.Cameras;
using birdseye.Regiments.GUI.PlayerGUI;
using birdseye.Regiments.GUI.PlayerGUI.PostBattleStats;
using birdseye.Regiments.SceneManagement;
using birdseye.Regiments.UserActions;
using RegimentsTacticalOrders;

namespace Regiments.BlackBoxTacView
{
    /// <summary>
    /// In-Scene 3D TacView Timeline Scrubber, Pooled 3D NATO Marker &amp; Ballistic Kill-Line Renderer,
    /// Battle-End Results Injector, and Shift+F7 90-Second 1989 VHS Highlight Newsreel Director.
    /// </summary>
    public sealed class TacViewScrubberUI : MonoBehaviour
    {
        private struct SavedCameraState
        {
            public bool Valid;
            public Vector3 Position;
            public Quaternion Rotation;
            public float FieldOfView;
            public bool HasRegCamFields;
            public Vector3 DesiredPosition;
            public Quaternion DesiredRotation;
            public float DesiredPan;
            public float CurFocusOffset;
            public float HeightT;
            public float InclineT;
            public bool HasFocusFields;
            public Vector3 FocusPos;
            public Vector3 PrevFocusPos;
        }

        public static TacViewScrubberUI Instance { get; private set; }

        public static bool IsTacViewActive { get; private set; }
        public static bool IsNewsreelActive { get; private set; }
        public static bool IsMidBattlePauseLocked { get; private set; }
        internal static bool WasEscapeConsumedThisFrame => _lastEscapeConsumedFrame == Time.frameCount;

        private static int _lastEscapeConsumedFrame = -1;

        // Exact ballistic colors required by specification
        private static readonly Color SabotCyan = new Color(0.15f, 0.92f, 1.00f, 0.94f);
        private static readonly Color AtgmMagenta = new Color(1.00f, 0.22f, 0.85f, 0.94f);
        private static readonly Color HeOrange = new Color(1.00f, 0.52f, 0.10f, 0.94f);
        private static readonly Color AaAmber = new Color(1.00f, 0.78f, 0.12f, 0.95f);
        private static readonly Color SmallArmsGold = new Color(0.95f, 0.88f, 0.52f, 0.68f);

        private static readonly Color NatoBlue = new Color(0.22f, 0.67f, 1.00f, 0.95f);
        private static readonly Color PactRed = new Color(1.00f, 0.28f, 0.28f, 0.95f);
        private static readonly Color DeadUnitTint = new Color(0.45f, 0.45f, 0.48f, 0.65f);

        // Cached reflection fields for deterministic pre-TacView camera state save/restore (Review Focus #4)
        private static readonly FieldInfo FiDesiredPos = typeof(RegimentsCameraController).GetField("<desiredPosition>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiDesiredRot = typeof(RegimentsCameraController).GetField("<desiredRotation>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiDesiredPan = typeof(RegimentsCameraController).GetField("desiredPan", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCurFocusOffset = typeof(RegimentsCameraController).GetField("curFocusOffset", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiHeightT = typeof(RegimentsCameraController).GetField("<heightT>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiInclineT = typeof(RegimentsCameraController).GetField("<inclineT>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiFocusPos = typeof(RegimentsCameraFocus).GetField("<focusPos>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiPrevFocusPos = typeof(RegimentsCameraFocus).GetField("<prevFocusPos>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        private const int MaxPooledBallisticLines = 96;
        private const int MaxPooledUnitRings = 128;
        private const int BallisticArcSegments = 14;
        private const int UnitMarkerSegments = 9;

        private GameObject _worldPoolRoot;
        private Material _lineMaterial;
        private readonly List<LineRenderer> _ballisticLinePool = new List<LineRenderer>(MaxPooledBallisticLines);
        private readonly List<LineRenderer> _unitMarkerPool = new List<LineRenderer>(MaxPooledUnitRings);
        private readonly Vector3[] _arcPointsScratch = new Vector3[BallisticArcSegments];
        private readonly Vector3[] _markerPointsScratch = new Vector3[UnitMarkerSegments];

        private List<RbbKeyframeChunk> _activeChunks = new List<RbbKeyframeChunk>();
        private List<RbbCombatEvent> _timelineEvents = new List<RbbCombatEvent>();
        private RbbFrameSnapshot _currentSnapshot;

        private float _timelineMinSec;
        private float _timelineMaxSec;
        private float _scrubTimeSec;
        private bool _isScrubPlaying;
        private float _playbackSpeed = 1.0f;
        private bool _revealAllTwoSided;

        private SavedCameraState _savedCamera;
        private bool _wasPausedBeforeTacView;
        private bool _hidPlayerHudFadeGroup;
        private bool _hidPostBattleFadeGroup;
        private bool _hidPostPhaseFadeGroup;
        private bool _deferredUnloadSession;
        private bool _deferredUnloadActiveScene;

        // Shift+F7 1989 VHS Newsreel state (Review Focus #5 — strictly world-space .rbb coordinates)
        private readonly List<NewsreelCut> _newsreelCuts = new List<NewsreelCut>(24);
        private int _activeNewsreelCutIndex;
        private float _newsreelElapsedTotalSec;
        private float _newsreelTotalPlannedSec;
        private Vector3 _newsreelCamPos;
        private Quaternion _newsreelCamRot = Quaternion.identity;
        private float _newsreelCamFov = 40f;
        private bool _hasNewsreelCamPose;

        // uGUI battle-end button injection tracking
        private GameObject _injectedPostBattleButtonGo;
        private FadeGroup _injectedPostBattleFadeGroup;
        private GameObject _injectedPostPhaseButtonGo;
        private FadeGroup _injectedPostPhaseFadeGroup;

        // Cached OnGUI textures & styles
        private Texture2D _whiteTex;
        private GUIStyle _headerStyle;
        private GUIStyle _subHeaderStyle;
        private GUIStyle _btnStyle;
        private GUIStyle _accentBtnStyle;
        private GUIStyle _unitTagStyle;
        private GUIStyle _vhsTextStyle;
        private GUIStyle _vhsBigStyle;

        private void Awake()
        {
            Instance = this;
            EnsureWorldLinePools();
        }

        private void OnDestroy()
        {
            if (IsTacViewActive)
            {
                ExitTacView(replayDeferredUnload: false);
            }

            if (_worldPoolRoot != null)
            {
                Destroy(_worldPoolRoot);
                _worldPoolRoot = null;
            }

            if (_lineMaterial != null)
            {
                Destroy(_lineMaterial);
                _lineMaterial = null;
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
            if (!GameQueries.isInScene || !GameQueries.isSceneSetupDone)
            {
                SyncInjectedEndOfBattleButtons(isInScene: false);
                if (IsTacViewActive)
                {
                    ForceResetOnSceneExit();
                }
                return;
            }

            HandleHotkeys();
            SyncInjectedEndOfBattleButtons(isInScene: true);

            if (!IsTacViewActive)
                return;

            // Review Focus #4: Keep PauseManager strictly locked (silently so no "Paused" modal blocks 3D view)
            if (IsMidBattlePauseLocked && PauseManager.active != null && !PauseManager.active.isPaused)
            {
                PauseManager.active.Pause(true, false);
            }

            float unscaledDt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);

            if (IsNewsreelActive)
            {
                AdvanceNewsreelPlayback(unscaledDt);
            }
            else if (_isScrubPlaying)
            {
                _scrubTimeSec += unscaledDt * _playbackSpeed;
                if (_scrubTimeSec >= _timelineMaxSec)
                {
                    _scrubTimeSec = _timelineMaxSec;
                    _isScrubPlaying = false;
                }
            }

            RefreshCurrentFrameSnapshot();
            Update3DWorldMarkersAndBallisticLines();
        }

        private void LateUpdate()
        {
            if (IsTacViewActive && IsNewsreelActive && _hasNewsreelCamPose)
            {
                ApplyNewsreelCameraPose();
            }
        }

        private void HandleHotkeys()
        {
            if (IsTacViewActive && Input.GetKeyDown(KeyCode.Escape))
            {
                _lastEscapeConsumedFrame = Time.frameCount;
                ExitTacView(replayDeferredUnload: true);
                return;
            }

            if (!IsTacViewActive && InputStateController.active != null && InputStateController.active.isInputDisabled)
                return;

            KeyCode tacKey = BlackBoxPlugin.TacViewHotkey != null ? BlackBoxPlugin.TacViewHotkey.Value : KeyCode.F7;
            KeyCode reelKey = BlackBoxPlugin.NewsreelHotkey != null ? BlackBoxPlugin.NewsreelHotkey.Value : KeyCode.F7;

            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrlOrAlt = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

            if (!ctrlOrAlt)
            {
                bool reelPressed = (reelKey == tacKey)
                    ? (shiftHeld && Input.GetKeyDown(reelKey))
                    : Input.GetKeyDown(reelKey);

                if (reelPressed)
                {
                    ToggleVhsNewsreel();
                    return;
                }

                if (!shiftHeld && Input.GetKeyDown(tacKey))
                {
                    if (IsTacViewActive)
                    {
                        if (IsNewsreelActive)
                        {
                            StopNewsreelKeepTacView();
                        }
                        else
                        {
                            ExitTacView(replayDeferredUnload: true);
                        }
                    }
                    else
                    {
                        EnterTacView(startNewsreel: false);
                    }
                    return;
                }
            }
        }

        public void ToggleVhsNewsreel()
        {
            if (!IsTacViewActive)
            {
                EnterTacView(startNewsreel: true);
                return;
            }

            if (IsNewsreelActive)
            {
                StopNewsreelKeepTacView();
            }
            else
            {
                StartNewsreelInsideActiveTacView();
            }
        }

        public void EnterTacView(bool startNewsreel)
        {
            BattleRecorderService recorder = BattleRecorderService.Instance;
            eEnterTacViewDecision decision = BlackBoxLifecycleGuards.EvaluateEnterTacViewRequest(
                isInScene: GameQueries.isInScene,
                isSceneSetupDone: GameQueries.isInScene && GameQueries.isSceneSetupDone,
                hasRecorder: recorder != null,
                isTacViewActive: IsTacViewActive,
                isNewsreelActive: IsNewsreelActive,
                startNewsreel: startNewsreel);

            switch (decision)
            {
                case eEnterTacViewDecision.IgnoreNotReady:
                case eEnterTacViewDecision.AlreadyActiveNoOp:
                    return;

                case eEnterTacViewDecision.AlreadyActiveStartNewsreel:
                    StartNewsreelInsideActiveTacView();
                    return;

                case eEnterTacViewDecision.EnterFresh:
                    break;
            }

            // Ensure at least one chunk is flushed on disk when opening TacView so .rbb persistence is immediate
            if (recorder.FlushedChunkCount == 0)
            {
                recorder.FlushPartialChunkIfNeeded();
            }

            _activeChunks = recorder.BuildLiveChunksSnapshot();
            RbbReplayQuery.GetTimelineBounds(_activeChunks, out _timelineMinSec, out _timelineMaxSec);
            if (_timelineMaxSec < _timelineMinSec)
                _timelineMaxSec = _timelineMinSec;

            bool endOfBattle = IsEndOfSessionInScene();
            _revealAllTwoSided = endOfBattle;
            _timelineEvents = RbbReplayQuery.CollectAllEvents(_activeChunks, _revealAllTwoSided);

            // Start scrubber near current battle timestamp (trailing 0.1s) so latest firefights are visible immediately
            _scrubTimeSec = _timelineMaxSec;
            _isScrubPlaying = false;
            _playbackSpeed = 1.0f;
            _deferredUnloadSession = false;
            _deferredUnloadActiveScene = false;

            CapturePreTacViewCameraState();

            // Review Focus #4: Mid-battle F7 deterministically locks PauseManager & cancels any active order cursor
            _wasPausedBeforeTacView = PauseManager.active != null && PauseManager.active.isPaused;
            if (!endOfBattle)
            {
                IsMidBattlePauseLocked = true;
                if (PauseManager.active != null && !PauseManager.active.isPaused)
                {
                    PauseManager.active.Pause(true, false);
                }
            }
            else
            {
                IsMidBattlePauseLocked = false;
            }

            TemporarilyHideVanillaOverlaysFor3DInspection(endOfBattle);

            try
            {
                InputStateController.active?.RemoveCurrentContext();
            }
            catch { }

            IsTacViewActive = true;
            IsNewsreelActive = false;
            _hasNewsreelCamPose = false;
            SyncInjectedEndOfBattleButtons(isInScene: GameQueries.isInScene);

            RefreshCurrentFrameSnapshot();
            Update3DWorldMarkersAndBallisticLines();

            BlackBoxPlugin.Log?.LogInfo(
                $"[{BlackBoxPlugin.PluginName}] Entered 3D TacView (mode={(endOfBattle ? "PostBattle-TwoSided" : "MidBattle-FoWSafe")}, span={_timelineMaxSec:F1}s, chunks={_activeChunks.Count}, events={_timelineEvents.Count}).");

            if (startNewsreel)
            {
                StartNewsreelInsideActiveTacView();
            }
        }

        public void ExitTacView(bool replayDeferredUnload)
        {
            if (!IsTacViewActive)
                return;

            IsNewsreelActive = false;
            _hasNewsreelCamPose = false;
            _isScrubPlaying = false;
            IsTacViewActive = false;
            IsMidBattlePauseLocked = false;

            HideAllPooled3DLines();
            RestorePreTacViewCameraState();
            RestoreVanillaOverlays();
            SyncInjectedEndOfBattleButtons(isInScene: GameQueries.isInScene);

            if (!IsEndOfSessionInScene() && !_wasPausedBeforeTacView && PauseManager.active != null && PauseManager.active.isPaused)
            {
                PauseManager.active.Unpause(true);
            }

            BlackBoxPlugin.Log?.LogInfo($"[{BlackBoxPlugin.PluginName}] Exited 3D TacView (camera & simulation state restored).");

            if (replayDeferredUnload)
            {
                if (_deferredUnloadSession && GameController.active != null)
                {
                    _deferredUnloadSession = false;
                    _deferredUnloadActiveScene = false;
                    GameController.active.UnloadSession();
                }
                else if (_deferredUnloadActiveScene && MapLoadingController.active != null)
                {
                    _deferredUnloadActiveScene = false;
                    MapLoadingController.active.UnloadActiveScene();
                }
            }
        }

        private void StartNewsreelInsideActiveTacView()
        {
            _newsreelCuts.Clear();
            float maxReelSec = BlackBoxPlugin.NewsreelMaxSeconds != null
                ? Mathf.Clamp(BlackBoxPlugin.NewsreelMaxSeconds.Value, 10f, 180f)
                : NewsreelDirectorLogic.DefaultMaxTotalSeconds;

            List<NewsreelCut> highlightCuts = NewsreelDirectorLogic.BuildHighlightCuts(_timelineEvents, maxReelSec);
            if (highlightCuts != null && highlightCuts.Count > 0)
            {
                _newsreelCuts.AddRange(highlightCuts);
            }
            else
            {
                BuildFallbackWorldCoordinateCuts(_activeChunks, _revealAllTwoSided, _newsreelCuts);
            }

            if (_newsreelCuts.Count == 0)
            {
                BlackBoxPlugin.Log?.LogInfo($"[{BlackBoxPlugin.PluginName}] Shift+F7 Newsreel: no valid world-space cuts available yet.");
                return;
            }

            _newsreelTotalPlannedSec = 0f;
            for (int i = 0; i < _newsreelCuts.Count; i++)
            {
                _newsreelTotalPlannedSec += Mathf.Max(0.5f, _newsreelCuts[i].DurationSec);
            }

            _activeNewsreelCutIndex = 0;
            _newsreelElapsedTotalSec = 0f;
            _isScrubPlaying = false;
            _scrubTimeSec = Mathf.Clamp(_newsreelCuts[0].StartTimeSec, _timelineMinSec, _timelineMaxSec);
            IsNewsreelActive = true;

            ComputeNewsreelCameraFromWorldCoordinates(_newsreelCuts[0], cutProgress01: 0f);
            ApplyNewsreelCameraPose();
            RefreshCurrentFrameSnapshot();
            Update3DWorldMarkersAndBallisticLines();

            BlackBoxPlugin.Log?.LogInfo(
                $"[{BlackBoxPlugin.PluginName}] Started 1989 VHS Newsreel ({_newsreelCuts.Count} world-space cuts, planned={_newsreelTotalPlannedSec:F1}s).");
        }

        private void StopNewsreelKeepTacView()
        {
            if (!IsNewsreelActive)
                return;

            IsNewsreelActive = false;
            _hasNewsreelCamPose = false;
            RestorePreTacViewCameraState();
            BlackBoxPlugin.Log?.LogInfo($"[{BlackBoxPlugin.PluginName}] Stopped 1989 VHS Newsreel (remaining in 3D TacView Scrubber).");
        }

        private void AdvanceNewsreelPlayback(float unscaledDt)
        {
            if (_newsreelCuts.Count == 0 || _activeNewsreelCutIndex < 0 || _activeNewsreelCutIndex >= _newsreelCuts.Count)
            {
                StopNewsreelKeepTacView();
                return;
            }

            NewsreelCut cut = _newsreelCuts[_activeNewsreelCutIndex];
            _scrubTimeSec += unscaledDt;
            _newsreelElapsedTotalSec += unscaledDt;

            float effectiveEnd = Mathf.Min(cut.EndTimeSec, Mathf.Max(cut.StartTimeSec + 0.5f, _timelineMaxSec));
            if (_scrubTimeSec >= effectiveEnd)
            {
                _activeNewsreelCutIndex++;
                if (_activeNewsreelCutIndex >= _newsreelCuts.Count)
                {
                    // Loop back to Cut 1 or hold at end? Loop cleanly after full highlight pass if under 3s, else stop cleanly
                    _activeNewsreelCutIndex = 0;
                    _newsreelElapsedTotalSec = 0f;
                }

                cut = _newsreelCuts[_activeNewsreelCutIndex];
                _scrubTimeSec = Mathf.Clamp(cut.StartTimeSec, _timelineMinSec, _timelineMaxSec);
            }

            float span = Mathf.Max(0.25f, cut.DurationSec);
            float u = Mathf.Clamp01((_scrubTimeSec - cut.StartTimeSec) / span);
            ComputeNewsreelCameraFromWorldCoordinates(cut, u);
        }

        /// <summary>
        /// Review Focus #5: Computes dramatic low-altitude 1989 combat-cameraman framing strictly from
        /// .rbb world-space coordinates (Float2 + sampled terrain elevation). Never dereferences any
        /// live PlatoonCore, UnitCore, or AirUnitCore Transform.
        /// </summary>
        private void ComputeNewsreelCameraFromWorldCoordinates(NewsreelCut cut, float cutProgress01)
        {
            float focusGroundY = SampleTerrainHeightSafe(cut.FocusPosition.X, cut.FocusPosition.Z);
            float focusY = Mathf.Max(focusGroundY + 3.2f, cut.FocusAltitudeMeters + 2.2f);
            Vector3 focusWorld = new Vector3(cut.FocusPosition.X, focusY, cut.FocusPosition.Z);

            Float2 offset = cut.CameraLookFromHint - cut.FocusPosition;
            if (offset.LengthSq < 400f)
            {
                offset = new Float2(-145f, -115f);
            }

            // Gentle cinematic pan + zoom push across the cut duration
            float sweepRad = Mathf.Lerp(-0.20f, 0.20f, cutProgress01);
            float distScale = Mathf.Lerp(1.05f, 0.84f, cutProgress01);
            Float2 sweptOffset = offset.RotateRad(sweepRad) * distScale;
            Float2 camXZ = cut.FocusPosition + sweptOffset;

            float camGroundY = SampleTerrainHeightSafe(camXZ.X, camXZ.Z);
            float midGroundY = SampleTerrainHeightSafe(
                (camXZ.X + cut.FocusPosition.X) * 0.5f,
                (camXZ.Z + cut.FocusPosition.Z) * 0.5f);

            // Low ground-level 1989 newsreel height (~15-24m AGL), lifted automatically if an intervening ridge blocks sight
            float minClearanceY = Mathf.Max(camGroundY + 15.5f, midGroundY + 11.0f);
            float camY = Mathf.Max(minClearanceY, focusGroundY + 13.5f);

            // Subtle 1989 shoulder-mounted Betacam sway
            float t = Time.unscaledTime;
            float swayX = Mathf.Sin(t * 2.1f) * 0.45f;
            float swayY = Mathf.Cos(t * 2.9f) * 0.28f;

            _newsreelCamPos = new Vector3(camXZ.X + swayX, camY + swayY, camXZ.Z);
            Vector3 lookDelta = focusWorld - _newsreelCamPos;
            if (lookDelta.sqrMagnitude < 1f)
                lookDelta = Vector3.forward;

            _newsreelCamRot = Quaternion.LookRotation(lookDelta.normalized, Vector3.up);
            _newsreelCamFov = Mathf.Lerp(43f, 36f, cutProgress01);
            _hasNewsreelCamPose = true;
        }

        internal void ApplyNewsreelCameraPose()
        {
            if (!_hasNewsreelCamPose)
                return;

            Camera cam = ResolveMainCamera();
            if (cam == null)
                return;

            cam.transform.position = _newsreelCamPos;
            cam.transform.rotation = _newsreelCamRot;
            cam.fieldOfView = _newsreelCamFov;
        }

        private static void BuildFallbackWorldCoordinateCuts(
            IReadOnlyList<RbbKeyframeChunk> chunks,
            bool revealUnspotted,
            List<NewsreelCut> outCuts)
        {
            if (chunks == null || chunks.Count == 0)
                return;

            RbbReplayQuery.GetTimelineBounds(chunks, out float minT, out float maxT);
            RbbFrameSnapshot frame = RbbReplayQuery.SampleFrameAt(chunks, maxT, revealUnspotted);
            if (frame.Units == null || frame.Units.Count == 0)
                return;

            int maxCuts = Math.Min(3, frame.Units.Count);
            float winStart = Mathf.Max(minT, maxT - 5.0f);
            float winEnd = Mathf.Max(winStart + 3.0f, maxT);

            for (int i = 0; i < maxCuts; i++)
            {
                RbbUnitPoseSnapshot u = frame.Units[(i * 3) % frame.Units.Count];
                float rad = (u.HeadingDeg + 145f) * Mathf.Deg2Rad;
                Float2 hint = u.Position + new Float2(Mathf.Sin(rad) * 155f, Mathf.Cos(rad) * 155f);
                outCuts.Add(new NewsreelCut(
                    startTimeSec: winStart,
                    endTimeSec: winEnd,
                    peakTimeSec: (winStart + winEnd) * 0.5f,
                    intensityScore: 10f,
                    focusPosition: u.Position,
                    focusAltitudeMeters: u.AltitudeMeters,
                    cameraLookFromHint: hint,
                    headlineEventKind: eRbbCombatEventKind.DamageHit,
                    primaryTargetUnitId: u.UnitId,
                    eventCount: 1));
            }
        }

        private void RefreshCurrentFrameSnapshot()
        {
            float trailSec = BlackBoxPlugin.EventTrailWindowSec != null
                ? Mathf.Clamp(BlackBoxPlugin.EventTrailWindowSec.Value, 1.5f, 30f)
                : 8.0f;

            _currentSnapshot = RbbReplayQuery.SampleFrameAt(
                _activeChunks,
                _scrubTimeSec,
                revealUnspottedEnemies: _revealAllTwoSided,
                eventTrailWindowSec: trailSec);
        }

        private void EnsureWorldLinePools()
        {
            if (_worldPoolRoot != null)
                return;

            _worldPoolRoot = new GameObject("BlackBox3DWorldPool");
            DontDestroyOnLoad(_worldPoolRoot);

            Shader sh = Shader.Find("Sprites/Default")
                ?? Shader.Find("UI/Default")
                ?? Shader.Find("Unlit/Color");
            _lineMaterial = new Material(sh)
            {
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3150
            };

            for (int i = 0; i < MaxPooledBallisticLines; i++)
            {
                _ballisticLinePool.Add(CreatePooledLineRenderer($"BallisticArc_{i:D2}", loop: false));
            }

            for (int i = 0; i < MaxPooledUnitRings; i++)
            {
                _unitMarkerPool.Add(CreatePooledLineRenderer($"NatoUnitMarker_{i:D3}", loop: false));
            }
        }

        private LineRenderer CreatePooledLineRenderer(string objName, bool loop)
        {
            var go = new GameObject(objName);
            go.transform.SetParent(_worldPoolRoot.transform, worldPositionStays: false);

            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = loop;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            lr.sharedMaterial = _lineMaterial;
            lr.numCapVertices = 2;
            lr.numCornerVertices = 2;
            lr.enabled = false;
            return lr;
        }

        private void HideAllPooled3DLines()
        {
            for (int i = 0; i < _ballisticLinePool.Count; i++)
            {
                if (_ballisticLinePool[i] != null)
                    _ballisticLinePool[i].enabled = false;
            }
            for (int i = 0; i < _unitMarkerPool.Count; i++)
            {
                if (_unitMarkerPool[i] != null)
                    _unitMarkerPool[i].enabled = false;
            }
        }

        private void Update3DWorldMarkersAndBallisticLines()
        {
            EnsureWorldLinePools();

            if (!IsTacViewActive || _currentSnapshot == null || IsHudHiddenByPlayer())
            {
                HideAllPooled3DLines();
                return;
            }

            Camera cam = ResolveMainCamera();
            Vector3 camPos = cam != null ? cam.transform.position : new Vector3(0f, 250f, 0f);

            // 1. Pooled 3D NATO Unit Diamonds + Heading Vectors
            IReadOnlyList<RbbUnitPoseSnapshot> units = _currentSnapshot.Units;
            int usedMarkers = 0;
            for (int i = 0; i < units.Count && usedMarkers < _unitMarkerPool.Count; i++)
            {
                RbbUnitPoseSnapshot u = units[i];
                LineRenderer lr = _unitMarkerPool[usedMarkers++];

                float terrainY = SampleTerrainHeightSafe(u.Position.X, u.Position.Z);
                float worldY = u.IsAirUnit
                    ? Mathf.Max(terrainY + 12f, u.AltitudeMeters)
                    : Mathf.Max(terrainY + 2.2f, u.AltitudeMeters + 2.2f);

                Vector3 center = new Vector3(u.Position.X, worldY, u.Position.Z);
                float camDist = Vector3.Distance(camPos, center);
                float radius = Mathf.Clamp(camDist * 0.018f, 9f, 34f);
                float width = Mathf.Clamp(camDist * 0.0028f, 1.1f, 4.2f);

                float rad = u.HeadingDeg * Mathf.Deg2Rad;
                Vector3 fwd = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
                Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                // 9-point closed tactical diamond/box + forward heading lance
                _markerPointsScratch[0] = center + fwd * radius;
                _markerPointsScratch[1] = center + right * (radius * 0.78f);
                _markerPointsScratch[2] = center - fwd * (radius * 0.85f);
                _markerPointsScratch[3] = center - right * (radius * 0.78f);
                _markerPointsScratch[4] = center + fwd * radius;
                _markerPointsScratch[5] = center + fwd * (radius * 1.85f);
                _markerPointsScratch[6] = center + fwd * (radius * 1.42f) + right * (radius * 0.32f);
                _markerPointsScratch[7] = center + fwd * (radius * 1.85f);
                _markerPointsScratch[8] = center + fwd * (radius * 1.42f) - right * (radius * 0.32f);

                Color c = !u.IsAlive
                    ? DeadUnitTint
                    : (u.IsFriendlyToPlayer ? NatoBlue : PactRed);

                lr.positionCount = UnitMarkerSegments;
                lr.SetPositions(_markerPointsScratch);
                lr.startWidth = width;
                lr.endWidth = width * 0.85f;
                lr.startColor = c;
                lr.endColor = c;
                lr.enabled = true;
            }

            for (int i = usedMarkers; i < _unitMarkerPool.Count; i++)
            {
                _unitMarkerPool[i].enabled = false;
            }

            // 2. Pooled 3D Color-Coded Ballistic Kill-Lines (Sabot cyan, ATGM magenta, HE orange, AA amber)
            IReadOnlyList<RbbCombatEvent> events = _currentSnapshot.Events;
            float trailWindow = BlackBoxPlugin.EventTrailWindowSec != null
                ? Mathf.Max(1.5f, BlackBoxPlugin.EventTrailWindowSec.Value)
                : 8.0f;

            int usedLines = 0;
            // Render newest events first if count exceeds pool capacity
            int startIdx = Math.Max(0, events.Count - _ballisticLinePool.Count);
            for (int i = startIdx; i < events.Count && usedLines < _ballisticLinePool.Count; i++)
            {
                RbbCombatEvent ev = events[i];
                LineRenderer lr = _ballisticLinePool[usedLines++];

                float age = Mathf.Max(0f, _currentSnapshot.TimeSec - ev.TimeSec);
                float ageFade = Mathf.Clamp01(1.0f - (age / trailWindow) * 0.78f);
                bool isKill = ev.Kind == eRbbCombatEventKind.UnitKill
                    || ev.Kind == eRbbCombatEventKind.PlatoonWiped
                    || ev.Kind == eRbbCombatEventKind.AirDowned;

                Color baseCol = GetBallisticColor(ev.BallisticCategory);
                Color startCol = new Color(baseCol.r, baseCol.g, baseCol.b, baseCol.a * ageFade * 0.45f);
                Color endCol = new Color(baseCol.r, baseCol.g, baseCol.b, Mathf.Clamp01(baseCol.a * ageFade * (isKill ? 1.15f : 0.95f)));

                float tgtGroundY = SampleTerrainHeightSafe(ev.TargetPos.X, ev.TargetPos.Z);
                Vector3 endWorld = new Vector3(
                    ev.TargetPos.X,
                    Mathf.Max(tgtGroundY + 2.6f, ev.TargetAltMeters + 2.4f),
                    ev.TargetPos.Z);

                float camDist = Vector3.Distance(camPos, endWorld);
                float lineW = Mathf.Clamp(camDist * (isKill ? 0.0042f : 0.0026f), isKill ? 1.8f : 1.0f, isKill ? 6.5f : 3.8f);

                if (!ev.HasShooterOrigin)
                {
                    // Mid-battle FoW masked origin: vertical impact spire only (zero shooter coordinate leak!)
                    lr.positionCount = 2;
                    lr.SetPosition(0, endWorld + new Vector3(0f, 38f, 0f));
                    lr.SetPosition(1, endWorld);
                    lr.startWidth = lineW * 0.4f;
                    lr.endWidth = lineW * 1.35f;
                    lr.startColor = startCol;
                    lr.endColor = endCol;
                    lr.enabled = true;
                    continue;
                }

                float srcGroundY = SampleTerrainHeightSafe(ev.ShooterPos.X, ev.ShooterPos.Z);
                Vector3 startWorld = new Vector3(
                    ev.ShooterPos.X,
                    Mathf.Max(srcGroundY + 2.8f, ev.ShooterAltMeters + 2.6f),
                    ev.ShooterPos.Z);

                float horizDist = Vector2.Distance(
                    new Vector2(startWorld.x, startWorld.z),
                    new Vector2(endWorld.x, endWorld.z));
                float apexLift = ComputeBallisticApexLift(ev.BallisticCategory, horizDist);

                for (int s = 0; s < BallisticArcSegments; s++)
                {
                    float t = s / (float)(BallisticArcSegments - 1);
                    Vector3 pt = Vector3.Lerp(startWorld, endWorld, t);
                    pt.y += 4f * t * (1f - t) * apexLift;
                    _arcPointsScratch[s] = pt;
                }

                lr.positionCount = BallisticArcSegments;
                lr.SetPositions(_arcPointsScratch);
                lr.startWidth = lineW * 0.55f;
                lr.endWidth = lineW * (isKill ? 1.35f : 1.05f);
                lr.startColor = startCol;
                lr.endColor = endCol;
                lr.enabled = true;
            }

            for (int i = usedLines; i < _ballisticLinePool.Count; i++)
            {
                _ballisticLinePool[i].enabled = false;
            }
        }

        private static Color GetBallisticColor(eRbbBallisticCategory category)
        {
            switch (category)
            {
                case eRbbBallisticCategory.KineticSabot:
                    return SabotCyan;
                case eRbbBallisticCategory.Atgm:
                    return AtgmMagenta;
                case eRbbBallisticCategory.HighExplosive:
                    return HeOrange;
                case eRbbBallisticCategory.AntiAir:
                    return AaAmber;
                case eRbbBallisticCategory.SmallArms:
                default:
                    return SmallArmsGold;
            }
        }

        private static float ComputeBallisticApexLift(eRbbBallisticCategory category, float distanceMeters)
        {
            switch (category)
            {
                case eRbbBallisticCategory.HighExplosive:
                    return Mathf.Clamp(26f + distanceMeters * 0.12f, 24f, 340f);
                case eRbbBallisticCategory.Atgm:
                    return Mathf.Clamp(6.5f + distanceMeters * 0.016f, 6f, 48f);
                case eRbbBallisticCategory.AntiAir:
                    return Mathf.Clamp(8.0f + distanceMeters * 0.022f, 6f, 65f);
                case eRbbBallisticCategory.KineticSabot:
                    return Mathf.Clamp(2.2f + distanceMeters * 0.007f, 2f, 22f);
                default:
                    return Mathf.Clamp(1.8f + distanceMeters * 0.005f, 1.5f, 14f);
            }
        }

        // =====================================================================
        // OnGUI — Projected NATO Plaques, Scrubber Console, Battle-End Bar & VHS
        // =====================================================================

        private void OnGUI()
        {
            if (!GameQueries.isInScene || !GameQueries.isSceneSetupDone)
                return;

            // Respect HUD screenshot hygiene ('I' key -> eGUIToggleModes.None)
            if (IsHudHiddenByPlayer())
                return;

            EnsureGuiResources();

            Matrix4x4 prevMatrix = GUI.matrix;
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.5f, 2.5f);
            float vw = Screen.width / scale;
            float vh = Screen.height / scale;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            try
            {
                // Review Focus #1: In-scene end-of-battle [INSPECT 3D TACVIEW (F7)] overlay while 3D terrain remains loaded
                if (!IsTacViewActive && IsEndOfSessionInScene())
                {
                    DrawEndOfBattleInspectBanner(vw);
                    return;
                }

                if (!IsTacViewActive)
                    return;

                DrawProjected3DNatoUnitPlaques(scale, vw, vh);

                if (IsNewsreelActive && (BlackBoxPlugin.EnableVhsOverlay == null || BlackBoxPlugin.EnableVhsOverlay.Value))
                {
                    Draw1989VhsNewsreelOverlay(vw, vh);
                }

                DrawTacViewTimelineConsole(vw, vh);
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void DrawEndOfBattleInspectBanner(float vw)
        {
            float barW = 640f;
            float barH = 56f;
            float barX = (vw - barW) * 0.5f;
            float barY = 18f;

            var barRect = new Rect(barX, barY, barW, barH);
            DrawSolidRect(barRect, new Color(0.06f, 0.09f, 0.13f, 0.94f));
            DrawBorderRect(barRect, new Color(0.24f, 0.72f, 0.98f, 0.90f), 2f);

            var inspectRect = new Rect(barX + 12f, barY + 9f, 326f, 38f);
            if (GUI.Button(inspectRect, "[ INSPECT 3D TACVIEW (F7) ]", _accentBtnStyle))
            {
                EnterTacView(startNewsreel: false);
            }

            var reelRect = new Rect(barX + 348f, barY + 9f, 280f, 38f);
            if (GUI.Button(reelRect, "[ 90s VHS NEWSREEL (SHIFT+F7) ]", _btnStyle))
            {
                EnterTacView(startNewsreel: true);
            }
        }

        private void DrawProjected3DNatoUnitPlaques(float scale, float vw, float vh)
        {
            if (_currentSnapshot == null)
                return;

            Camera cam = ResolveMainCamera();
            if (cam == null)
                return;

            float consoleTopY = vh - 165f;
            IReadOnlyList<RbbUnitPoseSnapshot> units = _currentSnapshot.Units;

            for (int i = 0; i < units.Count; i++)
            {
                RbbUnitPoseSnapshot u = units[i];
                float terrainY = SampleTerrainHeightSafe(u.Position.X, u.Position.Z);
                float worldY = u.IsAirUnit
                    ? Mathf.Max(terrainY + 14f, u.AltitudeMeters + 4f)
                    : Mathf.Max(terrainY + 6.5f, u.AltitudeMeters + 6.5f);

                Vector3 sp = cam.WorldToScreenPoint(new Vector3(u.Position.X, worldY, u.Position.Z));
                if (sp.z <= 1f)
                    continue;

                float gx = sp.x / scale;
                float gy = (Screen.height - sp.y) / scale;
                if (gx < 20f || gx > vw - 20f || gy < 48f || gy > consoleTopY)
                    continue;

                string roleGlyph = GetNatoRoleGlyph(u.Role);
                string label = string.IsNullOrEmpty(u.Callsign)
                    ? roleGlyph
                    : $"{roleGlyph} {TruncateLabel(u.Callsign, 16)}";
                if (!u.IsAlive)
                    label = $"✕ {label}";

                Color frameCol = !u.IsAlive
                    ? DeadUnitTint
                    : (u.IsFriendlyToPlayer ? NatoBlue : PactRed);

                float boxW = Mathf.Clamp(label.Length * 7.2f + 16f, 68f, 164f);
                var plaqueRect = new Rect(gx - boxW * 0.5f, gy - 24f, boxW, 22f);

                DrawSolidRect(plaqueRect, new Color(0.05f, 0.07f, 0.10f, 0.86f));
                DrawBorderRect(plaqueRect, frameCol, 1.5f);

                if (u.IsAlive)
                {
                    float hpW = (boxW - 4f) * Mathf.Clamp01(u.HealthRatio);
                    DrawSolidRect(new Rect(plaqueRect.x + 2f, plaqueRect.yMax - 3.5f, hpW, 2f), frameCol);
                }

                Color prevContent = GUI.contentColor;
                GUI.contentColor = !u.IsAlive ? new Color(0.75f, 0.75f, 0.78f, 0.85f) : Color.white;
                GUI.Label(new Rect(plaqueRect.x + 4f, plaqueRect.y + 1f, plaqueRect.width - 8f, 18f), label, _unitTagStyle);
                GUI.contentColor = prevContent;
            }
        }

        private void Draw1989VhsNewsreelOverlay(float vw, float vh)
        {
            // Subtle horizontal CRT scanlines
            Color scanCol = new Color(0.0f, 0.0f, 0.0f, 0.14f);
            for (float y = 0f; y < vh; y += 6f)
            {
                DrawSolidRect(new Rect(0f, y, vw, 1.5f), scanCol);
            }

            // Animated VHS tracking noise bar near top/bottom edges
            float trackY = ((Time.unscaledTime * 48f) % (vh + 120f)) - 60f;
            DrawSolidRect(new Rect(0f, trackY, vw, 4f), new Color(0.85f, 0.92f, 1.0f, 0.07f));
            DrawSolidRect(new Rect(0f, 0f, vw, 68f), new Color(0.02f, 0.03f, 0.04f, 0.58f));

            // Viewfinder corner brackets
            Color bracketCol = new Color(0.92f, 0.96f, 0.92f, 0.65f);
            const float m = 34f;
            const float arm = 32f;
            DrawSolidRect(new Rect(m, m + 42f, arm, 2f), bracketCol);
            DrawSolidRect(new Rect(m, m + 42f, 2f, arm), bracketCol);
            DrawSolidRect(new Rect(vw - m - arm, m + 42f, arm, 2f), bracketCol);
            DrawSolidRect(new Rect(vw - m - 2f, m + 42f, 2f, arm), bracketCol);

            // Blinking red REC indicator + 1989 VHS Camcorder Header
            bool blinkOn = ((int)(Time.unscaledTime * 2.4f) % 2) == 0;
            if (blinkOn)
            {
                DrawSolidRect(new Rect(44f, 18f, 14f, 14f), new Color(0.98f, 0.18f, 0.18f, 0.96f));
            }

            int cutNum = Mathf.Clamp(_activeNewsreelCutIndex + 1, 1, Math.Max(1, _newsreelCuts.Count));
            int totalCuts = Math.Max(1, _newsreelCuts.Count);
            NewsreelCut activeCut = (_newsreelCuts.Count > 0 && _activeNewsreelCutIndex < _newsreelCuts.Count)
                ? _newsreelCuts[_activeNewsreelCutIndex]
                : default;

            string headline = FormatHeadlineEventTag(activeCut.HeadlineEventKind);
            GUI.Label(
                new Rect(68f, 11f, vw - 140f, 28f),
                $"REC   PLAY ►   VHS-HQ SP   //   1989 FULDA TAC-NEWSREEL   [CUT {cutNum:D2}/{totalCuts:D2}: {headline}]",
                _vhsBigStyle);

            string gridCoords = $"WORLD POS X:{activeCut.FocusPosition.X:+0000;-0000}m  Z:{activeCut.FocusPosition.Z:+0000;-0000}m   ALT:{activeCut.FocusAltitudeMeters:0}m";
            string tc = FormatNewsreelTimecode(_scrubTimeSec);
            GUI.Label(
                new Rect(68f, 38f, vw - 140f, 24f),
                $"AUG 1989  CENTAG COMBAT CAMERA   |   {gridCoords}   |   TC {tc}",
                _vhsTextStyle);
        }

        private void DrawTacViewTimelineConsole(float vw, float vh)
        {
            float panelW = Mathf.Min(1080f, vw - 48f);
            float panelH = 136f;
            float panelX = (vw - panelW) * 0.5f;
            float panelY = vh - panelH - 14f;

            var panelRect = new Rect(panelX, panelY, panelW, panelH);
            DrawSolidRect(panelRect, new Color(0.05f, 0.08f, 0.12f, 0.94f));
            DrawBorderRect(panelRect, _revealAllTwoSided ? new Color(0.28f, 0.82f, 0.56f, 0.90f) : new Color(0.24f, 0.68f, 0.98f, 0.90f), 2f);

            // Row 1: Mode Title + FoW Fairness Status + Telemetry Counters
            string modeTitle = _revealAllTwoSided
                ? "BLACK BOX 3D TACVIEW  //  POST-BATTLE AAR (FULL RED + BLUE TELEMETRY)"
                : "BLACK BOX 3D TACVIEW  //  PAUSED (FOG-OF-WAR FAIRNESS: UNSPOTTED MASKED)";

            GUI.Label(new Rect(panelX + 16f, panelY + 8f, panelW - 385f, 26f), modeTitle, _headerStyle);

            int unitCount = _currentSnapshot != null ? _currentSnapshot.Units.Count : 0;
            int arcCount = _currentSnapshot != null ? _currentSnapshot.Events.Count : 0;
            GUI.Label(
                new Rect(panelX + panelW - 365f, panelY + 8f, 349f, 26f),
                $"TRACKS: {unitCount}   ACTIVE VECTORS: {arcCount}   T={FormatClock(_scrubTimeSec)} / {FormatClock(_timelineMaxSec)}",
                _subHeaderStyle);

            // Row 2: Interactive Timeline Scrubber + Event Tick Marks
            float barX = panelX + 16f;
            float barY = panelY + 42f;
            float barW = panelW - 32f;
            float barH = 24f;
            var trackRect = new Rect(barX, barY, barW, barH);

            DrawSolidRect(trackRect, new Color(0.11f, 0.15f, 0.21f, 0.96f));
            DrawBorderRect(trackRect, new Color(0.30f, 0.39f, 0.50f, 0.85f), 1f);

            float duration = Mathf.Max(0.1f, _timelineMaxSec - _timelineMinSec);
            float progress01 = Mathf.Clamp01((_scrubTimeSec - _timelineMinSec) / duration);
            DrawSolidRect(new Rect(barX + 1f, barY + 1f, (barW - 2f) * progress01, barH - 2f), new Color(0.16f, 0.45f, 0.72f, 0.45f));

            // Plot color-coded ballistic & kill ticks along the timeline
            for (int i = 0; i < _timelineEvents.Count; i++)
            {
                RbbCombatEvent ev = _timelineEvents[i];
                float evT01 = Mathf.Clamp01((ev.TimeSec - _timelineMinSec) / duration);
                float tx = barX + 2f + evT01 * (barW - 4f);
                bool major = ev.Kind == eRbbCombatEventKind.UnitKill
                    || ev.Kind == eRbbCombatEventKind.PlatoonWiped
                    || ev.Kind == eRbbCombatEventKind.AirDowned;
                float tickH = major ? (barH - 2f) : (barH * 0.52f);
                Color tc = GetBallisticColor(ev.BallisticCategory);
                tc.a = major ? 0.95f : 0.65f;
                DrawSolidRect(new Rect(tx, barY + barH - tickH - 1f, major ? 2.5f : 1.5f, tickH), tc);
            }

            // Playhead cursor line
            float headX = barX + progress01 * (barW - 3f);
            DrawSolidRect(new Rect(headX, barY - 3f, 3f, barH + 6f), Color.white);

            // Mouse click / drag timeline scrubbing
            Event guiEv = Event.current;
            if (guiEv != null && (guiEv.type == EventType.MouseDown || guiEv.type == EventType.MouseDrag) && guiEv.button == 0)
            {
                if (trackRect.Contains(guiEv.mousePosition))
                {
                    float clicked01 = Mathf.Clamp01((guiEv.mousePosition.x - barX) / Mathf.Max(1f, barW));
                    _scrubTimeSec = _timelineMinSec + clicked01 * duration;
                    _isScrubPlaying = false;
                    if (IsNewsreelActive)
                    {
                        StopNewsreelKeepTacView();
                    }
                    RefreshCurrentFrameSnapshot();
                    Update3DWorldMarkersAndBallisticLines();
                    guiEv.Use();
                }
            }

            // Row 3: Transport Buttons + VHS Newsreel Toggle + Ballistic Color Legend + Exit
            float btnY = panelY + 82f;
            float cx = panelX + 16f;

            if (GUI.Button(new Rect(cx, btnY, 54f, 36f), "|<", _btnStyle))
            {
                if (IsNewsreelActive) StopNewsreelKeepTacView();
                _isScrubPlaying = false;
                _scrubTimeSec = _timelineMinSec;
            }
            cx += 60f;

            if (GUI.Button(new Rect(cx, btnY, 62f, 36f), "-5.0s", _btnStyle))
            {
                if (IsNewsreelActive) StopNewsreelKeepTacView();
                _isScrubPlaying = false;
                _scrubTimeSec = Mathf.Max(_timelineMinSec, _scrubTimeSec - 5f);
            }
            cx += 68f;

            string playLabel = _isScrubPlaying ? "PAUSE" : "PLAY ►";
            if (GUI.Button(new Rect(cx, btnY, 92f, 36f), playLabel, _accentBtnStyle))
            {
                if (IsNewsreelActive) StopNewsreelKeepTacView();
                if (!_isScrubPlaying && _scrubTimeSec >= _timelineMaxSec - 0.05f)
                    _scrubTimeSec = _timelineMinSec;
                _isScrubPlaying = !_isScrubPlaying;
            }
            cx += 98f;

            if (GUI.Button(new Rect(cx, btnY, 62f, 36f), "+5.0s", _btnStyle))
            {
                if (IsNewsreelActive) StopNewsreelKeepTacView();
                _isScrubPlaying = false;
                _scrubTimeSec = Mathf.Min(_timelineMaxSec, _scrubTimeSec + 5f);
            }
            cx += 68f;

            if (GUI.Button(new Rect(cx, btnY, 68f, 36f), ">| NOW", _btnStyle))
            {
                if (IsNewsreelActive) StopNewsreelKeepTacView();
                _isScrubPlaying = false;
                _scrubTimeSec = _timelineMaxSec;
            }
            cx += 76f;

            if (GUI.Button(new Rect(cx, btnY, 68f, 36f), $"{_playbackSpeed:0.#}x", _btnStyle))
            {
                if (_playbackSpeed < 0.9f) _playbackSpeed = 1.0f;
                else if (_playbackSpeed < 1.9f) _playbackSpeed = 2.0f;
                else if (_playbackSpeed < 3.9f) _playbackSpeed = 4.0f;
                else _playbackSpeed = 0.5f;
            }
            cx += 78f;

            string reelBtnText = IsNewsreelActive ? "■ STOP VHS (SHIFT+F7)" : "► 90s VHS REEL (SHIFT+F7)";
            if (GUI.Button(new Rect(cx, btnY, 212f, 36f), reelBtnText, IsNewsreelActive ? _accentBtnStyle : _btnStyle))
            {
                ToggleVhsNewsreel();
            }
            cx += 222f;

            // Legend swatches
            DrawLegendSwatch(cx, btnY + 3f, SabotCyan, "SABOT");
            DrawLegendSwatch(cx + 68f, btnY + 3f, AtgmMagenta, "ATGM");
            DrawLegendSwatch(cx, btnY + 20f, HeOrange, "HE/ARTY");
            DrawLegendSwatch(cx + 68f, btnY + 20f, AaAmber, "AA");

            string exitText = IsEndOfSessionInScene() ? "RESULTS (ESC)" : "EXIT (ESC/F7)";
            if (GUI.Button(new Rect(panelX + panelW - 144f, btnY, 128f, 36f), exitText, _btnStyle))
            {
                ExitTacView(replayDeferredUnload: true);
            }
        }

        private void DrawLegendSwatch(float x, float y, Color col, string text)
        {
            DrawSolidRect(new Rect(x, y + 3f, 10f, 10f), col);
            GUI.Label(new Rect(x + 14f, y - 1f, 54f, 18f), text, _unitTagStyle);
        }

        // =====================================================================
        // End-of-Battle uGUI Injection & FadeGroup Coordination (Review Focus #1)
        // =====================================================================

        public void NotifyEndOfBattleReached()
        {
            // Handled live by IsEndOfSessionInScene() OnGUI banner + OnPostBattleInfoShown uGUI clone
        }

        public void OnPostBattleInfoShown(PostBattleInfoBase postBattleInfo)
        {
            if (postBattleInfo == null)
                return;

            FadeGroup pbFg = null;
            try
            {
                if (FadeGroupMarkerManager.active != null)
                    pbFg = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.PostBattleStats);
            }
            catch { }

            TryInjectUguiInspectButton(postBattleInfo.transform, pbFg, ref _injectedPostBattleButtonGo, ref _injectedPostBattleFadeGroup);
        }

        public void OnPostPhaseMenuShown(PostPhaseMenu postPhaseMenu)
        {
            if (postPhaseMenu == null)
                return;

            FadeGroup ppFg = null;
            try
            {
                FieldInfo fi = typeof(PostPhaseMenu).GetField("fcg", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                ppFg = fi?.GetValue(postPhaseMenu) as FadeGroup;
            }
            catch { }

            TryInjectUguiInspectButton(postPhaseMenu.transform, ppFg, ref _injectedPostPhaseButtonGo, ref _injectedPostPhaseFadeGroup);
        }

        private void TryInjectUguiInspectButton(Transform root, FadeGroup explicitFadeGroup, ref GameObject slot, ref FadeGroup slotFadeGroup)
        {
            try
            {
                if (slot == null)
                    slot = null;
                if (slotFadeGroup == null)
                    slotFadeGroup = null;
                if (slot != null || root == null)
                    return;

                FadeGroup fg = explicitFadeGroup != null
                    ? explicitFadeGroup
                    : (root.GetComponentInChildren<FadeGroup>(includeInactive: true) ?? root.GetComponentInParent<FadeGroup>());
                Transform hostParent = fg != null ? fg.transform : root;

                Button templateBtn = root.GetComponentInChildren<Button>(includeInactive: true);
                if (templateBtn == null && hostParent != root)
                {
                    templateBtn = hostParent.GetComponentInChildren<Button>(includeInactive: true);
                }
                if (templateBtn == null && root.parent != null)
                {
                    templateBtn = root.parent.GetComponentInChildren<Button>(includeInactive: true);
                }
                if (templateBtn == null)
                    return;

                GameObject clone = Instantiate(templateBtn.gameObject, hostParent);
                clone.name = "BlackBoxInspectTacViewButton";

                // Strip any vanilla button behaviour subclasses (ToMenuButton / PostBattleFoldButton) so click only runs TacView
                MonoBehaviour[] behaviours = clone.GetComponents<MonoBehaviour>();
                for (int i = 0; i < behaviours.Length; i++)
                {
                    MonoBehaviour mb = behaviours[i];
                    if (mb == null)
                        continue;
                    if (mb is Button || mb is Image || mb is TMP_Text || mb is Text)
                        continue;
                    string ns = mb.GetType().Namespace ?? string.Empty;
                    if (ns.StartsWith("birdseye", StringComparison.Ordinal))
                    {
                        DestroyImmediate(mb);
                    }
                }

                RectTransform rt = clone.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0.5f, 1f);
                    rt.anchorMax = new Vector2(0.5f, 1f);
                    rt.pivot = new Vector2(0.5f, 1f);
                    rt.sizeDelta = new Vector2(310f, 42f);
                    rt.anchoredPosition = new Vector2(0f, -78f);
                }

                TMP_Text tmp = clone.GetComponentInChildren<TMP_Text>(includeInactive: true);
                if (tmp != null)
                {
                    tmp.text = "[INSPECT 3D TACVIEW (F7)]";
                    tmp.enableAutoSizing = true;
                    tmp.fontSizeMin = 12f;
                    tmp.fontSizeMax = 18f;
                }
                else
                {
                    Text legacyText = clone.GetComponentInChildren<Text>(includeInactive: true);
                    if (legacyText != null)
                        legacyText.text = "[INSPECT 3D TACVIEW (F7)]";
                }

                Button btn = clone.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick = new Button.ButtonClickedEvent();
                    btn.interactable = true;
                    btn.onClick.AddListener(() => EnterTacView(startNewsreel: false));
                }

                slotFadeGroup = fg;
                bool showNow = BlackBoxLifecycleGuards.ShouldShowInjectedEndOfBattleButton(
                    isInScene: GameQueries.isInScene,
                    isEndOfSession: IsEndOfSessionInScene(),
                    isTacViewActive: IsTacViewActive,
                    isHudHidden: IsHudHiddenByPlayer(),
                    isParentPanelVisible: fg == null || fg.isVisible);
                clone.SetActive(showNow);
                slot = clone;
                BlackBoxPlugin.Log?.LogInfo($"[{BlackBoxPlugin.PluginName}] Injected [INSPECT 3D TACVIEW (F7)] button inside end-of-battle FadeGroup.");
            }
            catch (Exception ex)
            {
                BlackBoxPlugin.DebugLog($"uGUI button injection fallback to OnGUI banner: {ex.Message}");
            }
        }

        private void SyncInjectedEndOfBattleButtons(bool isInScene)
        {
            bool isEndOfSession = isInScene && IsEndOfSessionInScene();
            bool hudHidden = isInScene && IsHudHiddenByPlayer();

            SyncSingleInjectedButtonSlot(
                isInScene: isInScene,
                isEndOfSession: isEndOfSession,
                hudHidden: hudHidden,
                slotGo: ref _injectedPostBattleButtonGo,
                slotFg: ref _injectedPostBattleFadeGroup);

            SyncSingleInjectedButtonSlot(
                isInScene: isInScene,
                isEndOfSession: isEndOfSession,
                hudHidden: hudHidden,
                slotGo: ref _injectedPostPhaseButtonGo,
                slotFg: ref _injectedPostPhaseFadeGroup);
        }

        private static void SyncSingleInjectedButtonSlot(
            bool isInScene,
            bool isEndOfSession,
            bool hudHidden,
            ref GameObject slotGo,
            ref FadeGroup slotFg)
        {
            if (slotFg == null)
            {
                slotFg = null;
            }

            if (slotGo == null)
            {
                slotGo = null;
                slotFg = null;
                return;
            }

            if (!isInScene)
            {
                if (slotGo.activeSelf)
                    slotGo.SetActive(false);
                return;
            }

            bool parentVisible = slotFg == null || slotFg.isVisible;
            bool shouldShow = BlackBoxLifecycleGuards.ShouldShowInjectedEndOfBattleButton(
                isInScene: true,
                isEndOfSession: isEndOfSession,
                isTacViewActive: IsTacViewActive,
                isHudHidden: hudHidden,
                isParentPanelVisible: parentVisible);

            if (slotGo.activeSelf != shouldShow)
            {
                slotGo.SetActive(shouldShow);
            }
        }

        private void TemporarilyHideVanillaOverlaysFor3DInspection(bool endOfBattle)
        {
            _hidPlayerHudFadeGroup = false;
            _hidPostBattleFadeGroup = false;
            _hidPostPhaseFadeGroup = false;

            try
            {
                if (FadeGroupMarkerManager.active != null)
                {
                    FadeGroup hudFg = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.PlayerHUD);
                    if (hudFg != null && hudFg.isVisible)
                    {
                        hudFg.ForceSwitch(false);
                        _hidPlayerHudFadeGroup = true;
                    }

                    if (endOfBattle)
                    {
                        FadeGroup pbFg = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.PostBattleStats);
                        if (pbFg != null && pbFg.isVisible)
                        {
                            pbFg.ForceSwitch(false);
                            _hidPostBattleFadeGroup = true;
                        }
                    }
                }
            }
            catch { }

            if (endOfBattle)
            {
                try
                {
                    if (PostPhaseMenu.active != null)
                    {
                        FieldInfo fi = typeof(PostPhaseMenu).GetField("fcg", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        FadeGroup pfg = fi?.GetValue(PostPhaseMenu.active) as FadeGroup;
                        if (pfg != null && pfg.isVisible)
                        {
                            pfg.ForceSwitch(false);
                            _hidPostPhaseFadeGroup = true;
                        }
                    }
                }
                catch { }
            }
        }

        private void RestoreVanillaOverlays()
        {
            if (_hidPlayerHudFadeGroup)
            {
                _hidPlayerHudFadeGroup = false;
                try
                {
                    FadeGroup hudFg = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.PlayerHUD);
                    if (hudFg != null)
                        hudFg.ForceSwitch(true);
                }
                catch { }
            }

            if (_hidPostBattleFadeGroup)
            {
                _hidPostBattleFadeGroup = false;
                try
                {
                    FadeGroup fg = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.PostBattleStats);
                    if (fg != null)
                        fg.ForceSwitch(true);
                }
                catch { }
            }

            if (_hidPostPhaseFadeGroup)
            {
                _hidPostPhaseFadeGroup = false;
                try
                {
                    if (PostPhaseMenu.active != null)
                    {
                        FieldInfo fi = typeof(PostPhaseMenu).GetField("fcg", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        FadeGroup pfg = fi?.GetValue(PostPhaseMenu.active) as FadeGroup;
                        if (pfg != null)
                            pfg.ForceSwitch(true);
                    }
                }
                catch { }
            }
        }

        internal bool ShouldDeferSceneUnload(bool isUnloadSessionCall)
        {
            if (!IsTacViewActive)
                return false;

            // Review Focus #1: Keep MapScenesUnloader's 3D terrain scenes loaded while inspecting TacView
            bool hasLoadedMapScenes = MapScenesUnloader.active == null || GameQueries.isInScene;
            if (!hasLoadedMapScenes)
                return false;

            if (isUnloadSessionCall)
                _deferredUnloadSession = true;
            else
                _deferredUnloadActiveScene = true;

            BlackBoxPlugin.Log?.LogInfo($"[{BlackBoxPlugin.PluginName}] Deferred MapScenesUnloader / scene teardown while 3D TacView is open.");
            return true;
        }

        // =====================================================================
        // Camera Save / Restore & Helpers (Review Focus #4)
        // =====================================================================

        private void CapturePreTacViewCameraState()
        {
            _savedCamera = default;
            Camera cam = ResolveMainCamera();
            if (cam == null)
                return;

            _savedCamera.Valid = true;
            _savedCamera.Position = cam.transform.position;
            _savedCamera.Rotation = cam.transform.rotation;
            _savedCamera.FieldOfView = cam.fieldOfView;

            RegimentsCameraController regCam = RegimentsCameraController.active;
            if (regCam != null && FiDesiredPos != null && FiDesiredRot != null)
            {
                try
                {
                    _savedCamera.DesiredPosition = (Vector3)FiDesiredPos.GetValue(regCam);
                    _savedCamera.DesiredRotation = (Quaternion)FiDesiredRot.GetValue(regCam);
                    if (FiDesiredPan != null) _savedCamera.DesiredPan = (float)FiDesiredPan.GetValue(regCam);
                    if (FiCurFocusOffset != null) _savedCamera.CurFocusOffset = (float)FiCurFocusOffset.GetValue(regCam);
                    if (FiHeightT != null) _savedCamera.HeightT = (float)FiHeightT.GetValue(regCam);
                    if (FiInclineT != null) _savedCamera.InclineT = (float)FiInclineT.GetValue(regCam);
                    _savedCamera.HasRegCamFields = true;
                }
                catch { }
            }

            RegimentsCameraFocus focus = RegimentsCameraFocus.active;
            if (focus != null && FiFocusPos != null && FiPrevFocusPos != null)
            {
                try
                {
                    _savedCamera.FocusPos = (Vector3)FiFocusPos.GetValue(focus);
                    _savedCamera.PrevFocusPos = (Vector3)FiPrevFocusPos.GetValue(focus);
                    _savedCamera.HasFocusFields = true;
                }
                catch { }
            }
        }

        private void RestorePreTacViewCameraState()
        {
            if (!_savedCamera.Valid)
                return;

            Camera cam = ResolveMainCamera();
            if (cam != null)
            {
                cam.transform.position = _savedCamera.Position;
                cam.transform.rotation = _savedCamera.Rotation;
                cam.fieldOfView = _savedCamera.FieldOfView;
            }

            RegimentsCameraFocus focus = RegimentsCameraFocus.active;
            if (_savedCamera.HasFocusFields && focus != null)
            {
                try
                {
                    FiFocusPos?.SetValue(focus, _savedCamera.FocusPos);
                    FiPrevFocusPos?.SetValue(focus, _savedCamera.PrevFocusPos);
                }
                catch { }
            }

            RegimentsCameraController regCam = RegimentsCameraController.active;
            if (_savedCamera.HasRegCamFields && regCam != null)
            {
                try
                {
                    FiDesiredPos?.SetValue(regCam, _savedCamera.DesiredPosition);
                    FiDesiredRot?.SetValue(regCam, _savedCamera.DesiredRotation);
                    FiDesiredPan?.SetValue(regCam, _savedCamera.DesiredPan);
                    FiCurFocusOffset?.SetValue(regCam, _savedCamera.CurFocusOffset);
                    FiHeightT?.SetValue(regCam, _savedCamera.HeightT);
                    FiInclineT?.SetValue(regCam, _savedCamera.InclineT);
                }
                catch { }
            }
        }

        private void ForceResetOnSceneExit()
        {
            IsTacViewActive = false;
            IsNewsreelActive = false;
            IsMidBattlePauseLocked = false;
            _hasNewsreelCamPose = false;
            _isScrubPlaying = false;
            _deferredUnloadSession = false;
            _deferredUnloadActiveScene = false;
            _hidPlayerHudFadeGroup = false;
            _hidPostBattleFadeGroup = false;
            _hidPostPhaseFadeGroup = false;

            if (_injectedPostBattleButtonGo == null)
                _injectedPostBattleButtonGo = null;
            if (_injectedPostBattleFadeGroup == null)
                _injectedPostBattleFadeGroup = null;
            if (_injectedPostPhaseButtonGo == null)
                _injectedPostPhaseButtonGo = null;
            if (_injectedPostPhaseFadeGroup == null)
                _injectedPostPhaseFadeGroup = null;

            HideAllPooled3DLines();
        }

        private static bool IsEndOfSessionInScene()
        {
            return GameQueries.isInScene && GameController.active != null && GameController.active.isEndOfSession;
        }

        private static bool IsHudHiddenByPlayer()
        {
            return ToggleGUIUserAction.active != null
                && ToggleGUIUserAction.active.currentMode == ToggleGUIUserAction.eGUIToggleModes.None;
        }

        private static Camera ResolveMainCamera()
        {
            Camera cam = null;
            try
            {
                if (CameraMarkerManager.active != null)
                    cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main, allowFail: true);
            }
            catch { }

            if (cam == null && RegimentsCameraController.active != null)
                cam = RegimentsCameraController.active.camera;
            if (cam == null && CineCameraController.active != null)
                cam = CineCameraController.active.camera;
            if (cam == null)
                cam = Camera.main;

            return cam;
        }

        private static float SampleTerrainHeightSafe(float worldX, float worldZ)
        {
            try
            {
                return MapHeightQueries.GetCoarseHeightAt(new Vector3(worldX, 0f, worldZ), onlyPositive: true);
            }
            catch
            {
                return 0f;
            }
        }

        private static string GetNatoRoleGlyph(eRbbUnitRole role)
        {
            switch (role)
            {
                case eRbbUnitRole.Tank: return "[ARM]";
                case eRbbUnitRole.MechanizedInfantry: return "[MECH]";
                case eRbbUnitRole.Infantry: return "[INF]";
                case eRbbUnitRole.Recon: return "[REC]";
                case eRbbUnitRole.AntiAir: return "[AA]";
                case eRbbUnitRole.Artillery: return "[ARTY]";
                case eRbbUnitRole.Helicopter: return "[HELO]";
                case eRbbUnitRole.FixedWing: return "[AIR]";
                case eRbbUnitRole.Headquarters: return "[HQ]";
                case eRbbUnitRole.Supply: return "[LOG]";
                case eRbbUnitRole.Atgm: return "[ATGM]";
                default: return "[UNIT]";
            }
        }

        private static string FormatHeadlineEventTag(eRbbCombatEventKind kind)
        {
            switch (kind)
            {
                case eRbbCombatEventKind.PlatoonWiped: return "PLATOON DESTROYED";
                case eRbbCombatEventKind.AirDowned: return "AIRCRAFT DOWNED";
                case eRbbCombatEventKind.UnitKill: return "ARMOR KILL CONFIRMED";
                case eRbbCombatEventKind.ArtilleryImpact: return "ARTILLERY FIRE MISSION";
                default: return "DIRECT FIRE CONTACT";
            }
        }

        private static string FormatClock(float sec)
        {
            if (float.IsNaN(sec) || sec < 0f) sec = 0f;
            int totalTenths = Mathf.RoundToInt(sec * 10f);
            int mins = totalTenths / 600;
            int secs = (totalTenths / 10) % 60;
            int tenths = totalTenths % 10;
            return $"{mins:D2}:{secs:D2}.{tenths}";
        }

        private static string FormatNewsreelTimecode(float sec)
        {
            if (float.IsNaN(sec) || sec < 0f) sec = 0f;
            int mins = (int)(sec / 60f);
            int secs = ((int)sec) % 60;
            int frames = ((int)(sec * 25f)) % 25; // PAL 25fps West German broadcast
            return $"00:{mins:D2}:{secs:D2}:{frames:D2}";
        }

        private static string TruncateLabel(string s, int maxChars)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxChars)
                return s ?? string.Empty;
            return s.Substring(0, maxChars - 1) + "…";
        }

        private void EnsureGuiResources()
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

            if (_headerStyle != null)
                return;

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.92f, 0.96f, 1.0f, 1f) }
            };

            _subHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleRight,
                normal = { textColor = new Color(0.72f, 0.84f, 0.96f, 1f) }
            };

            _btnStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.93f, 0.74f, 0.38f, 1f) },
                hover = { textColor = Color.white }
            };

            _accentBtnStyle = new GUIStyle(_btnStyle)
            {
                normal = { textColor = new Color(0.32f, 0.94f, 1.0f, 1f) }
            };

            _unitTagStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                clipping = TextClipping.Clip,
                normal = { textColor = Color.white }
            };

            _vhsBigStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.96f, 0.96f, 0.88f, 0.96f) }
            };

            _vhsTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.84f, 0.92f, 0.86f, 0.90f) }
            };
        }

        private void DrawSolidRect(Rect rect, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _whiteTex);
            GUI.color = prev;
        }

        private void DrawBorderRect(Rect rect, Color color, float thickness)
        {
            DrawSolidRect(new Rect(rect.x, rect.y, rect.width, thickness), color);
            DrawSolidRect(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
            DrawSolidRect(new Rect(rect.x, rect.y, thickness, rect.height), color);
            DrawSolidRect(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
        }
    }

    // =========================================================================
    // Harmony Patches [10..19] — Scene Lifecycle, Pause Lock, Input Lock & VHS Camera
    // =========================================================================

    [HarmonyPatch(typeof(PostPhaseMenu), nameof(PostPhaseMenu.Show))]
    internal static class Patch_PostPhaseMenu_Show
    {
        private static void Postfix(PostPhaseMenu __instance)
        {
            BattleRecorderService.Instance?.NotifyBattleFinished();
            TacViewScrubberUI.Instance?.OnPostPhaseMenuShown(__instance);
        }
    }

    [HarmonyPatch(typeof(MapLoadingController), nameof(MapLoadingController.UnloadActiveScene))]
    internal static class Patch_MapLoadingController_UnloadActiveScene
    {
        private static bool Prefix(ref Coroutine __result)
        {
            if (TacViewScrubberUI.Instance != null && TacViewScrubberUI.Instance.ShouldDeferSceneUnload(isUnloadSessionCall: false))
            {
                __result = null;
                return false;
            }

            BattleRecorderService.Instance?.FlushAndCloseActiveSession("UnloadActiveScene");
            return true;
        }
    }

    [HarmonyPatch(typeof(GameController), nameof(GameController.UnloadSession))]
    internal static class Patch_GameController_UnloadSession
    {
        private static bool Prefix()
        {
            if (TacViewScrubberUI.Instance != null && TacViewScrubberUI.Instance.ShouldDeferSceneUnload(isUnloadSessionCall: true))
            {
                return false;
            }

            BattleRecorderService.Instance?.FlushAndCloseActiveSession("UnloadSession");
            return true;
        }
    }

    [HarmonyPatch(typeof(PauseManager), nameof(PauseManager.Unpause))]
    internal static class Patch_PauseManager_Unpause
    {
        private static bool Prefix()
        {
            if (TacViewScrubberUI.IsMidBattlePauseLocked)
                return false;
            return true;
        }
    }

    [HarmonyPatch(typeof(SessionMenuUserAction), "ProcessEscape")]
    internal static class Patch_SessionMenuUserAction_ProcessEscape
    {
        private static bool Prefix()
        {
            if (TacViewScrubberUI.WasEscapeConsumedThisFrame)
            {
                return false;
            }
            if (TacViewScrubberUI.IsTacViewActive)
            {
                TacViewScrubberUI.Instance?.ExitTacView(replayDeferredUnload: true);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SelectionUserAction), "SceneUpdate")]
    internal static class Patch_SelectionUserAction_SceneUpdate
    {
        private static bool Prefix()
        {
            return !TacViewScrubberUI.IsTacViewActive;
        }
    }

    [HarmonyPatch(typeof(MoveUserAction), "IsMapClickAllowed")]
    internal static class Patch_MoveUserAction_IsMapClickAllowed
    {
        private static bool Prefix(ref bool __result)
        {
            if (TacViewScrubberUI.IsTacViewActive)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ContextualUserAction), "SatisfiesEnterCondition")]
    internal static class Patch_ContextualUserAction_SatisfiesEnterCondition
    {
        private static bool Prefix(ref bool __result)
        {
            if (TacViewScrubberUI.IsTacViewActive)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ContextualMoveUserAction), "SatisfiesEnterCondition")]
    internal static class Patch_ContextualMoveUserAction_SatisfiesEnterCondition
    {
        private static bool Prefix(ref bool __result)
        {
            if (TacViewScrubberUI.IsTacViewActive)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(RegimentsCameraController), "LateUpdate")]
    internal static class Patch_RegimentsCameraController_LateUpdate
    {
        private static void Postfix()
        {
            if (TacViewScrubberUI.IsTacViewActive && TacViewScrubberUI.IsNewsreelActive)
            {
                TacViewScrubberUI.Instance?.ApplyNewsreelCameraPose();
            }
        }
    }
}
