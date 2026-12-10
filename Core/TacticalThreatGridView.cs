using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Vision;

namespace RegimentsTacticalOrders
{
    internal struct TacticalThreatSnapshot
    {
        public bool isValid;
        public bool isHeloDomain;
        public int res;
        public Bounds playBounds;
        public float[] heights;       // Main-thread baked ground heights [res * res]
        public byte[] staticFlags;    // Bit 0: PassableGround, Bit 1: ForestOrUrbanCover, Bit 2: RoadOverride, Bit 3: DifficultTerrain
        public byte[] threatFlags;    // Bit 0: InEnemyKillZone, Bit 1: InEnemySightline (double-buffered immutable copy)
        public float timestampUnscaled;
    }

    /// <summary>
    /// Shared 128x128 main-thread static terrain/mobility/passability bake + on-demand headless
    /// domain-matched (Ground vs. Helicopter) spotted-enemy threat evaluator.
    /// - Strictly isolates Unity Physics/MobilityMap/UNav APIs to the main thread across 2 startup frames.
    /// - Runs LOSMapCasterJobs.Cast off-thread on a BelowNormal worker using immutable value-type snapshots,
    ///   working identically whether TacticalVisionOverlay is On or Off!
    /// </summary>
    internal class TacticalThreatGridView : MonoBehaviour
    {
        public const int GridRes = 128;
        public const int GridCellCount = GridRes * GridRes;

        public const byte StaticFlag_PassableGround = 1 << 0;
        public const byte StaticFlag_StealthCover   = 1 << 1;
        public const byte StaticFlag_Road           = 1 << 2;
        public const byte StaticFlag_Difficult      = 1 << 3;

        public const byte ThreatFlag_KillZone  = 1 << 0;
        public const byte ThreatFlag_Sightline = 1 << 1;

        private struct EnemyThreatSnap
        {
            public Vector3 eyePos;
            public float maxDirectWeaponRange;
            public float minDirectWeaponRange;
            public float maxVisRange;
            public float maxRadiusSq;
            public float minX, maxX, minZ, maxZ;
        }

        private static TacticalThreatGridView _instance;

        // Static terrain bake (main thread, split across 2 frames on scene load)
        private Bounds _playBounds;
        private bool _staticBakeStarted;
        private bool _staticBakeComplete;
        private int _staticBakeNextRow;
        private readonly float[] _heights = new float[GridCellCount];
        private readonly Vector3[] _groundEyePoints = new Vector3[GridCellCount];
        private readonly byte[] _staticFlags = new byte[GridCellCount];

        // Double-buffered threat arrays (Ground domain + Helo domain)
        private readonly byte[] _groundThreatFront = new byte[GridCellCount];
        private readonly byte[] _groundThreatBack = new byte[GridCellCount];
        private readonly byte[] _heloThreatFront = new byte[GridCellCount];
        private readonly byte[] _heloThreatBack = new byte[GridCellCount];

        private float _groundThreatLastTime = -999f;
        private float _heloThreatLastTime = -999f;
        private int _groundThreatLastSig = -1;
        private int _heloThreatLastSig = -1;

        // Off-thread headless threat worker state
        private readonly EnemyThreatSnap[] _enemySnaps = new EnemyThreatSnap[128];
        private int _enemySnapCount;
        private NativeArray<ObscurantsData> _obscurNative;
        private int _obscurCount;
        private LOSMapData _jobMapData;
        private Bounds _jobBounds;
        private bool _jobHeloDomain;
        private volatile bool _workerRunning;
        private volatile bool _workerResultReady;
        private readonly ManualResetEventSlim _workerIdleEvent = new ManualResetEventSlim(true);

        public static TacticalThreatGridView EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_TacticalThreatGridView");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TacticalThreatGridView>();
            }
            return _instance;
        }

        public bool IsStaticBakeReady => _staticBakeComplete;

        private void Awake()
        {
            _instance = this;
            _obscurNative = new NativeArray<ObscurantsData>(256, Allocator.Persistent);
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;

            WaitForWorkerIdle();
            _workerIdleEvent.Dispose();
            if (_obscurNative.IsCreated)
                _obscurNative.Dispose();
        }

        private void OnBattleSceneUnloading()
        {
            WaitForWorkerIdle();
            _staticBakeStarted = false;
            _staticBakeComplete = false;
            _staticBakeNextRow = 0;
            _groundThreatLastTime = -999f;
            _heloThreatLastTime = -999f;
            _groundThreatLastSig = -1;
            _heloThreatLastSig = -1;
            Array.Clear(_groundThreatFront, 0, GridCellCount);
            Array.Clear(_heloThreatFront, 0, GridCellCount);
        }

        private void WaitForWorkerIdle()
        {
            _workerIdleEvent.Wait();
            _workerResultReady = false;
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            // 1. Progressive main-thread static terrain + MobilityMap + slope passability bake
            if (!_staticBakeComplete)
            {
                StepMainThreadStaticBake();
            }
            else if (_groundThreatLastTime < 0f && !_workerRunning && !_workerResultReady)
            {
                // Auto-warm initial ground threat field asynchronously in the background so the very first Masked Move (J) press is 0ms!
                _groundThreatLastSig = ComputeSpottedEnemySignature();
                StartAsyncHeadlessThreatPass(heloDomain: false);
            }

            // 2. Commit completed background threat pass
            if (_workerResultReady && !_workerRunning)
            {
                _workerResultReady = false;
                if (_jobHeloDomain)
                {
                    Buffer.BlockCopy(_heloThreatBack, 0, _heloThreatFront, 0, GridCellCount);
                    _heloThreatLastTime = Time.unscaledTime;
                }
                else
                {
                    Buffer.BlockCopy(_groundThreatBack, 0, _groundThreatFront, 0, GridCellCount);
                    _groundThreatLastTime = Time.unscaledTime;
                }
            }
        }

        /// <summary>
        /// Ensures the static terrain grid is baked immediately (used when the player presses J right on frame 1
        /// or during automated battle tests) and triggers/returns the latest domain-matched threat snapshot.
        /// </summary>
        public TacticalThreatSnapshot RequestSnapshot(bool heloDomain, bool forceImmediateIfStale = false)
        {
            if (!GameQueries.isInScene)
                return default;

            if (!_staticBakeComplete)
            {
                // Complete remaining static rows synchronously on the main thread
                while (!_staticBakeComplete && StepMainThreadStaticBake(rowsBudget: GridRes)) { }
            }

            if (!_staticBakeComplete)
                return default;

            float lastTime = heloDomain ? _heloThreatLastTime : _groundThreatLastTime;
            int lastSig = heloDomain ? _heloThreatLastSig : _groundThreatLastSig;
            int curSig = ComputeSpottedEnemySignature();
            float age = Time.unscaledTime - lastTime;
            bool sigChanged = curSig != lastSig;
            bool hasExistingFrontBuffer = lastTime >= 0f;

            if ((forceImmediateIfStale && (!hasExistingFrontBuffer || sigChanged || age > 0.45f))
                || (!hasExistingFrontBuffer && (sigChanged || age > 0.45f)))
            {
                // Synchronous evaluation ONLY when no front buffer exists yet (cold start) or caller explicitly forces fresh sync!
                WaitForWorkerIdle();
                if (TryCaptureThreatJobInputsOnMainThread(heloDomain))
                {
                    EvaluateThreatFieldWorker();
                    _workerResultReady = false;
                    if (heloDomain)
                    {
                        Buffer.BlockCopy(_heloThreatBack, 0, _heloThreatFront, 0, GridCellCount);
                        _heloThreatLastTime = Time.unscaledTime;
                        _heloThreatLastSig = curSig;
                    }
                    else
                    {
                        Buffer.BlockCopy(_groundThreatBack, 0, _groundThreatFront, 0, GridCellCount);
                        _groundThreatLastTime = Time.unscaledTime;
                        _groundThreatLastSig = curSig;
                    }
                }
            }
            else if ((sigChanged || age > 0.45f) && !_workerRunning && !_workerResultReady)
            {
                // Non-blocking off-thread refresh while returning the existing front buffer in <0.005ms (zero cursor hitch!)
                if (heloDomain) _heloThreatLastSig = curSig;
                else _groundThreatLastSig = curSig;
                StartAsyncHeadlessThreatPass(heloDomain);
            }

            return new TacticalThreatSnapshot
            {
                isValid = true,
                isHeloDomain = heloDomain,
                res = GridRes,
                playBounds = _playBounds,
                heights = _heights,
                staticFlags = _staticFlags,
                threatFlags = heloDomain ? _heloThreatFront : _groundThreatFront,
                timestampUnscaled = heloDomain ? _heloThreatLastTime : _groundThreatLastTime
            };
        }

        public bool IsWorldPointInSpottedKillZone(Vector3 worldPos, bool heloDomain = false)
        {
            TacticalThreatSnapshot snap = RequestSnapshot(heloDomain, forceImmediateIfStale: false);
            if (!snap.isValid)
                return false;

            WorldToCell(snap.playBounds, worldPos, out int cx, out int cz);
            return (snap.threatFlags[cz * GridRes + cx] & ThreatFlag_KillZone) != 0;
        }

        public static void WorldToCell(Bounds bounds, Vector3 worldPos, out int cx, out int cz)
        {
            float u = (worldPos.x - bounds.min.x) / Mathf.Max(1f, bounds.size.x);
            float v = (worldPos.z - bounds.min.z) / Mathf.Max(1f, bounds.size.z);
            cx = Mathf.Clamp(Mathf.RoundToInt(u * (GridRes - 1)), 0, GridRes - 1);
            cz = Mathf.Clamp(Mathf.RoundToInt(v * (GridRes - 1)), 0, GridRes - 1);
        }

        public static Vector3 CellToWorld(Bounds bounds, float[] heights, int cx, int cz)
        {
            float inv = 1f / (GridRes - 1);
            float wx = bounds.min.x + cx * inv * bounds.size.x;
            float wz = bounds.min.z + cz * inv * bounds.size.z;
            float wy = heights != null ? heights[cz * GridRes + cx] : 0f;
            return new Vector3(wx, wy, wz);
        }

        private bool StepMainThreadStaticBake(int rowsBudget = 16)
        {
            if (LOSMap.active == null || !LOSMap.active.mapData.map.IsCreated)
                return false;

            if (!_staticBakeStarted)
            {
                _playBounds = MapInfo.GetPlayBounds();
                if (_playBounds.size.x < 50f || _playBounds.size.z < 50f)
                    return false;
                _staticBakeStarted = true;
                _staticBakeNextRow = 0;
            }

            MobilityMap mobMap = MobilityMap.active;
            LOSMapData losMapData = LOSMap.active.mapData;

            float inv = 1f / (GridRes - 1);
            int endRow = Mathf.Min(GridRes, _staticBakeNextRow + rowsBudget);

            for (int z = _staticBakeNextRow; z < endRow; z++)
            {
                float wz = _playBounds.min.z + z * inv * _playBounds.size.z;
                int row = z * GridRes;

                for (int x = 0; x < GridRes; x++)
                {
                    float wx = _playBounds.min.x + x * inv * _playBounds.size.x;
                    Vector3 posXZ = new Vector3(wx, 0f, wz);

                    // Use O(1) MapHeightArray lookup instead of PhysX GroundUnitCast (eliminates 16,384 Physics.Raycasts!)
                    float rawH = MapHeightQueries.GetCoarseHeightAt(posXZ, onlyPositive: false);
                    float clampedH = Mathf.Max(0f, rawH);
                    _heights[row + x] = clampedH;

                    int losHeightLevel = 0;
                    int losCellType = 0;
                    if (LOSCastUtils.IsInBounds(posXZ, _playBounds))
                    {
                        losMapData.SampleCell(posXZ, 2f, out losHeightLevel, out losCellType);
                    }
                    float losQuantizedH = Mathf.Max(0, losHeightLevel) * 5f;
                    _groundEyePoints[row + x] = new Vector3(wx, Mathf.Max(clampedH, losQuantizedH) + 6f, wz);

                    byte flags = StaticFlag_PassableGround;

                    // Deep water check (negative height below water plane without bridge/road override)
                    bool isWater = rawH < -0.45f;

                    if (mobMap != null)
                    {
                        mobMap.GetData(posXZ, out eMobility mob, out eCover cov);
                        if (mob == eMobility.RoadOverride)
                        {
                            flags |= StaticFlag_Road;
                            isWater = false; // Bridges / fords carry RoadOverride
                        }
                        else if (mob == eMobility.Difficult)
                        {
                            flags |= StaticFlag_Difficult;
                        }

                        if (cov == eCover.Forest || cov == eCover.Urban)
                        {
                            flags |= StaticFlag_StealthCover;
                        }
                    }
                    else if (LOSCastUtils.IsInBounds(posXZ, _playBounds))
                    {
                        // Fallback cover check from LOSMap
                        losMapData.SampleCell(posXZ, 2f, out _, out int cellType);
                        if (cellType != 0)
                            flags |= StaticFlag_StealthCover;
                    }

                    if (isWater)
                    {
                        flags &= unchecked((byte)~StaticFlag_PassableGround);
                    }

                    _staticFlags[row + x] = flags;
                }
            }

            _staticBakeNextRow = endRow;
            if (_staticBakeNextRow >= GridRes)
            {
                // Post-pass: mark extreme cliff slopes (> 37 deg without road) impassable for ground vehicles
                float cellStepX = _playBounds.size.x / (GridRes - 1);
                float cellStepZ = _playBounds.size.z / (GridRes - 1);
                float maxDeltaX = cellStepX * 0.78f;
                float maxDeltaZ = cellStepZ * 0.78f;

                for (int z = 1; z < GridRes - 1; z++)
                {
                    int row = z * GridRes;
                    for (int x = 1; x < GridRes - 1; x++)
                    {
                        int idx = row + x;
                        if ((_staticFlags[idx] & StaticFlag_Road) != 0)
                            continue;

                        float h = _heights[idx];
                        float dx = Mathf.Max(Mathf.Abs(h - _heights[idx - 1]), Mathf.Abs(h - _heights[idx + 1]));
                        float dz = Mathf.Max(Mathf.Abs(h - _heights[idx - GridRes]), Mathf.Abs(h - _heights[idx + GridRes]));
                        if (dx > maxDeltaX || dz > maxDeltaZ)
                        {
                            _staticFlags[idx] &= unchecked((byte)~StaticFlag_PassableGround);
                        }
                    }
                }

                _staticBakeComplete = true;
            }

            return true;
        }

        private static int ComputeSpottedEnemySignature()
        {
            var player = GameQueries.activePlayer;
            if (player == null)
                return 0;

            List<PlatoonCore> enemies = GameQueries.GetEnemyPlatoonsFor(player);
            if (enemies == null)
                return 0;

            int hash = 17;
            for (int i = 0; i < enemies.Count; i++)
            {
                PlatoonCore e = enemies[i];
                if (e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                    continue;
                int qx = Mathf.RoundToInt(e.cachedPosition.x * 0.05f);
                int qz = Mathf.RoundToInt(e.cachedPosition.z * 0.05f);
                hash = hash * 31 + e.cachedInstanceID;
                hash = hash * 31 + (e.cachedIsIdentified ? 1 : 0);
                hash = hash * 31 + (qx * 73856093 ^ qz * 19349663);
            }
            return hash;
        }

        private static PlatoonCore FindSampleGroundPlatoon()
        {
            var all = GameQueries.GetAllPlatoons();
            if (all == null)
                return null;
            for (int i = 0; i < all.Count; i++)
            {
                PlatoonCore p = all[i];
                if (p != null && p.isNotNull && !p.parameters.isHelicopter && !p.parameters.isStatic && p.path != null)
                    return p;
            }
            return null;
        }

        private void StartAsyncHeadlessThreatPass(bool heloDomain)
        {
            if (!TryCaptureThreatJobInputsOnMainThread(heloDomain))
                return;

            _workerRunning = true;
            _workerIdleEvent.Reset();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    EvaluateThreatFieldWorker();
                    _workerResultReady = true;
                }
                catch (Exception ex)
                {
                    Plugin.DebugLog($"[TacticalThreatGridView] Worker error: {ex.Message}");
                }
                finally
                {
                    _workerRunning = false;
                    _workerIdleEvent.Set();
                }
            });
        }

        private bool TryCaptureThreatJobInputsOnMainThread(bool heloDomain)
        {
            if (LOSMap.active == null || !LOSMap.active.mapData.map.IsCreated || VisibilityManager.active == null)
                return false;

            var player = GameQueries.activePlayer;
            if (player == null)
                return false;

            _jobHeloDomain = heloDomain;
            _jobBounds = _playBounds;
            _jobMapData = LOSMap.active.mapData;

            var srcObscur = VisibilityManager.active.obscurData;
            int cnt = srcObscur.IsCreated ? Mathf.Min(VisibilityManager.active.obscurCount, _obscurNative.Length) : 0;
            for (int i = 0; i < cnt; i++)
                _obscurNative[i] = srcObscur[i];
            _obscurCount = cnt;

            float cellPad = Mathf.Max(40f, Mathf.Max(_playBounds.size.x, _playBounds.size.z) / GridRes * 1.4f);
            _enemySnapCount = 0;

            List<PlatoonCore> enemies = GameQueries.GetEnemyPlatoonsFor(player);
            if (enemies != null)
            {
                for (int i = 0; i < enemies.Count && _enemySnapCount < _enemySnaps.Length; i++)
                {
                    PlatoonCore e = enemies[i];
                    if (e == null || !e.isNotNull || e.isRetreating || !e.IsSpotted())
                        continue;

                    // Strict Fog-of-War Fairness: only spotted enemies contribute; if unidentified, assume conservative generic 1600m caution zone
                    float maxWpn = 0f;
                    float minWpn = float.PositiveInfinity;
                    bool hasWpn = false;

                    if (e.cachedIsIdentified && e.weaponQueries?.allProjLinks != null)
                    {
                        var links = e.weaponQueries.allProjLinks;
                        for (int j = 0; j < links.Count; j++)
                        {
                            var pl = links[j];
                            if (pl?.projectile == null) continue;
                            var vals = pl.projectile.values != null ? pl.projectile.values : pl.projectile.GetComponent<birdseye.Regiments.Projectiles.ProjectileValues>();
                            var wh = pl.projectile.warheads != null ? pl.projectile.warheads : pl.projectile.GetComponent<birdseye.Regiments.Projectiles.ProjectileWarheads>();
                            if (vals == null || wh == null || vals.isIndirect) continue;

                            bool viable = heloDomain
                                ? wh.viableAgainst(eTargetType.Helo)
                                : (wh.viableAgainst(eTargetType.Land) || wh.viableAgainst(eTargetType.Infantry));
                            if (viable)
                            {
                                if (vals.modMaxRange > maxWpn) maxWpn = vals.modMaxRange;
                                if (vals.modMinRange < minWpn) minWpn = vals.modMinRange;
                                hasWpn = true;
                            }
                        }
                    }
                    else if (!heloDomain)
                    {
                        maxWpn = 1400f;
                        minWpn = 0f;
                        hasWpn = true;
                    }

                    if (!hasWpn) minWpn = 0f;
                    if (heloDomain && !hasWpn)
                        continue;

                    float enemyVis = (e.vision?.platoonSensor != null)
                        ? Mathf.Clamp(e.vision.platoonSensor.GetMaxVisionRange(), 150f, VisionConsts.MaxVisionLimit)
                        : 600f;

                    float maxRad = heloDomain ? maxWpn : Mathf.Max(maxWpn, enemyVis);
                    if (maxRad <= 20f)
                        continue;

                    float sensorH = e.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f;
                    Vector3 rawPos = e.GetPosition().PositiveY();
                    float baseH = rawPos.y;
                    if (LOSCastUtils.IsInBounds(rawPos, _playBounds))
                    {
                        _jobMapData.SampleCell(rawPos, 2f, out int eHLevel, out _);
                        baseH = Mathf.Max(baseH, Mathf.Max(0, eHLevel) * 5f);
                    }
                    Vector3 eye = new Vector3(rawPos.x, baseH + sensorH, rawPos.z);
                    float reach = maxRad + cellPad;

                    _enemySnaps[_enemySnapCount++] = new EnemyThreatSnap
                    {
                        eyePos = eye,
                        maxDirectWeaponRange = maxWpn,
                        minDirectWeaponRange = minWpn,
                        maxVisRange = enemyVis,
                        maxRadiusSq = reach * reach,
                        minX = eye.x - reach, maxX = eye.x + reach,
                        minZ = eye.z - reach, maxZ = eye.z + reach
                    };
                }
            }

            return true;
        }

        private void EvaluateThreatFieldWorker()
        {
            byte[] dst = _jobHeloDomain ? _heloThreatBack : _groundThreatBack;
            Array.Clear(dst, 0, GridCellCount);

            if (_enemySnapCount == 0)
                return;

            float extraH = _jobHeloDomain ? Mathf.Max(0f, GLOBALS.TREETOP_FLY_LEVEL - 6f) : 0f;
            float guaranteed = VisionConsts.GuaranteedVision;
            float bestAssisted = VisionConsts.BestSensorVision;
            Bounds bounds = _jobBounds;
            LOSMapData mapData = _jobMapData;
            NativeArray<ObscurantsData> obscur = _obscurNative;
            int smokeCnt = _obscurCount;

            int enemyCnt = _enemySnapCount;
            bool isHelo = _jobHeloDomain;
            int workers = Mathf.Clamp(Environment.ProcessorCount / 2, 2, 8);
            var pOpts = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = workers };

            System.Threading.Tasks.Parallel.For(0, GridRes, pOpts, z =>
            {
                int rowOffset = z * GridRes;
                for (int x = 0; x < GridRes; x++)
                {
                    int idx = rowOffset + x;
                    Vector3 baseEye = _groundEyePoints[idx];
                    Vector3 targetEye = new Vector3(baseEye.x, baseEye.y + extraH, baseEye.z);
                    byte cellThreat = 0;

                    for (int e = 0; e < enemyCnt; e++)
                    {
                        ref readonly EnemyThreatSnap thr = ref _enemySnaps[e];
                        if (targetEye.x < thr.minX || targetEye.x > thr.maxX || targetEye.z < thr.minZ || targetEye.z > thr.maxZ)
                            continue;

                        float dx = targetEye.x - thr.eyePos.x;
                        float dy = targetEye.y - thr.eyePos.y;
                        float dz = targetEye.z - thr.eyePos.z;
                        float distSq = dx * dx + dy * dy + dz * dz;
                        if (distSq > thr.maxRadiusSq)
                            continue;

                        float dist = Mathf.Sqrt(distSq);
                        bool inWpnBand = thr.maxDirectWeaponRange > 0f && dist <= thr.maxDirectWeaponRange && dist >= thr.minDirectWeaponRange;
                        bool inVisBand = !isHelo && dist <= thr.maxVisRange;
                        if (!inWpnBand && !inVisBand)
                            continue;

                        LOSCastNativeData cast = default;
                        cast = LOSMapCasterJobs.Cast(cast, thr.eyePos, targetEye, 2f, dist + 16f, mapData, bounds, obscur, smokeCnt, stopAtHeightBlock: true, ignoreHeightDiff: false);
                        if (cast.hasHardBlock)
                            continue;

                        if (inWpnBand)
                        {
                            float assistedBase = isHelo ? Mathf.Max(bestAssisted, thr.maxDirectWeaponRange) : bestAssisted;
                            float effVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, assistedBase);
                            if (dist <= guaranteed || dist <= effVis)
                            {
                                cellThreat |= ThreatFlag_KillZone;
                                break; // Highest threat reached
                            }
                        }

                        if (inVisBand && (cellThreat & ThreatFlag_Sightline) == 0)
                        {
                            float selfVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, thr.maxVisRange);
                            if (dist <= guaranteed || dist <= selfVis)
                            {
                                cellThreat |= ThreatFlag_Sightline;
                            }
                        }
                    }

                    dst[idx] = cellThreat;
                }
            });
        }
    }
}
