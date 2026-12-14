using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Platoons.Modules;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.UserActions.Move;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1.1 Runtime Command: Executes a terrain-masked NOE Helicopter Air-Assault insertion:
    /// 1. Optional Time-on-Target (TOT) pre-hold synchronized to active friendly smoke bloom (smokeBloomEtaSec + 2.0s).
    /// 2. 8-way NOE treetop ingress flight around spotted enemy AA kill-zones to a clear defilade Landing Zone.
    /// 3. Continuous every-tick PltSuppression check (>= 45% Surprise-AA Hot-Abort):
    ///    - Emergency hover-drop right here if over clear walkable open ground within 550m of objective, OR
    ///    - Immediate masked reverse-ingress abort back to safety while preserving carried infantry aboard.
    /// 4. Delegates touchdown & dismount to vanilla UnloadCommand, hooks PlatoonCarryModule.UnloadDone to enqueue
    ///    AttackMoveCommand(objective) on the freshly spawned infantry platoon, and routes the empty transport
    ///    helicopter out along masked NOE EgressWaypoints via HeloRetreatCommand.
    /// </summary>
    public class AirAssaultCommand : Command, IActiveTacticalOrderTelemetry
    {
        private enum ePhase
        {
            PreHoldTot,
            IngressFlight,
            LandingViaUnloadCommand,
            ReverseAbortFlight,
            Done
        }

        private readonly AirAssaultPlanResult _plan;
        private readonly Vector3 _heloStartWorld;
        private readonly Vector3 _landingZoneWorld;
        private readonly Vector3 _objectiveWorld;
        private readonly List<Vector3> _ingressWorldWaypoints;
        private readonly List<Vector3> _egressWorldWaypoints;

        private float _preHoldRemainingSec;
        private PlatoonCarryModule _carryModule;
        private UnloadCommand _innerUnloadCmd;
        private bool _unloadDoneHooked;
        private bool _hotAbortTriggered;
        private Vector3 _activeDestinationWorld;
        private ePhase _phase;

        private int _cachedHoldTenths = -1;
        private string _cachedHoldBadge = string.Empty;

        public PlatoonCore Platoon => platoon;
        public bool IsShootAndScoot => false;
        public bool IsPullingBack => _phase == ePhase.ReverseAbortFlight;
        public Vector3 CurrentDestination => _activeDestinationWorld;
        public Vector3 EstimatedFallbackPoint => _heloStartWorld;

        public string StatusBadgeText
        {
            get
            {
                switch (_phase)
                {
                    case ePhase.PreHoldTot:
                        int tenths = Mathf.Max(0, Mathf.RoundToInt(_preHoldRemainingSec * 10f));
                        if (tenths != _cachedHoldTenths)
                        {
                            _cachedHoldTenths = tenths;
                            _cachedHoldBadge = $"⏱ NOE SMOKE SYNC ({tenths * 0.1f:F1}s)";
                        }
                        return _cachedHoldBadge;
                    case ePhase.LandingViaUnloadCommand:
                        return _hotAbortTriggered ? "⚡ HOT-LZ EMERGENCY DROP" : "🚁 UNLOADING ASSAULT";
                    case ePhase.ReverseAbortFlight:
                        return "◀ AA HOT-ABORT RTB";
                    default:
                        return "🚁 NOE AIR-ASSAULT";
                }
            }
        }

        internal AirAssaultCommand(
            AirAssaultPlanResult plan,
            Vector3 heloStartWorld,
            Vector3 landingZoneWorld,
            Vector3 objectiveWorld,
            List<Vector3> ingressWorldWaypoints,
            List<Vector3> egressWorldWaypoints)
        {
            _plan = plan;
            _heloStartWorld = heloStartWorld;
            _landingZoneWorld = landingZoneWorld;
            _objectiveWorld = objectiveWorld;
            _ingressWorldWaypoints = ingressWorldWaypoints ?? new List<Vector3>(1) { landingZoneWorld };
            _egressWorldWaypoints = egressWorldWaypoints ?? new List<Vector3>(1) { heloStartWorld };
            _preHoldRemainingSec = Mathf.Max(0f, plan.PreHoldSeconds);
            _activeDestinationWorld = landingZoneWorld;
        }

        public override void OnStart()
        {
            isExecuting = true;
            if (NullChecks.IsNull(platoon) || platoon.isRetreating)
            {
                _phase = ePhase.Done;
                return;
            }

            _carryModule = platoon.GetComponent<PlatoonCarryModule>();
            if (_carryModule == null
                || _carryModule.carryPlt == null
                || _carryModule.state != PlatoonCarryModule.eState.Loaded)
            {
                Plugin.DebugLog($"[{platoon.callsign}] AirAssaultCommand aborted on start: transport is empty or not Loaded.");
                _phase = ePhase.Done;
                return;
            }

            ActiveTacticalOrderRegistry.Register(platoon, this);
            AirAssaultManager.RegisterPendingEgressRoute(platoon, _egressWorldWaypoints);

            if (_preHoldRemainingSec > 0.05f)
            {
                platoon.movement?.Stop();
                _activeDestinationWorld = _landingZoneWorld;
                _phase = ePhase.PreHoldTot;
                Plugin.DebugLog($"[{platoon.callsign}] AirAssaultCommand pre-holding {_preHoldRemainingSec:F1}s for smoke bloom sync.");
            }
            else
            {
                StartIngressFlight();
            }
        }

        public override void Execute(float deltaTime)
        {
            isExecuting = true;
            if (IsExecuted())
                return;

            // Continuous every-tick Surprise-AA Hot-Abort check while infantry are still aboard prior to unload start
            if (!_hotAbortTriggered
                && (_phase == ePhase.PreHoldTot
                    || _phase == ePhase.IngressFlight
                    || (_phase == ePhase.LandingViaUnloadCommand
                        && _carryModule != null
                        && _carryModule.state == PlatoonCarryModule.eState.Loaded)))
            {
                float sup01 = platoon.suppression != null ? platoon.suppression.relativeSuppression : 0f;
                if (sup01 >= AirAssaultSolver.DefaultHotAbortThreshold01)
                {
                    if (TryHandleSurpriseAaHotAbort(sup01))
                        return;
                }
            }

            switch (_phase)
            {
                case ePhase.PreHoldTot:
                    _preHoldRemainingSec -= deltaTime;
                    if (_preHoldRemainingSec <= 0f)
                    {
                        StartIngressFlight();
                    }
                    break;

                case ePhase.IngressFlight:
                    float distToLz = Vector3.Distance(platoon.cachedPositionXZ, _landingZoneWorld._XZ());
                    if (distToLz <= 16f || platoon.movement.IsDestinationReached())
                    {
                        StartDelegatingToUnloadCommand(_landingZoneWorld);
                    }
                    break;

                case ePhase.LandingViaUnloadCommand:
                    if (_innerUnloadCmd == null)
                    {
                        _phase = ePhase.Done;
                        break;
                    }

                    _innerUnloadCmd.Execute(deltaTime);
                    if (_innerUnloadCmd.IsExecuted())
                    {
                        if (_carryModule != null && _carryModule.state == PlatoonCarryModule.eState.Loaded)
                        {
                            // UnloadCommand.failedToFindLandingSpot fired: pull the loaded chopper safely back to rear!
                            UnhookUnloadDone();
                            AirAssaultManager.ClearPendingEgressRoute(platoon);
                            AirAssaultManager.EnsureInstance().ShowToast(
                                $"<color=#F5BC54><b>⚠ {TacticalEventBus.FormatPlatoonShortName(platoon)}: LZ OBSTRUCTED — ABORTING TO SAFETY</b></color>",
                                3.8f);
                            StartReverseAbortFlight(_plan.EgressWaypoints);
                        }
                        else
                        {
                            // PlatoonCarryModule.FinalizeUnload issues silent RetreatOrder -> HeloRetreatCommand,
                            // which splices in our masked NOE EgressWaypoints via HeloRetreatMaskedEgressPatch.
                            // Fallback safety: if chopper did not enter retreating state, enqueue HeloRetreatCommand cleanly.
                            if (platoon != null && platoon.isNotNull && !platoon.isRetreating && _carryModule != null
                                && _carryModule.state == PlatoonCarryModule.eState.Unloaded)
                            {
                                platoon.ai?.AddCommand(new HeloRetreatCommand(isSilent: true));
                            }
                            _phase = ePhase.Done;
                        }
                    }
                    break;

                case ePhase.ReverseAbortFlight:
                    if (platoon.movement.IsDestinationReached()
                        || Vector3.Distance(platoon.cachedPositionXZ, _heloStartWorld._XZ()) <= 35f)
                    {
                        platoon.movement.Stop();
                        _phase = ePhase.Done;
                    }
                    break;
            }
        }

        private void StartIngressFlight()
        {
            _activeDestinationWorld = _landingZoneWorld;

            if (Vector3.Distance(platoon.cachedPositionXZ, _landingZoneWorld._XZ()) <= 16f)
            {
                StartDelegatingToUnloadCommand(_landingZoneWorld);
                return;
            }

            var pathLine = new List<Vector3>(_ingressWorldWaypoints.Count + 1)
            {
                platoon.GetPosition().PositiveY()
            };

            for (int i = 0; i < _ingressWorldWaypoints.Count; i++)
            {
                Vector3 wp = _ingressWorldWaypoints[i];
                if (Vector3.Distance(pathLine[pathLine.Count - 1]._XZ(), wp._XZ()) > 6f || i == _ingressWorldWaypoints.Count - 1)
                    pathLine.Add(wp);
            }

            if (pathLine.Count < 2)
                pathLine.Add(_landingZoneWorld);

            var mcp = new MoveCommandParameters
            {
                isReverse = false,
                pfMode = ePathfindingMode.Direct
            };

            Vector3 faceVec = _objectiveWorld - _landingZoneWorld;
            faceVec.y = 0f;
            if (faceVec.sqrMagnitude > 16f)
                mcp.rotation = WPUtils.HorizontalLookAt(faceVec)._Y();

            platoon.movement.MoveAlongPath(pathLine, mcp);
            _phase = ePhase.IngressFlight;
            Plugin.DebugLog($"[{platoon.callsign}] AirAssaultCommand NOE ingress started ({pathLine.Count - 1} legs -> LZ {_landingZoneWorld}).");
        }

        private void StartDelegatingToUnloadCommand(Vector3 targetPadWorld)
        {
            _activeDestinationWorld = targetPadWorld;
            HookUnloadDone();

            _innerUnloadCmd = new UnloadCommand
            {
                platoon = platoon
            };
            _innerUnloadCmd.OnStart();
            _phase = ePhase.LandingViaUnloadCommand;
        }

        private bool TryHandleSurpriseAaHotAbort(float sup01)
        {
            // Force a synchronous threat refresh on this one-shot hot-abort so newly unmasked SHORAD/SAM kill-zones
            // are immediately reflected in EscapeWaypoints!
            AirAssaultGridInput gridInput = AirAssaultManager.CaptureHeloGridInput(forceFresh: true);
            Float2 curPos2D = new Float2(platoon.cachedPosition.x, platoon.cachedPosition.z);
            HotAbortDecision decision = AirAssaultSolver.EvaluateMidFlightHotAbort(
                gridInput,
                curPos2D,
                _plan.HeloStart,
                _plan.Objective,
                sup01,
                AirAssaultSolver.DefaultHotAbortThreshold01);

            if (decision.Action == eHotAbortAction.ContinueMission)
                return false;

            _hotAbortTriggered = true;
            int pct = Mathf.RoundToInt(sup01 * 100f);

            if (decision.Action == eHotAbortAction.EmergencyDropHere)
            {
                // If already executing _innerUnloadCmd at the open LZ, keep the active UnloadCommand rather than re-instantiating it
                if (_phase == ePhase.LandingViaUnloadCommand && _innerUnloadCmd != null)
                {
                    AirAssaultManager.EnsureInstance().ShowToast(
                        $"<color=#F5BC54><b>🚁 {TacticalEventBus.FormatPlatoonShortName(platoon)}: SURPRISE AA ({pct}%) — COMMITTING HOT-LZ DROP!</b></color>",
                        4.0f);
                    TacticalEventBus.EmitCrisis(
                        platoon,
                        eTacticalCrisisKind.Panic,
                        $"{TacticalEventBus.FormatPlatoonShortName(platoon)}: Hot-LZ Drop!");
                    return false;
                }

                if (NavQueries.TryGetPosition(platoon.position, out Vector3 emergencySpot, 240f, eNavQueryType.OnlyOpen))
                {
                    AirAssaultManager.EnsureInstance().ShowToast(
                        $"<color=#F5BC54><b>🚁 {TacticalEventBus.FormatPlatoonShortName(platoon)}: SURPRISE AA ({pct}%) — EMERGENCY HOVER-DROP!</b></color>",
                        4.0f);
                    TacticalEventBus.EmitCrisis(
                        platoon,
                        eTacticalCrisisKind.Panic,
                        $"{TacticalEventBus.FormatPlatoonShortName(platoon)}: Emergency LZ Drop!");

                    Plugin.DebugLog($"[{platoon.callsign}] Surprise-AA ({sup01:F2}) <= 550m over walkable ground -> EmergencyDropHere at {emergencySpot}");
                    StartDelegatingToUnloadCommand(emergencySpot);
                    return true;
                }
            }

            // Reverse-abort to safety while preserving loaded infantry aboard
            UnhookUnloadDone();
            if (_carryModule != null && _carryModule.state == PlatoonCarryModule.eState.Unloading)
                _carryModule.AbortUnloading();
            _innerUnloadCmd = null;
            AirAssaultManager.ClearPendingEgressRoute(platoon);

            AirAssaultManager.EnsureInstance().ShowToast(
                $"<color=#FF7A6E><b>🚁 {TacticalEventBus.FormatPlatoonShortName(platoon)}: SURPRISE AA ({pct}%) — REVERSE ABORT TO SAFETY!</b></color>",
                4.2f);
            TacticalEventBus.EmitCrisis(
                platoon,
                eTacticalCrisisKind.Panic,
                $"{TacticalEventBus.FormatPlatoonShortName(platoon)}: Air-Assault Aborted!");

            Plugin.DebugLog($"[{platoon.callsign}] Surprise-AA ({sup01:F2}) -> ReverseAbortToSafety toward {_heloStartWorld}");
            StartReverseAbortFlight(decision.EscapeWaypoints);
            return true;
        }

        private void StartReverseAbortFlight(IReadOnlyList<Float2> escapeWaypoints)
        {
            _activeDestinationWorld = _heloStartWorld;
            var pathLine = new List<Vector3>((escapeWaypoints != null ? escapeWaypoints.Count : 1) + 2)
            {
                platoon.GetPosition().PositiveY()
            };

            if (escapeWaypoints != null)
            {
                for (int i = 0; i < escapeWaypoints.Count; i++)
                {
                    Vector3 wp = MapHeightQueries.GetAlignedPosition(
                        new Vector3(escapeWaypoints[i].X, 0f, escapeWaypoints[i].Z),
                        onlyPositive: true);
                    if (Vector3.Distance(pathLine[pathLine.Count - 1]._XZ(), wp._XZ()) > 8f)
                        pathLine.Add(wp);
                }
            }

            if (pathLine.Count < 2 || Vector3.Distance(pathLine[pathLine.Count - 1]._XZ(), _heloStartWorld._XZ()) > 10f)
                pathLine.Add(_heloStartWorld);

            var mcp = new MoveCommandParameters
            {
                isReverse = false,
                pfMode = ePathfindingMode.Direct
            };
            platoon.movement.MoveAlongPath(pathLine, mcp);
            _phase = ePhase.ReverseAbortFlight;
        }

        private void HookUnloadDone()
        {
            if (_carryModule != null && !_unloadDoneHooked)
            {
                _carryModule.UnloadDone += OnCarryUnloadDone;
                _unloadDoneHooked = true;
            }
        }

        private void UnhookUnloadDone()
        {
            if (_carryModule != null && _unloadDoneHooked)
            {
                _carryModule.UnloadDone -= OnCarryUnloadDone;
                _unloadDoneHooked = false;
            }
        }

        private void OnCarryUnloadDone(PlatoonCore unloadedInfantry)
        {
            UnhookUnloadDone();

            if (unloadedInfantry == null || !unloadedInfantry.isNotNull || unloadedInfantry.isRetreating || unloadedInfantry.ai == null)
                return;

            Vector3 assaultGoal = MapHeightQueries.GetAlignedPosition(_objectiveWorld, onlyPositive: true);
            if (unloadedInfantry.path != null && !unloadedInfantry.path.IsReachable(assaultGoal))
            {
                if (NavQueries.TryGetPosition(assaultGoal, out Vector3 nudgedGoal, 140f, eNavQueryType.Any))
                    assaultGoal = nudgedGoal;
            }

            Vector3 infPos = unloadedInfantry.GetPosition().PositiveY();
            Vector3 dir = assaultGoal - infPos;
            dir.y = 0f;
            var assaultMcp = new MoveCommandParameters
            {
                isReverse = false,
                pfMode = ePathfindingMode.Direct
            };
            if (dir.sqrMagnitude > 4f)
                assaultMcp.rotation = WPUtils.HorizontalLookAt(dir)._Y();

            // Strictly use AddCommand (never CommandStream.commands.Insert(0, ...))
            unloadedInfantry.ai.AddCommand(new AttackMoveCommand(assaultGoal, assaultMcp));
            Plugin.DebugLog($"[{unloadedInfantry.callsign}] Dismounted from Air-Assault -> AttackMoveCommand({assaultGoal}).");
        }

        public override bool IsExecuted()
        {
            if (NullChecks.IsNull(platoon) || NullChecks.IsNull(platoon.movement) || platoon.isRetreating)
                return true;
            return _phase == ePhase.Done;
        }

        public override void OnFinishExecution()
        {
            UnhookUnloadDone();
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnFinishExecution();
        }

        public override void OnAbortExecution()
        {
            UnhookUnloadDone();

            bool unloadAlreadyCompleted = _carryModule != null
                && (_carryModule.state == PlatoonCarryModule.eState.Finalizing
                    || _carryModule.state == PlatoonCarryModule.eState.Unloaded);

            if (_innerUnloadCmd != null)
            {
                if (!unloadAlreadyCompleted)
                    _innerUnloadCmd.OnAbortExecution();
                _innerUnloadCmd = null;
            }

            // Preserve pending NOE egress route when PlatoonCarryModule.FinalizeUnload issues silent RetreatOrder
            // (which calls CommandStream.ClearStream -> OnAbortExecution right before HeloRetreatCommand.OnStart)!
            if (!unloadAlreadyCompleted)
            {
                AirAssaultManager.ClearPendingEgressRoute(platoon);
            }

            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnAbortExecution();
        }

        public override string Info()
        {
            return $"NOE Air-Assault -> LZ {_landingZoneWorld} / Obj {_objectiveWorld}";
        }
    }

    /// <summary>
    /// Contextual order-plotting mode for Feature 1.1: NOE Air-Assault (N key or Right-Click Unload HUD button).
    /// Renders:
    /// - Cyan NOE treetop ingress curve around spotted enemy AA envelopes,
    /// - Bright green Defilade LZ landing pad ring (or red abort ring if water-locked / obstructed),
    /// - Dashed infantry ground-assault arrow from spiraled Defilade LZ to clicked Objective.
    /// Respects ToggleGUIUserAction.eGUIToggleModes.None for screenshot hygiene.
    /// </summary>
    public class AirAssaultUserAction : ContextualMoveUserAction, IContextualUserAction
    {
        private static AirAssaultUserAction _instance;
        internal static AirAssaultUserAction PeekInstance => _instance;

        public new static AirAssaultUserAction instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = UnityEngine.Object.FindObjectOfType<AirAssaultUserAction>();
                    if (_instance == null && AttackMoveUserAction.instance != null)
                    {
                        _instance = AttackMoveUserAction.instance.gameObject.AddComponent<AirAssaultUserAction>();
                    }
                }
                return _instance;
            }
        }

        protected override int ConfirmMBID => 0;
        protected override int CancelMBID => 1;

        private LineRenderer _ingressLine;
        private LineRenderer _lzRingLine;
        private LineRenderer _infantryAssaultLine;
        private LineRenderer _assaultArrowHeadLine;
        private Material _solidMat;
        private Material _dashedMat;
        private Texture2D _dashTex;
        private static readonly Vector3[] LzRingScratch = new Vector3[32];

        private AirAssaultPlanResult _previewPlan;
        private bool _hasPreview;
        private Vector3 _lastPreviewAim;
        private float _lastPreviewTime;
        private bool _lastPreviewAdditive;

        internal bool HasPreview => _hasPreview;
        internal AirAssaultPlanResult ActivePreviewPlan => _previewPlan;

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

            InitPreviewRenderers();
            TacticalOrderWorldHUD.EnsureInstance();
            TacticalThreatGridView.EnsureInstance();
            AirAssaultManager.EnsureInstance();
        }

        private void InitPreviewRenderers()
        {
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
            _solidMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3112 };

            _dashTex = new Texture2D(32, 8, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp
            };
            var px = new Color32[32 * 8];
            for (int y = 0; y < 8; y++)
            {
                float vy = (y == 0 || y == 7) ? 0f : 1f;
                for (int x = 0; x < 32; x++)
                    px[y * 32 + x] = new Color32(255, 255, 255, (byte)((x < 18 ? 1f : 0f) * vy * 255f));
            }
            _dashTex.SetPixels32(px);
            _dashTex.Apply();

            _dashedMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, mainTexture = _dashTex, renderQueue = 3113 };

            _ingressLine = CreateChildLine("Mod_AirAssault_IngressCurve", _solidMat, 2.6f, loop: false, dashed: false);
            _lzRingLine = CreateChildLine("Mod_AirAssault_LzPadRing", _solidMat, 2.4f, loop: true, dashed: false);
            _infantryAssaultLine = CreateChildLine("Mod_AirAssault_InfantryDash", _dashedMat, 2.2f, loop: false, dashed: true);
            _assaultArrowHeadLine = CreateChildLine("Mod_AirAssault_InfantryHead", _solidMat, 2.2f, loop: false, dashed: false);
        }

        private LineRenderer CreateChildLine(string name, Material mat, float width, bool loop, bool dashed)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = loop;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = mat;
            lr.textureMode = dashed ? LineTextureMode.Tile : LineTextureMode.Stretch;
            lr.widthMultiplier = width;
            lr.enabled = false;
            return lr;
        }

        protected override void OnDestroy()
        {
            if (_instance == this) _instance = null;
            if (_solidMat != null) Destroy(_solidMat);
            if (_dashedMat != null) Destroy(_dashedMat);
            if (_dashTex != null) Destroy(_dashTex);
            base.OnDestroy();
        }

        protected override void SceneUpdate()
        {
            base.SceneUpdate();
            UpdateLivePreview();
        }

        private void UpdateLivePreview()
        {
            bool shouldDraw = hasContext
                           && hasGroupSelected
                           && CursorData.active != null
                           && CursorData.active.isInPlayField
                           && TacticalEventBus.IsWorldGuiVisible();

            if (!shouldDraw)
            {
                HidePreviewLines();
                return;
            }

            List<PlatoonCore> carriers = AirAssaultManager.GetSelectedLoadedHeloCarriers();
            if (carriers.Count == 0)
            {
                HidePreviewLines();
                return;
            }

            Vector3 aimPos = (moveState == eMoveState.Idle) ? CursorData.active.terrainPosition : terrainStartPosition;
            bool additive = UserAction.isAdditive;

            if (!_hasPreview
                || additive != _lastPreviewAdditive
                || ((aimPos - _lastPreviewAim).sqrMagnitude > 36f && (Time.unscaledTime - _lastPreviewTime) >= 0.065f)
                || (Time.unscaledTime - _lastPreviewTime) >= 0.30f)
            {
                _lastPreviewAim = aimPos;
                _lastPreviewTime = Time.unscaledTime;
                _lastPreviewAdditive = additive;
                _previewPlan = AirAssaultManager.SolveLivePlanForSelection(carriers, aimPos, additive, forceFreshThreat: false);
                _hasPreview = true;
            }

            RenderPreview(_previewPlan, aimPos);
        }

        private void RenderPreview(AirAssaultPlanResult plan, Vector3 aimPos)
        {
            if (!plan.IsValid)
            {
                if (_ingressLine != null) _ingressLine.enabled = false;
                if (_infantryAssaultLine != null) _infantryAssaultLine.enabled = false;
                if (_assaultArrowHeadLine != null) _assaultArrowHeadLine.enabled = false;

                // Draw red invalid-LZ ring around cursor
                DrawLzRing(MapHeightQueries.GetAlignedPosition(aimPos, onlyPositive: true), 20f, new Color(0.96f, 0.30f, 0.28f, 0.90f));
                return;
            }

            // 1. Cyan NOE treetop ingress curve (smoothly subdivided at treetop contour height, flaring down onto LZ pad)
            Color cyanNoe = new Color(0.20f, 0.88f, 0.98f, 0.92f);
            var rawPts = new List<Float2>(plan.IngressWaypoints.Count + 1) { plan.HeloStart };
            for (int i = 0; i < plan.IngressWaypoints.Count; i++)
                rawPts.Add(plan.IngressWaypoints[i]);

            var curvePts = BuildElevatedNoePreviewCurve(rawPts);
            _ingressLine.positionCount = curvePts.Count;
            for (int i = 0; i < curvePts.Count; i++)
                _ingressLine.SetPosition(i, curvePts[i]);
            _ingressLine.startColor = cyanNoe;
            _ingressLine.endColor = cyanNoe;
            _ingressLine.enabled = curvePts.Count >= 2;

            // 2. Green Defilade LZ pad ring
            Vector3 lzWorld = MapHeightQueries.GetAlignedPosition(
                new Vector3(plan.LandingZone.X, 0f, plan.LandingZone.Z),
                onlyPositive: true);
            DrawLzRing(lzWorld, 24f, new Color(0.28f, 0.94f, 0.56f, 0.94f));

            // 3. Dashed infantry ground-assault arrow (from Defilade LZ to Objective whenever LZ is offset)
            Vector3 objWorld = MapHeightQueries.GetAlignedPosition(
                new Vector3(plan.Objective.X, 0f, plan.Objective.Z),
                onlyPositive: true);
            float infOffset = Vector3.Distance(lzWorld._XZ(), objWorld._XZ());
            if (infOffset > 16f)
            {
                Color assaultCol = new Color(0.95f, 0.80f, 0.30f, 0.92f);
                Vector3 p0 = lzWorld + Vector3.up * 2.5f;
                Vector3 p1 = objWorld + Vector3.up * 2.5f;

                _infantryAssaultLine.positionCount = 2;
                _infantryAssaultLine.SetPosition(0, p0);
                _infantryAssaultLine.SetPosition(1, p1);
                _infantryAssaultLine.startColor = assaultCol;
                _infantryAssaultLine.endColor = assaultCol;
                _infantryAssaultLine.enabled = true;

                Vector3 dir = (p1 - p0);
                dir.y = 0f;
                if (dir.sqrMagnitude > 1f)
                {
                    dir.Normalize();
                    Vector3 side = new Vector3(-dir.z, 0f, dir.x);
                    float headLen = Mathf.Min(18f, infOffset * 0.32f);
                    _assaultArrowHeadLine.positionCount = 3;
                    _assaultArrowHeadLine.SetPosition(0, p1 - dir * headLen + side * (headLen * 0.55f));
                    _assaultArrowHeadLine.SetPosition(1, p1);
                    _assaultArrowHeadLine.SetPosition(2, p1 - dir * headLen - side * (headLen * 0.55f));
                    _assaultArrowHeadLine.startColor = assaultCol;
                    _assaultArrowHeadLine.endColor = assaultCol;
                    _assaultArrowHeadLine.enabled = true;
                }
                else
                {
                    _assaultArrowHeadLine.enabled = false;
                }
            }
            else
            {
                _infantryAssaultLine.enabled = false;
                _assaultArrowHeadLine.enabled = false;
            }
        }

        private static List<Vector3> BuildElevatedNoePreviewCurve(List<Float2> controlPts)
        {
            var result = new List<Vector3>(48);
            if (controlPts == null || controlPts.Count < 2)
                return result;

            float treetopLift = Mathf.Clamp(GLOBALS.TREETOP_FLY_LEVEL * 0.55f, 9f, 16f);
            int segCount = controlPts.Count - 1;
            for (int seg = 0; seg < segCount; seg++)
            {
                Float2 a = controlPts[seg];
                Float2 b = controlPts[seg + 1];
                float segDist = Float2.Distance(a, b);
                int subSteps = Mathf.Clamp(Mathf.CeilToInt(segDist / 90f), 1, 12);

                int startStep = (seg == 0) ? 0 : 1;
                for (int s = startStep; s <= subSteps; s++)
                {
                    float t = (float)s / subSteps;
                    Float2 p = a + (b - a) * t;
                    float globalProgress = (seg + t) / segCount;
                    // Flare down smoothly over the final 15% of the approach onto the green LZ pad
                    float flare = globalProgress > 0.85f
                        ? Mathf.Lerp(treetopLift, 2.5f, (globalProgress - 0.85f) / 0.15f)
                        : treetopLift;
                    Vector3 aligned = MapHeightQueries.GetAlignedPosition(new Vector3(p.X, 0f, p.Z), onlyPositive: true);
                    result.Add(aligned + Vector3.up * flare);
                }
            }
            return result;
        }

        private void DrawLzRing(Vector3 worldCenter, float radius, Color col)
        {
            if (_lzRingLine == null)
                return;

            Vector3 c = worldCenter + Vector3.up * 2.4f;
            for (int i = 0; i < LzRingScratch.Length; i++)
            {
                float ang = i * (Mathf.PI * 2f / LzRingScratch.Length);
                LzRingScratch[i] = new Vector3(c.x + Mathf.Cos(ang) * radius, c.y, c.z + Mathf.Sin(ang) * radius);
            }
            _lzRingLine.positionCount = LzRingScratch.Length;
            _lzRingLine.SetPositions(LzRingScratch);
            _lzRingLine.startColor = col;
            _lzRingLine.endColor = col;
            _lzRingLine.enabled = true;
        }

        private void HidePreviewLines()
        {
            _hasPreview = false;
            if (_ingressLine != null && _ingressLine.enabled) _ingressLine.enabled = false;
            if (_lzRingLine != null && _lzRingLine.enabled) _lzRingLine.enabled = false;
            if (_infantryAssaultLine != null && _infantryAssaultLine.enabled) _infantryAssaultLine.enabled = false;
            if (_assaultArrowHeadLine != null && _assaultArrowHeadLine.enabled) _assaultArrowHeadLine.enabled = false;
        }

        public override void OnLostContext()
        {
            base.OnLostContext();
            HidePreviewLines();
        }

        private void ParseReachableDestinations(IEnumerable<PltDestination> destinations, MoveCommandParameters mcp)
        {
            List<PlatoonCore> carriers = AirAssaultManager.GetSelectedLoadedHeloCarriers();
            if (carriers.Count == 0)
                return;

            var destList = destinations != null ? destinations.ToList() : null;
            Vector3 objectiveCenter;
            if (destList != null && destList.Count > 0)
            {
                objectiveCenter = Vector3.zero;
                for (int i = 0; i < destList.Count; i++)
                    objectiveCenter += destList[i].point;
                objectiveCenter /= destList.Count;
            }
            else if (CursorData.active != null)
            {
                objectiveCenter = CursorData.active.terrainPosition;
            }
            else
            {
                return;
            }

            AirAssaultManager.EnsureInstance().IssueAirAssaultOrder(carriers, objectiveCenter, UserAction.isAdditive);
        }
    }

    /// <summary>
    /// Feature 1.1 Coordinator:
    /// - Monitors N hotkey (Plugin.AirAssaultHotkey) and UnloadButtonController Right-Click activation.
    /// - Bridges TacticalThreatGridView (heloDomain: true) and TotSyncManager active smoke screens into AirAssaultSolver.
    /// - Tracks pending masked NOE egress routes for HeloRetreatCommand splicing after PlatoonCarryModule.FinalizeUnload.
    /// - Renders cursor telemetry pills and transient status toasts with full HUD screenshot hygiene.
    /// </summary>
    internal class AirAssaultManager : MonoBehaviour
    {
        private static AirAssaultManager _instance;

        private static readonly Dictionary<int, List<Vector3>> PendingEgressByHeloId =
            new Dictionary<int, List<Vector3>>(8);

        private string _toastText = string.Empty;
        private float _toastUntil = -1f;
        private GUIStyle _pillStyle;
        private Texture2D _pillBgTex;
        private Texture2D _pillBorderCyanTex;
        private Texture2D _pillBorderWarnTex;

        public static AirAssaultManager EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_AirAssaultManager");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<AirAssaultManager>();
            }
            return _instance;
        }

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
            if (_pillBgTex != null) Destroy(_pillBgTex);
            if (_pillBorderCyanTex != null) Destroy(_pillBorderCyanTex);
            if (_pillBorderWarnTex != null) Destroy(_pillBorderWarnTex);
        }

        private void OnBattleSceneUnloading()
        {
            PendingEgressByHeloId.Clear();
            _toastText = string.Empty;
            _toastUntil = -1f;
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (plt != null)
                PendingEgressByHeloId.Remove(plt.cachedInstanceID);
        }

        internal static void RegisterPendingEgressRoute(PlatoonCore helo, List<Vector3> egressWaypoints)
        {
            if (helo != null && egressWaypoints != null && egressWaypoints.Count > 0)
                PendingEgressByHeloId[helo.cachedInstanceID] = egressWaypoints;
        }

        internal static void ClearPendingEgressRoute(PlatoonCore helo)
        {
            if (helo != null)
                PendingEgressByHeloId.Remove(helo.cachedInstanceID);
        }

        internal static bool TryConsumePendingEgressRoute(PlatoonCore helo, out List<Vector3> egressWaypoints)
        {
            if (helo != null && PendingEgressByHeloId.TryGetValue(helo.cachedInstanceID, out egressWaypoints))
            {
                PendingEgressByHeloId.Remove(helo.cachedInstanceID);
                return egressWaypoints != null && egressWaypoints.Count > 0;
            }
            egressWaypoints = null;
            return false;
        }

        public void ShowToast(string richMessage, float durationSec = 3.4f)
        {
            _toastText = richMessage ?? string.Empty;
            _toastUntil = Time.unscaledTime + Mathf.Max(0.5f, durationSec);
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            var ua = AirAssaultUserAction.PeekInstance;
            bool alreadyPlotting = ua != null && ua.hasContext;

            if (!alreadyPlotting
                && TacticalEventBus.IsTacticalGameplayInputAllowed()
                && !TacticalEventBus.IsAnyModifierHeld())
            {
                KeyCode key = Plugin.AirAssaultHotkey != null ? Plugin.AirAssaultHotkey.Value : KeyCode.N;
                if (key != KeyCode.None && Input.GetKeyDown(key))
                {
                    TryBeginPlottingForCurrentSelection();
                }
            }
        }

        public bool TryBeginPlottingForCurrentSelection()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            List<PlatoonCore> loadedCarriers = GetSelectedLoadedHeloCarriers();
            if (loadedCarriers.Count > 0)
            {
                var ua = AirAssaultUserAction.instance;
                if (ua != null && InputStateController.active != null)
                {
                    // Warm the helicopter AA threat grid so preview renders with zero delay
                    TacticalThreatGridView.EnsureInstance().RequestSnapshot(heloDomain: true, forceImmediateIfStale: false);
                    InputStateController.active.PushCUA(ua);
                    return true;
                }
                return false;
            }

            // Check if the player selected an empty helicopter / unloaded carrier and give an immediate clear explanation
            bool anyHeloOrCarrier = false;
            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (p != null && p.isNotNull && p.parameters != null && (p.parameters.isHelicopter || p.parameters.isCarrier))
                {
                    anyHeloOrCarrier = true;
                    break;
                }
            }

            if (anyHeloOrCarrier)
            {
                AirAssaultPlanResult emptyCheck = AirAssaultSolver.SolvePlan(
                    default,
                    Float2.Zero,
                    Float2.Zero,
                    hasCarriedInfantry: false,
                    activeSmokeBloomEtaSec: 0f,
                    heloSpeedMps: 60f);
                ShowToast($"<color=#F5BC54><b>⚠ AIR-ASSAULT UNAVAILABLE: {emptyCheck.AbortReason}</b> — Select a loaded heliborne transport</color>", 3.5f);
            }
            return false;
        }

        public static bool IsLoadedHeloCarrier(PlatoonCore plt)
        {
            if (plt == null || !plt.isNotNull || plt.isRetreating || plt.isSlave || plt.parameters == null)
                return false;
            if (!plt.parameters.isHelicopter || !plt.parameters.isCarrier)
                return false;

            var carry = plt.GetComponent<PlatoonCarryModule>();
            return carry != null
                && carry.carryPlt != null
                && carry.state == PlatoonCarryModule.eState.Loaded;
        }

        public static bool CanActivateForCurrentSelection()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            for (int i = 0; i < sel.Count; i++)
            {
                if (IsLoadedHeloCarrier(sel[i]))
                    return true;
            }
            return false;
        }

        public static List<PlatoonCore> GetSelectedLoadedHeloCarriers()
        {
            var result = new List<PlatoonCore>(4);
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null)
                return result;

            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (IsLoadedHeloCarrier(p))
                    result.Add(p);
            }
            return result;
        }

        internal static AirAssaultGridInput CaptureHeloGridInput(bool forceFresh)
        {
            TacticalThreatSnapshot snap = TacticalThreatGridView.EnsureInstance().RequestSnapshot(heloDomain: true, forceImmediateIfStale: forceFresh);
            if (!snap.isValid)
                return default;

            return new AirAssaultGridInput(
                snap.res,
                new Float2(snap.playBounds.min.x, snap.playBounds.min.z),
                new Float2(snap.playBounds.size.x, snap.playBounds.size.z),
                snap.staticFlags,
                snap.threatFlags,
                snap.heights);
        }

        internal static float QueryActiveSmokeBloomEtaNear(Vector3 objectiveWorld)
        {
            var tot = TotSyncManager.EnsureInstance();
            if (tot == null || (Plugin.EnableTotSync != null && !Plugin.EnableTotSync.Value))
                return 0f;

            var strikes = tot.ActiveStrikes;
            if (strikes == null || strikes.Count == 0)
                return 0f;

            float now = Time.time;
            float bestEta = 0f;
            float bestDist = 420f;

            for (int i = 0; i < strikes.Count; i++)
            {
                ActiveFriendlyStrikeRecord s = strikes[i];
                if (s == null || s.category != eTotStrikeCategory.SmokeScreen)
                    continue;

                // Smoke bloom occurs at firstImpact + 2.0s; SolvePlan adds +2.0s touchdown margin (= firstImpact + 4.0s)
                float bloomTime = s.firstImpactGameTime + 2.0f;
                float eta = bloomTime - now;
                if (eta <= 0.1f)
                    continue;

                float dist = Vector3.Distance(objectiveWorld._XZ(), s.targetWorldPos._XZ());
                float captureRadius = Mathf.Max(360f, s.blastRadiusMeters + 180f);
                if (dist <= captureRadius && dist < bestDist)
                {
                    bestDist = dist;
                    bestEta = eta;
                }
            }
            return bestEta;
        }

        internal static AirAssaultPlanResult SolveLivePlanForSelection(
            List<PlatoonCore> carriers,
            Vector3 objectiveWorld,
            bool additive,
            bool forceFreshThreat)
        {
            if (carriers == null || carriers.Count == 0)
                return AirAssaultPlanResult.Invalid(Float2.Zero, new Float2(objectiveWorld.x, objectiveWorld.z), "TRANSPORT EMPTY");

            Vector3 groupOrigin = TacticalPathfinder.ComputeEffectiveGroupOrigin(carriers, additive);
            Float2 start2D = new Float2(groupOrigin.x, groupOrigin.z);
            Float2 obj2D = new Float2(objectiveWorld.x, objectiveWorld.z);

            AirAssaultGridInput gridInput = CaptureHeloGridInput(forceFreshThreat);
            float heloSpeed = Mathf.Max(20f, TotSyncManager.EstimateEffectivePlatoonSpeedMps(carriers[0]));
            float smokeEta = QueryActiveSmokeBloomEtaNear(objectiveWorld);

            return AirAssaultSolver.SolvePlan(
                gridInput,
                start2D,
                obj2D,
                hasCarriedInfantry: true,
                activeSmokeBloomEtaSec: smokeEta,
                heloSpeedMps: heloSpeed);
        }

        public int IssueAirAssaultOrder(List<PlatoonCore> carriers, Vector3 objectiveWorld, bool additive)
        {
            if (carriers == null || carriers.Count == 0)
                return 0;

            AirAssaultPlanResult masterPlan = SolveLivePlanForSelection(carriers, objectiveWorld, additive, forceFreshThreat: true);
            if (!masterPlan.IsValid)
            {
                ShowToast($"<color=#FF7A6E><b>⚠ AIR-ASSAULT ABORTED: {masterPlan.AbortReason}</b></color>", 3.8f);
                return 0;
            }

            Vector3 lzCenter = MapHeightQueries.GetAlignedPosition(
                new Vector3(masterPlan.LandingZone.X, 0f, masterPlan.LandingZone.Z),
                onlyPositive: true);
            Vector3 objCenter = MapHeightQueries.GetAlignedPosition(objectiveWorld, onlyPositive: true);

            // Compute lateral formation axis so multi-helicopter lifts touch down side-by-side without rotor overlap
            Vector3 approachVec = objCenter - TacticalPathfinder.ComputeEffectiveGroupOrigin(carriers, additive);
            approachVec.y = 0f;
            if (approachVec.sqrMagnitude < 1f)
                approachVec = Vector3.forward;
            approachVec.Normalize();
            Vector3 rightAxis = new Vector3(approachVec.z, 0f, -approachVec.x);

            AirAssaultGridInput gridInput = CaptureHeloGridInput(forceFresh: false);
            int issued = 0;

            for (int i = 0; i < carriers.Count; i++)
            {
                PlatoonCore helo = carriers[i];
                if (!IsLoadedHeloCarrier(helo))
                    continue;

                if (!additive)
                {
                    helo.ai.commandStream.ClearStream();
                    helo.events.OnCommandsCleared();
                }

                Vector3 depWorld = TacticalPathfinder.GetPlatoonDeparturePoint(helo, additive);
                float lateralOffset = carriers.Count > 1 ? ((i - (carriers.Count - 1) * 0.5f) * 58f) : 0f;

                Vector3 slotLz = lzCenter;
                if (Mathf.Abs(lateralOffset) > 1f)
                {
                    Vector3 candPad = MapHeightQueries.GetAlignedPosition(lzCenter + rightAxis * lateralOffset, onlyPositive: true);
                    Float2 cand2D = new Float2(candPad.x, candPad.z);
                    if (gridInput.IsValid)
                    {
                        byte st = gridInput.GetStaticFlagsAtWorld(cand2D);
                        byte th = gridInput.GetHeloThreatAtWorld(cand2D);
                        if ((st & AirAssaultSolver.StaticFlag_PassableGround) != 0
                            && (st & AirAssaultSolver.StaticFlag_StealthCover) == 0
                            && (th & AirAssaultSolver.ThreatFlag_KillZone) == 0)
                        {
                            slotLz = candPad;
                        }
                    }
                }

                Vector3 slotObj = carriers.Count > 1
                    ? MapHeightQueries.GetAlignedPosition(objCenter + rightAxis * (lateralOffset * 0.65f), onlyPositive: true)
                    : objCenter;

                var ingressWorld = new List<Vector3>(masterPlan.IngressWaypoints.Count);
                for (int w = 0; w < masterPlan.IngressWaypoints.Count; w++)
                {
                    if (w == masterPlan.IngressWaypoints.Count - 1)
                    {
                        ingressWorld.Add(slotLz);
                    }
                    else
                    {
                        Float2 pt = masterPlan.IngressWaypoints[w];
                        ingressWorld.Add(MapHeightQueries.GetAlignedPosition(new Vector3(pt.X, 0f, pt.Z), onlyPositive: true));
                    }
                }

                var egressWorld = new List<Vector3>(masterPlan.EgressWaypoints.Count);
                for (int w = 0; w < masterPlan.EgressWaypoints.Count; w++)
                {
                    if (w == masterPlan.EgressWaypoints.Count - 1)
                    {
                        egressWorld.Add(MapHeightQueries.GetAlignedPosition(depWorld, onlyPositive: true));
                    }
                    else
                    {
                        Float2 pt = masterPlan.EgressWaypoints[w];
                        egressWorld.Add(MapHeightQueries.GetAlignedPosition(new Vector3(pt.X, 0f, pt.Z), onlyPositive: true));
                    }
                }

                var perHeloPlan = new AirAssaultPlanResult(
                    isValid: true,
                    abortReason: string.Empty,
                    heloStart: new Float2(depWorld.x, depWorld.z),
                    landingZone: new Float2(slotLz.x, slotLz.z),
                    objective: new Float2(slotObj.x, slotObj.z),
                    wasSpiraledFromObjective: masterPlan.WasSpiraledFromObjective,
                    lzOffsetFromObjectiveMeters: masterPlan.LzOffsetFromObjectiveMeters,
                    groundAssaultDistanceMeters: masterPlan.GroundAssaultDistanceMeters,
                    ingressDistanceMeters: masterPlan.IngressDistanceMeters,
                    flightDurationSeconds: masterPlan.FlightDurationSeconds,
                    preHoldSeconds: masterPlan.PreHoldSeconds,
                    exposedKillZoneWaypointCount: masterPlan.ExposedKillZoneWaypointCount,
                    ingressWaypoints: masterPlan.IngressWaypoints,
                    egressWaypoints: masterPlan.EgressWaypoints);

                // Strictly enqueue via AddCommand
                helo.ai.AddCommand(new AirAssaultCommand(perHeloPlan, depWorld, slotLz, slotObj, ingressWorld, egressWorld));
                issued++;
            }

            return issued;
        }

        private void OnGUI()
        {
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint)
                return;

            // Strict HUD Screenshot Hygiene: hide all OnGUI pills and toasts when HUD is hidden (I key / eGUIToggleModes.None)
            if (!TacticalEventBus.IsMainHudVisible())
                return;

            bool hasToast = Time.unscaledTime <= _toastUntil && !string.IsNullOrEmpty(_toastText);
            var ua = AirAssaultUserAction.PeekInstance;
            bool hasPreview = ua != null && ua.hasContext && ua.HasPreview && CursorData.active != null && CursorData.active.isInPlayField;
            if (!hasToast && !hasPreview)
                return;

            Camera cam = null;
            if (hasPreview)
            {
                try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
                if (cam == null) cam = Camera.main;
            }

            float scale = TacticalUiScaler.GetScale();
            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out float virtualW, out _);
            try
            {
                EnsureStyles();

                if (hasToast)
                {
                    float y = TacticalUiScaler.GetTopCenterToastY(isRefitToast: true) + 28f;
                    Rect tr = new Rect((virtualW - 560f) * 0.5f, y, 560f, 24f);
                    GUI.DrawTexture(tr, _pillBgTex);
                    GUI.DrawTexture(new Rect(tr.x, tr.y, tr.width, 1.5f), _pillBorderWarnTex);
                    GUI.Label(tr, _toastText, _pillStyle);
                }

                if (hasPreview && cam != null
                    && TacticalUiScaler.TryProjectWorldToScaledGui(cam, CursorData.active.terrainPosition + Vector3.up * 8f, scale, out Vector2 gp))
                {
                    AirAssaultPlanResult plan = ua.ActivePreviewPlan;
                    string label;
                    Texture2D border;

                    if (!plan.IsValid)
                    {
                        border = _pillBorderWarnTex;
                        label = $"<color=#FF7A6E><b>⚠ NOE AIR-ASSAULT BLOCKED: {plan.AbortReason}</b></color>";
                    }
                    else
                    {
                        border = _pillBorderCyanTex;
                        string aaTag = plan.ExposedKillZoneWaypointCount == 0
                            ? "<color=#6CE89E><b>✓ AA-MASKED NOE</b></color>"
                            : $"<color=#FF8478><b>⚠ {plan.ExposedKillZoneWaypointCount} HOT LEG</b></color>";

                        string lzTag = plan.LzOffsetFromObjectiveMeters > 16f
                            ? $"<color=#6CE89E>LZ +{Mathf.RoundToInt(plan.LzOffsetFromObjectiveMeters)}m DEFILADE</color>"
                            : "<color=#CFD6E0>DIRECT LZ</color>";

                        string totTag = plan.PreHoldSeconds > 0.25f
                            ? $"  •  <color=#F5BC54><b>⏱ SMOKE HOLD +{plan.PreHoldSeconds:F1}s</b></color>"
                            : $"  •  <color=#AAB4C2>ETA {Mathf.RoundToInt(plan.FlightDurationSeconds)}s</color>";

                        label = $"<color=#6CCDF5><b>🚁 NOE INSERTION</b></color>  •  {aaTag}  •  {lzTag}{totTag}";
                    }

                    Rect r = TacticalUiScaler.ResolveNonOverlappingWorldPillRect(new Rect(gp.x - 235f, gp.y - 32f, 470f, 22f));
                    GUI.DrawTexture(r, _pillBgTex);
                    GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), border);
                    GUI.Label(r, label, _pillStyle);
                }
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
                _pillBgTex.SetPixel(0, 0, new Color32(12, 16, 22, 232));
                _pillBgTex.Apply();
            }
            if (_pillBorderCyanTex == null)
            {
                _pillBorderCyanTex = new Texture2D(1, 1);
                _pillBorderCyanTex.SetPixel(0, 0, new Color32(72, 220, 250, 225));
                _pillBorderCyanTex.Apply();
            }
            if (_pillBorderWarnTex == null)
            {
                _pillBorderWarnTex = new Texture2D(1, 1);
                _pillBorderWarnTex.SetPixel(0, 0, new Color32(245, 168, 76, 230));
                _pillBorderWarnTex.Apply();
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

    /// <summary>
    /// Splices the Air-Assault chopper's masked NOE egress route ahead of HeloRetreatCommand's off-map exit point
    /// when PlatoonCarryModule.FinalizeUnload automatically evacuates the empty transport helicopter.
    /// </summary>
    [HarmonyPatch(typeof(HeloRetreatCommand), "GetRetreatDestination")]
    internal static class HeloRetreatMaskedEgressPatch
    {
        private static readonly FieldInfo RetreatRouteField = AccessTools.Field(typeof(HeloRetreatCommand), "retreatRoute");

        private static void Postfix(HeloRetreatCommand __instance, ref Vector3 __result)
        {
            if (__instance == null || __instance.platoon == null || RetreatRouteField == null)
                return;

            if (!AirAssaultManager.TryConsumePendingEgressRoute(__instance.platoon, out List<Vector3> maskedEgress))
                return;

            var combinedRoute = new List<Vector3>(maskedEgress.Count + 3)
            {
                __instance.platoon.GetPosition().PositiveY()
            };

            for (int i = 0; i < maskedEgress.Count; i++)
            {
                Vector3 wp = maskedEgress[i];
                if (Vector3.Distance(combinedRoute[combinedRoute.Count - 1]._XZ(), wp._XZ()) > 12f)
                    combinedRoute.Add(wp);
            }

            if (Vector3.Distance(combinedRoute[combinedRoute.Count - 1]._XZ(), __result._XZ()) > 12f)
                combinedRoute.Add(__result);

            if (combinedRoute.Count >= 2)
            {
                RetreatRouteField.SetValue(__instance, combinedRoute);
                Plugin.DebugLog($"[{__instance.platoon.callsign}] Spliced {maskedEgress.Count}-waypoint NOE masked egress into HeloRetreatCommand.");
            }
        }
    }

    [HarmonyPatch(typeof(AttackMoveUserAction), "Start")]
    internal static class AirAssaultBootstrapPatch
    {
        private static void Postfix()
        {
            _ = AirAssaultManager.EnsureInstance();
            _ = AirAssaultUserAction.instance;
        }
    }
}
