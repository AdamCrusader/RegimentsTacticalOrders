using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Audio;
using birdseye.Regiments.GUI.PlayerGUI.Command;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.UserActions;
using birdseye.Regiments.Zones;

namespace RegimentsTacticalOrders
{
    internal enum eRefitRotationPhase
    {
        InboundToSupply,
        RefittingAtSupply,
        AwaitingPlayerReturnConfirm,
        ReturningToFrontlinePost
    }

    internal sealed class SavedPostRecord
    {
        public int platoonId;
        public PlatoonCore platoon;
        public Vector3 savedPos;
        public Quaternion savedRot;
        public eFireMode savedFireMode;
        public bool wasDismountedSpecialMode;
        public RefitZone targetZone;
        public Vector3 lastTrackedZonePos;
        public eRefitRotationPhase phase;
    }

    /// <summary>
    /// Feature 1D: Resupply & Return to Frontline Post (K key or Right-Click vanilla Retreat HUD button).
    /// Five Hardened Audit Safeguards:
    /// 1. NEVER triggers off-map ePltMode.Retreat (aborts safely with warning if no on-map RefitZone exists).
    /// 2. Checks Supply Points (refitZone.pltSupply.remainingSupPoints or activePlayer.supplyPoints.currentSPs) and warns if dry.
    /// 3. Prepared-Trench Guard: requires 2.5s double-tap confirmation before breaking eTrenchState.Prepared entrenchments.
    /// 4. Dismounted Mech-Infantry Auto-Mount (doMounted = true) + reverse-first & threat-skirt disengagement before road FastMove.
    /// 5. 1 Hz Moving Supply Truck Tracking: repaths automatically if mobile Supply Platoon moves > 80m or dies!
    /// </summary>
    internal class RefitRotationManager : MonoBehaviour
    {
        private sealed class RotationTelemetryProxy : IActiveTacticalOrderTelemetry
        {
            public PlatoonCore Platoon { get; set; }
            public bool IsShootAndScoot => false;
            public bool IsPullingBack { get; set; }
            public string StatusBadgeText { get; set; }
            public Vector3 CurrentDestination { get; set; }
            public Vector3 EstimatedFallbackPoint { get; set; }
        }

        private static RefitRotationManager _instance;

        private readonly Dictionary<int, SavedPostRecord> _records = new Dictionary<int, SavedPostRecord>(16);
        private readonly Dictionary<int, RotationTelemetryProxy> _telemetry = new Dictionary<int, RotationTelemetryProxy>(16);
        private readonly List<int> _removeKeysScratch = new List<int>(8);

        private float _trenchConfirmWindowUntil = -1f;
        private int _trenchConfirmSelectionHash;
        private float _truckTrackTimer;

        private string _hudToastMessage = "";
        private float _hudToastUntil = -1f;
        private GUIStyle _toastStyle;
        private Texture2D _toastBgTex;
        private Texture2D _toastBorderTex;

        private LineRenderer _savedPostRing;
        private Material _ringMat;
        private Vector3 _lastRingWorldPos = new Vector3(-99999f, -99999f, -99999f);
        private static readonly Vector3[] RingPtsScratch = new Vector3[32];

        public static RefitRotationManager EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_RefitRotationManager");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<RefitRotationManager>();
            }
            return _instance;
        }

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.PlayerCommandReceived += OnPlayerCommandReceived;
            TacticalEventBus.PlayerCommandsCleared += OnPlayerCommandsCleared;
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;

            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
            _ringMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3108 };
            var ringGo = new GameObject("Mod_SavedFrontlinePostRing");
            ringGo.transform.SetParent(transform, false);
            _savedPostRing = ringGo.AddComponent<LineRenderer>();
            _savedPostRing.useWorldSpace = true;
            _savedPostRing.loop = true;
            _savedPostRing.alignment = LineAlignment.View;
            _savedPostRing.shadowCastingMode = ShadowCastingMode.Off;
            _savedPostRing.receiveShadows = false;
            _savedPostRing.sharedMaterial = _ringMat;
            _savedPostRing.widthMultiplier = 2.0f;
            _savedPostRing.positionCount = 32;
            _savedPostRing.startColor = new Color(0.42f, 0.92f, 0.62f, 0.85f);
            _savedPostRing.endColor = new Color(0.42f, 0.92f, 0.62f, 0.85f);
            _savedPostRing.enabled = false;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.PlayerCommandReceived -= OnPlayerCommandReceived;
            TacticalEventBus.PlayerCommandsCleared -= OnPlayerCommandsCleared;
            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            if (_ringMat != null) Destroy(_ringMat);
            if (_toastBgTex != null) Destroy(_toastBgTex);
            if (_toastBorderTex != null) Destroy(_toastBorderTex);
        }

        private void OnBattleSceneUnloading()
        {
            _records.Clear();
            _telemetry.Clear();
            _hudToastMessage = "";
            _hudToastUntil = -1f;
            _lastRingWorldPos = new Vector3(-99999f, -99999f, -99999f);
            if (_savedPostRing != null) _savedPostRing.enabled = false;
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (plt == null) return;
            int id = plt.cachedInstanceID;
            _records.Remove(id);
            ClearTelemetry(plt, id);
        }

        private bool _suppressClearCallback;

        private void OnPlayerCommandReceived(PlatoonCore plt, Command cmd)
        {
            if (_suppressClearCallback || (object)plt == null)
                return;

            // Cancel Refit & Return even on Shift-queued (additive = true) manual player overrides so 1 Hz tracker NEVER hijacks the platoon!
            int id = plt.cachedInstanceID;
            if (_records.Remove(id))
            {
                ClearTelemetry(plt, id);
                Plugin.DebugLog($"[{plt.callsign}] Manual/Shift command received -> cancelled Refit & Return session.");
            }
        }

        private void OnPlayerCommandsCleared(PlatoonCore plt)
        {
            if (_suppressClearCallback || plt == null)
                return;

            int id = plt.cachedInstanceID;
            if (_records.Remove(id))
            {
                ClearTelemetry(plt, id);
                Plugin.DebugLog($"[{plt.callsign}] Manual order received -> cancelled Refit & Return session.");
            }
        }

        public bool HasPendingReturnForPlatoon(PlatoonCore plt)
        {
            if (plt == null) return false;
            return _records.TryGetValue(plt.cachedInstanceID, out var rec)
                && (rec.phase == eRefitRotationPhase.AwaitingPlayerReturnConfirm || rec.phase == eRefitRotationPhase.RefittingAtSupply);
        }

        public bool TryGetSavedPost(PlatoonCore plt, out SavedPostRecord rec)
        {
            if (plt != null)
                return _records.TryGetValue(plt.cachedInstanceID, out rec);
            rec = null;
            return false;
        }

        /// <summary>
        /// Called when Right-Clicking a green "Refit Complete" Crisis Alert Pill (or pressing K again when refitted)!
        /// </summary>
        public bool TryDispatchReturnToSavedPost(PlatoonCore plt)
        {
            if (plt == null || !plt.isNotNull || plt.isRetreating)
                return false;

            if (!_records.TryGetValue(plt.cachedInstanceID, out var rec))
                return false;

            IssueReturnToFrontlineOrders(rec);
            return true;
        }

        public void TriggerForCurrentSelection(bool bypassTrenchConfirm = false)
        {
            var player = GameQueries.activePlayer;
            if (player?.selection?.list == null || player.selection.Count == 0)
                return;

            var candidates = new List<PlatoonCore>(player.selection.Count);
            for (int i = 0; i < player.selection.list.Count; i++)
            {
                PlatoonCore p = player.selection.list[i];
                if (p != null && p.isNotNull && !p.isRetreating && !p.parameters.isStatic && !p.parameters.isSupply && !p.isSlave)
                    candidates.Add(p);
            }
            if (candidates.Count == 0)
                return;

            // Convenience: if ALL selected platoons already completed refit and are awaiting return confirm, K dispatches them back!
            if (candidates.All(p => _records.TryGetValue(p.cachedInstanceID, out var r) && r.phase == eRefitRotationPhase.AwaitingPlayerReturnConfirm))
            {
                for (int i = 0; i < candidates.Count; i++)
                    TryDispatchReturnToSavedPost(candidates[i]);
                ShowToast("<color=#6CE89E><b>⚓ RETURNING TO SAVED FRONTLINE POST</b></color>", 3.5f);
                return;
            }

            // Safeguard 1: Locate active on-map friendly RefitZones (NEVER trigger off-map ePltMode.Retreat!)
            List<RefitZone> validZones = GetActiveFriendlyRefitZones();
            if (validZones.Count == 0)
            {
                ShowToast("<color=#F5BC54><b>⚠ NO ACTIVE SUPPLY ZONE ON MAP</b> — Deploy a Supply Truck first (off-map evacuation blocked)</color>", 4.5f);
                return;
            }

            // Safeguard 3: Prepared Entrenchment double-tap confirmation guard
            if (!bypassTrenchConfirm && candidates.Any(p => p.trench != null && p.trench.state == eTrenchState.Prepared))
            {
                int selHash = ComputeSelectionHash(candidates);
                if (Time.unscaledTime > _trenchConfirmWindowUntil || selHash != _trenchConfirmSelectionHash)
                {
                    _trenchConfirmSelectionHash = selHash;
                    _trenchConfirmWindowUntil = Time.unscaledTime + 2.8f;
                    ShowToast("<color=#F5BC54><b>⚠ PLATOON IS ENTRENCHED</b> — Press [K] or Right-Click Retreat again within 2.5s to leave trench & resupply</color>", 3.2f);
                    return;
                }
            }
            _trenchConfirmWindowUntil = -1f;

            int dispatchedCount = 0;
            bool warnedLowSp = false;

            for (int i = 0; i < candidates.Count; i++)
            {
                PlatoonCore plt = candidates[i];
                RefitZone bestZone = PickBestRefitZoneForPlatoon(plt, validZones, out bool zoneHasLowSupply);
                if (bestZone == null)
                    continue;

                if (zoneHasLowSupply)
                    warnedLowSp = true;

                // Preserve original frontline post if unit was already mid-rotation, otherwise save current hull-down post!
                Vector3 postPos = plt.cachedPosition;
                Quaternion postRot = plt.cachedRotY;
                eFireMode postFireMode = plt.fireMode != null ? plt.fireMode.currentMode : eFireMode.FireAtWill;
                bool currentlyDismounted = plt.parameters.hasInfantry && !plt.parameters.isInfOnly && plt.mode != null && plt.mode.currentMode == ePltMode.Special;
                bool wasDismounted = currentlyDismounted;

                if (_records.TryGetValue(plt.cachedInstanceID, out var existing) && existing.phase != eRefitRotationPhase.ReturningToFrontlinePost)
                {
                    postPos = existing.savedPos;
                    postRot = existing.savedRot;
                    postFireMode = existing.savedFireMode;
                    wasDismounted = existing.wasDismountedSpecialMode || currentlyDismounted;
                }

                var rec = new SavedPostRecord
                {
                    platoonId = plt.cachedInstanceID,
                    platoon = plt,
                    savedPos = postPos,
                    savedRot = postRot,
                    savedFireMode = postFireMode,
                    wasDismountedSpecialMode = wasDismounted,
                    targetZone = bestZone,
                    lastTrackedZonePos = bestZone.core.position,
                    phase = eRefitRotationPhase.InboundToSupply
                };
                _records[plt.cachedInstanceID] = rec;

                IssueSafeDisengageToRefitZone(rec, isMidTransitRepath: false);
                dispatchedCount++;
            }

            if (dispatchedCount > 0)
            {
                VoiceReportsManager.active?.AddVoiceReport(eVoiceReportTypes.Affirmative, candidates[0].voiceNationality);
                if (warnedLowSp)
                    ShowToast("<color=#F5BC54><b>⛽ ROUTING TO SUPPLY (WARNING: Low Supply Points — refit will wait on SP income)</b></color>", 4.2f);
                else
                    ShowToast($"<color=#6CE89E><b>⚓ POST SAVED • ROUTING {dispatchedCount} PLATOON(S) TO SUPPLY</b></color>", 3.5f);
            }
        }

        private static List<RefitZone> GetActiveFriendlyRefitZones()
        {
            var result = new List<RefitZone>(8);
            var player = GameQueries.activePlayer;
            if (player == null || ZoneManager.active?.refitZones == null)
                return result;

            var zones = ZoneManager.active.refitZones;
            for (int i = 0; i < zones.Count; i++)
            {
                RefitZone z = zones[i];
                if (z == null || z.core == null || !z.core.isActive)
                    continue;
                if (!z.core.allegiance.BelongsTo(player.side))
                    continue;
                if (z.pltSupply != null && (z.pltSupply.platoon == null || !z.pltSupply.platoon.isNotNull || z.pltSupply.platoon.isRetreating))
                    continue;
                result.Add(z);
            }
            return result;
        }

        private static RefitZone PickBestRefitZoneForPlatoon(PlatoonCore plt, List<RefitZone> zones, out bool lowSupply)
        {
            lowSupply = false;
            RefitZone best = null;
            float bestScore = float.PositiveInfinity;
            float globalSp = GameQueries.activePlayer?.supplyPoints != null ? GameQueries.activePlayer.supplyPoints.currentSPs : 100f;

            for (int i = 0; i < zones.Count; i++)
            {
                RefitZone z = zones[i];
                float dist = Vector3.Distance(plt.cachedPositionXZ, z.core.position._XZ());
                float availSp = z.pltSupply != null ? z.pltSupply.remainingSupPoints : globalSp;

                // Heavily penalize empty supply trucks when a stocked truck/hub exists nearby
                float dryPenalty = availSp <= 5f ? 1800f : 0f;
                float score = dist + dryPenalty;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = z;
                    lowSupply = availSp <= 5f;
                }
            }
            return best;
        }

        private void IssueSafeDisengageToRefitZone(SavedPostRecord rec, bool isMidTransitRepath)
        {
            PlatoonCore plt = rec.platoon;
            if (plt == null || !plt.isNotNull || rec.targetZone?.core == null)
                return;

            Vector3 zoneCenter = MapHeightQueries.GetAlignedPosition(rec.targetZone.core.position, onlyPositive: true);
            rec.lastTrackedZonePos = rec.targetZone.core.position;

            _suppressClearCallback = true;
            try
            {
                plt.ai.commandStream.ClearStream();
                plt.events.OnCommandsCleared();

                Vector3 disengageOrigin = plt.cachedPosition;

                // Step A: If currently in combat or within spotted enemy direct-fire LOS, reverse 175m first so frontal armor faces threat!
                // (Skip Step A for towed guns so MoveCommand.OnFinishExecution doesn't unpack/re-pack them twice under fire!)
                if (!isMidTransitRepath && !plt.parameters.isHelicopter && !plt.parameters.isInfOnly && !plt.parameters.isTowed)
                {
                    var spotted = TacticalMath.GetSpottedEnemies(plt);
                    if (spotted.Count > 0 || plt.status.IsUnderFire)
                    {
                        Vector3 revDir;
                        Quaternion faceRot;
                        if (spotted.Count > 0)
                        {
                            Vector3 threatPos = spotted[0].GetPosition();
                            revDir = (plt.cachedPosition - threatPos);
                            revDir.y = 0f;
                            if (revDir.sqrMagnitude < 1f) revDir = -plt.cachedForwardXZ;
                            revDir.Normalize();
                            faceRot = WPUtils.HorizontalLookAt(threatPos - plt.cachedPosition)._Y();
                        }
                        else
                        {
                            revDir = (zoneCenter - plt.cachedPosition);
                            revDir.y = 0f;
                            if (revDir.sqrMagnitude < 1f) revDir = -plt.cachedForwardXZ;
                            revDir.Normalize();
                            faceRot = plt.cachedRotY;
                        }

                        Vector3 revPt = MapHeightQueries.GetAlignedPosition(plt.cachedPosition + revDir * 175f, onlyPositive: true);
                        if (plt.path != null && plt.path.IsReachable(revPt))
                        {
                            var revMcp = new MoveCommandParameters
                            {
                                isReverse = true,
                                rotation = faceRot,
                                pfMode = ePathfindingMode.Direct,
                                doMounted = false
                            };
                            plt.ai.AddCommand(new MoveCommand(revPt, revMcp));
                            disengageOrigin = revPt;
                        }
                    }
                }

                // Step B: Auto-mount dismounted mechanized infantry / pack towed guns for long supply transit via ChangeModeCommand(Standard)!
                if (plt.parameters.hasInfantry && !plt.parameters.isInfOnly && plt.mode != null
                    && (plt.mode.currentMode == ePltMode.Special || plt.mode.targetMode == ePltMode.Special))
                {
                    if (ChangeModeOrder.IsValidPlatoon(plt))
                    {
                        plt.ai.AddCommand(new ChangeModeCommand(ePltMode.Standard));
                    }
                    else
                    {
                        plt.mode.SwitchTo(ePltMode.Standard);
                    }
                }

                MaskedRouteResult skirt = TacticalPathfinder.ComputeMaskedRouteOnMainThread(plt, disengageOrigin, zoneCenter, forceFreshThreatIfStale: false);
                if (skirt.valid && skirt.waypoints != null && skirt.waypoints.Count > 1)
                {
                    for (int w = 0; w < skirt.waypoints.Count - 1; w++)
                    {
                        Vector3 wp = skirt.waypoints[w].worldPos;
                        if (Vector3.Distance(wp._XZ(), zoneCenter._XZ()) > 550f)
                        {
                            var skirtMcp = new MoveCommandParameters
                            {
                                isReverse = false,
                                pfMode = ePathfindingMode.Direct
                            };
                            plt.ai.AddCommand(new MoveCommand(wp, skirtMcp));
                        }
                    }
                }

                // Final leg into RefitZone using TerrainAware (road-preferring FastMove)
                Vector3 parkTarget = ComputeRefitParkingOffset(plt, zoneCenter);
                var transitMcp = new MoveCommandParameters
                {
                    isReverse = false,
                    pfMode = plt.parameters.isHelicopter ? ePathfindingMode.Direct : ePathfindingMode.TerrainAware
                };
                plt.ai.AddCommand(new MoveCommand(parkTarget, transitMcp));
            }
            finally
            {
                _suppressClearCallback = false;
            }

            UpdateTelemetry(plt, rec.platoonId, isReturning: false, dest: zoneCenter, text: "⛽ ROUTING TO SUPPLY");
        }

        private static Vector3 ComputeRefitParkingOffset(PlatoonCore plt, Vector3 zoneCenter)
        {
            // Small deterministic offset inside the 150m RefitZone so 2 refitting platoons don't stack dead-center on the supply truck
            float angle = ((plt.cachedInstanceID * 73) & 255) / 256f * Mathf.PI * 2f;
            Vector3 candidate = MapHeightQueries.GetAlignedPosition(
                zoneCenter + new Vector3(Mathf.Cos(angle) * 42f, 0f, Mathf.Sin(angle) * 42f),
                onlyPositive: true);
            if (plt.path != null && !plt.path.IsReachable(candidate))
                return zoneCenter;
            return candidate;
        }

        private void IssueReturnToFrontlineOrders(SavedPostRecord rec)
        {
            PlatoonCore plt = rec.platoon;
            if (plt == null || !plt.isNotNull || plt.isRetreating)
                return;

            rec.phase = eRefitRotationPhase.ReturningToFrontlinePost;

            _suppressClearCallback = true;
            try
            {
                plt.ai.commandStream.ClearStream();
                plt.events.OnCommandsCleared();

                Vector3 post = MapHeightQueries.GetAlignedPosition(rec.savedPos, onlyPositive: true);
                Vector3 fromSupply = plt.cachedPosition;
                Vector3 toPost = post - fromSupply;
                toPost.y = 0f;
                float dist = toPost.magnitude;

                // Fast-move to staging point 240m behind the saved frontline post, then Attack-Move into exact hull-down coordinates & facing!
                if (dist > 340f && !plt.parameters.isHelicopter)
                {
                    Vector3 stagePt = MapHeightQueries.GetAlignedPosition(post - (toPost / dist) * 240f, onlyPositive: true);
                    if (plt.path == null || plt.path.IsReachable(stagePt))
                    {
                        var fastMcp = new MoveCommandParameters
                        {
                            isReverse = false,
                            pfMode = ePathfindingMode.TerrainAware
                        };
                        plt.ai.AddCommand(new MoveCommand(stagePt, fastMcp));
                    }
                }

                var finalMcp = new MoveCommandParameters
                {
                    isReverse = false,
                    rotation = rec.savedRot,
                    pfMode = ePathfindingMode.Direct
                };
                plt.ai.AddCommand(new AttackMoveCommand(post, finalMcp));

                if (rec.wasDismountedSpecialMode)
                {
                    plt.ai.AddCommand(new ChangeModeCommand(ePltMode.Special));
                }

                if (plt.fireMode != null)
                {
                    plt.fireMode.SwitchTo(rec.savedFireMode);
                }
            }
            finally
            {
                _suppressClearCallback = false;
            }

            UpdateTelemetry(plt, rec.platoonId, isReturning: true, dest: rec.savedPos, text: "⚓ RETURNING TO POST");
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            // K hotkey check in normal tactical gameplay state (reject Shift+K so we never accidentally wipe a player's Shift-queue!)
            if (TacticalEventBus.IsTacticalGameplayInputAllowed() && !TacticalEventBus.IsAnyModifierHeld())
            {
                KeyCode key = Plugin.ResupplyReturnHotkey != null ? Plugin.ResupplyReturnHotkey.Value : KeyCode.K;
                if (key != KeyCode.None && Input.GetKeyDown(key))
                {
                    if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                    {
                        ShowToast($"<color=#F2B84B><b>ℹ Resupply & Return [{key}] saves your live post — release Shift and press [{key}] directly.</b></color>", 3.2f);
                    }
                    else
                    {
                        TriggerForCurrentSelection(bypassTrenchConfirm: false);
                    }
                }
            }

            // 1 Hz Supply Truck tracking, refit monitoring, and return-completion cleanup
            _truckTrackTimer += Time.unscaledDeltaTime;
            if (_truckTrackTimer >= 1.0f)
            {
                _truckTrackTimer = 0f;
                TickActiveRotations1Hz();
            }

            UpdateSelectedSavedPostRing();
        }

        private void TickActiveRotations1Hz()
        {
            if (_records.Count == 0)
                return;

            _removeKeysScratch.Clear();

            foreach (var kv in _records)
            {
                SavedPostRecord rec = kv.Value;
                PlatoonCore plt = rec.platoon;
                if (plt == null || !plt.isNotNull || plt.isRetreating)
                {
                    _removeKeysScratch.Add(kv.Key);
                    continue;
                }

                switch (rec.phase)
                {
                    case eRefitRotationPhase.InboundToSupply:
                    {
                        if (plt.refit != null && plt.refit.isInRefitZone)
                        {
                            rec.phase = eRefitRotationPhase.RefittingAtSupply;
                            UpdateTelemetry(plt, rec.platoonId, isReturning: false, dest: rec.savedPos, text: "🔧 REFITTING • POST SAVED");
                            break;
                        }

                        // Safeguard 5: Dynamic Moving Supply Truck Tracking (1 Hz)
                        bool zoneInvalid = rec.targetZone == null || rec.targetZone.core == null || !rec.targetZone.core.isActive
                                        || (rec.targetZone.pltSupply != null && (rec.targetZone.pltSupply.platoon == null || !rec.targetZone.pltSupply.platoon.isNotNull));

                        if (zoneInvalid)
                        {
                            var zones = GetActiveFriendlyRefitZones();
                            if (zones.Count > 0)
                            {
                                rec.targetZone = PickBestRefitZoneForPlatoon(plt, zones, out _);
                                if (rec.targetZone != null)
                                    IssueSafeDisengageToRefitZone(rec, isMidTransitRepath: true);
                            }
                            else
                            {
                                ShowToast($"<color=#FF8478><b>⚠ {TacticalEventBus.FormatPlatoonShortName(plt)}: Supply Truck lost/moved — halting!</b></color>", 4f);
                                _removeKeysScratch.Add(kv.Key);
                            }
                            break;
                        }

                        float movedSq = (rec.targetZone.core.position._XZ() - rec.lastTrackedZonePos._XZ()).sqrMagnitude;
                        bool stalledOutsideRing = plt.ai?.commandStream != null
                                               && plt.ai.commandStream.activeCommand == null
                                               && plt.ai.commandStream.commands.Count == 0
                                               && Vector3.Distance(plt.cachedPositionXZ, rec.targetZone.core.position._XZ()) > 45f;
                        if (movedSq > 80f * 80f || stalledOutsideRing)
                        {
                            IssueSafeDisengageToRefitZone(rec, isMidTransitRepath: true);
                        }
                        break;
                    }

                    case eRefitRotationPhase.RefittingAtSupply:
                    {
                        if (plt.refit != null && !plt.refit.isInRefitZone)
                        {
                            // Platoon left the RefitZone (e.g. supply truck moved away) -> resume InboundToSupply tracking!
                            rec.phase = eRefitRotationPhase.InboundToSupply;
                            break;
                        }
                        if (plt.refit != null && plt.refit.IsRefitComplete(0.99f, 0.99f))
                        {
                            bool autoReturn = Plugin.AutoReturnAfterRefit != null && Plugin.AutoReturnAfterRefit.Value;
                            bool postThreatened = IsSavedPostThreatenedBySpottedEnemy(rec.savedPos, plt);

                            // Never auto-return blindly into an overrun / enemy-covered post!
                            if (autoReturn && !postThreatened)
                            {
                                IssueReturnToFrontlineOrders(rec);
                            }
                            else
                            {
                                rec.phase = eRefitRotationPhase.AwaitingPlayerReturnConfirm;
                                string warnSuffix = postThreatened ? " [⚠ ENEMY NEAR POST!]" : " [R-Click / K = Return]";
                                UpdateTelemetry(plt, rec.platoonId, isReturning: false, dest: rec.savedPos, text: "✓ REFITTED • PRESS [K] TO RETURN");
                                TacticalEventBus.EmitCrisis(
                                    plt,
                                    eTacticalCrisisKind.RefitComplete,
                                    $"{TacticalEventBus.FormatPlatoonShortName(plt)} Refitted{warnSuffix}");
                            }
                        }
                        break;
                    }

                    case eRefitRotationPhase.ReturningToFrontlinePost:
                    {
                        if (plt.ai?.commandStream != null
                            && plt.ai.commandStream.activeCommand == null
                            && plt.ai.commandStream.commands.Count == 0)
                        {
                            _removeKeysScratch.Add(kv.Key);
                        }
                        break;
                    }
                }
            }

            for (int i = 0; i < _removeKeysScratch.Count; i++)
            {
                int k = _removeKeysScratch[i];
                if (_records.TryGetValue(k, out var r))
                {
                    ClearTelemetry(r.platoon, k);
                    _records.Remove(k);
                }
            }
        }

        private void UpdateSelectedSavedPostRing()
        {
            if (_savedPostRing == null)
                return;

            if (!TacticalEventBus.IsWorldGuiVisible())
            {
                _savedPostRing.enabled = false;
                return;
            }

            var sel = GameQueries.activePlayer?.selection?.list;
            SavedPostRecord shown = null;
            if (sel != null)
            {
                for (int i = 0; i < sel.Count; i++)
                {
                    PlatoonCore p = sel[i];
                    if (p != null && _records.TryGetValue(p.cachedInstanceID, out var rec))
                    {
                        shown = rec;
                        break;
                    }
                }
            }

            if (shown == null)
            {
                if (_savedPostRing.enabled) _savedPostRing.enabled = false;
                return;
            }

            if ((shown.savedPos - _lastRingWorldPos).sqrMagnitude > 0.04f)
            {
                _lastRingWorldPos = shown.savedPos;
                Vector3 c = MapHeightQueries.GetCoarseAlignedPosition(shown.savedPos, onlyPositive: true) + Vector3.up * 2.5f;
                for (int i = 0; i < 32; i++)
                {
                    float ang = i * (Mathf.PI * 2f / 32f);
                    RingPtsScratch[i] = new Vector3(c.x + Mathf.Cos(ang) * 22f, c.y, c.z + Mathf.Sin(ang) * 22f);
                }
                _savedPostRing.SetPositions(RingPtsScratch);
            }
            if (!_savedPostRing.enabled)
                _savedPostRing.enabled = true;
        }

        private static bool IsSavedPostThreatenedBySpottedEnemy(Vector3 savedPos, PlatoonCore ourPlt)
        {
            var player = GameQueries.activePlayer;
            if ((object)player == null) return false;
            var enemies = GameQueries.GetEnemyPlatoonsFor(player);
            if (enemies == null) return false;

            Vector3 savedXZ = savedPos._XZ();
            for (int i = 0; i < enemies.Count; i++)
            {
                PlatoonCore e = enemies[i];
                if ((object)e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                    continue;
                float rng = Mathf.Max(450f, TacticalMath.GetEnemyThreatRange(e, ourPlt));
                if ((e.cachedPositionXZ - savedXZ).sqrMagnitude <= rng * rng)
                    return true;
            }
            return false;
        }

        private void ShowToast(string richMsg, float durationSec)
        {
            _hudToastMessage = richMsg;
            _hudToastUntil = Time.unscaledTime + durationSec;
        }

        private void OnGUI()
        {
            if (string.IsNullOrEmpty(_hudToastMessage) || Time.unscaledTime > _hudToastUntil)
                return;
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint || !TacticalEventBus.IsMainHudVisible())
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out float vw, out _);
            try
            {
                EnsureToastStyles();
                float w = 540f;
                float h = 24f;
                float y = TacticalUiScaler.GetTopCenterToastY(isRefitToast: true);
                Rect r = new Rect((vw - w) * 0.5f, y, w, h);
                GUI.DrawTexture(r, _toastBgTex);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), _toastBorderTex);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), _toastBorderTex);
                GUI.Label(r, _hudToastMessage, _toastStyle);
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
                _toastBgTex.SetPixel(0, 0, new Color32(14, 17, 22, 236));
                _toastBgTex.Apply();
            }
            if (_toastBorderTex == null)
            {
                _toastBorderTex = new Texture2D(1, 1);
                _toastBorderTex.SetPixel(0, 0, new Color32(108, 232, 158, 220));
                _toastBorderTex.Apply();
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

        private static int ComputeSelectionHash(List<PlatoonCore> list)
        {
            int h = 17;
            for (int i = 0; i < list.Count; i++)
                h = h * 31 + list[i].cachedInstanceID;
            return h;
        }

        private void UpdateTelemetry(PlatoonCore plt, int id, bool isReturning, Vector3 dest, string text)
        {
            if (!_telemetry.TryGetValue(id, out var proxy))
            {
                proxy = new RotationTelemetryProxy();
                _telemetry[id] = proxy;
            }
            proxy.Platoon = plt;
            proxy.IsPullingBack = isReturning;
            proxy.StatusBadgeText = text;
            proxy.CurrentDestination = dest;
            proxy.EstimatedFallbackPoint = dest;
            ActiveTacticalOrderRegistry.Register(plt, proxy);
        }

        private void ClearTelemetry(PlatoonCore plt, int id)
        {
            if (_telemetry.TryGetValue(id, out var proxy))
            {
                if (plt != null)
                    ActiveTacticalOrderRegistry.Unregister(plt, proxy);
                _telemetry.Remove(id);
            }
        }
    }

    /// <summary>
    /// Attaches a clean Right-Click handler onto the vanilla RetreatButtonController so Right-Clicking
    /// the Retreat HUD button triggers Resupply & Return (never invoking vanilla Left-Click off-map Retreat!).
    /// </summary>
    internal sealed class RetreatButtonRightClickBridge : MonoBehaviour, IPointerClickHandler
    {
        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null
                && eventData.button == PointerEventData.InputButton.Right
                && TacticalEventBus.IsTacticalGameplayInputAllowed())
            {
                RefitRotationManager.EnsureInstance().TriggerForCurrentSelection(bypassTrenchConfirm: false);
            }
        }
    }

    [HarmonyPatch(typeof(RetreatButtonController), "OnEnable")]
    internal static class RetreatButtonRightClickPatch
    {
        private static void Postfix(RetreatButtonController __instance)
        {
            if (__instance == null)
                return;

            if (__instance.GetComponent<RetreatButtonRightClickBridge>() == null)
            {
                __instance.gameObject.AddComponent<RetreatButtonRightClickBridge>();
            }
        }
    }
}
