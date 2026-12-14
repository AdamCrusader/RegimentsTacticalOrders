using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Regiments.RedStormRadioNet
{
    /// <summary>
    /// Standalone BepInEx plugin entry point for Regiments Red Storm VHF Radio Net (Phase 2B).
    /// Zero binary dependency on RegimentsTacticalOrders.dll or Regiments.BlackBoxTacView.dll.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class RadioNetPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.regiments.redstormradionet";
        public const string PluginName = "Regiments Red Storm Radio Net";
        public const string PluginVersion = "1.0.0";

        internal const int ExpectedHarmonyHookCount = 17;

        public static RadioNetPlugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public static ConfigEntry<KeyCode> SettingsPanelHotkey { get; private set; }
        public static ConfigEntry<bool> MuteRadioNet { get; private set; }
        public static ConfigEntry<float> RadioNetGain { get; private set; }
        public static ConfigEntry<bool> EnableMusicDucking { get; private set; }
        public static ConfigEntry<bool> ShowVhfTicker { get; private set; }
        public static ConfigEntry<float> TickerHoldSeconds { get; private set; }
        public static ConfigEntry<float> GlobalSilenceGapSeconds { get; private set; }
        public static ConfigEntry<bool> PlayEnglishPackForNonEnglishFactions { get; private set; }
        public static ConfigEntry<bool> EnableNativeVoiceFallback { get; private set; }
        public static ConfigEntry<bool> DebugLogging { get; private set; }

        private Harmony _harmony;
        private GameObject _runtimeHost;

        public static string GetVoicePacksDirectoryPath()
        {
            return Path.Combine(Paths.PluginPath, "RedStormRadioNet", "packs");
        }

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            SettingsPanelHotkey = Config.Bind(
                "Hotkeys",
                "RadioNetPanelKey",
                KeyCode.F9,
                "Toggle the Red Storm VHF Radio Net Settings & Comms Log panel (hold Shift + this hotkey to toggle instant radio mute).");

            MuteRadioNet = Config.Bind(
                "Audio",
                "MuteRadioNet",
                false,
                "Mute Red Storm VHF Radio Net transmissions and immediately release music/ambience ducking (toggled via Shift+F9).");

            RadioNetGain = Config.Bind(
                "Audio",
                "RadioNetGain",
                1.0f,
                new ConfigDescription(
                    "Gain multiplier (0.0 .. 2.5) applied on top of native Master and Voice Reports volume sliders.",
                    new AcceptableValueRange<float>(0.0f, 2.5f)));

            EnableMusicDucking = Config.Bind(
                "Audio",
                "EnableMusicAndAmbientDucking",
                true,
                "Smoothly duck Music (0.68x) and looping Ambient/Chatter (0.84x) on a 60 Hz SmoothStep S-curve during active VHF voice transmissions.");

            ShowVhfTicker = Config.Bind(
                "UI",
                "ShowVhfCommsTicker",
                true,
                "Display the 1989 green-phosphor NATO VHF Comms Ticker strip during active transmissions.");

            TickerHoldSeconds = Config.Bind(
                "UI",
                "TickerHoldSeconds",
                5.5f,
                new ConfigDescription(
                    "Seconds each VHF Comms Ticker line remains visible before fading out.",
                    new AcceptableValueRange<float>(2.0f, 15.0f)));

            GlobalSilenceGapSeconds = Config.Bind(
                "Audio",
                "GlobalSilenceGapSeconds",
                10.5f,
                new ConfigDescription(
                    "Minimum silence gap in seconds between routine/combat VHF transmissions (Tier-4 critical alerts still break through immediately).",
                    new AcceptableValueRange<float>(4.5f, 25.0f)));

            PlayEnglishPackForNonEnglishFactions = Config.Bind(
                "Audio",
                "PlayEnglishPackForNonEnglishFactions",
                false,
                "When false (recommended), English VHF voice clips play for US/UK/Canada while Soviet/German/French/WP regiments use authentic VHF squelch + ticker + native game voices.");

            EnableNativeVoiceFallback = Config.Bind(
                "Audio",
                "EnableNativeVoiceFallback",
                true,
                "Play VHF squelch + native VoiceReportsManager nationality voice barks cleanly when BepInEx/plugins/RedStormRadioNet/packs/ has no matching external clip.");

            DebugLogging = Config.Bind(
                "Debug",
                "EnableDebugLogging",
                false,
                "Emit verbose VHF scheduler, pack lookup, and 60 Hz ducking telemetry to BepInEx/LogOutput.log.");

            EnsureRuntimeHost();

            // Index external voice pack stems once at startup into an O(1) RAM dictionary (Review Focus #3: zero combat/render File.Exists calls).
            string packsDir = GetVoicePacksDirectoryPath();
            int indexedClips = RadioAudioEngine.Instance != null
                ? RadioAudioEngine.Instance.IndexVoicePacksFromDisk(packsDir)
                : 0;

            _harmony = new Harmony(PluginGuid);
            try
            {
                _harmony.PatchAll(typeof(RadioNetPlugin).Assembly);
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] SELF-CHECK FAIL: Exception during Harmony.PatchAll: {ex}");
                return;
            }

            HarmonyPatchSelfCheck(_harmony, Log, ExpectedHarmonyHookCount);
            Log.LogInfo(
                $"[{PluginName}] v{PluginVersion} ready. Hotkeys: Panel={SettingsPanelHotkey.Value}, Mute=Shift+{SettingsPanelHotkey.Value}, IndexedPackClips={indexedClips} ({packsDir})");
        }

        private void EnsureRuntimeHost()
        {
            if (_runtimeHost != null)
                return;

            _runtimeHost = new GameObject("RegimentsRedStormRadioNetHost");
            DontDestroyOnLoad(_runtimeHost);
            _runtimeHost.AddComponent<RadioAudioEngine>();
        }

        internal static bool HarmonyPatchSelfCheck(Harmony harmony, ManualLogSource log, int expectedCount)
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
                RadioAudioEngine.Instance?.ResetMixerDuckingImmediate();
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
