using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Regiments.BlackBoxTacView
{
    /// <summary>
    /// Standalone BepInEx plugin entry point for Regiments Black Box &amp; 3D TacView (Phase 2A).
    /// Zero binary dependency on RegimentsTacticalOrders.dll or other suite mods.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class BlackBoxPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.regiments.blackboxtacview";
        public const string PluginName = "Regiments Black Box & TacView";
        public const string PluginVersion = "1.0.0";

        internal const int ExpectedHarmonyHookCount = 19;

        public static BlackBoxPlugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public static ConfigEntry<KeyCode> TacViewHotkey { get; private set; }
        public static ConfigEntry<KeyCode> NewsreelHotkey { get; private set; }
        public static ConfigEntry<int> MaxReplayFiles { get; private set; }
        public static ConfigEntry<float> EventTrailWindowSec { get; private set; }
        public static ConfigEntry<float> NewsreelMaxSeconds { get; private set; }
        public static ConfigEntry<bool> EnableVhsOverlay { get; private set; }
        public static ConfigEntry<bool> DebugLogging { get; private set; }

        private Harmony _harmony;
        private GameObject _runtimeHost;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            TacViewHotkey = Config.Bind(
                "Hotkeys",
                "TacViewScrubberKey",
                KeyCode.F7,
                "Toggle the 3D TacView Timeline Scrubber & Ballistic Kill-Vectors (mid-battle FoW-safe pause or post-battle full two-sided AAR).");

            NewsreelHotkey = Config.Bind(
                "Hotkeys",
                "VhsNewsreelKey",
                KeyCode.F7,
                "Hold Shift + this hotkey (default Shift+F7) to Play/Stop the 90-Second 1989 VHS Highlight Newsreel.");

            MaxReplayFiles = Config.Bind(
                "Recorder",
                "MaxReplayFiles",
                RbbTelemetryCodec.DefaultMaxReplayFiles,
                "Maximum number of .rbb battle replay files kept in BepInEx/data/BlackBoxReplays/ before pruning oldest files.");

            EventTrailWindowSec = Config.Bind(
                "TacView",
                "BallisticTrailWindowSec",
                8.0f,
                "Seconds of color-coded 3D ballistic kill-lines and hit arcs rendered around the scrubbed timeline cursor.");

            NewsreelMaxSeconds = Config.Bind(
                "Newsreel",
                "MaxDurationSeconds",
                NewsreelDirectorLogic.DefaultMaxTotalSeconds,
                "Maximum highlight reel duration (seconds) for the Shift+F7 1989 VHS Highlight Newsreel.");

            EnableVhsOverlay = Config.Bind(
                "Newsreel",
                "EnableVhsOverlay",
                true,
                "Render 1989 VHS scanlines, tracking bars, and REC camcorder HUD during Shift+F7 Newsreel playback.");

            DebugLogging = Config.Bind(
                "Debug",
                "EnableDebugLogging",
                false,
                "Emit verbose chunk-flush and TacView camera telemetry to BepInEx/LogOutput.log.");

            EnsureRuntimeHost();

            _harmony = new Harmony(PluginGuid);
            try
            {
                _harmony.PatchAll(typeof(BlackBoxPlugin).Assembly);
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] SELF-CHECK FAIL: Exception during Harmony.PatchAll: {ex}");
                return;
            }

            VerifyHarmonyHooks(_harmony, Log, ExpectedHarmonyHookCount);
            Log.LogInfo($"[{PluginName}] v{PluginVersion} ready. Hotkeys: TacView={TacViewHotkey.Value}, Newsreel=Shift+{NewsreelHotkey.Value}");
        }

        private void EnsureRuntimeHost()
        {
            if (_runtimeHost != null)
                return;

            _runtimeHost = new GameObject("RegimentsBlackBoxTacViewHost");
            DontDestroyOnLoad(_runtimeHost);
            _runtimeHost.AddComponent<BattleRecorderService>();
            _runtimeHost.AddComponent<TacViewScrubberUI>();
        }

        private static bool VerifyHarmonyHooks(Harmony harmony, ManualLogSource log, int expectedCount)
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
                BattleRecorderService.Instance?.FlushAndCloseActiveSession("PluginDestroy");
            }
            catch { }

            try
            {
                _harmony?.UnpatchSelf();
            }
            catch { }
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
