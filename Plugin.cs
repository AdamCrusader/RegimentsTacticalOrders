using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RegimentsTacticalOrders
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.regiments.tacticalorders";
        public const string PluginName = "Regiments Tactical Orders";
        public const string PluginVersion = "2.2.1";

        public static ManualLogSource Log { get; private set; }
        public static Plugin Instance { get; private set; }

        public static ConfigEntry<KeyCode> SpotPullBackHotkey { get; private set; }
        public static ConfigEntry<KeyCode> ShootAndScootHotkey { get; private set; }
        public static ConfigEntry<KeyCode> VisionOverlayHotkey { get; private set; }
        public static ConfigEntry<KeyCode> VisionOverlayOptionsHotkey { get; private set; }

        public static ConfigEntry<float> SafetyBufferMeters { get; private set; }
        public static ConfigEntry<float> MinPullBackMeters { get; private set; }
        public static ConfigEntry<float> MaxPullBackMeters { get; private set; }
        public static ConfigEntry<float> VolleyWindowSeconds { get; private set; }
        public static ConfigEntry<bool> HoldFireDuringScoot { get; private set; }
        public static ConfigEntry<bool> ShowKeyholeCrestHelper { get; private set; }
        public static ConfigEntry<bool> ShowActiveOrderHUD { get; private set; }

        public static ConfigEntry<bool> CarryUnitRangesOnLOSTool { get; private set; }
        public static ConfigEntry<bool> HideGenericLOSToolRingsWhenUnitSelected { get; private set; }

        public static ConfigEntry<eOverlayQualityPreset> OverlayQuality { get; private set; }
        public static ConfigEntry<eOverlayVisualStyle> OverlayStyle { get; private set; }
        public static ConfigEntry<float> OverlayOpacity { get; private set; }
        public static ConfigEntry<float> OverlayUpdateInterval { get; private set; }
        public static ConfigEntry<bool> OverlaySelectedPlatoonsOnly { get; private set; }

        // Live visual customization settings
        public static ConfigEntry<float> OverlayLineThickness { get; private set; }
        public static ConfigEntry<bool> OverlayZoomAdaptiveLines { get; private set; }
        public static ConfigEntry<float> OverlayLineOpacity { get; private set; }
        public static ConfigEntry<float> OverlayColorBrightness { get; private set; }
        public static ConfigEntry<float> OverlayFillOpacity { get; private set; }
        public static ConfigEntry<float> OverlayBlindShadeOpacity { get; private set; }
        public static ConfigEntry<float> OverlayHatchSpacing { get; private set; }

        // UX & tactical cartography upgrades (v2.2)
        public static ConfigEntry<bool> OverlayCameraSpotlight { get; private set; }
        public static ConfigEntry<float> OverlaySpotlightRadius { get; private set; }
        public static ConfigEntry<bool> OverlayInwardTicks { get; private set; }
        public static ConfigEntry<bool> OverlayDashedSoftContours { get; private set; }
        public static ConfigEntry<bool> OverlayHoldToPeek { get; private set; }
        public static ConfigEntry<bool> OverlayAutoDimInCombat { get; private set; }
        public static ConfigEntry<bool> OverlayHeloThreatContext { get; private set; }

        public static ConfigEntry<bool> OverlayShowSightFrontier { get; private set; }
        public static ConfigEntry<bool> OverlayShowStealthCover { get; private set; }
        public static ConfigEntry<bool> OverlayShowEnemyKillZones { get; private set; }
        public static ConfigEntry<bool> OverlayShowEnemySightlines { get; private set; }

        public static ConfigEntry<bool> DebugLogging { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            SpotPullBackHotkey = Config.Bind(
                "Hotkeys",
                "SpotAndPullBackKey",
                KeyCode.G,
                "Hotkey to activate Spot & Pull Back (advance until enemy spotted, then reverse outside enemy range).");

            ShootAndScootHotkey = Config.Bind(
                "Hotkeys",
                "ShootAndScootKey",
                KeyCode.Y,
                "Hotkey to activate Shoot & Scoot (advance to attack once, fire one volley, then reverse outside enemy range).");

            VisionOverlayHotkey = Config.Bind(
                "Hotkeys",
                "VisionOverlayCycleKey",
                KeyCode.U,
                "Tap to cycle the Tactical Vision & Threat Overlay; Hold while Off to momentarily peek and auto-hide on release.");

            VisionOverlayOptionsHotkey = Config.Bind(
                "Hotkeys",
                "VisionOverlayOptionsKey",
                KeyCode.F8,
                "Hotkey to toggle the In-Game Tactical Overlay Options panel (Shift + U or Right-Clicking the HUD overlay button also opens it).");

            SafetyBufferMeters = Config.Bind(
                "Behavior",
                "SafetyBufferMeters",
                180f,
                "Extra distance (in meters) to reverse beyond the spotted enemy's maximum viable weapon range.");

            MinPullBackMeters = Config.Bind(
                "Behavior",
                "MinPullBackMeters",
                200f,
                "Minimum reverse fallback distance (in meters) when shooting-and-scooting or spotting an unarmed/out-ranged enemy.");

            MaxPullBackMeters = Config.Bind(
                "Behavior",
                "MaxPullBackMeters",
                1200f,
                "Maximum single reverse distance (in meters) so spotting long-range artillery does not reverse across the entire map.");

            VolleyWindowSeconds = Config.Bind(
                "Behavior",
                "VolleyWindowSeconds",
                1.5f,
                "Seconds to wait after the platoon's first shot before reversing (allows the rest of the platoon to fire its opening volley).");

            HoldFireDuringScoot = Config.Bind(
                "Behavior",
                "HoldFireDuringScoot",
                true,
                "After firing the Shoot & Scoot opening volley, temporarily switch to Hold Fire while reversing so weapon-noise stealth recovers immediately to break enemy contact, restoring prior fire mode on arrival.");

            ShowKeyholeCrestHelper = Config.Bind(
                "Behavior",
                "ShowFiringCrestAssistant",
                true,
                "While aiming Spot & Pull Back (G) or Shoot & Scoot (Y), mark the exact hull-down First-LOS / Firing Crest along your path (Hold Alt while clicking to snap directly to that crest).");

            ShowActiveOrderHUD = Config.Bind(
                "Behavior",
                "ShowActiveTacticalOrderHUD",
                true,
                "When a platoon executing Spot & Pull Back or Shoot & Scoot is selected, display its live phase status tag and dashed reverse fallback vector.");

            CarryUnitRangesOnLOSTool = Config.Bind(
                "LOSTool",
                "CarryUnitRangesOnLOSTool",
                true,
                "When holding the LOS Tool key (C) with a unit selected, carry the unit's Vision and Weapon Range circles onto the cursor.");

            HideGenericLOSToolRingsWhenUnitSelected = Config.Bind(
                "LOSTool",
                "HideGenericRingsWhenUnitSelected",
                true,
                "Hide the generic 100/300/500/700/1000m rings while displaying the selected unit's actual Vision & Weapon Range circles on the LOS tool.");

            OverlayQuality = Config.Bind(
                "VisionOverlay",
                "QualityPreset",
                eOverlayQualityPreset.Auto,
                "Performance preset for the Tactical Vision Overlay. Auto detects GPU VRAM & CPU cores automatically. Low (128 grid), Medium (160 grid), High (176 grid), Ultra (208 grid).");

            OverlayStyle = Config.Bind(
                "VisionOverlay",
                "VisualStyle",
                eOverlayVisualStyle.NatoTactical,
                "Visual rendering style: NatoTactical (vector contours + crisp diagonal hatching), MinimalistContours (hairline outlines + ticks only), or WarnoSmooth (borderless soft washes).");

            OverlayOpacity = Config.Bind(
                "VisionOverlay",
                "OverlayOpacity",
                1.0f,
                "Master opacity multiplier (0.2 to 2.0) for the tactical overlay.");

            OverlayLineThickness = Config.Bind(
                "VisionOverlay",
                "LineThickness",
                0.85f,
                "Contour line width multiplier (0.25 = ultra-fine hairline, 0.85 = subtle tactical default, 2.50 = bold).");

            OverlayZoomAdaptiveLines = Config.Bind(
                "VisionOverlay",
                "ZoomAdaptiveLineWidth",
                true,
                "Automatically scale contour line width with camera altitude so lines stay thin and crisp on close-up zoom while remaining readable zoomed out.");

            OverlayLineOpacity = Config.Bind(
                "VisionOverlay",
                "LineOpacity",
                0.56f,
                "Opacity (0.10 to 1.00) of tactical contour outlines.");

            OverlayColorBrightness = Config.Bind(
                "VisionOverlay",
                "ColorBrightness",
                0.72f,
                "Color luminance ceiling (0.35 to 1.00). Default 0.72 keeps colors matte and tactical below camera HDR Bloom glare.");

            OverlayFillOpacity = Config.Bind(
                "VisionOverlay",
                "FillAndHatchOpacity",
                0.45f,
                "Opacity multiplier (0.00 to 1.20) for interior zone diagonal hatching and color fills (set 0 for outlines only).");

            OverlayBlindShadeOpacity = Config.Bind(
                "VisionOverlay",
                "BlindSpotShadeOpacity",
                0.40f,
                "Opacity multiplier (0.00 to 1.20) for the dark-blue defilade wash behind your Sight Frontier.");

            OverlayHatchSpacing = Config.Bind(
                "VisionOverlay",
                "HatchSpacingMeters",
                26f,
                "World-space distance in meters (14 to 48) between diagonal tactical hatch lines.");

            OverlayCameraSpotlight = Config.Bind(
                "VisionOverlay",
                "EnableCameraSpotlight",
                true,
                "Smoothly fade out distant contours beyond SpotlightRadiusMeters around your camera focus so far-off 4km horizon flanks never clutter the screen.");

            OverlaySpotlightRadius = Config.Bind(
                "VisionOverlay",
                "SpotlightRadiusMeters",
                1850f,
                "Radius in meters (900 to 3600) around your camera focus where tactical contours and zones are displayed when EnableCameraSpotlight is active.");

            OverlayInwardTicks = Config.Bind(
                "VisionOverlay",
                "ShowNatoInwardTicks",
                true,
                "Draw Cold War NATO inward-pointing tick marks (hachures) along contours so you can tell inside vs. outside instantly even with 0% interior fill.");

            OverlayDashedSoftContours = Config.Bind(
                "VisionOverlay",
                "DashedSoftContours",
                true,
                "Use solid vector contours for hard boundaries (Red Kill-Zones & Blue Sight-Frontier) and fine dashed contours for soft/potential boundaries (Amber Stealth Cover & Orange Enemy Sightline).");

            OverlayHoldToPeek = Config.Bind(
                "VisionOverlay",
                "EnableHoldKeyToPeek",
                true,
                "When the overlay is Off, holding the overlay key (U) for >0.24s momentarily peeks the tactical map and auto-hides as soon as you release the key.");

            OverlayAutoDimInCombat = Config.Bind(
                "VisionOverlay",
                "OrderAssistAutoDim",
                false,
                "Keep the overlay dimmed to 25% during passive combat viewing and automatically brighten to 100% whenever plotting an order or holding C / Shift.");

            OverlayHeloThreatContext = Config.Bind(
                "VisionOverlay",
                "ContextAwareHeloAA",
                true,
                "When a friendly Helicopter is selected, automatically switch Enemy Kill-Zones to map Spotted Enemy Anti-Air / SAM envelopes at treetop altitude.");

            OverlayShowSightFrontier = Config.Bind(
                "VisionOverlay",
                "ShowSightFrontier",
                true,
                "Display the blue Recon Sight-Frontier line and blind-spot defilade layer.");

            OverlayShowStealthCover = Config.Bind(
                "VisionOverlay",
                "ShowStealthCover",
                true,
                "Display amber contours/hatching on forests and towns where stationary high-stealth units could still be hidden.");

            OverlayShowEnemyKillZones = Config.Bind(
                "VisionOverlay",
                "ShowEnemyKillZones",
                true,
                "Display red contours/hatching for spotted enemy direct-fire (or AA) kill-zones.");

            OverlayShowEnemySightlines = Config.Bind(
                "VisionOverlay",
                "ShowEnemySightlines",
                true,
                "Display subtle orange sightline contours where spotted enemies have vision beyond their direct-fire gun range.");

            OverlayUpdateInterval = Config.Bind(
                "VisionOverlay",
                "RefreshIntervalOverride",
                0f,
                "0 = Automatic refresh interval tuned to QualityPreset (0.65s Low, 0.50s Medium, 0.42s High, 0.35s Ultra). Set between 0.15 and 2.0 to override manually.");

            OverlaySelectedPlatoonsOnly = Config.Bind(
                "VisionOverlay",
                "SelectedPlatoonsOnly",
                false,
                "If true, Friendly Blind Spots evaluates only your currently selected platoon(s) when you have a selection; if false, unions all friendly platoons on your side.");

            DebugLogging = Config.Bind(
                "Debug",
                "EnableDebugLogging",
                false,
                "Log detailed state transitions and performance telemetry for tactical orders to BepInEx/LogOutput.log.");

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Hotkeys: Spot & Pull Back = {SpotPullBackHotkey.Value}, Shoot & Scoot = {ShootAndScootHotkey.Value}, Vision Overlay = {VisionOverlayHotkey.Value} (Shift+{VisionOverlayHotkey.Value} / {VisionOverlayOptionsHotkey.Value} = Options)");
        }

        public static void SaveConfig()
        {
            try
            {
                Instance?.Config?.Save();
            }
            catch { }
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        public static void DebugLog(string message)
        {
            if (DebugLogging != null && DebugLogging.Value)
            {
                Log?.LogInfo(message);
            }
        }
    }
}
