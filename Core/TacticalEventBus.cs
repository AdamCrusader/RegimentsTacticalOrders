using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using birdseye;
using birdseye.Fadeables;
using birdseye.Regiments;
using birdseye.Regiments.Cameras;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.Platoons.Damage;
using birdseye.Regiments.Projectiles;
using birdseye.Regiments.SceneManagement;
using birdseye.Regiments.Units;
using birdseye.Regiments.UserActions;

namespace RegimentsTacticalOrders
{
    public enum eTacticalCrisisKind
    {
        FlankOrRearPenetration,
        GuidedAtgmHit,
        UnitLost,
        Panic,
        CriticalAmmo,
        RefitComplete,
        FireDisplaceSalvoDone
    }

    /// <summary>
    /// Shared Virtual-1080p DPI Scaler, HUD-Panel Occlusion Mask, Top-Center Banner Stacker,
    /// and Per-Frame World-Pill Anti-Overlap Solver for all mod OnGUI overlays.
    /// Matches vanilla Regiments' AspectCanvasScaler (Screen.height / 1080f) so 1440p (1.333x) and 4K (2.0x)
    /// render crisp, proportional fonts and never collide with vanilla HUD chrome or each other.
    /// </summary>
    internal static class TacticalUiScaler
    {
        private static int _lastPillFrame = -1;
        private static readonly List<Rect> FrameWorldPillRects = new List<Rect>(24);

        public static float GetScale()
        {
            int h = Screen.height;
            if (h <= 0) return 1f;
            // Floor must match vanilla AspectCanvasScaler at small heights (768p = 0.711x); a higher floor
            // made mod panels ~20% oversized vs vanilla HUD and the Settings panel covered SPEED/minimap.
            return Mathf.Clamp(h / 1080f, 0.5f, 2.5f);
        }

        public static void BeginScaledGui(out Matrix4x4 prevMatrix, out float scale, out float virtualW, out float virtualH)
        {
            prevMatrix = GUI.matrix;
            scale = GetScale();
            virtualW = Screen.width / scale;
            virtualH = Screen.height / scale;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        }

        /// <summary>
        /// Projects a 3D world point to Virtual-1080p GUI coordinates (origin top-left) and culls points
        /// sitting behind vanilla uGUI HUD panels (Minimap + TimeScale top-right, CommandPanel bottom-right,
        /// Regiments/Unit card bottom-center, MissionTasks top-left, TacAids bottom-left).
        /// </summary>
        public static bool TryProjectWorldToScaledGui(
            Camera cam,
            Vector3 worldPos,
            float scale,
            out Vector2 guiPt,
            bool cullBehindHudPanels = true)
        {
            guiPt = Vector2.zero;
            if (cam == null)
                return false;

            Vector3 sp = cam.WorldToScreenPoint(worldPos);
            if (sp.z <= 1f)
                return false;

            float vw = Screen.width / scale;
            float vh = Screen.height / scale;
            float gx = sp.x / scale;
            float gy = (Screen.height - sp.y) / scale;

            if (gx < -60f || gx > vw + 60f || gy < -40f || gy > vh + 40f)
                return false;

            if (cullBehindHudPanels && IsVirtualPointBehindVanillaHud(gx, gy, vw, vh))
                return false;

            guiPt = new Vector2(gx, gy);
            return true;
        }

        public static bool IsVirtualPointBehindVanillaHud(float gx, float gy, float vw, float vh)
        {
            // 1. Top-right Minimap + TimeScalePanel (365x410 in 1080p virtual space)
            if (gx >= (vw - 375f) && gy <= 415f)
                return true;

            // 2. Bottom-right CommandPanel + Mod 1x3 Column (395x245 in 1080p virtual space)
            if (gx >= (vw - 405f) && gy >= (vh - 250f))
                return true;

            // 3. Bottom-center Regiments Roster / Selected Unit Card (centered ~1060x225 in 1080p virtual space)
            float halfCenter = 540f;
            if (Mathf.Abs(gx - vw * 0.5f) <= halfCenter && gy >= (vh - 225f))
                return true;

            // 4. Top-left Menu + MissionTasksPanel (295x260 in 1080p virtual space)
            if (gx <= 295f && gy <= 260f)
                return true;

            // 5. Bottom-left Tactical Aids strip (115x565 in 1080p virtual space)
            if (gx <= 118f && gy >= (vh - 570f))
                return true;

            return false;
        }

        /// <summary>
        /// Nudges candidate world-pill rect vertically during Repaint so multi-platoon or cursor-adjacent pills never smear over one another.
        /// </summary>
        public static Rect ResolveNonOverlappingWorldPillRect(Rect desired, bool nudgeDownward = false)
        {
            int frame = Time.frameCount;
            if (frame != _lastPillFrame)
            {
                _lastPillFrame = frame;
                FrameWorldPillRects.Clear();
            }

            Rect r = desired;
            float scale = GetScale();
            float vw = Screen.width / scale;
            float vh = Screen.height / scale;
            r.x = Mathf.Clamp(r.x, 8f, Mathf.Max(8f, vw - r.width - 8f));
            r.y = Mathf.Clamp(r.y, 44f, Mathf.Max(44f, vh - r.height - 8f));

            float step = (r.height + 3f) * (nudgeDownward ? 1f : -1f);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                bool hit = false;
                for (int i = 0; i < FrameWorldPillRects.Count; i++)
                {
                    if (r.Overlaps(FrameWorldPillRects[i]))
                    {
                        hit = true;
                        r.y += step;
                        break;
                    }
                }
                if (!hit)
                    break;
            }

            FrameWorldPillRects.Add(r);
            return r;
        }

        /// <summary>
        /// Computes non-overlapping Virtual-1080p Y position for transient top-center toasts below vanilla Timer/Phase/VictoryBar:
        /// Slot 0: TacticalTimeController Ambush Auto-Slow banner
        /// Slot 1: RefitRotationManager toast banner
        /// (TacticalVisionOverlay banner & Options panel now dock cleanly above the bottom-right Command Panel.)
        /// </summary>
        public static float GetTopCenterToastY(bool isRefitToast)
        {
            float y = 70f;

            if (isRefitToast && TacticalTimeController.IsAmbushAutoSlowBannerVisible)
            {
                y += 28f;
            }
            return y;
        }
    }

    /// <summary>
    /// Scene-lifecycle-safe event hub for v2.3-v2.5 tactical features.
    /// Re-subscribes automatically on PlatoonEvents.Awake (which reallocates static EventLists per battle)
    /// and purges all static mod state on MapLoadingController.SceneUnloading / PlatoonEvents.PlatoonRemoved.
    /// </summary>
    internal static class TacticalEventBus
    {
        public static event Action BattleSceneUnloading;
        public static event Action<PlatoonCore> PlayerPlatoonSpawned;
        public static event Action<PlatoonCore, PlatoonDeathEventData> PlatoonRemoved;
        public static event Action<PlatoonCore, Command> PlayerCommandReceived;
        public static event Action<PlatoonCore, Command> PlayerCommandFinished;
        public static event Action<PlatoonCore> PlayerCommandsCleared;
        public static event Action<PlatoonCore> PlayerPlatoonTeleported;
        public static event Action<PlatoonCore, eTacticalCrisisKind, string> PlayerCrisisTriggered;

        private static bool _sceneLifecycleHooked;
        private static readonly HashSet<int> SubscribedPlatoonIds = new HashSet<int>();
        private static readonly HashSet<int> WasRefitIncompleteIds = new HashSet<int>();
        private static PlatoonCore _lastSelectedFriendlyPlatoon;

        // O(1) cached FadeGroups per battle scene to detect Escape Menu, Settings, Regipedia, and TaskForceShop modals
        private static bool _fadeGroupsResolvedForScene;
        private static FadeGroup _fgPlayerHud;
        private static FadeGroup _fgTaskForceShop;
        private static FadeGroup _fgSessionMenu;
        private static FadeGroup _fgSettings;
        private static FadeGroup _fgRegipedia;

        public static PlatoonCore LastSelectedFriendlyPlatoon
        {
            get
            {
                if ((object)_lastSelectedFriendlyPlatoon != null && _lastSelectedFriendlyPlatoon.isNotNull && !_lastSelectedFriendlyPlatoon.isRetreating)
                    return _lastSelectedFriendlyPlatoon;
                return null;
            }
        }

        public static void EnsureInitialized()
        {
            if (_sceneLifecycleHooked)
                return;

            MapLoadingController.PrepareStuff();
            if (MapLoadingController.SceneUnloading != null)
            {
                MapLoadingController.SceneUnloading += new Action(OnSceneUnloading);
                _sceneLifecycleHooked = true;
            }
        }

        public static void UpdateSelectionCache()
        {
            if (!GameQueries.isInScene)
                return;

            var player = GameQueries.activePlayer;
            if (player?.selection?.list == null || player.selection.Count == 0)
                return;

            var list = player.selection.list;
            for (int i = 0; i < list.Count; i++)
            {
                PlatoonCore plt = list[i];
                if ((object)plt != null && plt.isNotNull && !plt.isRetreating && plt.side == player.side)
                {
                    _lastSelectedFriendlyPlatoon = plt;
                    break;
                }
            }
        }

        public static void PollPlayerRefitCompletions()
        {
            if (!GameQueries.isInScene)
                return;

            var player = GameQueries.activePlayer;
            if (player == null)
                return;

            var allPlatoons = GameQueries.GetAllPlatoons();
            if (allPlatoons == null)
                return;

            var refitMgr = RefitRotationManager.EnsureInstance();
            for (int i = 0; i < allPlatoons.Count; i++)
            {
                PlatoonCore plt = allPlatoons[i];
                if ((object)plt == null || !plt.isNotNull || plt.isRetreating || !plt.isPlayerPlatoon || (object)plt.refit == null)
                    continue;

                int id = plt.cachedInstanceID;
                if (refitMgr.TryGetSavedPost(plt, out _))
                {
                    WasRefitIncompleteIds.Remove(id);
                    continue;
                }

                if (!plt.refit.isInRefitZone)
                {
                    WasRefitIncompleteIds.Remove(id);
                    continue;
                }

                bool complete = plt.refit.IsRefitComplete(0.995f, 0.995f);
                if (!complete)
                {
                    if (plt.refit.isRefitCapable || plt.health.relativeHPToSurvivors < 0.95f || ((object)plt.ammo != null && plt.ammo.minAmmo01 < 0.92f))
                    {
                        WasRefitIncompleteIds.Add(id);
                    }
                }
                else if (WasRefitIncompleteIds.Remove(id))
                {
                    EmitCrisis(plt, eTacticalCrisisKind.RefitComplete, $"{FormatPlatoonShortName(plt)}: Refit Complete");
                }
            }
        }

        private static bool IsAnyModalOrEndScreenBlocking()
        {
            if (GameController.active != null && GameController.active.isEndOfSession)
                return true;

            var fgm = FadeGroupMarkerManager.active;
            if ((object)fgm == null || !fgm.isSetUp)
                return false;

            if (!_fadeGroupsResolvedForScene)
            {
                try
                {
                    _fgPlayerHud = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.PlayerHUD);
                    _fgTaskForceShop = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.TaskForceShop);
                    _fgSessionMenu = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.SessionMenu);
                    _fgSettings = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.Settings);
                    _fgRegipedia = FadeGroupMarkerManager.GetFadeGroup(eCanvasMarkers.Regipedia);
                    _fadeGroupsResolvedForScene = true;
                }
                catch
                {
                    return false;
                }
            }

            if ((object)_fgPlayerHud != null && !_fgPlayerHud.isVisible)
                return true;
            if ((object)_fgTaskForceShop != null && _fgTaskForceShop.isVisible)
                return true;
            if ((object)_fgSessionMenu != null && _fgSessionMenu.isVisible)
                return true;
            if ((object)_fgSettings != null && _fgSettings.isVisible)
                return true;
            if ((object)_fgRegipedia != null && _fgRegipedia.isVisible)
                return true;

            return false;
        }

        public static bool IsMainHudVisible()
        {
            if (!GameQueries.isInScene || IsAnyModalOrEndScreenBlocking())
                return false;

            var t = ToggleGUIUserAction.active;
            if ((object)t == null)
                return true;
            return t.currentMode == ToggleGUIUserAction.eGUIToggleModes.All;
        }

        public static bool IsWorldGuiVisible()
        {
            if (!GameQueries.isInScene || IsAnyModalOrEndScreenBlocking())
                return false;

            var t = ToggleGUIUserAction.active;
            if ((object)t == null)
                return true;
            return t.currentMode != ToggleGUIUserAction.eGUIToggleModes.None;
        }

        /// <summary>
        /// True during live Normal combat play when no modal (Escape, Settings, Regipedia, TaskForceShop) or End-of-Session screen is open.
        /// </summary>
        public static bool IsTacticalGameplayInputAllowed()
        {
            if (!GameQueries.isInScene || IsAnyModalOrEndScreenBlocking() || TacticalVisionOverlay.IsCapturingKeybind)
                return false;

            var isc = InputStateController.active;
            return (object)isc != null && isc.isNormal && !isc.isInputDisabled;
        }

        /// <summary>
        /// True during Normal combat play OR Deployment phase when no modal (TaskForceShop, Escape, Settings, Regipedia) is open.
        /// </summary>
        public static bool IsOverlayHotkeyInputAllowed()
        {
            if (!GameQueries.isInScene || IsAnyModalOrEndScreenBlocking())
                return false;

            var isc = InputStateController.active;
            return (object)isc != null && (isc.isNormal || isc.isInDeployment) && !isc.isInputDisabled;
        }

        /// <summary>
        /// Checks Alt and Ctrl (allows Shift so order-plotting buttons G/Y/J work naturally while holding Shift to queue orders).
        /// </summary>
        public static bool IsAnyModifierHeld()
        {
            return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)
                || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        }

        /// <summary>
        /// Checks Shift, Alt, and Ctrl (used for instant non-queueable hotkeys like K, [, ], \, and L).
        /// </summary>
        public static bool IsAnyModifierIncludingShiftHeld()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)
                || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        }

        public static bool IsPositionOffScreen(Vector3 worldPos, float marginX = 0.06f, float marginY = 0.08f)
        {
            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if ((object)cam == null) cam = Camera.main;
            if ((object)cam == null)
                return false;

            Vector3 vp = cam.WorldToViewportPoint(worldPos);
            if (vp.z <= 0f)
                return true;

            return vp.x < marginX || vp.x > (1f - marginX) || vp.y < marginY || vp.y > (1f - marginY);
        }

        public static void JumpCameraToPlatoon(PlatoonCore plt, bool selectPlatoon)
        {
            if ((object)plt == null || !plt.isNotNull || !GameQueries.isInScene)
                return;

            if (RegimentsCameraController.active != null)
            {
                RegimentsCameraController.active.CenterCameraOnPos(plt.cachedPosition);
            }

            if (selectPlatoon && plt.isPlayerPlatoon && GameQueries.activePlayer?.selection != null && !plt.isRetreating)
            {
                GameQueries.activePlayer.refOnlySelection = null;
                GameQueries.activePlayer.selection.Add(plt, additive: false);
            }
        }

        public static string FormatPlatoonShortName(PlatoonCore plt)
        {
            if ((object)plt == null)
                return "Platoon";

            string unitName = null;
            try
            {
                if ((object)plt.parameters != null)
                    unitName = plt.parameters.displayName;
            }
            catch { }

            string cs = plt.callsign;
            if (!string.IsNullOrEmpty(cs) && !string.IsNullOrEmpty(unitName))
                return $"{cs} {unitName}";
            if (!string.IsNullOrEmpty(unitName))
                return unitName;
            if (!string.IsNullOrEmpty(cs))
                return cs;
            return "Platoon";
        }

        internal static bool AnyCrisisConsumerEnabled()
        {
            bool alertsOn = Plugin.EnableCrisisAlerts == null || Plugin.EnableCrisisAlerts.Value;
            bool autoSlowOn = Plugin.EnableAmbushAutoSlow != null && Plugin.EnableAmbushAutoSlow.Value;
            return alertsOn || autoSlowOn;
        }

        internal static void EmitCrisis(PlatoonCore plt, eTacticalCrisisKind kind, string summary)
        {
            if ((object)plt == null || !plt.isNotNull || plt.isRetreating)
                return;

            try
            {
                PlayerCrisisTriggered?.Invoke(plt, kind, summary);
            }
            catch (Exception ex)
            {
                Plugin.DebugLog($"[TacticalEventBus] Crisis listener exception: {ex.Message}");
            }
        }

        internal static void SubscribeBattlePlatoonEvents()
        {
            EnsureInitialized();
            ClearPerBattleState();

            if (PlatoonEvents.PlatoonFullSpawned != null)
                PlatoonEvents.PlatoonFullSpawned += new Action<PlatoonCore>(OnPlatoonFullSpawned);
            if (PlatoonEvents.PlatoonRemoved != null)
                PlatoonEvents.PlatoonRemoved += new Action<PlatoonCore, PlatoonDeathEventData>(OnPlatoonRemoved);
            if (PlatoonEvents.UnitRemoved != null)
                PlatoonEvents.UnitRemoved += new Action<UnitCore, UnitDeathEventData>(OnUnitRemoved);
        }

        internal static void EnsurePlatoonInstanceSubscribed(PlatoonCore plt)
        {
            if ((object)plt == null || !plt.isNotNull || !plt.isPlayerPlatoon || (object)plt.events == null)
                return;

            if (!SubscribedPlatoonIds.Add(plt.cachedInstanceID))
                return;

            plt.events.CommandReceived += cmd =>
            {
                if ((object)plt != null && plt.isNotNull)
                    PlayerCommandReceived?.Invoke(plt, cmd);
            };

            plt.events.CommandExecutionFinish += cmd =>
            {
                if ((object)plt != null && plt.isNotNull)
                    PlayerCommandFinished?.Invoke(plt, cmd);
            };

            plt.events.CommandsCleared += () =>
            {
                if ((object)plt != null && plt.isNotNull)
                    PlayerCommandsCleared?.Invoke(plt);
            };

            plt.events.Teleported += () =>
            {
                if ((object)plt != null && plt.isNotNull)
                    PlayerPlatoonTeleported?.Invoke(plt);
            };
        }

        private static void OnPlatoonFullSpawned(PlatoonCore plt)
        {
            if ((object)plt == null || !plt.isNotNull)
                return;

            if (plt.isPlayerPlatoon)
            {
                EnsurePlatoonInstanceSubscribed(plt);
                PlayerPlatoonSpawned?.Invoke(plt);
            }
        }

        private static void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if ((object)plt != null)
            {
                SubscribedPlatoonIds.Remove(plt.cachedInstanceID);
                WasRefitIncompleteIds.Remove(plt.cachedInstanceID);
                if ((object)_lastSelectedFriendlyPlatoon == (object)plt)
                    _lastSelectedFriendlyPlatoon = null;
            }
            PlatoonRemoved?.Invoke(plt, pded);
        }

        private static void OnUnitRemoved(UnitCore unit, UnitDeathEventData uded)
        {
            if (uded == null || (object)uded.loss.platoon == null)
                return;

            PlatoonCore plt = uded.loss.platoon;
            if (!plt.isNotNull || !plt.isPlayerPlatoon || plt.isRetreating)
                return;

            if (!AnyCrisisConsumerEnabled() || !IsPositionOffScreen(plt.cachedPosition))
                return;

            EmitCrisis(plt, eTacticalCrisisKind.UnitLost, $"{FormatPlatoonShortName(plt)}: Unit Lost!");
        }

        private static void OnSceneUnloading()
        {
            try
            {
                BattleSceneUnloading?.Invoke();
            }
            catch (Exception ex)
            {
                Plugin.DebugLog($"[TacticalEventBus] BattleSceneUnloading error: {ex.Message}");
            }
            ClearPerBattleState();
        }

        private static void ClearPerBattleState()
        {
            SubscribedPlatoonIds.Clear();
            WasRefitIncompleteIds.Clear();
            _lastSelectedFriendlyPlatoon = null;
            _fadeGroupsResolvedForScene = false;
            _fgPlayerHud = null;
            _fgTaskForceShop = null;
            _fgSessionMenu = null;
            _fgSettings = null;
            _fgRegipedia = null;
        }
    }

    [HarmonyPatch(typeof(PlatoonEvents), "Awake")]
    internal static class PlatoonEventsAwakePatch
    {
        private static void Postfix()
        {
            TacticalEventBus.SubscribeBattlePlatoonEvents();
        }
    }

    [HarmonyPatch(typeof(PlatoonCore), "OnCustomSpawnInit")]
    internal static class PlatoonCoreSpawnInitPatch
    {
        private static void Postfix(PlatoonCore __instance)
        {
            if ((object)__instance != null && __instance.isPlayerPlatoon)
            {
                TacticalEventBus.EnsurePlatoonInstanceSubscribed(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), "ReceiveDamage")]
    internal static class PlatoonDamageReceivePatch
    {
        private static float _lastDamageCrisisCheckTime = -99f;
        private static int _lastDamagePlatoonId = -1;

        private static void Postfix(PlatoonDamage __instance, ProjectileAssignment assignment, DirectHitData hitData, DamageData __result)
        {
            if (__result.damage <= 0.5f || (object)__instance == null)
                return;

            PlatoonCore plt = __instance.platoon;
            if ((object)plt == null || !plt.isPlayerPlatoon || !plt.isNotNull || plt.isRetreating)
                return;

            // Fast hot-path skip under sustained autocannon fire before any Unity component/camera lookups or string allocs!
            if (!TacticalEventBus.AnyCrisisConsumerEnabled())
                return;

            float now = Time.unscaledTime;
            int pltId = plt.cachedInstanceID;
            if (pltId == _lastDamagePlatoonId && (now - _lastDamageCrisisCheckTime) < 1.5f)
                return;

            bool isGuidedAtgm = false;
            if (assignment != null && (object)assignment.projectile != null)
            {
                var mover = (object)assignment.projectile.movement != null
                    ? assignment.projectile.movement
                    : assignment.projectile.GetComponent<ProjectileMover_Basic>();
                isGuidedAtgm = mover is ProjectileMover_Guided;
            }

            if (isGuidedAtgm && __result.damage >= 1.5f)
            {
                if (!TacticalEventBus.IsPositionOffScreen(plt.cachedPosition))
                    return;
                _lastDamagePlatoonId = pltId;
                _lastDamageCrisisCheckTime = now;
                TacticalEventBus.EmitCrisis(
                    plt,
                    eTacticalCrisisKind.GuidedAtgmHit,
                    $"{TacticalEventBus.FormatPlatoonShortName(plt)}: ATGM Hit!");
                return;
            }

            if (__result.didPenetrate)
            {
                eHitDirection dir = ProjectileQueries.DetermineHitDirection(plt, hitData.direction);
                if (dir == eHitDirection.Side || dir == eHitDirection.Rear)
                {
                    if (!TacticalEventBus.IsPositionOffScreen(plt.cachedPosition))
                        return;
                    _lastDamagePlatoonId = pltId;
                    _lastDamageCrisisCheckTime = now;
                    string sideLabel = dir == eHitDirection.Rear ? "Rear Hit!" : "Flank Hit!";
                    TacticalEventBus.EmitCrisis(
                        plt,
                        eTacticalCrisisKind.FlankOrRearPenetration,
                        $"{TacticalEventBus.FormatPlatoonShortName(plt)}: {sideLabel}");
                }
            }
        }
    }

    [HarmonyPatch(typeof(PlatoonSuppression), "SupressedToPanic")]
    internal static class PlatoonPanicPatch
    {
        private static void Postfix(PlatoonSuppression __instance)
        {
            PlatoonCore plt = (object)__instance != null ? __instance.platoon : null;
            if ((object)plt == null || !plt.isPlayerPlatoon || !plt.isNotNull || plt.isRetreating)
                return;

            if (!TacticalEventBus.AnyCrisisConsumerEnabled() || !TacticalEventBus.IsPositionOffScreen(plt.cachedPosition))
                return;

            TacticalEventBus.EmitCrisis(
                plt,
                eTacticalCrisisKind.Panic,
                $"{TacticalEventBus.FormatPlatoonShortName(plt)}: Panicked!");
        }
    }

    [HarmonyPatch(typeof(PlatoonAmmo), "OnAmmoCritical")]
    internal static class PlatoonAmmoCriticalPatch
    {
        private static void Postfix(PlatoonAmmo __instance)
        {
            PlatoonCore plt = (object)__instance != null ? __instance.platoon : null;
            if ((object)plt == null || !plt.isPlayerPlatoon || !plt.isNotNull || plt.isRetreating)
                return;

            if (!TacticalEventBus.AnyCrisisConsumerEnabled() || !TacticalEventBus.IsPositionOffScreen(plt.cachedPosition))
                return;

            TacticalEventBus.EmitCrisis(
                plt,
                eTacticalCrisisKind.CriticalAmmo,
                $"{TacticalEventBus.FormatPlatoonShortName(plt)}: Critical Ammo");
        }
    }
}
