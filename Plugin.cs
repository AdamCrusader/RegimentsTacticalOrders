using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

[assembly: InternalsVisibleTo("RegimentsModSuite.Tests")]

namespace RegimentsTacticalOrders
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.regiments.tacticalorders";
        public const string PluginName = "Regiments Tactical Orders";
        public const string PluginVersion = "3.0.0";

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

        // v2.3.0 Command Pacing, Crisis Alerts, Artillery Fire & Displace, and Enemy Threat Inspector
        public static ConfigEntry<KeyCode> SpeedDownHotkey { get; private set; }
        public static ConfigEntry<KeyCode> SpeedUpHotkey { get; private set; }
        public static ConfigEntry<KeyCode> SlowMoToggleHotkey { get; private set; }
        public static ConfigEntry<KeyCode> CrisisJumpHotkey { get; private set; }
        public static ConfigEntry<bool> IncludeQuarterSpeed { get; private set; }
        public static ConfigEntry<float> TacticalSlowMoTarget { get; private set; }
        public static ConfigEntry<bool> EnableAmbushAutoSlow { get; private set; }
        public static ConfigEntry<bool> EnableCrisisAlerts { get; private set; }
        public static ConfigEntry<bool> DefaultArtilleryFireAndDisplace { get; private set; }
        public static ConfigEntry<bool> EnableEnemyThreatInspector { get; private set; }

        // v2.4.0 Terrain-Smart Maneuver (Masked Move) & Safe Logistics Rotation (Resupply & Return)
        public static ConfigEntry<KeyCode> MaskedMoveHotkey { get; private set; }
        public static ConfigEntry<KeyCode> ResupplyReturnHotkey { get; private set; }
        public static ConfigEntry<bool> AutoReturnAfterRefit { get; private set; }

        // v2.5.0 Combined-Arms Synchronization (TOT Sync, Bounding Overwatch) & Acoustic Bearing Recon
        public static ConfigEntry<bool> EnableAcousticBearingCones { get; private set; }
        public static ConfigEntry<KeyCode> TotSyncArmHotkey { get; private set; }
        public static ConfigEntry<KeyCode> BoundingOverwatchHotkey { get; private set; }
        public static ConfigEntry<bool> EnableTotSync { get; private set; }

        // v3.0.0 AirLand Battle & Designer's Cut (Air-Assault NOE, Convoy Drill, Backlight Snap, SHORAD WEZ Ambush)
        public static ConfigEntry<KeyCode> AirAssaultHotkey { get; private set; }
        public static ConfigEntry<KeyCode> ConvoyDrillHotkey { get; private set; }
        public static ConfigEntry<bool> EnableConvoySpacing { get; private set; }
        public static ConfigEntry<KeyCode> BacklightSnapHotkey { get; private set; }
        public static ConfigEntry<bool> BacklightSnapEnabled { get; private set; }
        public static ConfigEntry<float> AaAmbushEngageFraction { get; private set; }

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

            SpeedDownHotkey = Config.Bind(
                "Hotkeys",
                "SpeedDownKey",
                KeyCode.LeftBracket,
                "Hotkey ([) to step tactical game speed down one notch (0.50x / 0.75x / 1.00x / 1.50x / 2.00x).");

            SpeedUpHotkey = Config.Bind(
                "Hotkeys",
                "SpeedUpKey",
                KeyCode.RightBracket,
                "Hotkey (]) to step tactical game speed up one notch.");

            SlowMoToggleHotkey = Config.Bind(
                "Hotkeys",
                "TacticalSlowMoToggleKey",
                KeyCode.Backslash,
                "1-key Tactical Slow-Mo Toggle (\\): toggles instantly between TacticalSlowMoTarget (0.50x) and normal speed (1.00x).");

            CrisisJumpHotkey = Config.Bind(
                "Hotkeys",
                "JumpToLatestCrisisKey",
                KeyCode.BackQuote,
                "Hotkey (`) to center the tactical camera on the most recent off-screen crisis alert (Hold Shift to preserve selection).");

            IncludeQuarterSpeed = Config.Bind(
                "PacingAndAlerts",
                "IncludeQuarterSpeed025x",
                false,
                "Include 0.25x ultra-slow speed at the bottom of the TimeScalePanel speed ladder (default ladder starts at 0.50x).");

            TacticalSlowMoTarget = Config.Bind(
                "PacingAndAlerts",
                "TacticalSlowMoSpeed",
                0.50f,
                "Target slow-motion multiplier (0.50 or 0.75) used by the 1-key Tactical Slow-Mo Toggle (\\) and Ambush Auto-Slow.");

            EnableAmbushAutoSlow = Config.Bind(
                "PacingAndAlerts",
                "EnableAmbushAutoSlow",
                false,
                "Opt-in: when playing at >= 1.0x, automatically drop to TacticalSlowMoSpeed for 6s if an off-screen friendly platoon suffers flank/ATGM penetration, unit loss, or panic (12s cooldown, respects manual Pause).");

            EnableCrisisAlerts = Config.Bind(
                "PacingAndAlerts",
                "EnableCrisisAlertPills",
                true,
                "Show up to 3 clickable NATO Crisis Alert Pills on the upper-left HUD for off-screen flank/ATGM hits, unit loss, panic, critical ammo, and refit completion.");

            DefaultArtilleryFireAndDisplace = Config.Bind(
                "SmartOrders",
                "DefaultArtilleryFireAndDisplace",
                true,
                "Default Fire & Displace (auto-scoot 250-320m after salvo completion) to ON for self-propelled artillery, MLRS, and mortar carriers (always defaults OFF for towed guns).");

            EnableEnemyThreatInspector = Config.Bind(
                "Recon",
                "EnableSingleEnemyThreatInspector",
                true,
                "When clicking a spotted identified enemy platoon (or holding Alt while hovering an enemy), render its isolated 3D Gun / ATGM / AA weapon envelopes and range-delta matchup badge.");

            MaskedMoveHotkey = Config.Bind(
                "Hotkeys",
                "MaskedMoveKey",
                KeyCode.J,
                "Hotkey (J) to enter Masked Move (Covered / Dead-Ground Route Plotter; Right-Clicking the Spot & Pull Back HUD button also activates it). Hold Alt at click for Attack-Move posture.");

            ResupplyReturnHotkey = Config.Bind(
                "Hotkeys",
                "ResupplyAndReturnKey",
                KeyCode.K,
                "Hotkey (K) to save your frontline post, safely disengage to the nearest active on-map RefitZone, and pop a 1-click Return Pill when refitted (Right-Clicking the Retreat HUD button also triggers it).");

            AutoReturnAfterRefit = Config.Bind(
                "SmartOrders",
                "AutoReturnToPostAfterRefit",
                false,
                "If false (Recommended), pops a clickable green Crisis Pill when refit completes so you confirm returning to your saved post; if true, automatically returns unless spotted enemies threaten the saved post.");

            EnableAcousticBearingCones = Config.Bind(
                "Recon",
                "EnableAcousticBearingCones",
                true,
                "Render probable Counter-Battery CEP origin ellipses for unspotted on-map enemy artillery salvos and fixed-1600m incoming smoke/ATGM bearing wedges.");

            TotSyncArmHotkey = Config.Bind(
                "Hotkeys",
                "TotSyncHotkey",
                KeyCode.L,
                "Hotkey (L) while plotting Attack-Move, Shoot & Scoot, or Masked Move to arm Time-on-Target synchronization with active friendly Smoke or HE/Air strikes (holding Alt while clicking Attack-Move near a strike ring also snaps to TOT).");

            BoundingOverwatchHotkey = Config.Bind(
                "Hotkeys",
                "BoundingOverwatchKey",
                KeyCode.H,
                "Hotkey (H) to activate Multi-Platoon Bounding Overwatch leapfrog when 2+ combat platoons are selected (Alt + Shoot&Scoot key also works).");

            EnableTotSync = Config.Bind(
                "SmartOrders",
                "EnableTimeOnTargetSync",
                true,
                "Enable Time-on-Target (TOT) Smoke & Assault synchronization (WaitForTotCommand pre-hold synchronized to Smoke bloom or Lethal HE/Air salvo completion outside the Blast Safe Line).");

            AirAssaultHotkey = Config.Bind(
                "Hotkeys",
                "AirAssaultInsertionKey",
                KeyCode.N,
                "Hotkey (N) to plot AirLand Battle Helicopter Air-Assault NOE Insertion & Auto-RTB.");

            ConvoyDrillHotkey = Config.Bind(
                "Hotkeys",
                "RoadMarchConvoyDrillKey",
                KeyCode.Semicolon,
                "Hotkey (;) to issue Multi-Platoon Road-March Convoy & Contact Battle-Drill.");

            EnableConvoySpacing = Config.Bind(
                "SmartOrders",
                "EnableConvoySpacing",
                true,
                "Enable Multi-Platoon 300m Road-March Convoy Spacing & Under-Actual-Fire Road Scatter (;).");

            BacklightSnapHotkey = Config.Bind(
                "Hotkeys",
                "ReverseSlopeBacklightSnapKey",
                KeyCode.M,
                "Hotkey (M) to toggle Backlight Flare Aim-Snap while placing Illumination Tactical Aids.");

            BacklightSnapEnabled = Config.Bind(
                "SmartOrders",
                "EnableBacklightFlareAimSnap",
                true,
                "Enable Backlight Flare Aim-Snap (default ON; press M to toggle or hold Alt) to offset Illumination Tactical Aids ~200m behind spotted enemies while protecting non-thermal friendly stealth.");

            AaAmbushEngageFraction = Config.Bind(
                "SmartOrders",
                "AaAmbushEngageRangeFraction",
                0.78f,
                "Engagement range fraction (0.50 to 0.95, default 0.78) of maximum AA weapon range used by SHORAD / SAM Radar-Off Ambush (WEZ) before unmasking fire.");

            DebugLogging = Config.Bind(
                "Debug",
                "EnableDebugLogging",
                false,
                "Log detailed state transitions and performance telemetry for tactical orders to BepInEx/LogOutput.log.");

            TacticalEventBus.EnsureInitialized();
            _ = ConvoySpacingManager.EnsureInstance();
            _ = NightIllumDirector.EnsureInstance();
            _ = AaAmbushController.EnsureInstance();

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll();
            HarmonyPatchSelfCheck.VerifyAndLog(_harmony, Log, PluginName, expectedMinPatches: 20);

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Hotkeys: Spot/Masked = {SpotPullBackHotkey.Value}/{MaskedMoveHotkey.Value}, Shoot&Scoot/Bound = {ShootAndScootHotkey.Value}/{BoundingOverwatchHotkey.Value}, Resupply = {ResupplyReturnHotkey.Value}, TOT Sync = {TotSyncArmHotkey.Value}, AirAssault = {AirAssaultHotkey.Value}, Convoy = {ConvoyDrillHotkey.Value}, Backlight = {BacklightSnapHotkey.Value}, Overlay = {VisionOverlayHotkey.Value}, Options = {VisionOverlayOptionsHotkey.Value}, Speed = {SpeedDownHotkey.Value}/{SpeedUpHotkey.Value}/{SlowMoToggleHotkey.Value}, Crisis = {CrisisJumpHotkey.Value}");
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
