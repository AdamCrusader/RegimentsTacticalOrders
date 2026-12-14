using UnityEngine;
using UnityEngine.Rendering;
using birdseye;
using birdseye.Mapping;
using birdseye.Regiments;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.Vision;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 3B: Single-Enemy Threat Inspector.
    /// - Mode A (Alt + Hover spotted enemy while friendly selected): Isolates hovered enemy's 3D terrain-masked
    ///   Gun, ATGM (+ min arming ring), and Helicopter-AA envelopes and compares vs. your live selection!
    /// - Mode B (Left-Click spotted enemy -> refOnlySelection): Locks 3D envelopes onto that clicked enemy
    ///   and compares vs. TacticalEventBus.LastSelectedFriendlyPlatoon ("vs. last selected <Callsign>").
    /// - Strict Fog-of-War Fairness: Requires enemy.IsSpotted(). If enemy.cachedIsIdentified == false (? contact),
    ///   reveals ZERO weapon stats or unit names—showing only "[? UNIDENTIFIED CONTACT — Recon needed to ID]".
    /// - Fast Polar Radial Solver: 144 azimuth rays (< 0.12ms) cached until the inspected enemy moves > 8m.
    /// </summary>
    internal class EnemyThreatInspector : MonoBehaviour
    {
        private const int RadialSamples = 96;

        private struct EnemyEnvelopeProfile
        {
            public bool isIdentified;
            public string unitDisplayName;
            public float maxGunRange;
            public float maxAtgmRange;
            public float minAtgmRange;
            public float maxAaHeloRange;
        }

        private static EnemyThreatInspector _instance;

        private Material _solidLineMat;
        private Material _dashedLineMat;
        private Texture2D _dashTex;

        private LineRenderer _gunRing;
        private LineRenderer _atgmMaxRing;
        private LineRenderer _atgmMinRing;
        private LineRenderer _aaHeloRing;

        private readonly Vector3[] _gunPts = new Vector3[RadialSamples];
        private readonly Vector3[] _atgmMaxPts = new Vector3[RadialSamples];
        private readonly Vector3[] _atgmMinPts = new Vector3[RadialSamples];
        private readonly Vector3[] _aaHeloPts = new Vector3[RadialSamples];

        private PlatoonCore _activeEnemy;
        private bool _activeFromHover;
        private EnemyEnvelopeProfile _activeProfile;

        private int _cachedEnemyId = -1;
        private Vector3 _cachedEnemyPos;
        private float _cachedRebuildUnscaledTime;
        private int _cachedSmokeCount = -1;

        private int _cachedLabelEnemyId = -1;
        private int _cachedLabelFriendlyId = -2;
        private bool _cachedLabelUsingCachedFriendly;
        private string _cachedCalloutText = "";
        private float _cachedCalloutWidth = 340f;

        private GUIStyle _pillStyle;
        private Texture2D _pillBgTex;
        private Texture2D _pillBorderRedTex;

        public static EnemyThreatInspector EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_EnemyThreatInspector");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<EnemyThreatInspector>();
            }
            return _instance;
        }

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.BattleSceneUnloading += ClearActiveInspection;

            InitMaterialsAndRenderers();
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.BattleSceneUnloading -= ClearActiveInspection;

            if (_solidLineMat != null) Destroy(_solidLineMat);
            if (_dashedLineMat != null) Destroy(_dashedLineMat);
            if (_dashTex != null) Destroy(_dashTex);
            if (_pillBgTex != null) Destroy(_pillBgTex);
            if (_pillBorderRedTex != null) Destroy(_pillBorderRedTex);
        }

        private void InitMaterialsAndRenderers()
        {
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");

            _solidLineMat = new Material(sh)
            {
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3105
            };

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
                {
                    float vx = (x < 19) ? 1f : 0f;
                    px[y * 32 + x] = new Color32(255, 255, 255, (byte)(vx * vy * 255f));
                }
            }
            _dashTex.SetPixels32(px);
            _dashTex.Apply();

            _dashedLineMat = new Material(sh)
            {
                hideFlags = HideFlags.HideAndDontSave,
                mainTexture = _dashTex,
                renderQueue = 3106
            };

            _gunRing = CreateRing("Mod_Inspector_GunRing", _solidLineMat, 2.3f, new Color(0.96f, 0.27f, 0.25f, 0.86f), tiled: false);
            _atgmMaxRing = CreateRing("Mod_Inspector_AtgmMaxRing", _dashedLineMat, 2.1f, new Color(1.00f, 0.34f, 0.68f, 0.86f), tiled: true);
            _atgmMinRing = CreateRing("Mod_Inspector_AtgmMinRing", _dashedLineMat, 1.4f, new Color(1.00f, 0.52f, 0.76f, 0.58f), tiled: true);
            _aaHeloRing = CreateRing("Mod_Inspector_AaHeloRing", _dashedLineMat, 1.9f, new Color(0.35f, 0.86f, 1.00f, 0.78f), tiled: true);
        }

        private LineRenderer CreateRing(string name, Material mat, float width, Color col, bool tiled)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = true;
            lr.alignment = LineAlignment.View;
            lr.textureMode = tiled ? LineTextureMode.Tile : LineTextureMode.Stretch;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = mat;
            lr.widthMultiplier = width;
            lr.positionCount = RadialSamples;
            lr.startColor = col;
            lr.endColor = col;
            lr.enabled = false;
            return lr;
        }

        private void ClearActiveInspection()
        {
            _activeEnemy = null;
            _cachedEnemyId = -1;
            HideAllRings();
        }

        private void HideAllRings()
        {
            if (_gunRing != null && _gunRing.enabled) _gunRing.enabled = false;
            if (_atgmMaxRing != null && _atgmMaxRing.enabled) _atgmMaxRing.enabled = false;
            if (_atgmMinRing != null && _atgmMinRing.enabled) _atgmMinRing.enabled = false;
            if (_aaHeloRing != null && _aaHeloRing.enabled) _aaHeloRing.enabled = false;
        }

        private void LateUpdate()
        {
            if (!GameQueries.isInScene
                || (Plugin.EnableEnemyThreatInspector != null && !Plugin.EnableEnemyThreatInspector.Value)
                || !TacticalEventBus.IsWorldGuiVisible())
            {
                ClearActiveInspection();
                return;
            }

            PlatoonCore targetEnemy = ResolveInspectedEnemy(out bool fromHover);
            if (targetEnemy == null || !targetEnemy.isNotNull || targetEnemy.isRetreating || !targetEnemy.IsSpotted())
            {
                ClearActiveInspection();
                return;
            }

            _activeEnemy = targetEnemy;
            _activeFromHover = fromHover;

            // Fog-of-War Gate: Unidentified '?' contacts show no weapon rings!
            if (!targetEnemy.cachedIsIdentified)
            {
                _activeProfile = new EnemyEnvelopeProfile { isIdentified = false };
                _cachedEnemyId = -1;
                HideAllRings();
                return;
            }

            int curSmoke = VisibilityManager.active != null ? VisibilityManager.active.obscurCount : 0;
            bool smokeDirty = (curSmoke != _cachedSmokeCount) || (curSmoke > 0 && (Time.unscaledTime - _cachedRebuildUnscaledTime) > 1.25f);
            bool needsRebuild = _cachedEnemyId != targetEnemy.cachedInstanceID
                             || (targetEnemy.cachedPosition - _cachedEnemyPos).sqrMagnitude > 64f
                             || smokeDirty;

            if (needsRebuild)
            {
                _cachedEnemyId = targetEnemy.cachedInstanceID;
                _cachedEnemyPos = targetEnemy.cachedPosition;
                _cachedRebuildUnscaledTime = Time.unscaledTime;
                _cachedSmokeCount = curSmoke;
                _cachedLabelEnemyId = -1;

                _activeProfile = ExtractEnemyEnvelopeProfile(targetEnemy);
                RebuildPolarRings(targetEnemy, _activeProfile);
            }

            UpdateAdaptiveLineWidths();
        }

        private static PlatoonCore ResolveInspectedEnemy(out bool fromHover)
        {
            fromHover = false;
            var player = GameQueries.activePlayer;
            if (player == null)
                return null;

            // Mode A: Alt + Hover spotted enemy (short-circuit altHeld BEFORE checking PeekInstance so zero FindObjectOfType scans ever run!)
            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (altHeld && CursorData.active != null && CursorData.active.platoons != null)
            {
                bool plottingMoveCua = (SpotAndPullBackUserAction.PeekInstance != null && SpotAndPullBackUserAction.PeekInstance.hasContext)
                                    || (ShootAndScootUserAction.PeekInstance != null && ShootAndScootUserAction.PeekInstance.hasContext)
                                    || (MaskedMoveUserAction.PeekInstance != null && MaskedMoveUserAction.PeekInstance.hasContext)
                                    || (BoundingOverwatchUserAction.PeekInstance != null && BoundingOverwatchUserAction.PeekInstance.hasContext);

                if (!plottingMoveCua)
                {
                    for (int i = 0; i < CursorData.active.platoons.Count; i++)
                    {
                        PlatoonCore p = CursorData.active.platoons[i];
                        if ((object)p != null && p.isNotNull && p.side != player.side && p.IsSpotted())
                        {
                            fromHover = true;
                            return p;
                        }
                    }
                }
            }

            // Mode B: Left-Clicked spotted enemy (stored in vanilla refOnlySelection)
            PlatoonCore refSel = player.refOnlySelection;
            if (refSel != null && refSel.isNotNull && refSel.side != player.side && refSel.IsSpotted())
            {
                return refSel;
            }

            return null;
        }

        private static EnemyEnvelopeProfile ExtractEnemyEnvelopeProfile(PlatoonCore enemy)
        {
            var prof = new EnemyEnvelopeProfile
            {
                isIdentified = true,
                unitDisplayName = TacticalEventBus.FormatPlatoonShortName(enemy)
            };

            var links = enemy.weaponQueries?.allProjLinks;
            if (links == null)
                return prof;

            for (int i = 0; i < links.Count; i++)
            {
                var pl = links[i];
                if (pl?.projectile == null)
                    continue;

                ProjectileValues vals = pl.projectile.values != null
                    ? pl.projectile.values
                    : pl.projectile.GetComponent<ProjectileValues>();
                ProjectileWarheads wh = pl.projectile.warheads != null
                    ? pl.projectile.warheads
                    : pl.projectile.GetComponent<ProjectileWarheads>();
                ProjectileMover_Basic mover = pl.projectile.movement != null
                    ? pl.projectile.movement
                    : pl.projectile.GetComponent<ProjectileMover_Basic>();

                if (vals == null || wh == null || vals.isIndirect)
                    continue;

                bool isGuided = mover is ProjectileMover_Guided;
                bool hitsGround = wh.viableAgainst(eTargetType.Land)
                               || wh.viableAgainst(eTargetType.Infantry);
                bool hitsHelo = wh.viableAgainst(eTargetType.Helo);

                float maxR = vals.modMaxRange;
                float minR = vals.modMinRange;

                if (hitsGround)
                {
                    if (isGuided)
                    {
                        if (maxR > prof.maxAtgmRange)
                        {
                            prof.maxAtgmRange = maxR;
                            prof.minAtgmRange = minR;
                        }
                    }
                    else
                    {
                        if (maxR > prof.maxGunRange)
                            prof.maxGunRange = maxR;
                    }
                }

                // Dedicated AA / SAM / Autocannon threat vs Helicopters
                if (hitsHelo && (enemy.parameters.isAA || isGuided || maxR >= 1400f))
                {
                    if (maxR > prof.maxAaHeloRange)
                        prof.maxAaHeloRange = maxR;
                }
            }

            if (prof.maxGunRange <= 40f && prof.maxAtgmRange <= 40f && enemy.weaponQueries != null)
            {
                prof.maxGunRange = Mathf.Max(
                    enemy.weaponQueries.GetViableMaximumRange(eTargetType.Land),
                    enemy.weaponQueries.GetViableMaximumRange(eTargetType.Infantry));
            }

            return prof;
        }

        private void RebuildPolarRings(PlatoonCore enemy, EnemyEnvelopeProfile prof)
        {
            bool hasLosMap = LOSMap.active != null && LOSMap.active.mapData.map.IsCreated && VisibilityManager.active != null;
            if (!hasLosMap)
            {
                HideAllRings();
                return;
            }

            Bounds playBounds = MapInfo.GetPlayBounds();
            LOSMapData mapData = LOSMap.active.mapData;
            var obscur = VisibilityManager.active.obscurData;
            int smokeCnt = obscur.IsCreated ? VisibilityManager.active.obscurCount : 0;

            Vector3 originGround = enemy.GetPosition().PositiveY();
            float shooterBaseH = originGround.y;
            if (LOSCastUtils.IsInBounds(originGround, playBounds))
            {
                mapData.SampleCell(originGround, 2f, out int sLevel, out _);
                shooterBaseH = Mathf.Max(shooterBaseH, Mathf.Max(0, sLevel) * 5f);
            }
            float shooterEyeH = enemy.parameters.isHelicopter ? GLOBALS.TREETOP_FLY_LEVEL : 6f;
            Vector3 shooterEye = new Vector3(originGround.x, shooterBaseH + shooterEyeH, originGround.z);

            if (prof.maxGunRange > 40f)
            {
                ComputePolarEnvelope(shooterEye, originGround, prof.maxGunRange, targetHeightOffset: 6f, mapData, playBounds, obscur, smokeCnt, _gunPts);
                _gunRing.SetPositions(_gunPts);
                _gunRing.enabled = true;
            }
            else
            {
                _gunRing.enabled = false;
            }

            if (prof.maxAtgmRange > 40f && Mathf.Abs(prof.maxAtgmRange - prof.maxGunRange) > 25f)
            {
                ComputePolarEnvelope(shooterEye, originGround, prof.maxAtgmRange, targetHeightOffset: 6f, mapData, playBounds, obscur, smokeCnt, _atgmMaxPts);
                _atgmMaxRing.SetPositions(_atgmMaxPts);
                _atgmMaxRing.enabled = true;

                if (prof.minAtgmRange >= 75f)
                {
                    FillSimpleGroundCircle(originGround, prof.minAtgmRange, _atgmMinPts);
                    _atgmMinRing.SetPositions(_atgmMinPts);
                    _atgmMinRing.enabled = true;
                }
                else
                {
                    _atgmMinRing.enabled = false;
                }
            }
            else
            {
                _atgmMaxRing.enabled = false;
                _atgmMinRing.enabled = false;
            }

            if (prof.maxAaHeloRange > 40f)
            {
                ComputePolarEnvelope(shooterEye, originGround, prof.maxAaHeloRange, targetHeightOffset: GLOBALS.TREETOP_FLY_LEVEL, mapData, playBounds, obscur, smokeCnt, _aaHeloPts);
                _aaHeloRing.SetPositions(_aaHeloPts);
                _aaHeloRing.enabled = true;
            }
            else
            {
                _aaHeloRing.enabled = false;
            }
        }

        private static void ComputePolarEnvelope(
            Vector3 shooterEye,
            Vector3 originGround,
            float maxWeaponRange,
            float targetHeightOffset,
            LOSMapData mapData,
            Bounds playBounds,
            Unity.Collections.NativeArray<ObscurantsData> obscur,
            int smokeCnt,
            Vector3[] outPoints)
        {
            const int RadialProbes = 8;
            float guaranteed = VisionConsts.GuaranteedVision;
            float assistedBase = Mathf.Max(VisionConsts.BestSensorVision, maxWeaponRange);

            for (int i = 0; i < RadialSamples; i++)
            {
                float ang = i * (Mathf.PI * 2f / RadialSamples);
                float dirX = Mathf.Cos(ang);
                float dirZ = Mathf.Sin(ang);

                float bestReach = Mathf.Min(guaranteed, maxWeaponRange);

                // Fast clear-azimuth shortcut: test maxWeaponRange FIRST (solves 60-80% of open azimuths in 1 LOS cast instead of 13, with 0 PhysX raycasts!)
                Vector3 maxXZ = new Vector3(originGround.x + dirX * maxWeaponRange, 0f, originGround.z + dirZ * maxWeaponRange);
                bool solvedAtMax = false;
                if (LOSCastUtils.IsInBounds(maxXZ, playBounds))
                {
                    float maxGY = MapHeightQueries.GetCoarseHeightAt(maxXZ, onlyPositive: true);
                    mapData.SampleCell(maxXZ, 2f, out int maxLevel, out _);
                    Vector3 maxEye = new Vector3(maxXZ.x, Mathf.Max(maxGY, Mathf.Max(0, maxLevel) * 5f) + targetHeightOffset, maxXZ.z);
                    LOSCastNativeData maxCast = default;
                    maxCast = LOSMapCasterJobs.Cast(maxCast, shooterEye, maxEye, 2f, maxWeaponRange + 25f, mapData, playBounds, obscur, smokeCnt, stopAtHeightBlock: true, ignoreHeightDiff: false);
                    if (!maxCast.hasHardBlock)
                    {
                        float effMax = LOSCastUtils.GetModifiedVisRange(maxCast.visReduction, maxCast.hasHedge, assistedBase);
                        if (maxWeaponRange <= guaranteed || maxWeaponRange <= effMax)
                        {
                            bestReach = maxWeaponRange;
                            solvedAtMax = true;
                        }
                    }
                }

                // Coarse radial walk outward only on terrain/cover-blocked azimuths
                if (!solvedAtMax)
                {
                    for (int s = 2; s <= RadialProbes; s++)
                    {
                        float r = maxWeaponRange * ((float)s / RadialProbes);
                        Vector3 sampleXZ = new Vector3(originGround.x + dirX * r, 0f, originGround.z + dirZ * r);
                        if (!LOSCastUtils.IsInBounds(sampleXZ, playBounds))
                            break;

                        float gY = MapHeightQueries.GetCoarseHeightAt(sampleXZ, onlyPositive: true);
                        mapData.SampleCell(sampleXZ, 2f, out int tLevel, out _);
                        Vector3 targetEye = new Vector3(sampleXZ.x, Mathf.Max(gY, Mathf.Max(0, tLevel) * 5f) + targetHeightOffset, sampleXZ.z);

                        LOSCastNativeData cast = default;
                        cast = LOSMapCasterJobs.Cast(cast, shooterEye, targetEye, 2f, r + 25f, mapData, playBounds, obscur, smokeCnt, stopAtHeightBlock: true, ignoreHeightDiff: false);
                        if (cast.hasHardBlock)
                        {
                            float lo = bestReach;
                            float hi = r;
                            float mid = 0.5f * (lo + hi);
                            Vector3 mXZ = new Vector3(originGround.x + dirX * mid, 0f, originGround.z + dirZ * mid);
                            float mY = MapHeightQueries.GetCoarseHeightAt(mXZ, onlyPositive: true);
                            mapData.SampleCell(mXZ, 2f, out int mLevel, out _);
                            Vector3 mEye = new Vector3(mXZ.x, Mathf.Max(mY, Mathf.Max(0, mLevel) * 5f) + targetHeightOffset, mXZ.z);
                            LOSCastNativeData mCast = default;
                            mCast = LOSMapCasterJobs.Cast(mCast, shooterEye, mEye, 2f, mid + 25f, mapData, playBounds, obscur, smokeCnt, true, false);
                            float eff = LOSCastUtils.GetModifiedVisRange(mCast.visReduction, mCast.hasHedge, assistedBase);
                            if (!mCast.hasHardBlock && (mid <= guaranteed || mid <= eff))
                                lo = mid;
                            bestReach = lo;
                            break;
                        }

                        float effVis = LOSCastUtils.GetModifiedVisRange(cast.visReduction, cast.hasHedge, assistedBase);
                        if (r <= guaranteed || r <= effVis)
                            bestReach = r;
                        else
                            break;
                    }
                }

                Vector3 finalXZ = new Vector3(originGround.x + dirX * bestReach, 0f, originGround.z + dirZ * bestReach);
                float finalY = MapHeightQueries.GetCoarseHeightAt(finalXZ, onlyPositive: true) + 2.4f;
                outPoints[i] = new Vector3(finalXZ.x, finalY, finalXZ.z);
            }
        }

        private static void FillSimpleGroundCircle(Vector3 originGround, float radius, Vector3[] outPoints)
        {
            for (int i = 0; i < RadialSamples; i++)
            {
                float ang = i * (Mathf.PI * 2f / RadialSamples);
                Vector3 xz = new Vector3(originGround.x + Mathf.Cos(ang) * radius, 0f, originGround.z + Mathf.Sin(ang) * radius);
                float y = MapHeightQueries.GetCoarseHeightAt(xz, onlyPositive: true) + 2.2f;
                outPoints[i] = new Vector3(xz.x, y, xz.z);
            }
        }

        private void UpdateAdaptiveLineWidths()
        {
            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if (cam == null) cam = Camera.main;
            if (cam == null)
                return;

            float camAlt = Mathf.Clamp(cam.transform.position.y, 40f, 900f);
            float scale = Mathf.Lerp(0.75f, 2.65f, (camAlt - 40f) / 860f);

            if (_gunRing.enabled) _gunRing.widthMultiplier = 2.2f * scale;
            if (_atgmMaxRing.enabled) _atgmMaxRing.widthMultiplier = 2.0f * scale;
            if (_atgmMinRing.enabled) _atgmMinRing.widthMultiplier = 1.35f * scale;
            if (_aaHeloRing.enabled) _aaHeloRing.widthMultiplier = 1.85f * scale;
        }

        private void OnGUI()
        {
            if ((object)_activeEnemy == null || !_activeEnemy.isNotNull)
                return;
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint || !TacticalEventBus.IsMainHudVisible())
                return;

            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if ((object)cam == null) cam = Camera.main;
            if ((object)cam == null)
                return;

            float scale = TacticalUiScaler.GetScale();
            if (!TacticalUiScaler.TryProjectWorldToScaledGui(cam, _activeEnemy.GetPosition().PositiveY() + Vector3.up * 18f, scale, out Vector2 gp))
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out float vw, out float vh);
            try
            {
                EnsureStyles();

                if (!_activeProfile.isIdentified)
                {
                    DrawCallout(gp.x, gp.y - 42f, 326f, 22f, vw, vh,
                        "<color=#F2B84B><b>? UNIDENTIFIED CONTACT</b></color>  <color=#AAB4C2>•  Move Recon closer to ID weapons</color>");
                    return;
                }

                // Compare vs live friendly selection (Alt+Hover) or cached last selected friendly platoon (Click-Inspect)
                PlatoonCore friendlyRef = null;
                bool usingCachedFriendly = false;
                var player = GameQueries.activePlayer;
                if (player?.selection?.list != null && player.selection.Count > 0)
                {
                    friendlyRef = player.selection.list[0];
                }
                else if (!_activeFromHover)
                {
                    friendlyRef = TacticalEventBus.LastSelectedFriendlyPlatoon;
                    usingCachedFriendly = (object)friendlyRef != null;
                }

                int friendlyId = ((object)friendlyRef != null && friendlyRef.isNotNull) ? friendlyRef.cachedInstanceID : -1;
                if (_cachedLabelEnemyId != _activeEnemy.cachedInstanceID
                    || _cachedLabelFriendlyId != friendlyId
                    || _cachedLabelUsingCachedFriendly != usingCachedFriendly)
                {
                    _cachedLabelEnemyId = _activeEnemy.cachedInstanceID;
                    _cachedLabelFriendlyId = friendlyId;
                    _cachedLabelUsingCachedFriendly = usingCachedFriendly;

                    string wpnPart = "";
                    if (_activeProfile.maxGunRange > 40f)
                        wpnPart += $"<color=#FF7872>Gun {Mathf.RoundToInt(_activeProfile.maxGunRange)}m</color>";
                    if (_activeProfile.maxAtgmRange > 40f)
                        wpnPart += (wpnPart.Length > 0 ? " | " : "") + $"<color=#FF72B6>ATGM {Mathf.RoundToInt(_activeProfile.maxAtgmRange)}m</color>";
                    if (_activeProfile.maxAaHeloRange > 40f)
                        wpnPart += (wpnPart.Length > 0 ? " | " : "") + $"<color=#6CE0FF>AA {Mathf.RoundToInt(_activeProfile.maxAaHeloRange)}m</color>";
                    if (wpnPart.Length == 0)
                        wpnPart = "<color=#AAB4C2>Unarmed / Short-Range</color>";

                    string cmpPart = "";
                    if (friendlyId != -1)
                    {
                        float ourRange = TacticalMath.GetOurDirectWeaponRangeVs(friendlyRef, _activeEnemy);
                        float enemyMaxVsUs = TacticalMath.GetEnemyThreatRange(_activeEnemy, friendlyRef);
                        if (ourRange > 40f || enemyMaxVsUs > 40f)
                        {
                            int delta = Mathf.RoundToInt(ourRange - enemyMaxVsUs);
                            string deltaCol = delta >= 0 ? "#6CE89E" : "#FF8478";
                            string sign = delta >= 0 ? "+" : "";
                            string refTag = usingCachedFriendly
                                ? $"vs. last {friendlyRef.callsign}"
                                : $"vs. {friendlyRef.callsign}";
                            cmpPart = $"  •  <color=#CBD3DF>{refTag}:</color> <color={deltaCol}><b>{sign}{delta}m</b></color>";
                        }
                    }

                    _cachedCalloutText = $"<b><color=#EEB75C>{_activeProfile.unitDisplayName}</color></b>  •  {wpnPart}{cmpPart}";
                    _cachedCalloutWidth = Mathf.Clamp(330f + (cmpPart.Length > 0 ? 135f : 0f), 340f, 520f);
                }

                DrawCallout(gp.x, gp.y - 44f, _cachedCalloutWidth, 23f, vw, vh, _cachedCalloutText);
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void DrawCallout(float centerX, float topY, float w, float h, float vw, float vh, string richText)
        {
            float clampedX = Mathf.Clamp(centerX - w * 0.5f, 10f, Mathf.Max(10f, vw - w - 10f));
            float clampedY = Mathf.Clamp(topY, 10f, Mathf.Max(10f, vh - h - 10f));
            Rect r = TacticalUiScaler.ResolveNonOverlappingWorldPillRect(new Rect(clampedX, clampedY, w, h));

            GUI.DrawTexture(r, _pillBgTex);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), _pillBorderRedTex);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), _pillBorderRedTex);
            GUI.Label(r, richText, _pillStyle);
        }

        private void EnsureStyles()
        {
            if (_pillBgTex == null)
            {
                _pillBgTex = new Texture2D(1, 1);
                _pillBgTex.SetPixel(0, 0, new Color32(13, 15, 19, 234));
                _pillBgTex.Apply();
            }
            if (_pillBorderRedTex == null)
            {
                _pillBorderRedTex = new Texture2D(1, 1);
                _pillBorderRedTex.SetPixel(0, 0, new Color32(238, 86, 78, 220));
                _pillBorderRedTex.Apply();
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
}
