using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Vision;
using birdseye.Regiments.Zones;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1B: Context-Sensitive Artillery "Fire & Displace" (Auto-Scoot After Salvo).
    /// - Activates on the [Y] slot ONLY when 100% of selected platoons are pure indirect-fire units
    ///   (self-propelled artillery, MLRS, mortar carriers — hybrid direct+indirect units like 2S9 Nona
    ///   and mixed selections keep standard Shoot & Scoot).
    /// - Defaults OFF for towed artillery (parameters.isTowed) to prevent 35s pack/unpack paralysis.
    /// - Updates battery anchorPos whenever a manual MoveCommand finishes.
    /// - Waits 1.8s post-salvo settle grace, respects any player Shift-queued command, and scores
    ///   displacement candidates to stay inside active RefitZones, avoid spotted enemy LOS, and bias rearward.
    /// </summary>
    internal class FireAndDisplaceManager : MonoBehaviour
    {
        private sealed class BatteryState
        {
            public bool enabled;
            public Vector3 anchorPosXZ;
            public bool hasAnchor;
            public Vector3 lastFiringSpotXZ;
            public float graceCompleteTime = -1f;
            public bool isAutoDisplaceMoveInFlight;
            public Vector3 activeDisplaceTarget;
        }

        private sealed class DisplaceTelemetryProxy : IActiveTacticalOrderTelemetry
        {
            public PlatoonCore Platoon { get; set; }
            public bool IsShootAndScoot => true;
            public bool IsPullingBack { get; set; }
            public string StatusBadgeText { get; set; }
            public Vector3 CurrentDestination { get; set; }
            public Vector3 EstimatedFallbackPoint { get; set; }
        }

        private static FireAndDisplaceManager _instance;

        private readonly Dictionary<int, BatteryState> _batteries = new Dictionary<int, BatteryState>(32);
        private readonly Dictionary<int, DisplaceTelemetryProxy> _telemetry = new Dictionary<int, DisplaceTelemetryProxy>(16);
        private readonly List<int> _pendingGraceIds = new List<int>(16);

        private const float PostSalvoGraceSeconds = 1.8f;
        private const float MinMoveFromFiringSpot = 225f;
        private const float MaxOrbitFromAnchor = 410f;

        private static readonly float[] CandidateRadii = { 255f, 305f, 355f, 210f };
        private static readonly float[] CandidateAnglesDeg =
        {
            0f, 30f, -30f, 60f, -60f, 90f, -90f, 120f, -120f, 150f, -150f, 180f
        };

        public static FireAndDisplaceManager EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_FireAndDisplaceManager");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<FireAndDisplaceManager>();
            }
            return _instance;
        }

        private void Awake()
        {
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.PlayerCommandFinished += OnPlayerCommandFinished;
            TacticalEventBus.PlayerCommandsCleared += OnPlayerCommandsCleared;
            TacticalEventBus.PlayerPlatoonTeleported += OnPlayerPlatoonTeleported;
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.PlayerCommandFinished -= OnPlayerCommandFinished;
            TacticalEventBus.PlayerCommandsCleared -= OnPlayerCommandsCleared;
            TacticalEventBus.PlayerPlatoonTeleported -= OnPlayerPlatoonTeleported;
            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
        }

        private void OnPlayerPlatoonTeleported(PlatoonCore plt)
        {
            if ((object)plt == null || !plt.isNotNull)
                return;
            if (_batteries.TryGetValue(plt.cachedInstanceID, out var st))
            {
                // Refresh battery anchor when dragged/repositioned during Deployment!
                st.anchorPosXZ = plt.movement?.mover != null ? plt.movement.mover.position._XZ() : plt.cachedPositionXZ;
                st.hasAnchor = true;
            }
        }

        private void OnBattleSceneUnloading()
        {
            _batteries.Clear();
            _telemetry.Clear();
            _pendingGraceIds.Clear();
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (plt == null)
                return;
            int id = plt.cachedInstanceID;
            _batteries.Remove(id);
            ClearTelemetry(plt, id);
            _pendingGraceIds.Remove(id);
        }

        private void OnPlayerCommandsCleared(PlatoonCore plt)
        {
            if (plt == null)
                return;
            int id = plt.cachedInstanceID;
            _pendingGraceIds.Remove(id);
            if (_batteries.TryGetValue(id, out var st))
            {
                st.graceCompleteTime = -1f;
                st.isAutoDisplaceMoveInFlight = false;
            }
            ClearTelemetry(plt, id);
        }

        /// <summary>
        /// True ONLY when a platoon is a mobile indirect-fire artillery/mortar/MLRS unit WITHOUT
        /// primary anti-ground direct-fire guns (so hybrid assault guns like 2S9 Nona keep Shoot & Scoot).
        /// </summary>
        public static bool IsPureIndirectArtilleryPlatoon(PlatoonCore plt)
        {
            if (plt == null || !plt.isNotNull || plt.parameters == null || plt.parameters.isStatic || plt.parameters.isSupply)
                return false;

            if (!plt.parameters.isArtillery)
                return false;

            // Heavy artillery / MLRS are always indirect fire batteries
            if (plt.parameters.isHeavyArtillery)
                return true;

            // For mortar / light artillery types, verify they don't carry a long-range direct-fire main cannon/ATGM (> 900m)
            var links = plt.weaponQueries?.allProjLinks;
            if (links == null || links.Count == 0)
                return true;

            bool hasIndirect = false;
            bool hasLongDirectCannonOrAtgm = false;
            for (int i = 0; i < links.Count; i++)
            {
                var pl = links[i];
                if (pl?.projectile?.values == null)
                    continue;

                if (pl.projectile.values.isIndirect)
                {
                    hasIndirect = true;
                }
                else if (pl.isKeyWeapon && pl.projectile.values.modMaxRange > 1050f)
                {
                    hasLongDirectCannonOrAtgm = true;
                }
            }

            return hasIndirect && !hasLongDirectCannonOrAtgm;
        }

        /// <summary>
        /// True when 1+ platoons are selected and EVERY selected platoon is pure indirect artillery.
        /// </summary>
        public static bool IsCurrentSelectionPureIndirectArtillery()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            int validCount = 0;
            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (p == null || !p.isNotNull || p.isRetreating)
                    continue;
                validCount++;
                if (!IsPureIndirectArtilleryPlatoon(p))
                    return false;
            }

            return validCount > 0;
        }

        public static bool IsAnySelectedBatteryEnabled()
        {
            var mgr = EnsureInstance();
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return false;

            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (p != null && p.isNotNull && IsPureIndirectArtilleryPlatoon(p) && mgr.IsEnabledForPlatoon(p))
                    return true;
            }
            return false;
        }

        public static void ToggleForCurrentSelection()
        {
            var mgr = EnsureInstance();
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel == null || sel.Count == 0)
                return;

            bool targetState = !IsAnySelectedBatteryEnabled();
            for (int i = 0; i < sel.Count; i++)
            {
                PlatoonCore p = sel[i];
                if (p == null || !p.isNotNull || !IsPureIndirectArtilleryPlatoon(p))
                    continue;

                BatteryState st = mgr.GetOrCreateState(p);
                st.enabled = targetState;
                if (targetState)
                {
                    st.anchorPosXZ = p.cachedPositionXZ;
                    st.hasAnchor = true;
                }
                else
                {
                    st.graceCompleteTime = -1f;
                    st.isAutoDisplaceMoveInFlight = false;
                    mgr._pendingGraceIds.Remove(p.cachedInstanceID);
                    mgr.ClearTelemetry(p, p.cachedInstanceID);
                }
            }

            Plugin.DebugLog($"[FireAndDisplace] Selection toggled -> {(targetState ? "ON" : "OFF")}");
        }

        public bool IsEnabledForPlatoon(PlatoonCore plt)
        {
            if (plt == null || !plt.isNotNull)
                return false;
            return GetOrCreateState(plt).enabled;
        }

        private BatteryState GetOrCreateState(PlatoonCore plt)
        {
            int id = plt.cachedInstanceID;
            if (!_batteries.TryGetValue(id, out var st))
            {
                bool defaultOn = Plugin.DefaultArtilleryFireAndDisplace != null && Plugin.DefaultArtilleryFireAndDisplace.Value;
                // Audit Safeguard: Default OFF for towed howitzers/mortars to avoid 35s limber/unlimber loops!
                if (plt.parameters != null && plt.parameters.isTowed)
                    defaultOn = false;

                bool inDeployment = InputStateController.active != null && InputStateController.active.isInDeployment;
                st = new BatteryState
                {
                    enabled = defaultOn,
                    anchorPosXZ = plt.cachedPositionXZ,
                    hasAnchor = !inDeployment
                };
                _batteries[id] = st;
            }
            return st;
        }

        private void OnPlayerCommandFinished(PlatoonCore plt, Command finishedCmd)
        {
            if (plt == null || !plt.isNotNull || plt.isRetreating || finishedCmd == null)
                return;

            if (!IsPureIndirectArtilleryPlatoon(plt))
                return;

            int id = plt.cachedInstanceID;
            BatteryState st = GetOrCreateState(plt);

            // 1. If a manual MoveCommand finished (not our own auto-displacement), update the Battery Operating Area anchor!
            if (finishedCmd is MoveCommand && !(finishedCmd is AttackCommand))
            {
                if (st.isAutoDisplaceMoveInFlight)
                {
                    st.isAutoDisplaceMoveInFlight = false;
                    ClearTelemetry(plt, id);
                }
                else
                {
                    // Do not overwrite frontline battery anchor with rear Supply Truck coordinates during a Refit & Return trip!
                    bool inRefitTransit = RefitRotationManager.EnsureInstance().TryGetSavedPost(plt, out var rotRec)
                                       && rotRec.phase != eRefitRotationPhase.ReturningToFrontlinePost;
                    if (!inRefitTransit)
                    {
                        st.anchorPosXZ = plt.cachedPositionXZ;
                        st.hasAnchor = true;
                    }
                }
                return;
            }

            // 2. If an ArtilleryAttackCommand finished and Fire & Displace is ON, schedule post-salvo displacement
            if (finishedCmd is ArtilleryAttackCommand && st.enabled)
            {
                // Respect player's explicit Shift-queue (and clear any firing telemetry badge)!
                if (plt.ai?.commandStream?.commands != null && plt.ai.commandStream.commands.Count > 0)
                {
                    ClearTelemetry(plt, id);
                    return;
                }

                if (!st.hasAnchor)
                {
                    st.anchorPosXZ = plt.cachedPositionXZ;
                    st.hasAnchor = true;
                }

                st.lastFiringSpotXZ = plt.cachedPositionXZ;
                st.graceCompleteTime = Time.time + PostSalvoGraceSeconds;
                if (!_pendingGraceIds.Contains(id))
                    _pendingGraceIds.Add(id);

                UpdateTelemetry(plt, id, isMoving: false, dest: plt.cachedPosition, text: "⏱ SALVO DONE • DISPLACING");
            }
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            // Show live telemetry badge while firing an ArtilleryAttackCommand when Fire & Displace is ON
            var sel = GameQueries.activePlayer?.selection?.list;
            if (sel != null)
            {
                for (int i = 0; i < sel.Count; i++)
                {
                    PlatoonCore p = sel[i];
                    if (p == null || !p.isNotNull || !IsPureIndirectArtilleryPlatoon(p))
                        continue;

                    int id = p.cachedInstanceID;
                    BatteryState st = GetOrCreateState(p);
                    if (!st.enabled)
                        continue;

                    Command active = p.ai?.commandStream?.activeCommand;
                    if (active is ArtilleryAttackCommand)
                    {
                        UpdateTelemetry(p, id, isMoving: false, dest: p.cachedPosition, text: "⚡ FIRING • AUTO-DISPLACE ON");
                    }
                    else if (!st.isAutoDisplaceMoveInFlight && st.graceCompleteTime < 0f)
                    {
                        ClearTelemetry(p, id);
                    }
                }
            }

            if (_pendingGraceIds.Count == 0)
                return;

            float now = Time.time;
            int displacedThisFrame = 0;
            for (int i = _pendingGraceIds.Count - 1; i >= 0; i--)
            {
                int id = _pendingGraceIds[i];
                if (!_batteries.TryGetValue(id, out var st) || !st.enabled || st.graceCompleteTime < 0f)
                {
                    _pendingGraceIds.RemoveAt(i);
                    continue;
                }

                if (now < st.graceCompleteTime)
                    continue;

                // Stagger multi-battery group displacements across consecutive frames (max 1 navmesh/LOS solve per frame!)
                if (displacedThisFrame >= 1)
                    break;

                _pendingGraceIds.RemoveAt(i);
                st.graceCompleteTime = -1f;

                PlatoonCore plt = FindPlayerPlatoonById(id);
                if (plt == null || !plt.isNotNull || plt.isRetreating)
                    continue;

                // Re-verify player didn't issue/queue a command during the 1.8s grace window
                if (plt.ai?.commandStream == null
                    || plt.ai.commandStream.activeCommand != null
                    || plt.ai.commandStream.commands.Count > 0)
                {
                    ClearTelemetry(plt, id);
                    continue;
                }

                ExecuteDisplacementMove(plt, id, st);
                displacedThisFrame++;
            }
        }

        private static PlatoonCore FindPlayerPlatoonById(int instanceId)
        {
            var all = GameQueries.GetAllPlatoons();
            if (all == null)
                return null;
            for (int i = 0; i < all.Count; i++)
            {
                PlatoonCore p = all[i];
                if (p != null && p.isNotNull && p.cachedInstanceID == instanceId)
                    return p;
            }
            return null;
        }

        private void ExecuteDisplacementMove(PlatoonCore plt, int id, BatteryState st)
        {
            if (!TryPickDisplacementPoint(plt, st, out Vector3 targetPos, out Quaternion targetRot))
            {
                ClearTelemetry(plt, id);
                return;
            }

            st.isAutoDisplaceMoveInFlight = true;
            st.activeDisplaceTarget = targetPos;

            var mcp = new MoveCommandParameters
            {
                isReverse = false,
                rotation = targetRot,
                pfMode = ePathfindingMode.Direct,
                doMounted = true
            };

            var moveCmd = new MoveCommand(targetPos, mcp);
            plt.ai.AddCommand(moveCmd);
            UpdateTelemetry(plt, id, isMoving: true, dest: targetPos, text: "◀ AUTO-DISPLACING");
            Plugin.DebugLog($"[{plt.callsign}] Fire & Displace -> {targetPos} (anchor={st.anchorPosXZ})");
        }

        private static bool TryPickDisplacementPoint(PlatoonCore plt, BatteryState st, out Vector3 bestPoint, out Quaternion bestRot)
        {
            bestPoint = plt.cachedPosition;
            bestRot = plt.cachedRotY;

            if (plt.path == null)
                return false;

            Bounds playBounds = MapInfo.GetPlayBounds();
            Vector3 firingXZ = st.lastFiringSpotXZ;
            Vector3 anchorXZ = st.hasAnchor ? st.anchorPosXZ : firingXZ;

            // Reset anchor if battery somehow drifted > 650m away from old anchor
            if (Vector3.Distance(firingXZ, anchorXZ) > 650f)
            {
                anchorXZ = firingXZ;
                st.anchorPosXZ = anchorXZ;
            }

            // Determine friendly rear direction (toward friendly SpawnZone)
            Vector3 rearDir = -plt.cachedForwardXZ;
            if (ZoneManager.active?.spawnZones != null && GameQueries.activePlayer != null)
            {
                var sz = ZoneManager.active.spawnZones.FindClosestZoneForCommander(GameQueries.activePlayer, plt.cachedPosition);
                if (sz != null && sz.core != null)
                {
                    Vector3 toSpawn = (sz.core.position - plt.cachedPosition);
                    toSpawn.y = 0f;
                    if (toSpawn.sqrMagnitude > 25f)
                        rearDir = toSpawn.normalized;
                }
            }
            if (rearDir.sqrMagnitude < 0.01f)
                rearDir = Vector3.back;
            rearDir.Normalize();

            // Check if currently inside a friendly RefitZone so we try to stay supplied!
            RefitZone currentRefitZone = ZoneManager.active?.refitZones?.FindContainingZone(plt);

            // Gather spotted enemy direct-fire threats to avoid moving into LOS
            var player = GameQueries.activePlayer;
            var enemies = player != null ? GameQueries.GetEnemyPlatoonsFor(player) : null;

            float bestScore = float.NegativeInfinity;
            bool foundAny = false;

            // Rotate starting angle deterministically per salvo so consecutive salvos orbit around anchorPos
            float jitterYaw = (Time.frameCount * 53) % 360;

            for (int ri = 0; ri < CandidateRadii.Length; ri++)
            {
                float radius = CandidateRadii[ri];
                for (int ai = 0; ai < CandidateAnglesDeg.Length; ai++)
                {
                    float ang = CandidateAnglesDeg[ai] + jitterYaw;
                    Vector3 offset = Quaternion.Euler(0f, ang, 0f) * rearDir * radius;
                    Vector3 candXZ = new Vector3(anchorXZ.x + offset.x, 0f, anchorXZ.z + offset.z);

                    // Stay comfortably inside playable map bounds
                    if (candXZ.x < playBounds.min.x + 80f || candXZ.x > playBounds.max.x - 80f
                        || candXZ.z < playBounds.min.z + 80f || candXZ.z > playBounds.max.z - 80f)
                    {
                        continue;
                    }

                    float distFromFiring = Vector3.Distance(candXZ, firingXZ);
                    if (distFromFiring < MinMoveFromFiringSpot)
                        continue;

                    float distFromAnchor = Vector3.Distance(candXZ, anchorXZ);
                    if (distFromAnchor > MaxOrbitFromAnchor)
                        continue;

                    Vector3 candWorld = MapHeightQueries.GetAlignedPosition(candXZ, onlyPositive: true);

                    // Reject if exposed to any spotted enemy within direct-fire range + 250m
                    if (IsExposedToSpottedEnemyDirectFire(candWorld, enemies))
                        continue;

                    if (!plt.path.IsReachable(candWorld))
                        continue;

                    float score = 0f;

                    // 1. Ideal displacement distance (~275m from vacated firing footprint)
                    score -= Mathf.Abs(distFromFiring - 280f) * 0.15f;

                    // 2. Strong bonus for staying inside an active RefitZone (keeps ammo regenerating between salvos!)
                    if (currentRefitZone != null && currentRefitZone.core != null && currentRefitZone.core.queries != null)
                    {
                        bool inSameZone = currentRefitZone.core.queries.IsInside(candWorld);
                        if (inSameZone)
                            score += 65f;
                        else
                            score -= Mathf.Min(45f, currentRefitZone.core.queries.GetDistanceTo(candWorld) * 0.08f);
                    }

                    // 3. Mild rearward / lateral bias relative to firing spot (never charge forward toward enemy line)
                    Vector3 moveDir = (candXZ - firingXZ).normalized;
                    float rearAlignment = Vector3.Dot(moveDir, rearDir);
                    score += rearAlignment * 18f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPoint = candWorld;
                        bestRot = WPUtils.HorizontalLookAt(-rearDir)._Y();
                        foundAny = true;
                    }
                }

                // Early exit once we found a high-scoring valid candidate in primary ring
                if (foundAny && bestScore > 10f)
                    break;
            }

            return foundAny;
        }

        private static bool IsExposedToSpottedEnemyDirectFire(Vector3 candWorld, List<PlatoonCore> enemies)
        {
            if (enemies == null || enemies.Count == 0)
                return false;

            bool hasLosMap = LOSMap.active != null && LOSMap.active.mapData.map.IsCreated && VisibilityManager.active != null;
            Bounds playBounds = hasLosMap ? MapInfo.GetPlayBounds() : default;
            LOSMapData mapData = hasLosMap ? LOSMap.active.mapData : default;
            var obscur = hasLosMap ? VisibilityManager.active.obscurData : default;
            int smokeCnt = (hasLosMap && obscur.IsCreated) ? VisibilityManager.active.obscurCount : 0;
            Vector3 candEye = candWorld + Vector3.up * 5.5f;

            for (int i = 0; i < enemies.Count; i++)
            {
                PlatoonCore e = enemies[i];
                if (e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                    continue;

                float dist = Vector3.Distance(candWorld, e.cachedPosition);
                if (dist > 2800f)
                    continue;

                if (dist < 650f)
                    return true; // Too close to any spotted enemy regardless of LOS

                if (hasLosMap)
                {
                    Vector3 eEye = e.cachedPosition + Vector3.up * (e.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f);
                    LOSCastNativeData cast = default;
                    cast = LOSMapCasterJobs.Cast(cast, eEye, candEye, 2f, dist + 20f, mapData, playBounds, obscur, smokeCnt, true, false);
                    if (!cast.hasHardBlock)
                    {
                        float effVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, VisionConsts.BestSensorVision);
                        if (dist <= effVis)
                            return true;
                    }
                }
            }
            return false;
        }

        private void UpdateTelemetry(PlatoonCore plt, int id, bool isMoving, Vector3 dest, string text)
        {
            if (!_telemetry.TryGetValue(id, out var proxy))
            {
                proxy = new DisplaceTelemetryProxy();
                _telemetry[id] = proxy;
            }
            proxy.Platoon = plt;
            proxy.IsPullingBack = isMoving;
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
}
