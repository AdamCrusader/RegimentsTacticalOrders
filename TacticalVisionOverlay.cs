using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Vision;

namespace RegimentsTacticalOrders
{
    public enum eTacticalOverlayMode
    {
        Off = 0,
        FriendlyBlindSpots = 1,
        EnemyKillZones = 2,
        Combined = 3
    }

    public enum eOverlayVisualStyle
    {
        NatoTactical = 0,
        MinimalistContours = 1,
        WarnoSmooth = 2
    }

    public enum eOverlayQualityPreset
    {
        Auto = 0,
        Low = 1,
        Medium = 2,
        High = 3,
        Ultra = 4
    }

    internal sealed class LowPriorityWorkerPool : IDisposable
    {
        private readonly int _helperCount;
        private readonly Thread _coordThread;
        private readonly Thread[] _helperThreads;

        private readonly AutoResetEvent _jobWakeEvent = new AutoResetEvent(false);
        private readonly ManualResetEventSlim _jobDoneEvent = new ManualResetEventSlim(true);

        private readonly ManualResetEventSlim _stepWakeSignal = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _stepHelpersDone = new ManualResetEventSlim(true);

        private Action _currentJob;
        private Action<int> _currentStepBody;
        private int _currentItemCount;
        private int _nextItemIndex;
        private int _activeHelpers;
        private int _stepGeneration;

        private int _isJobRunning;
        private int _isJobReadyToCommit;
        private volatile bool _disposing;
        private Exception _lastError;

        public int TotalWorkerCount => _helperCount + 1;
        public bool IsJobRunning => Volatile.Read(ref _isJobRunning) != 0;
        public bool IsJobReadyToCommit => Volatile.Read(ref _isJobReadyToCommit) != 0;
        public Exception LastError => _lastError;

        public LowPriorityWorkerPool(int totalWorkers)
        {
            totalWorkers = Mathf.Clamp(totalWorkers, 1, 8);
            _helperCount = totalWorkers - 1;

            _coordThread = new Thread(CoordinatorLoop)
            {
                Name = "RegimentsOverlay_Coord",
                IsBackground = true,
                Priority = System.Threading.ThreadPriority.BelowNormal
            };
            _coordThread.Start();

            _helperThreads = new Thread[_helperCount];
            for (int i = 0; i < _helperCount; i++)
            {
                var ht = new Thread(HelperLoop)
                {
                    Name = $"RegimentsOverlay_Helper_{i + 1}",
                    IsBackground = true,
                    Priority = System.Threading.ThreadPriority.BelowNormal
                };
                _helperThreads[i] = ht;
                ht.Start();
            }
        }

        public void StartJob(Action job)
        {
            WaitForCompletion();
            _lastError = null;
            _currentJob = job;
            Volatile.Write(ref _isJobReadyToCommit, 0);
            Volatile.Write(ref _isJobRunning, 1);
            _jobDoneEvent.Reset();
            _jobWakeEvent.Set();
        }

        public void AcknowledgeCommit()
        {
            Volatile.Write(ref _isJobReadyToCommit, 0);
        }

        public void WaitForCompletion()
        {
            if (Volatile.Read(ref _isJobRunning) != 0)
            {
                _jobDoneEvent.Wait();
            }
        }

        public void RunParallel(int itemCount, Action<int> body)
        {
            if (itemCount <= 0)
                return;

            if (_helperCount == 0 || itemCount == 1)
            {
                for (int i = 0; i < itemCount; i++)
                    body(i);
                return;
            }

            _currentStepBody = body;
            _currentItemCount = itemCount;
            _nextItemIndex = 0;
            _activeHelpers = _helperCount;
            _stepHelpersDone.Reset();

            Interlocked.Increment(ref _stepGeneration);
            _stepWakeSignal.Set();

            DrainWorkItems();

            _stepHelpersDone.Wait();
            _stepWakeSignal.Reset();
            _currentStepBody = null;
        }

        private void DrainWorkItems()
        {
            Action<int> body = _currentStepBody;
            int count = _currentItemCount;
            while (true)
            {
                int idx = Interlocked.Increment(ref _nextItemIndex) - 1;
                if (idx >= count)
                    break;
                body(idx);
            }
        }

        private void CoordinatorLoop()
        {
            while (!_disposing)
            {
                _jobWakeEvent.WaitOne();
                if (_disposing)
                    break;

                try
                {
                    _currentJob?.Invoke();
                }
                catch (Exception ex)
                {
                    _lastError = ex;
                }
                finally
                {
                    _currentJob = null;
                    Volatile.Write(ref _isJobReadyToCommit, 1);
                    Volatile.Write(ref _isJobRunning, 0);
                    _jobDoneEvent.Set();
                }
            }
        }

        private void HelperLoop()
        {
            int localGen = 0;
            while (!_disposing)
            {
                _stepWakeSignal.Wait();
                if (_disposing)
                    break;

                int curGen = Volatile.Read(ref _stepGeneration);
                if (curGen == localGen)
                {
                    Thread.Yield();
                    continue;
                }
                localGen = curGen;

                try
                {
                    DrainWorkItems();
                }
                catch (Exception ex)
                {
                    _lastError = ex;
                }
                finally
                {
                    if (Interlocked.Decrement(ref _activeHelpers) == 0)
                    {
                        _stepHelpersDone.Set();
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposing)
                return;

            WaitForCompletion();
            _disposing = true;
            _jobWakeEvent.Set();
            _stepWakeSignal.Set();

            try { _coordThread?.Join(300); } catch { }
            if (_helperThreads != null)
            {
                for (int i = 0; i < _helperThreads.Length; i++)
                {
                    try { _helperThreads[i]?.Join(300); } catch { }
                }
            }

            _jobWakeEvent.Dispose();
            _jobDoneEvent.Dispose();
            _stepWakeSignal.Dispose();
            _stepHelpersDone.Dispose();
        }
    }

    public class TacticalVisionOverlay : MonoBehaviour
    {
        private enum eContourLayer : byte
        {
            SightFrontierBlue = 0,
            StealthCoverAmber = 1,
            EnemySightlineOrange = 2,
            EnemyKillZoneRed = 3
        }

        private struct FriendlyObserver
        {
            public int instanceId;
            public Vector3 eyePos;
            public float darkVisRange;
            public float litVisRange;
            public float darkReachSq;
            public float litReachSq;
            public float maxVisRange;
            public float maxVisRangeSq;
            public float minX, maxX, minZ, maxZ;
        }

        private struct EnemyThreat
        {
            public int instanceId;
            public Vector3 eyePos;
            public float maxDirectWeaponRange;
            public float minDirectWeaponRange;
            public float maxVisRange;
            public float maxRadius;
            public float maxRadiusSq;
            public float minX, maxX, minZ, maxZ;
        }

        private struct PrevUnitBounds
        {
            public Vector3 eyePos;
            public float minX, maxX, minZ, maxZ;
            public int stamp;
        }

        private struct DirtyWorldBox
        {
            public float minX, maxX, minZ, maxZ;
        }

        private struct RawContourSegment
        {
            public Vector3 a;
            public Vector3 b;
            public long keyA;
            public long keyB;
        }

        private struct ContourPolylineDesc
        {
            public eContourLayer layer;
            public bool isLoop;
            public int startOffset;
            public int pointCount;
        }

        private static TacticalVisionOverlay _instance;
        public static TacticalVisionOverlay Instance => _instance;

        public static TacticalVisionOverlay EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_TacticalVisionOverlay");
                int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
                if (ignoreRaycast >= 0) go.layer = ignoreRaycast;
                _instance = go.AddComponent<TacticalVisionOverlay>();
            }
            return _instance;
        }

        public eTacticalOverlayMode CurrentMode { get; private set; } = eTacticalOverlayMode.Off;
        public bool IsOptionsOpen => _showOptionsPanel;

        // Fill mesh:
        // SubMesh 0 = solid subtle blind-spot defilade wash
        // SubMesh 1 = infinite-res world-tiled diagonal hatch
        // SubMesh 2 = Cold War NATO inward tick marks (hachures)
        private MeshFilter _fillMeshFilter;
        private MeshRenderer _fillMeshRenderer;
        private Mesh _fillMesh;
        private Material _solidFillMaterial;
        private Material _hatchFillMaterial;
        private Material _tickFillMaterial;
        private Texture2D _whiteTex;
        private Texture2D _hatchTileTex;
        private eOverlayVisualStyle _builtHatchTexStyle = (eOverlayVisualStyle)(-1);

        // True-vector contour LineRenderer pool (solid for hard boundaries + fine 8:1 dashed for soft boundaries)
        private Transform _lineContainer;
        private Material _lineSolidMaterial;
        private Material _lineDashedMaterial;
        private Texture2D _lineSolidAATex;
        private Texture2D _lineDashedAATex;
        private readonly List<LineRenderer> _linePool = new List<LineRenderer>(64);
        private readonly List<eContourLayer> _activeLineLayers = new List<eContourLayer>(64);
        private int _activeLineCount;

        // Hold-to-Peek & Order-Assist Auto-Dim state
        private eTacticalOverlayMode _lastNonOffMode = eTacticalOverlayMode.Combined;
        private bool _holdKeyPending;
        private float _holdKeyDownTime;
        private bool _isPeekingHold;
        private float _autoDimHoldBrightUntil;
        private float _currentAutoDimFactor = 1f;
        private bool _isBannerHovered;

        // Context-aware Helicopter AA Threat state
        private bool _captureHeloThreatMode;
        private bool _bgHeloThreatMode;
        private bool _lastHeloThreatMode;

        // Camera-Focus Tactical Spotlight state
        private Vector2 _lastExtractedFocusXZ;
        private bool _hasValidEvaluatedField;

        // Invisible uGUI raycast shield for Options Panel
        private GameObject _shieldCanvasGo;
        private RectTransform _shieldPanelRect;
        private bool _showOptionsPanel;
        private int _escapeConsumedFrame = -1;

        internal static bool TryConsumeEscapeForOptionsPanel()
        {
            if (_instance == null)
                return false;
            if (_instance._escapeConsumedFrame == Time.frameCount)
                return true;
            if (_instance._showOptionsPanel && _instance._listeningKeybindIndex < 0)
            {
                _instance._showOptionsPanel = false;
                _instance._escapeConsumedFrame = Time.frameCount;
                return true;
            }
            return false;
        }
        private float _configSaveDebounceTime = -1f;

        private const int MacroGrid = 16;
        private const int MacroBlockCount = MacroGrid * MacroGrid; // 256
        private const int MaxUnitsPerSide = 128;
        private const int MaxDirtyBoxes = 512;
        private const int HatchTexSize = 256;
        private const int MaxContourPoints = 49152;

        // Quality-preset scaled parameters
        private eOverlayQualityPreset _configuredPreset = (eOverlayQualityPreset)(-1);
        private eOverlayQualityPreset _resolvedPreset = eOverlayQualityPreset.High;
        private int _heightGridQuads = 192;
        private int _heightGridSide = 193;
        private float[] _liftedTerrainHeights;
        private int _fieldRes = 208;
        private float _presetDefaultInterval = 0.35f;

        private LowPriorityWorkerPool _workerPool;
        private Action _runFullPipelineDelegate;
        private Action<int> _evalMacroBlockDelegate;

        private int _fieldCount;
        private Vector3[] _fieldEyePoints;
        private byte[] _fieldCoverTypes;

        private float[] _rawClear;
        private float[] _rawAmbush;
        private float[] _rawKill;
        private float[] _rawWatch;
        private float[] _rawFriendDist;

        private float[] _smoothClear;
        private float[] _smoothAmbush;
        private float[] _smoothKill;
        private float[] _smoothWatch;
        private float[] _blurScratch;

        private float[] _effBlindField;
        private float[] _effAmbushField;
        private float[] _effKillField;
        private float[] _effWatchField;

        private readonly ushort[] _blockNearFriendlies = new ushort[MacroBlockCount * MaxUnitsPerSide];
        private readonly byte[] _blockNearFriendlyCounts = new byte[MacroBlockCount];
        private readonly ushort[] _blockRayFriendlies = new ushort[MacroBlockCount * MaxUnitsPerSide];
        private readonly byte[] _blockRayFriendlyCounts = new byte[MacroBlockCount];
        private readonly ushort[] _blockEnemies = new ushort[MacroBlockCount * MaxUnitsPerSide];
        private readonly byte[] _blockEnemyCounts = new byte[MacroBlockCount];
        private readonly byte[] _fieldBlockDirty = new byte[MacroBlockCount];
        private int _lastDirtyBlocksEvaluated;

        private NativeArray<ObscurantsData> _obscurSnapNative;
        private int _obscurSnapCount;

        // Off-thread vector geometry staging buffers
        private readonly List<Vector3> _bgFillVerts = new List<Vector3>(28672);
        private readonly List<Vector2> _bgFillUVs = new List<Vector2>(28672);
        private readonly List<Color32> _bgFillColors = new List<Color32>(28672);
        private readonly List<int> _bgSolidTris = new List<int>(32768);
        private readonly List<int> _bgHatchTris = new List<int>(32768);
        private readonly List<int> _bgTickTris = new List<int>(8192);

        private NativeArray<Vector3> _contourPointsNative;
        private int _bgContourPointCursor;
        private readonly List<ContourPolylineDesc> _bgPolylines = new List<ContourPolylineDesc>(96);

        private readonly List<RawContourSegment> _rawSegments = new List<RawContourSegment>(4096);
        private readonly Dictionary<long, int> _firstSegByKey = new Dictionary<long, int>(4096);
        private readonly List<int> _extraSegIndices = new List<int>(256);
        private readonly HashSet<long> _incomingKeys = new HashSet<long>();
        private bool[] _segVisited = new bool[4096];
        private readonly List<Vector3> _chainPtsA = new List<Vector3>(1024);
        private readonly List<Vector3> _chainPtsB = new List<Vector3>(1024);

        private Bounds _playBounds;
        private bool _gridInitialized;

        // Background job parameters
        private eTacticalOverlayMode _bgJobMode;
        private eOverlayVisualStyle _bgJobStyle;
        private float _bgJobHatchSpacing;
        private bool _bgJobShowFrontier;
        private bool _bgJobShowStealth;
        private bool _bgJobShowKill;
        private bool _bgJobShowSightline;
        private bool _bgJobEmitBlindWash;
        private bool _bgJobEmitZoneFill;
        private bool _bgJobEmitInwardTicks;
        private bool _bgJobUseSpotlight;
        private float _bgJobSpotlightRadius;
        private Vector2 _bgJobFocusXZ;
        private float _bgJobTickWidthScale;
        private LOSMapData _bgJobMapData;
        private bool _bgIsFullRebuild = true;
        private bool _bgSkipLosEval;
        private float _lastScanFinishRealtime;

        private readonly Dictionary<int, PrevUnitBounds> _prevUnitBounds = new Dictionary<int, PrevUnitBounds>(256);
        private readonly List<int> _deadUnitKeysScratch = new List<int>(64);
        private int _scanStampCounter;
        private bool _forceFullRebuildNext = true;
        private bool _forceGeometryReextractNext = true;
        private readonly DirtyWorldBox[] _captureDirtyBoxes = new DirtyWorldBox[MaxDirtyBoxes];
        private int _captureDirtyBoxCount;
        private readonly DirtyWorldBox[] _bgDirtyBoxes = new DirtyWorldBox[MaxDirtyBoxes];
        private int _bgDirtyBoxCount;

        private int _lastSmokeCount = -1;
        private float _lastSmokeRefreshTime;
        private bool _lastIsNight;
        private float _lastFogFactor01 = -1f;
        private int _lastFlareCount = -1;
        private int _lastEnvEpoch = -1;
        private bool _lastSelectedOnly;

        private bool _captureIsNight;
        private float _captureFogFactor01;
        private int _captureEnvEpoch;
        private readonly ActiveFlareSnapshot[] _captureFlares = new ActiveFlareSnapshot[NightIllumDirector.MaxTrackedFlares];
        private int _captureFlareCount;

        private bool _bgIsNight;
        private float _bgFogFactor01;
        private readonly ActiveFlareSnapshot[] _bgFlares = new ActiveFlareSnapshot[NightIllumDirector.MaxTrackedFlares];
        private int _bgFlareCount;
        private readonly ActiveFlareSnapshot[] _lastCommittedFlares = new ActiveFlareSnapshot[NightIllumDirector.MaxTrackedFlares];

        private eOverlayVisualStyle _lastGeomStyle;
        private float _lastGeomHatchSpacing;
        private bool _lastShowFrontier, _lastShowStealth, _lastShowKill, _lastShowSightline;
        private bool _lastEmitBlindWash, _lastEmitZoneFill, _lastEmitInwardTicks;
        private bool _lastUseSpotlight;
        private float _lastSpotlightRadius;
        private bool _lastAppliedDashedMode;
        private float _lastAppliedCamWidthScale = -1f;

        private readonly FriendlyObserver[] _captureFriendlies = new FriendlyObserver[MaxUnitsPerSide];
        private int _captureFriendlyCount;
        private readonly EnemyThreat[] _captureEnemies = new EnemyThreat[MaxUnitsPerSide];
        private int _captureEnemyCount;

        private readonly FriendlyObserver[] _bgFriendlies = new FriendlyObserver[MaxUnitsPerSide];
        private int _bgFriendlyCount;
        private readonly EnemyThreat[] _bgEnemies = new EnemyThreat[MaxUnitsPerSide];
        private int _bgEnemyCount;

        private float _modeSwitchUnscaledTime;
        private float _perfLogTimer;
        private int _perfFrameCount;
        private float _perfAccumDt;
        private double _lastBgComputeMs;
        private double _lastEvalMs;
        private double _lastGeomMs;
        private double _lastMainUploadMs;

        // IMGUI styles & textures
        private GUIStyle _titleStyle;
        private GUIStyle _subStyle;
        private GUIStyle _optHeaderStyle;
        private GUIStyle _optSectionStyle;
        private GUIStyle _optLabelStyle;
        private GUIStyle _optDescStyle;
        private GUIStyle _optValStyle;
        private GUIStyle _optBtnStyle;
        private GUIStyle _optBtnActiveStyle;
        private GUIStyle _bannerBtnStyle;
        private Texture2D _bannerBgTex;
        private Texture2D _panelBgTex;
        private Texture2D _bannerGoldTex;
        private Texture2D _btnNormalTex;
        private Texture2D _btnHoverTex;
        private Texture2D _btnActiveTex;

        private KeyCode _cachedBannerKey = KeyCode.None;
        private string _cachedTitleBlind;
        private string _cachedTitleKill;
        private string _cachedTitleCombined;
        private int _optionsTabIndex; // 0 = Visuals, 1 = Features, 2 = Keybinds
        private int _listeningKeybindIndex = -1;

        internal static bool IsCapturingKeybind => _instance != null && _instance._showOptionsPanel && _instance._listeningKeybindIndex >= 0;

        private readonly System.Diagnostics.Stopwatch _swBgTotal = new System.Diagnostics.Stopwatch();
        private readonly System.Diagnostics.Stopwatch _swBgEval = new System.Diagnostics.Stopwatch();
        private readonly System.Diagnostics.Stopwatch _swBgGeom = new System.Diagnostics.Stopwatch();
        private readonly System.Diagnostics.Stopwatch _swMainUpload = new System.Diagnostics.Stopwatch();
        private float[] _exactHeightsScratch;

        internal bool IsTopBannerCollapsed => !(_showOptionsPanel || (Time.unscaledTime - _modeSwitchUnscaledTime < 4.5f) || _isBannerHovered);

        private const string LegendBlind = "<color=#CFD6E0>Clear = Unshaded</color>   •   <color=#E0B454>Amber Dash = Stealth Cover</color>   •   <color=#6EAEE8>Blue Solid = Sight Frontier</color>";
        private const string LegendKill = "<color=#CFD6E0>Safe Defilade = Unshaded</color>   •   <color=#DE4A46>Red Solid = Kill-Zone</color>   •   <color=#E08638>Orange Dash = Enemy Sightline</color>";
        private const string LegendCombined = "<color=#CFD6E0>Safe = Unshaded</color>   •   <color=#DE4A46>Red = Kill-Zone</color>   •   <color=#E0B454>Amber = Stealth Cover</color>   •   <color=#6EAEE8>Blue = Sight Frontier</color>";

        private bool _wasInBattleScene;

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            _runFullPipelineDelegate = RunFullPipelineOffThread;
            _evalMacroBlockDelegate = EvaluateMacroBlockOffThread;

            _fillMeshFilter = gameObject.AddComponent<MeshFilter>();
            _fillMeshRenderer = gameObject.AddComponent<MeshRenderer>();
            _fillMeshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _fillMeshRenderer.receiveShadows = false;
            _fillMeshRenderer.lightProbeUsage = LightProbeUsage.Off;
            _fillMeshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _fillMeshRenderer.enabled = false;

            var lineGo = new GameObject("Mod_TacticalContourLines");
            lineGo.transform.SetParent(transform, false);
            if (gameObject.layer >= 0) lineGo.layer = gameObject.layer;
            _lineContainer = lineGo.transform;

            _obscurSnapNative = new NativeArray<ObscurantsData>(256, Allocator.Persistent);
            _contourPointsNative = new NativeArray<Vector3>(MaxContourPoints, Allocator.Persistent);

            InitializeMaterialsAndProceduralTextures();
            ApplyQualityPresetIfNeeded(force: true);
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
            TacticalOrderWorldHUD.EnsureInstance();
        }

        private void OnBattleSceneUnloading()
        {
            // Synchronously drain background worker threads BEFORE LOSMap disposes its NativeArray<byte>!
            WaitForBackgroundWorker();
            _gridInitialized = false;
            _hasValidEvaluatedField = false;
            _isPeekingHold = false;
            _holdKeyPending = false;
            _showOptionsPanel = false;
            UpdateOptionsRaycastShield(false, default);
            SetRenderersVisible(false);
        }

        private void InitializeMaterialsAndProceduralTextures()
        {
            Shader spriteShader = Shader.Find("Sprites/Default")
                                  ?? Shader.Find("UI/Default")
                                  ?? Shader.Find("Unlit/Transparent");

            _whiteTex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false)
            {
                name = "Mod_OverlayWhiteTex",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _whiteTex.SetPixels32(new[]
            {
                new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255),
                new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255)
            });
            _whiteTex.Apply();

            _hatchTileTex = new Texture2D(HatchTexSize, HatchTexSize, TextureFormat.RGBA32, mipChain: true)
            {
                name = "Mod_WorldTiledHatchTex_256",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 8
            };
            RebuildHatchTileTexture(Plugin.OverlayStyle != null ? Plugin.OverlayStyle.Value : eOverlayVisualStyle.NatoTactical);

            _lineSolidAATex = BuildAntialiasedRibbonTexture(dashed: false);
            _lineDashedAATex = BuildAntialiasedRibbonTexture(dashed: true);

            _solidFillMaterial = new Material(spriteShader)
            {
                name = "Mod_SolidFillMat",
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _whiteTex,
                renderQueue = 3048
            };

            _hatchFillMaterial = new Material(spriteShader)
            {
                name = "Mod_TiledHatchFillMat",
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _hatchTileTex,
                renderQueue = 3050
            };

            _tickFillMaterial = new Material(spriteShader)
            {
                name = "Mod_NatoInwardTicksMat",
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _whiteTex,
                renderQueue = 3054
            };

            _lineSolidMaterial = new Material(spriteShader)
            {
                name = "Mod_VectorContourSolidMat",
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _lineSolidAATex,
                renderQueue = 3055
            };

            _lineDashedMaterial = new Material(spriteShader)
            {
                name = "Mod_VectorContourDashedMat",
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _lineDashedAATex,
                renderQueue = 3055
            };

            _fillMeshRenderer.sharedMaterials = new[] { _solidFillMaterial, _hatchFillMaterial, _tickFillMaterial };

            _fillMesh = new Mesh
            {
                name = "Mod_ClippedVectorFillMesh",
                indexFormat = IndexFormat.UInt32
            };
            _fillMesh.MarkDynamic();
            _fillMesh.subMeshCount = 3;
            _fillMeshFilter.sharedMesh = _fillMesh;

            ApplyLiveMaterialAndLineProperties(forceWidthUpdate: true);
        }

        /// <summary>
        /// Builds either a solid (8x64) or 8:1 aspect dashed (512x64) smooth antialiased ribbon profile.
        /// Unity's LineRenderer with LineTextureMode.Tile tiles by (texWidth / texHeight) * lineWidth,
        /// so 512x64 (8:1) produces proportional 8x-width tactical dashes at every camera zoom level!
        /// </summary>
        private static Texture2D BuildAntialiasedRibbonTexture(bool dashed)
        {
            int w = dashed ? 512 : 8;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true)
            {
                name = dashed ? "Mod_LineDashedAAProfile" : "Mod_LineSolidAAProfile",
                filterMode = FilterMode.Trilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                anisoLevel = 4
            };

            var pixels = new Color32[w * h];
            var dashProfile = new float[w];
            for (int x = 0; x < w; x++)
            {
                if (!dashed)
                {
                    dashProfile[x] = 1f;
                }
                else
                {
                    // 64% dash / 36% gap across 512 texels with soft 18-texel antialiased end transitions
                    float distFromDashCenter = Mathf.Abs(x - 164f); // Dash occupies ~[0..328], gap ~[328..512]
                    if (x > 420)
                        distFromDashCenter = (512f - x) + 164f;
                    dashProfile[x] = Mathf.Clamp01((168f - distFromDashCenter) / 18f);
                }
            }

            for (int y = 0; y < h; y++)
            {
                float ay;
                if (y <= 1 || y >= h - 2)
                {
                    ay = 0f;
                }
                else
                {
                    float t = (y - 1f) / (h - 3f);
                    float distFromCenter = Mathf.Abs(t - 0.5f) * 2f;
                    ay = Mathf.SmoothStep(1f, 0.22f, distFromCenter);
                }

                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    byte ab = (byte)Mathf.Clamp(Mathf.RoundToInt(ay * dashProfile[x] * 255f), 0, 255);
                    pixels[row + x] = new Color32(255, 255, 255, ab);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: true, makeNoLongerReadable: false);
            return tex;
        }

        private void RebuildHatchTileTexture(eOverlayVisualStyle style)
        {
            if (_hatchTileTex == null || _builtHatchTexStyle == style)
                return;

            _builtHatchTexStyle = style;
            var pixels = new Color32[HatchTexSize * HatchTexSize];

            var phaseAlpha = new byte[HatchTexSize];
            for (int p = 0; p < HatchTexSize; p++)
            {
                float alpha;
                if (style == eOverlayVisualStyle.WarnoSmooth)
                {
                    alpha = 0.85f;
                }
                else if (style == eOverlayVisualStyle.MinimalistContours)
                {
                    alpha = 0.18f;
                }
                else
                {
                    float distTexels = Mathf.Abs(p - 128);
                    const float halfStripeTexels = 5.5f;
                    const float aaFeatherTexels = 2.0f;
                    float stripe = Mathf.Clamp01((halfStripeTexels + aaFeatherTexels - distTexels) / aaFeatherTexels);
                    alpha = 0.15f + 0.85f * stripe;
                }
                phaseAlpha[p] = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255f), 0, 255);
            }

            for (int y = 0; y < HatchTexSize; y++)
            {
                int row = y * HatchTexSize;
                for (int x = 0; x < HatchTexSize; x++)
                {
                    byte a = phaseAlpha[(x + y) & (HatchTexSize - 1)];
                    pixels[row + x] = new Color32(255, 255, 255, a);
                }
            }

            _hatchTileTex.SetPixels32(pixels);
            _hatchTileTex.Apply(updateMipmaps: true, makeNoLongerReadable: false);
        }

        public static eOverlayQualityPreset DetectAutoHardwareTier()
        {
            int vramMB = SystemInfo.graphicsMemorySize;
            int logicalCores = SystemInfo.processorCount;

            if ((vramMB > 0 && vramMB < 3800) || logicalCores <= 4)
                return eOverlayQualityPreset.Low;

            if ((vramMB > 0 && vramMB < 6500) || logicalCores <= 8)
                return eOverlayQualityPreset.Medium;

            if ((vramMB > 0 && vramMB < 10500) || logicalCores <= 12)
                return eOverlayQualityPreset.High;

            return eOverlayQualityPreset.Ultra;
        }

        public void ApplyQualityPresetIfNeeded(bool force = false)
        {
            eOverlayQualityPreset req = Plugin.OverlayQuality != null ? Plugin.OverlayQuality.Value : eOverlayQualityPreset.Auto;
            if (!force && req == _configuredPreset)
                return;

            WaitForBackgroundWorker();

            _configuredPreset = req;
            _resolvedPreset = (req == eOverlayQualityPreset.Auto) ? DetectAutoHardwareTier() : req;

            int cores = Mathf.Max(1, SystemInfo.processorCount);
            int targetThreads;
            switch (_resolvedPreset)
            {
                case eOverlayQualityPreset.Low:
                    _fieldRes = 128;
                    _heightGridQuads = 128;
                    _presetDefaultInterval = 0.65f;
                    targetThreads = Mathf.Clamp(cores / 4, 1, 2);
                    break;

                case eOverlayQualityPreset.Medium:
                    _fieldRes = 160;
                    _heightGridQuads = 160;
                    _presetDefaultInterval = 0.50f;
                    targetThreads = Mathf.Clamp(cores / 3, 2, 4);
                    break;

                case eOverlayQualityPreset.High:
                    _fieldRes = 176;
                    _heightGridQuads = 192;
                    _presetDefaultInterval = 0.42f;
                    targetThreads = Mathf.Clamp(cores / 3, 2, 6);
                    break;

                default: // Ultra
                    _fieldRes = 208;
                    _heightGridQuads = 192;
                    _presetDefaultInterval = 0.35f;
                    targetThreads = Mathf.Clamp(cores / 3, 3, 8);
                    break;
            }

            _heightGridSide = _heightGridQuads + 1;

            if (_workerPool == null || _workerPool.TotalWorkerCount != targetThreads)
            {
                _workerPool?.Dispose();
                _workerPool = new LowPriorityWorkerPool(targetThreads);
            }

            _gridInitialized = false;
            _hasValidEvaluatedField = false;
            _forceFullRebuildNext = true;
            _forceGeometryReextractNext = true;
            _prevUnitBounds.Clear();

            Plugin.Log.LogInfo($"TacticalVisionOverlay v2.2 Vector Engine: preset={_configuredPreset} (resolved={_resolvedPreset}), field={_fieldRes}x{_fieldRes}, terrainGrid={_heightGridQuads}x{_heightGridQuads}, VRAM=0.42MB, bgThreads={targetThreads} (BelowNormal)");
        }

        public void ToggleOptionsPanel()
        {
            _showOptionsPanel = !_showOptionsPanel;
            if (!_showOptionsPanel)
            {
                UpdateOptionsRaycastShield(false, default);
                Plugin.SaveConfig();
            }
        }

        private void OnDisable()
        {
            WaitForBackgroundWorker();
            UpdateOptionsRaycastShield(false, default);
        }

        private void OnDestroy()
        {
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            WaitForBackgroundWorker();
            _workerPool?.Dispose();
            _workerPool = null;

            if (_obscurSnapNative.IsCreated)
                _obscurSnapNative.Dispose();
            if (_contourPointsNative.IsCreated)
                _contourPointsNative.Dispose();

            if (_instance == this)
                _instance = null;

            if (_shieldCanvasGo != null) Destroy(_shieldCanvasGo);
            if (_fillMesh != null) Destroy(_fillMesh);
            if (_solidFillMaterial != null) Destroy(_solidFillMaterial);
            if (_hatchFillMaterial != null) Destroy(_hatchFillMaterial);
            if (_tickFillMaterial != null) Destroy(_tickFillMaterial);
            if (_lineSolidMaterial != null) Destroy(_lineSolidMaterial);
            if (_lineDashedMaterial != null) Destroy(_lineDashedMaterial);
            if (_whiteTex != null) Destroy(_whiteTex);
            if (_hatchTileTex != null) Destroy(_hatchTileTex);
            if (_lineSolidAATex != null) Destroy(_lineSolidAATex);
            if (_lineDashedAATex != null) Destroy(_lineDashedAATex);
            if (_bannerBgTex != null) Destroy(_bannerBgTex);
            if (_panelBgTex != null) Destroy(_panelBgTex);
            if (_bannerGoldTex != null) Destroy(_bannerGoldTex);
            if (_btnNormalTex != null) Destroy(_btnNormalTex);
            if (_btnHoverTex != null) Destroy(_btnHoverTex);
            if (_btnActiveTex != null) Destroy(_btnActiveTex);
        }

        private void WaitForBackgroundWorker()
        {
            if (_workerPool != null)
            {
                _workerPool.WaitForCompletion();
                _workerPool.AcknowledgeCommit();
            }
        }

        public void CycleMode()
        {
            _isPeekingHold = false;
            int next = ((int)CurrentMode + 1) % 4;
            SetMode((eTacticalOverlayMode)next);
        }

        public void SetMode(eTacticalOverlayMode mode)
        {
            if (mode == eTacticalOverlayMode.Off)
            {
                // Do NOT block main thread waiting for an in-flight background worker when turning Off / releasing Peek!
                CurrentMode = eTacticalOverlayMode.Off;
                _modeSwitchUnscaledTime = Time.unscaledTime;
                SetRenderersVisible(false);
                Plugin.DebugLog("Tactical Vision Overlay: OFF");
                return;
            }

            WaitForBackgroundWorker();
            ApplyQualityPresetIfNeeded();

            CurrentMode = mode;
            if (!_isPeekingHold)
            {
                _lastNonOffMode = mode;
            }
            _modeSwitchUnscaledTime = Time.unscaledTime;

            if (!_gridInitialized)
            {
                TryBuildFixedWorldGrid();
            }

            _forceFullRebuildNext = true;
            _forceGeometryReextractNext = true;
            _hasValidEvaluatedField = false;
            _prevUnitBounds.Clear();

            if (_gridInitialized && LOSMap.active != null && LOSMap.active.mapData.map.IsCreated && VisibilityManager.active != null)
            {
                CaptureUnitSnapshots();
                RecordSnapshotIntoPrevBounds(computeDirtyBoxes: false);
                CommitGlobalStateCache(
                    VisibilityManager.active != null ? VisibilityManager.active.obscurCount : 0,
                    _captureIsNight,
                    _captureFogFactor01,
                    _captureFlareCount,
                    _captureEnvEpoch,
                    Plugin.OverlaySelectedPlatoonsOnly != null && Plugin.OverlaySelectedPlatoonsOnly.Value,
                    _captureHeloThreatMode);
                StartAsyncBackgroundRebuild(fullRebuild: true, skipLosEval: false);
                SetRenderersVisible(true);
            }
        }

        private void SetRenderersVisible(bool visible)
        {
            if (_fillMeshRenderer != null)
                _fillMeshRenderer.enabled = visible;
            if (_lineContainer != null && _lineContainer.gameObject.activeSelf != visible)
                _lineContainer.gameObject.SetActive(visible);
        }

        private void Update()
        {
            if (!GameQueries.isInScene || InputStateController.active == null)
            {
                if (_wasInBattleScene)
                {
                    _wasInBattleScene = false;
                    WaitForBackgroundWorker();
                    SetRenderersVisible(false);
                    UpdateOptionsRaycastShield(false, default);
                    _holdKeyPending = false;
                    _isPeekingHold = false;
                }
                return;
            }
            _wasInBattleScene = true;

            if (_configSaveDebounceTime > 0f && Time.unscaledTime >= _configSaveDebounceTime)
            {
                _configSaveDebounceTime = -1f;
                Plugin.SaveConfig();
            }

            // Smooth Order-Assist Combat Auto-Dim envelope
            bool autoDimEnabled = Plugin.OverlayAutoDimInCombat != null && Plugin.OverlayAutoDimInCombat.Value;
            if (!autoDimEnabled)
            {
                _currentAutoDimFactor = 1f;
            }
            else
            {
                bool activeAction = _isPeekingHold || _showOptionsPanel || _isBannerHovered || TacticalOrderWorldHUD.IsPlayerPlottingAnyOrder();
                if (activeAction)
                    _autoDimHoldBrightUntil = Time.unscaledTime + 0.75f;

                float targetDim = (Time.unscaledTime <= _autoDimHoldBrightUntil) ? 1.0f : 0.25f;
                float rate = (targetDim > _currentAutoDimFactor) ? 6.5f : 1.8f;
                _currentAutoDimFactor = Mathf.MoveTowards(_currentAutoDimFactor, targetDim, rate * Time.unscaledDeltaTime);
            }

            if (Plugin.DebugLogging != null && Plugin.DebugLogging.Value)
            {
                _perfFrameCount++;
                _perfAccumDt += Time.unscaledDeltaTime;
                _perfLogTimer += Time.unscaledDeltaTime;
                if (_perfLogTimer >= 4.0f)
                {
                    float avgFps = _perfFrameCount / Mathf.Max(0.001f, _perfAccumDt);
                    Plugin.Log.LogInfo($"[Perf] Preset={_resolvedPreset} | Mode={CurrentMode} | HeloAA={_lastHeloThreatMode} | FPS={avgFps:F1} | BgCpu={_lastBgComputeMs:F1}ms (Eval={_lastEvalMs:F1}ms, Geom={_lastGeomMs:F1}ms, DirtyBlk={_lastDirtyBlocksEvaluated}/256) | Upload={_lastMainUploadMs:F2}ms | Lines={_activeLineCount}");
                    _perfLogTimer = 0f;
                    _perfFrameCount = 0;
                    _perfAccumDt = 0f;
                }
            }

            HandleHotkeysAndHoldToPeek();
        }

        private void HandleHotkeysAndHoldToPeek()
        {
            if (!TacticalEventBus.IsOverlayHotkeyInputAllowed())
            {
                _listeningKeybindIndex = -1;
                _holdKeyPending = false;
                if (_isPeekingHold)
                {
                    _isPeekingHold = false;
                    SetMode(eTacticalOverlayMode.Off);
                }
                return;
            }

            // If user is currently rebinding a key in the [Keybinds] tab, capture it here without firing gameplay hotkeys!
            if (_showOptionsPanel && _listeningKeybindIndex >= 0)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    _listeningKeybindIndex = -1;
                    return;
                }
                if (Input.GetKeyDown(KeyCode.Backspace) || Input.GetKeyDown(KeyCode.Delete))
                {
                    ApplyCapturedKeybind(_listeningKeybindIndex, KeyCode.None);
                    _listeningKeybindIndex = -1;
                    return;
                }
                if (Input.anyKeyDown)
                {
                    KeyCode captured = PollPressedRebindKey();
                    if (captured != KeyCode.None)
                    {
                        ApplyCapturedKeybind(_listeningKeybindIndex, captured);
                        _listeningKeybindIndex = -1;
                    }
                }
                return;
            }

            if (_showOptionsPanel && _listeningKeybindIndex < 0 && Input.GetKeyDown(KeyCode.Escape))
            {
                _showOptionsPanel = false;
                _escapeConsumedFrame = Time.frameCount;
                return;
            }

            if (TacticalEventBus.IsAnyModifierHeld())
            {
                _holdKeyPending = false;
                return;
            }

            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            KeyCode cycleKey = Plugin.VisionOverlayHotkey != null ? Plugin.VisionOverlayHotkey.Value : KeyCode.U;
            KeyCode optKey = Plugin.VisionOverlayOptionsHotkey != null ? Plugin.VisionOverlayOptionsHotkey.Value : KeyCode.F8;

            if (optKey != KeyCode.None && !shiftHeld && Input.GetKeyDown(optKey))
            {
                ToggleOptionsPanel();
                return;
            }

            if (cycleKey == KeyCode.None)
                return;

            bool holdToPeekAllowed = Plugin.OverlayHoldToPeek == null || Plugin.OverlayHoldToPeek.Value;

            if (Input.GetKeyDown(cycleKey))
            {
                if (shiftHeld)
                {
                    _holdKeyPending = false;
                    ToggleOptionsPanel();
                    return;
                }

                if (CurrentMode == eTacticalOverlayMode.Off && holdToPeekAllowed)
                {
                    _holdKeyPending = true;
                    _holdKeyDownTime = Time.unscaledTime;
                }
                else
                {
                    _holdKeyPending = false;
                    CycleMode();
                }
            }

            if (_holdKeyPending)
            {
                if (Input.GetKey(cycleKey))
                {
                    if (Time.unscaledTime - _holdKeyDownTime >= 0.24f)
                    {
                        _holdKeyPending = false;
                        _isPeekingHold = true;
                        eTacticalOverlayMode peekTarget = (_lastNonOffMode != eTacticalOverlayMode.Off)
                            ? _lastNonOffMode
                            : eTacticalOverlayMode.Combined;
                        SetMode(peekTarget);
                    }
                }
                else
                {
                    // Quick tap (<0.24s) while Off -> cycle to next mode normally!
                    _holdKeyPending = false;
                    CycleMode();
                }
            }
            else if (_isPeekingHold && !Input.GetKey(cycleKey))
            {
                _isPeekingHold = false;
                SetMode(eTacticalOverlayMode.Off);
            }
        }

        private Vector2 ComputeCameraGroundFocusXZ()
        {
            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if (cam == null) cam = Camera.main;
            if (cam == null)
                return new Vector2(_playBounds.center.x, _playBounds.center.z);

            Vector3 cPos = cam.transform.position;
            Vector3 cFwd = cam.transform.forward;
            float baseGround = _gridInitialized ? SampleLiftedTerrainHeightOffThread(cPos.x, cPos.z) : 0f;
            float downY = Mathf.Max(0.14f, -cFwd.y);
            float rayT = Mathf.Clamp((cPos.y - baseGround) / downY, 30f, 1650f);
            Vector3 hit1 = cPos + cFwd * rayT;
            if (_gridInitialized)
            {
                float hitGround = SampleLiftedTerrainHeightOffThread(hit1.x, hit1.z);
                float rayT2 = Mathf.Clamp((cPos.y - hitGround) / downY, 30f, 1650f);
                hit1 = cPos + cFwd * rayT2;
            }
            return new Vector2(hit1.x, hit1.z);
        }

        private void LateUpdate()
        {
            if (CurrentMode == eTacticalOverlayMode.Off || !GameQueries.isInScene || !TacticalEventBus.IsWorldGuiVisible())
            {
                // Discard any completed background job cleanly without uploading while Off/Hidden
                if (_workerPool != null && !_workerPool.IsJobRunning && _workerPool.IsJobReadyToCommit)
                {
                    _workerPool.AcknowledgeCommit();
                }
                SetRenderersVisible(false);
                return;
            }

            if (LOSMap.active == null || !LOSMap.active.mapData.map.IsCreated || VisibilityManager.active == null)
                return;

            if (Plugin.OverlayQuality != null && Plugin.OverlayQuality.Value != _configuredPreset)
            {
                ApplyQualityPresetIfNeeded();
            }

            if (!_gridInitialized && !TryBuildFixedWorldGrid())
                return;

            SetRenderersVisible(true);

            ApplyLiveMaterialAndLineProperties(forceWidthUpdate: false);

            eOverlayVisualStyle curStyle = Plugin.OverlayStyle != null ? Plugin.OverlayStyle.Value : eOverlayVisualStyle.NatoTactical;
            if (curStyle != _builtHatchTexStyle)
            {
                RebuildHatchTileTexture(curStyle);
            }

            if (_workerPool != null)
            {
                if (_workerPool.IsJobRunning)
                    return;

                if (_workerPool.IsJobReadyToCommit)
                {
                    _workerPool.AcknowledgeCommit();
                    if (_workerPool.LastError != null)
                    {
                        Plugin.Log.LogError($"[TacticalVisionOverlay] Async worker error: {_workerPool.LastError}");
                    }
                    else
                    {
                        _hasValidEvaluatedField = true;
                        _swMainUpload.Restart();
                        CommitGeometryToUnityMainThread();
                        _swMainUpload.Stop();
                        _lastMainUploadMs = _swMainUpload.Elapsed.TotalMilliseconds;
                    }

                    _lastScanFinishRealtime = Time.unscaledTime;
                    return;
                }
            }

            // Check if geometry settings or Camera Spotlight focus moved (>155m pan)
            Vector2 curFocusXZ = ComputeCameraGroundFocusXZ();
            bool spotlightOn = Plugin.OverlayCameraSpotlight == null || Plugin.OverlayCameraSpotlight.Value;
            bool spotlightPanned = spotlightOn && (curFocusXZ - _lastExtractedFocusXZ).sqrMagnitude > (155f * 155f);

            bool geomSettingsDirty = CheckIfGeometrySettingsChanged() || spotlightPanned;
            if (geomSettingsDirty || _forceGeometryReextractNext)
            {
                _forceGeometryReextractNext = false;
                if (_hasValidEvaluatedField && !CheckAndCaptureIfDirty(out _))
                {
                    StartAsyncBackgroundRebuild(fullRebuild: false, skipLosEval: true);
                    return;
                }
                else
                {
                    CaptureUnitSnapshots();
                    RecordSnapshotIntoPrevBounds(computeDirtyBoxes: false);
                    CommitGlobalStateCache(
                        VisibilityManager.active != null ? VisibilityManager.active.obscurCount : 0,
                        _captureIsNight,
                        _captureFogFactor01,
                        _captureFlareCount,
                        _captureEnvEpoch,
                        Plugin.OverlaySelectedPlatoonsOnly != null && Plugin.OverlaySelectedPlatoonsOnly.Value,
                        _captureHeloThreatMode);
                    StartAsyncBackgroundRebuild(fullRebuild: true, skipLosEval: false);
                    return;
                }
            }

            // Also immediately notice Helicopter selection changes or Flare/Night transitions (within 0.08s!)
            bool curHeloContext = DetectHelicopterSelectionContext();
            bool heloContextSwitched = curHeloContext != _lastHeloThreatMode;
            bool flareOrNightSwitched = NightIllumDirector.EnvironmentEpoch != _lastEnvEpoch;

            float overrideVal = Plugin.OverlayUpdateInterval != null ? Plugin.OverlayUpdateInterval.Value : 0f;
            float minInterval = (heloContextSwitched || flareOrNightSwitched)
                ? 0.08f
                : ((overrideVal >= 0.10f) ? Mathf.Clamp(overrideVal, 0.15f, 2.0f) : _presetDefaultInterval);

            if (Time.unscaledTime - _lastScanFinishRealtime < minInterval)
                return;

            if (!CheckAndCaptureIfDirty(out bool needFullRebuild))
            {
                _lastScanFinishRealtime = Time.unscaledTime;
                return;
            }

            StartAsyncBackgroundRebuild(needFullRebuild, skipLosEval: false);
        }

        private bool CheckIfGeometrySettingsChanged()
        {
            eOverlayVisualStyle style = Plugin.OverlayStyle != null ? Plugin.OverlayStyle.Value : eOverlayVisualStyle.NatoTactical;
            float spacing = Plugin.OverlayHatchSpacing != null ? Mathf.Clamp(Plugin.OverlayHatchSpacing.Value, 14f, 48f) : 26f;
            bool sFront = Plugin.OverlayShowSightFrontier == null || Plugin.OverlayShowSightFrontier.Value;
            bool sStealth = Plugin.OverlayShowStealthCover == null || Plugin.OverlayShowStealthCover.Value;
            bool sKill = Plugin.OverlayShowEnemyKillZones == null || Plugin.OverlayShowEnemyKillZones.Value;
            bool sSight = Plugin.OverlayShowEnemySightlines == null || Plugin.OverlayShowEnemySightlines.Value;
            bool emitBlind = Plugin.OverlayBlindShadeOpacity == null || Plugin.OverlayBlindShadeOpacity.Value > 0.01f;
            bool emitFill = Plugin.OverlayFillOpacity == null || Plugin.OverlayFillOpacity.Value > 0.01f;
            bool emitTicks = Plugin.OverlayInwardTicks == null || Plugin.OverlayInwardTicks.Value;
            bool useSpot = Plugin.OverlayCameraSpotlight == null || Plugin.OverlayCameraSpotlight.Value;
            float spotRad = Plugin.OverlaySpotlightRadius != null ? Mathf.Clamp(Plugin.OverlaySpotlightRadius.Value, 900f, 3600f) : 1850f;

            return style != _lastGeomStyle
                || Mathf.Abs(spacing - _lastGeomHatchSpacing) > 0.25f
                || sFront != _lastShowFrontier
                || sStealth != _lastShowStealth
                || sKill != _lastShowKill
                || sSight != _lastShowSightline
                || emitBlind != _lastEmitBlindWash
                || emitFill != _lastEmitZoneFill
                || emitTicks != _lastEmitInwardTicks
                || useSpot != _lastUseSpotlight
                || Mathf.Abs(spotRad - _lastSpotlightRadius) > 15f;
        }

        private float ComputeCurrentCameraZoomWidthScale()
        {
            bool adaptive = Plugin.OverlayZoomAdaptiveLines == null || Plugin.OverlayZoomAdaptiveLines.Value;
            if (!adaptive)
                return 1.0f;

            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if (cam == null) cam = Camera.main;
            if (cam == null)
                return 1.0f;

            Vector3 cPos = cam.transform.position;
            float groundY = _gridInitialized ? SampleLiftedTerrainHeightOffThread(cPos.x, cPos.z) : 0f;
            float alt = Mathf.Max(25f, cPos.y - groundY);

            float t = Mathf.Clamp01((alt - 65f) / 1085f);
            return Mathf.Lerp(0.42f, 2.15f, t);
        }

        private void ApplyLiveMaterialAndLineProperties(bool forceWidthUpdate)
        {
            float rawMasterOp = Plugin.OverlayOpacity != null ? Mathf.Clamp(Plugin.OverlayOpacity.Value, 0.2f, 2.0f) : 1.0f;
            float masterOp = rawMasterOp * _currentAutoDimFactor;
            float brightness = Plugin.OverlayColorBrightness != null ? Mathf.Clamp(Plugin.OverlayColorBrightness.Value, 0.35f, 1.0f) : 0.72f;
            float fillOp = Plugin.OverlayFillOpacity != null ? Mathf.Clamp(Plugin.OverlayFillOpacity.Value, 0f, 1.2f) : 0.45f;
            float blindOp = Plugin.OverlayBlindShadeOpacity != null ? Mathf.Clamp(Plugin.OverlayBlindShadeOpacity.Value, 0f, 1.2f) : 0.40f;
            float lineOp = Plugin.OverlayLineOpacity != null ? Mathf.Clamp(Plugin.OverlayLineOpacity.Value, 0.10f, 1.0f) : 0.56f;
            float userThick = Plugin.OverlayLineThickness != null ? Mathf.Clamp(Plugin.OverlayLineThickness.Value, 0.25f, 2.50f) : 0.85f;
            bool dashedSoft = Plugin.OverlayDashedSoftContours == null || Plugin.OverlayDashedSoftContours.Value;
            eOverlayVisualStyle style = Plugin.OverlayStyle != null ? Plugin.OverlayStyle.Value : eOverlayVisualStyle.NatoTactical;

            float effectiveLineAlpha = (style == eOverlayVisualStyle.WarnoSmooth) ? 0f : Mathf.Clamp01(lineOp * masterOp);

            if (_solidFillMaterial != null)
                _solidFillMaterial.color = new Color(brightness, brightness, brightness, Mathf.Clamp01(blindOp * masterOp));

            if (_hatchFillMaterial != null)
                _hatchFillMaterial.color = new Color(brightness, brightness, brightness, Mathf.Clamp01(fillOp * masterOp));

            if (_tickFillMaterial != null)
                _tickFillMaterial.color = new Color(brightness, brightness, brightness, Mathf.Clamp01(effectiveLineAlpha * 1.05f));

            float zoomScale = ComputeCurrentCameraZoomWidthScale();
            float effectiveWidthBase = 2.25f * userThick * zoomScale;
            bool widthChanged = forceWidthUpdate || Mathf.Abs(effectiveWidthBase - _lastAppliedCamWidthScale) > 0.025f;
            if (widthChanged)
                _lastAppliedCamWidthScale = effectiveWidthBase;

            bool dashModeChanged = forceWidthUpdate || (dashedSoft != _lastAppliedDashedMode);
            if (dashModeChanged)
                _lastAppliedDashedMode = dashedSoft;

            Color colBlue = new Color(0.36f * brightness, 0.69f * brightness, 0.96f * brightness, effectiveLineAlpha * 0.94f);
            Color colAmber = new Color(0.95f * brightness, 0.72f * brightness, 0.26f * brightness, effectiveLineAlpha);
            Color colOrange = new Color(0.94f * brightness, 0.54f * brightness, 0.20f * brightness, effectiveLineAlpha * 0.82f);
            Color colRed = new Color(0.93f * brightness, 0.26f * brightness, 0.24f * brightness, Mathf.Clamp01(effectiveLineAlpha * 1.08f));

            for (int i = 0; i < _activeLineCount && i < _linePool.Count; i++)
            {
                LineRenderer lr = _linePool[i];
                if (lr == null) continue;

                if (effectiveLineAlpha <= 0.005f)
                {
                    if (lr.enabled) lr.enabled = false;
                    continue;
                }

                if (!lr.enabled) lr.enabled = true;

                eContourLayer layer = _activeLineLayers[i];
                Color c;
                float layerMult;
                bool useDashMat;

                switch (layer)
                {
                    case eContourLayer.SightFrontierBlue:
                        c = colBlue;
                        layerMult = 0.94f;
                        useDashMat = false;
                        break;
                    case eContourLayer.StealthCoverAmber:
                        c = colAmber;
                        layerMult = 0.96f;
                        useDashMat = dashedSoft;
                        break;
                    case eContourLayer.EnemySightlineOrange:
                        c = colOrange;
                        layerMult = 0.78f;
                        useDashMat = dashedSoft;
                        break;
                    default: // EnemyKillZoneRed
                        c = colRed;
                        layerMult = 1.12f;
                        useDashMat = false;
                        break;
                }

                lr.startColor = c;
                lr.endColor = c;

                if (widthChanged)
                    lr.widthMultiplier = effectiveWidthBase * layerMult;

                if (dashModeChanged)
                {
                    lr.sharedMaterial = useDashMat ? _lineDashedMaterial : _lineSolidMaterial;
                    lr.textureMode = useDashMat ? LineTextureMode.Tile : LineTextureMode.Stretch;
                }
            }
        }

        private void StartAsyncBackgroundRebuild(bool fullRebuild, bool skipLosEval)
        {
            _bgJobMode = CurrentMode;
            _bgJobStyle = Plugin.OverlayStyle != null ? Plugin.OverlayStyle.Value : eOverlayVisualStyle.NatoTactical;
            _bgJobHatchSpacing = Plugin.OverlayHatchSpacing != null ? Mathf.Clamp(Plugin.OverlayHatchSpacing.Value, 14f, 48f) : 26f;
            _bgJobShowFrontier = Plugin.OverlayShowSightFrontier == null || Plugin.OverlayShowSightFrontier.Value;
            _bgJobShowStealth = Plugin.OverlayShowStealthCover == null || Plugin.OverlayShowStealthCover.Value;
            _bgJobShowKill = Plugin.OverlayShowEnemyKillZones == null || Plugin.OverlayShowEnemyKillZones.Value;
            _bgJobShowSightline = Plugin.OverlayShowEnemySightlines == null || Plugin.OverlayShowEnemySightlines.Value;
            _bgJobEmitBlindWash = Plugin.OverlayBlindShadeOpacity == null || Plugin.OverlayBlindShadeOpacity.Value > 0.01f;
            _bgJobEmitZoneFill = Plugin.OverlayFillOpacity == null || Plugin.OverlayFillOpacity.Value > 0.01f;
            _bgJobEmitInwardTicks = Plugin.OverlayInwardTicks == null || Plugin.OverlayInwardTicks.Value;
            _bgJobUseSpotlight = Plugin.OverlayCameraSpotlight == null || Plugin.OverlayCameraSpotlight.Value;
            _bgJobSpotlightRadius = Plugin.OverlaySpotlightRadius != null ? Mathf.Clamp(Plugin.OverlaySpotlightRadius.Value, 900f, 3600f) : 1850f;
            _bgJobFocusXZ = ComputeCameraGroundFocusXZ();
            _bgJobTickWidthScale = Plugin.OverlayLineThickness != null ? Mathf.Clamp(Plugin.OverlayLineThickness.Value, 0.25f, 2.50f) : 0.85f;

            _lastGeomStyle = _bgJobStyle;
            _lastGeomHatchSpacing = _bgJobHatchSpacing;
            _lastShowFrontier = _bgJobShowFrontier;
            _lastShowStealth = _bgJobShowStealth;
            _lastShowKill = _bgJobShowKill;
            _lastShowSightline = _bgJobShowSightline;
            _lastEmitBlindWash = _bgJobEmitBlindWash;
            _lastEmitZoneFill = _bgJobEmitZoneFill;
            _lastEmitInwardTicks = _bgJobEmitInwardTicks;
            _lastUseSpotlight = _bgJobUseSpotlight;
            _lastSpotlightRadius = _bgJobSpotlightRadius;
            _lastExtractedFocusXZ = _bgJobFocusXZ;

            _bgJobMapData = LOSMap.active.mapData;
            _bgIsFullRebuild = fullRebuild;
            _bgSkipLosEval = skipLosEval;

            if (!skipLosEval)
            {
                _bgHeloThreatMode = _captureHeloThreatMode;
                _bgIsNight = _captureIsNight;
                _bgFogFactor01 = _captureFogFactor01;
                _bgFlareCount = _captureFlareCount;
                if (_bgFlareCount > 0)
                    Array.Copy(_captureFlares, 0, _bgFlares, 0, _bgFlareCount);

                _bgFriendlyCount = _captureFriendlyCount;
                if (_bgFriendlyCount > 0)
                    Array.Copy(_captureFriendlies, 0, _bgFriendlies, 0, _bgFriendlyCount);

                _bgEnemyCount = _captureEnemyCount;
                if (_bgEnemyCount > 0)
                    Array.Copy(_captureEnemies, 0, _bgEnemies, 0, _bgEnemyCount);

                _bgDirtyBoxCount = fullRebuild ? 0 : _captureDirtyBoxCount;
                if (_bgDirtyBoxCount > 0)
                    Array.Copy(_captureDirtyBoxes, 0, _bgDirtyBoxes, 0, _bgDirtyBoxCount);

                var visMan = VisibilityManager.active;
                int rawSmoke = visMan != null ? Mathf.Min(visMan.obscurCount, _obscurSnapNative.Length) : 0;
                if (rawSmoke > 0 && visMan.obscurData.IsCreated)
                {
                    NativeArray<ObscurantsData>.Copy(visMan.obscurData, 0, _obscurSnapNative, 0, rawSmoke);
                }
                _obscurSnapCount = rawSmoke;
            }

            _workerPool.StartJob(_runFullPipelineDelegate);
        }

        private void RunFullPipelineOffThread()
        {
            _swBgTotal.Restart();
            _swBgEval.Restart();
            if (!_bgSkipLosEval)
            {
                BinUnitsIntoMacroBlocksOffThread(_bgJobMode);
                _workerPool.RunParallel(MacroBlockCount, _evalMacroBlockDelegate);
                SmoothAllFieldsOffThread(_bgJobMode, _bgJobStyle);
            }
            else
            {
                SmoothAllFieldsOffThread(_bgJobMode, _bgJobStyle);
            }
            _swBgEval.Stop();
            _lastEvalMs = _swBgEval.Elapsed.TotalMilliseconds;

            _swBgGeom.Restart();
            ExtractAllVectorLayersOffThread();
            _swBgGeom.Stop();
            _lastGeomMs = _swBgGeom.Elapsed.TotalMilliseconds;

            _swBgTotal.Stop();
            _lastBgComputeMs = _swBgTotal.Elapsed.TotalMilliseconds;
        }

        private bool TryBuildFixedWorldGrid()
        {
            if (LOSMap.active == null || !LOSMap.active.mapData.map.IsCreated)
                return false;

            _playBounds = MapInfo.GetPlayBounds();
            float width = _playBounds.size.x;
            float depth = _playBounds.size.z;
            if (width < 50f || depth < 50f)
                return false;

            LOSMapData mapData = LOSMap.active.mapData;

            int quads = _heightGridQuads;
            int vertsSide = _heightGridSide;
            int vertCount = vertsSide * vertsSide;
            if (_exactHeightsScratch == null || _exactHeightsScratch.Length != vertCount)
                _exactHeightsScratch = new float[vertCount];
            if (_liftedTerrainHeights == null || _liftedTerrainHeights.Length != vertCount)
                _liftedTerrainHeights = new float[vertCount];
            float[] exactHeights = _exactHeightsScratch;

            float minX = _playBounds.min.x;
            float maxX = _playBounds.max.x;
            float minZ = _playBounds.min.z;
            float maxZ = _playBounds.max.z;
            float invQuads = 1f / quads;

            for (int z = 0; z < vertsSide; z++)
            {
                float vz = z * invQuads;
                float wz = minZ + (maxZ - minZ) * vz;
                float clampedZ = Mathf.Clamp(wz, minZ + 2f, maxZ - 2f);
                int row = z * vertsSide;

                for (int x = 0; x < vertsSide; x++)
                {
                    float ux = x * invQuads;
                    float wx = minX + (maxX - minX) * ux;
                    float clampedX = Mathf.Clamp(wx, minX + 2f, maxX - 2f);
                    // O(1) MapHeightArray lookup instead of 37,249 synchronous PhysX GroundUnitCasts (<0.6ms vs 60ms!)
                    exactHeights[row + x] = MapHeightQueries.GetCoarseHeightAt(new Vector3(clampedX, 0f, clampedZ), onlyPositive: true);
                }
            }

            for (int z = 0; z < vertsSide; z++)
            {
                int zm = (z > 0 ? z - 1 : 0) * vertsSide;
                int zc = z * vertsSide;
                int zp = (z < vertsSide - 1 ? z + 1 : vertsSide - 1) * vertsSide;

                for (int x = 0; x < vertsSide; x++)
                {
                    int xm = x > 0 ? x - 1 : 0;
                    int xp = x < vertsSide - 1 ? x + 1 : vertsSide - 1;
                    int idx = zc + x;

                    float hC = exactHeights[idx];
                    float sagX = Mathf.Max(0f, hC - 0.5f * (exactHeights[zc + xm] + exactHeights[zc + xp]));
                    float sagZ = Mathf.Max(0f, hC - 0.5f * (exactHeights[zm + x] + exactHeights[zp + x]));
                    float maxNeighborRise = Mathf.Max(
                        0f,
                        Mathf.Max(
                            Mathf.Max(exactHeights[zc + xm], exactHeights[zc + xp]),
                            Mathf.Max(exactHeights[zm + x], exactHeights[zp + x])) - hC);

                    float lift = 2.6f + 2.0f * (sagX + sagZ) + 0.16f * maxNeighborRise;
                    _liftedTerrainHeights[idx] = hC + lift;
                }
            }

            if (_fillMesh != null)
            {
                _fillMesh.Clear();
                _fillMesh.subMeshCount = 3;
                _fillMesh.bounds = new Bounds(_playBounds.center, new Vector3(width + 200f, 2000f, depth + 200f));
            }

            int fRes = _fieldRes;
            _fieldCount = fRes * fRes;
            if (_rawClear == null || _rawClear.Length != _fieldCount)
            {
                _fieldEyePoints = new Vector3[_fieldCount];
                _fieldCoverTypes = new byte[_fieldCount];

                _rawClear = new float[_fieldCount];
                _rawAmbush = new float[_fieldCount];
                _rawKill = new float[_fieldCount];
                _rawWatch = new float[_fieldCount];
                _rawFriendDist = new float[_fieldCount];

                _smoothClear = new float[_fieldCount];
                _smoothAmbush = new float[_fieldCount];
                _smoothKill = new float[_fieldCount];
                _smoothWatch = new float[_fieldCount];
                _blurScratch = new float[_fieldCount];

                _effBlindField = new float[_fieldCount];
                _effAmbushField = new float[_fieldCount];
                _effKillField = new float[_fieldCount];
                _effWatchField = new float[_fieldCount];
            }
            else
            {
                Array.Clear(_rawClear, 0, _fieldCount);
                Array.Clear(_rawAmbush, 0, _fieldCount);
                Array.Clear(_rawKill, 0, _fieldCount);
                Array.Clear(_rawWatch, 0, _fieldCount);
                Array.Clear(_rawFriendDist, 0, _fieldCount);
            }

            float invFResM1 = 1f / (fRes - 1);
            for (int z = 0; z < fRes; z++)
            {
                float vz = z * invFResM1;
                float wz = Mathf.Clamp(minZ + (maxZ - minZ) * vz, minZ + 2f, maxZ - 2f);
                int row = z * fRes;
                for (int x = 0; x < fRes; x++)
                {
                    float ux = x * invFResM1;
                    float wx = Mathf.Clamp(minX + (maxX - minX) * ux, minX + 2f, maxX - 2f);
                    int idx = row + x;

                    Vector3 samplePos = new Vector3(wx, 0f, wz);
                    int heightLevel = 0;
                    int cellType = 0;
                    if (LOSCastUtils.IsInBounds(samplePos, _playBounds))
                    {
                        mapData.SampleCell(samplePos, 2f, out heightLevel, out cellType);
                    }

                    float losHeight = Mathf.Max(0, heightLevel) * 5f;
                    _fieldEyePoints[idx] = new Vector3(wx, losHeight + 6f, wz);
                    _fieldCoverTypes[idx] = (byte)cellType;
                }
            }

            var filteredCover = new byte[_fieldCount];
            for (int z = 0; z < fRes; z++)
            {
                for (int x = 0; x < fRes; x++)
                {
                    int idx = z * fRes + x;
                    if (_fieldCoverTypes[idx] == 0) continue;

                    int neighbors = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int nz = z + dz;
                        if (nz < 0 || nz >= fRes) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            int nx = x + dx;
                            if (nx < 0 || nx >= fRes) continue;
                            if (_fieldCoverTypes[nz * fRes + nx] != 0)
                                neighbors++;
                        }
                    }
                    filteredCover[idx] = (neighbors >= 2) ? _fieldCoverTypes[idx] : (byte)0;
                }
            }
            _fieldCoverTypes = filteredCover;

            _forceFullRebuildNext = true;
            _forceGeometryReextractNext = true;
            _hasValidEvaluatedField = false;
            _gridInitialized = true;
            return true;
        }

        private float SampleLiftedTerrainHeightOffThread(float wx, float wz)
        {
            if (_liftedTerrainHeights == null)
                return 3f;

            float u = (wx - _playBounds.min.x) / Mathf.Max(1f, _playBounds.size.x);
            float v = (wz - _playBounds.min.z) / Mathf.Max(1f, _playBounds.size.z);
            return SampleBilinearFast(_liftedTerrainHeights, _heightGridSide, u, v);
        }

        private static bool DetectHelicopterSelectionContext()
        {
            if (Plugin.OverlayHeloThreatContext != null && !Plugin.OverlayHeloThreatContext.Value)
                return false;

            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (p != null && p.isNotNull && p.parameters != null && p.parameters.isHelicopter)
                    return true;
            }
            return false;
        }

        private bool HasCapturedFlaresChanged()
        {
            if (_captureFlareCount != _lastFlareCount)
                return true;

            for (int i = 0; i < _captureFlareCount; i++)
            {
                if (Float2.DistanceSq(_captureFlares[i].Center, _lastCommittedFlares[i].Center) > 16f
                    || Mathf.Abs(_captureFlares[i].RadiusSq - _lastCommittedFlares[i].RadiusSq) > 100f)
                {
                    return true;
                }
            }
            return false;
        }

        private bool CheckAndCaptureIfDirty(out bool fullRebuild)
        {
            CaptureUnitSnapshots();

            int smokeCount = VisibilityManager.active != null ? VisibilityManager.active.obscurCount : 0;
            bool isNight = _captureIsNight;
            bool selectedOnly = Plugin.OverlaySelectedPlatoonsOnly != null && Plugin.OverlaySelectedPlatoonsOnly.Value;
            bool isSimUnpaused = Time.timeScale > 0.0001f;

            bool globalSettingChanged = _forceFullRebuildNext
                || _captureHeloThreatMode != _lastHeloThreatMode
                || isNight != _lastIsNight
                || Mathf.Abs(_captureFogFactor01 - _lastFogFactor01) > 0.035f
                || _captureEnvEpoch != _lastEnvEpoch
                || HasCapturedFlaresChanged()
                || selectedOnly != _lastSelectedOnly
                || smokeCount != _lastSmokeCount
                || (isSimUnpaused && smokeCount > 0 && Time.unscaledTime - _lastSmokeRefreshTime >= 1.0f);

            if (globalSettingChanged)
            {
                fullRebuild = true;
                RecordSnapshotIntoPrevBounds(computeDirtyBoxes: false);
                CommitGlobalStateCache(smokeCount, isNight, _captureFogFactor01, _captureFlareCount, _captureEnvEpoch, selectedOnly, _captureHeloThreatMode);
                return true;
            }

            bool anyUnitDelta = RecordSnapshotIntoPrevBounds(computeDirtyBoxes: true);
            if (!anyUnitDelta)
            {
                fullRebuild = false;
                return false;
            }

            fullRebuild = _captureDirtyBoxCount >= MaxDirtyBoxes;
            CommitGlobalStateCache(smokeCount, isNight, _captureFogFactor01, _captureFlareCount, _captureEnvEpoch, selectedOnly, _captureHeloThreatMode);
            return true;
        }

        private void CommitGlobalStateCache(
            int smokeCount,
            bool isNight,
            float fogFactor01,
            int flareCount,
            int envEpoch,
            bool selectedOnly,
            bool heloThreatMode)
        {
            _forceFullRebuildNext = false;
            _lastSmokeCount = smokeCount;
            _lastSmokeRefreshTime = Time.unscaledTime;
            _lastIsNight = isNight;
            _lastFogFactor01 = fogFactor01;
            _lastFlareCount = flareCount;
            _lastEnvEpoch = envEpoch;
            if (flareCount > 0)
                Array.Copy(_captureFlares, 0, _lastCommittedFlares, 0, flareCount);
            _lastSelectedOnly = selectedOnly;
            _lastHeloThreatMode = heloThreatMode;
        }

        private void PushDirtyBox(float minX, float maxX, float minZ, float maxZ)
        {
            if (_captureDirtyBoxCount < MaxDirtyBoxes)
            {
                _captureDirtyBoxes[_captureDirtyBoxCount++] = new DirtyWorldBox
                {
                    minX = minX, maxX = maxX, minZ = minZ, maxZ = maxZ
                };
            }
        }

        private bool RecordSnapshotIntoPrevBounds(bool computeDirtyBoxes)
        {
            _captureDirtyBoxCount = 0;
            const float moveThresholdSq = 4.0f * 4.0f;
            const float friendlyBlindFadeRadius = 1230f;

            if (!computeDirtyBoxes)
            {
                _prevUnitBounds.Clear();
                int stamp = ++_scanStampCounter;
                for (int i = 0; i < _captureFriendlyCount; i++)
                {
                    ref readonly var f = ref _captureFriendlies[i];
                    float r = Mathf.Max(friendlyBlindFadeRadius, f.maxX - f.eyePos.x);
                    _prevUnitBounds[f.instanceId] = new PrevUnitBounds
                    {
                        eyePos = f.eyePos,
                        minX = f.eyePos.x - r, maxX = f.eyePos.x + r,
                        minZ = f.eyePos.z - r, maxZ = f.eyePos.z + r,
                        stamp = stamp
                    };
                }
                for (int i = 0; i < _captureEnemyCount; i++)
                {
                    ref readonly var e = ref _captureEnemies[i];
                    _prevUnitBounds[e.instanceId] = new PrevUnitBounds
                    {
                        eyePos = e.eyePos,
                        minX = e.minX, maxX = e.maxX, minZ = e.minZ, maxZ = e.maxZ,
                        stamp = stamp
                    };
                }
                return true;
            }

            bool hasChanges = (_captureFriendlyCount + _captureEnemyCount) != _prevUnitBounds.Count;
            if (!hasChanges)
            {
                for (int i = 0; i < _captureFriendlyCount; i++)
                {
                    ref readonly var f = ref _captureFriendlies[i];
                    if (!_prevUnitBounds.TryGetValue(f.instanceId, out PrevUnitBounds prev) || (f.eyePos - prev.eyePos).sqrMagnitude > moveThresholdSq)
                    {
                        hasChanges = true;
                        break;
                    }
                }
            }
            if (!hasChanges)
            {
                for (int i = 0; i < _captureEnemyCount; i++)
                {
                    ref readonly var e = ref _captureEnemies[i];
                    if (!_prevUnitBounds.TryGetValue(e.instanceId, out PrevUnitBounds prev) || (e.eyePos - prev.eyePos).sqrMagnitude > moveThresholdSq)
                    {
                        hasChanges = true;
                        break;
                    }
                }
            }

            if (!hasChanges)
                return false;

            int curStamp = ++_scanStampCounter;

            for (int i = 0; i < _captureFriendlyCount; i++)
            {
                ref readonly var f = ref _captureFriendlies[i];
                float r = Mathf.Max(friendlyBlindFadeRadius, f.maxX - f.eyePos.x);
                float nMinX = f.eyePos.x - r, nMaxX = f.eyePos.x + r;
                float nMinZ = f.eyePos.z - r, nMaxZ = f.eyePos.z + r;

                if (_prevUnitBounds.TryGetValue(f.instanceId, out PrevUnitBounds prev))
                {
                    if ((f.eyePos - prev.eyePos).sqrMagnitude > moveThresholdSq)
                    {
                        PushDirtyBox(prev.minX, prev.maxX, prev.minZ, prev.maxZ);
                        PushDirtyBox(nMinX, nMaxX, nMinZ, nMaxZ);
                        _prevUnitBounds[f.instanceId] = new PrevUnitBounds
                        {
                            eyePos = f.eyePos, minX = nMinX, maxX = nMaxX, minZ = nMinZ, maxZ = nMaxZ, stamp = curStamp
                        };
                    }
                    else
                    {
                        prev.stamp = curStamp;
                        _prevUnitBounds[f.instanceId] = prev;
                    }
                }
                else
                {
                    PushDirtyBox(nMinX, nMaxX, nMinZ, nMaxZ);
                    _prevUnitBounds[f.instanceId] = new PrevUnitBounds
                    {
                        eyePos = f.eyePos, minX = nMinX, maxX = nMaxX, minZ = nMinZ, maxZ = nMaxZ, stamp = curStamp
                    };
                }
            }

            for (int i = 0; i < _captureEnemyCount; i++)
            {
                ref readonly var e = ref _captureEnemies[i];
                if (_prevUnitBounds.TryGetValue(e.instanceId, out PrevUnitBounds prev))
                {
                    if ((e.eyePos - prev.eyePos).sqrMagnitude > moveThresholdSq)
                    {
                        PushDirtyBox(prev.minX, prev.maxX, prev.minZ, prev.maxZ);
                        PushDirtyBox(e.minX, e.maxX, e.minZ, e.maxZ);
                        _prevUnitBounds[e.instanceId] = new PrevUnitBounds
                        {
                            eyePos = e.eyePos, minX = e.minX, maxX = e.maxX, minZ = e.minZ, maxZ = e.maxZ, stamp = curStamp
                        };
                    }
                    else
                    {
                        prev.stamp = curStamp;
                        _prevUnitBounds[e.instanceId] = prev;
                    }
                }
                else
                {
                    PushDirtyBox(e.minX, e.maxX, e.minZ, e.maxZ);
                    _prevUnitBounds[e.instanceId] = new PrevUnitBounds
                    {
                        eyePos = e.eyePos, minX = e.minX, maxX = e.maxX, minZ = e.minZ, maxZ = e.maxZ, stamp = curStamp
                    };
                }
            }

            _deadUnitKeysScratch.Clear();
            foreach (var kv in _prevUnitBounds)
            {
                if (kv.Value.stamp != curStamp)
                {
                    PushDirtyBox(kv.Value.minX, kv.Value.maxX, kv.Value.minZ, kv.Value.maxZ);
                    _deadUnitKeysScratch.Add(kv.Key);
                }
            }
            for (int i = 0; i < _deadUnitKeysScratch.Count; i++)
            {
                _prevUnitBounds.Remove(_deadUnitKeysScratch[i]);
            }

            return _captureDirtyBoxCount > 0;
        }

        private void CaptureUnitSnapshots()
        {
            _captureFriendlyCount = 0;
            _captureEnemyCount = 0;
            _captureHeloThreatMode = DetectHelicopterSelectionContext();

            NightIllumDirector.SampleMainThreadEnvironment(out _captureIsNight, out _captureFogFactor01, out _captureEnvEpoch);
            _captureFlareCount = _captureIsNight
                ? NightIllumDirector.CaptureActiveFlaresMainThread(_captureFlares)
                : 0;

            var player = GameQueries.activePlayer;
            if (player == null)
                return;

            bool isNight = _captureIsNight;
            float fog01 = _captureFogFactor01;
            bool hasActiveFlares = isNight && _captureFlareCount > 0;
            float cellPad = Mathf.Max(42f, Mathf.Max(_playBounds.size.x, _playBounds.size.z) / _fieldRes * 1.45f);

            List<PlatoonCore> friendlies = (Plugin.OverlaySelectedPlatoonsOnly != null && Plugin.OverlaySelectedPlatoonsOnly.Value && player.selection.Count > 0)
                ? player.selection.list
                : GameQueries.GetSameSidePlatoonsFor(player);

            if (friendlies != null)
            {
                for (int i = 0; i < friendlies.Count && _captureFriendlyCount < MaxUnitsPerSide; i++)
                {
                    PlatoonCore p = friendlies[i];
                    if (p == null || !p.isNotNull || p.isRetreating || p.vision == null || p.vision.platoonSensor == null)
                        continue;

                    float baseVis = Mathf.Clamp(p.vision.platoonSensor.GetMaxVisionRange(), 50f, VisionConsts.MaxVisionLimit);
                    float sensorH = p.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f;
                    Vector3 eye = p.GetPosition().PositiveY() + Vector3.up * sensorH;

                    int nvTier = (p.parameters != null && p.parameters.unitParameters != null)
                        ? (int)p.parameters.unitParameters.nightVision
                        : NightIllumMath.TierNone;

                    float darkVis = Mathf.Clamp(
                        NightIllumMath.ComputeEffectiveSightRange(baseVis, nvTier, isNight, fog01, targetIsIlluminated: false),
                        VisionConsts.GuaranteedVision,
                        VisionConsts.MaxVisionLimit);

                    float litVis = hasActiveFlares
                        ? Mathf.Clamp(
                            NightIllumMath.ComputeEffectiveSightRange(baseVis, nvTier, isNight, fog01, targetIsIlluminated: true),
                            VisionConsts.GuaranteedVision,
                            VisionConsts.MaxVisionLimit)
                        : darkVis;

                    float maxActiveVis = Mathf.Max(darkVis, litVis);
                    float darkReach = darkVis + cellPad;
                    float litReach = litVis + cellPad;
                    float reach = maxActiveVis + cellPad;

                    _captureFriendlies[_captureFriendlyCount++] = new FriendlyObserver
                    {
                        instanceId = p.instanceID,
                        eyePos = eye,
                        darkVisRange = darkVis,
                        litVisRange = litVis,
                        darkReachSq = darkReach * darkReach,
                        litReachSq = litReach * litReach,
                        maxVisRange = maxActiveVis,
                        maxVisRangeSq = reach * reach,
                        minX = eye.x - reach, maxX = eye.x + reach,
                        minZ = eye.z - reach, maxZ = eye.z + reach
                    };
                }
            }

            bool needEnemies = CurrentMode == eTacticalOverlayMode.EnemyKillZones || CurrentMode == eTacticalOverlayMode.Combined;
            if (needEnemies)
            {
                List<PlatoonCore> enemies = GameQueries.GetEnemyPlatoonsFor(player);
                if (enemies != null)
                {
                    for (int i = 0; i < enemies.Count && _captureEnemyCount < MaxUnitsPerSide; i++)
                    {
                        PlatoonCore e = enemies[i];
                        if (e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                            continue;

                        float maxDirectWpn = 0f;
                        float minDirectWpn = float.PositiveInfinity;
                        bool hasDirect = false;

                        if (e.weaponQueries != null && e.weaponQueries.allProjLinks != null)
                        {
                            var links = e.weaponQueries.allProjLinks;
                            for (int j = 0; j < links.Count; j++)
                            {
                                var pl = links[j];
                                if (pl == null || pl.projectile == null || pl.projectile.values == null)
                                    continue;
                                if (pl.projectile.values.isIndirect)
                                    continue;

                                if (pl.projectile.warheads == null)
                                    continue;

                                // Context-aware threat check: Anti-Helo AA/SAM weapons when friendly Helo is selected, else Land/Infantry!
                                bool viable = _captureHeloThreatMode
                                    ? pl.projectile.warheads.viableAgainst(eTargetType.Helo)
                                    : (pl.projectile.warheads.viableAgainst(eTargetType.Land) || pl.projectile.warheads.viableAgainst(eTargetType.Infantry));

                                if (viable)
                                {
                                    float rMax = pl.projectile.values.modMaxRange;
                                    float rMin = pl.projectile.values.modMinRange;
                                    if (rMax > maxDirectWpn) maxDirectWpn = rMax;
                                    if (rMin < minDirectWpn) minDirectWpn = rMin;
                                    hasDirect = true;
                                }
                            }
                        }

                        if (!hasDirect) minDirectWpn = 0f;

                        float enemyVis = (e.vision != null && e.vision.platoonSensor != null)
                            ? Mathf.Clamp(e.vision.platoonSensor.GetMaxVisionRange(), 125f, VisionConsts.MaxVisionLimit)
                            : 500f;

                        // In Helo AA mode, skip unarmed/non-AA ground units from cluttering the AA map unless they have AA weapons
                        if (_captureHeloThreatMode && !hasDirect)
                            continue;

                        float maxRadius = _captureHeloThreatMode ? maxDirectWpn : Mathf.Max(maxDirectWpn, enemyVis);
                        if (maxRadius <= 10f)
                            continue;

                        float sensorH = e.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f;
                        Vector3 eye = e.GetPosition().PositiveY() + Vector3.up * sensorH;
                        float reach = maxRadius + cellPad;

                        _captureEnemies[_captureEnemyCount++] = new EnemyThreat
                        {
                            instanceId = e.instanceID,
                            eyePos = eye,
                            maxDirectWeaponRange = maxDirectWpn,
                            minDirectWeaponRange = minDirectWpn,
                            maxVisRange = _captureHeloThreatMode ? maxDirectWpn : enemyVis,
                            maxRadius = maxRadius,
                            maxRadiusSq = reach * reach,
                            minX = eye.x - reach, maxX = eye.x + reach,
                            minZ = eye.z - reach, maxZ = eye.z + reach
                        };
                    }
                }
            }
        }

        private readonly float[] _binDistScratch = new float[MaxUnitsPerSide];
        private readonly float[] _extractSubVal = new float[16];
        private readonly float[] _extractSubDist = new float[16];
        private readonly float[] _clipPx = new float[4];
        private readonly float[] _clipPz = new float[4];
        private readonly float[] _clipPs = new float[4];
        private readonly float[] _clipPd = new float[4];
        private readonly float[] _clipVx = new float[3];
        private readonly float[] _clipVz = new float[3];
        private readonly float[] _clipVs = new float[3];
        private readonly float[] _clipVd = new float[3];
        private readonly bool[] _clipVin = new bool[3];

        private void BinUnitsIntoMacroBlocksOffThread(eTacticalOverlayMode mode)
        {
            bool evalFriendly = mode == eTacticalOverlayMode.FriendlyBlindSpots || mode == eTacticalOverlayMode.Combined;
            bool evalEnemy = mode == eTacticalOverlayMode.EnemyKillZones || mode == eTacticalOverlayMode.Combined;

            int fRes = _fieldRes;
            int cellsPerBlock = fRes / MacroGrid;
            const float nearFadeCutoff = 1220f;
            float[] distScratch = _binDistScratch;

            int dirtyEvalCount = 0;

            for (int bz = 0; bz < MacroGrid; bz++)
            {
                int zStart = bz * cellsPerBlock;
                int zEnd = (bz == MacroGrid - 1) ? fRes : (zStart + cellsPerBlock);
                float bMinZ = _fieldEyePoints[zStart * fRes].z;
                float bMaxZ = _fieldEyePoints[(zEnd - 1) * fRes].z;
                float bcZ = 0.5f * (bMinZ + bMaxZ);

                for (int bx = 0; bx < MacroGrid; bx++)
                {
                    int xStart = bx * cellsPerBlock;
                    int xEnd = (bx == MacroGrid - 1) ? fRes : (xStart + cellsPerBlock);
                    float bMinX = _fieldEyePoints[zStart * fRes + xStart].x;
                    float bMaxX = _fieldEyePoints[zStart * fRes + (xEnd - 1)].x;
                    float bcX = 0.5f * (bMinX + bMaxX);

                    int bIdx = bz * MacroGrid + bx;

                    bool isDirty = _bgIsFullRebuild;
                    if (!isDirty)
                    {
                        for (int r = 0; r < _bgDirtyBoxCount; r++)
                        {
                            ref readonly DirtyWorldBox box = ref _bgDirtyBoxes[r];
                            if (box.maxX >= bMinX && box.minX <= bMaxX && box.maxZ >= bMinZ && box.minZ <= bMaxZ)
                            {
                                isDirty = true;
                                break;
                            }
                        }
                    }

                    _fieldBlockDirty[bIdx] = isDirty ? (byte)1 : (byte)0;
                    if (!isDirty)
                        continue;

                    dirtyEvalCount++;
                    int baseSlot = bIdx * MaxUnitsPerSide;

                    byte nearF = 0;
                    byte rayF = 0;
                    if (evalFriendly)
                    {
                        for (int f = 0; f < _bgFriendlyCount; f++)
                        {
                            ref readonly FriendlyObserver obs = ref _bgFriendlies[f];
                            if (obs.eyePos.x + nearFadeCutoff >= bMinX && obs.eyePos.x - nearFadeCutoff <= bMaxX
                                && obs.eyePos.z + nearFadeCutoff >= bMinZ && obs.eyePos.z - nearFadeCutoff <= bMaxZ)
                            {
                                _blockNearFriendlies[baseSlot + nearF++] = (ushort)f;
                            }

                            if (obs.maxX >= bMinX && obs.minX <= bMaxX && obs.maxZ >= bMinZ && obs.minZ <= bMaxZ)
                            {
                                float dx = obs.eyePos.x - bcX;
                                float dz = obs.eyePos.z - bcZ;
                                float dSq = dx * dx + dz * dz;

                                int ins = rayF;
                                while (ins > 0 && distScratch[ins - 1] > dSq)
                                {
                                    distScratch[ins] = distScratch[ins - 1];
                                    _blockRayFriendlies[baseSlot + ins] = _blockRayFriendlies[baseSlot + ins - 1];
                                    ins--;
                                }
                                distScratch[ins] = dSq;
                                _blockRayFriendlies[baseSlot + ins] = (ushort)f;
                                rayF++;
                            }
                        }
                    }
                    _blockNearFriendlyCounts[bIdx] = nearF;
                    _blockRayFriendlyCounts[bIdx] = rayF;

                    byte eCnt = 0;
                    if (evalEnemy)
                    {
                        for (int e = 0; e < _bgEnemyCount; e++)
                        {
                            ref readonly EnemyThreat thr = ref _bgEnemies[e];
                            if (thr.maxX >= bMinX && thr.minX <= bMaxX && thr.maxZ >= bMinZ && thr.minZ <= bMaxZ)
                            {
                                float dx = thr.eyePos.x - bcX;
                                float dz = thr.eyePos.z - bcZ;
                                float dSq = dx * dx + dz * dz;

                                int ins = eCnt;
                                while (ins > 0 && distScratch[ins - 1] > dSq)
                                {
                                    distScratch[ins] = distScratch[ins - 1];
                                    _blockEnemies[baseSlot + ins] = _blockEnemies[baseSlot + ins - 1];
                                    ins--;
                                }
                                distScratch[ins] = dSq;
                                _blockEnemies[baseSlot + ins] = (ushort)e;
                                eCnt++;
                            }
                        }
                    }
                    _blockEnemyCounts[bIdx] = eCnt;
                }
            }

            _lastDirtyBlocksEvaluated = dirtyEvalCount;
        }

        private void EvaluateMacroBlockOffThread(int blockIdx)
        {
            if (_fieldBlockDirty[blockIdx] == 0)
                return;

            eTacticalOverlayMode mode = _bgJobMode;
            bool evalFriendly = mode == eTacticalOverlayMode.FriendlyBlindSpots || mode == eTacticalOverlayMode.Combined;
            bool evalEnemy = mode == eTacticalOverlayMode.EnemyKillZones || mode == eTacticalOverlayMode.Combined;

            int fRes = _fieldRes;
            int cellsPerBlock = fRes / MacroGrid;
            int bz = blockIdx / MacroGrid;
            int bx = blockIdx - bz * MacroGrid;

            int zStart = bz * cellsPerBlock;
            int zEnd = (bz == MacroGrid - 1) ? fRes : (zStart + cellsPerBlock);
            int xStart = bx * cellsPerBlock;
            int xEnd = (bx == MacroGrid - 1) ? fRes : (xStart + cellsPerBlock);

            int nearFCount = _blockNearFriendlyCounts[blockIdx];
            int rayFCount = _blockRayFriendlyCounts[blockIdx];
            int eCount = _blockEnemyCounts[blockIdx];

            if ((!evalFriendly || (nearFCount == 0 && rayFCount == 0)) && (!evalEnemy || eCount == 0))
            {
                for (int z = zStart; z < zEnd; z++)
                {
                    int row = z * fRes;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        int idx = row + x;
                        _rawClear[idx] = 0f;
                        _rawAmbush[idx] = 0f;
                        _rawFriendDist[idx] = 1200f;
                        _rawKill[idx] = 0f;
                        _rawWatch[idx] = 0f;
                    }
                }
                return;
            }

            Bounds bounds = _playBounds;
            LOSMapData mapData = _bgJobMapData;
            NativeArray<ObscurantsData> obscurData = _obscurSnapNative;
            int smokeCount = _obscurSnapCount;

            float guaranteedVis = VisionConsts.GuaranteedVision;
            float guaranteedVisSq = guaranteedVis * guaranteedVis;
            float bestAssistedVis = VisionConsts.BestSensorVision;
            float cellScale = Mathf.Max(18f, Mathf.Max(bounds.size.x, bounds.size.z) / fRes * 1.40f);
            float invCellScale = 1f / cellScale;

            // When Helicopter AA mode is active, evaluate enemy AA LOS against treetop helicopter altitude!
            float enemyTargetExtraHeight = _bgHeloThreatMode ? Mathf.Max(0f, GLOBALS.TREETOP_FLY_LEVEL - 6f) : 0f;

            int baseSlot = blockIdx * MaxUnitsPerSide;

            for (int z = zStart; z < zEnd; z++)
            {
                int row = z * fRes;
                for (int x = xStart; x < xEnd; x++)
                {
                    int idx = row + x;
                    Vector3 targetEye = _fieldEyePoints[idx];

                    if (evalFriendly)
                    {
                        float minFriendDistSq = 1440000f;
                        for (int k = 0; k < nearFCount; k++)
                        {
                            ref readonly FriendlyObserver obs = ref _bgFriendlies[_blockNearFriendlies[baseSlot + k]];
                            float dx = targetEye.x - obs.eyePos.x;
                            float dz = targetEye.z - obs.eyePos.z;
                            float dSq = dx * dx + dz * dz;
                            if (dSq < minFriendDistSq)
                                minFriendDistSq = dSq;
                        }
                        _rawFriendDist[idx] = minFriendDistSq < 1439999f ? Mathf.Sqrt(minFriendDistSq) : 1200f;

                        if (rayFCount == 0)
                        {
                            _rawClear[idx] = 0f;
                            _rawAmbush[idx] = 0f;
                        }
                        else if (minFriendDistSq <= guaranteedVisSq * 0.85f)
                        {
                            _rawClear[idx] = 1f;
                            _rawAmbush[idx] = 0f;
                        }
                        else
                        {
                            bool cellIsCover = _fieldCoverTypes[idx] != 0;
                            bool cellIlluminated = _bgIsNight
                                && _bgFlareCount > 0
                                && NightIllumMath.IsPointIlluminated(new Float2(targetEye.x, targetEye.z), _bgFlares, _bgFlareCount);
                            float bestOpenVis = 0f;
                            float bestCoverClear = 0f;
                            float maxCoverAmbush = 0f;

                            for (int k = 0; k < rayFCount; k++)
                            {
                                ref readonly FriendlyObserver obs = ref _bgFriendlies[_blockRayFriendlies[baseSlot + k]];
                                if (targetEye.x < obs.minX || targetEye.x > obs.maxX || targetEye.z < obs.minZ || targetEye.z > obs.maxZ)
                                    continue;

                                float dx = targetEye.x - obs.eyePos.x;
                                float dy = targetEye.y - obs.eyePos.y;
                                float dz = targetEye.z - obs.eyePos.z;
                                float distSq = dx * dx + dy * dy + dz * dz;

                                if (distSq <= guaranteedVisSq)
                                {
                                    bestOpenVis = 1f;
                                    bestCoverClear = 1f;
                                    break;
                                }

                                float activeReachSq = cellIlluminated ? obs.litReachSq : obs.darkReachSq;
                                if (distSq > activeReachSq)
                                    continue;

                                float activeVisRange = cellIlluminated ? obs.litVisRange : obs.darkVisRange;
                                LOSCastNativeData cast = default;
                                cast = LOSMapCasterJobs.Cast(cast, obs.eyePos, targetEye, 2f, activeVisRange + cellScale, mapData, bounds, obscurData, smokeCount, stopAtHeightBlock: true, ignoreHeightDiff: false);
                                if (cast.hasHardBlock)
                                    continue;

                                float dist = Mathf.Sqrt(distSq);
                                float effVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, activeVisRange);

                                float openScore = Mathf.Clamp01(0.5f + (effVis - 55f - dist) * invCellScale);
                                if (openScore > bestOpenVis)
                                    bestOpenVis = openScore;

                                if (openScore > 0.20f)
                                {
                                    float clearScore = Mathf.Clamp01(0.5f + (effVis - 185f - dist) * invCellScale);
                                    if (clearScore > bestCoverClear)
                                        bestCoverClear = clearScore;

                                    if (cellIsCover || cast.hasHedge)
                                    {
                                        float ambushCandidate = openScore * (1f - clearScore);
                                        if (ambushCandidate > maxCoverAmbush)
                                            maxCoverAmbush = ambushCandidate;
                                    }

                                    if (bestOpenVis >= 0.9995f && bestCoverClear >= 0.9995f)
                                        break;
                                }
                            }

                            _rawClear[idx] = bestOpenVis;
                            _rawAmbush[idx] = maxCoverAmbush * (1f - bestCoverClear);
                        }
                    }

                    if (evalEnemy)
                    {
                        if (eCount == 0)
                        {
                            _rawKill[idx] = 0f;
                            _rawWatch[idx] = 0f;
                        }
                        else
                        {
                            Vector3 enemyTargetEye = new Vector3(targetEye.x, targetEye.y + enemyTargetExtraHeight, targetEye.z);
                            float bestKill = 0f;
                            float bestWatch = 0f;

                            for (int k = 0; k < eCount; k++)
                            {
                                ref readonly EnemyThreat thr = ref _bgEnemies[_blockEnemies[baseSlot + k]];
                                if (enemyTargetEye.x < thr.minX || enemyTargetEye.x > thr.maxX || enemyTargetEye.z < thr.minZ || enemyTargetEye.z > thr.maxZ)
                                    continue;

                                float dx = enemyTargetEye.x - thr.eyePos.x;
                                float dy = enemyTargetEye.y - thr.eyePos.y;
                                float dz = enemyTargetEye.z - thr.eyePos.z;
                                float distSq = dx * dx + dy * dy + dz * dz;

                                if (distSq > thr.maxRadiusSq)
                                    continue;

                                float dist = Mathf.Sqrt(distSq);
                                float wpnMaxMargin = thr.maxDirectWeaponRange - dist;
                                float wpnMinMargin = dist - thr.minDirectWeaponRange;
                                bool nearWeaponBand = thr.maxDirectWeaponRange > 0f && wpnMaxMargin > -cellScale && wpnMinMargin > -cellScale;
                                bool nearVisBand = !_bgHeloThreatMode && (thr.maxVisRange - dist) > -cellScale;

                                if (!nearWeaponBand && !nearVisBand)
                                    continue;

                                float castLimit = nearWeaponBand
                                    ? Mathf.Max(thr.maxDirectWeaponRange, Mathf.Max(thr.maxVisRange, bestAssistedVis)) + cellScale
                                    : thr.maxVisRange + cellScale;

                                LOSCastNativeData cast = default;
                                cast = LOSMapCasterJobs.Cast(cast, thr.eyePos, enemyTargetEye, 2f, castLimit, mapData, bounds, obscurData, smokeCount, stopAtHeightBlock: true, ignoreHeightDiff: false);
                                if (cast.hasHardBlock)
                                    continue;

                                if (nearWeaponBand)
                                {
                                    // Helicopters in flight have minimal forest concealment unless hard-blocked by terrain/deep woods
                                    float assistedRange = _bgHeloThreatMode ? Mathf.Max(bestAssistedVis, thr.maxDirectWeaponRange) : bestAssistedVis;
                                    float enemyAssistedVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, assistedRange);
                                    float losMargin = (dist <= guaranteedVis) ? 100f : (enemyAssistedVis - dist);
                                    float combinedMargin = Mathf.Min(Mathf.Min(wpnMaxMargin, wpnMinMargin), losMargin);
                                    float killScore = Mathf.Clamp01(0.5f + combinedMargin * invCellScale);
                                    if (killScore > bestKill)
                                        bestKill = killScore;
                                }

                                if (nearVisBand)
                                {
                                    float enemySelfVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, thr.maxVisRange);
                                    float watchMargin = Mathf.Min(thr.maxVisRange - dist, (dist <= guaranteedVis) ? 100f : (enemySelfVis - dist));
                                    float watchScore = Mathf.Clamp01(0.5f + watchMargin * invCellScale);
                                    if (watchScore > bestWatch)
                                        bestWatch = watchScore;
                                }

                                if (bestKill >= 0.9995f && (_bgHeloThreatMode || bestWatch >= 0.9995f))
                                    break;
                            }

                            _rawKill[idx] = bestKill;
                            _rawWatch[idx] = bestWatch;
                        }
                    }
                }
            }
        }

        private void SmoothAllFieldsOffThread(eTacticalOverlayMode mode, eOverlayVisualStyle style)
        {
            int smoothPasses = (style == eOverlayVisualStyle.WarnoSmooth) ? 3 : 2;
            int fRes = _fieldRes;

            if (mode == eTacticalOverlayMode.FriendlyBlindSpots || mode == eTacticalOverlayMode.Combined)
            {
                BoxBlurField(_rawClear, _blurScratch, _smoothClear, fRes, smoothPasses);
                BoxBlurField(_rawAmbush, _blurScratch, _smoothAmbush, fRes, smoothPasses);
            }

            if (mode == eTacticalOverlayMode.EnemyKillZones || mode == eTacticalOverlayMode.Combined)
            {
                BoxBlurField(_rawKill, _blurScratch, _smoothKill, fRes, smoothPasses);
                BoxBlurField(_rawWatch, _blurScratch, _smoothWatch, fRes, smoothPasses);
            }
        }

        private static void BoxBlurField(float[] src, float[] scratch, float[] dst, int res, int passes)
        {
            Array.Copy(src, dst, res * res);
            for (int p = 0; p < passes; p++)
            {
                for (int z = 0; z < res; z++)
                {
                    int row = z * res;
                    scratch[row] = 0.25f * (3f * dst[row] + dst[row + 1]);
                    for (int x = 1; x < res - 1; x++)
                    {
                        scratch[row + x] = 0.25f * (dst[row + x - 1] + 2f * dst[row + x] + dst[row + x + 1]);
                    }
                    int last = res - 1;
                    scratch[row + last] = 0.25f * (dst[row + last - 1] + 3f * dst[row + last]);
                }
                for (int z = 0; z < res; z++)
                {
                    int zm = (z > 0 ? z - 1 : 0) * res;
                    int zc = z * res;
                    int zp = (z < res - 1 ? z + 1 : res - 1) * res;
                    for (int x = 0; x < res; x++)
                    {
                        dst[zc + x] = 0.25f * (scratch[zm + x] + 2f * scratch[zc + x] + scratch[zp + x]);
                    }
                }
            }
        }

        private static float SampleBicubicFast(float[] field, int res, float u, float v)
        {
            float maxCoord = res - 1.0001f;
            float fx = u * (res - 1);
            if (fx < 0f) fx = 0f; else if (fx > maxCoord) fx = maxCoord;
            float fz = v * (res - 1);
            if (fz < 0f) fz = 0f; else if (fz > maxCoord) fz = maxCoord;

            int ix = (int)fx;
            int iz = (int)fz;
            float tx = fx - ix;
            float tz = fz - iz;

            int xm1 = ix > 0 ? ix - 1 : 0;
            int x0 = ix;
            int x1 = ix + 1 < res ? ix + 1 : res - 1;
            int x2 = ix + 2 < res ? ix + 2 : res - 1;

            int zm1 = (iz > 0 ? iz - 1 : 0) * res;
            int z0 = iz * res;
            int z1 = (iz + 1 < res ? iz + 1 : res - 1) * res;
            int z2 = (iz + 2 < res ? iz + 2 : res - 1) * res;

            float tx2 = tx * tx;
            float tx3 = tx2 * tx;
            float wx0 = 0.5f * (-tx3 + 2f * tx2 - tx);
            float wx1 = 0.5f * (3f * tx3 - 5f * tx2 + 2f);
            float wx2 = 0.5f * (-3f * tx3 + 4f * tx2 + tx);
            float wx3 = 0.5f * (tx3 - tx2);

            float r0 = field[zm1 + xm1] * wx0 + field[zm1 + x0] * wx1 + field[zm1 + x1] * wx2 + field[zm1 + x2] * wx3;
            float r1 = field[z0 + xm1] * wx0 + field[z0 + x0] * wx1 + field[z0 + x1] * wx2 + field[z0 + x2] * wx3;
            float r2 = field[z1 + xm1] * wx0 + field[z1 + x0] * wx1 + field[z1 + x1] * wx2 + field[z1 + x2] * wx3;
            float r3 = field[z2 + xm1] * wx0 + field[z2 + x0] * wx1 + field[z2 + x1] * wx2 + field[z2 + x2] * wx3;

            float tz2 = tz * tz;
            float tz3 = tz2 * tz;
            float wz0 = 0.5f * (-tz3 + 2f * tz2 - tz);
            float wz1 = 0.5f * (3f * tz3 - 5f * tz2 + 2f);
            float wz2 = 0.5f * (-3f * tz3 + 4f * tz2 + tz);
            float wz3 = 0.5f * (tz3 - tz2);

            float val = r0 * wz0 + r1 * wz1 + r2 * wz2 + r3 * wz3;
            return val < 0f ? 0f : (val > 1.85f ? 1.85f : val);
        }

        private static float SampleBilinearFast(float[] field, int res, float u, float v)
        {
            float maxCoord = res - 1.0001f;
            float fx = u * (res - 1);
            if (fx < 0f) fx = 0f; else if (fx > maxCoord) fx = maxCoord;
            float fz = v * (res - 1);
            if (fz < 0f) fz = 0f; else if (fz > maxCoord) fz = maxCoord;

            int x0 = (int)fx;
            int z0 = (int)fz;
            int x1 = x0 + 1 < res ? x0 + 1 : x0;
            int z1 = z0 + 1 < res ? z0 + 1 : z0;
            float tx = fx - x0;
            float tz = fz - z0;
            int r0 = z0 * res;
            int r1 = z1 * res;
            float a = field[r0 + x0] + (field[r0 + x1] - field[r0 + x0]) * tx;
            float b = field[r1 + x0] + (field[r1 + x1] - field[r1 + x0]) * tx;
            return a + (b - a) * tz;
        }

        // ========================================================================================================
        // TRUE-VECTOR CLIPPED FILL MESH + BICUBIC CONTOUR CURVES + COLD WAR NATO INWARD HACHURE TICKS
        // ========================================================================================================

        private float ComputeSpotlightFadeOffThread(float wx, float wz)
        {
            if (!_bgJobUseSpotlight)
                return 1f;

            float dx = wx - _bgJobFocusXZ.x;
            float dz = wz - _bgJobFocusXZ.y;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);
            const float feather = 460f;
            return Mathf.Clamp01((_bgJobSpotlightRadius + feather - dist) / feather);
        }

        private void ExtractAllVectorLayersOffThread()
        {
            _bgFillVerts.Clear();
            _bgFillUVs.Clear();
            _bgFillColors.Clear();
            _bgSolidTris.Clear();
            _bgHatchTris.Clear();
            _bgTickTris.Clear();
            _bgPolylines.Clear();
            _bgContourPointCursor = 0;

            eTacticalOverlayMode mode = _bgJobMode;
            bool useFriendly = mode == eTacticalOverlayMode.FriendlyBlindSpots || mode == eTacticalOverlayMode.Combined;
            bool useEnemy = mode == eTacticalOverlayMode.EnemyKillZones || mode == eTacticalOverlayMode.Combined;

            bool doKill = useEnemy && _bgJobShowKill;
            bool doSightline = useEnemy && _bgJobShowSightline && !_bgHeloThreatMode;
            bool doFrontier = useFriendly && _bgJobShowFrontier;
            bool doStealth = useFriendly && _bgJobShowStealth;

            int n = _fieldCount;
            for (int i = 0; i < n; i++)
            {
                float killSuppress = doKill ? Mathf.Clamp01((_smoothKill[i] - 0.42f) * 7f) : 0f;
                if (doFrontier)
                    _effBlindField[i] = 1.0f - _smoothClear[i];
                if (doStealth)
                    _effAmbushField[i] = _smoothAmbush[i] * 1.85f * (1f - killSuppress);
                if (doKill)
                    _effKillField[i] = _smoothKill[i];
                if (doSightline)
                    _effWatchField[i] = _smoothWatch[i] * (1f - killSuppress);
            }

            bool extractContours = (_bgJobStyle != eOverlayVisualStyle.WarnoSmooth);
            float invUVScale = 0.70710678f / Mathf.Max(10f, _bgJobHatchSpacing);

            if (doFrontier)
            {
                ExtractLayerOffThread(
                    field: _effBlindField,
                    threshold: 0.51f,
                    layer: eContourLayer.SightFrontierBlue,
                    emitFill: _bgJobEmitBlindWash,
                    emitContours: extractContours,
                    isSolidSubmesh: true,
                    uvScaleX: 0f,
                    uvScaleZ: 0f,
                    baseColor: new Color32(22, 36, 66, 255),
                    tickColor: new Color32(92, 176, 245, 210),
                    checkFriendlyDistCutoff: true);
            }

            if (doStealth)
            {
                ExtractLayerOffThread(
                    field: _effAmbushField,
                    threshold: 0.38f,
                    layer: eContourLayer.StealthCoverAmber,
                    emitFill: _bgJobEmitZoneFill,
                    emitContours: extractContours,
                    isSolidSubmesh: false,
                    uvScaleX: invUVScale,
                    uvScaleZ: invUVScale,
                    baseColor: new Color32(242, 184, 72, 255),
                    tickColor: new Color32(242, 184, 66, 215),
                    checkFriendlyDistCutoff: false);
            }

            if (doSightline && extractContours)
            {
                ExtractLayerOffThread(
                    field: _effWatchField,
                    threshold: 0.49f,
                    layer: eContourLayer.EnemySightlineOrange,
                    emitFill: false,
                    emitContours: true,
                    isSolidSubmesh: false,
                    uvScaleX: 0f,
                    uvScaleZ: 0f,
                    baseColor: default,
                    tickColor: new Color32(240, 138, 52, 185),
                    checkFriendlyDistCutoff: false);
            }

            if (doKill)
            {
                ExtractLayerOffThread(
                    field: _effKillField,
                    threshold: 0.49f,
                    layer: eContourLayer.EnemyKillZoneRed,
                    emitFill: _bgJobEmitZoneFill,
                    emitContours: extractContours,
                    isSolidSubmesh: false,
                    uvScaleX: invUVScale,
                    uvScaleZ: -invUVScale,
                    baseColor: new Color32(238, 66, 62, 255),
                    tickColor: new Color32(238, 66, 62, 235),
                    checkFriendlyDistCutoff: false);
            }
        }

        private void ExtractLayerOffThread(
            float[] field,
            float threshold,
            eContourLayer layer,
            bool emitFill,
            bool emitContours,
            bool isSolidSubmesh,
            float uvScaleX,
            float uvScaleZ,
            Color32 baseColor,
            Color32 tickColor,
            bool checkFriendlyDistCutoff)
        {
            if (!emitFill && !emitContours)
                return;

            _rawSegments.Clear();

            int fRes = _fieldRes;
            float minX = _playBounds.min.x;
            float minZ = _playBounds.min.z;
            float sizeX = _playBounds.size.x, sizeZ = _playBounds.size.z;
            float invFResM1 = 1f / (fRes - 1);

            float maxSpotSq = (_bgJobSpotlightRadius + 520f) * (_bgJobSpotlightRadius + 520f);

            List<int> targetTris = isSolidSubmesh ? _bgSolidTris : _bgHatchTris;

            const int SubDiv = 3;
            const int SubSide = SubDiv + 1;
            float[] subVal = _extractSubVal;
            float[] subDist = _extractSubDist;

            for (int cz = 0; cz < fRes - 1; cz++)
            {
                int r0 = cz * fRes;
                int r1 = (cz + 1) * fRes;
                float vCell0 = cz * invFResM1;
                float vCell1 = (cz + 1) * invFResM1;
                float cellMidZ = minZ + 0.5f * (vCell0 + vCell1) * sizeZ;

                for (int cx = 0; cx < fRes - 1; cx++)
                {
                    float uCell0 = cx * invFResM1;
                    float uCell1 = (cx + 1) * invFResM1;

                    if (_bgJobUseSpotlight)
                    {
                        float cellMidX = minX + 0.5f * (uCell0 + uCell1) * sizeX;
                        float dxS = cellMidX - _bgJobFocusXZ.x;
                        float dzS = cellMidZ - _bgJobFocusXZ.y;
                        if (dxS * dxS + dzS * dzS > maxSpotSq)
                            continue;
                    }

                    float s00 = field[r0 + cx];
                    float s10 = field[r0 + cx + 1];
                    float s01 = field[r1 + cx];
                    float s11 = field[r1 + cx + 1];

                    float sMax = s00;
                    if (s10 > sMax) sMax = s10;
                    if (s01 > sMax) sMax = s01;
                    if (s11 > sMax) sMax = s11;

                    if (sMax < threshold - 0.08f)
                        continue;

                    if (checkFriendlyDistCutoff)
                    {
                        float dMin = Mathf.Min(
                            Mathf.Min(_rawFriendDist[r0 + cx], _rawFriendDist[r0 + cx + 1]),
                            Mathf.Min(_rawFriendDist[r1 + cx], _rawFriendDist[r1 + cx + 1]));
                        if (dMin > 1070f)
                            continue;
                    }

                    float sMin = s00;
                    if (s10 < sMin) sMin = s10;
                    if (s01 < sMin) sMin = s01;
                    if (s11 < sMin) sMin = s11;

                    if (sMin > threshold + 0.10f)
                    {
                        if (!emitFill)
                            continue;

                        float wx0 = minX + uCell0 * sizeX;
                        float wx1 = minX + uCell1 * sizeX;
                        float wz0 = minZ + vCell0 * sizeZ;
                        float wz1 = minZ + vCell1 * sizeZ;

                        byte a00 = ComputeFillVertexAlpha(layer, s00, threshold, wx0, wz0, checkFriendlyDistCutoff ? _rawFriendDist[r0 + cx] : 0f);
                        byte a10 = ComputeFillVertexAlpha(layer, s10, threshold, wx1, wz0, checkFriendlyDistCutoff ? _rawFriendDist[r0 + cx + 1] : 0f);
                        byte a01 = ComputeFillVertexAlpha(layer, s01, threshold, wx0, wz1, checkFriendlyDistCutoff ? _rawFriendDist[r1 + cx] : 0f);
                        byte a11 = ComputeFillVertexAlpha(layer, s11, threshold, wx1, wz1, checkFriendlyDistCutoff ? _rawFriendDist[r1 + cx + 1] : 0f);

                        if ((a00 | a10 | a01 | a11) <= 1)
                            continue;

                        int vi = _bgFillVerts.Count;
                        AddFillVertex(wx0, wz0, uvScaleX, uvScaleZ, baseColor, a00);
                        AddFillVertex(wx1, wz0, uvScaleX, uvScaleZ, baseColor, a10);
                        AddFillVertex(wx0, wz1, uvScaleX, uvScaleZ, baseColor, a01);
                        AddFillVertex(wx1, wz1, uvScaleX, uvScaleZ, baseColor, a11);

                        targetTris.Add(vi);
                        targetTris.Add(vi + 2);
                        targetTris.Add(vi + 1);

                        targetTris.Add(vi + 1);
                        targetTris.Add(vi + 2);
                        targetTris.Add(vi + 3);
                        continue;
                    }

                    for (int sz = 0; sz < SubSide; sz++)
                    {
                        float tz = sz * (1f / SubDiv);
                        float v = vCell0 + (vCell1 - vCell0) * tz;
                        for (int sx = 0; sx < SubSide; sx++)
                        {
                            float tx = sx * (1f / SubDiv);
                            float u = uCell0 + (uCell1 - uCell0) * tx;
                            int si = sz * SubSide + sx;
                            float sv = SampleBicubicFast(field, fRes, u, v);
                            if (Mathf.Abs(sv - threshold) < 1e-5f)
                                sv = threshold + 1e-5f;
                            subVal[si] = sv;
                            subDist[si] = checkFriendlyDistCutoff ? SampleBilinearFast(_rawFriendDist, fRes, u, v) : 0f;
                        }
                    }

                    for (int sz = 0; sz < SubDiv; sz++)
                    {
                        float v0 = vCell0 + (vCell1 - vCell0) * (sz * (1f / SubDiv));
                        float v1 = vCell0 + (vCell1 - vCell0) * ((sz + 1) * (1f / SubDiv));
                        float wz0 = minZ + v0 * sizeZ;
                        float wz1 = minZ + v1 * sizeZ;
                        float wzc = 0.5f * (wz0 + wz1);

                        int sr0 = sz * SubSide;
                        int sr1 = (sz + 1) * SubSide;

                        for (int sx = 0; sx < SubDiv; sx++)
                        {
                            float u0 = uCell0 + (uCell1 - uCell0) * (sx * (1f / SubDiv));
                            float u1 = uCell0 + (uCell1 - uCell0) * ((sx + 1) * (1f / SubDiv));
                            float wx0 = minX + u0 * sizeX;
                            float wx1 = minX + u1 * sizeX;
                            float wxc = 0.5f * (wx0 + wx1);

                            float v00 = subVal[sr0 + sx];
                            float v10 = subVal[sr0 + sx + 1];
                            float v01 = subVal[sr1 + sx];
                            float v11 = subVal[sr1 + sx + 1];
                            float vcc = 0.25f * (v00 + v10 + v01 + v11);
                            if (Mathf.Abs(vcc - threshold) < 1e-5f)
                                vcc = threshold + 1e-5f;

                            float d00 = subDist[sr0 + sx];
                            float d10 = subDist[sr0 + sx + 1];
                            float d01 = subDist[sr1 + sx];
                            float d11 = subDist[sr1 + sx + 1];
                            float dcc = 0.25f * (d00 + d10 + d01 + d11);

                            ClipMicroTriangle(wx0, wz0, v00, d00, wx0, wz1, v01, d01, wxc, wzc, vcc, dcc, threshold, layer, emitFill, emitContours, targetTris, uvScaleX, uvScaleZ, baseColor, checkFriendlyDistCutoff);
                            ClipMicroTriangle(wx0, wz1, v01, d01, wx1, wz1, v11, d11, wxc, wzc, vcc, dcc, threshold, layer, emitFill, emitContours, targetTris, uvScaleX, uvScaleZ, baseColor, checkFriendlyDistCutoff);
                            ClipMicroTriangle(wx1, wz1, v11, d11, wx1, wz0, v10, d10, wxc, wzc, vcc, dcc, threshold, layer, emitFill, emitContours, targetTris, uvScaleX, uvScaleZ, baseColor, checkFriendlyDistCutoff);
                            ClipMicroTriangle(wx1, wz0, v10, d10, wx0, wz0, v00, d00, wxc, wzc, vcc, dcc, threshold, layer, emitFill, emitContours, targetTris, uvScaleX, uvScaleZ, baseColor, checkFriendlyDistCutoff);
                        }
                    }
                }
            }

            if (emitContours && _rawSegments.Count > 0)
            {
                ChainSegmentsIntoPolylinesOffThread(layer, tickColor);
            }
        }

        private void ClipMicroTriangle(
            float x0, float z0, float s0, float d0,
            float x1, float z1, float s1, float d1,
            float x2, float z2, float s2, float d2,
            float T,
            eContourLayer layer,
            bool emitFill,
            bool emitContours,
            List<int> targetTris,
            float uvScaleX,
            float uvScaleZ,
            Color32 baseColor,
            bool checkFriendlyDistCutoff)
        {
            bool in0 = s0 >= T;
            bool in1 = s1 >= T;
            bool in2 = s2 >= T;
            int inCount = (in0 ? 1 : 0) + (in1 ? 1 : 0) + (in2 ? 1 : 0);

            if (inCount == 0)
                return;

            if (inCount == 3)
            {
                if (!emitFill)
                    return;

                byte a0 = ComputeFillVertexAlpha(layer, s0, T, x0, z0, d0);
                byte a1 = ComputeFillVertexAlpha(layer, s1, T, x1, z1, d1);
                byte a2 = ComputeFillVertexAlpha(layer, s2, T, x2, z2, d2);
                if ((a0 | a1 | a2) <= 1)
                    return;

                int vi = _bgFillVerts.Count;
                AddFillVertex(x0, z0, uvScaleX, uvScaleZ, baseColor, a0);
                AddFillVertex(x1, z1, uvScaleX, uvScaleZ, baseColor, a1);
                AddFillVertex(x2, z2, uvScaleX, uvScaleZ, baseColor, a2);
                targetTris.Add(vi);
                targetTris.Add(vi + 1);
                targetTris.Add(vi + 2);
                return;
            }

            float[] px = _clipPx;
            float[] pz = _clipPz;
            float[] ps = _clipPs;
            float[] pd = _clipPd;
            int pCount = 0;

            float exitX = 0f, exitZ = 0f, exitD = 0f;
            float enterX = 0f, enterZ = 0f, enterD = 0f;

            float[] vx = _clipVx; vx[0] = x0; vx[1] = x1; vx[2] = x2;
            float[] vz = _clipVz; vz[0] = z0; vz[1] = z1; vz[2] = z2;
            float[] vs = _clipVs; vs[0] = s0; vs[1] = s1; vs[2] = s2;
            float[] vd = _clipVd; vd[0] = d0; vd[1] = d1; vd[2] = d2;
            bool[] vin = _clipVin; vin[0] = in0; vin[1] = in1; vin[2] = in2;

            for (int e = 0; e < 3; e++)
            {
                int ne = (e + 1) % 3;
                bool curIn = vin[e];
                bool nxtIn = vin[ne];

                if (curIn)
                {
                    px[pCount] = vx[e];
                    pz[pCount] = vz[e];
                    ps[pCount] = vs[e];
                    pd[pCount] = vd[e];
                    pCount++;
                }

                if (curIn != nxtIn)
                {
                    float cx, cz, cd;
                    if (curIn)
                    {
                        float t = (T - vs[ne]) / (vs[e] - vs[ne]);
                        cx = vx[ne] + (vx[e] - vx[ne]) * t;
                        cz = vz[ne] + (vz[e] - vz[ne]) * t;
                        cd = vd[ne] + (vd[e] - vd[ne]) * t;
                        exitX = cx; exitZ = cz; exitD = cd;
                    }
                    else
                    {
                        float t = (T - vs[e]) / (vs[ne] - vs[e]);
                        cx = vx[e] + (vx[ne] - vx[e]) * t;
                        cz = vz[e] + (vz[ne] - vz[e]) * t;
                        cd = vd[e] + (vd[ne] - vd[e]) * t;
                        enterX = cx; enterZ = cz; enterD = cd;
                    }

                    px[pCount] = cx;
                    pz[pCount] = cz;
                    ps[pCount] = T;
                    pd[pCount] = cd;
                    pCount++;
                }
            }

            if (emitFill && pCount >= 3)
            {
                byte a0 = ComputeFillVertexAlpha(layer, ps[0], T, px[0], pz[0], pd[0]);
                byte a1 = ComputeFillVertexAlpha(layer, ps[1], T, px[1], pz[1], pd[1]);
                byte a2 = ComputeFillVertexAlpha(layer, ps[2], T, px[2], pz[2], pd[2]);

                if (pCount == 3)
                {
                    if ((a0 | a1 | a2) > 1)
                    {
                        int vi = _bgFillVerts.Count;
                        AddFillVertex(px[0], pz[0], uvScaleX, uvScaleZ, baseColor, a0);
                        AddFillVertex(px[1], pz[1], uvScaleX, uvScaleZ, baseColor, a1);
                        AddFillVertex(px[2], pz[2], uvScaleX, uvScaleZ, baseColor, a2);
                        targetTris.Add(vi);
                        targetTris.Add(vi + 1);
                        targetTris.Add(vi + 2);
                    }
                }
                else
                {
                    byte a3 = ComputeFillVertexAlpha(layer, ps[3], T, px[3], pz[3], pd[3]);
                    if ((a0 | a1 | a2 | a3) > 1)
                    {
                        int vi = _bgFillVerts.Count;
                        AddFillVertex(px[0], pz[0], uvScaleX, uvScaleZ, baseColor, a0);
                        AddFillVertex(px[1], pz[1], uvScaleX, uvScaleZ, baseColor, a1);
                        AddFillVertex(px[2], pz[2], uvScaleX, uvScaleZ, baseColor, a2);
                        AddFillVertex(px[3], pz[3], uvScaleX, uvScaleZ, baseColor, a3);

                        targetTris.Add(vi);
                        targetTris.Add(vi + 1);
                        targetTris.Add(vi + 2);

                        targetTris.Add(vi);
                        targetTris.Add(vi + 2);
                        targetTris.Add(vi + 3);
                    }
                }
            }

            if (emitContours)
            {
                if (checkFriendlyDistCutoff && 0.5f * (exitD + enterD) > 1050f)
                    return;

                float midX = 0.5f * (exitX + enterX);
                float midZ = 0.5f * (exitZ + enterZ);
                if (midX < _playBounds.min.x + 18f || midX > _playBounds.max.x - 18f
                    || midZ < _playBounds.min.z + 18f || midZ > _playBounds.max.z - 18f)
                {
                    return;
                }

                if (_bgJobUseSpotlight && ComputeSpotlightFadeOffThread(midX, midZ) <= 0.05f)
                    return;

                long kA = QuantizeXZKey(exitX, exitZ);
                long kB = QuantizeXZKey(enterX, enterZ);
                if (kA == kB)
                    return;

                float yA = SampleLiftedTerrainHeightOffThread(exitX, exitZ) + 0.35f;
                float yB = SampleLiftedTerrainHeightOffThread(enterX, enterZ) + 0.35f;

                _rawSegments.Add(new RawContourSegment
                {
                    a = new Vector3(exitX, yA, exitZ),
                    b = new Vector3(enterX, yB, enterZ),
                    keyA = kA,
                    keyB = kB
                });
            }
        }

        private byte ComputeFillVertexAlpha(eContourLayer layer, float val, float threshold, float wx, float wz, float friendDist)
        {
            float edgeX = Mathf.Clamp01(Mathf.Min(wx - _playBounds.min.x, _playBounds.max.x - wx) * 0.0125f);
            float edgeZ = Mathf.Clamp01(Mathf.Min(wz - _playBounds.min.z, _playBounds.max.z - wz) * 0.0125f);
            float edgeFade = edgeX * edgeZ * ComputeSpotlightFadeOffThread(wx, wz);
            if (edgeFade <= 0.002f)
                return 0;

            float excess = Mathf.Max(0f, val - threshold);
            float rimFactor = 1f / (1f + excess * 4.5f);

            float a;
            if (layer == eContourLayer.SightFrontierBlue)
            {
                float distAtten = Mathf.Clamp01((1030f - friendDist) * (1f / 350f));
                a = (0.10f + 0.14f * rimFactor) * distAtten * edgeFade;
            }
            else if (layer == eContourLayer.StealthCoverAmber)
            {
                a = (0.30f + 0.18f * rimFactor) * edgeFade;
            }
            else
            {
                a = (0.36f + 0.20f * rimFactor) * edgeFade;
            }

            int ai = (int)(Mathf.Clamp01(a) * 255f + 0.5f);
            return (byte)(ai > 255 ? 255 : ai);
        }

        private void AddFillVertex(float wx, float wz, float uvScaleX, float uvScaleZ, Color32 baseCol, byte alpha)
        {
            float wy = SampleLiftedTerrainHeightOffThread(wx, wz);
            _bgFillVerts.Add(new Vector3(wx, wy, wz));
            _bgFillUVs.Add(new Vector2(wx * uvScaleX, wz * uvScaleZ));
            _bgFillColors.Add(new Color32(baseCol.r, baseCol.g, baseCol.b, alpha));
        }

        private long QuantizeXZKey(float x, float z)
        {
            int ix = (int)((x - _playBounds.min.x) * 25f + 0.5f);
            int iz = (int)((z - _playBounds.min.z) * 25f + 0.5f);
            return (((long)ix) << 32) | (uint)iz;
        }

        private void ChainSegmentsIntoPolylinesOffThread(eContourLayer layer, Color32 tickColor)
        {
            int segCount = _rawSegments.Count;
            if (segCount == 0)
                return;

            if (_segVisited.Length < segCount)
                _segVisited = new bool[Mathf.NextPowerOfTwo(segCount)];
            Array.Clear(_segVisited, 0, segCount);

            _firstSegByKey.Clear();
            _extraSegIndices.Clear();
            _incomingKeys.Clear();

            for (int i = 0; i < segCount; i++)
            {
                RawContourSegment s = _rawSegments[i];
                _incomingKeys.Add(s.keyB);
                if (!_firstSegByKey.ContainsKey(s.keyA))
                    _firstSegByKey[s.keyA] = i;
                else
                    _extraSegIndices.Add(i);
            }

            for (int i = 0; i < segCount; i++)
            {
                if (_segVisited[i]) continue;
                if (!_incomingKeys.Contains(_rawSegments[i].keyA))
                {
                    WalkAndEmitPolyline(i, layer, tickColor);
                }
            }

            for (int i = 0; i < segCount; i++)
            {
                if (!_segVisited[i])
                {
                    WalkAndEmitPolyline(i, layer, tickColor);
                }
            }
        }

        private void WalkAndEmitPolyline(int startSegIdx, eContourLayer layer, Color32 tickColor)
        {
            _chainPtsA.Clear();
            RawContourSegment first = _rawSegments[startSegIdx];
            _segVisited[startSegIdx] = true;

            _chainPtsA.Add(first.a);
            _chainPtsA.Add(first.b);

            long startKey = first.keyA;
            long curKey = first.keyB;
            int safety = _rawSegments.Count + 2;

            while (curKey != startKey && safety-- > 0)
            {
                int nextIdx = -1;
                if (_firstSegByKey.TryGetValue(curKey, out int cand) && !_segVisited[cand])
                {
                    nextIdx = cand;
                }
                else
                {
                    for (int e = 0; e < _extraSegIndices.Count; e++)
                    {
                        int ei = _extraSegIndices[e];
                        if (!_segVisited[ei] && _rawSegments[ei].keyA == curKey)
                        {
                            nextIdx = ei;
                            break;
                        }
                    }
                }

                if (nextIdx < 0)
                    break;

                _segVisited[nextIdx] = true;
                RawContourSegment nxt = _rawSegments[nextIdx];
                _chainPtsA.Add(nxt.b);
                curKey = nxt.keyB;
            }

            bool isLoop = (curKey == startKey) && _chainPtsA.Count >= 5;
            if (isLoop)
            {
                _chainPtsA.RemoveAt(_chainPtsA.Count - 1);
            }

            _chainPtsB.Clear();
            float totalLen = 0f;
            for (int i = 0; i < _chainPtsA.Count; i++)
            {
                Vector3 pt = _chainPtsA[i];
                if (_chainPtsB.Count == 0)
                {
                    _chainPtsB.Add(pt);
                }
                else
                {
                    Vector3 prev = _chainPtsB[_chainPtsB.Count - 1];
                    float dx = pt.x - prev.x;
                    float dz = pt.z - prev.z;
                    float dSq = dx * dx + dz * dz;
                    if (dSq >= 0.75f)
                    {
                        totalLen += Mathf.Sqrt(dSq);
                        _chainPtsB.Add(pt);
                    }
                }
            }

            if (isLoop && _chainPtsB.Count >= 3)
            {
                Vector3 firstPt = _chainPtsB[0];
                Vector3 lastPt = _chainPtsB[_chainPtsB.Count - 1];
                float dx = firstPt.x - lastPt.x;
                float dz = firstPt.z - lastPt.z;
                float dSq = dx * dx + dz * dz;
                if (dSq < 0.75f)
                    _chainPtsB.RemoveAt(_chainPtsB.Count - 1);
                else
                    totalLen += Mathf.Sqrt(dSq);
            }

            int cnt = _chainPtsB.Count;
            if (cnt < (isLoop ? 4 : 3) || totalLen < 42f)
                return;

            SmoothPolylinePass(_chainPtsB, _chainPtsA, isLoop);
            SmoothPolylinePass(_chainPtsA, _chainPtsB, isLoop);

            int finalCount = _chainPtsB.Count;
            if (_bgContourPointCursor + finalCount > MaxContourPoints)
                return;

            int startOff = _bgContourPointCursor;
            for (int i = 0; i < finalCount; i++)
            {
                Vector3 p = _chainPtsB[i];
                p.y = SampleLiftedTerrainHeightOffThread(p.x, p.z) + 0.35f;
                _contourPointsNative[startOff + i] = p;
            }
            _bgContourPointCursor += finalCount;

            _bgPolylines.Add(new ContourPolylineDesc
            {
                layer = layer,
                isLoop = isLoop,
                startOffset = startOff,
                pointCount = finalCount
            });

            // Emit Cold War NATO inward tick marks (hachures) every ~64m pointing strictly into the s >= T zone!
            if (_bgJobEmitInwardTicks && layer != eContourLayer.EnemySightlineOrange)
            {
                EmitInwardHachureTicksOffThread(_chainPtsB, isLoop, tickColor);
            }
        }

        private void EmitInwardHachureTicksOffThread(List<Vector3> pts, bool isLoop, Color32 tickCol)
        {
            int n = pts.Count;
            if (n < 3)
                return;

            const float tickSpacing = 44f;
            float tickLength = 22.0f * Mathf.Clamp(_bgJobTickWidthScale, 0.75f, 1.6f);
            float baseHalfW = 1.65f * Mathf.Clamp(_bgJobTickWidthScale, 0.65f, 1.6f);
            float tipHalfW = baseHalfW * 0.55f;

            float accum = tickSpacing * 0.5f;
            int segLimit = isLoop ? n : (n - 1);

            for (int i = 0; i < segLimit; i++)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[(i + 1) % n];
                float dx = b.x - a.x;
                float dz = b.z - a.z;
                float segLen = Mathf.Sqrt(dx * dx + dz * dz);
                if (segLen < 0.5f)
                    continue;

                float tx = dx / segLen;
                float tz = dz / segLen;
                // Right-hand perpendicular (tz, -tx) points strictly into the s >= T zone interior!
                float inX = tz;
                float inZ = -tx;

                float cursor = tickSpacing - accum;
                while (cursor <= segLen)
                {
                    float t = cursor / segLen;
                    float bx = a.x + dx * t;
                    float bz = a.z + dz * t;
                    float spotFade = ComputeSpotlightFadeOffThread(bx, bz);
                    if (spotFade > 0.08f)
                    {
                        float ex = bx + inX * tickLength;
                        float ez = bz + inZ * tickLength;

                        byte baseA = (byte)Mathf.Clamp((int)(255f * spotFade), 0, 255);
                        byte tipA = (byte)Mathf.Clamp((int)(205f * spotFade), 0, 255);

                        int vi = _bgFillVerts.Count;
                        AddTickVertex(bx - tx * baseHalfW, bz - tz * baseHalfW, tickCol, baseA);
                        AddTickVertex(bx + tx * baseHalfW, bz + tz * baseHalfW, tickCol, baseA);
                        AddTickVertex(ex - tx * tipHalfW, ez - tz * tipHalfW, tickCol, tipA);
                        AddTickVertex(ex + tx * tipHalfW, ez + tz * tipHalfW, tickCol, tipA);

                        _bgTickTris.Add(vi);
                        _bgTickTris.Add(vi + 2);
                        _bgTickTris.Add(vi + 1);

                        _bgTickTris.Add(vi + 1);
                        _bgTickTris.Add(vi + 2);
                        _bgTickTris.Add(vi + 3);
                    }
                    cursor += tickSpacing;
                }
                accum = segLen - (cursor - tickSpacing);
            }
        }

        private void AddTickVertex(float wx, float wz, Color32 col, byte alpha)
        {
            float wy = SampleLiftedTerrainHeightOffThread(wx, wz) + 0.30f;
            _bgFillVerts.Add(new Vector3(wx, wy, wz));
            _bgFillUVs.Add(Vector2.zero);
            _bgFillColors.Add(new Color32(col.r, col.g, col.b, alpha));
        }

        private static void SmoothPolylinePass(List<Vector3> src, List<Vector3> dst, bool isLoop)
        {
            dst.Clear();
            int n = src.Count;
            for (int i = 0; i < n; i++)
            {
                if (!isLoop && (i == 0 || i == n - 1))
                {
                    dst.Add(src[i]);
                    continue;
                }

                Vector3 pm = src[i == 0 ? n - 1 : i - 1];
                Vector3 pc = src[i];
                Vector3 pp = src[i == n - 1 ? 0 : i + 1];
                dst.Add(new Vector3(
                    0.22f * pm.x + 0.56f * pc.x + 0.22f * pp.x,
                    pc.y,
                    0.22f * pm.z + 0.56f * pc.z + 0.22f * pp.z));
            }
        }

        private void CommitGeometryToUnityMainThread()
        {
            if (_fillMesh == null)
                return;

            _fillMesh.SetTriangles((int[])null, 0, calculateBounds: false);
            _fillMesh.SetTriangles((int[])null, 1, calculateBounds: false);
            _fillMesh.SetTriangles((int[])null, 2, calculateBounds: false);

            if (_bgFillVerts.Count > 0)
            {
                _fillMesh.SetVertices(_bgFillVerts);
                _fillMesh.SetUVs(0, _bgFillUVs);
                _fillMesh.SetColors(_bgFillColors);
                _fillMesh.SetTriangles(_bgSolidTris, 0, calculateBounds: false);
                _fillMesh.SetTriangles(_bgHatchTris, 1, calculateBounds: false);
                _fillMesh.SetTriangles(_bgTickTris, 2, calculateBounds: false);
            }
            else
            {
                _fillMesh.Clear();
                _fillMesh.subMeshCount = 3;
            }

            int polyCount = _bgPolylines.Count;
            EnsureLinePoolCapacity(polyCount);

            _activeLineLayers.Clear();
            for (int i = 0; i < polyCount; i++)
            {
                ContourPolylineDesc desc = _bgPolylines[i];
                LineRenderer lr = _linePool[i];
                lr.loop = desc.isLoop;
                lr.positionCount = desc.pointCount;
                lr.SetPositions(new NativeSlice<Vector3>(_contourPointsNative, desc.startOffset, desc.pointCount));
                lr.gameObject.SetActive(true);
                _activeLineLayers.Add(desc.layer);
            }

            for (int i = polyCount; i < _linePool.Count; i++)
            {
                if (_linePool[i].gameObject.activeSelf)
                    _linePool[i].gameObject.SetActive(false);
            }

            _activeLineCount = polyCount;
            ApplyLiveMaterialAndLineProperties(forceWidthUpdate: true);
        }

        private void EnsureLinePoolCapacity(int needed)
        {
            while (_linePool.Count < needed)
            {
                int idx = _linePool.Count;
                var go = new GameObject($"Mod_ContourLine_{idx}");
                go.transform.SetParent(_lineContainer, false);
                if (gameObject.layer >= 0) go.layer = gameObject.layer;

                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.alignment = LineAlignment.View;
                lr.textureMode = LineTextureMode.Stretch;
                lr.numCornerVertices = 2;
                lr.numCapVertices = 2;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.lightProbeUsage = LightProbeUsage.Off;
                lr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                lr.sharedMaterial = _lineSolidMaterial;
                lr.startWidth = 1f;
                lr.endWidth = 1f;

                go.SetActive(false);
                _linePool.Add(lr);
            }
        }

        // ========================================================================================================
        // IN-GAME TACTICAL OVERLAY HUD BADGE + LIVE CUSTOMIZATION OPTIONS PANEL
        // ========================================================================================================

        private void UpdateOptionsRaycastShield(bool active, Rect imguiRect)
        {
            if (!active)
            {
                if (_shieldCanvasGo != null && _shieldCanvasGo.activeSelf)
                    _shieldCanvasGo.SetActive(false);
                return;
            }

            if (_shieldCanvasGo == null)
            {
                _shieldCanvasGo = new GameObject("Mod_OptionsRaycastShieldCanvas");
                DontDestroyOnLoad(_shieldCanvasGo);
                var canvas = _shieldCanvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 30000;
                _shieldCanvasGo.AddComponent<GraphicRaycaster>();

                var panelGo = new GameObject("ShieldRect", typeof(RectTransform), typeof(Image));
                panelGo.transform.SetParent(_shieldCanvasGo.transform, false);
                _shieldPanelRect = panelGo.GetComponent<RectTransform>();
                _shieldPanelRect.anchorMin = Vector2.zero;
                _shieldPanelRect.anchorMax = Vector2.zero;
                _shieldPanelRect.pivot = new Vector2(0f, 1f);

                var img = panelGo.GetComponent<Image>();
                img.color = new Color(0f, 0f, 0f, 0.003f);
                img.raycastTarget = true;
            }

            if (!_shieldCanvasGo.activeSelf)
                _shieldCanvasGo.SetActive(true);

            _shieldPanelRect.anchoredPosition = new Vector2(imguiRect.x, Screen.height - imguiRect.y);
            _shieldPanelRect.sizeDelta = new Vector2(imguiRect.width, imguiRect.height);
        }

        private void OnGUI()
        {
            if (!GameQueries.isInScene || !TacticalEventBus.IsMainHudVisible()
                || (InputStateController.active != null && InputStateController.active.isInputDisabled))
            {
                UpdateOptionsRaycastShield(false, default);
                return;
            }

            if (CurrentMode == eTacticalOverlayMode.Off && !_showOptionsPanel)
            {
                UpdateOptionsRaycastShield(false, default);
                return;
            }

            float uiScale = TacticalUiScaler.GetScale();
            float vw = Screen.width / uiScale;
            float vh = Screen.height / uiScale;

            float fullW = 492f;
            float compactW = 374f;
            float rightMargin = 6f;
            int modDeckRows = Mathf.Clamp(ModColumnAligner.CurrentVisibleRowCount, 1, 3);
            float deckClearance = modDeckRows <= 1 ? 294f : (modDeckRows == 2 ? 352f : 412f);
            float bannerBottom = vh - deckClearance;

            Vector2 guiMouse = new Vector2(Input.mousePosition.x / uiScale, (Screen.height - Input.mousePosition.y) / uiScale);
            Rect hoverZone = new Rect(vw - fullW - rightMargin - 4f, bannerBottom - 44f, fullW + 8f, 48f);
            _isBannerHovered = hoverZone.Contains(guiMouse);

            if (!_showOptionsPanel && !_isBannerHovered && Event.current.type != EventType.Repaint)
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out uiScale, out vw, out vh);
            try
            {
                EnsureHUDStyles();

                KeyCode curKey = Plugin.VisionOverlayHotkey != null ? Plugin.VisionOverlayHotkey.Value : KeyCode.U;
                if (curKey != _cachedBannerKey || _cachedTitleCombined == null)
                {
                    _cachedBannerKey = curKey;
                    string keyName = curKey.ToString();
                    _cachedTitleBlind = $"[{keyName}]  RECON SIGHT-FRONTIER & BLIND SPOTS";
                    _cachedTitleKill = $"[{keyName}]  SPOTTED ENEMY KILL-ZONES";
                    _cachedTitleCombined = $"[{keyName}]  NATO TACTICAL MAP  (COMBINED)";
                }

                if (_showOptionsPanel)
                {
                    DrawOptionsPanel(bannerBottom, rightMargin, vw, vh, uiScale);
                }
                else if (CurrentMode != eTacticalOverlayMode.Off)
                {
                    string title;
                    string legend;
                    switch (CurrentMode)
                    {
                        case eTacticalOverlayMode.FriendlyBlindSpots:
                            title = _cachedTitleBlind;
                            legend = LegendBlind;
                            break;
                        case eTacticalOverlayMode.EnemyKillZones:
                            title = _cachedTitleKill;
                            legend = LegendKill;
                            break;
                        default:
                            title = _cachedTitleCombined;
                            legend = LegendCombined;
                            break;
                    }

                    if (_lastHeloThreatMode && (CurrentMode == eTacticalOverlayMode.EnemyKillZones || CurrentMode == eTacticalOverlayMode.Combined))
                    {
                        title = string.Concat(title, "   <color=#7CE0FF>[HELO AA]</color>");
                    }
                    if (_isPeekingHold)
                    {
                        title = string.Concat(title, "   <color=#CFD6E0>[PEEK]</color>");
                    }

                    bool showExpanded = (Time.unscaledTime - _modeSwitchUnscaledTime < 4.5f) || _isBannerHovered;
                    float w = showExpanded ? fullW : compactW;
                    float h = showExpanded ? 38f : 23f;
                    float x = vw - w - rightMargin;
                    float bannerY = bannerBottom - h;

                    GUI.DrawTexture(new Rect(x, bannerY, w, h), _bannerBgTex);
                    GUI.DrawTexture(new Rect(x, bannerY, w, 2f), _bannerGoldTex);
                    GUI.DrawTexture(new Rect(x, bannerY + h - 1f, w, 1f), _bannerGoldTex);
                    GUI.DrawTexture(new Rect(x, bannerY, 1f, h), _bannerGoldTex);
                    GUI.DrawTexture(new Rect(x + w - 1f, bannerY, 1f, h), _bannerGoldTex);

                    float titleW = showExpanded ? (w - 84f) : w;
                    GUI.Label(new Rect(x + (showExpanded ? 6f : 0f), bannerY + 2f, titleW, 18f), title, _titleStyle);
                    if (showExpanded)
                    {
                        GUI.Label(new Rect(x + 4f, bannerY + 19f, w - 8f, 17f), legend, _subStyle);
                        Rect gearBtnRect = new Rect(x + w - 78f, bannerY + 3f, 72f, 16f);
                        if (GUI.Button(gearBtnRect, "⚙ Options", _bannerBtnStyle))
                        {
                            ToggleOptionsPanel();
                        }
                    }
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private static KeyCode PollPressedRebindKey()
        {
            for (int k = (int)KeyCode.A; k <= (int)KeyCode.Z; k++)
                if (Input.GetKeyDown((KeyCode)k)) return (KeyCode)k;
            for (int k = (int)KeyCode.Alpha0; k <= (int)KeyCode.Alpha9; k++)
                if (Input.GetKeyDown((KeyCode)k)) return (KeyCode)k;
            for (int k = (int)KeyCode.F1; k <= (int)KeyCode.F12; k++)
                if (Input.GetKeyDown((KeyCode)k)) return (KeyCode)k;
            KeyCode[] extras =
            {
                KeyCode.LeftBracket, KeyCode.RightBracket, KeyCode.Backslash, KeyCode.BackQuote,
                KeyCode.Minus, KeyCode.Equals, KeyCode.Semicolon, KeyCode.Quote,
                KeyCode.Comma, KeyCode.Period, KeyCode.Slash, KeyCode.Tab, KeyCode.Insert,
                KeyCode.Home, KeyCode.End, KeyCode.PageUp, KeyCode.PageDown,
                KeyCode.Keypad0, KeyCode.Keypad1, KeyCode.Keypad2, KeyCode.Keypad3, KeyCode.Keypad4,
                KeyCode.Keypad5, KeyCode.Keypad6, KeyCode.Keypad7, KeyCode.Keypad8, KeyCode.Keypad9,
                KeyCode.KeypadPlus, KeyCode.KeypadMinus, KeyCode.KeypadMultiply, KeyCode.KeypadDivide
            };
            for (int i = 0; i < extras.Length; i++)
                if (Input.GetKeyDown(extras[i])) return extras[i];
            return KeyCode.None;
        }

        private static void ApplyCapturedKeybind(int idx, KeyCode newKey)
        {
            if (idx < 0 || idx >= ModKeybindRegistry.Entries.Length)
                return;
            var entry = ModKeybindRegistry.Entries[idx].GetEntry?.Invoke();
            if (entry != null)
            {
                entry.Value = newKey;
                Plugin.SaveConfig();
                NativeControlsSettingsInjector.SyncAllTabsFromConfig();
            }
        }

        private void DrawOptionsPanel(float bottomAnchorY, float rightMargin, float vw, float vh, float uiScale)
        {
            const float panelW = 492f;
            const float panelH = 344f;
            float topY = Mathf.Max(8f, Mathf.Min(bottomAnchorY - panelH, vh - panelH - 12f));
            float px = Mathf.Max(8f, vw - panelW - rightMargin);
            Rect panelRect = new Rect(px, topY, panelW, panelH);

            UpdateOptionsRaycastShield(true, new Rect(panelRect.x * uiScale, panelRect.y * uiScale, panelRect.width * uiScale, panelRect.height * uiScale));

            GUI.DrawTexture(panelRect, _panelBgTex);
            GUI.DrawTexture(new Rect(px, topY, panelW, 2f), _bannerGoldTex);
            GUI.DrawTexture(new Rect(px, topY + panelH - 1f, panelW, 1f), _bannerGoldTex);
            GUI.DrawTexture(new Rect(px, topY, 1f, panelH), _bannerGoldTex);
            GUI.DrawTexture(new Rect(px + panelW - 1f, topY, 1f, panelH), _bannerGoldTex);

            float cx = px + 12f;
            float cw = panelW - 24f;
            float cy = topY + 6f;

            KeyCode optKey = Plugin.VisionOverlayOptionsHotkey != null ? Plugin.VisionOverlayOptionsHotkey.Value : KeyCode.F8;
            GUI.Label(new Rect(cx, cy, cw - 34f, 19f), $"REGIMENTS TACTICAL ORDERS   <size=10><color=#9AA3B0>({optKey} / Shift+{_cachedBannerKey})</color></size>", _optHeaderStyle);
            if (GUI.Button(new Rect(px + panelW - 28f, cy - 1f, 20f, 18f), "✕", _optBtnStyle))
            {
                _listeningKeybindIndex = -1;
                ToggleOptionsPanel();
                return;
            }
            cy += 22f;

            // Clean 3-Tab Switcher: [Visuals]  [Tactical Features]  [Keybinds]
            string[] tabLabels = { "Visuals & Overlay", "Tactical Features", "Keybinds (Modifiable)" };
            float tabW = (cw - 8f) / 3f;
            for (int t = 0; t < 3; t++)
            {
                if (GUI.Button(new Rect(cx + t * (tabW + 4f), cy, tabW, 21f), tabLabels[t], _optionsTabIndex == t ? _optBtnActiveStyle : _optBtnStyle))
                {
                    if (_optionsTabIndex != t)
                    {
                        _optionsTabIndex = t;
                        _listeningKeybindIndex = -1;
                    }
                }
            }
            cy += 25f;

            GUI.DrawTexture(new Rect(cx, cy, cw, 1f), _btnNormalTex);
            cy += 5f;

            bool changed = false;

            if (_optionsTabIndex == 0)
            {
                // TAB 0: VISUALS & OVERLAY
                GUI.Label(new Rect(cx, cy, 84f, 19f), "Active Mode", _optSectionStyle);
                string[] modeLabels = { "Off", "Blind Spots", "Kill-Zones", "Combined" };
                float modeBtnW = (cw - 88f - 12f) / 4f;
                for (int m = 0; m < 4; m++)
                {
                    bool isCur = (int)CurrentMode == m;
                    if (GUI.Button(new Rect(cx + 88f + m * (modeBtnW + 4f), cy, modeBtnW, 20f), modeLabels[m], isCur ? _optBtnActiveStyle : _optBtnStyle))
                    {
                        _isPeekingHold = false;
                        SetMode((eTacticalOverlayMode)m);
                    }
                }
                cy += 23f;

                GUI.Label(new Rect(cx, cy, 84f, 19f), "Quick Style", _optSectionStyle);
                float pBtnW = (cw - 88f - 12f) / 4f;
                if (GUI.Button(new Rect(cx + 88f + 0 * (pBtnW + 4f), cy, pBtnW, 20f), "Subtle", _optBtnStyle)) ApplyQuickVisualPreset(0);
                if (GUI.Button(new Rect(cx + 88f + 1 * (pBtnW + 4f), cy, pBtnW, 20f), "Bold NATO", _optBtnStyle)) ApplyQuickVisualPreset(1);
                if (GUI.Button(new Rect(cx + 88f + 2 * (pBtnW + 4f), cy, pBtnW, 20f), "Lines+Ticks", _optBtnStyle)) ApplyQuickVisualPreset(2);
                if (GUI.Button(new Rect(cx + 88f + 3 * (pBtnW + 4f), cy, pBtnW, 20f), "Soft Wash", _optBtnStyle)) ApplyQuickVisualPreset(3);
                cy += 24f;

                GUI.DrawTexture(new Rect(cx, cy, cw, 1f), _btnNormalTex);
                cy += 5f;

                float thick = DrawOptionSlider(cx, ref cy, cw, "Line Thickness", Plugin.OverlayLineThickness.Value, 0.25f, 2.50f, $"{Plugin.OverlayLineThickness.Value:F2}x");
                if (!Mathf.Approximately(thick, Plugin.OverlayLineThickness.Value)) { Plugin.OverlayLineThickness.Value = thick; changed = true; }

                float lineOp = DrawOptionSlider(cx, ref cy, cw, "Line Opacity", Plugin.OverlayLineOpacity.Value, 0.10f, 1.00f, $"{Mathf.RoundToInt(Plugin.OverlayLineOpacity.Value * 100f)}%");
                if (!Mathf.Approximately(lineOp, Plugin.OverlayLineOpacity.Value)) { Plugin.OverlayLineOpacity.Value = lineOp; changed = true; }

                float bright = DrawOptionSlider(cx, ref cy, cw, "Color Brightness", Plugin.OverlayColorBrightness.Value, 0.35f, 1.00f, $"{Mathf.RoundToInt(Plugin.OverlayColorBrightness.Value * 100f)}%");
                if (!Mathf.Approximately(bright, Plugin.OverlayColorBrightness.Value)) { Plugin.OverlayColorBrightness.Value = bright; changed = true; }

                float fillOp = DrawOptionSlider(cx, ref cy, cw, "Hatch & Fill Opacity", Plugin.OverlayFillOpacity.Value, 0.00f, 1.20f, $"{Mathf.RoundToInt(Plugin.OverlayFillOpacity.Value * 100f)}%");
                if (!Mathf.Approximately(fillOp, Plugin.OverlayFillOpacity.Value)) { Plugin.OverlayFillOpacity.Value = fillOp; changed = true; }

                float blindOp = DrawOptionSlider(cx, ref cy, cw, "Blind-Spot Shade", Plugin.OverlayBlindShadeOpacity.Value, 0.00f, 1.20f, $"{Mathf.RoundToInt(Plugin.OverlayBlindShadeOpacity.Value * 100f)}%");
                if (!Mathf.Approximately(blindOp, Plugin.OverlayBlindShadeOpacity.Value)) { Plugin.OverlayBlindShadeOpacity.Value = blindOp; changed = true; }

                float spacing = DrawOptionSlider(cx, ref cy, cw, "Hatch Line Spacing", Plugin.OverlayHatchSpacing.Value, 14f, 48f, $"{Mathf.RoundToInt(Plugin.OverlayHatchSpacing.Value)}m");
                if (!Mathf.Approximately(spacing, Plugin.OverlayHatchSpacing.Value)) { Plugin.OverlayHatchSpacing.Value = Mathf.Round(spacing); changed = true; }

                float spotRad = DrawOptionSlider(cx, ref cy, cw, "Spotlight Radius", Plugin.OverlaySpotlightRadius.Value, 900f, 3600f, Plugin.OverlayCameraSpotlight.Value ? $"{Mathf.RoundToInt(Plugin.OverlaySpotlightRadius.Value)}m" : "OFF");
                if (!Mathf.Approximately(spotRad, Plugin.OverlaySpotlightRadius.Value)) { Plugin.OverlaySpotlightRadius.Value = Mathf.Round(spotRad / 25f) * 25f; changed = true; }

                cy += 3f;
                GUI.DrawTexture(new Rect(cx, cy, cw, 1f), _btnNormalTex);
                cy += 5f;

                float qtrW = (cw - 12f) / 4f;
                if (DrawTogglePill(new Rect(cx + 0 * (qtrW + 4f), cy, qtrW, 21f), "Blue LOS", Plugin.OverlayShowSightFrontier.Value)) { Plugin.OverlayShowSightFrontier.Value = !Plugin.OverlayShowSightFrontier.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + 1 * (qtrW + 4f), cy, qtrW, 21f), "Amber Cover", Plugin.OverlayShowStealthCover.Value)) { Plugin.OverlayShowStealthCover.Value = !Plugin.OverlayShowStealthCover.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + 2 * (qtrW + 4f), cy, qtrW, 21f), "Red Kill", Plugin.OverlayShowEnemyKillZones.Value)) { Plugin.OverlayShowEnemyKillZones.Value = !Plugin.OverlayShowEnemyKillZones.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + 3 * (qtrW + 4f), cy, qtrW, 21f), "Selected Only", Plugin.OverlaySelectedPlatoonsOnly.Value))
                {
                    Plugin.OverlaySelectedPlatoonsOnly.Value = !Plugin.OverlaySelectedPlatoonsOnly.Value;
                    _forceFullRebuildNext = true;
                    _forceGeometryReextractNext = true;
                    changed = true;
                }
                cy += 25f;

                GUI.Label(new Rect(cx, cy, 84f, 19f), "Perf. Preset", _optSectionStyle);
                string[] qLabels = { $"Auto ({_resolvedPreset})", "Low", "Med", "High", "Ultra" };
                float qBtnW = (cw - 88f - 16f) / 5f;
                for (int q = 0; q < 5; q++)
                {
                    bool isCur = (int)Plugin.OverlayQuality.Value == q;
                    if (GUI.Button(new Rect(cx + 88f + q * (qBtnW + 4f), cy, qBtnW, 20f), qLabels[q], isCur ? _optBtnActiveStyle : _optBtnStyle))
                    {
                        Plugin.OverlayQuality.Value = (eOverlayQualityPreset)q;
                        ApplyQualityPresetIfNeeded(force: true);
                        if (CurrentMode != eTacticalOverlayMode.Off)
                            SetMode(CurrentMode);
                        changed = true;
                    }
                }
                cy += 26f;

                GUI.Label(new Rect(cx, cy + 1f, cw - 110f, 18f), $"<color=#8E98A6>Hold [{_cachedBannerKey}] when Off = Peek  •  {_fieldRes}x{_fieldRes} Grid  •  0.4 MB VRAM</color>", _optLabelStyle);
                if (GUI.Button(new Rect(cx + cw - 106f, cy, 106f, 20f), "Reset Defaults", _optBtnStyle))
                {
                    ApplyQuickVisualPreset(0);
                    Plugin.OverlayCameraSpotlight.Value = true;
                    Plugin.OverlaySpotlightRadius.Value = 1850f;
                    Plugin.OverlayInwardTicks.Value = true;
                    Plugin.OverlayDashedSoftContours.Value = true;
                    Plugin.OverlayAutoDimInCombat.Value = false;
                    Plugin.OverlayHeloThreatContext.Value = true;
                    Plugin.ShowKeyholeCrestHelper.Value = true;
                    Plugin.HoldFireDuringScoot.Value = true;
                    Plugin.ShowActiveOrderHUD.Value = true;
                    Plugin.OverlayZoomAdaptiveLines.Value = true;
                    Plugin.OverlaySelectedPlatoonsOnly.Value = false;
                    Plugin.OverlayShowSightFrontier.Value = true;
                    Plugin.OverlayShowStealthCover.Value = true;
                    Plugin.OverlayShowEnemyKillZones.Value = true;
                    Plugin.OverlayShowEnemySightlines.Value = true;
                    Plugin.EnableCrisisAlerts.Value = true;
                    Plugin.EnableAmbushAutoSlow.Value = false;
                    Plugin.EnableEnemyThreatInspector.Value = true;
                    Plugin.DefaultArtilleryFireAndDisplace.Value = true;
                    Plugin.AutoReturnAfterRefit.Value = false;
                    Plugin.IncludeQuarterSpeed.Value = false;
                    Plugin.EnableAcousticBearingCones.Value = true;
                    Plugin.EnableTotSync.Value = true;
                    if (Plugin.EnableConvoySpacing != null) Plugin.EnableConvoySpacing.Value = true;
                    if (Plugin.BacklightSnapEnabled != null) Plugin.BacklightSnapEnabled.Value = true;
                    if (Plugin.AaAmbushEngageFraction != null) Plugin.AaAmbushEngageFraction.Value = 0.78f;
                    TacticalTimeController.SyncActivePanelIfPresent();
                    changed = true;
                }
            }
            else if (_optionsTabIndex == 1)
            {
                // TAB 1: TACTICAL FEATURES (9x2 toggle grid + AA Ambush WEZ slider)
                float halfW = (cw - 6f) * 0.5f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Camera Spotlight (No Horizon Glow)", Plugin.OverlayCameraSpotlight.Value)) { Plugin.OverlayCameraSpotlight.Value = !Plugin.OverlayCameraSpotlight.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Auto-Dim Until Plotting Order", Plugin.OverlayAutoDimInCombat.Value)) { Plugin.OverlayAutoDimInCombat.Value = !Plugin.OverlayAutoDimInCombat.Value; changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "NATO Inward Tick Marks", Plugin.OverlayInwardTicks.Value)) { Plugin.OverlayInwardTicks.Value = !Plugin.OverlayInwardTicks.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Dashed Soft / Solid Hard Lines", Plugin.OverlayDashedSoftContours.Value)) { Plugin.OverlayDashedSoftContours.Value = !Plugin.OverlayDashedSoftContours.Value; changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Auto-Thin Lines on Close Zoom", Plugin.OverlayZoomAdaptiveLines.Value)) { Plugin.OverlayZoomAdaptiveLines.Value = !Plugin.OverlayZoomAdaptiveLines.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Helo Selection -> AA Threats", Plugin.OverlayHeloThreatContext.Value)) { Plugin.OverlayHeloThreatContext.Value = !Plugin.OverlayHeloThreatContext.Value; _forceFullRebuildNext = true; _forceGeometryReextractNext = true; changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Firing Crest Helper (Alt=Snap)", Plugin.ShowKeyholeCrestHelper.Value)) { Plugin.ShowKeyholeCrestHelper.Value = !Plugin.ShowKeyholeCrestHelper.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Silent Scoot + Order HUD", Plugin.HoldFireDuringScoot.Value)) { bool next = !Plugin.HoldFireDuringScoot.Value; Plugin.HoldFireDuringScoot.Value = next; Plugin.ShowActiveOrderHUD.Value = next; changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Crisis Alert Pills (` = Jump)", Plugin.EnableCrisisAlerts.Value)) { Plugin.EnableCrisisAlerts.Value = !Plugin.EnableCrisisAlerts.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Ambush Auto-Slow ([/] Speed)", Plugin.EnableAmbushAutoSlow.Value)) { Plugin.EnableAmbushAutoSlow.Value = !Plugin.EnableAmbushAutoSlow.Value; changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Enemy Click/Alt Threat Rings", Plugin.EnableEnemyThreatInspector.Value)) { Plugin.EnableEnemyThreatInspector.Value = !Plugin.EnableEnemyThreatInspector.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Arty Auto Fire & Displace", Plugin.DefaultArtilleryFireAndDisplace.Value)) { Plugin.DefaultArtilleryFireAndDisplace.Value = !Plugin.DefaultArtilleryFireAndDisplace.Value; changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Refit Auto-Return (K = Supply)", Plugin.AutoReturnAfterRefit.Value)) { Plugin.AutoReturnAfterRefit.Value = !Plugin.AutoReturnAfterRefit.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Include 0.25x Ultra-SlowMo", Plugin.IncludeQuarterSpeed.Value)) { Plugin.IncludeQuarterSpeed.Value = !Plugin.IncludeQuarterSpeed.Value; TacticalTimeController.SyncActivePanelIfPresent(); changed = true; }
                cy += 25f;

                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "Counter-Battery & ATGM Cones", Plugin.EnableAcousticBearingCones.Value)) { Plugin.EnableAcousticBearingCones.Value = !Plugin.EnableAcousticBearingCones.Value; changed = true; }
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "TOT Assault Sync (L / Alt)", Plugin.EnableTotSync.Value)) { Plugin.EnableTotSync.Value = !Plugin.EnableTotSync.Value; changed = true; }
                cy += 25f;

                bool convoyOn = Plugin.EnableConvoySpacing == null || Plugin.EnableConvoySpacing.Value;
                if (DrawTogglePill(new Rect(cx, cy, halfW, 22f), "300m Convoy & Scatter (;)", convoyOn))
                {
                    if (Plugin.EnableConvoySpacing != null) Plugin.EnableConvoySpacing.Value = !convoyOn;
                    changed = true;
                }
                bool backlightOn = Plugin.BacklightSnapEnabled == null || Plugin.BacklightSnapEnabled.Value;
                if (DrawTogglePill(new Rect(cx + halfW + 6f, cy, halfW, 22f), "Backlight Flare Aim-Snap (M)", backlightOn))
                {
                    NightIllumDirector.EnsureInstance().BacklightSnapEnabled = !backlightOn;
                    changed = true;
                }
                cy += 26f;

                GUI.DrawTexture(new Rect(cx, cy, cw, 1f), _btnNormalTex);
                cy += 5f;

                float curAaFrac = Plugin.AaAmbushEngageFraction != null
                    ? Mathf.Clamp(Plugin.AaAmbushEngageFraction.Value, 0.60f, 0.92f)
                    : 0.78f;
                float nextAaFrac = DrawOptionSlider(
                    cx,
                    ref cy,
                    cw,
                    "AA Ambush Engage %",
                    curAaFrac,
                    0.60f,
                    0.92f,
                    $"{Mathf.RoundToInt(curAaFrac * 100f)}%");
                float snappedAaFrac = Mathf.Clamp(Mathf.Round(nextAaFrac * 100f) * 0.01f, 0.60f, 0.92f);
                if (Plugin.AaAmbushEngageFraction != null && !Mathf.Approximately(snappedAaFrac, Plugin.AaAmbushEngageFraction.Value))
                {
                    Plugin.AaAmbushEngageFraction.Value = snappedAaFrac;
                    changed = true;
                }

                cy += 4f;
                GUI.Label(new Rect(cx, cy, cw, 19f), "<color=#9AA3B0>Tip: N = Air-Assault NOE  •  Y on Dedicated AA = AA Ambush WEZ  •  ; = 300m Convoy.</color>", _optLabelStyle);
            }
            else
            {
                // TAB 2: READABLE & LIVE-MODIFIABLE KEYBINDS (15 rows, also synced with Settings -> Controls!)
                var entries = ModKeybindRegistry.Entries;
                for (int i = 0; i < entries.Length; i++)
                {
                    var desc = entries[i];
                    var cfg = desc.GetEntry?.Invoke();
                    KeyCode curKey = cfg != null ? cfg.Value : desc.DefaultKey;
                    bool isListening = (_listeningKeybindIndex == i);

                    GUI.Label(new Rect(cx, cy, 198f, 16f), $"<b>{desc.DisplayName}</b>", _optLabelStyle);
                    GUI.Label(new Rect(cx + 200f, cy, 178f, 16f), desc.ShortDescription, _optDescStyle);

                    string btnText = isListening ? "<color=#7CE0FF>Press Key...</color>" : ModKeybindRegistry.FormatKeyCode(curKey);
                    if (GUI.Button(new Rect(cx + cw - 84f, cy, 84f, 15.5f), btnText, isListening ? _optBtnActiveStyle : _optBtnStyle))
                    {
                        _listeningKeybindIndex = isListening ? -1 : i;
                    }
                    cy += 16.6f;
                }

                cy += 3f;
                GUI.DrawTexture(new Rect(cx, cy, cw, 1f), _btnNormalTex);
                cy += 5f;

                string footerHint = _listeningKeybindIndex >= 0
                    ? "<color=#7CE0FF>Press any key to bind • Esc = Cancel • Backspace = Unbind</color>"
                    : "<color=#8E98A6>Also modifiable in Esc -> Settings -> Controls</color>";
                GUI.Label(new Rect(cx, cy + 1f, cw - 114f, 19f), footerHint, _optLabelStyle);

                if (GUI.Button(new Rect(cx + cw - 110f, cy, 110f, 20f), "Reset Keybinds", _optBtnStyle))
                {
                    _listeningKeybindIndex = -1;
                    ModKeybindRegistry.ResetAllToDefaults();
                    NativeControlsSettingsInjector.SyncAllTabsFromConfig();
                }
            }

            if (changed)
            {
                ApplyLiveMaterialAndLineProperties(forceWidthUpdate: true);
                _configSaveDebounceTime = Time.unscaledTime + 0.6f;
            }
        }

        private float DrawOptionSlider(float x, ref float y, float totalW, string label, float val, float min, float max, string valText)
        {
            GUI.Label(new Rect(x, y, 134f, 17f), label, _optLabelStyle);
            float sliderW = totalW - 140f - 52f;
            float res = GUI.HorizontalSlider(new Rect(x + 140f, y + 3f, sliderW, 13f), val, min, max);
            GUI.Label(new Rect(x + totalW - 48f, y, 48f, 17f), valText, _optValStyle);
            y += 18f;
            return res;
        }

        private bool DrawTogglePill(Rect r, string label, bool state)
        {
            string prefix = state ? "<color=#EEB75C>■</color> " : "<color=#67707D>□</color> ";
            return GUI.Button(r, prefix + label, state ? _optBtnActiveStyle : _optBtnStyle);
        }

        private void ApplyQuickVisualPreset(int presetIndex)
        {
            switch (presetIndex)
            {
                case 0: // Subtle Tactical (Default)
                    Plugin.OverlayStyle.Value = eOverlayVisualStyle.NatoTactical;
                    Plugin.OverlayLineThickness.Value = 0.85f;
                    Plugin.OverlayZoomAdaptiveLines.Value = true;
                    Plugin.OverlayLineOpacity.Value = 0.56f;
                    Plugin.OverlayColorBrightness.Value = 0.72f;
                    Plugin.OverlayFillOpacity.Value = 0.45f;
                    Plugin.OverlayBlindShadeOpacity.Value = 0.40f;
                    Plugin.OverlayHatchSpacing.Value = 26f;
                    Plugin.OverlayInwardTicks.Value = true;
                    break;

                case 1: // Bold NATO
                    Plugin.OverlayStyle.Value = eOverlayVisualStyle.NatoTactical;
                    Plugin.OverlayLineThickness.Value = 1.25f;
                    Plugin.OverlayZoomAdaptiveLines.Value = true;
                    Plugin.OverlayLineOpacity.Value = 0.82f;
                    Plugin.OverlayColorBrightness.Value = 0.88f;
                    Plugin.OverlayFillOpacity.Value = 0.78f;
                    Plugin.OverlayBlindShadeOpacity.Value = 0.65f;
                    Plugin.OverlayHatchSpacing.Value = 22f;
                    Plugin.OverlayInwardTicks.Value = true;
                    break;

                case 2: // Lines + NATO Ticks Only (0% interior fill, pure clean terrain!)
                    Plugin.OverlayStyle.Value = eOverlayVisualStyle.MinimalistContours;
                    Plugin.OverlayLineThickness.Value = 0.85f;
                    Plugin.OverlayZoomAdaptiveLines.Value = true;
                    Plugin.OverlayLineOpacity.Value = 0.68f;
                    Plugin.OverlayColorBrightness.Value = 0.76f;
                    Plugin.OverlayFillOpacity.Value = 0.0f;
                    Plugin.OverlayBlindShadeOpacity.Value = 0.0f;
                    Plugin.OverlayInwardTicks.Value = true;
                    break;

                case 3: // Soft Smooth Wash
                    Plugin.OverlayStyle.Value = eOverlayVisualStyle.WarnoSmooth;
                    Plugin.OverlayColorBrightness.Value = 0.75f;
                    Plugin.OverlayFillOpacity.Value = 0.65f;
                    Plugin.OverlayBlindShadeOpacity.Value = 0.60f;
                    Plugin.OverlayInwardTicks.Value = false;
                    break;
            }

            RebuildHatchTileTexture(Plugin.OverlayStyle.Value);
            _forceGeometryReextractNext = true;
            ApplyLiveMaterialAndLineProperties(forceWidthUpdate: true);
            _configSaveDebounceTime = Time.unscaledTime + 0.4f;
        }

        private static Texture2D MakeSolidTex(Color32 c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private void EnsureHUDStyles()
        {
            if (_bannerBgTex == null) _bannerBgTex = MakeSolidTex(new Color32(14, 16, 20, 224));
            if (_panelBgTex == null) _panelBgTex = MakeSolidTex(new Color32(13, 15, 19, 244));
            if (_bannerGoldTex == null) _bannerGoldTex = MakeSolidTex(new Color32(238, 183, 92, 230));
            if (_btnNormalTex == null) _btnNormalTex = MakeSolidTex(new Color32(34, 39, 48, 225));
            if (_btnHoverTex == null) _btnHoverTex = MakeSolidTex(new Color32(54, 61, 74, 240));
            if (_btnActiveTex == null) _btnActiveTex = MakeSolidTex(new Color32(76, 62, 34, 245));

            if (_titleStyle == null)
            {
                _titleStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 13,
                    fontStyle = FontStyle.Bold,
                    richText = true
                };
                _titleStyle.normal.textColor = new Color32(238, 183, 92, 255);
            }

            if (_subStyle == null)
            {
                _subStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    richText = true
                };
                _subStyle.normal.textColor = new Color32(215, 220, 228, 240);
            }

            if (_optHeaderStyle == null)
            {
                _optHeaderStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 13,
                    fontStyle = FontStyle.Bold,
                    richText = true
                };
                _optHeaderStyle.normal.textColor = new Color32(238, 183, 92, 255);
            }

            if (_optSectionStyle == null)
            {
                _optSectionStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 11,
                    fontStyle = FontStyle.Bold
                };
                _optSectionStyle.normal.textColor = new Color32(218, 192, 138, 255);
            }

            if (_optLabelStyle == null)
            {
                _optLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 11,
                    richText = true
                };
                _optLabelStyle.normal.textColor = new Color32(212, 218, 226, 255);
            }

            if (_optDescStyle == null)
            {
                _optDescStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 10,
                    wordWrap = false,
                    clipping = TextClipping.Clip
                };
                _optDescStyle.normal.textColor = new Color32(142, 152, 166, 255);
            }

            if (_optValStyle == null)
            {
                _optValStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleRight,
                    fontSize = 11,
                    fontStyle = FontStyle.Bold
                };
                _optValStyle.normal.textColor = new Color32(238, 183, 92, 255);
            }

            if (_optBtnStyle == null)
            {
                _optBtnStyle = new GUIStyle(GUI.skin.button)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 10,
                    richText = true,
                    padding = new RectOffset(3, 3, 2, 2)
                };
                _optBtnStyle.normal.background = _btnNormalTex;
                _optBtnStyle.normal.textColor = new Color32(205, 212, 222, 255);
                _optBtnStyle.hover.background = _btnHoverTex;
                _optBtnStyle.hover.textColor = Color.white;
                _optBtnStyle.active.background = _btnActiveTex;
                _optBtnStyle.active.textColor = new Color32(238, 183, 92, 255);
            }

            if (_optBtnActiveStyle == null)
            {
                _optBtnActiveStyle = new GUIStyle(_optBtnStyle)
                {
                    fontStyle = FontStyle.Bold
                };
                _optBtnActiveStyle.normal.background = _btnActiveTex;
                _optBtnActiveStyle.normal.textColor = new Color32(246, 202, 118, 255);
                _optBtnActiveStyle.hover.background = _btnActiveTex;
                _optBtnActiveStyle.hover.textColor = Color.white;
            }

            if (_bannerBtnStyle == null)
            {
                _bannerBtnStyle = new GUIStyle(_optBtnStyle)
                {
                    fontSize = 10,
                    fontStyle = FontStyle.Bold
                };
                _bannerBtnStyle.normal.textColor = new Color32(238, 183, 92, 255);
            }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(birdseye.Regiments.UserActions.SessionMenuUserAction), "ProcessEscape")]
    internal static class TacticalVisionOptionsEscapePatch
    {
        private static bool Prefix()
        {
            return !TacticalVisionOverlay.TryConsumeEscapeForOptionsPanel();
        }
    }
}
