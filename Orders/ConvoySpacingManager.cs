using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Audio;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Platoons.Damage;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.UserActions;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1.2 Runtime Coordinator: Multi-Platoon 300m Road-March Convoy Spacing &amp; Under-Actual-Fire Road Scatter (;).
    /// - Pressing <c>;</c> (<see cref="Plugin.ConvoyDrillHotkey"/>) with 2+ friendly mobile ground platoons selected toggles
    ///   <c>CONVOY 300M</c> mode on that group.
    /// - Records leader 25m road breadcrumbs and paces trailer speeds (<c>AISpeedMod</c>) + breadcrumb waypoints at 300m
    ///   intervals so fast-moving road columns never accordion-bunch into artillery magnets.
    /// - The instant <c>PlatoonDamage.ReceiveDamage</c> / <c>ReceiveAreaDamage</c> or <c>status.underFireStatus.isActive</c>
    ///   fires on any convoy member (strictly ignoring passive enemy spotting via <see cref="ConvoyDrillSolver.ShouldTriggerUnderFireScatter"/>),
    ///   cancels fast-move, dispatches <c>AttackMoveCommand</c> into validated <c>PlatoonPathController.IsReachable</c>
    ///   lateral scatter slots (+/-135m) facing the Fog-of-War-fair incoming threat bearing, and auto-dissolves convoy lock with a HUD toast.
    /// - Detaches any member immediately if the player manually issues a conflicting order (or individual trailer move),
    ///   dissolving the convoy when &lt; 2 members remain.
    /// </summary>
    internal class ConvoySpacingManager : MonoBehaviour
    {
        internal sealed class ConvoySession
        {
            public int sessionId;
            // members[0] == Convoy Leader; members[1..Count-1] == Spaced Trailers (#2..#N)
            public readonly List<PlatoonCore> members = new List<PlatoonCore>(8);
            public readonly List<Float2> breadcrumbs = new List<Float2>(128);
            public readonly Dictionary<int, Float2> lastAssignedWaypoints = new Dictionary<int, Float2>(8);
            public ePathfindingMode preferredPfMode = ePathfindingMode.TerrainAware;
            public float nextTickTime;
            public bool dissolved;

            public PlatoonCore Leader => members.Count > 0 ? members[0] : null;
        }

        private sealed class ConvoyTelemetryProxy : IActiveTacticalOrderTelemetry
        {
            public PlatoonCore Platoon { get; set; }
            public bool IsShootAndScoot => false;
            public bool IsPullingBack => false;
            public string StatusBadgeText { get; set; }
            public Vector3 CurrentDestination { get; set; }
            public Vector3 EstimatedFallbackPoint { get; set; }
        }

        private struct RecentDamageRecord
        {
            public float gameTime;
            public Float2 incomingThreatDir;
            public bool hasThreatDir;
        }

        private static ConvoySpacingManager _instance;

        private readonly List<ConvoySession> _sessions = new List<ConvoySession>(8);
        private readonly Dictionary<int, ConvoySession> _sessionByPlatoonId = new Dictionary<int, ConvoySession>(32);
        private readonly Dictionary<int, ConvoyTelemetryProxy> _telemetry = new Dictionary<int, ConvoyTelemetryProxy>(32);
        private readonly Dictionary<int, RecentDamageRecord> _recentDamageByPlatoonId = new Dictionary<int, RecentDamageRecord>(32);
        private readonly Dictionary<int, int> _pendingManualClearFrameByPlatoonId = new Dictionary<int, int>(16);

        private readonly List<PlatoonCore> _eligibleScratch = new List<PlatoonCore>(12);
        private readonly List<int> _pendingClearConsumeScratch = new List<int>(16);

        private int _nextSessionId = 1;
        private bool _suppressInternalCommandCallbacks;

        private string _toastText = string.Empty;
        private float _toastUntil = -1f;
        private GUIStyle _toastStyle;
        private Texture2D _toastBgTex;
        private Texture2D _toastBorderGreenTex;
        private Texture2D _toastBorderAlertTex;

        private static readonly float[] ScatterFallbackDistances = { 135f, 100f, 170f, 75f };
        private static readonly float[] ScatterFallbackAnglesDeg = { 0f, 22f, -22f, 42f, -42f };

        public static ConvoySpacingManager EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_ConvoySpacingManager");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<ConvoySpacingManager>();
            }
            return _instance;
        }

        internal IReadOnlyList<ConvoySession> ActiveSessions => _sessions;

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.PlayerCommandReceived += OnPlayerCommandReceived;
            TacticalEventBus.PlayerCommandsCleared += OnPlayerCommandsCleared;
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.PlayerCommandReceived -= OnPlayerCommandReceived;
            TacticalEventBus.PlayerCommandsCleared -= OnPlayerCommandsCleared;
            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            if (_toastBgTex != null) Destroy(_toastBgTex);
            if (_toastBorderGreenTex != null) Destroy(_toastBorderGreenTex);
            if (_toastBorderAlertTex != null) Destroy(_toastBorderAlertTex);
        }

        private void OnBattleSceneUnloading()
        {
            for (int i = _sessions.Count - 1; i >= 0; i--)
            {
                ConvoySession s = _sessions[i];
                if (s != null)
                {
                    s.dissolved = true;
                    for (int m = 0; m < s.members.Count; m++)
                        ResetPlatoonSpeedAndTelemetry(s.members[m]);
                }
            }
            _sessions.Clear();
            _sessionByPlatoonId.Clear();
            _telemetry.Clear();
            _recentDamageByPlatoonId.Clear();
            _pendingManualClearFrameByPlatoonId.Clear();
            _toastText = string.Empty;
            _toastUntil = -1f;
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (plt == null)
                return;

            int id = plt.cachedInstanceID;
            _recentDamageByPlatoonId.Remove(id);
            _pendingManualClearFrameByPlatoonId.Remove(id);

            if (_sessionByPlatoonId.TryGetValue(id, out ConvoySession session))
            {
                DetachPlatoonFromSession(session, plt, stopTrailerMovement: false);
            }
            else
            {
                ClearTelemetry(plt, id);
            }
        }

        public static bool IsFeatureEnabled()
        {
            return Plugin.EnableConvoySpacing == null || Plugin.EnableConvoySpacing.Value;
        }

        public static bool IsEligibleConvoyPlatoon(PlatoonCore p)
        {
            if (p == null || !p.isNotNull || !p.isPlayerPlatoon || p.isRetreating || p.isSlave)
                return false;

            var prm = p.parameters;
            if (prm == null || prm.isStatic || prm.isHelicopter)
                return false;

            return true;
        }

        public static bool CanActivateForCurrentSelection()
        {
            if (!IsFeatureEnabled())
                return false;

            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count < 2)
                return false;

            int eligible = 0;
            for (int i = 0; i < sel.Count; i++)
            {
                if (IsEligibleConvoyPlatoon(sel[i]))
                {
                    eligible++;
                    if (eligible >= 2)
                        return true;
                }
            }
            return false;
        }

        public static bool IsAnySelectedInConvoy()
        {
            if (_instance == null || _instance._sessionByPlatoonId.Count == 0)
                return false;

            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (p != null && p.isNotNull && _instance._sessionByPlatoonId.ContainsKey(p.cachedInstanceID))
                    return true;
            }
            return false;
        }

        public static void FillEligibleGroundPlatoons(IList<PlatoonCore> raw, List<PlatoonCore> outList)
        {
            outList.Clear();
            if (raw == null)
                return;

            for (int i = 0; i < raw.Count; i++)
            {
                PlatoonCore p = raw[i];
                if (IsEligibleConvoyPlatoon(p) && !outList.Contains(p))
                    outList.Add(p);
            }
        }

        public void ShowToast(string richMessage, float durationSec = 3.2f)
        {
            _toastText = richMessage ?? string.Empty;
            _toastUntil = Time.unscaledTime + Mathf.Max(0.5f, durationSec);
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            if (!IsFeatureEnabled())
            {
                if (_sessions.Count > 0)
                    DissolveAllSessions();
                return;
            }

            if (TacticalEventBus.IsTacticalGameplayInputAllowed()
                && !TacticalEventBus.IsAnyModifierIncludingShiftHeld())
            {
                KeyCode key = Plugin.ConvoyDrillHotkey != null ? Plugin.ConvoyDrillHotkey.Value : KeyCode.Semicolon;
                if (key != KeyCode.None && Input.GetKeyDown(key))
                {
                    ToggleConvoyForCurrentSelection();
                }
            }

            float now = Time.time;
            for (int i = _sessions.Count - 1; i >= 0; i--)
            {
                ConvoySession session = _sessions[i];
                if (session == null || session.dissolved)
                {
                    _sessions.RemoveAt(i);
                    continue;
                }

                TickSession(session, now);

                if (session.dissolved)
                {
                    _sessions.RemoveAt(i);
                }
            }
        }

        private void LateUpdate()
        {
            if (_pendingManualClearFrameByPlatoonId.Count == 0)
                return;

            // Any platoon whose command stream was manually cleared (e.g. X Stop / CancelOrder) without a
            // group forward MoveCommand arriving on the same frame is cleanly detached so we never override Stop!
            int frame = Time.frameCount;
            _pendingClearConsumeScratch.Clear();
            foreach (var kv in _pendingManualClearFrameByPlatoonId)
            {
                if (kv.Value <= frame)
                    _pendingClearConsumeScratch.Add(kv.Key);
            }

            for (int i = 0; i < _pendingClearConsumeScratch.Count; i++)
            {
                int pltId = _pendingClearConsumeScratch[i];
                _pendingManualClearFrameByPlatoonId.Remove(pltId);
                if (_sessionByPlatoonId.TryGetValue(pltId, out ConvoySession session))
                {
                    PlatoonCore member = FindMemberById(session, pltId);
                    if (member != null)
                    {
                        Plugin.DebugLog($"[Convoy] Manual Stop/Clear on '{member.callsign}' -> detaching from convoy #{session.sessionId}.");
                        DetachPlatoonFromSession(session, member, stopTrailerMovement: false);
                    }
                }
            }
        }

        public void ToggleConvoyForCurrentSelection()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            FillEligibleGroundPlatoons(sel, _eligibleScratch);

            if (_eligibleScratch.Count < 2)
            {
                // If the player selected a single platoon currently inside an active convoy and pressed ';', detach/toggle it off
                if (_eligibleScratch.Count == 1
                    && _sessionByPlatoonId.TryGetValue(_eligibleScratch[0].cachedInstanceID, out ConvoySession singleSess)
                    && !singleSess.dissolved)
                {
                    DissolveSession(singleSess, stopTrailers: false);
                    ShowToast("<color=#CFD6E0><b>⛓ CONVOY 300M: OFF — COLUMN LOCK RELEASED</b></color>", 2.8f);
                    return;
                }

                if (sel != null && sel.Count > 0)
                {
                    ShowToast("<color=#F5BC54><b>⚠ CONVOY 300M REQUIRES 2+ GROUND PLATOONS</b></color>", 3.0f);
                }
                return;
            }

            // Toggle OFF if all selected eligible platoons already form the same active convoy session
            if (AreExactMembersOfSameActiveSession(_eligibleScratch, out ConvoySession existingSame))
            {
                DissolveSession(existingSame, stopTrailers: false);
                ShowToast("<color=#CFD6E0><b>⛓ CONVOY 300M: OFF — COLUMN LOCK RELEASED</b></color>", 2.8f);
                return;
            }

            StartConvoySession(_eligibleScratch);
        }

        private bool AreExactMembersOfSameActiveSession(List<PlatoonCore> group, out ConvoySession matchedSession)
        {
            matchedSession = null;
            if (group == null || group.Count < 2)
                return false;

            if (!_sessionByPlatoonId.TryGetValue(group[0].cachedInstanceID, out ConvoySession candidate)
                || candidate == null
                || candidate.dissolved
                || candidate.members.Count != group.Count)
            {
                return false;
            }

            for (int i = 1; i < group.Count; i++)
            {
                if (!_sessionByPlatoonId.TryGetValue(group[i].cachedInstanceID, out ConvoySession s) || s != candidate)
                    return false;
            }

            matchedSession = candidate;
            return true;
        }

        internal ConvoySession StartConvoySession(List<PlatoonCore> group)
        {
            if (group == null || group.Count < 2)
                return null;

            // Detach selected platoons from any previous convoy sessions first
            for (int i = 0; i < group.Count; i++)
            {
                PlatoonCore p = group[i];
                if (_sessionByPlatoonId.TryGetValue(p.cachedInstanceID, out ConvoySession oldSess))
                {
                    DetachPlatoonFromSession(oldSess, p, stopTrailerMovement: false);
                }
            }

            // Determine column march axis so the front-most platoon becomes Leader (members[0])
            Vector3 marchAxis = ResolveInitialMarchAxis(group, out ePathfindingMode detectedPfMode);
            Vector3 centerXZ = Vector3.zero;
            for (int i = 0; i < group.Count; i++)
                centerXZ += group[i].cachedPositionXZ;
            centerXZ /= group.Count;

            var ordered = new List<PlatoonCore>(group);
            ordered.Sort((a, b) =>
            {
                float projA = Vector3.Dot(a.cachedPositionXZ - centerXZ, marchAxis);
                float projB = Vector3.Dot(b.cachedPositionXZ - centerXZ, marchAxis);
                return projB.CompareTo(projA); // Front-most first
            });

            var session = new ConvoySession
            {
                sessionId = _nextSessionId++,
                preferredPfMode = detectedPfMode,
                nextTickTime = 0f
            };

            for (int i = 0; i < ordered.Count; i++)
            {
                PlatoonCore p = ordered[i];
                session.members.Add(p);
                _sessionByPlatoonId[p.cachedInstanceID] = session;
                _pendingManualClearFrameByPlatoonId.Remove(p.cachedInstanceID);
            }

            SeedInitialBreadcrumbs(session, marchAxis);

            // Ensure the leader runs at full 1.0x speed while trailers begin 300m interval pacing immediately
            PlatoonCore leader = session.Leader;
            if (leader != null && leader.movement?.AISpeedMod != null)
            {
                leader.movement.AISpeedMod.value = 1f;
                leader.movement.AISpeedMod.active = true;
            }

            _sessions.Add(session);
            RefreshSessionTelemetry(session);
            PaceFollowers(session);

            TacticalOrderWorldHUD.EnsureInstance();
            VoiceReportsManager.active?.AddVoiceReport(eVoiceReportTypes.Affirmative, leader.voiceNationality);
            ShowToast(
                $"<color=#6CE89E><b>⛓ CONVOY 300M: ON ({session.members.Count} PLATOONS • 300M ROAD SPACING & SCATTER)</b></color>",
                3.4f);
            Plugin.DebugLog($"[Convoy] Started session #{session.sessionId} with {session.members.Count} platoons (leader='{leader.callsign}', pf={session.preferredPfMode}).");
            return session;
        }

        private static Vector3 ResolveInitialMarchAxis(List<PlatoonCore> group, out ePathfindingMode pfMode)
        {
            pfMode = ePathfindingMode.TerrainAware;
            Vector3 centerXZ = Vector3.zero;
            Vector3 avgFwd = Vector3.zero;

            for (int i = 0; i < group.Count; i++)
            {
                centerXZ += group[i].cachedPositionXZ;
                avgFwd += group[i].cachedForwardXZ;
            }
            centerXZ /= group.Count;

            for (int i = 0; i < group.Count; i++)
            {
                Command active = group[i].ai?.commandStream?.activeCommand;
                if (active != null && active.GetType() == typeof(MoveCommand))
                {
                    var mc = (MoveCommand)active;
                    pfMode = mc.mcp.pfMode;
                    Vector3 toGoal = mc.point._XZ() - centerXZ;
                    toGoal.y = 0f;
                    if (toGoal.sqrMagnitude > 25f)
                        return toGoal.normalized;
                }
            }

            avgFwd.y = 0f;
            if (avgFwd.sqrMagnitude > 0.01f)
                return avgFwd.normalized;

            return Vector3.forward;
        }

        private static void SeedInitialBreadcrumbs(ConvoySession session, Vector3 marchAxis)
        {
            session.breadcrumbs.Clear();
            PlatoonCore leader = session.Leader;
            if (leader == null)
                return;

            var leaderPos = new Float2(leader.cachedPosition.x, leader.cachedPosition.z);
            var fwd2D = new Float2(marchAxis.x, marchAxis.z).Normalized();
            if (fwd2D.LengthSq < 1e-4f)
                fwd2D = new Float2(0f, 1f);

            // Seed a clean rearward baseline point behind the rear-most member so initial 300m trail extrapolation
            // aligns smoothly with the column's actual road axis
            float maxRearProj = 50f;
            for (int i = 1; i < session.members.Count; i++)
            {
                PlatoonCore m = session.members[i];
                var mPos = new Float2(m.cachedPosition.x, m.cachedPosition.z);
                float rearProj = Float2.Dot(leaderPos - mPos, fwd2D);
                if (rearProj > maxRearProj)
                    maxRearProj = rearProj;
            }

            Float2 tailSeed = leaderPos - fwd2D * maxRearProj;
            session.breadcrumbs.Add(tailSeed);
            ConvoyDrillSolver.TryAppendLeaderBreadcrumb(
                session.breadcrumbs,
                leaderPos,
                maxFollowers: session.members.Count - 1,
                minStepMeters: ConvoyDrillSolver.DefaultBreadcrumbStepMeters,
                spacingMeters: ConvoyDrillSolver.DefaultSpacingMeters);
        }

        private void OnPlayerCommandsCleared(PlatoonCore plt)
        {
            if (_suppressInternalCommandCallbacks || plt == null)
                return;

            int id = plt.cachedInstanceID;
            if (_sessionByPlatoonId.ContainsKey(id))
            {
                _pendingManualClearFrameByPlatoonId[id] = Time.frameCount;
            }
        }

        private void OnPlayerCommandReceived(PlatoonCore plt, Command cmd)
        {
            if (_suppressInternalCommandCallbacks || plt == null || cmd == null)
                return;

            int id = plt.cachedInstanceID;
            if (!_sessionByPlatoonId.TryGetValue(id, out ConvoySession session) || session == null || session.dissolved)
                return;

            bool isPureForwardMove = cmd.GetType() == typeof(MoveCommand) && !((MoveCommand)cmd).mcp.isReverse;

            // 1. Any non-march / combat / tactical order (AttackMove, Reverse, Shoot&Scoot, Bounding, Resupply, Unload, etc.)
            //    immediately detaches the platoon so ConvoySpacingManager never fights player tactical commands!
            if (!isPureForwardMove)
            {
                _pendingManualClearFrameByPlatoonId.Remove(id);
                Plugin.DebugLog($"[Convoy] Tactical/non-march command '{cmd.GetType().Name}' on '{plt.callsign}' -> detaching from convoy #{session.sessionId}.");
                DetachPlatoonFromSession(session, plt, stopTrailerMovement: false);
                return;
            }

            var moveCmd = (MoveCommand)cmd;

            // 2. Leader received a new forward road-march MoveCommand -> keep convoy active and adopt pfMode!
            if (plt == session.Leader)
            {
                _pendingManualClearFrameByPlatoonId.Remove(id);
                session.preferredPfMode = moveCmd.mcp.pfMode;
                if (session.breadcrumbs.Count <= 2)
                {
                    Vector3 toGoal = moveCmd.point._XZ() - plt.cachedPositionXZ;
                    toGoal.y = 0f;
                    if (toGoal.sqrMagnitude > 25f)
                    {
                        SeedInitialBreadcrumbs(session, toGoal.normalized);
                    }
                }
                session.nextTickTime = 0f;
                return;
            }

            // 3. A Follower received a forward MoveCommand:
            //    - If the Convoy Leader is ALSO currently selected (player issued a group Move / Fast-Move to the whole convoy),
            //      absorb this follower's clumped group destination and pace it at 300m behind the Leader instead!
            //    - If the Convoy Leader is NOT selected (player individually clicked this follower to send it elsewhere),
            //      immediately detach this follower so it obeys the player's click 100%!
            if (IsPlatoonCurrentlySelected(session.Leader))
            {
                _pendingManualClearFrameByPlatoonId.Remove(id);
                session.preferredPfMode = moveCmd.mcp.pfMode;
                session.lastAssignedWaypoints.Remove(id);
                session.nextTickTime = 0f;
            }
            else
            {
                _pendingManualClearFrameByPlatoonId.Remove(id);
                Plugin.DebugLog($"[Convoy] Individual move command on follower '{plt.callsign}' -> detaching from convoy #{session.sessionId}.");
                DetachPlatoonFromSession(session, plt, stopTrailerMovement: false);
            }
        }

        private static bool IsPlatoonCurrentlySelected(PlatoonCore plt)
        {
            if (plt == null)
                return false;

            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null)
                return false;

            for (int i = 0; i < sel.Count; i++)
            {
                if (sel[i] == plt)
                    return true;
            }
            return false;
        }

        private void TickSession(ConvoySession session, float now)
        {
            // Prune dead, null, or retreating platoons
            bool removedLeader = false;
            for (int i = session.members.Count - 1; i >= 0; i--)
            {
                PlatoonCore m = session.members[i];
                if (m == null || !m.isNotNull || m.isRetreating)
                {
                    if (i == 0)
                        removedLeader = true;

                    if (m != null)
                    {
                        _sessionByPlatoonId.Remove(m.cachedInstanceID);
                        _pendingManualClearFrameByPlatoonId.Remove(m.cachedInstanceID);
                        session.lastAssignedWaypoints.Remove(m.cachedInstanceID);
                        ResetPlatoonSpeedAndTelemetry(m);
                    }
                    session.members.RemoveAt(i);
                }
            }

            if (session.members.Count < 2)
            {
                DissolveSession(session, stopTrailers: false);
                return;
            }

            if (removedLeader)
            {
                PlatoonCore promotedLeader = session.Leader;
                if (promotedLeader != null && promotedLeader.isNotNull)
                {
                    if (promotedLeader.movement?.AISpeedMod != null)
                    {
                        promotedLeader.movement.AISpeedMod.value = 1f;
                        promotedLeader.movement.AISpeedMod.active = true;
                    }
                    Vector3 axis = promotedLeader.cachedForwardXZ.sqrMagnitude > 0.01f
                        ? promotedLeader.cachedForwardXZ.normalized
                        : Vector3.forward;
                    SeedInitialBreadcrumbs(session, axis);
                }
            }

            // Every-frame Under-Actual-Fire scatter check (zero latency on contact!)
            if (TryEvaluateAndExecuteScatter(session, now))
                return;

            if (now < session.nextTickTime)
                return;

            session.nextTickTime = now + 0.20f;

            PlatoonCore leader = session.Leader;
            var leaderPos = new Float2(leader.cachedPosition.x, leader.cachedPosition.z);
            ConvoyDrillSolver.TryAppendLeaderBreadcrumb(
                session.breadcrumbs,
                leaderPos,
                maxFollowers: session.members.Count - 1,
                minStepMeters: ConvoyDrillSolver.DefaultBreadcrumbStepMeters,
                spacingMeters: ConvoyDrillSolver.DefaultSpacingMeters);

            PaceFollowers(session);
            RefreshSessionTelemetry(session);
        }

        private void PaceFollowers(ConvoySession session)
        {
            int followerCount = session.members.Count - 1;
            if (followerCount <= 0)
                return;

            PlatoonCore leader = session.Leader;
            if (leader != null && leader.movement?.AISpeedMod != null)
            {
                leader.movement.AISpeedMod.value = 1f;
                leader.movement.AISpeedMod.active = true;
            }

            bool leaderMoving = leader != null
                             && leader.movement != null
                             && (!leader.movement.IsDestinationReached()
                                 || (leader.ai?.commandStream?.activeCommand != null));

            Float2[] exactSlots = ConvoyDrillSolver.ComputeConvoyTrailPositions(
                session.breadcrumbs,
                followerCount,
                ConvoyDrillSolver.DefaultSpacingMeters);

            float prevArcDepth = 0f;
            for (int k = 0; k < followerCount; k++)
            {
                PlatoonCore follower = session.members[k + 1];
                if (follower == null || !follower.isNotNull || follower.movement == null || follower.ai == null)
                    continue;

                var followerPos = new Float2(follower.cachedPosition.x, follower.cachedPosition.z);
                float followerArcDepth = ConvoyDrillSolver.MeasureArcDepthBehindLeader(session.breadcrumbs, followerPos);
                float targetArcDepth = (k + 1) * ConvoyDrillSolver.DefaultSpacingMeters;

                PlatoonCore aheadPlt = session.members[k];
                var aheadPos = new Float2(aheadPlt.cachedPosition.x, aheadPlt.cachedPosition.z);
                float euclideanGap = Float2.Distance(followerPos, aheadPos);
                float arcGap = Mathf.Max(0f, followerArcDepth - prevArcDepth);
                float effectiveGap = Mathf.Max(euclideanGap, arcGap);
                prevArcDepth = followerArcDepth;

                Float2 slot2D = exactSlots[k];
                float distToSlot = Float2.Distance(followerPos, slot2D);

                // Never reverse 180 deg backward when starting clumped ahead of our 300m slot:
                // hold in place until the leader pulls ahead along the road!
                if (followerArcDepth < targetArcDepth - 35f)
                {
                    HaltFollowerInPlace(session, follower);
                    continue;
                }

                float speedFactor = ConvoyDrillSolver.ComputeFollowerSpeedFactor(
                    effectiveGap,
                    distToSlot,
                    leaderMoving,
                    ConvoyDrillSolver.DefaultSpacingMeters);

                if (speedFactor <= 0.05f || (!leaderMoving && distToSlot <= 20f))
                {
                    HaltFollowerInPlace(session, follower);
                    continue;
                }

                if (follower.movement.AISpeedMod != null)
                {
                    follower.movement.AISpeedMod.value = Mathf.Clamp(speedFactor, 0.15f, 1.0f);
                    follower.movement.AISpeedMod.active = true;
                }

                // While the leader is actively moving, aim ~110m ahead of the follower's exact 300m slot along the
                // leader's breadcrumb polyline so PathRun never triggers premature brakingDistance stutter!
                Float2 aim2D = slot2D;
                if (leaderMoving)
                {
                    float lookaheadDepth = Mathf.Max(45f, targetArcDepth - 110f);
                    aim2D = SampleBreadcrumbAtArcDepth(session.breadcrumbs, lookaheadDepth);
                }

                int fId = follower.cachedInstanceID;
                bool needsNewOrder = !session.lastAssignedWaypoints.TryGetValue(fId, out Float2 prevAim)
                                  || Float2.Distance(prevAim, aim2D) > 28f
                                  || follower.movement.IsDestinationReached();

                if (needsNewOrder && Float2.Distance(followerPos, aim2D) > 18f)
                {
                    if (TryResolveReachableTrailPoint(follower, aim2D, out Vector3 worldDest))
                    {
                        session.lastAssignedWaypoints[fId] = aim2D;
                        DispatchInternalFollowerMove(follower, worldDest, session.preferredPfMode);
                    }
                }
            }
        }

        private static Float2 SampleBreadcrumbAtArcDepth(IReadOnlyList<Float2> breadcrumbs, float arcDepthMeters)
        {
            if (breadcrumbs == null || breadcrumbs.Count == 0)
                return Float2.Zero;
            Float2[] single = ConvoyDrillSolver.ComputeConvoyTrailPositions(breadcrumbs, followerCount: 1, spacingMeters: Mathf.Max(2f, arcDepthMeters));
            return single.Length > 0 ? single[0] : breadcrumbs[breadcrumbs.Count - 1];
        }

        private static bool TryResolveReachableTrailPoint(PlatoonCore plt, Float2 target2D, out Vector3 reachableWorld)
        {
            reachableWorld = MapHeightQueries.GetAlignedPosition(new Vector3(target2D.X, 0f, target2D.Z), onlyPositive: true);
            if (plt.path == null || plt.path.IsReachable(reachableWorld))
                return true;

            if (NavQueries.TryGetPosition(reachableWorld, out Vector3 nudged, 95f, eNavQueryType.Any)
                && plt.path.IsReachable(nudged))
            {
                reachableWorld = MapHeightQueries.GetAlignedPosition(nudged, onlyPositive: true);
                return true;
            }

            return false;
        }

        private void HaltFollowerInPlace(ConvoySession session, PlatoonCore follower)
        {
            if (follower.movement?.AISpeedMod != null)
            {
                follower.movement.AISpeedMod.value = 1f;
                follower.movement.AISpeedMod.active = true;
            }

            session.lastAssignedWaypoints.Remove(follower.cachedInstanceID);

            bool hasActiveCmd = follower.ai?.commandStream != null
                             && (follower.ai.commandStream.activeCommand != null
                                 || follower.ai.commandStream.commands.Count > 0);
            bool movingNow = follower.movement != null && !follower.movement.IsDestinationReached();

            if (hasActiveCmd || movingNow)
            {
                _suppressInternalCommandCallbacks = true;
                try
                {
                    follower.ai?.commandStream?.ClearStream();
                    follower.movement?.Stop(hardStop: false);
                }
                finally
                {
                    _suppressInternalCommandCallbacks = false;
                }
            }
        }

        private void DispatchInternalFollowerMove(PlatoonCore follower, Vector3 worldDest, ePathfindingMode pfMode)
        {
            _suppressInternalCommandCallbacks = true;
            try
            {
                follower.ai.commandStream.ClearStream();
                var mcp = new MoveCommandParameters
                {
                    isReverse = false,
                    pfMode = pfMode,
                    doMounted = true
                };
                // Strictly enqueue via AddCommand (never mutate commands.Insert(0, ...))
                follower.ai.AddCommand(new MoveCommand(worldDest, mcp));
            }
            finally
            {
                _suppressInternalCommandCallbacks = false;
            }
        }

        internal void NotifyPlatoonActualDamage(PlatoonCore victim, Float2 incomingThreatDir, bool hasThreatDir)
        {
            if (victim == null || !victim.isNotNull || !victim.isPlayerPlatoon || victim.isRetreating)
                return;

            float now = Time.time;
            var rec = new RecentDamageRecord
            {
                gameTime = now,
                incomingThreatDir = incomingThreatDir,
                hasThreatDir = hasThreatDir && incomingThreatDir.LengthSq > 1e-4f
            };

            _recentDamageByPlatoonId[victim.cachedInstanceID] = rec;

            PlatoonCore effectiveMember = victim;
            if (victim.isSlave && victim.coyLeader != null && victim.coyLeader.isNotNull)
            {
                effectiveMember = victim.coyLeader;
                _recentDamageByPlatoonId[effectiveMember.cachedInstanceID] = rec;
            }

            // Zero-delay immediate scatter the exact instant ReceiveDamage / ReceiveAreaDamage strikes an active convoy!
            if (_sessionByPlatoonId.TryGetValue(effectiveMember.cachedInstanceID, out ConvoySession session)
                && session != null
                && !session.dissolved)
            {
                TryEvaluateAndExecuteScatter(session, now);
            }
        }

        private bool TryEvaluateAndExecuteScatter(ConvoySession session, float now)
        {
            bool anyUnderFire = false;
            bool anyDamagedLast2Sec = false;
            bool anyMerelySpottedEnemy = false;

            PlatoonCore triggeredMember = null;
            Float2 bestHitThreatDir = Float2.Zero;
            bool hasHitThreatDir = false;

            for (int i = 0; i < session.members.Count; i++)
            {
                PlatoonCore m = session.members[i];
                if (m == null || !m.isNotNull || m.isRetreating)
                    continue;

                if (IsPlatoonOrCompanySlaveUnderFire(m))
                {
                    anyUnderFire = true;
                    if (triggeredMember == null)
                        triggeredMember = m;
                }

                if (_recentDamageByPlatoonId.TryGetValue(m.cachedInstanceID, out RecentDamageRecord dmgRec)
                    && (now - dmgRec.gameTime) <= ConvoyDrillSolver.RecentDamageWindowSeconds)
                {
                    anyDamagedLast2Sec = true;
                    triggeredMember = m;
                    if (dmgRec.hasThreatDir && !hasHitThreatDir)
                    {
                        bestHitThreatDir = dmgRec.incomingThreatDir;
                        hasHitThreatDir = true;
                    }
                }

                if (!anyMerelySpottedEnemy && TacticalMath.HasAnySpottedEnemy(m))
                {
                    anyMerelySpottedEnemy = true;
                }
            }

            if (!ConvoyDrillSolver.ShouldTriggerUnderFireScatter(anyUnderFire, anyDamagedLast2Sec, anyMerelySpottedEnemy))
                return false;

            ExecuteUnderFireScatter(session, triggeredMember ?? session.Leader, bestHitThreatDir, hasHitThreatDir);
            return true;
        }

        private static bool IsPlatoonOrCompanySlaveUnderFire(PlatoonCore p)
        {
            if (p == null || !p.isNotNull)
                return false;

            if (p.status != null && (p.status.underFireStatus.isActive || p.status.underIndirectFireStatus.isActive))
                return true;

            var slaves = p.leaderModule?.slavePlts;
            if (slaves != null)
            {
                for (int s = 0; s < slaves.Count; s++)
                {
                    PlatoonCore sl = slaves[s];
                    if (sl != null && sl.isNotNull && sl.status != null
                        && (sl.status.underFireStatus.isActive || sl.status.underIndirectFireStatus.isActive))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ExecuteUnderFireScatter(
            ConvoySession session,
            PlatoonCore contactMember,
            Float2 recordedHitDir,
            bool hasRecordedHitDir)
        {
            if (session == null || session.dissolved || session.members.Count == 0)
                return;

            var scatterMembers = new List<PlatoonCore>(session.members);
            Float2 incomingThreatDir = ResolveFairIncomingThreatDirection(session, contactMember, recordedHitDir, hasRecordedHitDir);

            var memberPositions = new Float2[scatterMembers.Count];
            for (int i = 0; i < scatterMembers.Count; i++)
            {
                Vector3 pos = scatterMembers[i].cachedPosition;
                memberPositions[i] = new Float2(pos.x, pos.z);
            }

            Float2[] rawScatterSlots = ConvoyDrillSolver.ComputeLateralScatterSlots(
                memberPositions,
                incomingThreatDir,
                ConvoyDrillSolver.DefaultLateralScatterMeters);

            // Auto-dissolve convoy lock BEFORE dispatching AttackMoveCommands so members return to free tactical control
            DissolveSession(session, stopTrailers: false);

            var threatVec3 = new Vector3(incomingThreatDir.X, 0f, incomingThreatDir.Z);
            if (threatVec3.sqrMagnitude < 0.001f)
                threatVec3 = Vector3.forward;
            Quaternion faceThreatRot = WPUtils.HorizontalLookAt(threatVec3)._Y();

            _suppressInternalCommandCallbacks = true;
            try
            {
                for (int i = 0; i < scatterMembers.Count; i++)
                {
                    PlatoonCore plt = scatterMembers[i];
                    if (plt == null || !plt.isNotNull || plt.isRetreating || plt.ai == null)
                        continue;

                    Vector3 scatterDest = ResolveValidatedScatterWorldSlot(
                        plt,
                        memberPositions[i],
                        rawScatterSlots[i],
                        incomingThreatDir);

                    // Cancel Fast-Move and dispatch AttackMoveCommand facing the incoming threat
                    plt.ai.commandStream.ClearStream();
                    plt.events?.OnCommandsCleared();
                    plt.fireMode?.SwitchTo(eFireMode.FireAtWill);

                    var attackMcp = new MoveCommandParameters
                    {
                        isReverse = false,
                        rotation = faceThreatRot,
                        pfMode = ePathfindingMode.Direct
                    };
                    plt.ai.AddCommand(new AttackMoveCommand(scatterDest, attackMcp));
                }
            }
            finally
            {
                _suppressInternalCommandCallbacks = false;
            }

            PlatoonCore anchor = contactMember != null ? contactMember : scatterMembers[0];
            VoiceReportsManager.active?.AddVoiceReport(eVoiceReportTypes.UnderAttack, anchor.voiceNationality);
            ShowToast(
                $"<color=#FF8478><b>⚡ CONVOY UNDER FIRE ({TacticalEventBus.FormatPlatoonShortName(anchor)}) — SCATTERING ±135M TO BATTLE LINE!</b></color>",
                4.2f);
            Plugin.DebugLog($"[Convoy] Session #{session.sessionId} came under actual fire -> scattered {scatterMembers.Count} platoons orthogonal to {incomingThreatDir} and dissolved lock.");
        }

        /// <summary>
        /// Strict Fog-of-War Fair Threat Bearing Resolution:
        /// 1. Direct projectile impact trajectory (<c>hitData.direction</c>) or spotted shooter bearing from <c>ReceiveDamage</c>.
        /// 2. Nearest SPOTTED enemy platoon (<c>ep.IsSpotted()</c>) within engagement range (preferring actively firing enemies).
        /// 3. Convoy leader's forward road vector (never queries unspotted enemy coordinates!).
        /// </summary>
        private static Float2 ResolveFairIncomingThreatDirection(
            ConvoySession session,
            PlatoonCore contactMember,
            Float2 recordedHitDir,
            bool hasRecordedHitDir)
        {
            if (hasRecordedHitDir && recordedHitDir.LengthSq > 1e-4f)
                return recordedHitDir.Normalized();

            Vector3 refPos = contactMember != null ? contactMember.cachedPositionXZ : session.Leader.cachedPositionXZ;
            var player = GameQueries.activePlayer;
            if (player != null)
            {
                var enemies = GameQueries.GetEnemyPlatoonsFor(player);
                if (enemies != null)
                {
                    PlatoonCore bestSpotted = null;
                    float bestScore = float.MaxValue;
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        PlatoonCore ep = enemies[i];
                        // Strict Fog-of-War Fairness: NEVER inspect !ep.IsSpotted() enemy positions
                        if (ep == null || !ep.isNotNull || ep.isRetreating || !ep.IsSpotted())
                            continue;

                        float dist = Vector3.Distance(refPos, ep.cachedPositionXZ);
                        if (dist < 10f || dist > 2800f)
                            continue;

                        bool isActivelyFiring = ep.status != null && ep.status.attackingStatus.isActive;
                        float score = isActivelyFiring ? (dist * 0.45f) : dist;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestSpotted = ep;
                        }
                    }

                    if (bestSpotted != null)
                    {
                        Vector3 toEnemy = bestSpotted.cachedPositionXZ - refPos;
                        var dir2D = new Float2(toEnemy.x, toEnemy.z).Normalized();
                        if (dir2D.LengthSq > 1e-4f)
                            return dir2D;
                    }
                }
            }

            // Fallback when under unspotted indirect fire with no direct-hit vector: use leader's forward road bearing
            if (session.breadcrumbs.Count >= 2)
            {
                Float2 head = session.breadcrumbs[session.breadcrumbs.Count - 1];
                Float2 prev = session.breadcrumbs[session.breadcrumbs.Count - 2];
                Float2 crumbDir = (head - prev).Normalized();
                if (crumbDir.LengthSq > 1e-4f)
                    return crumbDir;
            }

            Vector3 fwd = session.Leader.cachedForwardXZ;
            var fwd2D = new Float2(fwd.x, fwd.z).Normalized();
            return fwd2D.LengthSq > 1e-4f ? fwd2D : new Float2(0f, 1f);
        }

        private static Vector3 ResolveValidatedScatterWorldSlot(
            PlatoonCore plt,
            Float2 origin2D,
            Float2 primarySlot2D,
            Float2 incomingThreatDir)
        {
            Bounds playBounds = MapInfo.GetPlayBounds();

            // 1. Validate primary +/-135m orthogonal slot from ConvoyDrillSolver.ComputeLateralScatterSlots
            if (TryValidateScatterCandidate(plt, primarySlot2D, playBounds, out Vector3 primaryWorld))
                return primaryWorld;

            // 2. If blocked on that side of the road (river/cliff/map edge), try opposite side and nearby lateral fan
            Float2 baseOffset = primarySlot2D - origin2D;
            Float2 primaryDir = baseOffset.LengthSq > 1e-4f
                ? baseOffset.Normalized()
                : new Float2(incomingThreatDir.Z, -incomingThreatDir.X).Normalized();

            if (primaryDir.LengthSq < 1e-4f)
                primaryDir = new Float2(1f, 0f);

            for (int sidePass = 0; sidePass < 2; sidePass++)
            {
                Float2 sideDir = sidePass == 0 ? -primaryDir : primaryDir;
                for (int d = 0; d < ScatterFallbackDistances.Length; d++)
                {
                    float dist = ScatterFallbackDistances[d];
                    for (int a = 0; a < ScatterFallbackAnglesDeg.Length; a++)
                    {
                        float rad = ScatterFallbackAnglesDeg[a] * Mathf.Deg2Rad;
                        Float2 cand2D = origin2D + sideDir.RotateRad(rad) * dist;
                        if (TryValidateScatterCandidate(plt, cand2D, playBounds, out Vector3 validWorld))
                            return validWorld;
                    }
                }
            }

            // 3. Final NavQueries snap fallback verified via PlatoonPathController.IsReachable
            Vector3 nominal = MapHeightQueries.GetAlignedPosition(new Vector3(primarySlot2D.X, 0f, primarySlot2D.Z), onlyPositive: true);
            if (NavQueries.TryGetPosition(nominal, out Vector3 snapped, 130f, eNavQueryType.Any)
                && (plt.path == null || plt.path.IsReachable(snapped)))
            {
                return MapHeightQueries.GetAlignedPosition(snapped, onlyPositive: true);
            }

            return MapHeightQueries.GetAlignedPosition(plt.cachedPosition, onlyPositive: true);
        }

        private static bool TryValidateScatterCandidate(
            PlatoonCore plt,
            Float2 cand2D,
            Bounds playBounds,
            out Vector3 alignedWorld)
        {
            alignedWorld = Vector3.zero;
            if (playBounds.size.sqrMagnitude > 1f)
            {
                if (cand2D.X < playBounds.min.x + 35f || cand2D.X > playBounds.max.x - 35f
                    || cand2D.Z < playBounds.min.z + 35f || cand2D.Z > playBounds.max.z - 35f)
                {
                    return false;
                }
            }

            alignedWorld = MapHeightQueries.GetAlignedPosition(new Vector3(cand2D.X, 0f, cand2D.Z), onlyPositive: true);
            if (plt.path != null && !plt.path.IsReachable(alignedWorld))
                return false;

            return true;
        }

        private static PlatoonCore FindMemberById(ConvoySession session, int platoonId)
        {
            if (session == null)
                return null;
            for (int i = 0; i < session.members.Count; i++)
            {
                PlatoonCore m = session.members[i];
                if (m != null && m.cachedInstanceID == platoonId)
                    return m;
            }
            return null;
        }

        private void DetachPlatoonFromSession(ConvoySession session, PlatoonCore plt, bool stopTrailerMovement)
        {
            if (session == null || plt == null)
                return;

            int id = plt.cachedInstanceID;
            bool wasLeader = session.Leader == plt;

            session.members.Remove(plt);
            session.lastAssignedWaypoints.Remove(id);
            _sessionByPlatoonId.Remove(id);
            _pendingManualClearFrameByPlatoonId.Remove(id);
            ResetPlatoonSpeedAndTelemetry(plt);

            if (stopTrailerMovement && !wasLeader && plt.isNotNull && !plt.isRetreating)
            {
                plt.movement?.Stop(hardStop: false);
            }

            if (session.members.Count < 2)
            {
                DissolveSession(session, stopTrailers: false);
                return;
            }

            if (wasLeader)
            {
                // Promote next platoon to Convoy Leader and re-seed breadcrumb head at new leader position
                PlatoonCore newLeader = session.Leader;
                if (newLeader != null && newLeader.isNotNull)
                {
                    if (newLeader.movement?.AISpeedMod != null)
                    {
                        newLeader.movement.AISpeedMod.value = 1f;
                        newLeader.movement.AISpeedMod.active = true;
                    }
                    Vector3 axis = newLeader.cachedForwardXZ.sqrMagnitude > 0.01f ? newLeader.cachedForwardXZ.normalized : Vector3.forward;
                    SeedInitialBreadcrumbs(session, axis);
                }
            }

            RefreshSessionTelemetry(session);
        }

        private void DissolveAllSessions()
        {
            for (int i = _sessions.Count - 1; i >= 0; i--)
            {
                DissolveSession(_sessions[i], stopTrailers: false);
            }
            _sessions.Clear();
        }

        private void DissolveSession(ConvoySession session, bool stopTrailers)
        {
            if (session == null || session.dissolved)
                return;

            session.dissolved = true;
            for (int i = 0; i < session.members.Count; i++)
            {
                PlatoonCore m = session.members[i];
                if (m == null)
                    continue;

                int id = m.cachedInstanceID;
                if (_sessionByPlatoonId.TryGetValue(id, out ConvoySession cur) && cur == session)
                    _sessionByPlatoonId.Remove(id);
                _pendingManualClearFrameByPlatoonId.Remove(id);
                ResetPlatoonSpeedAndTelemetry(m);

                if (stopTrailers && i > 0 && m.isNotNull && !m.isRetreating)
                {
                    m.movement?.Stop(hardStop: false);
                }
            }

            session.members.Clear();
            session.lastAssignedWaypoints.Clear();
        }

        private void ResetPlatoonSpeedAndTelemetry(PlatoonCore plt)
        {
            if (plt == null)
                return;

            if (plt.isNotNull && plt.movement?.AISpeedMod != null)
            {
                plt.movement.AISpeedMod.value = 1f;
                plt.movement.AISpeedMod.active = true;
            }

            ClearTelemetry(plt, plt.cachedInstanceID);
        }

        private void RefreshSessionTelemetry(ConvoySession session)
        {
            if (session == null || session.dissolved)
                return;

            for (int i = 0; i < session.members.Count; i++)
            {
                PlatoonCore m = session.members[i];
                if (m == null || !m.isNotNull)
                    continue;

                int id = m.cachedInstanceID;
                if (!_telemetry.TryGetValue(id, out ConvoyTelemetryProxy proxy))
                {
                    proxy = new ConvoyTelemetryProxy();
                    _telemetry[id] = proxy;
                }

                Vector3 dest = m.cachedPosition;
                if (i == 0)
                {
                    if (m.ai?.commandStream?.activeCommand is MoveCommand mc)
                        dest = mc.point;
                    proxy.StatusBadgeText = "⛓ CONVOY 300M • LEAD";
                }
                else
                {
                    if (session.lastAssignedWaypoints.TryGetValue(id, out Float2 wp))
                        dest = MapHeightQueries.GetCoarseAlignedPosition(new Vector3(wp.X, 0f, wp.Z), onlyPositive: true);
                    else if (session.Leader != null)
                        dest = session.Leader.cachedPosition;
                    proxy.StatusBadgeText = $"⛓ CONVOY 300M • #{i + 1}";
                }

                proxy.Platoon = m;
                proxy.CurrentDestination = dest;
                proxy.EstimatedFallbackPoint = dest;
                ActiveTacticalOrderRegistry.Register(m, proxy);
            }
        }

        private void ClearTelemetry(PlatoonCore plt, int id)
        {
            if (_telemetry.TryGetValue(id, out ConvoyTelemetryProxy proxy))
            {
                if (plt != null)
                    ActiveTacticalOrderRegistry.Unregister(plt, proxy);
                _telemetry.Remove(id);
            }
        }

        private void OnGUI()
        {
            if (string.IsNullOrEmpty(_toastText) || Time.unscaledTime > _toastUntil)
                return;
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint)
                return;

            // Strict HUD Screenshot Hygiene: hide all CONVOY 300M banners/toasts when HUD is hidden (I key / eGUIToggleModes.None)
            if (!TacticalEventBus.IsMainHudVisible())
                return;
            if (ToggleGUIUserAction.active != null && ToggleGUIUserAction.active.currentMode == ToggleGUIUserAction.eGUIToggleModes.None)
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out float virtualW, out _);
            try
            {
                EnsureStyles();
                bool isAlert = _toastText.IndexOf("UNDER FIRE", StringComparison.Ordinal) >= 0
                            || _toastText.IndexOf("⚠", StringComparison.Ordinal) >= 0;
                Texture2D border = isAlert ? _toastBorderAlertTex : _toastBorderGreenTex;

                float w = 560f;
                float h = 24f;
                float y = TacticalUiScaler.GetTopCenterToastY(isRefitToast: true) + 56f;
                Rect r = new Rect((virtualW - w) * 0.5f, y, w, h);
                GUI.DrawTexture(r, _toastBgTex);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), border);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), border);
                GUI.Label(r, _toastText, _toastStyle);
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void EnsureStyles()
        {
            if (_toastBgTex == null)
            {
                _toastBgTex = new Texture2D(1, 1);
                _toastBgTex.SetPixel(0, 0, new Color32(12, 16, 22, 236));
                _toastBgTex.Apply();
            }
            if (_toastBorderGreenTex == null)
            {
                _toastBorderGreenTex = new Texture2D(1, 1);
                _toastBorderGreenTex.SetPixel(0, 0, new Color32(108, 232, 158, 225));
                _toastBorderGreenTex.Apply();
            }
            if (_toastBorderAlertTex == null)
            {
                _toastBorderAlertTex = new Texture2D(1, 1);
                _toastBorderAlertTex.SetPixel(0, 0, new Color32(255, 132, 120, 235));
                _toastBorderAlertTex.Apply();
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

    [HarmonyPatch(typeof(PlatoonDamage), "ReceiveDamage")]
    internal static class ConvoyDirectDamageScatterPatch
    {
        private static void Postfix(
            PlatoonDamage __instance,
            ProjectileAssignment assignment,
            DirectHitData hitData,
            DamageData __result)
        {
            if (__instance == null)
                return;

            if (__result.damage <= 0.01f && hitData.damage <= 0.01f)
                return;

            PlatoonCore victim = __instance.platoon;
            if (victim == null || !victim.isPlayerPlatoon || !victim.isNotNull || victim.isRetreating)
                return;

            // Strict Fog-of-War Fairness:
            // Use shooter position ONLY when shooter is spotted; otherwise use incoming projectile vector -(hitData.direction * forward)
            Float2 incomingDir = Float2.Zero;
            bool hasDir = false;

            if (assignment != null
                && assignment.shooter != null
                && assignment.shooter.isNotNull
                && assignment.shooter.IsSpotted())
            {
                Vector3 toSpotted = assignment.shooter.cachedPosition - victim.cachedPosition;
                incomingDir = new Float2(toSpotted.x, toSpotted.z).Normalized();
                hasDir = incomingDir.LengthSq > 1e-4f;
            }
            else
            {
                Vector3 projTravel = hitData.direction._Y() * Vector3.forward;
                incomingDir = new Float2(-projTravel.x, -projTravel.z).Normalized();
                hasDir = incomingDir.LengthSq > 1e-4f;
            }

            ConvoySpacingManager.EnsureInstance().NotifyPlatoonActualDamage(victim, incomingDir, hasDir);
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), "ReceiveAreaDamage")]
    internal static class ConvoyAreaDamageScatterPatch
    {
        private static void Postfix(
            PlatoonDamage __instance,
            AreaDamage areaDamage,
            Vector3 impactPoint,
            DamageData __result)
        {
            _ = impactPoint;
            if (__instance == null)
                return;

            PlatoonCore victim = __instance.platoon;
            if (victim == null || !victim.isPlayerPlatoon || !victim.isNotNull || victim.isRetreating)
                return;

            bool hostileLethalSplash = areaDamage != null
                                    && (areaDamage.damage > 0.5f || areaDamage.suppression > 1f)
                                    && (areaDamage.caller == null || areaDamage.caller.side != victim.side);
            if (__result.damage <= 0.05f && !hostileLethalSplash)
                return;

            // Strict Fog-of-War Fairness: NEVER leak unspotted artillery battery position
            Float2 incomingDir = Float2.Zero;
            bool hasDir = false;

            var shooter = areaDamage?.assignment?.shooter;
            if (shooter != null && shooter.isNotNull && shooter.IsSpotted())
            {
                Vector3 toSpotted = shooter.cachedPosition - victim.cachedPosition;
                incomingDir = new Float2(toSpotted.x, toSpotted.z).Normalized();
                hasDir = incomingDir.LengthSq > 1e-4f;
            }

            ConvoySpacingManager.EnsureInstance().NotifyPlatoonActualDamage(victim, incomingDir, hasDir);
        }
    }

    [HarmonyPatch(typeof(AttackMoveUserAction), "Start")]
    internal static class ConvoyBootstrapPatch
    {
        private static void Postfix()
        {
            _ = ConvoySpacingManager.EnsureInstance();
        }
    }
}
