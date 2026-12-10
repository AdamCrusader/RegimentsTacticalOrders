using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Audio;
using birdseye.Regiments.GUI.WorldGUI;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.UserActions.Move;

namespace RegimentsTacticalOrders
{
    internal sealed class BoundingPairSession
    {
        public int sessionId;
        public readonly List<PlatoonCore> elementA = new List<PlatoonCore>(4);
        public readonly List<PlatoonCore> elementB = new List<PlatoonCore>(4);
        public readonly List<Vector3> axisCrests = new List<Vector3>(12);
        public Vector3 finalObjective;
        public Quaternion finalFacing;

        // Element roles: when aIsBounding == true, Element A advances to currentBoundIndex while Element B overwatches;
        // once Element A settles & no combat/suppression freeze is active, aIsBounding flips so Element B leapfrogs ahead!
        public bool aIsBounding;
        public bool initialOverwatchEstablished;
        public int currentBoundIndex;
        public bool combatFreezeActive;
        public bool dissolved;

        private readonly GroupDestinationMaker _gdm = new GroupDestinationMaker();
        private readonly Dictionary<int, Vector3> _assignedPlatoonTargets = new Dictionary<int, Vector3>(8);
        private float _nextStepCheckTime;

        public bool IsPlatoonBoundingNow(PlatoonCore plt)
        {
            if (plt == null) return false;
            if (!initialOverwatchEstablished)
                return elementB.Contains(plt); // Element B moves into initial Crest 0 overwatch first
            return aIsBounding ? elementA.Contains(plt) : elementB.Contains(plt);
        }

        public Vector3 GetAssignedTarget(PlatoonCore plt)
        {
            if (plt != null && _assignedPlatoonTargets.TryGetValue(plt.cachedInstanceID, out Vector3 t))
                return t;
            return finalObjective;
        }

        public void AssignElementDestinations(List<PlatoonCore> elem, Vector3 railTargetCenter, Quaternion facing)
        {
            elem.RemoveAll(p => p == null || !p.isNotNull || p.isRetreating);
            if (elem.Count == 0)
                return;

            if (elem.Count == 1)
            {
                _assignedPlatoonTargets[elem[0].cachedInstanceID] = railTargetCenter;
                IssueLegToPlatoon(elem[0], railTargetCenter, facing);
                return;
            }

            float width = Mathf.Max(80f, elem.Count * 95f);
            List<PltDestination> dests = _gdm.GetDestinations(new List<PlatoonCore>(elem), railTargetCenter, facing, width);
            for (int i = 0; i < dests.Count; i++)
            {
                PlatoonCore p = dests[i].plt;
                if (p == null || !p.isNotNull) continue;
                Vector3 pt = dests[i].isReachable ? dests[i].point : railTargetCenter;
                _assignedPlatoonTargets[p.cachedInstanceID] = pt;
                IssueLegToPlatoon(p, pt, facing);
            }
        }

        private static void IssueLegToPlatoon(PlatoonCore p, Vector3 dest, Quaternion facing)
        {
            p.fireMode?.SwitchTo(eFireMode.FireAtWill);
            var mcp = new MoveCommandParameters
            {
                isReverse = false,
                rotation = facing,
                pfMode = ePathfindingMode.Direct
            };
            PathWalker pw = p.movement.MoveTo(dest, mcp);
            var stream = p.ai?.commandStream;
            if (stream != null)
            {
                var cmd = (stream.activeCommand as BoundingElementCommand)
                       ?? (stream.commands.Count > 0 ? stream.commands[0] as BoundingElementCommand : null);
                cmd?.SyncActiveLeg(dest, pw);
            }
        }

        public void TickCoordinator()
        {
            if (dissolved || Time.time < _nextStepCheckTime)
                return;
            _nextStepCheckTime = Time.time + 0.20f;

            elementA.RemoveAll(p => p == null || !p.isNotNull || p.isRetreating);
            elementB.RemoveAll(p => p == null || !p.isNotNull || p.isRetreating);

            // If one entire element was wiped out, dissolve cleanly so survivors finish via standard Attack-Move
            if (elementA.Count == 0 || elementB.Count == 0)
            {
                BoundingOverwatchCoordinator.EnsureInstance().DissolveSession(this, convertSurvivorsToAttackMove: true);
                return;
            }

            // Audit Fix #5: Suppression & Active-Combat Freeze Guard!
            // Never abandon stationary overwatch accuracy while either element is Suppressed/Panicked or actively exchanging fire!
            combatFreezeActive = IsAnyElementPinnedOrEngaged(elementA) || IsAnyElementPinnedOrEngaged(elementB);

            if (!initialOverwatchEstablished)
            {
                if (AreAllPlatoonsSettled(elementB))
                {
                    if (combatFreezeActive)
                        return;

                    initialOverwatchEstablished = true;
                    aIsBounding = true;
                    currentBoundIndex = Mathf.Min(1, axisCrests.Count - 1);
                    DispatchActiveBoundingElement();
                }
                return;
            }

            List<PlatoonCore> activeBounders = aIsBounding ? elementA : elementB;
            if (!AreAllPlatoonsSettled(activeBounders))
                return;

            // Final convergence check: once currentBoundIndex reached final crest, pull trailing overwatch element up beside lead element!
            if (currentBoundIndex >= axisCrests.Count - 1)
            {
                List<PlatoonCore> trailingOverwatch = aIsBounding ? elementB : elementA;
                if (!AreAllPlatoonsNearFinalObjective(trailingOverwatch))
                {
                    if (combatFreezeActive)
                        return;
                    aIsBounding = !aIsBounding;
                    DispatchActiveBoundingElement();
                    return;
                }

                // Both elements reached and settled on final objective!
                dissolved = true;
                return;
            }

            // Hold swap while suppressed or engaged in direct fire!
            if (combatFreezeActive)
                return;

            // Swap roles: stationary bounding element becomes new Overwatch; trailing Overwatch leapfrogs to next crest!
            aIsBounding = !aIsBounding;
            currentBoundIndex = Mathf.Min(currentBoundIndex + 1, axisCrests.Count - 1);
            DispatchActiveBoundingElement();
        }

        public void DispatchActiveBoundingElement()
        {
            List<PlatoonCore> movers = aIsBounding ? elementA : elementB;
            Vector3 crestCenter = axisCrests[Mathf.Clamp(currentBoundIndex, 0, axisCrests.Count - 1)];

            // Offset Element A (-55m left rail) and Element B (+55m right rail) so neither blocks the other's line of fire!
            Vector3 fwd = finalFacing * Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            float railOffset = aIsBounding ? -58f : 58f;

            Vector3 railCenter = MapHeightQueries.GetAlignedPosition(crestCenter + right * railOffset, onlyPositive: true);
            if (movers.Count > 0 && movers[0].path != null && !movers[0].parameters.isHelicopter && !movers[0].path.IsReachable(railCenter))
            {
                railCenter = crestCenter;
            }

            AssignElementDestinations(movers, railCenter, finalFacing);
        }

        private static bool IsAnyElementPinnedOrEngaged(List<PlatoonCore> elem)
        {
            for (int i = 0; i < elem.Count; i++)
            {
                PlatoonCore p = elem[i];
                if (p == null || !p.isNotNull) continue;
                if (p.suppression != null && p.suppression.currentState >= eSupressionState.Supressed)
                    return true;
                if (p.status != null && (p.status.underFireStatus.isActive || p.status.attackingStatus.isActive))
                    return true;
            }
            return false;
        }

        private bool AreAllPlatoonsSettled(List<PlatoonCore> elem)
        {
            for (int i = 0; i < elem.Count; i++)
            {
                PlatoonCore p = elem[i];
                if (p == null || !p.isNotNull) continue;
                if (p.movement != null && !p.movement.IsDestinationReached())
                {
                    Vector3 tgt = GetAssignedTarget(p);
                    if (Vector3.Distance(p.cachedPositionXZ, tgt._XZ()) > 28f)
                        return false;
                }
            }
            return true;
        }

        private bool AreAllPlatoonsNearFinalObjective(List<PlatoonCore> elem)
        {
            for (int i = 0; i < elem.Count; i++)
            {
                PlatoonCore p = elem[i];
                if (p == null || !p.isNotNull) continue;
                if (Vector3.Distance(p.cachedPositionXZ, finalObjective._XZ()) > 165f)
                    return false;
                if (p.movement != null && !p.movement.IsDestinationReached())
                    return false;
            }
            return true;
        }
    }

    public class BoundingElementCommand : MoveCommand, IActiveTacticalOrderTelemetry
    {
        private readonly BoundingPairSession _session;

        public PlatoonCore Platoon => platoon;
        public bool IsShootAndScoot => true;
        public bool IsPullingBack => false;
        public Vector3 CurrentDestination => _session != null ? _session.GetAssignedTarget(platoon) : point;
        public Vector3 EstimatedFallbackPoint => _session != null ? _session.finalObjective : point;

        internal BoundingPairSession Session => _session;

        public string StatusBadgeText
        {
            get
            {
                if (_session == null) return "▶ BOUNDING";
                bool bounding = _session.IsPlatoonBoundingNow(platoon);
                if (_session.combatFreezeActive)
                    return bounding ? "⏸ CONTACT • HOLDING" : "👁 OVERWATCHING CONTACT";
                return bounding ? "▶ BOUNDING FORWARD" : "👁 HULL-DOWN OVERWATCH";
            }
        }

        internal BoundingElementCommand(BoundingPairSession session, Vector3 finalPoint, MoveCommandParameters mcp)
            : base(finalPoint, mcp)
        {
            _session = session;
        }

        internal void SyncActiveLeg(Vector3 legTarget, PathWalker walker)
        {
            point = legTarget;
            issuedPathWalker = walker;
        }

        public override void OnStart()
        {
            isExecuting = true;
            platoon.fireMode?.SwitchTo(eFireMode.FireAtWill);
            ActiveTacticalOrderRegistry.Register(platoon, this);
        }

        public override void Execute(float deltaTime)
        {
            isExecuting = true;
            _session?.TickCoordinator();
        }

        public override bool IsExecuted()
        {
            if (NullChecks.IsNull(platoon) || platoon.isRetreating || _session == null)
                return true;
            return _session.dissolved;
        }

        public override void OnFinishExecution()
        {
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            base.OnFinishExecution();
        }

        public override void OnAbortExecution()
        {
            ActiveTacticalOrderRegistry.Unregister(platoon, this);
            if (_session != null && !_session.dissolved)
            {
                BoundingOverwatchCoordinator.EnsureInstance().NotifyPlatoonAborted(_session, platoon);
            }
            base.OnAbortExecution();
        }

        public override string Info()
        {
            return "Bounding Overwatch to " + (_session != null ? _session.finalObjective.ToString() : point.ToString());
        }
    }

    /// <summary>
    /// Feature 1C Coordinator: Manages multi-platoon (2+) Bounding Overwatch sessions, dual enemy/topographic
    /// crest bound generation, Alt+Y / Right-Click Y entry, and clean dissolution on manual player override.
    /// </summary>
    internal class BoundingOverwatchCoordinator : MonoBehaviour
    {
        private static BoundingOverwatchCoordinator _instance;
        private readonly List<BoundingPairSession> _sessions = new List<BoundingPairSession>(8);
        private int _nextSessionId = 1;
        private bool _suppressAbortCascade;

        public static BoundingOverwatchCoordinator EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_BoundingOverwatchCoordinator");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<BoundingOverwatchCoordinator>();
            }
            return _instance;
        }

        internal IReadOnlyList<BoundingPairSession> ActiveSessions => _sessions;

        private void Awake()
        {
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += ClearAll;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.BattleSceneUnloading -= ClearAll;
        }

        private void ClearAll()
        {
            _sessions.Clear();
        }

        public static List<PlatoonCore> FilterEligibleCombatPlatoons(IEnumerable<PlatoonCore> raw)
        {
            var list = new List<PlatoonCore>(8);
            if (raw == null) return list;

            foreach (PlatoonCore p in raw)
            {
                if (p == null || !p.isNotNull || p.isRetreating || p.isSlave)
                    continue;
                if (p.parameters.isStatic || p.parameters.isSupply || p.parameters.isUnarmed)
                    continue;
                if (FireAndDisplaceManager.IsPureIndirectArtilleryPlatoon(p))
                    continue;
                list.Add(p);
            }
            return list;
        }

        public static bool CanActivateForCurrentSelection()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count < 2)
                return false;
            return FilterEligibleCombatPlatoons(sel).Count >= 2;
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            for (int i = _sessions.Count - 1; i >= 0; i--)
            {
                if (_sessions[i].dissolved)
                    _sessions.RemoveAt(i);
            }

            // Alt + Y shortcut when 2+ eligible combat platoons are selected!
            if (InputStateController.active != null
                && InputStateController.active.isNormal
                && !InputStateController.active.isInputDisabled)
            {
                bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                bool ctrlHeld = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                KeyCode yKey = Plugin.ShootAndScootHotkey != null ? Plugin.ShootAndScootHotkey.Value : KeyCode.Y;

                if (altHeld && !ctrlHeld && yKey != KeyCode.None && Input.GetKeyDown(yKey) && CanActivateForCurrentSelection())
                {
                    if (BoundingOverwatchUserAction.instance != null)
                        InputStateController.active.PushCUA(BoundingOverwatchUserAction.instance);
                }
            }
        }

        public BoundingPairSession StartBoundingSession(List<PlatoonCore> rawSelection, Vector3 goalWorld)
        {
            List<PlatoonCore> combatPlts = FilterEligibleCombatPlatoons(rawSelection);
            if (combatPlts.Count < 2)
                return null;

            Vector3 alignedGoal = MapHeightQueries.GetAlignedPosition(goalWorld, onlyPositive: true);

            // Partition into Element B (Initial Overwatch: longer-range guns / rear position) and Element A (Initial Bounders)
            var rankedForOverwatch = combatPlts
                .OrderByDescending(p => TacticalMath.GetOurDirectWeaponRangeVs(p, null) * 1.2f + Vector3.Distance(p.cachedPositionXZ, alignedGoal._XZ()) * 0.4f)
                .ToList();

            int overwatchCount = Mathf.Max(1, combatPlts.Count / 2);
            var session = new BoundingPairSession
            {
                sessionId = _nextSessionId++,
                finalObjective = alignedGoal
            };

            for (int i = 0; i < rankedForOverwatch.Count; i++)
            {
                if (i < overwatchCount)
                    session.elementB.Add(rankedForOverwatch[i]);
                else
                    session.elementA.Add(rankedForOverwatch[i]);
            }

            // Compute advance axis & 380m-460m tactical bounds using Dual Crest Solver (Enemy Crest -> Topographic Fallback!)
            Vector3 startCenter = Vector3.zero;
            for (int i = 0; i < combatPlts.Count; i++)
                startCenter += combatPlts[i].cachedPosition;
            startCenter /= combatPlts.Count;

            Vector3 axisDelta = alignedGoal - startCenter;
            axisDelta.y = 0f;
            float totalDist = axisDelta.magnitude;
            Vector3 axisDir = totalDist > 1f ? (axisDelta / totalDist) : combatPlts[0].cachedForwardXZ;
            if (axisDir.sqrMagnitude < 0.01f) axisDir = Vector3.forward;
            axisDir.Normalize();

            session.finalFacing = WPUtils.HorizontalLookAt(axisDir)._Y();

            BuildTacticalBoundCrests(combatPlts, startCenter, alignedGoal, axisDir, totalDist, session.axisCrests);

            // Clear streams and enqueue BoundingElementCommand on all participating platoons
            _suppressAbortCascade = true;
            try
            {
                for (int i = 0; i < combatPlts.Count; i++)
                {
                    PlatoonCore p = combatPlts[i];
                    p.ai.commandStream.ClearStream();
                    p.events.OnCommandsCleared();
                    var mcp = new MoveCommandParameters { rotation = session.finalFacing };
                    p.ai.AddCommand(new BoundingElementCommand(session, alignedGoal, mcp));
                }

                // Dispatch Element B onto Crest 0 (+58m right rail) to establish initial stationary hull-down overwatch!
                Vector3 right = new Vector3(axisDir.z, 0f, -axisDir.x);
                Vector3 crest0 = session.axisCrests[0];
                Vector3 overwatchStartPt = MapHeightQueries.GetAlignedPosition(crest0 + right * 58f, onlyPositive: true);
                if (session.elementB[0].path != null && !session.elementB[0].parameters.isHelicopter && !session.elementB[0].path.IsReachable(overwatchStartPt))
                    overwatchStartPt = crest0;

                session.currentBoundIndex = 0;
                session.initialOverwatchEstablished = false;
                session.AssignElementDestinations(session.elementB, overwatchStartPt, session.finalFacing);
                // Keep Element A stationary in cover until Element B settles on Crest 0 (unless Element B is already within 45m of Crest 0)
                for (int i = 0; i < session.elementA.Count; i++)
                {
                    session.elementA[i].movement?.Stop();
                }
            }
            finally
            {
                _suppressAbortCascade = false;
            }

            _sessions.Add(session);
            VoiceReportsManager.active?.AddVoiceReport(eVoiceReportTypes.Affirmative, combatPlts[0].voiceNationality);
            Plugin.DebugLog($"[BoundingOverwatch] Started session #{session.sessionId}: TeamA={session.elementA.Count}, TeamB={session.elementB.Count}, bounds={session.axisCrests.Count}");
            return session;
        }

        internal static void BuildTacticalBoundCrests(
            List<PlatoonCore> group,
            Vector3 startCenter,
            Vector3 alignedGoal,
            Vector3 axisDir,
            float totalDist,
            List<Vector3> outCrests)
        {
            outCrests.Clear();
            const float BoundStepMeters = 420f;
            int numLegs = Mathf.Clamp(Mathf.CeilToInt(totalDist / BoundStepMeters), 1, 8);
            PlatoonCore samplePlt = group[0];

            Vector3 prevPt = startCenter;
            // Crest 0: immediate nearby firing crest / forward edge (~140m ahead of start) for initial Element B overwatch
            Vector3 initNominal = MapHeightQueries.GetAlignedPosition(
                startCenter + axisDir * Mathf.Min(160f, totalDist * 0.30f),
                onlyPositive: true);
            outCrests.Add(ResolveBestBoundPoint(group, samplePlt, startCenter, initNominal, axisDir));
            prevPt = outCrests[0];

            for (int leg = 1; leg <= numLegs; leg++)
            {
                float t = (float)leg / numLegs;
                Vector3 nominal = (leg == numLegs)
                    ? alignedGoal
                    : MapHeightQueries.GetAlignedPosition(Vector3.Lerp(startCenter, alignedGoal, t), onlyPositive: true);

                Vector3 snapped = (leg == numLegs)
                    ? alignedGoal
                    : ResolveBestBoundPoint(group, samplePlt, prevPt, nominal, axisDir);

                if (Vector3.Distance(snapped._XZ(), prevPt._XZ()) >= 75f || leg == numLegs)
                {
                    outCrests.Add(snapped);
                    prevPt = snapped;
                }
            }

            if (outCrests.Count < 2)
            {
                outCrests.Add(alignedGoal);
            }
        }

        private static Vector3 ResolveBestBoundPoint(
            List<PlatoonCore> group,
            PlatoonCore samplePlt,
            Vector3 legStart,
            Vector3 nominalEnd,
            Vector3 axisDir)
        {
            // 1. Try Enemy-Relative Hull-Down Firing Crest first if spotted enemy lies ahead
            KeyholeCrestResult enemyCrest = TacticalMath.FindKeyholeCrestAlongOrderRay(group, legStart, nominalEnd, null, isShootAndScoot: true);
            if (enemyCrest.found && Vector3.Distance(enemyCrest.crestWorldPos._XZ(), legStart._XZ()) >= 45f)
            {
                return enemyCrest.crestWorldPos;
            }

            // 2. Fallback: Topographic Ridge & Treeline Forward-Edge Solver (works in 100% unspotted fog-of-war!)
            return TacticalMath.FindTopographicOverwatchPoint(samplePlt, legStart, nominalEnd, axisDir);
        }

        internal void NotifyPlatoonAborted(BoundingPairSession session, PlatoonCore abortedPlatoon)
        {
            if (_suppressAbortCascade || session == null || session.dissolved)
                return;

            DissolveSession(session, convertSurvivorsToAttackMove: true, excludePlatoon: abortedPlatoon);
        }

        internal void DissolveSession(BoundingPairSession session, bool convertSurvivorsToAttackMove, PlatoonCore excludePlatoon = null)
        {
            if (session == null || session.dissolved)
                return;

            session.dissolved = true;
            _suppressAbortCascade = true;
            try
            {
                if (convertSurvivorsToAttackMove)
                {
                    ConvertElementSurvivors(session.elementA, session.finalObjective, session.finalFacing, excludePlatoon);
                    ConvertElementSurvivors(session.elementB, session.finalObjective, session.finalFacing, excludePlatoon);
                }
            }
            finally
            {
                _suppressAbortCascade = false;
            }
        }

        private static void ConvertElementSurvivors(List<PlatoonCore> elem, Vector3 goal, Quaternion rot, PlatoonCore exclude)
        {
            for (int i = 0; i < elem.Count; i++)
            {
                PlatoonCore p = elem[i];
                if (p == null || !p.isNotNull || p.isRetreating || p == exclude)
                    continue;

                // Only convert if platoon is still running or queued on our BoundingElementCommand (never clobber a manual player order!)
                var stream = p.ai?.commandStream;
                bool hasBoundingCmd = stream != null
                    && ((stream.activeCommand is BoundingElementCommand)
                        || (stream.commands.Count > 0 && stream.commands[0] is BoundingElementCommand));
                if (hasBoundingCmd)
                {
                    stream.ClearStream();
                    var mcp = new MoveCommandParameters { rotation = rot };
                    p.ai.AddCommand(new AttackMoveCommand(goal, mcp));
                }
            }
        }
    }

    /// <summary>
    /// Contextual aiming mode for Feature 1C: Bounding Overwatch (Alt+Y or Right-Click Shoot & Scoot button with 2+ combat platoons).
    /// Renders parallel Element A / Element B leapfrog rails and snapped crest bound rings while aiming.
    /// </summary>
    public class BoundingOverwatchUserAction : ContextualMoveUserAction, IContextualUserAction
    {
        private static BoundingOverwatchUserAction _instance;

        public new static BoundingOverwatchUserAction instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = Object.FindObjectOfType<BoundingOverwatchUserAction>();
                    if (_instance == null && AttackMoveUserAction.instance != null)
                    {
                        _instance = AttackMoveUserAction.instance.gameObject.AddComponent<BoundingOverwatchUserAction>();
                    }
                }
                return _instance;
            }
        }

        protected override int ConfirmMBID => 0;
        protected override int CancelMBID => 1;

        private LineRenderer _railALine;
        private LineRenderer _railBLine;
        private Material _railMat;
        private readonly List<Vector3> _previewCrests = new List<Vector3>(10);

        public override bool SatisfiesEnterCondition()
        {
            return BoundingOverwatchCoordinator.CanActivateForCurrentSelection();
        }

        public override bool SatisfiesExitCondition()
        {
            if (!BoundingOverwatchCoordinator.CanActivateForCurrentSelection())
                return true;
            return !hasContext;
        }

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

            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
            _railMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3112 };
            _railALine = CreateRailRenderer("Mod_BoundRailA", new Color(0.98f, 0.72f, 0.22f, 0.88f));
            _railBLine = CreateRailRenderer("Mod_BoundRailB", new Color(0.42f, 0.86f, 1.00f, 0.88f));
        }

        private LineRenderer CreateRailRenderer(string name, Color col)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = _railMat;
            lr.widthMultiplier = 2.1f;
            lr.startColor = col;
            lr.endColor = col;
            lr.enabled = false;
            return lr;
        }

        protected override void OnDestroy()
        {
            if (_instance == this) _instance = null;
            if (_railMat != null) Destroy(_railMat);
            base.OnDestroy();
        }

        protected override void SceneUpdate()
        {
            base.SceneUpdate();

            bool show = hasContext && BoundingOverwatchCoordinator.CanActivateForCurrentSelection()
                     && CursorData.active != null && CursorData.active.isInPlayField && TacticalEventBus.IsWorldGuiVisible();

            if (!show)
            {
                HideRails();
                return;
            }

            Vector3 aimPos = (moveState == eMoveState.Idle) ? CursorData.active.terrainPosition : terrainStartPosition;
            var plts = BoundingOverwatchCoordinator.FilterEligibleCombatPlatoons(GameQueries.activePlayer.selection.list);
            if (plts.Count < 2)
            {
                HideRails();
                return;
            }

            Vector3 start = selectionCenterOfMass;
            Vector3 delta = aimPos - start;
            delta.y = 0f;
            float dist = delta.magnitude;
            if (dist < 40f)
            {
                HideRails();
                return;
            }

            Vector3 dir = delta / dist;
            Vector3 right = new Vector3(dir.z, 0f, -dir.x);
            BoundingOverwatchCoordinator.BuildTacticalBoundCrests(plts, start, aimPos, dir, dist, _previewCrests);

            int n = _previewCrests.Count + 1;
            _railALine.positionCount = n;
            _railBLine.positionCount = n;
            _railALine.SetPosition(0, MapHeightQueries.GetAlignedPosition(start - right * 55f, onlyPositive: true) + Vector3.up * 3f);
            _railBLine.SetPosition(0, MapHeightQueries.GetAlignedPosition(start + right * 55f, onlyPositive: true) + Vector3.up * 3f);

            for (int i = 0; i < _previewCrests.Count; i++)
            {
                Vector3 c = _previewCrests[i];
                _railALine.SetPosition(i + 1, MapHeightQueries.GetAlignedPosition(c - right * 55f, onlyPositive: true) + Vector3.up * 3f);
                _railBLine.SetPosition(i + 1, MapHeightQueries.GetAlignedPosition(c + right * 55f, onlyPositive: true) + Vector3.up * 3f);
            }

            _railALine.enabled = true;
            _railBLine.enabled = true;
        }

        private void HideRails()
        {
            if (_railALine != null && _railALine.enabled) _railALine.enabled = false;
            if (_railBLine != null && _railBLine.enabled) _railBLine.enabled = false;
        }

        public override void OnLostContext()
        {
            base.OnLostContext();
            HideRails();
        }

        private void ParseReachableDestinations(IEnumerable<PltDestination> destinations, MoveCommandParameters mcp)
        {
            var list = destinations.ToList();
            if (list.Count == 0)
                return;

            Vector3 goalCenter = Vector3.zero;
            for (int i = 0; i < list.Count; i++)
                goalCenter += list[i].point;
            goalCenter /= list.Count;

            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel != null)
            {
                BoundingOverwatchCoordinator.EnsureInstance().StartBoundingSession(sel, goalCenter);
            }
        }
    }
}
