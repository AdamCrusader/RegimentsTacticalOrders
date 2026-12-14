using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Regiments;
using birdseye.Regiments.GUI.PlayerGUI.Minimap;
using birdseye.Regiments.GUI.WorldGUI;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.UserActions.Move;

namespace RegimentsTacticalOrders
{
    public abstract class TacticalMoveUserActionBase : ContextualMoveUserAction, IContextualUserAction
    {
        private ArrowRenderer _arrowRenderer;
        private Color _arrowColor = Color.cyan;

        // 3D Keyhole / Hull-Down Firing Crest ring & HUD readout
        private Material _crestMat;
        private LineRenderer _crestRingRenderer;
        private LineRenderer _crestThreatSightline;
        private KeyholeCrestResult _lastCrest;
        private Vector3 _lastCrestQueryCursor;
        private float _lastCrestQueryTime;
        private static readonly Vector3[] CrestCircleScratch = new Vector3[33];

        protected override int ConfirmMBID => 0;
        protected override int CancelMBID => 1;

        protected virtual Color ArrowColor => Color.cyan;
        protected abstract bool IsShootAndScootAction { get; }

        public KeyholeCrestResult ActiveCrestResult => _lastCrest;

        protected override void Start()
        {
            var amua = AttackMoveUserAction.instance;
            if (amua != null)
            {
                confirmObjPrefab = amua.confirmObjPrefab;
                declineObjPrefab = amua.declineObjPrefab;
            }

            base.Start();
            groupOM = new GroupOrderMaker(eVoiceReportTypes.Affirmative, eVoiceReportTypes.Negative, confirmObjPrefab, declineObjPrefab);
            groupOM.ReachableParser = ParseReachableDestinations;
            base.groupDM = new GroupDestinationMaker();

            _arrowColor = ArrowColor;
            TryCloneArrowRenderer();
            InitCrestVisualRenderers();
            TacticalOrderWorldHUD.EnsureInstance();
        }

        private void TryCloneArrowRenderer()
        {
            try
            {
                var attackVisuals = Object.FindObjectOfType<AttackMoveUserActionVisuals>();
                if (attackVisuals != null && attackVisuals.line != null)
                {
                    GameObject clone = Object.Instantiate(attackVisuals.line.gameObject, attackVisuals.line.transform.parent);
                    clone.name = GetType().Name + "_Arrow";
                    _arrowRenderer = clone.GetComponent<ArrowRenderer>();
                    if (_arrowRenderer != null)
                    {
                        var lr = _arrowRenderer.GetComponent<LineRenderer>();
                        if (lr != null)
                        {
                            lr.startColor = _arrowColor;
                            lr.endColor = _arrowColor;
                        }
                        _arrowRenderer.enabled = false;
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning($"Could not clone ArrowRenderer for {GetType().Name}: {ex.Message}");
            }
        }

        private void InitCrestVisualRenderers()
        {
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
            _crestMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3100 };

            var ringGo = new GameObject(GetType().Name + "_CrestRing");
            ringGo.transform.SetParent(transform, false);
            _crestRingRenderer = ringGo.AddComponent<LineRenderer>();
            _crestRingRenderer.useWorldSpace = true;
            _crestRingRenderer.loop = true;
            _crestRingRenderer.alignment = LineAlignment.View;
            _crestRingRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _crestRingRenderer.receiveShadows = false;
            _crestRingRenderer.sharedMaterial = _crestMat;
            _crestRingRenderer.widthMultiplier = 2.2f;
            _crestRingRenderer.positionCount = 32;
            _crestRingRenderer.enabled = false;

            var sightGo = new GameObject(GetType().Name + "_CrestSightline");
            sightGo.transform.SetParent(transform, false);
            _crestThreatSightline = sightGo.AddComponent<LineRenderer>();
            _crestThreatSightline.useWorldSpace = true;
            _crestThreatSightline.loop = false;
            _crestThreatSightline.alignment = LineAlignment.View;
            _crestThreatSightline.shadowCastingMode = ShadowCastingMode.Off;
            _crestThreatSightline.receiveShadows = false;
            _crestThreatSightline.sharedMaterial = _crestMat;
            _crestThreatSightline.widthMultiplier = 1.2f;
            _crestThreatSightline.positionCount = 2;
            _crestThreatSightline.enabled = false;
        }

        protected override void OnDestroy()
        {
            if (_crestMat != null)
                Destroy(_crestMat);
            base.OnDestroy();
        }

        protected override void SceneUpdate()
        {
            base.SceneUpdate();
            UpdateArrowAndCrestVisual();
        }

        private void UpdateArrowAndCrestVisual()
        {
            bool shouldDraw = hasContext && hasGroupSelected && CursorData.active != null &&
                              (CursorData.active.isInPlayField || (MinimapCamTraverse.instance != null && MinimapCamTraverse.instance.IsPointerOver));

            if (!shouldDraw || !CursorData.active.isInPlayField)
            {
                if (_arrowRenderer != null) _arrowRenderer.enabled = false;
                HideCrestVisuals();
                return;
            }

            Vector3 aimPos = (moveState == eMoveState.Idle) ? CursorData.active.terrainPosition : terrainStartPosition;
            bool altSnap = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

            // Evaluate hull-down First-LOS / Firing Crest along (selectionCenterOfMass -> aimPos) when cursor moves
            if (Plugin.ShowKeyholeCrestHelper == null || Plugin.ShowKeyholeCrestHelper.Value)
            {
                if ((aimPos - _lastCrestQueryCursor).sqrMagnitude > 9f || Time.unscaledTime - _lastCrestQueryTime > 0.15f)
                {
                    _lastCrestQueryCursor = aimPos;
                    _lastCrestQueryTime = Time.unscaledTime;
                    PlatoonCore hoveredEnemy = (CursorData.active.enemyPlatoon != null && CursorData.active.enemyPlatoon.IsSpotted())
                        ? CursorData.active.enemyPlatoon
                        : null;
                    var selList = GameQueries.activePlayer?.selection?.list;
                    _lastCrest = TacticalMath.FindKeyholeCrestAlongOrderRay(
                        selList,
                        selectionCenterOfMass,
                        aimPos,
                        hoveredEnemy,
                        IsShootAndScootAction);
                }
            }
            else
            {
                _lastCrest = default;
            }

            Vector3 arrowTarget = (altSnap && _lastCrest.found) ? _lastCrest.crestWorldPos : aimPos;
            if (_arrowRenderer != null)
            {
                _arrowRenderer.Draw(selectionCenterOfMass, arrowTarget);
                _arrowRenderer.enabled = true;
            }

            if (_lastCrest.found && _crestRingRenderer != null)
            {
                bool safeOutrange = _lastCrest.rangeAdvantage > 0f;
                Color ringCol = safeOutrange
                    ? new Color(0.28f, 0.90f, 0.52f, altSnap ? 0.95f : 0.78f)
                    : new Color(0.95f, 0.74f, 0.24f, altSnap ? 0.95f : 0.78f);

                Vector3 c = _lastCrest.crestWorldPos + Vector3.up * 2.2f;
                float radius = altSnap ? 20f : 16f;
                for (int i = 0; i < 32; i++)
                {
                    float ang = i * (Mathf.PI * 2f / 32f);
                    CrestCircleScratch[i] = new Vector3(c.x + Mathf.Cos(ang) * radius, c.y, c.z + Mathf.Sin(ang) * radius);
                }
                _crestRingRenderer.positionCount = 32;
                _crestRingRenderer.SetPositions(CrestCircleScratch);
                _crestRingRenderer.startColor = ringCol;
                _crestRingRenderer.endColor = ringCol;
                _crestRingRenderer.enabled = true;

                if (_crestThreatSightline != null)
                {
                    Color sightCol = new Color(ringCol.r, ringCol.g, ringCol.b, 0.34f);
                    _crestThreatSightline.SetPosition(0, c);
                    _crestThreatSightline.SetPosition(1, _lastCrest.threatWorldPos + Vector3.up * 4f);
                    _crestThreatSightline.startColor = ringCol;
                    _crestThreatSightline.endColor = sightCol;
                    _crestThreatSightline.enabled = true;
                }
            }
            else
            {
                HideCrestVisuals();
            }
        }

        private void HideCrestVisuals()
        {
            _lastCrest = default;
            if (_crestRingRenderer != null && _crestRingRenderer.enabled)
                _crestRingRenderer.enabled = false;
            if (_crestThreatSightline != null && _crestThreatSightline.enabled)
                _crestThreatSightline.enabled = false;
        }

        public override void OnLostContext()
        {
            base.OnLostContext();
            if (_arrowRenderer != null)
                _arrowRenderer.enabled = false;
            HideCrestVisuals();
        }

        protected List<Vector3> ApplyAltCrestSnapIfHeld(List<PltDestination> list)
        {
            bool altSnap = (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                           && (Plugin.ShowKeyholeCrestHelper == null || Plugin.ShowKeyholeCrestHelper.Value)
                           && _lastCrest.found;

            if (!altSnap)
                return list.Select(d => d.point).ToList();

            // Preserve multi-platoon formation offsets around the snapped hull-down crest!
            Vector3 avgOrig = Vector3.zero;
            for (int i = 0; i < list.Count; i++)
                avgOrig += list[i].point;
            avgOrig /= Mathf.Max(1, list.Count);

            var snapped = new List<Vector3>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                Vector3 offset = list[i].point - avgOrig;
                offset.y = 0f;
                Vector3 candidate = _lastCrest.crestWorldPos + offset;
                if (list[i].plt != null && list[i].plt.path != null && list[i].plt.path.TryGetPathTo(candidate, out _, ePathfindingMode.Direct))
                    snapped.Add(candidate);
                else
                    snapped.Add(_lastCrest.crestWorldPos);
            }
            return snapped;
        }

        protected abstract void ParseReachableDestinations(IEnumerable<PltDestination> destinations, MoveCommandParameters mcp);
    }

    public class SpotAndPullBackUserAction : TacticalMoveUserActionBase
    {
        private static SpotAndPullBackUserAction _instance;
        internal static SpotAndPullBackUserAction PeekInstance => _instance;

        protected override void OnDestroy()
        {
            if (_instance == this) _instance = null;
            base.OnDestroy();
        }

        public new static SpotAndPullBackUserAction instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = Object.FindObjectOfType<SpotAndPullBackUserAction>();
                    if (_instance == null && AttackMoveUserAction.instance != null)
                    {
                        _instance = AttackMoveUserAction.instance.gameObject.AddComponent<SpotAndPullBackUserAction>();
                    }
                }
                return _instance;
            }
        }

        protected override Color ArrowColor => new Color(0.2f, 0.9f, 1f, 0.9f);
        protected override bool IsShootAndScootAction => false;

        protected override void ParseReachableDestinations(IEnumerable<PltDestination> destinations, MoveCommandParameters mcp)
        {
            var list = destinations.ToList();
            if (list.Count == 0)
                return;

            var points = ApplyAltCrestSnapIfHeld(list);
            var order = new SpotAndPullBackOrder();
            order.Init(
                list.Select(d => d.plt).ToList(),
                points,
                UserAction.isAdditive,
                mcp);
            order.Issue();
        }
    }

    public class ShootAndScootUserAction : TacticalMoveUserActionBase
    {
        private static ShootAndScootUserAction _instance;
        internal static ShootAndScootUserAction PeekInstance => _instance;
        private ITargetable _clickedEnemy;

        protected override void OnDestroy()
        {
            if (_instance == this) _instance = null;
            base.OnDestroy();
        }

        public new static ShootAndScootUserAction instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = Object.FindObjectOfType<ShootAndScootUserAction>();
                    if (_instance == null && AttackMoveUserAction.instance != null)
                    {
                        _instance = AttackMoveUserAction.instance.gameObject.AddComponent<ShootAndScootUserAction>();
                    }
                }
                return _instance;
            }
        }

        protected override Color ArrowColor => new Color(1f, 0.65f, 0.1f, 0.9f);
        protected override bool IsShootAndScootAction => true;

        protected override bool ActivationCondition()
        {
            bool ok = base.ActivationCondition();
            if (ok)
            {
                bool altSnap = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                _clickedEnemy = (!altSnap
                    && CursorData.active != null
                    && CursorData.active.enemyPlatoon != null
                    && CursorData.active.enemyPlatoon.IsSpotted())
                    ? CursorData.active.enemyPlatoon
                    : null;
            }
            return ok;
        }

        protected override void ParseReachableDestinations(IEnumerable<PltDestination> destinations, MoveCommandParameters mcp)
        {
            var list = destinations.ToList();
            if (list.Count == 0)
                return;

            var points = ApplyAltCrestSnapIfHeld(list);
            var order = new ShootAndScootOrder
            {
                explicitTarget = _clickedEnemy
            };
            order.Init(
                list.Select(d => d.plt).ToList(),
                points,
                UserAction.isAdditive,
                mcp);
            order.Issue();
            _clickedEnemy = null;
        }
    }

    /// <summary>
    /// Renders world-to-screen status pills & 3D dashed reverse-fallback preview lines for selected platoons
    /// executing Spot & Pull Back or Shoot & Scoot, plus the Keyhole Firing Crest floating label while aiming.
    /// </summary>
    internal class TacticalOrderWorldHUD : MonoBehaviour
    {
        private static TacticalOrderWorldHUD _instance;

        public static TacticalOrderWorldHUD EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_TacticalOrderWorldHUD");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TacticalOrderWorldHUD>();
            }
            return _instance;
        }

        public static bool IsPlayerPlottingAnyOrder()
        {
            if (!GameQueries.isInScene || InputStateController.active == null || InputStateController.active.isInputDisabled)
                return false;

            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                return true;

            if (LOSToolRangeCarrier.IsActiveWithSelectedUnit())
                return true;

            if (SettingsManager.active?.controlsSettings != null && Input.GetKey(SettingsManager.active.controlsSettings.Hotkey_LOSTool))
                return true;

            var sp = SpotAndPullBackUserAction.PeekInstance;
            if (sp != null && sp.hasContext)
                return true;

            var ss = ShootAndScootUserAction.PeekInstance;
            if (ss != null && ss.hasContext)
                return true;

            var mm = MaskedMoveUserAction.PeekInstance;
            if (mm != null && mm.hasContext)
                return true;

            var bo = BoundingOverwatchUserAction.PeekInstance;
            if (bo != null && bo.hasContext)
                return true;

            var curCtx = InputStateController.active.currentContext;
            if (curCtx is AttackMoveUserAction || curCtx is ReverseMoveUserAction || curCtx is FastMoveUserAction)
                return true;

            return false;
        }

        private Material _dashedPreviewMat;
        private Texture2D _dashTex;
        private readonly List<LineRenderer> _previewLines = new List<LineRenderer>(8);
        private GUIStyle _badgeStyle;
        private Texture2D _badgeBgTex;
        private Texture2D _badgeBorderTex;

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");

            _dashTex = new Texture2D(32, 8, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp
            };
            var px = new Color32[32 * 8];
            for (int y = 0; y < 8; y++)
            {
                float vy = (y <= 0 || y >= 7) ? 0f : 1f;
                for (int x = 0; x < 32; x++)
                {
                    float vx = (x < 18) ? 1f : 0f;
                    px[y * 32 + x] = new Color32(255, 255, 255, (byte)(vx * vy * 255f));
                }
            }
            _dashTex.SetPixels32(px);
            _dashTex.Apply();

            _dashedPreviewMat = new Material(sh)
            {
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _dashTex,
                renderQueue = 3090
            };
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            if (_dashedPreviewMat != null) Destroy(_dashedPreviewMat);
            if (_dashTex != null) Destroy(_dashTex);
            if (_badgeBgTex != null) Destroy(_badgeBgTex);
            if (_badgeBorderTex != null) Destroy(_badgeBorderTex);
        }

        private void LateUpdate()
        {
            int usedLines = 0;

            if (GameQueries.isInScene
                && TacticalEventBus.IsWorldGuiVisible()
                && (Plugin.ShowActiveOrderHUD == null || Plugin.ShowActiveOrderHUD.Value)
                && GameQueries.activePlayer?.selection?.list != null)
            {
                var sel = GameQueries.activePlayer.selection.list;
                for (int i = 0; i < sel.Count && usedLines < 12; i++)
                {
                    PlatoonCore plt = sel[i];
                    if (plt == null || !plt.isNotNull)
                        continue;

                    if (!ActiveTacticalOrderRegistry.TryGet(plt, out var order))
                        continue;

                    LineRenderer lr = GetOrCreatePreviewLine(usedLines++);
                    Vector3 pPos = plt.GetPosition().PositiveY() + Vector3.up * 2.5f;
                    Vector3 dest = MapHeightQueries.GetCoarseAlignedPosition(order.CurrentDestination, onlyPositive: true) + Vector3.up * 2.5f;
                    Vector3 fb = MapHeightQueries.GetCoarseAlignedPosition(order.EstimatedFallbackPoint, onlyPositive: true) + Vector3.up * 2.5f;

                    Color c = order.IsShootAndScoot
                        ? new Color(0.96f, 0.68f, 0.18f, order.IsPullingBack ? 0.78f : 0.48f)
                        : new Color(0.28f, 0.85f, 0.96f, order.IsPullingBack ? 0.78f : 0.48f);

                    if (order.IsPullingBack)
                    {
                        lr.positionCount = 2;
                        lr.SetPosition(0, pPos);
                        lr.SetPosition(1, dest);
                    }
                    else
                    {
                        lr.positionCount = 3;
                        lr.SetPosition(0, pPos);
                        lr.SetPosition(1, dest);
                        lr.SetPosition(2, fb);
                    }

                    lr.startColor = c;
                    lr.endColor = new Color(c.r, c.g, c.b, c.a * 0.65f);
                    lr.enabled = true;
                }
            }

            for (int i = usedLines; i < _previewLines.Count; i++)
            {
                if (_previewLines[i] != null && _previewLines[i].enabled)
                    _previewLines[i].enabled = false;
            }
        }

        private LineRenderer GetOrCreatePreviewLine(int idx)
        {
            while (_previewLines.Count <= idx)
            {
                var go = new GameObject($"Mod_OrderFallbackPreview_{_previewLines.Count}");
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.alignment = LineAlignment.View;
                lr.textureMode = LineTextureMode.Tile;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.sharedMaterial = _dashedPreviewMat;
                lr.widthMultiplier = 1.85f;
                lr.enabled = false;
                _previewLines.Add(lr);
            }
            return _previewLines[idx];
        }

        private void OnGUI()
        {
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint || !TacticalEventBus.IsMainHudVisible())
                return;
            if (InputStateController.active != null && InputStateController.active.isInputDisabled)
                return;

            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if ((object)cam == null) cam = Camera.main;
            if ((object)cam == null)
                return;

            float scale = TacticalUiScaler.GetScale();
            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out _, out _);
            try
            {
                EnsureStyles();

                // 1. Floating Keyhole / Firing Crest readout while aiming Spot & Pull Back (G) or Shoot & Scoot (Y)
                TacticalMoveUserActionBase activeUa = null;
                if (ShootAndScootUserAction.PeekInstance != null && ShootAndScootUserAction.PeekInstance.hasContext)
                    activeUa = ShootAndScootUserAction.PeekInstance;
                else if (SpotAndPullBackUserAction.PeekInstance != null && SpotAndPullBackUserAction.PeekInstance.hasContext)
                    activeUa = SpotAndPullBackUserAction.PeekInstance;

                if (activeUa != null && activeUa.ActiveCrestResult.found)
                {
                    KeyholeCrestResult cr = activeUa.ActiveCrestResult;
                    if (TacticalUiScaler.TryProjectWorldToScaledGui(cam, cr.crestWorldPos + Vector3.up * 8f, scale, out Vector2 gp))
                    {
                        bool safe = cr.rangeAdvantage > 0f;
                        bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                        string advText = safe
                            ? $"<color=#6CE89E>✓ OUTRANGES {cr.threatName} (+{Mathf.RoundToInt(cr.rangeAdvantage)}m)</color>"
                            : $"<color=#F2B84B>⚠ IN {cr.threatName} RANGE ({Mathf.RoundToInt(cr.rangeAdvantage)}m)</color>";
                        string snapHint = altHeld
                            ? "<color=#FFFFFF>[SNAPPED TO CREST]</color>"
                            : "<color=#AAB4C2>[Hold ALT to Snap]</color>";
                        string full = $"<b><color=#EEB75C>▲ FIRING CREST ({Mathf.RoundToInt(cr.distToThreat)}m)</color></b>  •  {advText}  {snapHint}";

                        DrawWorldPill(gp.x, gp.y - 26f, 416f, 22f, full, nudgeDownward: false);
                    }
                }

                // 1b. Floating Masked Move (J) exposure & detour readout while aiming MaskedMoveUserAction
                if (MaskedMoveUserAction.PeekInstance != null
                    && MaskedMoveUserAction.PeekInstance.hasContext
                    && MaskedMoveUserAction.PeekInstance.ActivePreviewRoute.valid
                    && CursorData.active != null
                    && CursorData.active.isInPlayField)
                {
                    MaskedRouteResult mr = MaskedMoveUserAction.PeekInstance.ActivePreviewRoute;
                    if (TacticalUiScaler.TryProjectWorldToScaledGui(cam, CursorData.active.terrainPosition + Vector3.up * 8f, scale, out Vector2 gp))
                    {
                        int detourExtra = Mathf.Max(0, Mathf.RoundToInt(mr.totalDistanceMeters - mr.straightDistanceMeters));
                        bool altAttack = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                        string expPart = mr.exposedDistanceMeters <= 12f
                            ? $"<color=#6CE89E><b>✓ 100% MASKED</b></color> <color=#CFD6E0>(+{detourExtra}m detour, {mr.waypoints.Count} legs)</color>"
                            : $"<color=#FF8478><b>⚠ {Mathf.RoundToInt(mr.exposedDistanceMeters)}m EXPOSED</b></color> <color=#CFD6E0>(+{detourExtra}m detour)</color>";
                        string modePart = altAttack
                            ? "<color=#F5BC54>[ALT: Attack-Move]</color>"
                            : "<color=#AAB4C2>[Hold ALT = Attack-Move]</color>";
                        DrawWorldPill(gp.x, gp.y - 30f, 436f, 22f, $"{expPart}  •  {modePart}", nudgeDownward: false);
                    }
                }

                // 2. Floating order status pill on selected platoons executing tactical orders (anti-overlap stacked!)
                if (Plugin.ShowActiveOrderHUD == null || Plugin.ShowActiveOrderHUD.Value)
                {
                    var sel = GameQueries.activePlayer?.selection?.list;
                    if (sel != null)
                    {
                        for (int i = 0; i < sel.Count && i < 6; i++)
                        {
                            PlatoonCore plt = sel[i];
                            if ((object)plt == null || !plt.isNotNull)
                                continue;
                            if (!ActiveTacticalOrderRegistry.TryGet(plt, out var order))
                                continue;

                            if (TacticalUiScaler.TryProjectWorldToScaledGui(cam, plt.GetPosition().PositiveY() + Vector3.up * 14f, scale, out Vector2 gp))
                            {
                                string col = order.IsShootAndScoot ? "#F5BC54" : "#6CCDF5";
                                DrawWorldPill(gp.x, gp.y + 18f, 182f, 20f, $"<color={col}><b>{order.StatusBadgeText}</b></color>", nudgeDownward: true);
                            }
                        }
                    }
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void DrawWorldPill(float centerX, float topY, float w, float h, string richText, bool nudgeDownward)
        {
            Rect r = TacticalUiScaler.ResolveNonOverlappingWorldPillRect(new Rect(centerX - w * 0.5f, topY, w, h), nudgeDownward);
            GUI.DrawTexture(r, _badgeBgTex);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), _badgeBorderTex);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), _badgeBorderTex);
            GUI.Label(r, richText, _badgeStyle);
        }

        private void EnsureStyles()
        {
            if (_badgeBgTex == null)
            {
                _badgeBgTex = new Texture2D(1, 1);
                _badgeBgTex.SetPixel(0, 0, new Color(0.05f, 0.06f, 0.08f, 0.86f));
                _badgeBgTex.Apply();
            }
            if (_badgeBorderTex == null)
            {
                _badgeBorderTex = new Texture2D(1, 1);
                _badgeBorderTex.SetPixel(0, 0, new Color32(238, 183, 92, 190));
                _badgeBorderTex.Apply();
            }
            if (_badgeStyle == null)
            {
                _badgeStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    richText = true
                };
                _badgeStyle.normal.textColor = Color.white;
            }
        }
    }
}
