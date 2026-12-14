using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using birdseye;
using birdseye.Regiments;
using birdseye.Regiments.Aircraft;
using birdseye.Regiments.GUI.PlayerGUI;
using birdseye.Regiments.GUI.PlayerGUI.PostBattleStats;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Platoons.Damage;
using birdseye.Regiments.PostBattleReports;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.SceneManagement;
using birdseye.Regiments.Units;
using RegimentsTacticalOrders;

namespace Regiments.BlackBoxTacView
{
    /// <summary>
    /// Low-overhead 10 Hz (0.10s) battle telemetry recorder streaming CRC32-framed 5.0s .rbb chunks
    /// to BepInEx/data/BlackBoxReplays/ with a ring-buffer cap of 25 files.
    /// </summary>
    public sealed class BattleRecorderService : MonoBehaviour
    {
        private sealed class ActiveTrackBuffer
        {
            public readonly int UnitId;
            public string Callsign;
            public bool IsFriendlyToPlayer;
            public eRbbUnitRole Role;
            public bool IsAirUnit;
            public readonly RbbTickPose[] Ticks = new RbbTickPose[RbbTelemetryCodec.DefaultTicksPerChunk];
            public bool SeenInCurrentChunk;

            public ActiveTrackBuffer(int unitId, string callsign, bool isFriendly, eRbbUnitRole role, bool isAirUnit)
            {
                UnitId = unitId;
                Callsign = callsign ?? string.Empty;
                IsFriendlyToPlayer = isFriendly;
                Role = role;
                IsAirUnit = isAirUnit;
            }

            public void ResetForNextChunk()
            {
                Array.Clear(Ticks, 0, Ticks.Length);
                SeenInCurrentChunk = false;
            }
        }

        private struct RecentHitAttribution
        {
            public float TimeSec;
            public eRbbBallisticCategory Category;
            public int ShooterUnitId;
            public bool IsShooterFriendly;
            public bool WasShooterSpotted;
            public bool HasShooterOrigin;
            public Float2 ShooterPos;
            public float ShooterAltMeters;
        }

        public static BattleRecorderService Instance { get; private set; }

        private readonly List<RbbKeyframeChunk> _flushedChunks = new List<RbbKeyframeChunk>(128);
        private readonly Dictionary<int, ActiveTrackBuffer> _trackBuffers = new Dictionary<int, ActiveTrackBuffer>(128);
        private readonly List<ActiveTrackBuffer> _trackBufferList = new List<ActiveTrackBuffer>(128);
        private readonly List<RbbCombatEvent> _pendingChunkEvents = new List<RbbCombatEvent>(64);
        private readonly Dictionary<int, RecentHitAttribution> _recentAttributionByTarget = new Dictionary<int, RecentHitAttribution>(128);

        private FileStream _activeFileStream;
        private string _activeReplayFilePath;
        private bool _isSessionRecording;
        private bool _hasFinishedBattleFlush;
        private int _nextChunkIndex;
        private int _tickCursorInChunk;
        private float _chunkStartTimeSec;
        private float _battleTimeSec;
        private float _tickAccumulatorSec;
        private Float2 _mapBoundsMin = RbbKeyframeChunk.DefaultBoundsMin;
        private Float2 _mapBoundsSize = RbbKeyframeChunk.DefaultBoundsSize;

        public string ActiveReplayFilePath => _activeReplayFilePath;
        public float CurrentBattleTimeSec => _battleTimeSec;
        public int FlushedChunkCount => _flushedChunks.Count;
        public bool HasAnyRecordedData => _flushedChunks.Count > 0 || _tickCursorInChunk > 0;

        public static string GetReplayDirectoryPath()
        {
            return Path.Combine(Paths.BepInExRootPath, "data", "BlackBoxReplays");
        }

        private void Awake()
        {
            Instance = this;
        }

        private void OnApplicationQuit()
        {
            FlushAndCloseActiveSession("ApplicationQuit");
        }

        private void OnDestroy()
        {
            FlushAndCloseActiveSession("ServiceDestroy");
            if (Instance == this)
                Instance = null;
        }

        private void Update()
        {
            bool isInScene = GameQueries.isInScene;
            bool isSceneSetupDone = isInScene && GameQueries.isSceneSetupDone;
            bool isEndOfSession = GameController.active != null && GameController.active.isEndOfSession;
            bool isMapUnloading = MapLoadingController.active != null && MapLoadingController.active.isUnloading;
            bool isPaused = PauseManager.active != null && PauseManager.active.isPaused;

            eRecorderUpdateAction action = BlackBoxLifecycleGuards.EvaluateRecorderUpdateLifecycle(
                isInScene: isInScene,
                isSceneSetupDone: isSceneSetupDone,
                isEndOfSession: isEndOfSession,
                isMapUnloading: isMapUnloading,
                isSessionRecording: _isSessionRecording,
                isPaused: isPaused,
                isTacViewActive: TacViewScrubberUI.IsTacViewActive);

            switch (action)
            {
                case eRecorderUpdateAction.CloseLeftScene:
                    if (_isSessionRecording || _activeFileStream != null)
                    {
                        FlushAndCloseActiveSession("LeftBattleScene");
                    }
                    return;

                case eRecorderUpdateAction.HoldEndedOrUnloading:
                    if (_isSessionRecording && !_hasFinishedBattleFlush)
                    {
                        _hasFinishedBattleFlush = true;
                        FlushCurrentChunkToDisk(allowPartial: true);
                    }
                    if (_isSessionRecording || _activeFileStream != null)
                    {
                        // Close file handle cleanly while preserving _flushedChunks in RAM for PostBattleStats / PostPhaseMenu TacView
                        FlushAndCloseActiveSession(isMapUnloading ? "MapUnloading" : "EndOfSession");
                    }
                    return;

                case eRecorderUpdateAction.StartNewSession:
                    StartNewBattleSession();
                    return;

                case eRecorderUpdateAction.HoldPausedOrTacView:
                    return;

                case eRecorderUpdateAction.SampleActiveBattle:
                    break;
            }

            // Advance 10 Hz sampling clock during active unpaused battle simulation
            float dt = Time.deltaTime;
            if (dt <= 0f || float.IsNaN(dt))
                return;

            // Cap single-frame catch-up after hitching to at most 3 ticks
            _tickAccumulatorSec = Mathf.Min(_tickAccumulatorSec + dt, RbbTelemetryCodec.DefaultTickIntervalSec * 3.5f);
            while (_tickAccumulatorSec >= RbbTelemetryCodec.DefaultTickIntervalSec)
            {
                _tickAccumulatorSec -= RbbTelemetryCodec.DefaultTickIntervalSec;
                _battleTimeSec += RbbTelemetryCodec.DefaultTickIntervalSec;
                SampleOne10HzTick();
            }
        }

        private void StartNewBattleSession()
        {
            FlushAndCloseActiveSession("NewBattleStart");

            _flushedChunks.Clear();
            _trackBuffers.Clear();
            _trackBufferList.Clear();
            _pendingChunkEvents.Clear();
            _recentAttributionByTarget.Clear();

            _nextChunkIndex = 0;
            _tickCursorInChunk = 0;
            _chunkStartTimeSec = 0f;
            _battleTimeSec = 0f;
            _tickAccumulatorSec = 0f;
            _hasFinishedBattleFlush = false;

            ResolveMapBounds(out _mapBoundsMin, out _mapBoundsSize);

            try
            {
                string dir = GetReplayDirectoryPath();
                Directory.CreateDirectory(dir);
                PruneOldReplayFiles(dir, GetConfiguredMaxReplays() - 1);

                string mapTag = SanitizeFileNameToken(ResolveActiveMapName());
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                _activeReplayFilePath = Path.Combine(dir, $"battle_{stamp}_{mapTag}.rbb");
                _activeFileStream = new FileStream(
                    _activeReplayFilePath,
                    FileMode.Create,
                    FileAccess.ReadWrite,
                    FileShare.Read,
                    bufferSize: 16384);
                _isSessionRecording = true;

                // Capture initial t=0 baseline tick immediately so F7 has valid poses even at t=0s
                SampleOne10HzTick();

                BlackBoxPlugin.Log?.LogInfo($"[{BlackBoxPlugin.PluginName}] Recording 10Hz telemetry -> {_activeReplayFilePath}");
            }
            catch (Exception ex)
            {
                _isSessionRecording = true;
                BlackBoxPlugin.Log?.LogWarning($"[{BlackBoxPlugin.PluginName}] Failed opening .rbb stream (continuing in-memory): {ex.Message}");
            }
        }

        public void NotifyBattleFinished()
        {
            if (!_isSessionRecording)
                return;

            _hasFinishedBattleFlush = true;
            FlushCurrentChunkToDisk(allowPartial: true);
        }

        public void FlushPartialChunkIfNeeded()
        {
            if (!_isSessionRecording)
                return;

            if (_tickCursorInChunk > 0)
            {
                FlushCurrentChunkToDisk(allowPartial: true);
            }
        }

        public void FlushAndCloseActiveSession(string reason)
        {
            if (!_isSessionRecording && _activeFileStream == null)
                return;

            try
            {
                if (_isSessionRecording && _tickCursorInChunk > 0)
                {
                    FlushCurrentChunkToDisk(allowPartial: true);
                }
            }
            catch (Exception ex)
            {
                BlackBoxPlugin.DebugLog($"Flush warning ({reason}): {ex.Message}");
            }

            if (_activeFileStream != null)
            {
                try
                {
                    _activeFileStream.Flush(true);
                    _activeFileStream.Dispose();
                }
                catch { }
                _activeFileStream = null;
            }

            if (_isSessionRecording)
            {
                BlackBoxPlugin.Log?.LogInfo(
                    $"[{BlackBoxPlugin.PluginName}] Closed replay ({reason}): chunks={_flushedChunks.Count}, duration={_battleTimeSec:F1}s, file={_activeReplayFilePath ?? "in-memory"}");
            }

            _isSessionRecording = false;
        }

        /// <summary>
        /// Builds a thread-safe snapshot of all flushed 5.0s chunks plus any in-flight partial ticks
        /// so mid-battle F7 / Shift+F7 inspects right up to the exact paused sub-second instant.
        /// </summary>
        internal List<RbbKeyframeChunk> BuildLiveChunksSnapshot()
        {
            var snapshot = new List<RbbKeyframeChunk>(_flushedChunks.Count + 1);
            for (int i = 0; i < _flushedChunks.Count; i++)
            {
                snapshot.Add(_flushedChunks[i]);
            }

            if (_tickCursorInChunk > 0)
            {
                RbbKeyframeChunk partial = BuildChunkFromActiveBuffer(_tickCursorInChunk);
                if (partial != null)
                    snapshot.Add(partial);
            }

            return snapshot;
        }

        private void SampleOne10HzTick()
        {
            int tickIdx = _tickCursorInChunk;
            if (tickIdx >= RbbTelemetryCodec.DefaultTicksPerChunk)
            {
                FlushCurrentChunkToDisk(allowPartial: false);
                tickIdx = _tickCursorInChunk;
            }

            eSides playerSide = ResolvePlayerSide();

            // 1. Sample all active ground & helicopter platoons
            List<PlatoonCore> allPlatoons = GameQueries.GetAllPlatoons();
            if (allPlatoons != null)
            {
                for (int i = 0; i < allPlatoons.Count; i++)
                {
                    PlatoonCore plt = allPlatoons[i];
                    if (plt == null || !plt.isNotNull)
                        continue;

                    int unitId = GetPlatoonTrackId(plt);
                    bool isFriendly = plt.isPlayerPlatoon || plt.side == playerSide;
                    eRbbUnitRole role = ClassifyPlatoonRole(plt);
                    bool isAir = role == eRbbUnitRole.Helicopter || plt.targetType == eTargetType.Helo;

                    if (!_trackBuffers.TryGetValue(unitId, out ActiveTrackBuffer buf))
                    {
                        buf = new ActiveTrackBuffer(unitId, ResolvePlatoonCallsign(plt), isFriendly, role, isAir);
                        _trackBuffers[unitId] = buf;
                        _trackBufferList.Add(buf);
                    }
                    else
                    {
                        buf.IsFriendlyToPlayer = isFriendly;
                        if (string.IsNullOrEmpty(buf.Callsign))
                            buf.Callsign = ResolvePlatoonCallsign(plt);
                    }

                    Vector3 pos = plt.cachedPosition;
                    Vector3 fwd = plt.cachedForwardXZ;
                    float headingDeg = (fwd.sqrMagnitude > 1e-4f)
                        ? NormalizeHeadingDeg(Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg)
                        : 0f;

                    float hpRatio = 1f;
                    bool isAlive = !plt.isRetreating && plt.unitCount > 0;
                    if (plt.health != null)
                    {
                        hpRatio = Mathf.Clamp01(plt.health.relativeHP);
                        if (plt.health.isDead)
                            isAlive = false;
                    }

                    float suppRatio = (plt.suppression != null)
                        ? Mathf.Clamp01(plt.suppression.relativeSuppression)
                        : 0f;

                    bool wasSpotted = isFriendly || IsPlatoonSpottedByPlayer(plt);

                    buf.Ticks[tickIdx] = new RbbTickPose(
                        position: new Float2(pos.x, pos.z),
                        altitudeMeters: pos.y,
                        headingDeg: headingDeg,
                        healthRatio: hpRatio,
                        suppressionRatio: suppRatio,
                        wasSpottedByPlayerAtTick: wasSpotted,
                        isAlive: isAlive,
                        isPresent: true);
                    buf.SeenInCurrentChunk = true;
                }
            }

            // 2. Sample all active fixed-wing / tactical-aid air units
            List<AirUnitCore> airUnits = GameQueries.airUnits;
            if (airUnits != null)
            {
                for (int i = 0; i < airUnits.Count; i++)
                {
                    AirUnitCore air = airUnits[i];
                    if (air == null || !air.coreInit || !TryGetAirUnitSide(air, out eSides airSide))
                        continue;

                    int unitId = GetAirUnitTrackId(air);
                    bool isFriendly = airSide == playerSide;
                    if (!_trackBuffers.TryGetValue(unitId, out ActiveTrackBuffer buf))
                    {
                        buf = new ActiveTrackBuffer(unitId, ResolveAirUnitCallsign(air), isFriendly, eRbbUnitRole.FixedWing, isAirUnit: true);
                        _trackBuffers[unitId] = buf;
                        _trackBufferList.Add(buf);
                    }

                    Vector3 pos = air.cachedPosition;
                    Vector3 fwd = air.cachedForwardXZ;
                    float headingDeg = (fwd.sqrMagnitude > 1e-4f)
                        ? NormalizeHeadingDeg(Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg)
                        : 0f;

                    float hpRatio = 1f;
                    bool isAlive = true;
                    if (air.damage != null)
                    {
                        hpRatio = Mathf.Clamp01(air.damage.relHealth);
                        isAlive = !air.damage.isDead;
                    }

                    float suppRatio = (air.suppression != null)
                        ? Mathf.Clamp01(air.suppression.relativeSupression)
                        : 0f;

                    bool wasSpotted = isFriendly || IsAirUnitSpottedByPlayer(air);

                    buf.Ticks[tickIdx] = new RbbTickPose(
                        position: new Float2(pos.x, pos.z),
                        altitudeMeters: pos.y,
                        headingDeg: headingDeg,
                        healthRatio: hpRatio,
                        suppressionRatio: suppRatio,
                        wasSpottedByPlayerAtTick: wasSpotted,
                        isAlive: isAlive,
                        isPresent: true);
                    buf.SeenInCurrentChunk = true;
                }
            }

            _tickCursorInChunk = tickIdx + 1;
            if (_tickCursorInChunk >= RbbTelemetryCodec.DefaultTicksPerChunk)
            {
                FlushCurrentChunkToDisk(allowPartial: false);
            }
        }

        private void FlushCurrentChunkToDisk(bool allowPartial)
        {
            int count = _tickCursorInChunk;
            if (count <= 0)
                return;
            if (!allowPartial && count < RbbTelemetryCodec.DefaultTicksPerChunk)
                return;

            RbbKeyframeChunk chunk = BuildChunkFromActiveBuffer(count);
            if (chunk != null)
            {
                _flushedChunks.Add(chunk);
                if (_activeFileStream != null)
                {
                    try
                    {
                        RbbTelemetryCodec.EncodeChunk(chunk, _activeFileStream);
                        _activeFileStream.Flush(true);
                    }
                    catch (Exception ex)
                    {
                        BlackBoxPlugin.Log?.LogWarning($"[{BlackBoxPlugin.PluginName}] Chunk disk write warning: {ex.Message}");
                    }
                }
            }

            _nextChunkIndex++;
            _chunkStartTimeSec += count * RbbTelemetryCodec.DefaultTickIntervalSec;
            _tickCursorInChunk = 0;
            _pendingChunkEvents.Clear();

            for (int i = 0; i < _trackBufferList.Count; i++)
            {
                _trackBufferList[i].ResetForNextChunk();
            }
        }

        private RbbKeyframeChunk BuildChunkFromActiveBuffer(int tickCount)
        {
            if (tickCount <= 0)
                return null;

            var tracks = new List<RbbUnitTrack>(_trackBufferList.Count);
            for (int i = 0; i < _trackBufferList.Count; i++)
            {
                ActiveTrackBuffer buf = _trackBufferList[i];
                if (!buf.SeenInCurrentChunk)
                    continue;

                var ticksCopy = new RbbTickPose[tickCount];
                Array.Copy(buf.Ticks, 0, ticksCopy, 0, tickCount);
                tracks.Add(new RbbUnitTrack(
                    unitId: buf.UnitId,
                    callsign: buf.Callsign,
                    isFriendlyToPlayer: buf.IsFriendlyToPlayer,
                    role: buf.Role,
                    isAirUnit: buf.IsAirUnit,
                    ticks: ticksCopy));
            }

            var eventsCopy = new List<RbbCombatEvent>(_pendingChunkEvents.Count);
            for (int i = 0; i < _pendingChunkEvents.Count; i++)
            {
                eventsCopy.Add(_pendingChunkEvents[i]);
            }

            return new RbbKeyframeChunk(
                chunkIndex: _nextChunkIndex,
                startTimeSec: _chunkStartTimeSec,
                tickIntervalSec: RbbTelemetryCodec.DefaultTickIntervalSec,
                tickCount: tickCount,
                boundsMin: _mapBoundsMin,
                boundsSize: _mapBoundsSize,
                tracks: tracks,
                events: eventsCopy);
        }

        internal void RecordPlatoonDirectHit(PlatoonDamage platoonDmg, ProjectileAssignment assignment, DirectHitData hitData, DamageData result)
        {
            if (!_isSessionRecording || platoonDmg == null || platoonDmg.platoon == null)
                return;

            PlatoonCore targetPlt = platoonDmg.platoon;
            float dmg = ResolveRecordedDamage(result, hitData.damage);
            if (dmg <= 0.01f)
                return;

            eSides playerSide = ResolvePlayerSide();
            int targetId = GetPlatoonTrackId(targetPlt);
            bool isTargetFriendly = targetPlt.isPlayerPlatoon || targetPlt.side == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsPlatoonSpottedByPlayer(targetPlt);
            Vector3 targetPos3 = targetPlt.cachedPosition;

            bool targetIsAir = targetPlt.targetType == eTargetType.Helo || targetPlt.targetType == eTargetType.Aircraft;
            eRbbBallisticCategory category = ClassifyDirectHitBallisticCategory(assignment, hitData, targetIsAir);

            ExtractShooterTelemetry(
                assignment,
                fallbackShooterPlt: null,
                playerSide: playerSide,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            // Guarantee friendly shooters always have WasShooterSpotted = true (Task 1 review guard)
            if (isShooterFriendly)
                wasShooterSpotted = true;

            CacheRecentAttribution(targetId, category, shooterId, isShooterFriendly, wasShooterSpotted, hasOrigin, shooterPos, shooterAlt);

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: eRbbCombatEventKind.DamageHit,
                ballisticCategory: category,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(targetPos3.x, targetPos3.z),
                targetAltMeters: targetPos3.y,
                damageAmount: dmg));
        }

        internal void RecordPlatoonAreaHit(PlatoonDamage platoonDmg, AreaDamage areaDamage, Vector3 impactPoint, DamageData result)
        {
            if (!_isSessionRecording || platoonDmg == null || platoonDmg.platoon == null || areaDamage == null)
                return;

            float dmg = (result != null && result.damage > 0f) ? result.damage : areaDamage.damage * 0.25f;
            if (dmg <= 0.05f)
                return;

            PlatoonCore targetPlt = platoonDmg.platoon;
            eSides playerSide = ResolvePlayerSide();
            int targetId = GetPlatoonTrackId(targetPlt);
            bool isTargetFriendly = targetPlt.isPlayerPlatoon || targetPlt.side == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsPlatoonSpottedByPlayer(targetPlt);
            Vector3 targetPos3 = impactPoint.sqrMagnitude > 0.01f ? impactPoint : targetPlt.cachedPosition;

            ProjectileAssignment assignment = areaDamage.assignment;
            bool isIndirect = IsIndirectAreaStrike(assignment, areaDamage);
            bool targetIsAir = targetPlt.targetType == eTargetType.Helo || targetPlt.targetType == eTargetType.Aircraft;
            eRbbBallisticCategory category = targetIsAir
                ? eRbbBallisticCategory.AntiAir
                : eRbbBallisticCategory.HighExplosive;
            eRbbCombatEventKind kind = isIndirect
                ? eRbbCombatEventKind.ArtilleryImpact
                : eRbbCombatEventKind.DamageHit;

            ExtractShooterTelemetry(
                assignment,
                fallbackShooterPlt: areaDamage.linkedPlatoon,
                playerSide: playerSide,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            if (isShooterFriendly)
                wasShooterSpotted = true;

            CacheRecentAttribution(targetId, category, shooterId, isShooterFriendly, wasShooterSpotted, hasOrigin, shooterPos, shooterAlt);

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: kind,
                ballisticCategory: category,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(targetPos3.x, targetPos3.z),
                targetAltMeters: targetPos3.y,
                damageAmount: dmg));
        }

        internal void RecordAirDirectHit(AirUnitDamageController airDmg, ProjectileAssignment assignment, DirectHitData hitData, DamageData result)
        {
            if (!_isSessionRecording || airDmg == null || airDmg.core == null)
                return;

            AirUnitCore targetAir = airDmg.core;
            float dmg = ResolveRecordedDamage(result, hitData.damage);
            if (dmg <= 0.01f)
                return;

            eSides playerSide = ResolvePlayerSide();
            int targetId = GetAirUnitTrackId(targetAir);
            bool isTargetFriendly = TryGetAirUnitSide(targetAir, out eSides targetAirSide) && targetAirSide == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsAirUnitSpottedByPlayer(targetAir);
            Vector3 targetPos3 = targetAir.cachedPosition;

            ExtractShooterTelemetry(
                assignment,
                fallbackShooterPlt: null,
                playerSide: playerSide,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            if (isShooterFriendly)
                wasShooterSpotted = true;

            CacheRecentAttribution(targetId, eRbbBallisticCategory.AntiAir, shooterId, isShooterFriendly, wasShooterSpotted, hasOrigin, shooterPos, shooterAlt);

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: eRbbCombatEventKind.DamageHit,
                ballisticCategory: eRbbBallisticCategory.AntiAir,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(targetPos3.x, targetPos3.z),
                targetAltMeters: targetPos3.y,
                damageAmount: dmg));
        }

        internal void RecordAirAreaHit(AirUnitDamageController airDmg, AreaDamage areaDamage, Vector3 impactPoint, DamageData result)
        {
            if (!_isSessionRecording || airDmg == null || airDmg.core == null || areaDamage == null)
                return;

            float dmg = (result != null && result.damage > 0f) ? result.damage : areaDamage.damage * 0.25f;
            if (dmg <= 0.05f)
                return;

            AirUnitCore targetAir = airDmg.core;
            eSides playerSide = ResolvePlayerSide();
            int targetId = GetAirUnitTrackId(targetAir);
            bool isTargetFriendly = TryGetAirUnitSide(targetAir, out eSides targetAirAreaSide) && targetAirAreaSide == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsAirUnitSpottedByPlayer(targetAir);
            Vector3 targetPos3 = targetAir.cachedPosition;

            ExtractShooterTelemetry(
                areaDamage.assignment,
                fallbackShooterPlt: areaDamage.linkedPlatoon,
                playerSide: playerSide,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            if (isShooterFriendly)
                wasShooterSpotted = true;

            CacheRecentAttribution(targetId, eRbbBallisticCategory.AntiAir, shooterId, isShooterFriendly, wasShooterSpotted, hasOrigin, shooterPos, shooterAlt);

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: eRbbCombatEventKind.DamageHit,
                ballisticCategory: eRbbBallisticCategory.AntiAir,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(targetPos3.x, targetPos3.z),
                targetAltMeters: targetPos3.y,
                damageAmount: dmg));
        }

        internal void RecordUnitLoss(UnitCore unit, UnitDeathEventData uded)
        {
            if (!_isSessionRecording || unit == null)
                return;

            PlatoonCore targetPlt = unit.platoon;
            if (targetPlt == null)
                return;

            eSides playerSide = ResolvePlayerSide();
            int targetId = GetPlatoonTrackId(targetPlt);
            bool isTargetFriendly = targetPlt.isPlayerPlatoon || targetPlt.side == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsPlatoonSpottedByPlayer(targetPlt);
            Vector3 pos3 = unit.cachedPos.sqrMagnitude > 0.01f ? unit.cachedPos : targetPlt.cachedPosition;

            bool isHeloKill = targetPlt.targetType == eTargetType.Helo;
            bool hasFriendlyKillingCmdr = uded != null && uded.killingCmdr != null && uded.killingCmdr.side == playerSide;
            ResolveKillAttribution(
                targetId,
                uded != null ? uded.killer : null,
                hasFriendlyKillingCmdr,
                playerSide,
                defaultCategory: isHeloKill ? eRbbBallisticCategory.AntiAir : eRbbBallisticCategory.KineticSabot,
                out eRbbBallisticCategory category,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            if (isShooterFriendly)
                wasShooterSpotted = true;

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: isHeloKill ? eRbbCombatEventKind.AirDowned : eRbbCombatEventKind.UnitKill,
                ballisticCategory: category,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(pos3.x, pos3.z),
                targetAltMeters: pos3.y,
                damageAmount: 45f));
        }

        internal void RecordPlatoonLoss(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (!_isSessionRecording || plt == null)
                return;

            // Only record actual combat destruction as PlatoonWiped (ignore Retreated / Undeployed / Removed)
            if (pded != null && pded.eolState != ePltEOLState.Destroyed)
                return;

            eSides playerSide = ResolvePlayerSide();
            int targetId = GetPlatoonTrackId(plt);
            bool isTargetFriendly = plt.isPlayerPlatoon || plt.side == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsPlatoonSpottedByPlayer(plt);
            Vector3 pos3 = plt.cachedPosition;
            bool isHelo = plt.targetType == eTargetType.Helo;

            bool hasFriendlyKillingCmdr = pded != null && pded.killingCmdr != null && pded.killingCmdr.side == playerSide;
            ResolveKillAttribution(
                targetId,
                pded != null ? pded.killer : null,
                hasFriendlyKillingCmdr,
                playerSide,
                defaultCategory: isHelo ? eRbbBallisticCategory.AntiAir : eRbbBallisticCategory.KineticSabot,
                out eRbbBallisticCategory category,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            if (isShooterFriendly)
                wasShooterSpotted = true;

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: eRbbCombatEventKind.PlatoonWiped,
                ballisticCategory: category,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(pos3.x, pos3.z),
                targetAltMeters: pos3.y,
                damageAmount: 100f));
        }

        internal void RecordAirUnitLoss(AirUnitCore air, AirUnitDeathEventData aded)
        {
            if (!_isSessionRecording || air == null)
                return;

            // Only record actual shootdowns, not routine off-map egress
            bool wasKilled = (aded != null && (aded.killer != null || aded.killingCmdr != null))
                || (air.damage != null && air.damage.isDead);
            if (!wasKilled)
                return;

            eSides playerSide = ResolvePlayerSide();
            int targetId = GetAirUnitTrackId(air);
            bool isTargetFriendly = TryGetAirUnitSide(air, out eSides deadAirSide) && deadAirSide == playerSide;
            bool wasTargetSpotted = isTargetFriendly || IsAirUnitSpottedByPlayer(air);
            Vector3 pos3 = air.cachedPosition;

            bool hasFriendlyKillingCmdr = aded != null && aded.killingCmdr != null && aded.killingCmdr.side == playerSide;
            ResolveKillAttribution(
                targetId,
                aded != null ? aded.killer : null,
                hasFriendlyKillingCmdr,
                playerSide,
                defaultCategory: eRbbBallisticCategory.AntiAir,
                out eRbbBallisticCategory category,
                out int shooterId,
                out bool isShooterFriendly,
                out bool wasShooterSpotted,
                out bool hasOrigin,
                out Float2 shooterPos,
                out float shooterAlt);

            if (isShooterFriendly)
                wasShooterSpotted = true;

            _pendingChunkEvents.Add(new RbbCombatEvent(
                timeSec: _battleTimeSec,
                kind: eRbbCombatEventKind.AirDowned,
                ballisticCategory: eRbbBallisticCategory.AntiAir,
                shooterUnitId: shooterId,
                targetUnitId: targetId,
                isShooterFriendlyToPlayer: isShooterFriendly,
                isTargetFriendlyToPlayer: isTargetFriendly,
                wasShooterSpotted: wasShooterSpotted,
                wasTargetSpotted: wasTargetSpotted,
                hasShooterOrigin: hasOrigin,
                shooterPos: shooterPos,
                shooterAltMeters: shooterAlt,
                targetPos: new Float2(pos3.x, pos3.z),
                targetAltMeters: pos3.y,
                damageAmount: 85f));
        }

        private void CacheRecentAttribution(
            int targetId,
            eRbbBallisticCategory category,
            int shooterId,
            bool isShooterFriendly,
            bool wasShooterSpotted,
            bool hasOrigin,
            Float2 shooterPos,
            float shooterAlt)
        {
            _recentAttributionByTarget[targetId] = new RecentHitAttribution
            {
                TimeSec = _battleTimeSec,
                Category = category,
                ShooterUnitId = shooterId,
                IsShooterFriendly = isShooterFriendly,
                WasShooterSpotted = isShooterFriendly || wasShooterSpotted,
                HasShooterOrigin = hasOrigin,
                ShooterPos = shooterPos,
                ShooterAltMeters = shooterAlt
            };
        }

        private void ResolveKillAttribution(
            int targetId,
            PlatoonCore explicitKiller,
            bool hasFriendlyKillingCmdr,
            eSides playerSide,
            eRbbBallisticCategory defaultCategory,
            out eRbbBallisticCategory category,
            out int shooterId,
            out bool isShooterFriendly,
            out bool wasShooterSpotted,
            out bool hasOrigin,
            out Float2 shooterPos,
            out float shooterAlt)
        {
            if (_recentAttributionByTarget.TryGetValue(targetId, out RecentHitAttribution recent)
                && (_battleTimeSec - recent.TimeSec) <= 2.5f)
            {
                category = recent.Category;
                shooterId = recent.ShooterUnitId;
                isShooterFriendly = recent.IsShooterFriendly;
                wasShooterSpotted = recent.IsShooterFriendly || recent.WasShooterSpotted;
                hasOrigin = recent.HasShooterOrigin;
                shooterPos = recent.ShooterPos;
                shooterAlt = recent.ShooterAltMeters;
                return;
            }

            category = defaultCategory;
            if (explicitKiller != null && explicitKiller.isNotNull)
            {
                shooterId = GetPlatoonTrackId(explicitKiller);
                isShooterFriendly = explicitKiller.isPlayerPlatoon || explicitKiller.side == playerSide;
                wasShooterSpotted = isShooterFriendly || IsPlatoonSpottedByPlayer(explicitKiller);
                Vector3 kp = explicitKiller.cachedPosition;
                hasOrigin = true;
                shooterPos = new Float2(kp.x, kp.z);
                shooterAlt = kp.y;
                if (explicitKiller.parameters != null)
                {
                    if (explicitKiller.parameters.isArtillery || explicitKiller.parameters.isMortar)
                        category = eRbbBallisticCategory.HighExplosive;
                    else if (explicitKiller.parameters.isAA || explicitKiller.parameters.isSAM)
                        category = eRbbBallisticCategory.AntiAir;
                }
                return;
            }

            shooterId = -1;
            isShooterFriendly = hasFriendlyKillingCmdr;
            wasShooterSpotted = isShooterFriendly;
            hasOrigin = false;
            shooterPos = Float2.Zero;
            shooterAlt = 0f;
        }

        private static void ExtractShooterTelemetry(
            ProjectileAssignment assignment,
            PlatoonCore fallbackShooterPlt,
            eSides playerSide,
            out int shooterId,
            out bool isShooterFriendly,
            out bool wasShooterSpotted,
            out bool hasOrigin,
            out Float2 shooterPos,
            out float shooterAlt)
        {
            PlatoonCore shooterPlt = assignment != null ? assignment.shooter : null;
            if (shooterPlt == null)
                shooterPlt = fallbackShooterPlt;

            if (shooterPlt != null && shooterPlt.isNotNull)
            {
                shooterId = GetPlatoonTrackId(shooterPlt);
                isShooterFriendly = shooterPlt.isPlayerPlatoon || shooterPlt.side == playerSide;
                wasShooterSpotted = isShooterFriendly || IsPlatoonSpottedByPlayer(shooterPlt);
                Vector3 sp = shooterPlt.cachedPosition;
                if (assignment != null && assignment.indivShooter != null && assignment.indivShooter.cachedPos.sqrMagnitude > 0.01f)
                {
                    sp = assignment.indivShooter.cachedPos;
                }
                hasOrigin = true;
                shooterPos = new Float2(sp.x, sp.z);
                shooterAlt = sp.y;
                return;
            }

            AirUnitCore airShooter = assignment != null ? assignment.airUnitShooter : null;
            if (airShooter != null)
            {
                shooterId = GetAirUnitTrackId(airShooter);
                isShooterFriendly = TryGetAirUnitSide(airShooter, out eSides shooterAirSide)
                    ? shooterAirSide == playerSide
                    : assignment.shooterSide == playerSide;
                wasShooterSpotted = isShooterFriendly || IsAirUnitSpottedByPlayer(airShooter);
                Vector3 ap = airShooter.cachedPosition;
                hasOrigin = true;
                shooterPos = new Float2(ap.x, ap.z);
                shooterAlt = ap.y;
                return;
            }

            if (assignment != null && assignment.projectile != null && assignment.projectile.spawnPosition.sqrMagnitude > 0.01f)
            {
                shooterId = -1;
                isShooterFriendly = assignment.shooterSide == playerSide;
                wasShooterSpotted = isShooterFriendly;
                Vector3 pp = assignment.projectile.spawnPosition;
                hasOrigin = true;
                shooterPos = new Float2(pp.x, pp.z);
                shooterAlt = pp.y;
                return;
            }

            shooterId = -1;
            isShooterFriendly = assignment != null && assignment.shooterSide == playerSide;
            wasShooterSpotted = isShooterFriendly;
            hasOrigin = false;
            shooterPos = Float2.Zero;
            shooterAlt = 0f;
        }

        private static eRbbBallisticCategory ClassifyDirectHitBallisticCategory(
            ProjectileAssignment assignment,
            DirectHitData hitData,
            bool targetIsAir)
        {
            if (targetIsAir || (assignment != null && assignment.isTargetInAir))
                return eRbbBallisticCategory.AntiAir;

            ProjectileCore proj = assignment != null ? assignment.projectile : null;
            if (proj != null)
            {
                if (proj.needsActiveGuidance || proj.movement is ProjectileMover_Guided)
                    return eRbbBallisticCategory.Atgm;

                if (proj.movement is ProjectileMover_Ballistic_Arty || proj.movement is ProjectileMover_TAArtyBallistic)
                    return eRbbBallisticCategory.HighExplosive;

                if (proj.values != null && proj.values.isIndirect)
                    return eRbbBallisticCategory.HighExplosive;
            }

            if (hitData.isHeat && hitData.AP >= 10)
                return eRbbBallisticCategory.Atgm;

            if (hitData.AP >= 4)
                return eRbbBallisticCategory.KineticSabot;

            if (hitData.damage >= 5.0f)
                return eRbbBallisticCategory.HighExplosive;

            return eRbbBallisticCategory.SmallArms;
        }

        private static bool IsIndirectAreaStrike(ProjectileAssignment assignment, AreaDamage areaDamage)
        {
            if (assignment != null)
            {
                if (assignment.tacAid != null)
                    return true;
                ProjectileCore proj = assignment.projectile;
                if (proj != null)
                {
                    if (proj.movement is ProjectileMover_Ballistic_Arty || proj.movement is ProjectileMover_TAArtyBallistic)
                        return true;
                    if (proj.values != null && proj.values.isIndirect)
                        return true;
                }
            }

            if (areaDamage != null && areaDamage.linkedPlatoon != null && areaDamage.linkedPlatoon.parameters != null)
            {
                var p = areaDamage.linkedPlatoon.parameters;
                if (p.isArtillery || p.isMortar)
                    return true;
            }

            return false;
        }

        private static float ResolveRecordedDamage(DamageData result, float rawHitDamage)
        {
            if (result != null && result.damage > 0.01f)
                return result.damage;
            if (rawHitDamage > 0.05f)
                return Mathf.Max(0.5f, rawHitDamage * 0.15f);
            return 0f;
        }

        private static int GetPlatoonTrackId(PlatoonCore plt)
        {
            int raw = plt.cachedInstanceID != 0 ? plt.cachedInstanceID : plt.GetInstanceID();
            return raw >= 0 ? (raw + 1) : (Math.Abs(raw) + 1);
        }

        private static bool TryGetAirUnitSide(AirUnitCore air, out eSides side)
        {
            if (air != null && air.taController != null && air.taController.caller != null)
            {
                side = air.side;
                return true;
            }
            side = default;
            return false;
        }

        private static int GetAirUnitTrackId(AirUnitCore air)
        {
            int raw = air.instanceID != 0 ? air.instanceID : air.GetInstanceID();
            return 1_000_000_000 + (Math.Abs(raw) % 900_000_000);
        }

        private static bool IsPlatoonSpottedByPlayer(PlatoonCore plt)
        {
            if (plt == null)
                return false;
            try
            {
                return plt.IsSpotted() || plt.IsVisibleToPlr();
            }
            catch
            {
                return false;
            }
        }

        private static bool IsAirUnitSpottedByPlayer(AirUnitCore air)
        {
            if (air == null)
                return false;
            try
            {
                return air.IsSpotted() || air.IsVisibleToPlr();
            }
            catch
            {
                return false;
            }
        }

        internal static eSides ResolvePlayerSide()
        {
            if (GameQueries.activePlayer != null)
                return GameQueries.activePlayer.side;
            return GameQueries.IsPlayerRed ? eSides.Red : eSides.Blue;
        }

        private static eRbbUnitRole ClassifyPlatoonRole(PlatoonCore plt)
        {
            if (plt == null)
                return eRbbUnitRole.Unknown;

            PlatoonParameters p = plt.parameters;
            if (p != null)
            {
                if (p.isHelicopter || plt.targetType == eTargetType.Helo)
                    return eRbbUnitRole.Helicopter;
                if (p.isHQ)
                    return eRbbUnitRole.Headquarters;
                if (p.isSupply)
                    return eRbbUnitRole.Supply;
                if (p.isAA || p.isSAM || p.isHeavyAA)
                    return eRbbUnitRole.AntiAir;
                if (p.isArtillery || p.isMortar || p.isHeavyArtillery)
                    return eRbbUnitRole.Artillery;
                if (p.isLandRecon)
                    return eRbbUnitRole.Recon;
            }

            switch (plt.displayType)
            {
                case eDisplayType.Armored:
                case eDisplayType.ArmorCompany:
                case eDisplayType.EngArmor:
                    return eRbbUnitRole.Tank;
                case eDisplayType.AntiTank:
                    return eRbbUnitRole.Atgm;
                case eDisplayType.Mechanized:
                case eDisplayType.ACAV:
                    return eRbbUnitRole.MechanizedInfantry;
                case eDisplayType.Motorized:
                case eDisplayType.AirAssaultInf:
                case eDisplayType.TruckInf:
                case eDisplayType.Engineer:
                case eDisplayType.MDTransport:
                    return eRbbUnitRole.Infantry;
                case eDisplayType.Recon:
                    return eRbbUnitRole.Recon;
                case eDisplayType.AntiAir:
                case eDisplayType.SAM:
                case eDisplayType.Radar:
                case eDisplayType.SAMCompany:
                    return eRbbUnitRole.AntiAir;
                case eDisplayType.Artillery:
                case eDisplayType.MLRS:
                case eDisplayType.SPMortar:
                case eDisplayType.InfMortar:
                case eDisplayType.TowMortar:
                case eDisplayType.ArtyCompany:
                    return eRbbUnitRole.Artillery;
                case eDisplayType.AtkHelo:
                case eDisplayType.ReconHelo:
                case eDisplayType.SupplyHelo:
                case eDisplayType.TransportHelo:
                    return eRbbUnitRole.Helicopter;
                case eDisplayType.Command:
                    return eRbbUnitRole.Headquarters;
                case eDisplayType.Supply:
                    return eRbbUnitRole.Supply;
            }

            if (p != null)
            {
                if (p.isMechInf) return eRbbUnitRole.MechanizedInfantry;
                if (p.isInfOnly || p.hasInfantry) return eRbbUnitRole.Infantry;
            }

            return eRbbUnitRole.Tank;
        }

        private static string ResolvePlatoonCallsign(PlatoonCore plt)
        {
            if (plt == null)
                return "UNIT";

            string cs = plt.callsign;
            string model = null;
            try
            {
                if (plt.parameters != null)
                    model = plt.parameters.displayName;
            }
            catch { }

            if (!string.IsNullOrEmpty(cs) && !string.IsNullOrEmpty(model))
                return $"{cs} {model}";
            if (!string.IsNullOrEmpty(model))
                return model;
            if (!string.IsNullOrEmpty(cs))
                return cs;
            return $"PLT-{Math.Abs(plt.cachedInstanceID) % 1000}";
        }

        private static string ResolveAirUnitCallsign(AirUnitCore air)
        {
            if (air == null)
                return "AIR";
            try
            {
                if (air.airUnitParameters != null && !string.IsNullOrEmpty(air.airUnitParameters.name))
                    return air.airUnitParameters.name;
            }
            catch { }
            return $"AIR-{Math.Abs(air.instanceID) % 1000}";
        }

        private static void ResolveMapBounds(out Float2 boundsMin, out Float2 boundsSize)
        {
            try
            {
                Bounds b = MapInfo.GetBounds();
                if (b.size.x < 100f || b.size.z < 100f)
                    b = MapInfo.GetPlayBounds();

                if (b.size.x >= 100f && b.size.z >= 100f)
                {
                    const float margin = 1024f;
                    boundsMin = new Float2(b.min.x - margin, b.min.z - margin);
                    boundsSize = new Float2(b.size.x + margin * 2f, b.size.z + margin * 2f);
                    return;
                }
            }
            catch { }

            boundsMin = RbbKeyframeChunk.DefaultBoundsMin;
            boundsSize = RbbKeyframeChunk.DefaultBoundsSize;
        }

        private static string ResolveActiveMapName()
        {
            try
            {
                if (MapLoadingController.active != null && MapLoadingController.active.activeScene != null)
                {
                    string n = MapLoadingController.active.activeScene.internalName;
                    if (!string.IsNullOrWhiteSpace(n))
                        return n;
                }
                if (MapInfo.active != null && !string.IsNullOrWhiteSpace(MapInfo.active.mapName))
                    return MapInfo.active.mapName;
            }
            catch { }
            return "Fulda";
        }

        private static string SanitizeFileNameToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Battle";

            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = new List<char>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (Array.IndexOf(invalid, c) >= 0 || char.IsWhiteSpace(c))
                    chars.Add('_');
                else
                    chars.Add(c);
            }
            return chars.Count > 0 ? new string(chars.ToArray()) : "Battle";
        }

        private static int GetConfiguredMaxReplays()
        {
            int cap = BlackBoxPlugin.MaxReplayFiles != null
                ? BlackBoxPlugin.MaxReplayFiles.Value
                : RbbTelemetryCodec.DefaultMaxReplayFiles;
            return Math.Max(1, Math.Min(250, cap));
        }

        private static void PruneOldReplayFiles(string directory, int keepCount)
        {
            try
            {
                var dirInfo = new DirectoryInfo(directory);
                if (!dirInfo.Exists)
                    return;

                FileInfo[] files = dirInfo.GetFiles("*.rbb");
                if (files.Length <= keepCount)
                    return;

                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = Math.Max(0, keepCount); i < files.Length; i++)
                {
                    try { files[i].Delete(); } catch { }
                }
            }
            catch { }
        }

        private static float NormalizeHeadingDeg(float deg)
        {
            float d = deg % 360f;
            if (d < 0f) d += 360f;
            return d;
        }
    }

    // =========================================================================
    // Harmony Patches [1..9] — Telemetry Damage, Loss & End-of-Battle Flush
    // =========================================================================

    [HarmonyPatch(typeof(PlatoonDamage), nameof(PlatoonDamage.ReceiveDamage))]
    internal static class Patch_PlatoonDamage_ReceiveDamage
    {
        private static void Postfix(PlatoonDamage __instance, ProjectileAssignment assignment, DirectHitData hitData, DamageData __result)
        {
            BattleRecorderService.Instance?.RecordPlatoonDirectHit(__instance, assignment, hitData, __result);
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), nameof(PlatoonDamage.ReceiveAreaDamage))]
    internal static class Patch_PlatoonDamage_ReceiveAreaDamage
    {
        private static void Postfix(PlatoonDamage __instance, AreaDamage areaDamage, Vector3 impactPoint, DamageData __result)
        {
            BattleRecorderService.Instance?.RecordPlatoonAreaHit(__instance, areaDamage, impactPoint, __result);
        }
    }

    [HarmonyPatch(typeof(AirUnitDamageController), nameof(AirUnitDamageController.ReceiveDamage))]
    internal static class Patch_AirUnitDamageController_ReceiveDamage
    {
        private static void Postfix(AirUnitDamageController __instance, ProjectileAssignment assignment, DirectHitData hitData, DamageData __result)
        {
            BattleRecorderService.Instance?.RecordAirDirectHit(__instance, assignment, hitData, __result);
        }
    }

    [HarmonyPatch(typeof(AirUnitDamageController), nameof(AirUnitDamageController.ReceiveAreaDamage))]
    internal static class Patch_AirUnitDamageController_ReceiveAreaDamage
    {
        private static void Postfix(AirUnitDamageController __instance, AreaDamage areaDamage, Vector3 impactPoint, DamageData __result)
        {
            BattleRecorderService.Instance?.RecordAirAreaHit(__instance, areaDamage, impactPoint, __result);
        }
    }

    [HarmonyPatch(typeof(KillReporter), "UnitDeathHandler")]
    internal static class Patch_KillReporter_UnitDeathHandler
    {
        private static void Postfix(UnitCore unit, UnitDeathEventData uded)
        {
            BattleRecorderService.Instance?.RecordUnitLoss(unit, uded);
        }
    }

    [HarmonyPatch(typeof(KillReporter), "PlatoonDeathHandler")]
    internal static class Patch_KillReporter_PlatoonDeathHandler
    {
        private static void Postfix(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            BattleRecorderService.Instance?.RecordPlatoonLoss(plt, pded);
        }
    }

    [HarmonyPatch(typeof(KillReporter), "AirUnitRemovedHandler")]
    internal static class Patch_KillReporter_AirUnitRemovedHandler
    {
        private static void Postfix(AirUnitCore unit, AirUnitDeathEventData aded)
        {
            BattleRecorderService.Instance?.RecordAirUnitLoss(unit, aded);
        }
    }

    [HarmonyPatch(typeof(GameController), nameof(GameController.EndSession), new[] { typeof(eSides), typeof(eGameResult), typeof(eSessionEndType) })]
    internal static class Patch_GameController_EndSession
    {
        private static void Postfix()
        {
            BattleRecorderService.Instance?.NotifyBattleFinished();
            TacViewScrubberUI.Instance?.NotifyEndOfBattleReached();
        }
    }

    [HarmonyPatch(typeof(PostBattleInfoBase), "OnGameFinished")]
    internal static class Patch_PostBattleInfoBase_OnGameFinished
    {
        private static void Postfix(PostBattleInfoBase __instance)
        {
            BattleRecorderService.Instance?.NotifyBattleFinished();
            TacViewScrubberUI.Instance?.OnPostBattleInfoShown(__instance);
        }
    }
}
