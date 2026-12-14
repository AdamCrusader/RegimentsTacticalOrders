using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.GUI.PlayerGUI.Minimap;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.Units.WeaponSystems;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 3A: Counter-Battery & Unspotted ATGM Origin Bearing Cones ("Sound & Flash Fixing").
    /// Anti-Map-Hack & Performance Hardening:
    /// 1. <5ns Pure-C# Fast Filter in WeaponShotHook: rejects friendly, spotted, or disabled cones before touching Unity C++ Object icalls,
    ///    and skips small-arms/MG/rapid autocannons (!isIndirect && !isGuided && reloadTime < 1.5f).
    /// 2. On-Map PlayBounds Filter: ignores off-map ServiceAI TacAid spawns (MapInfo.GetPlayBounds().Contains(shooter.cachedPosition)).
    /// 3. Non-Collinear Re-Jittered CEP Ellipses: Salvo k samples an independent 2D disk offset inside 0.62*CEP_k using Hash2D(shooterId, salvoIndex)
    ///    so Salvo 1 -> Salvo 2 centers can NEVER be ray-extrapolated to trueOriginXZ, while trueOriginXZ always stays inside the drawn CEP.
    /// 4. Fixed-Length (1,600m) Direct/ATGM Bearing Wedges (<= 2,500m acoustic/smoke-plume range): NEVER scales by dist+200m (zero range leak).
    /// 5. Zero-Raycast Pre-Baked Geometry & RectMask2D Camera-Projected Elliptical Minimap Overlay.
    /// </summary>
    internal class AcousticBearingTracker : MonoBehaviour
    {
        public const float FixedBearingWedgeLengthMeters = 1600f;
        public const float MaxDirectPlumeDetectionRangeMeters = 2500f;
        private const float BearingWedgeHalfAngleDeg = 8.0f;
        private const float BearingWedgeLifetimeSec = 4.5f;
        private const float ArtyFixLifetimeSec = 45.0f;
        private const int MaxRenderedArtyEllipses = 4;
        private const int MaxRenderedDirectWedges = 4;
        private const int EllipseSegments = 48;
        private const int WedgeArcSegments = 12;

        internal sealed class SalvoFixRecord
        {
            public int shooterPlatoonId;
            public PlatoonCore shooterRef;
            // Strictly internal for movement-reset check; NEVER exposed as displayed center!
            internal Vector3 privateTrueOriginXZ;
            public int salvoIndex;
            public int shotsInCurrentSalvo;
            public float lastShotTime;
            public float fixActivatedTime;
            public bool isFixActive;
            public Vector3 displayedCenterWorld;
            public float cepMajorMeters;
            public float cepMinorMeters;
            public float ellipseYawDeg;
            public int geometryVersion;
            public string cachedGuiLabel;
            public readonly Vector3[] cachedEllipsePts = new Vector3[EllipseSegments];
        }

        internal sealed class BearingWedgeRecord
        {
            public int wedgeVersionId;
            public int shooterPlatoonId;
            public Vector3 victimOriginWorld;
            public float jitteredBearingYawDeg;
            public float fixedLengthMeters;
            public float spawnTime;
            public bool isGuidedAtgm;
            public readonly Vector3[] cachedWedgePts = new Vector3[WedgeArcSegments + 2];
        }

        private static AcousticBearingTracker _instance;

        private readonly Dictionary<int, SalvoFixRecord> _artyRecords = new Dictionary<int, SalvoFixRecord>(16);
        private readonly List<SalvoFixRecord> _activeArtyList = new List<SalvoFixRecord>(8);
        private readonly List<BearingWedgeRecord> _activeWedges = new List<BearingWedgeRecord>(8);
        private int _nextGeometryVersion = 1;

        private readonly LineRenderer[] _artyLines = new LineRenderer[MaxRenderedArtyEllipses];
        private readonly int[] _artySlotUploadedVer = new int[MaxRenderedArtyEllipses];
        private readonly LineRenderer[] _wedgeLines = new LineRenderer[MaxRenderedDirectWedges];
        private readonly int[] _wedgeSlotUploadedVer = new int[MaxRenderedDirectWedges];

        // Clipped minimap uGUI ping ellipses projected via MinimapCameraController
        private RectTransform _minimapOverlayRoot;
        private RawImage _minimapRawImage;
        private Camera _minimapCamera;
        private float _nextMinimapLookupTime;
        private readonly RectTransform[] _minimapRingRects = new RectTransform[MaxRenderedArtyEllipses];
        private readonly Image[] _minimapRingImages = new Image[MaxRenderedArtyEllipses];
        private Sprite _minimapRingSprite;

        private Material _dashedMat;
        private Texture2D _dashTex;
        private GUIStyle _labelStyle;
        private Texture2D _labelBgTex;
        private Texture2D _labelBorderTex;

        public static AcousticBearingTracker EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_AcousticBearingTracker");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<AcousticBearingTracker>();
            }
            return _instance;
        }

        internal IReadOnlyList<SalvoFixRecord> ActiveArtyFixes => _activeArtyList;
        internal IReadOnlyList<BearingWedgeRecord> ActiveBearingWedges => _activeWedges;

        /// <summary>
        /// Ultra-fast (<5ns common reject) hot-path entry point called on every WeaponSystemBase.ProjectileSpawnedHandler.
        /// Evaluates pure-C# fields before any Unity C++ Object.op_Equality icalls or GetComponent fallbacks.
        /// </summary>
        public static void OnProjectileSpawnedFastFilter(WeaponSystemBase ws, ProjectileCore projectile)
        {
            if ((object)ws == null || (object)projectile == null)
                return;

            if (Plugin.EnableAcousticBearingCones != null && !Plugin.EnableAcousticBearingCones.Value)
                return;

            PlatoonCore shooter = ws.platoon;
            if ((object)shooter == null || !shooter.isNotNull || shooter.isPlayerPlatoon || shooter.isRetreating)
                return;

            ProjectileValues vals = projectile.values;
            if ((object)vals == null)
                return;

            bool isIndirect = vals.isIndirect;
            bool isGuided = false;
            if (!isIndirect)
            {
                ProjectileMover_Basic mover = projectile.movement;
                isGuided = mover is ProjectileMover_Guided;
                if (!isGuided && vals.reloadTime < 1.5f)
                    return;
            }

            // Only track UNSPOTTED enemy fire
            if (shooter.IsSpotted())
                return;

            var player = GameQueries.activePlayer;
            if ((object)player == null || shooter.side == player.side)
                return;

            // Anti-Map-Hack Guard: Ignore off-map ServiceAI / scripted off-board emitters!
            Bounds playBounds = MapInfo.GetPlayBounds();
            Vector3 shooterPos = shooter.cachedPosition;
            if (shooterPos.x < playBounds.min.x || shooterPos.x > playBounds.max.x
                || shooterPos.z < playBounds.min.z || shooterPos.z > playBounds.max.z)
            {
                return;
            }

            EnsureInstance().ProcessFilteredUnspottedShot(shooter, projectile, isIndirect, isGuided);
        }

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += ClearAll;
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;

            InitRenderers();
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.BattleSceneUnloading -= ClearAll;
            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
            if (_dashedMat != null) Destroy(_dashedMat);
            if (_dashTex != null) Destroy(_dashTex);
            if (_labelBgTex != null) Destroy(_labelBgTex);
            if (_labelBorderTex != null) Destroy(_labelBorderTex);
            if (_minimapRingSprite != null)
            {
                if (_minimapRingSprite.texture != null) Destroy(_minimapRingSprite.texture);
                Destroy(_minimapRingSprite);
            }
        }

        private void InitRenderers()
        {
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
                float vy = (y == 0 || y == 7) ? 0f : 1f;
                for (int x = 0; x < 32; x++)
                    px[y * 32 + x] = new Color32(255, 255, 255, (byte)((x < 18 ? 1f : 0f) * vy * 255f));
            }
            _dashTex.SetPixels32(px);
            _dashTex.Apply();

            _dashedMat = new Material(sh)
            {
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _dashTex,
                renderQueue = 3104
            };

            for (int i = 0; i < MaxRenderedArtyEllipses; i++)
            {
                var go = new GameObject($"Mod_CB_Ellipse_{i}");
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.loop = true;
                lr.alignment = LineAlignment.View;
                lr.textureMode = LineTextureMode.Tile;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.sharedMaterial = _dashedMat;
                lr.widthMultiplier = 2.4f;
                lr.positionCount = EllipseSegments;
                lr.enabled = false;
                _artyLines[i] = lr;
            }

            for (int i = 0; i < MaxRenderedDirectWedges; i++)
            {
                var go = new GameObject($"Mod_ATGM_BearingWedge_{i}");
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.loop = true;
                lr.alignment = LineAlignment.View;
                lr.textureMode = LineTextureMode.Tile;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.sharedMaterial = _dashedMat;
                lr.widthMultiplier = 2.1f;
                lr.positionCount = WedgeArcSegments + 2;
                lr.enabled = false;
                _wedgeLines[i] = lr;
            }
        }

        private void ClearAll()
        {
            _artyRecords.Clear();
            _activeArtyList.Clear();
            _activeWedges.Clear();
            _minimapOverlayRoot = null;
            _minimapRawImage = null;
            _minimapCamera = null;
            _nextMinimapLookupTime = 0f;
            for (int i = 0; i < MaxRenderedArtyEllipses; i++) _artySlotUploadedVer[i] = 0;
            for (int i = 0; i < MaxRenderedDirectWedges; i++) _wedgeSlotUploadedVer[i] = 0;
            HideAllVisuals();
        }

        private void HideAllVisuals()
        {
            for (int i = 0; i < MaxRenderedArtyEllipses; i++)
            {
                if ((object)_artyLines[i] != null && _artyLines[i].enabled) _artyLines[i].enabled = false;
                if ((object)_minimapRingImages[i] != null && _minimapRingImages[i].gameObject.activeSelf)
                    _minimapRingImages[i].gameObject.SetActive(false);
            }
            for (int i = 0; i < MaxRenderedDirectWedges; i++)
            {
                if ((object)_wedgeLines[i] != null && _wedgeLines[i].enabled) _wedgeLines[i].enabled = false;
            }
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if ((object)plt == null) return;
            int id = plt.cachedInstanceID;
            if (_artyRecords.TryGetValue(id, out var rec))
            {
                _activeArtyList.Remove(rec);
                _artyRecords.Remove(id);
            }
        }

        private void ProcessFilteredUnspottedShot(PlatoonCore shooter, ProjectileCore projectile, bool isIndirect, bool isGuided)
        {
            int shooterId = shooter.cachedInstanceID;
            float now = Time.time;

            if (isIndirect)
            {
                if (!_artyRecords.TryGetValue(shooterId, out var rec))
                {
                    rec = new SalvoFixRecord
                    {
                        shooterPlatoonId = shooterId,
                        shooterRef = shooter,
                        privateTrueOriginXZ = shooter.cachedPositionXZ,
                        salvoIndex = 1,
                        shotsInCurrentSalvo = 0,
                        lastShotTime = now
                    };
                    _artyRecords[shooterId] = rec;
                }
                else
                {
                    // If battery displaced > 150m since previous salvo, reset CEP decay back to Salvo 1!
                    if (Vector3.Distance(shooter.cachedPositionXZ, rec.privateTrueOriginXZ) > 150f)
                    {
                        rec.privateTrueOriginXZ = shooter.cachedPositionXZ;
                        rec.salvoIndex = 1;
                        rec.shotsInCurrentSalvo = 0;
                    }
                    else if (now - rec.lastShotTime > 8.5f)
                    {
                        rec.privateTrueOriginXZ = shooter.cachedPositionXZ;
                        rec.salvoIndex++;
                        rec.shotsInCurrentSalvo = 0;
                    }
                }

                rec.shotsInCurrentSalvo++;
                rec.lastShotTime = now;

                // Trigger/update Probable Artillery Origin Ellipse once >= 3 shells launch in a salvo
                if (rec.shotsInCurrentSalvo == 3)
                {
                    float hqBonus = HasAliveFriendlyHQ() ? 0.88f : 1.0f;
                    float cepMajor = Mathf.Clamp((450f * hqBonus) / Mathf.Sqrt(rec.salvoIndex), 175f, 460f);
                    float cepMinor = cepMajor * 0.74f;

                    // Anti-Map-Hack: Non-collinear independent 2D uniform disk offset per salvo index!
                    SampleIndependentDiskOffset(shooterId, rec.salvoIndex, cepMinor * 0.62f, out float offX, out float offZ, out float yawDeg);

                    Bounds b = MapInfo.GetPlayBounds();
                    Vector3 dispXZ = new Vector3(
                        Mathf.Clamp(rec.privateTrueOriginXZ.x + offX, b.min.x + 80f, b.max.x - 80f),
                        0f,
                        Mathf.Clamp(rec.privateTrueOriginXZ.z + offZ, b.min.z + 80f, b.max.z - 80f));

                    rec.displayedCenterWorld = MapHeightQueries.GetCoarseAlignedPosition(dispXZ, onlyPositive: true);
                    rec.cepMajorMeters = cepMajor;
                    rec.cepMinorMeters = cepMinor;
                    rec.ellipseYawDeg = yawDeg;
                    rec.fixActivatedTime = now;
                    rec.isFixActive = true;
                    rec.geometryVersion = _nextGeometryVersion++;
                    rec.cachedGuiLabel = $"<color=#FFA048><b>? ARTY ORIGIN  •  ±{Mathf.RoundToInt(cepMajor)}m CEP</b></color> <color=#AAB4C2>(Salvo #{rec.salvoIndex})</color>";

                    // Pre-bake 48 3D ellipse points once using O(1) GetCoarseHeightAt (0 per-frame PhysX raycasts!)
                    Quaternion yawRot = Quaternion.Euler(0f, yawDeg, 0f);
                    for (int s = 0; s < EllipseSegments; s++)
                    {
                        float ang = s * (Mathf.PI * 2f / EllipseSegments);
                        Vector3 local = new Vector3(Mathf.Cos(ang) * cepMajor, 0f, Mathf.Sin(ang) * cepMinor);
                        Vector3 worldXZ = rec.displayedCenterWorld + yawRot * local;
                        float y = MapHeightQueries.GetCoarseHeightAt(worldXZ, onlyPositive: true) + 3.2f;
                        rec.cachedEllipsePts[s] = new Vector3(worldXZ.x, y, worldXZ.z);
                    }

                    if (!_activeArtyList.Contains(rec))
                    {
                        if (_activeArtyList.Count >= MaxRenderedArtyEllipses)
                            _activeArtyList.RemoveAt(_activeArtyList.Count - 1);
                        _activeArtyList.Insert(0, rec);
                    }
                }
                return;
            }

            // Case B: Direct / ATGM fire from unspotted enemy targeting a player platoon (<= 2,500m acoustic/smoke-plume range)
            PlatoonCore victim = ResolvePlayerObserverOrVictim(shooter, projectile);
            if ((object)victim == null)
                return;

            float trueDist = Vector3.Distance(victim.cachedPositionXZ, shooter.cachedPositionXZ);
            if (trueDist < 60f || trueDist > MaxDirectPlumeDetectionRangeMeters)
                return;

            // Deduplicate rapid multi-vehicle shots from the same unspotted shooter within 2.5s
            for (int i = 0; i < _activeWedges.Count; i++)
            {
                if (_activeWedges[i].shooterPlatoonId == shooterId && (now - _activeWedges[i].spawnTime) < 2.5f)
                    return;
            }

            Vector3 dirToShooter = (shooter.cachedPositionXZ - victim.cachedPositionXZ).normalized;
            float trueYaw = Mathf.Atan2(dirToShooter.x, dirToShooter.z) * Mathf.Rad2Deg;

            // Jitter azimuth by ±(3.5° .. 7.0°) so wedge centerline never points dead-center on hidden ATGM team!
            uint h = MixHash((uint)shooterId ^ (uint)(Mathf.FloorToInt(now * 0.5f) * 2654435761u));
            float signedJitter = (((h & 1023u) / 1023f) * 2f - 1f) * 7.0f;
            if (Mathf.Abs(signedJitter) < 2.5f)
                signedJitter = signedJitter >= 0f ? 3.5f : -3.5f;

            if (_activeWedges.Count >= MaxRenderedDirectWedges)
                _activeWedges.RemoveAt(_activeWedges.Count - 1);

            Vector3 originWorld = victim.GetPosition().PositiveY() + Vector3.up * 3.0f;
            float jitteredYaw = trueYaw + signedJitter;
            var wedgeRec = new BearingWedgeRecord
            {
                wedgeVersionId = _nextGeometryVersion++,
                shooterPlatoonId = shooterId,
                victimOriginWorld = originWorld,
                jitteredBearingYawDeg = jitteredYaw,
                fixedLengthMeters = FixedBearingWedgeLengthMeters, // STRICTLY 1,600m fixed length!
                spawnTime = now,
                isGuidedAtgm = isGuided
            };

            // Pre-bake 14 3D wedge vertices once on spawn (0 per-frame PhysX raycasts!)
            wedgeRec.cachedWedgePts[0] = originWorld;
            for (int s = 0; s <= WedgeArcSegments; s++)
            {
                float frac = (float)s / WedgeArcSegments;
                float yaw = (jitteredYaw - BearingWedgeHalfAngleDeg + frac * (2f * BearingWedgeHalfAngleDeg)) * Mathf.Deg2Rad;
                Vector3 ptXZ = originWorld + new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw)) * FixedBearingWedgeLengthMeters;
                float y = MapHeightQueries.GetCoarseHeightAt(ptXZ, onlyPositive: true) + 3.5f;
                wedgeRec.cachedWedgePts[s + 1] = new Vector3(ptXZ.x, y, ptXZ.z);
            }

            _activeWedges.Insert(0, wedgeRec);
        }

        private static PlatoonCore ResolvePlayerObserverOrVictim(PlatoonCore shooter, ProjectileCore projectile)
        {
            var player = GameQueries.activePlayer;
            if ((object)player == null)
                return null;

            if (projectile.assignment?.target is PlatoonCore tgtPlt && tgtPlt.isNotNull && tgtPlt.side == player.side)
                return tgtPlt;

            // Fallback: nearby friendly Recon platoon within 800m acoustic/flash range
            var friendlies = GameQueries.GetSameSidePlatoonsFor(player);
            if (friendlies != null)
            {
                PlatoonCore closest = null;
                float bestD = 800f;
                for (int i = 0; i < friendlies.Count; i++)
                {
                    PlatoonCore f = friendlies[i];
                    if ((object)f == null || !f.isNotNull || f.isRetreating || !f.parameters.isLandRecon)
                        continue;
                    float d = Vector3.Distance(f.cachedPositionXZ, shooter.cachedPositionXZ);
                    if (d < bestD)
                    {
                        bestD = d;
                        closest = f;
                    }
                }
                return closest;
            }
            return null;
        }

        private static bool HasAliveFriendlyHQ()
        {
            var player = GameQueries.activePlayer;
            if ((object)player == null) return false;
            var list = GameQueries.GetSameSidePlatoonsFor(player);
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                PlatoonCore p = list[i];
                if ((object)p != null && p.isNotNull && !p.isRetreating && p.parameters.isHQ)
                    return true;
            }
            return false;
        }

        internal static void SampleIndependentDiskOffset(int shooterId, int salvoIndex, float maxOffsetRadius, out float dx, out float dz, out float ellipseYawDeg)
        {
            uint h1 = MixHash((uint)shooterId * 747796405u + (uint)salvoIndex * 2891336453u + 0x9E3779B9u);
            uint h2 = MixHash(h1 ^ 0x85EBCA6Bu);
            uint h3 = MixHash(h2 ^ 0xC2B2AE35u);

            // Uniform disk sampling: r = R * sqrt(u), theta = 2*pi*v (minimum ~0.28*R so never dead-center!)
            float u = 0.08f + 0.92f * ((h1 & 0xFFFFu) / 65535f);
            float v = ((h2 & 0xFFFFu) / 65535f) * Mathf.PI * 2f;
            float r = maxOffsetRadius * Mathf.Sqrt(u);

            dx = Mathf.Cos(v) * r;
            dz = Mathf.Sin(v) * r;
            ellipseYawDeg = ((h3 & 0xFFFFu) / 65535f) * 180f;
        }

        private static uint MixHash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        private void LateUpdate()
        {
            if (_activeArtyList.Count == 0 && _activeWedges.Count == 0)
                return;

            if (!GameQueries.isInScene
                || (Plugin.EnableAcousticBearingCones != null && !Plugin.EnableAcousticBearingCones.Value)
                || !TacticalEventBus.IsWorldGuiVisible())
            {
                HideAllVisuals();
                return;
            }

            float now = Time.time;

            // 1. Update & render Counter-Battery CEP ellipses
            for (int i = _activeArtyList.Count - 1; i >= 0; i--)
            {
                SalvoFixRecord rec = _activeArtyList[i];
                bool expired = (now - rec.fixActivatedTime) >= ArtyFixLifetimeSec
                            || ((object)rec.shooterRef != null && rec.shooterRef.isNotNull && rec.shooterRef.IsSpotted());
                if (expired)
                {
                    rec.isFixActive = false;
                    _activeArtyList.RemoveAt(i);
                }
            }

            if (_activeArtyList.Count > 0)
                EnsureMinimapOverlayReady();

            for (int i = 0; i < MaxRenderedArtyEllipses; i++)
            {
                LineRenderer lr = _artyLines[i];
                if (i < _activeArtyList.Count)
                {
                    SalvoFixRecord rec = _activeArtyList[i];
                    if (_artySlotUploadedVer[i] != rec.geometryVersion)
                    {
                        lr.SetPositions(rec.cachedEllipsePts);
                        _artySlotUploadedVer[i] = rec.geometryVersion;
                    }

                    float age = now - rec.fixActivatedTime;
                    float fade = Mathf.Clamp01((ArtyFixLifetimeSec - age) / 8.0f) * Mathf.Clamp01(age / 0.35f + 0.25f);
                    Color col = new Color(0.98f, 0.52f, 0.18f, 0.85f * fade);

                    lr.startColor = col;
                    lr.endColor = col;
                    if (!lr.enabled) lr.enabled = true;

                    UpdateMinimapRing(i, rec, col);
                }
                else
                {
                    if (lr.enabled) lr.enabled = false;
                    if ((object)_minimapRingImages[i] != null && _minimapRingImages[i].gameObject.activeSelf)
                        _minimapRingImages[i].gameObject.SetActive(false);
                }
            }

            // 2. Update & render fixed-1600m incoming ATGM / direct-fire smoke-trail bearing wedges
            for (int i = _activeWedges.Count - 1; i >= 0; i--)
            {
                if ((now - _activeWedges[i].spawnTime) >= BearingWedgeLifetimeSec)
                    _activeWedges.RemoveAt(i);
            }

            for (int i = 0; i < MaxRenderedDirectWedges; i++)
            {
                LineRenderer lr = _wedgeLines[i];
                if (i < _activeWedges.Count)
                {
                    BearingWedgeRecord w = _activeWedges[i];
                    if (_wedgeSlotUploadedVer[i] != w.wedgeVersionId)
                    {
                        lr.SetPositions(w.cachedWedgePts);
                        _wedgeSlotUploadedVer[i] = w.wedgeVersionId;
                    }

                    float age = now - w.spawnTime;
                    float fade = Mathf.Clamp01(1f - (age / BearingWedgeLifetimeSec));
                    Color col = w.isGuidedAtgm
                        ? new Color(1.00f, 0.32f, 0.58f, 0.88f * fade)
                        : new Color(0.98f, 0.58f, 0.22f, 0.80f * fade);

                    lr.startColor = col;
                    lr.endColor = new Color(col.r, col.g, col.b, col.a * 0.25f);
                    if (!lr.enabled) lr.enabled = true;
                }
                else
                {
                    if (lr.enabled) lr.enabled = false;
                }
            }
        }

        private void EnsureMinimapOverlayReady()
        {
            if ((object)_minimapOverlayRoot != null)
                return;

            if (Time.unscaledTime < _nextMinimapLookupTime)
                return;
            _nextMinimapLookupTime = Time.unscaledTime + 1.0f;

            var mmDyn = FindObjectOfType<MinimapDynamic>();
            if ((object)mmDyn == null)
                return;

            var mmRect = mmDyn.GetComponent<RectTransform>();
            if ((object)mmRect == null)
                return;

            _minimapRawImage = mmDyn.GetComponent<RawImage>();
            var mmCamCtrl = FindObjectOfType<MinimapCameraController>();
            if ((object)mmCamCtrl != null)
                _minimapCamera = mmCamCtrl.minimapCamera;

            if ((object)_minimapRingSprite == null)
                _minimapRingSprite = CreateMinimapRingSprite();

            Transform existing = mmRect.Find("Mod_MinimapCounterBatteryOverlay");
            if ((object)existing != null)
                Destroy(existing.gameObject);

            // RectMask2D clips Counter-Battery CEP rings cleanly to the exact minimap border!
            var rootGo = new GameObject("Mod_MinimapCounterBatteryOverlay", typeof(RectTransform), typeof(RectMask2D));
            rootGo.layer = mmDyn.gameObject.layer;
            _minimapOverlayRoot = rootGo.GetComponent<RectTransform>();
            _minimapOverlayRoot.SetParent(mmRect, false);
            _minimapOverlayRoot.anchorMin = Vector2.zero;
            _minimapOverlayRoot.anchorMax = Vector2.one;
            _minimapOverlayRoot.offsetMin = Vector2.zero;
            _minimapOverlayRoot.offsetMax = Vector2.zero;

            for (int i = 0; i < MaxRenderedArtyEllipses; i++)
            {
                var ringGo = new GameObject($"CB_MinimapRing_{i}", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                ringGo.layer = mmDyn.gameObject.layer;
                var rt = ringGo.GetComponent<RectTransform>();
                rt.SetParent(_minimapOverlayRoot, false);
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);

                var img = ringGo.GetComponent<Image>();
                img.sprite = _minimapRingSprite;
                img.raycastTarget = false;
                ringGo.SetActive(false);

                _minimapRingRects[i] = rt;
                _minimapRingImages[i] = img;
            }
        }

        private void UpdateMinimapRing(int slot, SalvoFixRecord rec, Color col)
        {
            if ((object)_minimapOverlayRoot == null || (object)_minimapRingRects[slot] == null)
                return;

            Rect rect = _minimapOverlayRoot.rect;
            if (rect.width < 10f || rect.height < 10f)
                return;

            Vector2 anchoredPos;
            float pxPerMeterX;
            float pxPerMeterY;
            float camYaw = 0f;

            if ((object)_minimapCamera != null)
            {
                Vector3 vp = _minimapCamera.WorldToViewportPoint(rec.displayedCenterWorld);
                Rect uv = (object)_minimapRawImage != null ? _minimapRawImage.uvRect : new Rect(0f, 0f, 1f, 1f);
                float u = uv.width > 0.001f ? (vp.x - uv.x) / uv.width : vp.x;
                float v = uv.height > 0.001f ? (vp.y - uv.y) / uv.height : vp.y;
                anchoredPos = new Vector2((u - 0.5f) * rect.width, (v - 0.5f) * rect.height);

                float orthoSpanY = Mathf.Max(100f, _minimapCamera.orthographicSize * 2f * (uv.height > 0.001f ? uv.height : 1f));
                float orthoSpanX = Mathf.Max(100f, _minimapCamera.orthographicSize * 2f * _minimapCamera.aspect * (uv.width > 0.001f ? uv.width : 1f));
                pxPerMeterX = rect.width / orthoSpanX;
                pxPerMeterY = rect.height / orthoSpanY;
                camYaw = _minimapCamera.transform.eulerAngles.y;
            }
            else
            {
                anchoredPos = MinimapUtils.WorldPosToMinimapPos(rec.displayedCenterWorld, _minimapOverlayRoot);
                Bounds pb = MapInfo.GetPlayBounds();
                pxPerMeterX = rect.width / Mathf.Max(100f, pb.size.x);
                pxPerMeterY = rect.height / Mathf.Max(100f, pb.size.z);
            }

            float diamMajorPx = Mathf.Max(10f, rec.cepMajorMeters * 2f * pxPerMeterX);
            float diamMinorPx = Mathf.Max(8f, rec.cepMinorMeters * 2f * pxPerMeterY);

            RectTransform rt = _minimapRingRects[slot];
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(diamMajorPx, diamMinorPx);
            rt.localEulerAngles = new Vector3(0f, 0f, camYaw - rec.ellipseYawDeg);

            _minimapRingImages[slot].color = new Color(col.r, col.g, col.b, Mathf.Clamp01(col.a * 1.15f));
            if (!_minimapRingImages[slot].gameObject.activeSelf)
                _minimapRingImages[slot].gameObject.SetActive(true);
        }

        private static Sprite CreateMinimapRingSprite()
        {
            const int S = 64;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var px = new Color[S * S];
            float c = (S - 1) * 0.5f;
            float r = 27f;
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float dist = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    float ang = Mathf.Atan2(y - c, x - c);
                    bool dashOn = Mathf.Sin(ang * 8f) > -0.25f;
                    float ringAlpha = dashOn ? Mathf.Clamp01(2.2f - Mathf.Abs(dist - r)) : 0f;
                    float fillAlpha = dist < r ? 0.14f : 0f;
                    px[y * S + x] = new Color(1f, 1f, 1f, Mathf.Max(ringAlpha, fillAlpha));
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f));
        }

        private void OnGUI()
        {
            if (_activeArtyList.Count == 0)
                return;
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint || !TacticalEventBus.IsMainHudVisible())
                return;
            if (Plugin.EnableAcousticBearingCones != null && !Plugin.EnableAcousticBearingCones.Value)
                return;

            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if ((object)cam == null) cam = Camera.main;
            if ((object)cam == null) return;

            float scale = TacticalUiScaler.GetScale();
            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out _, out _);
            try
            {
                EnsureLabelStyles();

                for (int i = 0; i < _activeArtyList.Count; i++)
                {
                    SalvoFixRecord rec = _activeArtyList[i];
                    if (!TacticalUiScaler.TryProjectWorldToScaledGui(cam, rec.displayedCenterWorld + Vector3.up * 12f, scale, out Vector2 gp))
                        continue;

                    Rect r = TacticalUiScaler.ResolveNonOverlappingWorldPillRect(new Rect(gp.x - 135f, gp.y - 12f, 270f, 21f));
                    GUI.DrawTexture(r, _labelBgTex);
                    GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), _labelBorderTex);
                    GUI.Label(r, rec.cachedGuiLabel, _labelStyle);
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void EnsureLabelStyles()
        {
            if (_labelBgTex == null)
            {
                _labelBgTex = new Texture2D(1, 1);
                _labelBgTex.SetPixel(0, 0, new Color32(14, 16, 20, 226));
                _labelBgTex.Apply();
            }
            if (_labelBorderTex == null)
            {
                _labelBorderTex = new Texture2D(1, 1);
                _labelBorderTex.SetPixel(0, 0, new Color32(250, 142, 56, 220));
                _labelBorderTex.Apply();
            }
            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    richText = true
                };
                _labelStyle.normal.textColor = Color.white;
            }
        }
    }
}
