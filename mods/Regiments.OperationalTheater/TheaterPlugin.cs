using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Regiments.OperationalTheater
{
    /// <summary>
    /// Standalone BepInEx plugin entry point for Regiments Operational Theater (Phase 2D).
    /// Adds a 1989 Cold War 18-sector NATO operational theater map, biome-synced War Paths phases,
    /// anti-snowball 1-card battle modifiers ([0.80x..1.20x]), and persistent 11-nationality platoon
    /// commander dossiers stored in non-invasive sidecar JSON files.
    /// Zero binary dependency on RegimentsTacticalOrders.dll or other suite mods.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class TheaterPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.regiments.operationaltheater";
        public const string PluginName = "Regiments Operational Theater";
        public const string PluginVersion = "1.0.0";

        internal const int ExpectedHarmonyHookCount = 11;

        public static TheaterPlugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }
        public static string SidecarDirectory { get; private set; }

        public static ConfigEntry<KeyCode> TheaterMapHotkey { get; private set; }
        public static ConfigEntry<bool> ShowMenuButton { get; private set; }
        public static ConfigEntry<bool> ApplyBattleModifiers { get; private set; }
        public static ConfigEntry<bool> DebugLogging { get; private set; }

        private Harmony _harmony;
        private GameObject _runtimeHost;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            SidecarDirectory = Path.Combine(Paths.BepInExRootPath, "data", "OperationalTheater");

            TheaterMapHotkey = Config.Bind(
                "Hotkeys",
                "TheaterMapToggleKey",
                KeyCode.Tab,
                "Toggle the 1989 Operational Theater Map overlay while inside War Paths (ProcOp) menu screens only.");

            ShowMenuButton = Config.Bind(
                "UI",
                "ShowMenuButton",
                true,
                "Show the [1989 THEATER MAP (TAB)] button on active War Paths (ProcOp) menu panels.");

            ApplyBattleModifiers = Config.Bind(
                "Gameplay",
                "ApplyBalancedBattleModifiers",
                true,
                "Apply the single anti-snowball operational battle modifier (clamped strictly to 0.80x-1.20x supply) on War Paths phase battle start.");

            DebugLogging = Config.Bind(
                "Debug",
                "EnableDebugLogging",
                false,
                "Emit verbose operational theater sync and battle bridge diagnostics to BepInEx/LogOutput.log.");

            EnsureRuntimeHost();

            _harmony = new Harmony(PluginGuid);
            try
            {
                _harmony.PatchAll(typeof(TheaterPlugin).Assembly);
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] SELF-CHECK FAIL: Exception during Harmony.PatchAll: {ex}");
                return;
            }

            VerifyHarmonyHooks(_harmony, Log, ExpectedHarmonyHookCount);
            Log.LogInfo($"[{PluginName}] v{PluginVersion} ready. Hotkey: {TheaterMapHotkey.Value} (War Paths menu only), SidecarDir: {SidecarDirectory}");
        }

        private void EnsureRuntimeHost()
        {
            if (_runtimeHost != null)
                return;

            _runtimeHost = new GameObject("RegimentsOperationalTheaterHost");
            DontDestroyOnLoad(_runtimeHost);
            _runtimeHost.AddComponent<TheaterBattleBridge>();
            _runtimeHost.AddComponent<TheaterMapMenuUI>();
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
                if (_runtimeHost != null)
                {
                    Destroy(_runtimeHost);
                    _runtimeHost = null;
                }
                _harmony?.UnpatchSelf();
            }
            catch
            {
                // Best-effort cleanup on plugin teardown.
            }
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
