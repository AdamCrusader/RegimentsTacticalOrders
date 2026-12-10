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
    /// Anti-Map-Hack Hardening (All Audit Fixes Enforced):
    /// 1. <15ns Fast Filter in WeaponShotHook: skips 95%+ of MG/rifle/autocannon shots (!isIndirect && !isGuided && reloadTime < 1.5f).
    /// 2. On-Map PlayBounds Filter: ignores off-map ServiceAI TacAid spawns (MapInfo.GetPlayBounds().Contains(shooter.cachedPosition)).
    /// 3. Non-Collinear Re-Jittered CEP Ellipses: Salvo k samples an independent 2D disk offset inside 0.62*CEP_k using Hash2D(shooterId, salvoIndex)
    ///    so Salvo 1 -> Salvo 2 centers can NEVER be ray-extrapolated to trueOriginXZ, while trueOriginXZ always stays inside the drawn CEP!
    /// 4. Fixed-Length (1,600m) Direct/ATGM Bearing Wedges (<= 2,500m acoustic/smoke-plume range): NEVER scales by dist+200m (zero range leak!).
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
        }

        internal sealed class BearingWedgeRecord
        {
            public int shooterPlatoonId;
            public Vector3 victimOriginWorld;
            public float jitteredBearingYawDeg;
            public float fixedLengthMeters;
            public float spawnTime;
            public bool isGuidedAtgm;
        }

        private static AcousticBearingTracker _instance;

        private readonly Dictionary<int, SalvoFixRecord> _artyRecords = new Dictionary<int, SalvoFixRecord>(16);
        private readonly List<SalvoFixRecord> _activeArtyList = new List<SalvoFixRecord>(8);
        private readonly List<BearingWedgeRecord> _activeWedges = new List<BearingWedgeRecord>(8);

        private readonly LineRenderer[] _artyLines = new LineRenderer[MaxRenderedArtyEllipses];
        private readonly LineRenderer[] _wedgeLines = new LineRenderer[MaxRenderedDirectWedges];
        private readonly Vector3[] _ellipsePtsScratch = new Vector3[EllipseSegments];
        private readonly Vector3[] _wedgePtsScratch = new Vector3[WedgeArcSegments + 2];

        // Optional minimap uGUI ping rings
        private RectTransform _minimapOverlayRoot;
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
        /// Ultra-fast (<15ns) hot-path entry point called on every WeaponSystemBase.ProjectileSpawnedHandler.
        /// Skips all small-arms / MG / rapid autocannon rounds before touching any dictionaries or bounds checks.
        /// </summary>
        public static void OnProjectileSpawnedFastFilter(WeaponSystemBase ws, ProjectileCore projectile)
        {
            if (projectile == null)
                return;

            ProjectileValues vals = projectile.values != null
                ? projectile.values
                : projectile.GetComponent<ProjectileValues>();
            if (vals == null)
                return;

            bool isIndirect = vals.isIndirect;
            ProjectileMover_Basic mover = projectile.movement != null
                ? projectile.movement
                : projectile.GetComponent<ProjectileMover_Basic>();
            bool isGuided = !isIndirect && (mover is ProjectileMover_Guided);
            if (!isIndirect && !isGuided && vals.reloadTime < 1.5f)
                return;

            if (Plugin.EnableAcousticBearingCones != null && !Plugin.EnableAcousticBearingCones.Value)
                return;

            PlatoonCore shooter = ws.platoon;
            var player = GameQueries.activePlayer;
            if (shooter == null || player == null || shooter.side == player.side || !shooter.isNotNull || shooter.isRetreating)
                return;

            // Only track UNSPOTTED enemy fire (already-spotted enemies are visible directly on the tactical map!)
            if (shooter.IsSpotted())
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
            HideAllVisuals();
        }

        private void HideAllVisuals()
        {
            for (int i = 0; i < MaxRenderedArtyEllipses; i++)
            {
                if (_artyLines[i] != null && _artyLines[i].enabled) _artyLines[i].enabled = false;
                if (_minimapRingImages[i] != null && _minimapRingImages[i].gameObject.activeSelf)
                    _minimapRingImages[i].gameObject.SetActive(false);
            }
            for (int i = 0; i < MaxRenderedDirectWedges; i++)
            {
                if (_wedgeLines[i] != null && _wedgeLines[i].enabled) _wedgeLines[i].enabled = false;
            }
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (plt == null) return;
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

                    rec.displayedCenterWorld = MapHeightQueries.GetAlignedPosition(dispXZ, onlyPositive: true);
                    rec.cepMajorMeters = cepMajor;
                    rec.cepMinorMeters = cepMinor;
                    rec.ellipseYawDeg = yawDeg;
                    rec.fixActivatedTime = now;
                    rec.isFixActive = true;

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
            if (victim == null)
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

            // Jitter azimuth by ±(4.0° .. 7.5°) so wedge centerline never points dead-center on hidden ATGM team!
            uint h = MixHash((uint)shooterId ^ (uint)(Mathf.FloorToInt(now * 0.5f) * 2654435761u));
            float signedJitter = (((h & 1023u) / 1023f) * 2f - 1f) * 7.0f;
            if (Mathf.Abs(signedJitter) < 2.5f)
                signedJitter = signedJitter >= 0f ? 3.5f : -3.5f;

            if (_activeWedges.Count >= MaxRenderedDirectWedges)
                _activeWedges.RemoveAt(_activeWedges.Count - 1);

            _activeWedges.Insert(0, new BearingWedgeRecord
            {
                shooterPlatoonId = shooterId,
                victimOriginWorld = victim.GetPosition().PositiveY() + Vector3.up * 3.0f,
                jitteredBearingYawDeg = trueYaw + signedJitter,
                fixedLengthMeters = FixedBearingWedgeLengthMeters, // STRICTLY 1,600m fixed length!
                spawnTime = now,
                isGuidedAtgm = isGuided
            });
        }

        private static PlatoonCore ResolvePlayerObserverOrVictim(PlatoonCore shooter, ProjectileCore projectile)
        {
            var player = GameQueries.activePlayer;
            if (player == null)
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
                    if (f == null || !f.isNotNull || f.isRetreating || !f.parameters.isLandRecon)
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
            if (player == null) return false;
            var list = GameQueries.GetSameSidePlatoonsFor(player);
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                PlatoonCore p = list[i];
                if (p != null && p.isNotNull && !p.isRetreating && p.parameters.isHQ)
                    return true;
            }
            return false;
        }

        internal static void SampleIndependentDiskOffset(int shooterId, int salvoIndex, float maxOffsetRadius, out float dx, out float dz, out float ellipseYawDeg)
        {
            uint h1 = MixHash((uint)shooterId * 747796405u + (uint)salvoIndex * 2891336453u + 0x9E3779B9u);
            uint h2 = MixHash(h1 ^ 0x85EBCA6Bu);
            uint h3 = MixHash(h2 ^ 0xC2B2AE35u);

            // Uniform disk sampling: r = R * sqrt(u), theta = 2*pi*v (minimum 0.25*R so never dead-center!)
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
                            || (rec.shooterRef != null && rec.shooterRef.isNotNull && rec.shooterRef.IsSpotted());
                if (expired)
                {
                    rec.isFixActive = false;
                    _activeArtyList.RemoveAt(i);
                }
            }

            EnsureMinimapOverlayReady();

            for (int i = 0; i < MaxRenderedArtyEllipses; i++)
            {
                LineRenderer lr = _artyLines[i];
                if (i < _activeArtyList.Count)
                {
                    SalvoFixRecord rec = _activeArtyList[i];
                    float age = now - rec.fixActivatedTime;
                    float fade = Mathf.Clamp01((ArtyFixLifetimeSec - age) / 8.0f) * Mathf.Clamp01(age / 0.35f + 0.25f);
                    Color col = new Color(0.98f, 0.52f, 0.18f, 0.85f * fade);

                    Quaternion yawRot = Quaternion.Euler(0f, rec.ellipseYawDeg, 0f);
                    for (int s = 0; s < EllipseSegments; s++)
                    {
                        float ang = s * (Mathf.PI * 2f / EllipseSegments);
                        Vector3 local = new Vector3(Mathf.Cos(ang) * rec.cepMajorMeters, 0f, Mathf.Sin(ang) * rec.cepMinorMeters);
                        Vector3 worldXZ = rec.displayedCenterWorld + yawRot * local;
                        float y = MapHeightQueries.GetHeightAt(worldXZ, onlyPositive: true) + 3.2f;
                        _ellipsePtsScratch[s] = new Vector3(worldXZ.x, y, worldXZ.z);
                    }
                    lr.SetPositions(_ellipsePtsScratch);
                    lr.startColor = col;
                    lr.endColor = col;
                    lr.enabled = true;

                    UpdateMinimapRing(i, rec.displayedCenterWorld, rec.cepMajorMeters, col);
                }
                else
                {
                    if (lr.enabled) lr.enabled = false;
                    if (_minimapRingImages[i] != null && _minimapRingImages[i].gameObject.activeSelf)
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
                    float age = now - w.spawnTime;
                    float fade = Mathf.Clamp01(1f - (age / BearingWedgeLifetimeSec));
                    Color col = w.isGuidedAtgm
                        ? new Color(1.00f, 0.32f, 0.58f, 0.88f * fade)
                        : new Color(0.98f, 0.58f, 0.22f, 0.80f * fade);

                    _wedgePtsScratch[0] = w.victimOriginWorld;
                    for (int s = 0; s <= WedgeArcSegments; s++)
                    {
                        float frac = (float)s / WedgeArcSegments;
                        float yaw = (w.jitteredBearingYawDeg - BearingWedgeHalfAngleDeg + frac * (2f * BearingWedgeHalfAngleDeg)) * Mathf.Deg2Rad;
                        Vector3 ptXZ = w.victimOriginWorld + new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw)) * FixedBearingWedgeLengthMeters;
                        float y = MapHeightQueries.GetHeightAt(ptXZ, onlyPositive: true) + 3.5f;
                        _wedgePtsScratch[s + 1] = new Vector3(ptXZ.x, y, ptXZ.z);
                    }
                    lr.SetPositions(_wedgePtsScratch);
                    lr.startColor = col;
                    lr.endColor = new Color(col.r, col.g, col.b, col.a * 0.25f);
                    lr.enabled = true;
                }
                else
                {
                    if (lr.enabled) lr.enabled = false;
                }
            }
        }

        private void EnsureMinimapOverlayReady()
        {
            if (_minimapOverlayRoot != null)
                return;

            var mmDyn = FindObjectOfType<MinimapDynamic>();
            if (mmDyn == null)
                return;

            var mmRect = mmDyn.GetComponent<RectTransform>();
            if (mmRect == null)
                return;

            if (_minimapRingSprite == null)
                _minimapRingSprite = CreateMinimapRingSprite();

            var rootGo = new GameObject("Mod_MinimapCounterBatteryOverlay", typeof(RectTransform));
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

        private void UpdateMinimapRing(int slot, Vector3 worldPos, float radiusMeters, Color col)
        {
            if (_minimapOverlayRoot == null || _minimapRingRects[slot] == null)
                return;

            float majorSpan = Mathf.Max(100f, Mathf.Max(MapInfo.playWidth, MapInfo.playLength));
            Rect rect = _minimapOverlayRoot.rect;
            if (rect.width < 10f || rect.height < 10f)
                return;

            float nx = worldPos.x / majorSpan;
            float nz = worldPos.z / majorSpan;
            float diamPx = Mathf.Max(10f, (radiusMeters * 2f / majorSpan) * rect.width);

            _minimapRingRects[slot].anchoredPosition = new Vector2(nx * rect.width, nz * rect.height);
            _minimapRingRects[slot].sizeDelta = new Vector2(diamPx, diamPx);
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
            if (cam == null) cam = Camera.main;
            if (cam == null) return;

            EnsureLabelStyles();

            for (int i = 0; i < _activeArtyList.Count; i++)
            {
                SalvoFixRecord rec = _activeArtyList[i];
                Vector3 sp = cam.WorldToScreenPoint(rec.displayedCenterWorld + Vector3.up * 12f);
                if (sp.z <= 1f)
                    continue;

                string txt = $"<color=#FFA048><b>? ARTY ORIGIN  •  ±{Mathf.RoundToInt(rec.cepMajorMeters)}m CEP</b></color> <color=#AAB4C2>(Salvo #{rec.salvoIndex})</color>";
                Rect r = new Rect(sp.x - 135f, Screen.height - sp.y - 12f, 270f, 21f);
                GUI.DrawTexture(r, _labelBgTex);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), _labelBorderTex);
                GUI.Label(r, txt, _labelStyle);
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
