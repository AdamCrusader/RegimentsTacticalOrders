using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Regiments.XODoctrineAI
{
    /// <summary>
    /// Standalone BepInEx plugin entry point for Regiments Flank Screen &amp; Doctrine AI (Phase 2C).
    /// Zero binary dependency on RegimentsTacticalOrders.dll, Regiments.BlackBoxTacView.dll, or Regiments.RedStormRadioNet.dll.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class XoPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.regiments.xodoctrineai";
        public const string PluginName = "Regiments Flank Screen & Doctrine AI";
        public const string PluginVersion = "1.0.0";

        internal const int ExpectedHarmonyHookCount = 17;

        public static XoPlugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public static ConfigEntry<KeyCode> FlankScreenHotkey { get; private set; }
        public static ConfigEntry<KeyCode> DoctrineSelectorHotkey { get; private set; }
        public static ConfigEntry<string> EnemyDoctrineMode { get; private set; }
        public static ConfigEntry<bool> ShowScreenArcs { get; private set; }
        public static ConfigEntry<float> ScreenArcRadiusMeters { get; private set; }
        public static ConfigEntry<bool> ShowSopHudPill { get; private set; }
        public static ConfigEntry<bool> DebugLogging { get; private set; }

        private Harmony _harmony;
        private GameObject _runtimeHost;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            FlankScreenHotkey = Config.Bind(
                "Hotkeys",
                "FlankScreenSopKey",
                KeyCode.F6,
                "Toggle F6 Flank Screen & Survive SOP on currently selected friendly platoons.");

            DoctrineSelectorHotkey = Config.Bind(
                "Hotkeys",
                "EnemyDoctrineSelectorKey",
                KeyCode.F6,
                "Hold Shift + this hotkey (default Shift+F6) to toggle the Cold War Enemy SkitterAI Doctrine selector.");

            EnemyDoctrineMode = Config.Bind(
                "DoctrineAI",
                "EnemyDoctrineProfile",
                nameof(eDoctrineProfile.SovietDeepBattle),
                new ConfigDescription(
                    "Active Cold War enemy SkitterAI combined-arms doctrine profile (Vanilla, SovietDeepBattle, NatoActiveDefense).",
                    new AcceptableValueList<string>(
                        nameof(eDoctrineProfile.Vanilla),
                        nameof(eDoctrineProfile.SovietDeepBattle),
                        nameof(eDoctrineProfile.NatoActiveDefense))));

            ShowScreenArcs = Config.Bind(
                "FlankScreenUI",
                "Show3DForwardScreenArcs",
                true,
                "Render crisp 3D teal 120-degree forward-screen arcs on platoons under F6 Flank Screen SOP.");

            ScreenArcRadiusMeters = Config.Bind(
                "FlankScreenUI",
                "ScreenArcRadiusMeters",
                220f,
                new ConfigDescription(
                    "World-space radius (meters) of the 3D 120-degree teal forward-screen sector arc.",
                    new AcceptableValueRange<float>(100f, 450f)));

            ShowSopHudPill = Config.Bind(
                "FlankScreenUI",
                "ShowUpperRightSopPill",
                true,
                "Render the upper-right clickable [FLANK SCREEN: N PLTS] status pill and flank contact crisis alert flash.");

            DebugLogging = Config.Bind(
                "Debug",
                "EnableDebugLogging",
                false,
                "Emit verbose F6 SOP reaction and SkitterAI echelon/barrage/helo telemetry to BepInEx/LogOutput.log.");

            EnsureRuntimeHost();

            _harmony = new Harmony(PluginGuid);
            try
            {
                _harmony.PatchAll(typeof(XoPlugin).Assembly);
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] SELF-CHECK FAIL: Exception during Harmony.PatchAll: {ex}");
                return;
            }

            VerifyHarmonyHooks(_harmony, Log, ExpectedHarmonyHookCount);
            Log.LogInfo(
                $"[{PluginName}] (Regiments.XODoctrineAI) v{PluginVersion} ready. Hotkeys: FlankScreen={FlankScreenHotkey.Value}, DoctrineUI=Shift+{DoctrineSelectorHotkey.Value}, Profile={GetActiveDoctrineProfile()}");
        }

        private void EnsureRuntimeHost()
        {
            if (_runtimeHost != null)
                return;

            _runtimeHost = new GameObject("RegimentsXODoctrineAIHost");
            DontDestroyOnLoad(_runtimeHost);
            _runtimeHost.AddComponent<FlankScreenController>();
        }

        internal static eDoctrineProfile GetActiveDoctrineProfile()
        {
            string raw = EnemyDoctrineMode != null ? EnemyDoctrineMode.Value : null;
            if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse(raw.Trim(), ignoreCase: true, out eDoctrineProfile parsed))
            {
                return parsed;
            }

            return eDoctrineProfile.SovietDeepBattle;
        }

        internal static void SetActiveDoctrineProfile(eDoctrineProfile profile)
        {
            if (EnemyDoctrineMode != null)
            {
                EnemyDoctrineMode.Value = profile.ToString();
            }

            DebugLog($"Enemy SkitterAI doctrine switched -> {EnemyDoctrinePlanner.GetProfileConfig(profile).DisplayName}");
        }

        internal static bool VerifyHarmonyHooks(Harmony harmony, ManualLogSource log, int expectedCount)
        {
            if (harmony == null)
            {
                log?.LogError($"[{PluginName}] SELF-CHECK FAIL (0/{expectedCount} hooks bound): Harmony instance is null.");
                return false;
            }

            int boundCount = 0;
            try
            {
                foreach (MethodBase method in harmony.GetPatchedMethods())
                {
                    if (method != null)
                        boundCount++;
                }
            }
            catch (Exception ex)
            {
                log?.LogError($"[{PluginName}] SELF-CHECK FAIL: Failed enumerating patched methods: {ex}");
                return false;
            }

            if (boundCount < expectedCount)
            {
                log?.LogError($"[{PluginName}] SELF-CHECK FAIL ({boundCount}/{expectedCount} hooks bound).");
                return false;
            }

            log?.LogInfo($"[{PluginName}] SELF-CHECK PASS ({boundCount}/{expectedCount} hooks bound)");
            return true;
        }

        private void OnDestroy()
        {
            try
            {
                FlankScreenController.Instance?.ClearAllSessionState();
                SkitterDoctrinePatches.ResetSessionState();
            }
            catch { }

            try
            {
                _harmony?.UnpatchSelf();
            }
            catch { }

            if (Instance == this)
                Instance = null;
        }

        internal static void DebugLog(string message)
        {
            if (DebugLogging != null && DebugLogging.Value)
            {
                Log?.LogInfo($"[{PluginName}] {message}");
            }
        }
    }
}
