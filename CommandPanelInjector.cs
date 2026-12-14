using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using birdseye.Regiments;
using birdseye.Regiments.GUI.PlayerGUI.Command;
using birdseye.Regiments.GUI.Tooltips;
using birdseye.Regiments.Platoons;

namespace RegimentsTacticalOrders
{
    public abstract class TacticalModButtonBase : RestrictedButtonController, IPointerEnterHandler, IPointerExitHandler
    {
        // Exact NATO amber/gold sampled from Regiments command icons: RGB(238, 183, 92)
        private static readonly Color IdleGoldColor = new Color32(238, 183, 92, 255);
        private static readonly Color HoverGoldColor = new Color32(255, 224, 155, 255);
        private static readonly Color ActiveWhiteColor = Color.white;

        private bool _isHovered;

        public void OnPointerEnter(PointerEventData eventData)
        {
            _isHovered = true;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _isHovered = false;
        }

        protected override void OnDisable()
        {
            _isHovered = false;
            base.OnDisable();
        }

        protected override void Update()
        {
            if (hotkeyCode != 0
                && TacticalEventBus.IsTacticalGameplayInputAllowed()
                && !TacticalEventBus.IsAnyModifierHeld()
                && Input.GetKeyDown(hotkeyCode)
                && IsValid())
            {
                button.onClick.Invoke();
            }

            bool inCtx = IsInContext();
            if (contextIcon != null)
            {
                contextIcon.enabled = IsVisible() && inCtx;
            }
            if (icon != null && icon.enabled)
            {
                if (inCtx)
                    icon.color = ActiveWhiteColor;
                else if (_isHovered && button != null && button.interactable)
                    icon.color = HoverGoldColor;
                else
                    icon.color = IdleGoldColor;
            }
        }
    }

    public class SpotAndPullBackButtonController : TacticalModButtonBase, IPointerClickHandler
    {
        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null
                && eventData.button == PointerEventData.InputButton.Right
                && IsValid()
                && InputStateController.active != null
                && MaskedMoveUserAction.instance != null)
            {
                InputStateController.active.PushCUA(MaskedMoveUserAction.instance);
            }
        }

        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.SpotPullBackHotkey.Value;
        }

        protected override void Update()
        {
            hotkeyCode = Plugin.SpotPullBackHotkey.Value;
            base.Update();
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return plt.isNotNull() && !plt.parameters.isStatic;
        }

        protected override bool IsInContext()
        {
            var ua = SpotAndPullBackUserAction.PeekInstance;
            if (ua != null && ua.hasContext)
                return true;
            var mm = MaskedMoveUserAction.PeekInstance;
            return mm != null && mm.hasContext;
        }
    }

    public class ShootAndScootButtonController : TacticalModButtonBase, IPointerClickHandler
    {
        private enum eYContextMode
        {
            ShootAndScoot,
            ArtilleryFireAndDisplace,
            AaAmbush
        }

        private const string ShootScootTooltip =
            "Shoot & Scoot\nAdvance to attack once (one volley), then reverse outside enemy range.\nRight-Click or Alt+Y (2+ units): Bounding Overwatch Leapfrog.";
        private const string ArtyDisplaceOnTooltip =
            "Fire & Displace: ON\nAutomatically displaces 250-320m around battery anchor after each completed salvo (skips if another order is Shift-queued).";
        private const string ArtyDisplaceOffTooltip =
            "Fire & Displace: OFF\nClick or press hotkey to enable automatic post-salvo counter-battery displacement for selected artillery.";

        private static readonly HashSet<ShootAndScootButtonController> ActiveHudInstances =
            new HashSet<ShootAndScootButtonController>();

        internal static bool IsAnyActiveInHud
        {
            get
            {
                if (ActiveHudInstances.Count == 0)
                    return false;
                foreach (var inst in ActiveHudInstances)
                {
                    if (inst != null && inst.isActiveAndEnabled)
                        return true;
                }
                return false;
            }
        }

        private CmdButtonTooltipCaller _tooltipCaller;
        private eYContextMode _lastMode;
        private bool _lastModeEnabled;
        private int _lastAaPct = -1;
        private bool _initializedVisualMode;

        protected override void OnEnable()
        {
            base.OnEnable();
            ActiveHudInstances.Add(this);
        }

        protected override void OnDisable()
        {
            ActiveHudInstances.Remove(this);
            base.OnDisable();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null
                && eventData.button == PointerEventData.InputButton.Right
                && IsValid()
                && !FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery()
                && !AaAmbushController.IsCurrentSelectionPureDedicatedAa()
                && BoundingOverwatchCoordinator.CanActivateForCurrentSelection()
                && InputStateController.active != null
                && BoundingOverwatchUserAction.instance != null)
            {
                InputStateController.active.PushCUA(BoundingOverwatchUserAction.instance);
            }
        }

        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            _tooltipCaller = GetComponent<CmdButtonTooltipCaller>();
            base.Start();
            hotkeyCode = Plugin.ShootAndScootHotkey.Value;
            RefreshContextualVisuals(force: true);
        }

        protected override void Update()
        {
            hotkeyCode = Plugin.ShootAndScootHotkey.Value;
            RefreshContextualVisuals(force: false);
            base.Update();
        }

        private void RefreshContextualVisuals(bool force)
        {
            eYContextMode mode;
            bool modeEnabled = false;
            int aaPct = AaAmbushController.GetConfiguredEngagePercentInt();

            if (FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery())
            {
                mode = eYContextMode.ArtilleryFireAndDisplace;
                modeEnabled = FireAndDisplaceManager.IsAnySelectedBatteryEnabled();
            }
            else if (AaAmbushController.IsCurrentSelectionPureDedicatedAa())
            {
                mode = eYContextMode.AaAmbush;
                modeEnabled = AaAmbushController.IsAnySelectedAaAmbushEnabled();
            }
            else
            {
                mode = eYContextMode.ShootAndScoot;
            }

            if (!force
                && _initializedVisualMode
                && mode == _lastMode
                && modeEnabled == _lastModeEnabled
                && (mode != eYContextMode.AaAmbush || aaPct == _lastAaPct))
            {
                return;
            }

            _initializedVisualMode = true;
            _lastMode = mode;
            _lastModeEnabled = modeEnabled;
            _lastAaPct = aaPct;

            if (icon != null)
            {
                switch (mode)
                {
                    case eYContextMode.ArtilleryFireAndDisplace:
                        icon.sprite = TacticalIconFactory.GetFireAndDisplaceSprite();
                        break;
                    case eYContextMode.AaAmbush:
                        icon.sprite = TacticalIconFactory.GetAaAmbushSprite();
                        break;
                    default:
                        icon.sprite = TacticalIconFactory.GetShootScootSprite();
                        break;
                }
            }

            if (_tooltipCaller == null)
                _tooltipCaller = GetComponent<CmdButtonTooltipCaller>();

            if (_tooltipCaller != null)
            {
                switch (mode)
                {
                    case eYContextMode.ArtilleryFireAndDisplace:
                        _tooltipCaller.text = modeEnabled ? ArtyDisplaceOnTooltip : ArtyDisplaceOffTooltip;
                        break;
                    case eYContextMode.AaAmbush:
                        _tooltipCaller.text = modeEnabled
                            ? $"AA AMBUSH {aaPct}%: ON\nHolds fire until spotted hostile aircraft or helicopters enter <= {aaPct}% no-escape WEZ (or ground enemies close within 900m), preventing max-range suppression aborts."
                            : $"AA AMBUSH {aaPct}%: OFF\nClick or press hotkey to arm {aaPct}% No-Escape AA Ambush discipline on selected dedicated AA batteries.";
                        break;
                    default:
                        _tooltipCaller.text = ShootScootTooltip;
                        break;
                }
            }
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            if (plt.isNotNull() && !plt.parameters.isSupply)
            {
                if (AaAmbushController.IsDedicatedAaPlatoon(plt))
                    return true;

                if (!plt.parameters.isStatic)
                {
                    if (FireAndDisplaceManager.IsPureIndirectArtilleryPlatoon(plt))
                        return true;

                    if (!plt.parameters.isHeavyArtillery)
                        return plt.weapons.weaponSystems.Count != 0;
                }
            }
            return false;
        }

        protected override bool IsInContext()
        {
            if (FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery())
                return FireAndDisplaceManager.IsAnySelectedBatteryEnabled();

            if (AaAmbushController.IsCurrentSelectionPureDedicatedAa())
                return AaAmbushController.IsAnySelectedAaAmbushEnabled();

            var ua = ShootAndScootUserAction.PeekInstance;
            if (ua != null && ua.hasContext)
                return true;

            var bo = BoundingOverwatchUserAction.PeekInstance;
            return bo != null && bo.hasContext;
        }
    }

    public class VisionOverlayButtonController : CommandButtonController, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        private static readonly Color IdleGoldColor = new Color32(238, 183, 92, 255);
        private static readonly Color HoverGoldColor = new Color32(255, 224, 155, 255);
        private static readonly Color ModeBlindColor = new Color32(140, 200, 255, 255);
        private static readonly Color ModeKillColor = new Color32(255, 115, 95, 255);
        private static readonly Color ModeCombinedColor = Color.white;

        private bool _isHovered;

        public void OnPointerEnter(PointerEventData eventData) => _isHovered = true;
        public void OnPointerExit(PointerEventData eventData) => _isHovered = false;

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null && eventData.button == PointerEventData.InputButton.Right)
            {
                TacticalVisionOverlay.EnsureInstance().ToggleOptionsPanel();
            }
        }

        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.VisionOverlayHotkey.Value;
            UpdateButtonState();
        }

        protected override void OnDisable()
        {
            _isHovered = false;
            base.OnDisable();
        }

        public override bool IsVisible()
        {
            // Always visible & clickable even when 0 platoons are selected!
            return true;
        }

        protected override bool IsInContext()
        {
            return TacticalVisionOverlay.Instance != null && TacticalVisionOverlay.Instance.CurrentMode != eTacticalOverlayMode.Off;
        }

        protected override void Update()
        {
            // Keep hotkeyCode populated for tooltip display, while TacticalVisionOverlay.Update() handles keypresses
            // (so the hotkey works during Deployment phase too without double-firing in Normal phase).
            hotkeyCode = Plugin.VisionOverlayHotkey.Value;

            if (button != null && !button.interactable)
                button.interactable = true;
            if (icon != null && !icon.enabled)
                icon.enabled = true;
            if (contextIcon != null)
                contextIcon.enabled = IsInContext();

            if (icon != null)
            {
                var mode = TacticalVisionOverlay.Instance != null ? TacticalVisionOverlay.Instance.CurrentMode : eTacticalOverlayMode.Off;
                switch (mode)
                {
                    case eTacticalOverlayMode.FriendlyBlindSpots:
                        icon.color = ModeBlindColor;
                        break;
                    case eTacticalOverlayMode.EnemyKillZones:
                        icon.color = ModeKillColor;
                        break;
                    case eTacticalOverlayMode.Combined:
                        icon.color = ModeCombinedColor;
                        break;
                    default:
                        icon.color = _isHovered ? HoverGoldColor : IdleGoldColor;
                        break;
                }
            }
        }
    }

    public class ModSettingsButtonController : CommandButtonController, IPointerEnterHandler, IPointerExitHandler
    {
        private static readonly Color IdleGoldColor = new Color32(238, 183, 92, 255);
        private static readonly Color HoverGoldColor = new Color32(255, 224, 155, 255);
        private static readonly Color ActiveWhiteColor = Color.white;
        private bool _isHovered;

        public void OnPointerEnter(PointerEventData eventData) => _isHovered = true;
        public void OnPointerExit(PointerEventData eventData) => _isHovered = false;

        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.VisionOverlayOptionsHotkey.Value;
            UpdateButtonState();
        }

        protected override void OnDisable()
        {
            _isHovered = false;
            base.OnDisable();
        }

        public override bool IsVisible() => true;

        protected override bool IsInContext()
        {
            return TacticalVisionOverlay.Instance != null && TacticalVisionOverlay.Instance.IsOptionsOpen;
        }

        protected override void Update()
        {
            hotkeyCode = Plugin.VisionOverlayOptionsHotkey.Value;
            if (button != null && !button.interactable) button.interactable = true;
            if (icon != null && !icon.enabled) icon.enabled = true;
            bool inCtx = IsInContext();
            if (contextIcon != null) contextIcon.enabled = inCtx;
            if (icon != null)
                icon.color = inCtx ? ActiveWhiteColor : (_isHovered ? HoverGoldColor : IdleGoldColor);
        }
    }

    public class MaskedMoveButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.MaskedMoveHotkey.Value;
        }

        protected override void Update()
        {
            // Keep hotkeyCode updated for tooltip display; MaskedMoveUserAction/TacticalPathfinder handles J keypress
            hotkeyCode = Plugin.MaskedMoveHotkey.Value;
            bool inCtx = IsInContext();
            if (contextIcon != null) contextIcon.enabled = IsVisible() && inCtx;
            if (icon != null && icon.enabled)
                icon.color = inCtx ? Color.white : (button != null && button.interactable ? new Color32(238, 183, 92, 255) : new Color32(140, 118, 76, 180));
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return plt.isNotNull() && !plt.parameters.isStatic;
        }

        protected override bool IsInContext()
        {
            var mm = MaskedMoveUserAction.PeekInstance;
            return mm != null && mm.hasContext;
        }
    }

    public class BoundingOverwatchButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.BoundingOverwatchHotkey.Value;
        }

        protected override void Update()
        {
            hotkeyCode = Plugin.BoundingOverwatchHotkey.Value;
            bool canBound = BoundingOverwatchCoordinator.CanActivateForCurrentSelection();
            if (button != null) button.interactable = canBound;
            bool inCtx = IsInContext();
            if (contextIcon != null) contextIcon.enabled = IsVisible() && inCtx;
            if (icon != null && icon.enabled)
                icon.color = inCtx ? Color.white : (canBound ? new Color32(238, 183, 92, 255) : new Color32(128, 112, 82, 120));
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return plt.isNotNull() && BoundingOverwatchCoordinator.IsEligibleBoundingPlatoon(plt);
        }

        protected override bool IsInContext()
        {
            var bo = BoundingOverwatchUserAction.PeekInstance;
            return bo != null && bo.hasContext;
        }
    }

    public class ResupplyReturnButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.ResupplyReturnHotkey.Value;
        }

        protected override void Update()
        {
            hotkeyCode = Plugin.ResupplyReturnHotkey.Value;
            bool inCtx = IsInContext();
            if (contextIcon != null) contextIcon.enabled = IsVisible() && inCtx;
            if (icon != null && icon.enabled)
                icon.color = inCtx ? Color.white : (button != null && button.interactable ? new Color32(238, 183, 92, 255) : new Color32(128, 112, 82, 120));
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return plt.isNotNull() && !plt.parameters.isStatic && !plt.parameters.isSupply;
        }

        protected override bool IsInContext()
        {
            var sel = GameQueries.activePlayer?.selection?.list;
            var mgr = RefitRotationManager.EnsureInstance();
            if (sel != null && sel.Count > 0 && mgr != null)
            {
                for (int i = 0; i < sel.Count; i++)
                {
                    if (mgr.TryGetSavedPost(sel[i], out _))
                        return true;
                }
            }
            return false;
        }
    }

    public class TotSyncButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.TotSyncArmHotkey.Value;
        }

        protected override void Update()
        {
            hotkeyCode = Plugin.TotSyncArmHotkey.Value;
            bool inCtx = IsInContext();
            if (contextIcon != null) contextIcon.enabled = IsVisible() && inCtx;
            if (icon != null && icon.enabled)
                icon.color = inCtx ? new Color32(120, 232, 255, 255) : (button != null && button.interactable ? new Color32(238, 183, 92, 255) : new Color32(128, 112, 82, 120));
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return plt.isNotNull() && !plt.parameters.isStatic && !plt.parameters.isSupply;
        }

        protected override bool IsInContext()
        {
            var tot = TotSyncManager.EnsureInstance();
            return tot != null && tot.IsTotArmed;
        }
    }

    public class AirAssaultButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = Plugin.AirAssaultHotkey != null ? Plugin.AirAssaultHotkey.Value : KeyCode.N;
        }

        protected override void Update()
        {
            // Hotkey N is handled directly by AirAssaultManager.Update() so avoid double-firing here.
            hotkeyCode = KeyCode.None;
            base.Update();
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return AirAssaultManager.IsLoadedHeloCarrier(plt);
        }

        protected override bool IsInContext()
        {
            var ua = AirAssaultUserAction.PeekInstance;
            return ua != null && ua.hasContext;
        }
    }

    public class ConvoySpacingButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = KeyCode.None;
        }

        protected override void Update()
        {
            // Hotkey ';' is handled directly by ConvoySpacingManager.Update() so avoid double-firing here.
            hotkeyCode = KeyCode.None;
            base.Update();
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return ConvoySpacingManager.IsEligibleConvoyPlatoon(plt);
        }

        public override bool IsValid()
        {
            return ConvoySpacingManager.CanActivateForCurrentSelection();
        }

        protected override bool IsInContext()
        {
            return ConvoySpacingManager.IsAnySelectedInConvoy();
        }
    }

    public class BacklightSnapButtonController : TacticalModButtonBase
    {
        protected override void Start()
        {
            hotkeyType = eCmdButton.None;
            base.Start();
            hotkeyCode = KeyCode.None;
        }

        protected override void Update()
        {
            // Hotkey M is handled directly by NightIllumDirector.Update() so avoid double-firing here.
            hotkeyCode = KeyCode.None;
            base.Update();
        }

        public override bool IsValid()
        {
            return GameQueries.isInScene;
        }

        public override bool IsVisible()
        {
            return GameQueries.isInScene;
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            return true;
        }

        protected override bool IsInContext()
        {
            var dir = NightIllumDirector.EnsureInstance();
            return dir != null && dir.BacklightSnapEnabled;
        }
    }

    /// <summary>
    /// High-resolution (128x128) antialiased thin-stroke procedural icons matching
    /// Regiments' native command icon stroke weight and inner padding.
    /// Drawn in white with smooth alpha so TacticalModButtonBase tints them in exact NATO gold
    /// normally and bright white only when active.
    /// </summary>
    internal static class TacticalIconFactory
    {
        private static Sprite _spotPullBackSprite;
        private static Sprite _shootScootSprite;
        private static Sprite _fireDisplaceSprite;
        private static Sprite _aaAmbushSprite;
        private static Sprite _visionOverlaySprite;
        private static Sprite _settingsGearSprite;
        private static Sprite _maskedMoveSprite;
        private static Sprite _boundingOverwatchSprite;
        private static Sprite _resupplyReturnSprite;
        private static Sprite _totSyncSprite;
        private static Sprite _airAssaultSprite;
        private static Sprite _convoySpacingSprite;
        private static Sprite _backlightFlareSprite;

        public static Sprite GetSpotPullBackSprite()
        {
            if (_spotPullBackSprite == null)
                _spotPullBackSprite = CreateSpotPullBackSprite();
            return _spotPullBackSprite;
        }

        public static Sprite GetShootScootSprite()
        {
            if (_shootScootSprite == null)
                _shootScootSprite = CreateShootScootSprite();
            return _shootScootSprite;
        }

        public static Sprite GetFireAndDisplaceSprite()
        {
            if (_fireDisplaceSprite == null)
                _fireDisplaceSprite = CreateFireAndDisplaceSprite();
            return _fireDisplaceSprite;
        }

        public static Sprite GetAaAmbushSprite()
        {
            if (_aaAmbushSprite == null)
                _aaAmbushSprite = CreateAaAmbushSprite();
            return _aaAmbushSprite;
        }

        public static Sprite GetVisionOverlaySprite()
        {
            if (_visionOverlaySprite == null)
                _visionOverlaySprite = CreateVisionOverlaySprite();
            return _visionOverlaySprite;
        }

        public static Sprite GetSettingsGearSprite()
        {
            if (_settingsGearSprite == null)
                _settingsGearSprite = CreateSettingsGearSprite();
            return _settingsGearSprite;
        }

        public static Sprite GetMaskedMoveSprite()
        {
            if (_maskedMoveSprite == null)
                _maskedMoveSprite = CreateMaskedMoveSprite();
            return _maskedMoveSprite;
        }

        public static Sprite GetBoundingOverwatchSprite()
        {
            if (_boundingOverwatchSprite == null)
                _boundingOverwatchSprite = CreateBoundingOverwatchSprite();
            return _boundingOverwatchSprite;
        }

        public static Sprite GetResupplyReturnSprite()
        {
            if (_resupplyReturnSprite == null)
                _resupplyReturnSprite = CreateResupplyReturnSprite();
            return _resupplyReturnSprite;
        }

        public static Sprite GetTotSyncSprite()
        {
            if (_totSyncSprite == null)
                _totSyncSprite = CreateTotSyncSprite();
            return _totSyncSprite;
        }

        public static Sprite GetAirAssaultSprite()
        {
            if (_airAssaultSprite == null)
                _airAssaultSprite = CreateAirAssaultSprite();
            return _airAssaultSprite;
        }

        public static Sprite GetConvoySpacingSprite()
        {
            if (_convoySpacingSprite == null)
                _convoySpacingSprite = CreateConvoySpacingSprite();
            return _convoySpacingSprite;
        }

        public static Sprite GetBacklightFlareSprite()
        {
            if (_backlightFlareSprite == null)
                _backlightFlareSprite = CreateBacklightFlareSprite();
            return _backlightFlareSprite;
        }

        private static Texture2D NewTex(int size = 128)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color[size * size];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color(1f, 1f, 1f, 0f);
            tex.SetPixels(pixels);
            return tex;
        }

        private static void BlendAlpha(Texture2D tex, int x, int y, float alpha)
        {
            if (alpha <= 0f) return;
            Color cur = tex.GetPixel(x, y);
            float a = Mathf.Max(cur.a, Mathf.Clamp01(alpha));
            tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
        }

        private static void DrawAADisc(Texture2D tex, float cx, float cy, float radius)
        {
            int s = tex.width;
            int minX = Mathf.Max(0, Mathf.FloorToInt(cx - radius - 2f));
            int maxX = Mathf.Min(s - 1, Mathf.CeilToInt(cx + radius + 2f));
            int minY = Mathf.Max(0, Mathf.FloorToInt(cy - radius - 2f));
            int maxY = Mathf.Min(s - 1, Mathf.CeilToInt(cy + radius + 2f));

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dist = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    float alpha = Mathf.Clamp01(radius + 0.65f - dist);
                    BlendAlpha(tex, x, y, alpha);
                }
            }
        }

        private static void DrawAARing(Texture2D tex, float cx, float cy, float radius, float strokeWidth)
        {
            int s = tex.width;
            float half = strokeWidth * 0.5f;
            int minX = Mathf.Max(0, Mathf.FloorToInt(cx - radius - half - 2f));
            int maxX = Mathf.Min(s - 1, Mathf.CeilToInt(cx + radius + half + 2f));
            int minY = Mathf.Max(0, Mathf.FloorToInt(cy - radius - half - 2f));
            int maxY = Mathf.Min(s - 1, Mathf.CeilToInt(cy + radius + half + 2f));

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dist = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    float edgeDist = Mathf.Abs(dist - radius);
                    float alpha = Mathf.Clamp01(half + 0.65f - edgeDist);
                    BlendAlpha(tex, x, y, alpha);
                }
            }
        }

        private static void DrawAALine(Texture2D tex, Vector2 a, Vector2 b, float strokeWidth)
        {
            int s = tex.width;
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 0.0001f) return;
            float half = strokeWidth * 0.5f;

            int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x) - half - 2f));
            int maxX = Mathf.Min(s - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x) + half + 2f));
            int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - half - 2f));
            int maxY = Mathf.Min(s - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + half + 2f));

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    Vector2 p = new Vector2(x, y);
                    float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
                    float dist = Vector2.Distance(p, a + t * ab);
                    float alpha = Mathf.Clamp01(half + 0.65f - dist);
                    BlendAlpha(tex, x, y, alpha);
                }
            }
        }

        private static void DrawSleekReverseArrow(Texture2D tex, float stroke)
        {
            // Sleek thin left-pointing arrow in lower third (x: 34..94, y: 34) matching vanilla Reverse arrow style
            DrawAALine(tex, new Vector2(92f, 34f), new Vector2(36f, 34f), stroke);
            DrawAALine(tex, new Vector2(35f, 34f), new Vector2(49f, 46f), stroke);
            DrawAALine(tex, new Vector2(35f, 34f), new Vector2(49f, 22f), stroke);
        }

        private static Sprite CreateSpotPullBackSprite()
        {
            const int size = 128;
            const float stroke = 2.8f;
            var tex = NewTex(size);

            // Crisp thin recon eye in upper area (center 64, 78; width 58, height 28)
            int steps = 40;
            Vector2 prevTop = Vector2.zero;
            Vector2 prevBot = Vector2.zero;
            for (int i = 0; i <= steps; i++)
            {
                float u = (float)i / steps; // 0..1
                float t = u * 2f - 1f;      // -1..1
                float x = 64f + t * 30f;
                float arch = (1f - t * t) * 14.5f;
                Vector2 top = new Vector2(x, 78f + arch);
                Vector2 bot = new Vector2(x, 78f - arch);
                if (i > 0)
                {
                    DrawAALine(tex, prevTop, top, stroke);
                    DrawAALine(tex, prevBot, bot, stroke);
                }
                prevTop = top;
                prevBot = bot;
            }

            // Thin iris ring + tiny center dot
            DrawAARing(tex, 64f, 78f, 7.5f, 2.4f);
            DrawAADisc(tex, 64f, 78f, 2.2f);

            // Reverse arrow below
            DrawSleekReverseArrow(tex, stroke);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateShootScootSprite()
        {
            const int size = 128;
            const float stroke = 2.8f;
            var tex = NewTex(size);

            // Crisp thin reticle in upper area (center 64, 78)
            DrawAARing(tex, 64f, 78f, 16f, stroke);
            DrawAADisc(tex, 64f, 78f, 2.6f);

            // 4 thin crosshair ticks with inner gap
            DrawAALine(tex, new Vector2(64f, 89f), new Vector2(64f, 100f), stroke); // top
            DrawAALine(tex, new Vector2(64f, 56f), new Vector2(64f, 67f), stroke);  // bottom
            DrawAALine(tex, new Vector2(42f, 78f), new Vector2(53f, 78f), stroke);  // left
            DrawAALine(tex, new Vector2(75f, 78f), new Vector2(86f, 78f), stroke);  // right

            // Reverse arrow below
            DrawSleekReverseArrow(tex, stroke);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateFireAndDisplaceSprite()
        {
            const int size = 128;
            const float stroke = 2.8f;
            var tex = NewTex(size);

            // NATO Artillery dot + indirect ballistic parabolic arc in upper two-thirds
            DrawAADisc(tex, 36f, 64f, 5.2f);
            int arcSteps = 28;
            Vector2 prev = Vector2.zero;
            for (int i = 0; i <= arcSteps; i++)
            {
                float t = (float)i / arcSteps;
                float x = Mathf.Lerp(36f, 94f, t);
                float y = 64f + 4f * t * (1f - t) * 34f;
                Vector2 pt = new Vector2(x, y);
                if (i > 0)
                    DrawAALine(tex, prev, pt, stroke);
                prev = pt;
            }
            // Impact burst ticks at right end of ballistic arc (94, 64)
            DrawAALine(tex, new Vector2(94f, 64f), new Vector2(85f, 71f), 2.4f);
            DrawAALine(tex, new Vector2(94f, 64f), new Vector2(97f, 74f), 2.4f);

            // Displacement arrow below
            DrawSleekReverseArrow(tex, stroke);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateAaAmbushSprite()
        {
            const int size = 128;
            const float stroke = 2.8f;
            var tex = NewTex(size);

            const float cx = 64f;
            const float cy = 64f;

            // Segmented outer max-range radar envelope (100% range reference)
            const float outerR = 37f;
            int[] segStartsDeg = { 16, 106, 196, 286 };
            for (int s = 0; s < segStartsDeg.Length; s++)
            {
                Vector2 prev = Vector2.zero;
                const int arcSteps = 12;
                for (int i = 0; i <= arcSteps; i++)
                {
                    float ang = (segStartsDeg[s] + (58f * i / arcSteps)) * Mathf.Deg2Rad;
                    Vector2 pt = new Vector2(cx + Mathf.Cos(ang) * outerR, cy + Mathf.Sin(ang) * outerR);
                    if (i > 0)
                        DrawAALine(tex, prev, pt, 2.2f);
                    prev = pt;
                }
            }

            // Solid inner 78% No-Escape WEZ ring
            DrawAARing(tex, cx, cy, 24.5f, stroke);

            // Four SHORAD rangefinder crosshair ticks bridging outer & inner WEZ rings
            DrawAALine(tex, new Vector2(cx, cy + 16f), new Vector2(cx, cy + 43f), stroke);
            DrawAALine(tex, new Vector2(cx, cy - 43f), new Vector2(cx, cy - 16f), stroke);
            DrawAALine(tex, new Vector2(cx - 43f, cy), new Vector2(cx - 16f, cy), stroke);
            DrawAALine(tex, new Vector2(cx + 16f, cy), new Vector2(cx + 43f, cy), stroke);

            // Swept-wing jet silhouette locked inside the 78% WEZ pipper
            DrawAALine(tex, new Vector2(cx - 9f, cy - 5f), new Vector2(cx + 8f, cy + 7f), 2.5f);
            DrawAALine(tex, new Vector2(cx - 10f, cy + 4f), new Vector2(cx + 3f, cy + 2f), 2.4f);
            DrawAALine(tex, new Vector2(cx + 2f, cy - 8f), new Vector2(cx + 3f, cy + 2f), 2.4f);
            DrawAADisc(tex, cx, cy, 2.3f);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateVisionOverlaySprite()
        {
            const int size = 128;
            const float stroke = 2.6f;
            var tex = NewTex(size);

            // Tactical radar / vision map icon (outer map diamond/square + radar scan fan)
            // Outer tactical map frame (32..96)
            DrawAALine(tex, new Vector2(30f, 30f), new Vector2(98f, 30f), stroke);
            DrawAALine(tex, new Vector2(98f, 30f), new Vector2(98f, 98f), stroke);
            DrawAALine(tex, new Vector2(98f, 98f), new Vector2(30f, 98f), stroke);
            DrawAALine(tex, new Vector2(30f, 98f), new Vector2(30f, 30f), stroke);

            // Radar sweep origin near bottom-left (42, 42) fanning up-right
            Vector2 origin = new Vector2(42f, 42f);
            DrawAADisc(tex, origin.x, origin.y, 3.2f);
            DrawAALine(tex, origin, new Vector2(88f, 64f), 2.2f);
            DrawAALine(tex, origin, new Vector2(64f, 88f), 2.2f);

            // Two concentric scan arcs inside the map frame
            int arcSteps = 24;
            float[] radii = { 24f, 42f };
            foreach (float r in radii)
            {
                Vector2 prev = Vector2.zero;
                for (int i = 0; i <= arcSteps; i++)
                {
                    float ang = Mathf.Lerp(10f, 80f, (float)i / arcSteps) * Mathf.Deg2Rad;
                    Vector2 pt = origin + new Vector2(Mathf.Cos(ang) * r, Mathf.Sin(ang) * r);
                    if (i > 0)
                        DrawAALine(tex, prev, pt, 2.4f);
                    prev = pt;
                }
            }

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateSettingsGearSprite()
        {
            const int size = 128;
            const float stroke = 3.0f;
            var tex = NewTex(size);
            float cx = 64f, cy = 64f;
            DrawAARing(tex, cx, cy, 13f, stroke);
            DrawAARing(tex, cx, cy, 26f, stroke);
            for (int i = 0; i < 8; i++)
            {
                float a = i * (Mathf.PI * 2f / 8f);
                Vector2 p0 = new Vector2(cx + Mathf.Cos(a) * 26f, cy + Mathf.Sin(a) * 26f);
                Vector2 p1 = new Vector2(cx + Mathf.Cos(a) * 37f, cy + Mathf.Sin(a) * 37f);
                DrawAALine(tex, p0, p1, 6.2f);
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateMaskedMoveSprite()
        {
            const int size = 128;
            const float stroke = 3.0f;
            var tex = NewTex(size);
            // Hill / ridge silhouette + curved flanking arrow threading around cover
            DrawAALine(tex, new Vector2(22f, 44f), new Vector2(54f, 66f), stroke);
            DrawAALine(tex, new Vector2(54f, 66f), new Vector2(78f, 52f), stroke);
            DrawAALine(tex, new Vector2(78f, 52f), new Vector2(104f, 44f), stroke);
            // Curved route arrow over/around defilade
            DrawAALine(tex, new Vector2(26f, 26f), new Vector2(38f, 76f), stroke);
            DrawAALine(tex, new Vector2(38f, 76f), new Vector2(68f, 94f), stroke);
            DrawAALine(tex, new Vector2(68f, 94f), new Vector2(96f, 82f), stroke);
            DrawAALine(tex, new Vector2(96f, 82f), new Vector2(82f, 88f), stroke);
            DrawAALine(tex, new Vector2(96f, 82f), new Vector2(87f, 69f), stroke);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateBoundingOverwatchSprite()
        {
            const int size = 128;
            const float stroke = 3.0f;
            var tex = NewTex(size);
            // Two staggered NATO chevrons + leapfrog arc between left & right rails
            DrawAALine(tex, new Vector2(26f, 34f), new Vector2(44f, 52f), stroke);
            DrawAALine(tex, new Vector2(44f, 52f), new Vector2(62f, 34f), stroke);
            DrawAALine(tex, new Vector2(66f, 70f), new Vector2(84f, 88f), stroke);
            DrawAALine(tex, new Vector2(84f, 88f), new Vector2(102f, 70f), stroke);
            // Leapfrog advance arc
            DrawAALine(tex, new Vector2(44f, 56f), new Vector2(52f, 88f), 2.5f);
            DrawAALine(tex, new Vector2(52f, 88f), new Vector2(76f, 96f), 2.5f);
            DrawAALine(tex, new Vector2(84f, 62f), new Vector2(84f, 30f), 2.5f);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateResupplyReturnSprite()
        {
            const int size = 128;
            const float stroke = 3.0f;
            var tex = NewTex(size);
            // Supply crate (cross inside box) + return U-turn arrow
            DrawAALine(tex, new Vector2(30f, 54f), new Vector2(64f, 54f), stroke);
            DrawAALine(tex, new Vector2(64f, 54f), new Vector2(64f, 88f), stroke);
            DrawAALine(tex, new Vector2(64f, 88f), new Vector2(30f, 88f), stroke);
            DrawAALine(tex, new Vector2(30f, 88f), new Vector2(30f, 54f), stroke);
            DrawAALine(tex, new Vector2(47f, 62f), new Vector2(47f, 80f), 2.6f);
            DrawAALine(tex, new Vector2(38f, 71f), new Vector2(56f, 71f), 2.6f);
            // Return loop arrow on right/bottom
            DrawAALine(tex, new Vector2(76f, 82f), new Vector2(96f, 82f), stroke);
            DrawAALine(tex, new Vector2(96f, 82f), new Vector2(96f, 38f), stroke);
            DrawAALine(tex, new Vector2(96f, 38f), new Vector2(48f, 38f), stroke);
            DrawAALine(tex, new Vector2(48f, 38f), new Vector2(60f, 48f), stroke);
            DrawAALine(tex, new Vector2(48f, 38f), new Vector2(60f, 28f), stroke);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateTotSyncSprite()
        {
            const int size = 128;
            const float stroke = 3.0f;
            var tex = NewTex(size);
            // Synchronized stopwatch / TOT crosshair
            DrawAARing(tex, 64f, 60f, 30f, stroke);
            DrawAALine(tex, new Vector2(56f, 96f), new Vector2(72f, 96f), stroke);
            DrawAALine(tex, new Vector2(64f, 90f), new Vector2(64f, 96f), stroke);
            // Clock hands
            DrawAALine(tex, new Vector2(64f, 60f), new Vector2(64f, 78f), stroke);
            DrawAALine(tex, new Vector2(64f, 60f), new Vector2(79f, 53f), stroke);
            DrawAADisc(tex, 64f, 60f, 3.2f);
            // Outer crosshair ticks
            DrawAALine(tex, new Vector2(24f, 60f), new Vector2(32f, 60f), 2.5f);
            DrawAALine(tex, new Vector2(96f, 60f), new Vector2(104f, 60f), 2.5f);
            DrawAALine(tex, new Vector2(64f, 20f), new Vector2(64f, 28f), 2.5f);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateAirAssaultSprite()
        {
            const int size = 128;
            const float stroke = 2.8f;
            var tex = NewTex(size);

            // Rotor disc bar + mast
            DrawAALine(tex, new Vector2(28f, 92f), new Vector2(100f, 92f), stroke);
            DrawAALine(tex, new Vector2(64f, 92f), new Vector2(64f, 78f), stroke);
            // Helo fuselage diamond
            DrawAALine(tex, new Vector2(44f, 74f), new Vector2(84f, 74f), stroke);
            DrawAALine(tex, new Vector2(44f, 74f), new Vector2(52f, 62f), stroke);
            DrawAALine(tex, new Vector2(84f, 74f), new Vector2(76f, 62f), stroke);
            DrawAALine(tex, new Vector2(52f, 62f), new Vector2(76f, 62f), stroke);
            // Downward insertion arrow onto LZ ring
            DrawAALine(tex, new Vector2(64f, 56f), new Vector2(64f, 34f), stroke);
            DrawAALine(tex, new Vector2(64f, 34f), new Vector2(54f, 44f), stroke);
            DrawAALine(tex, new Vector2(64f, 34f), new Vector2(74f, 44f), stroke);
            DrawAALine(tex, new Vector2(36f, 26f), new Vector2(92f, 26f), 2.4f);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateConvoySpacingSprite()
        {
            const int size = 128;
            var tex = NewTex(size);

            // Road axis diagonal + 3 spaced convoy chevrons (300m intervals)
            DrawAALine(tex, new Vector2(26f, 28f), new Vector2(102f, 100f), 2.2f);
            Vector2[] centers = { new Vector2(40f, 42f), new Vector2(64f, 64f), new Vector2(88f, 86f) };
            for (int i = 0; i < centers.Length; i++)
            {
                Vector2 c = centers[i];
                DrawAADisc(tex, c.x, c.y, 6.2f);
            }
            // Lateral scatter ticks perpendicular to road
            DrawAALine(tex, new Vector2(54f, 74f), new Vector2(42f, 86f), 2.2f);
            DrawAALine(tex, new Vector2(74f, 54f), new Vector2(86f, 42f), 2.2f);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite CreateBacklightFlareSprite()
        {
            const int size = 128;
            const float stroke = 2.6f;
            var tex = NewTex(size);

            // Parachute canopy arc at top
            int steps = 20;
            Vector2 prev = Vector2.zero;
            for (int i = 0; i <= steps; i++)
            {
                float ang = Mathf.Lerp(0.15f * Mathf.PI, 0.85f * Mathf.PI, (float)i / steps);
                Vector2 pt = new Vector2(64f + Mathf.Cos(ang) * 24f, 76f + Mathf.Sin(ang) * 20f);
                if (i > 0) DrawAALine(tex, prev, pt, stroke);
                prev = pt;
            }
            // Suspension lines to glowing flare star
            DrawAALine(tex, new Vector2(43f, 85f), new Vector2(64f, 58f), 2.0f);
            DrawAALine(tex, new Vector2(85f, 85f), new Vector2(64f, 58f), 2.0f);
            DrawAADisc(tex, 64f, 56f, 6.5f);
            // Light rays fanning down
            DrawAALine(tex, new Vector2(64f, 46f), new Vector2(64f, 26f), 2.4f);
            DrawAALine(tex, new Vector2(54f, 48f), new Vector2(38f, 30f), 2.2f);
            DrawAALine(tex, new Vector2(74f, 48f), new Vector2(90f, 30f), 2.2f);

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }
    }

    internal sealed class ContextualDeckSlot
    {
        public GameObject ButtonGo;
        public System.Func<bool> IsAvailable;
    }

    internal class ModColumnAligner : MonoBehaviour
    {
        public RectTransform stopParent;
        public RectTransform attackParent;
        public RectTransform sampleButton;
        public GridLayoutGroup deckGrid;
        public readonly List<ContextualDeckSlot> ContextualSlots = new List<ContextualDeckSlot>(12);

        private RectTransform _self;
        private GridLayoutGroup _cachedAttackGrid;
        private GridLayoutGroup _cachedStopGrid;
        private float _recheckTimer;
        private float _contextCheckTimer;
        private int _settledFrames;
        private int _lastVisibleCount = -1;
        private static readonly Vector3[] WorldCornersBuf = new Vector3[4];

        private void Awake()
        {
            _self = GetComponent<RectTransform>();
        }

        private void OnEnable()
        {
            _settledFrames = 0;
            _recheckTimer = 0f;
            _contextCheckTimer = 0f;
            _lastVisibleCount = -1;
        }

        public static int CurrentVisibleRowCount { get; private set; } = 1;

        private void OnRectTransformDimensionsChange()
        {
            _settledFrames = 0;
            _recheckTimer = 0f;
        }

        private void OnDestroy()
        {
            CurrentVisibleRowCount = 1;
        }

        private bool RefreshContextualButtonVisibility(out int visibleCount)
        {
            visibleCount = 0;
            bool changed = false;

            for (int i = 0; i < ContextualSlots.Count; i++)
            {
                ContextualDeckSlot slot = ContextualSlots[i];
                if (slot == null || slot.ButtonGo == null)
                    continue;

                bool avail = slot.IsAvailable == null || slot.IsAvailable();
                if (slot.ButtonGo.activeSelf != avail)
                {
                    slot.ButtonGo.SetActive(avail);
                    changed = true;
                }
                if (avail)
                    visibleCount++;
            }

            if (visibleCount != _lastVisibleCount)
            {
                _lastVisibleCount = visibleCount;
                changed = true;
            }
            return changed;
        }

        private void LateUpdate()
        {
            if (_self == null || stopParent == null || attackParent == null || deckGrid == null)
                return;

            // Dynamically show ONLY orders valid for the currently selected unit / combination (zero greyed clutter!)
            _contextCheckTimer += Time.unscaledDeltaTime;
            bool visibilityChanged = false;
            int visibleCount = _lastVisibleCount;
            if (_lastVisibleCount < 0 || _contextCheckTimer >= 0.08f)
            {
                _contextCheckTimer = 0f;
                visibilityChanged = RefreshContextualButtonVisibility(out visibleCount);
            }

            if (!visibilityChanged && _settledFrames > 10)
            {
                _recheckTimer += Time.unscaledDeltaTime;
                if (_recheckTimer < 2.0f)
                    return;
                _recheckTimer = 0f;
            }

            if (stopParent.rect.width < 5f || attackParent.rect.width < 5f)
                return;

            if (_cachedAttackGrid == null) _cachedAttackGrid = attackParent.GetComponent<GridLayoutGroup>();
            if (_cachedStopGrid == null) _cachedStopGrid = stopParent.GetComponent<GridLayoutGroup>();

            Vector2 cellSize = (_cachedAttackGrid != null)
                ? _cachedAttackGrid.cellSize
                : (sampleButton != null && sampleButton.rect.width > 5f ? sampleButton.rect.size : new Vector2(64f, 64f));

            Vector2 spacing = (_cachedAttackGrid != null)
                ? _cachedAttackGrid.spacing
                : (_cachedStopGrid != null ? _cachedStopGrid.spacing : new Vector2(3f, 3f));

            Transform root = _self.parent;
            GetLocalRectInRoot(root, stopParent, out Vector2 stopMin, out Vector2 stopMax);
            GetLocalRectInRoot(root, attackParent, out Vector2 attackMin, out Vector2 attackMax);

            // Auto-size deck rows cleanly to exact visible button count (1 row when idle, 2-3 rows only when multi-order combos apply)
            int cols = 4;
            int rows = Mathf.Max(1, (Mathf.Max(1, visibleCount) + cols - 1) / cols);
            CurrentVisibleRowCount = rows;
            float deckWidth = attackMax.x - stopMin.x;
            float cellW = Mathf.Max(48f, (deckWidth - spacing.x * (cols - 1)) / cols);
            float rowHeight = Mathf.Round(cellSize.y * 0.72f);
            float deckHeight = rowHeight * rows + spacing.y * (rows - 1);

            deckGrid.cellSize = new Vector2(cellW, rowHeight);
            deckGrid.spacing = spacing;

            Vector3 desiredPos = new Vector3(stopMin.x, attackMax.y + spacing.y, stopParent.localPosition.z);
            Vector2 desiredSize = new Vector2(deckWidth, deckHeight);

            if (visibilityChanged
                || _settledFrames == 0
                || (_self.localPosition - desiredPos).sqrMagnitude > 0.25f
                || (_self.sizeDelta - desiredSize).sqrMagnitude > 0.25f)
            {
                _self.anchorMin = new Vector2(0.5f, 0.5f);
                _self.anchorMax = new Vector2(0.5f, 0.5f);
                _self.pivot = new Vector2(0f, 0f);
                _self.sizeDelta = desiredSize;
                _self.localPosition = desiredPos;
                LayoutRebuilder.ForceRebuildLayoutImmediate(_self);
            }

            _settledFrames++;
        }

        private static void GetLocalRectInRoot(Transform root, RectTransform target, out Vector2 min, out Vector2 max)
        {
            target.GetWorldCorners(WorldCornersBuf);
            Vector3 bl = root.InverseTransformPoint(WorldCornersBuf[0]);
            Vector3 tr = root.InverseTransformPoint(WorldCornersBuf[2]);
            min = new Vector2(Mathf.Min(bl.x, tr.x), Mathf.Min(bl.y, tr.y));
            max = new Vector2(Mathf.Max(bl.x, tr.x), Mathf.Max(bl.y, tr.y));
        }
    }

    [HarmonyPatch(typeof(CommandPanel), "OnEnable")]
    internal static class CommandPanelInjector
    {
        private const string ModColumnName = "Mod_TacticalOrdersColumn";
        private const string ModTopRowName = "Mod_TacticalOrdersTopRow";
        private const string SpotBtnName = "Mod_SpotAndPullBackButton";
        private const string ShootBtnName = "Mod_ShootAndScootButton";
        private const string OverlayBtnName = "Mod_VisionOverlayButton";
        private const string SettingsBtnName = "Mod_SettingsButton";
        private const string MaskedMoveBtnName = "Mod_MaskedMoveButton";
        private const string BoundingBtnName = "Mod_BoundingOverwatchButton";
        private const string ResupplyBtnName = "Mod_ResupplyReturnButton";
        private const string TotSyncBtnName = "Mod_TotSyncButton";
        private const string AirAssaultBtnName = "Mod_AirAssaultButton";
        private const string ConvoyBtnName = "Mod_ConvoySpacingButton";
        private const string BacklightBtnName = "Mod_BacklightSnapButton";

        private enum eModBtnKind
        {
            SpotAndPullBack,
            ShootAndScoot,
            VisionOverlay,
            ModSettings,
            MaskedMove,
            BoundingOverwatch,
            ResupplyReturn,
            TotSync,
            AirAssault,
            ConvoySpacing,
            BacklightSnap
        }

        private static void Postfix(CommandPanel __instance)
        {
            if (__instance == null || __instance.attackCmdButton == null || __instance.reverseCmdButton == null || __instance.stopCmdButton == null)
                return;

            _ = SpotAndPullBackUserAction.instance;
            _ = ShootAndScootUserAction.instance;
            _ = MaskedMoveUserAction.instance;
            _ = BoundingOverwatchUserAction.instance;
            _ = AirAssaultUserAction.instance;
            _ = TacticalVisionOverlay.EnsureInstance();
            _ = TacticalTimeController.EnsureInstance();
            _ = FireAndDisplaceManager.EnsureInstance();
            _ = AaAmbushController.EnsureInstance();
            _ = EnemyThreatInspector.EnsureInstance();
            _ = TacticalThreatGridView.EnsureInstance();
            _ = RefitRotationManager.EnsureInstance();
            _ = AcousticBearingTracker.EnsureInstance();
            _ = TotSyncManager.EnsureInstance();
            _ = BoundingOverwatchCoordinator.EnsureInstance();
            _ = AirAssaultManager.EnsureInstance();

            if (__instance.retreatModCmdButton != null
                && __instance.retreatModCmdButton.GetComponent<RetreatButtonRightClickBridge>() == null)
            {
                __instance.retreatModCmdButton.gameObject.AddComponent<RetreatButtonRightClickBridge>();
            }

            if (__instance.unloadCmdButton != null
                && __instance.unloadCmdButton.GetComponent<UnloadButtonRightClickBridge>() == null)
            {
                __instance.unloadCmdButton.gameObject.AddComponent<UnloadButtonRightClickBridge>();
            }

            if (__instance.deploy_unloadCmdButton != null
                && __instance.deploy_unloadCmdButton.GetComponent<UnloadButtonRightClickBridge>() == null)
            {
                __instance.deploy_unloadCmdButton.gameObject.AddComponent<UnloadButtonRightClickBridge>();
            }

            var rootCanvas = __instance.GetComponentInParent<Canvas>();
            if (rootCanvas != null)
            {
                TacticalCrisisAlertsHUD.AttachToHudCanvas(rootCanvas.rootCanvas.transform);
            }
            else
            {
                _ = TacticalCrisisAlertsHUD.EnsureInstance();
            }

            RectTransform stopParent = __instance.stopCmdButton.transform.parent as RectTransform;
            RectTransform attackParent = __instance.attackCmdButton.transform.parent as RectTransform;
            if (stopParent == null || attackParent == null)
                return;

            Transform panelRoot = stopParent.parent != null ? stopParent.parent : attackParent.parent;
            if (panelRoot == null)
                return;

            // Avoid duplicate creation across OnEnable cycles
            if (panelRoot.Find(ModColumnName) != null)
                return;

            try
            {
                Canvas.ForceUpdateCanvases();

                // Determine exact cell size and spacing from the vanilla GridLayoutGroup
                Vector2 cellSize = new Vector2(64f, 64f);
                Vector2 spacing = new Vector2(3f, 3f);

                var attackGrid = attackParent.GetComponent<GridLayoutGroup>();
                var stopGrid = stopParent.GetComponent<GridLayoutGroup>();
                if (attackGrid != null)
                {
                    cellSize = attackGrid.cellSize;
                    spacing = attackGrid.spacing;
                }
                else if (stopGrid != null)
                {
                    cellSize = stopGrid.cellSize;
                    spacing = stopGrid.spacing;
                }
                else if (__instance.attackCmdButton.transform is RectTransform art && art.rect.width > 10f)
                {
                    cellSize = art.rect.size;
                }

                // Build a single clean 4x2 Tactical Orders Deck stacked directly ABOVE the vanilla
                // Stop ('X') + 3x3 Command Panel (4 columns wide, 2 rows tall) so it NEVER extends
                // left into NEW TF IN or behind the central unit card bar at any aspect ratio!
                var deckObj = new GameObject(ModColumnName, typeof(RectTransform));
                deckObj.layer = 5; // UI layer so CursorData.isOverUI blocks SelectionUserAction click-through
                var deckBlocker = deckObj.AddComponent<Image>();
                deckBlocker.color = new Color(0f, 0f, 0f, 0f);
                deckBlocker.raycastTarget = true;

                var deckRect = deckObj.GetComponent<RectTransform>();
                deckRect.SetParent(panelRoot, false);
                var deckLayoutElem = deckObj.AddComponent<LayoutElement>();
                deckLayoutElem.ignoreLayout = true;

                var deckGrid = deckObj.AddComponent<GridLayoutGroup>();
                deckGrid.cellSize = new Vector2(cellSize.x, Mathf.Round(cellSize.y * 0.72f));
                deckGrid.spacing = spacing;
                deckGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                deckGrid.constraintCount = 4;
                deckGrid.startCorner = GridLayoutGroup.Corner.LowerLeft;
                deckGrid.startAxis = GridLayoutGroup.Axis.Horizontal;
                deckGrid.childAlignment = TextAnchor.LowerLeft;

                var aligner = deckObj.AddComponent<ModColumnAligner>();
                aligner.stopParent = stopParent;
                aligner.attackParent = attackParent;
                aligner.sampleButton = __instance.attackCmdButton.GetComponent<RectTransform>();
                aligner.deckGrid = deckGrid;

                // Always-available compact utility strip (bottom row when nothing selected = just 1 row!)
                var settingsBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    SettingsBtnName,
                    TacticalIconFactory.GetSettingsGearSprite(),
                    "Mod Settings & Keybinds [F8]\nOpen Visuals, Tactical Feature Toggles, and Live Rebindable Keybinds.",
                    eModBtnKind.ModSettings);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = settingsBtn.gameObject, IsAvailable = null });

                var overlayBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    OverlayBtnName,
                    TacticalIconFactory.GetVisionOverlaySprite(),
                    "Tactical Vision & Threat Map [U]\nLeft-Click: Cycle Mode (Off -> Blind Spots -> Kill-Zones -> Combined)\nRight-Click (or Shift+U): Customize Line Width, Brightness & Style",
                    eModBtnKind.VisionOverlay);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = overlayBtn.gameObject, IsAvailable = null });

                var backlightBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    BacklightBtnName,
                    TacticalIconFactory.GetBacklightFlareSprite(),
                    "Backlight Flare Aim-Snap [M]\nToggle friendly-safe Illumination flare aim-snap behind spotted enemies (or hold Alt while aiming flares).",
                    eModBtnKind.BacklightSnap);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = backlightBtn.gameObject, IsAvailable = null });

                // Contextual Unit-Specific Orders — shown ONLY when valid for the selected unit / combination!
                var spotBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    SpotBtnName,
                    TacticalIconFactory.GetSpotPullBackSprite(),
                    "Spot & Pull Back [G]\nLeft-Click: Advance until enemy spotted, then reverse outside range.\nRight-Click (or J): Plot Covered / Dead-Ground Masked Route.",
                    eModBtnKind.SpotAndPullBack);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = spotBtn.gameObject, IsAvailable = () => spotBtn.IsValid() });

                var maskedBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    MaskedMoveBtnName,
                    TacticalIconFactory.GetMaskedMoveSprite(),
                    "Masked Move [J]\nPlots a 3-5 waypoint dead-ground & forest route around spotted enemy kill-zones.\nHold Alt at click for Attack-Move posture.",
                    eModBtnKind.MaskedMove);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = maskedBtn.gameObject, IsAvailable = () => maskedBtn.IsValid() });

                var shootBtn = CreateModButton(
                    __instance.attackCmdButton,
                    deckRect,
                    ShootBtnName,
                    TacticalIconFactory.GetShootScootSprite(),
                    "Shoot & Scoot / Fire & Displace / AA Ambush [Y]\nContextual order: Shoot & Scoot (combat), Fire & Displace (artillery), or 78% WEZ AA Ambush (dedicated AA).",
                    eModBtnKind.ShootAndScoot);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = shootBtn.gameObject, IsAvailable = () => shootBtn.IsValid() });

                var airAssaultBtn = CreateModButton(
                    __instance.attackCmdButton,
                    deckRect,
                    AirAssaultBtnName,
                    TacticalIconFactory.GetAirAssaultSprite(),
                    "NOE Air-Assault & Hot-LZ Insertion [N]\nPlots treetop NOE ingress around AA to a defilade LZ, auto-unloads troops onto objective, and masks helo egress.",
                    eModBtnKind.AirAssault);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = airAssaultBtn.gameObject, IsAvailable = () => AirAssaultManager.CanActivateForCurrentSelection() });

                var boundingBtn = CreateModButton(
                    __instance.attackCmdButton,
                    deckRect,
                    BoundingBtnName,
                    TacticalIconFactory.GetBoundingOverwatchSprite(),
                    "Bounding Overwatch [H] (2+ Combat Units)\nSplits selected platoons into Overwatch & Bounding elements that leapfrog crest-to-crest with verified 3D LOS.",
                    eModBtnKind.BoundingOverwatch);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = boundingBtn.gameObject, IsAvailable = () => BoundingOverwatchCoordinator.CanActivateForCurrentSelection() });

                var convoyBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    ConvoyBtnName,
                    TacticalIconFactory.GetConvoySpacingSprite(),
                    "300m Road-March Convoy & Scatter [;] (2+ Ground Units)\nMaintains 300m column spacing along roads and auto-scatters +/-135m laterally if taking actual fire.",
                    eModBtnKind.ConvoySpacing);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = convoyBtn.gameObject, IsAvailable = () => ConvoySpacingManager.CanActivateForCurrentSelection() });

                var resupplyBtn = CreateModButton(
                    __instance.reverseCmdButton,
                    deckRect,
                    ResupplyBtnName,
                    TacticalIconFactory.GetResupplyReturnSprite(),
                    "Resupply & Return [K]\nSaves frontline post, safely disengages to nearest active on-map RefitZone, and pops a 1-click Return Pill when refitted.",
                    eModBtnKind.ResupplyReturn);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = resupplyBtn.gameObject, IsAvailable = () => resupplyBtn.IsValid() });

                var totBtn = CreateModButton(
                    __instance.attackCmdButton,
                    deckRect,
                    TotSyncBtnName,
                    TacticalIconFactory.GetTotSyncSprite(),
                    "Time-on-Target (TOT) Assault Sync [L]\nArms TOT synchronization for your next Attack-Move, Shoot & Scoot, or Masked Move to hit Smoke bloom or cross HE Blast Safe Line.",
                    eModBtnKind.TotSync);
                aligner.ContextualSlots.Add(new ContextualDeckSlot { ButtonGo = totBtn.gameObject, IsAvailable = () => totBtn.IsValid() || TotSyncManager.EnsureInstance().IsTotArmed });

                LayoutRebuilder.ForceRebuildLayoutImmediate(deckRect);

                Plugin.Log.LogInfo($"Injected Dynamic Contextual Tactical Orders Deck ({aligner.ContextualSlots.Count} orders, auto-reflow) above Command Panel (cellSize={cellSize}, spacing={spacing}).");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Failed to inject buttons into CommandPanel: {ex}");
            }
        }

        private static CommandButtonController CreateModButton(
            CommandButtonController template,
            Transform parent,
            string objName,
            Sprite iconSprite,
            string tooltipText,
            eModBtnKind kind)
        {
            var inactiveHolder = new GameObject("Mod_TempInactiveHolder");
            inactiveHolder.SetActive(false);

            GameObject clone = Object.Instantiate(template.gameObject, inactiveHolder.transform);
            clone.name = objName;

            var markers = clone.GetComponentsInChildren<birdseye.UIFocusMarker>(true);
            for (int i = 0; i < markers.Length; i++)
            {
                Object.DestroyImmediate(markers[i]);
            }

            var oldCtrl = clone.GetComponent<CommandButtonController>();
            Button btnRef = oldCtrl.button;
            Image iconRef = oldCtrl.icon;
            Image ctxIconRef = oldCtrl.contextIcon;
            Object.DestroyImmediate(oldCtrl);

            CommandButtonController newCtrl;
            switch (kind)
            {
                case eModBtnKind.ShootAndScoot:
                    newCtrl = clone.AddComponent<ShootAndScootButtonController>();
                    break;
                case eModBtnKind.VisionOverlay:
                    newCtrl = clone.AddComponent<VisionOverlayButtonController>();
                    break;
                case eModBtnKind.ModSettings:
                    newCtrl = clone.AddComponent<ModSettingsButtonController>();
                    break;
                case eModBtnKind.MaskedMove:
                    newCtrl = clone.AddComponent<MaskedMoveButtonController>();
                    break;
                case eModBtnKind.BoundingOverwatch:
                    newCtrl = clone.AddComponent<BoundingOverwatchButtonController>();
                    break;
                case eModBtnKind.ResupplyReturn:
                    newCtrl = clone.AddComponent<ResupplyReturnButtonController>();
                    break;
                case eModBtnKind.TotSync:
                    newCtrl = clone.AddComponent<TotSyncButtonController>();
                    break;
                case eModBtnKind.AirAssault:
                    newCtrl = clone.AddComponent<AirAssaultButtonController>();
                    break;
                case eModBtnKind.ConvoySpacing:
                    newCtrl = clone.AddComponent<ConvoySpacingButtonController>();
                    break;
                case eModBtnKind.BacklightSnap:
                    newCtrl = clone.AddComponent<BacklightSnapButtonController>();
                    break;
                default:
                    newCtrl = clone.AddComponent<SpotAndPullBackButtonController>();
                    break;
            }

            newCtrl.button = btnRef;
            newCtrl.icon = iconRef;
            newCtrl.contextIcon = ctxIconRef;
            newCtrl.hotkeyType = CommandButtonController.eCmdButton.None;

            if (iconRef != null && iconSprite != null)
            {
                iconRef.sprite = iconSprite;
                iconRef.preserveAspect = true;
                iconRef.color = new Color32(238, 183, 92, 255);
            }

            // Guarantee every Graphic/Transform in the cloned button stays on UI layer (5) and
            // is NEVER tagged "UI_DontBlock", so CursorData.isOverUI stays true and clicking a
            // mod button never passes through to SelectionUserAction.ProcessEmptyClick().
            var allTransforms = clone.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allTransforms.Length; i++)
            {
                GameObject go = allTransforms[i].gameObject;
                go.layer = 5;
                if (go.CompareTag("UI_DontBlock"))
                    go.tag = "Untagged";
            }
            if (btnRef != null && btnRef.targetGraphic != null)
            {
                btnRef.targetGraphic.raycastTarget = true;
            }

            if (btnRef != null)
            {
                // Prevent Unity's EventSystem from keeping the button in 'Selected' UI state after clicking
                var nav = btnRef.navigation;
                nav.mode = Navigation.Mode.None;
                btnRef.navigation = nav;

                btnRef.onClick = new Button.ButtonClickedEvent();
                switch (kind)
                {
                    case eModBtnKind.ShootAndScoot:
                        btnRef.onClick.AddListener(() =>
                        {
                            if (FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery())
                            {
                                FireAndDisplaceManager.ToggleForCurrentSelection();
                            }
                            else if (AaAmbushController.IsCurrentSelectionPureDedicatedAa())
                            {
                                AaAmbushController.ToggleForCurrentSelection();
                            }
                            else if (InputStateController.active != null && ShootAndScootUserAction.instance != null)
                            {
                                InputStateController.active.PushCUA(ShootAndScootUserAction.instance);
                            }
                        });
                        break;
                    case eModBtnKind.VisionOverlay:
                        btnRef.onClick.AddListener(() =>
                        {
                            TacticalVisionOverlay.EnsureInstance().CycleMode();
                        });
                        break;
                    case eModBtnKind.ModSettings:
                        btnRef.onClick.AddListener(() =>
                        {
                            TacticalVisionOverlay.EnsureInstance().ToggleOptionsPanel();
                        });
                        break;
                    case eModBtnKind.MaskedMove:
                        btnRef.onClick.AddListener(() =>
                        {
                            if (InputStateController.active != null && MaskedMoveUserAction.instance != null)
                                InputStateController.active.PushCUA(MaskedMoveUserAction.instance);
                        });
                        break;
                    case eModBtnKind.BoundingOverwatch:
                        btnRef.onClick.AddListener(() =>
                        {
                            if (BoundingOverwatchCoordinator.CanActivateForCurrentSelection()
                                && InputStateController.active != null
                                && BoundingOverwatchUserAction.instance != null)
                            {
                                InputStateController.active.PushCUA(BoundingOverwatchUserAction.instance);
                            }
                        });
                        break;
                    case eModBtnKind.ResupplyReturn:
                        btnRef.onClick.AddListener(() =>
                        {
                            RefitRotationManager.EnsureInstance().TriggerForCurrentSelection(bypassTrenchConfirm: false);
                        });
                        break;
                    case eModBtnKind.TotSync:
                        btnRef.onClick.AddListener(() =>
                        {
                            var tot = TotSyncManager.EnsureInstance();
                            tot.IsTotArmed = !tot.IsTotArmed;
                        });
                        break;
                    case eModBtnKind.AirAssault:
                        btnRef.onClick.AddListener(() =>
                        {
                            AirAssaultManager.EnsureInstance().TryBeginPlottingForCurrentSelection();
                        });
                        break;
                    case eModBtnKind.ConvoySpacing:
                        btnRef.onClick.AddListener(() =>
                        {
                            ConvoySpacingManager.EnsureInstance().ToggleConvoyForCurrentSelection();
                        });
                        break;
                    case eModBtnKind.BacklightSnap:
                        btnRef.onClick.AddListener(() =>
                        {
                            var dir = NightIllumDirector.EnsureInstance();
                            dir.BacklightSnapEnabled = !dir.BacklightSnapEnabled;
                            KeyCode k = Plugin.BacklightSnapHotkey != null ? Plugin.BacklightSnapHotkey.Value : KeyCode.M;
                            dir.ShowToast(
                                dir.BacklightSnapEnabled
                                    ? $"<color=#FFD27D><b>☀ BACKLIGHT FLARE SNAP [{k}]: ON</b></color>"
                                    : $"<color=#CFD6E0><b>☀ BACKLIGHT FLARE SNAP [{k}]: OFF (Hold ALT to Snap)</b></color>",
                                2.4f);
                        });
                        break;
                    default:
                        btnRef.onClick.AddListener(() =>
                        {
                            if (InputStateController.active != null && SpotAndPullBackUserAction.instance != null)
                                InputStateController.active.PushCUA(SpotAndPullBackUserAction.instance);
                        });
                        break;
                }
            }

            var tooltipCaller = clone.GetComponent<CmdButtonTooltipCaller>();
            if (tooltipCaller != null)
            {
                tooltipCaller.cmdButt = newCtrl;
                tooltipCaller.text = tooltipText;
            }

            var l10n = clone.GetComponent<birdseye.Localization.L10NTooltipReplacer>();
            if (l10n != null)
            {
                Object.DestroyImmediate(l10n);
            }

            clone.transform.SetParent(parent, false);
            Object.Destroy(inactiveHolder);

            return newCtrl;
        }
    }

    /// <summary>
    /// Attaches a Right-Click bridge onto the vanilla UnloadButtonController so Right-Clicking the Unload HUD button
    /// enters Feature 1.1 NOE Air-Assault LZ plotting mode (N) without triggering Left-Click instant unload-in-place.
    /// </summary>
    internal sealed class UnloadButtonRightClickBridge : MonoBehaviour, IPointerClickHandler
    {
        private CommandButtonController _btnCtrl;

        private void Awake()
        {
            _btnCtrl = GetComponent<CommandButtonController>();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null
                && eventData.button == PointerEventData.InputButton.Right
                && TacticalEventBus.IsTacticalGameplayInputAllowed())
            {
                AirAssaultManager.EnsureInstance().TryBeginPlottingForCurrentSelection();
            }
        }

        private void LateUpdate()
        {
            if (_btnCtrl == null)
                _btnCtrl = GetComponent<CommandButtonController>();

            if (_btnCtrl != null
                && _btnCtrl.contextIcon != null
                && AirAssaultUserAction.PeekInstance != null
                && AirAssaultUserAction.PeekInstance.hasContext)
            {
                _btnCtrl.contextIcon.enabled = _btnCtrl.IsVisible();
            }
        }
    }

    [HarmonyPatch(typeof(CommandButtonController), "OnEnable")]
    internal static class UnloadButtonRightClickPatch
    {
        private static void Postfix(CommandButtonController __instance)
        {
            if (!(__instance is UnloadButtonController))
                return;

            if (__instance.GetComponent<UnloadButtonRightClickBridge>() == null)
            {
                __instance.gameObject.AddComponent<UnloadButtonRightClickBridge>();
            }
        }
    }
}
