using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using birdseye;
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
    /// Scene-lifecycle-safe event hub for v2.3+ tactical features.
    /// Re-subscribes automatically on PlatoonEvents.Awake (which reallocates static EventLists per battle)
    /// and purges all static mod state on MapLoadingController.SceneUnloading / PlatoonEvents.PlatoonRemoved.
    /// </summary>
    internal static class TacticalEventBus
    {
        public static event Action BattleSceneUnloading;
        public static event Action<PlatoonCore> PlayerPlatoonSpawned;
        public static event Action<PlatoonCore, PlatoonDeathEventData> PlatoonRemoved;
        public static event Action<PlatoonCore, Command> PlayerCommandFinished;
        public static event Action<PlatoonCore> PlayerCommandsCleared;
        public static event Action<PlatoonCore, eTacticalCrisisKind, string> PlayerCrisisTriggered;

        private static bool _sceneLifecycleHooked;
        private static readonly HashSet<int> SubscribedPlatoonIds = new HashSet<int>();
        private static readonly HashSet<int> WasRefitIncompleteIds = new HashSet<int>();
        private static PlatoonCore _lastSelectedFriendlyPlatoon;

        public static PlatoonCore LastSelectedFriendlyPlatoon
        {
            get
            {
                if (_lastSelectedFriendlyPlatoon != null && _lastSelectedFriendlyPlatoon.isNotNull && !_lastSelectedFriendlyPlatoon.isRetreating)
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

            for (int i = 0; i < player.selection.list.Count; i++)
            {
                PlatoonCore plt = player.selection.list[i];
                if (plt != null && plt.isNotNull && !plt.isRetreating && plt.side == player.side)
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

            for (int i = 0; i < allPlatoons.Count; i++)
            {
                PlatoonCore plt = allPlatoons[i];
                if (plt == null || !plt.isNotNull || plt.isRetreating || !plt.isPlayerPlatoon || plt.refit == null)
                    continue;

                int id = plt.cachedInstanceID;
                if (RefitRotationManager.EnsureInstance().TryGetSavedPost(plt, out _))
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
                    if (plt.refit.isRefitCapable || plt.health.relativeHPToSurvivors < 0.95f || (plt.ammo != null && plt.ammo.minAmmo01 < 0.92f))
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

        public static bool IsMainHudVisible()
        {
            var t = ToggleGUIUserAction.active;
            if (t == null)
                return true;
            return t.currentMode == ToggleGUIUserAction.eGUIToggleModes.All;
        }

        public static bool IsWorldGuiVisible()
        {
            var t = ToggleGUIUserAction.active;
            if (t == null)
                return true;
            return t.currentMode != ToggleGUIUserAction.eGUIToggleModes.None;
        }

        public static bool IsAnyModifierHeld()
        {
            return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)
                || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        }

        public static bool IsPositionOffScreen(Vector3 worldPos, float marginX = 0.06f, float marginY = 0.08f)
        {
            Camera cam = null;
            try { cam = CameraMarkerManager.GetCamera(eCameraMarkers.Main); } catch { }
            if (cam == null) cam = Camera.main;
            if (cam == null)
                return false;

            Vector3 vp = cam.WorldToViewportPoint(worldPos);
            if (vp.z <= 0f)
                return true;

            return vp.x < marginX || vp.x > (1f - marginX) || vp.y < marginY || vp.y > (1f - marginY);
        }

        public static void JumpCameraToPlatoon(PlatoonCore plt, bool selectPlatoon)
        {
            if (plt == null || !plt.isNotNull || !GameQueries.isInScene)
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
            if (plt == null)
                return "Platoon";

            string unitName = null;
            try
            {
                if (plt.parameters != null)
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

        internal static void EmitCrisis(PlatoonCore plt, eTacticalCrisisKind kind, string summary)
        {
            if (plt == null || !plt.isNotNull || plt.isRetreating)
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
            if (plt == null || !plt.isNotNull || !plt.isPlayerPlatoon || plt.events == null)
                return;

            if (!SubscribedPlatoonIds.Add(plt.cachedInstanceID))
                return;

            plt.events.CommandExecutionFinish += cmd =>
            {
                if (plt != null && plt.isNotNull)
                    PlayerCommandFinished?.Invoke(plt, cmd);
            };

            plt.events.CommandsCleared += () =>
            {
                if (plt != null && plt.isNotNull)
                    PlayerCommandsCleared?.Invoke(plt);
            };
        }

        private static void OnPlatoonFullSpawned(PlatoonCore plt)
        {
            if (plt == null || !plt.isNotNull)
                return;

            if (plt.isPlayerPlatoon)
            {
                EnsurePlatoonInstanceSubscribed(plt);
                PlayerPlatoonSpawned?.Invoke(plt);
            }
        }

        private static void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            if (plt != null)
            {
                SubscribedPlatoonIds.Remove(plt.cachedInstanceID);
                WasRefitIncompleteIds.Remove(plt.cachedInstanceID);
                if (_lastSelectedFriendlyPlatoon == plt)
                    _lastSelectedFriendlyPlatoon = null;
            }
            PlatoonRemoved?.Invoke(plt, pded);
        }

        private static void OnUnitRemoved(UnitCore unit, UnitDeathEventData uded)
        {
            if (uded == null || uded.loss.platoon == null)
                return;

            PlatoonCore plt = uded.loss.platoon;
            if (!plt.isNotNull || !plt.isPlayerPlatoon || plt.isRetreating)
                return;

            // Only emit unit-loss crisis when an actual combat loss occurred (unitCount > 0 or last vehicle destroyed)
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
            if (__instance != null && __instance.isPlayerPlatoon)
            {
                TacticalEventBus.EnsurePlatoonInstanceSubscribed(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(PlatoonDamage), "ReceiveDamage")]
    internal static class PlatoonDamageReceivePatch
    {
        private static void Postfix(PlatoonDamage __instance, ProjectileAssignment assignment, DirectHitData hitData, DamageData __result)
        {
            if (__instance == null || __result.damage <= 0.5f)
                return;

            PlatoonCore plt = __instance.platoon;
            if (plt == null || !plt.isNotNull || !plt.isPlayerPlatoon || plt.isRetreating)
                return;

            bool isGuidedAtgm = false;
            if (assignment?.projectile != null)
            {
                var mover = assignment.projectile.movement != null
                    ? assignment.projectile.movement
                    : assignment.projectile.GetComponent<ProjectileMover_Basic>();
                isGuidedAtgm = mover is ProjectileMover_Guided;
            }
            if (isGuidedAtgm && __result.damage >= 1.5f)
            {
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
            PlatoonCore plt = __instance != null ? __instance.platoon : null;
            if (plt == null || !plt.isNotNull || !plt.isPlayerPlatoon || plt.isRetreating)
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
            PlatoonCore plt = __instance != null ? __instance.platoon : null;
            if (plt == null || !plt.isNotNull || !plt.isPlayerPlatoon || plt.isRetreating)
                return;

            TacticalEventBus.EmitCrisis(
                plt,
                eTacticalCrisisKind.CriticalAmmo,
                $"{TacticalEventBus.FormatPlatoonShortName(plt)}: Critical Ammo");
        }
    }
}
