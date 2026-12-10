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
        private const string ShootScootTooltip =
            "Shoot & Scoot\nAdvance to attack once (one volley), then reverse outside enemy range.\nRight-Click or Alt+Y (2+ units): Bounding Overwatch Leapfrog.";
        private const string ArtyDisplaceOnTooltip =
            "Fire & Displace: ON\nAutomatically displaces 250-320m around battery anchor after each completed salvo (skips if another order is Shift-queued).";
        private const string ArtyDisplaceOffTooltip =
            "Fire & Displace: OFF\nClick or press hotkey to enable automatic post-salvo counter-battery displacement for selected artillery.";

        private CmdButtonTooltipCaller _tooltipCaller;
        private bool _lastWasArtyMode;
        private bool _lastArtyEnabled;
        private bool _initializedVisualMode;

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null
                && eventData.button == PointerEventData.InputButton.Right
                && IsValid()
                && !FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery()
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
            bool artyMode = FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery();
            bool artyEnabled = artyMode && FireAndDisplaceManager.IsAnySelectedBatteryEnabled();

            if (!force && _initializedVisualMode && artyMode == _lastWasArtyMode && artyEnabled == _lastArtyEnabled)
                return;

            _initializedVisualMode = true;
            _lastWasArtyMode = artyMode;
            _lastArtyEnabled = artyEnabled;

            if (icon != null)
            {
                icon.sprite = artyMode
                    ? TacticalIconFactory.GetFireAndDisplaceSprite()
                    : TacticalIconFactory.GetShootScootSprite();
            }

            if (_tooltipCaller == null)
                _tooltipCaller = GetComponent<CmdButtonTooltipCaller>();

            if (_tooltipCaller != null)
            {
                _tooltipCaller.text = artyMode
                    ? (artyEnabled ? ArtyDisplaceOnTooltip : ArtyDisplaceOffTooltip)
                    : ShootScootTooltip;
            }
        }

        protected override bool IsValidPlatoon(PlatoonCore plt)
        {
            if (plt.isNotNull() && !plt.parameters.isStatic && !plt.parameters.isSupply)
            {
                if (FireAndDisplaceManager.IsPureIndirectArtilleryPlatoon(plt))
                    return true;

                if (!plt.parameters.isHeavyArtillery)
                    return plt.weapons.weaponSystems.Count != 0;
            }
            return false;
        }

        protected override bool IsInContext()
        {
            if (FireAndDisplaceManager.IsCurrentSelectionPureIndirectArtillery())
                return FireAndDisplaceManager.IsAnySelectedBatteryEnabled();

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
        private static Sprite _visionOverlaySprite;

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

        public static Sprite GetVisionOverlaySprite()
        {
            if (_visionOverlaySprite == null)
                _visionOverlaySprite = CreateVisionOverlaySprite();
            return _visionOverlaySprite;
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
    }

    internal class ModColumnAligner : MonoBehaviour
    {
        public RectTransform stopParent;
        public RectTransform attackParent;
        public RectTransform sampleButton;
        public GridLayoutGroup modGrid;

        private RectTransform _self;
        private Canvas _rootCanvas;
        private GridLayoutGroup _cachedAttackGrid;
        private GridLayoutGroup _cachedStopGrid;
        private readonly List<Button> _reusableButtons = new List<Button>(64);
        private float _recheckTimer;
        private int _settledFrames;
        private static readonly Vector3[] WorldCornersBuf = new Vector3[4];

        private void Awake()
        {
            _self = GetComponent<RectTransform>();
        }

        private void OnEnable()
        {
            _settledFrames = 0;
            _recheckTimer = 0f;
        }

        private void OnRectTransformDimensionsChange()
        {
            _settledFrames = 0;
            _recheckTimer = 0f;
        }

        private void LateUpdate()
        {
            if (_self == null || stopParent == null || attackParent == null)
                return;

            if (_settledFrames > 10)
            {
                _recheckTimer += Time.unscaledDeltaTime;
                if (_recheckTimer < 2.0f)
                    return;
                _recheckTimer = 0f;
            }

            if (stopParent.rect.width < 5f || attackParent.rect.width < 5f)
                return;

            if ((object)_cachedAttackGrid == null) _cachedAttackGrid = attackParent.GetComponent<GridLayoutGroup>();
            if ((object)_cachedStopGrid == null) _cachedStopGrid = stopParent.GetComponent<GridLayoutGroup>();

            Vector2 cellSize = ((object)_cachedAttackGrid != null)
                ? _cachedAttackGrid.cellSize
                : (sampleButton != null && sampleButton.rect.width > 5f ? sampleButton.rect.size : new Vector2(64f, 64f));

            Vector2 spacing = ((object)_cachedAttackGrid != null)
                ? _cachedAttackGrid.spacing
                : ((object)_cachedStopGrid != null ? _cachedStopGrid.spacing : new Vector2(3f, 3f));

            if (modGrid != null)
            {
                modGrid.cellSize = cellSize;
                modGrid.spacing = spacing;
            }

            Transform root = _self.parent;
            GetLocalRectInRoot(root, stopParent, out Vector2 stopMin, out Vector2 stopMax);
            GetLocalRectInRoot(root, attackParent, out Vector2 attackMin, out Vector2 attackMax);

            float gapX = attackMin.x - stopMax.x;
            if (gapX < 1f || gapX > 40f)
                gapX = spacing.x;

            float targetWidth = cellSize.x;
            float attackHeight = attackMax.y - attackMin.y;
            float stopHeight = stopMax.y - stopMin.y;
            float targetHeight = attackHeight > 10f ? attackHeight : stopHeight;
            float anchorLeftX = stopMin.x;

            if ((object)_rootCanvas == null)
            {
                var c = _self.GetComponentInParent<Canvas>();
                if ((object)c != null) _rootCanvas = c.rootCanvas;
            }
            if ((object)_rootCanvas != null)
            {
                float scanLeftLimit = stopMin.x - (targetWidth + gapX) * 2.4f;
                _reusableButtons.Clear();
                _rootCanvas.GetComponentsInChildren(false, _reusableButtons);
                for (int pass = 0; pass < 2; pass++)
                {
                    bool shiftedThisPass = false;
                    for (int i = 0; i < _reusableButtons.Count; i++)
                    {
                        Button b = _reusableButtons[i];
                        if ((object)b == null || !b.gameObject.activeInHierarchy)
                            continue;
                        Transform bt = b.transform;
                        if (bt.IsChildOf(_self) || bt.IsChildOf(stopParent) || bt.IsChildOf(attackParent))
                            continue;

                        RectTransform brt = bt as RectTransform;
                        if ((object)brt == null || brt.rect.width < 10f || brt.rect.height < 10f)
                            continue;

                        GetLocalRectInRoot(root, brt, out Vector2 bMin, out Vector2 bMax);
                        bool overlapsY = bMax.y > (attackMin.y + 8f) && bMin.y < (attackMax.y - 8f);
                        if (!overlapsY)
                            continue;

                        if (bMax.x > (anchorLeftX - gapX - targetWidth + 4f) && bMin.x < (anchorLeftX + 4f) && bMin.x > scanLeftLimit)
                        {
                            if (bMin.x < anchorLeftX)
                            {
                                anchorLeftX = bMin.x;
                                shiftedThisPass = true;
                            }
                        }
                    }
                    if (!shiftedThisPass)
                        break;
                }
            }

            float targetMaxX = anchorLeftX - gapX;
            float targetMinX = targetMaxX - targetWidth;
            float targetMinY = attackMin.y;

            Vector3 desiredPos = new Vector3(targetMinX, targetMinY, stopParent.localPosition.z);
            Vector2 desiredSize = new Vector2(targetWidth, targetHeight);

            bool posOrSizeDirty = (_self.localPosition - desiredPos).sqrMagnitude > 0.25f
                               || (_self.sizeDelta - desiredSize).sqrMagnitude > 0.25f;

            if (_settledFrames == 0 || posOrSizeDirty)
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
        private const string SpotBtnName = "Mod_SpotAndPullBackButton";
        private const string ShootBtnName = "Mod_ShootAndScootButton";
        private const string OverlayBtnName = "Mod_VisionOverlayButton";

        private enum eModBtnKind
        {
            SpotAndPullBack,
            ShootAndScoot,
            VisionOverlay
        }

        private static void Postfix(CommandPanel __instance)
        {
            if (__instance == null || __instance.attackCmdButton == null || __instance.reverseCmdButton == null || __instance.stopCmdButton == null)
                return;

            _ = SpotAndPullBackUserAction.instance;
            _ = ShootAndScootUserAction.instance;
            _ = MaskedMoveUserAction.instance;
            _ = BoundingOverwatchUserAction.instance;
            _ = TacticalVisionOverlay.EnsureInstance();
            _ = TacticalTimeController.EnsureInstance();
            _ = FireAndDisplaceManager.EnsureInstance();
            _ = EnemyThreatInspector.EnsureInstance();
            _ = TacticalThreatGridView.EnsureInstance();
            _ = RefitRotationManager.EnsureInstance();
            _ = AcousticBearingTracker.EnsureInstance();
            _ = TotSyncManager.EnsureInstance();
            _ = BoundingOverwatchCoordinator.EnsureInstance();

            if (__instance.retreatModCmdButton != null
                && __instance.retreatModCmdButton.GetComponent<RetreatButtonRightClickBridge>() == null)
            {
                __instance.retreatModCmdButton.gameObject.AddComponent<RetreatButtonRightClickBridge>();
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

                float colStep = cellSize.x + spacing.x;

                // Create a dedicated 1-column container immediately to the LEFT of stopParent (the Stop 'X' column),
                // copying stopParent's exact vertical anchors, pivot, sizeDelta, and Y position so it aligns
                // row-for-row with both the Stop column and the 3x3 main grid without touching either vanilla container!
                var colObj = new GameObject(ModColumnName, typeof(RectTransform));
                var colRect = colObj.GetComponent<RectTransform>();
                colRect.SetParent(panelRoot, false);

                colRect.anchorMin = stopParent.anchorMin;
                colRect.anchorMax = stopParent.anchorMax;
                colRect.pivot = stopParent.pivot;
                colRect.localScale = stopParent.localScale;
                colRect.localRotation = stopParent.localRotation;

                if (Mathf.Approximately(stopParent.anchorMin.x, stopParent.anchorMax.x))
                {
                    colRect.sizeDelta = new Vector2(cellSize.x, stopParent.sizeDelta.y);
                    // Place 1 column step to the left of stopParent's left edge
                    float stopLeftX = stopParent.anchoredPosition.x - stopParent.pivot.x * stopParent.sizeDelta.x;
                    float targetLeftX = stopLeftX - colStep;
                    colRect.anchoredPosition = new Vector2(
                        targetLeftX + colRect.pivot.x * colRect.sizeDelta.x,
                        stopParent.anchoredPosition.y);
                }
                else
                {
                    colRect.offsetMin = new Vector2(stopParent.offsetMin.x - colStep, stopParent.offsetMin.y);
                    colRect.offsetMax = new Vector2(stopParent.offsetMin.x - spacing.x, stopParent.offsetMax.y);
                }

                // Ignore parent LayoutGroup if panelRoot uses one, so vanilla columns never shift
                var layoutElem = colObj.AddComponent<LayoutElement>();
                layoutElem.ignoreLayout = true;

                var modGrid = colObj.AddComponent<GridLayoutGroup>();
                modGrid.cellSize = cellSize;
                modGrid.spacing = spacing;
                if (stopGrid != null)
                {
                    modGrid.padding = new RectOffset(stopGrid.padding.left, stopGrid.padding.right, stopGrid.padding.top, stopGrid.padding.bottom);
                }
                modGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                modGrid.constraintCount = 1;
                modGrid.startCorner = GridLayoutGroup.Corner.LowerLeft;
                modGrid.startAxis = GridLayoutGroup.Axis.Vertical;
                modGrid.childAlignment = TextAnchor.LowerCenter;

                CreateModButton(
                    __instance.reverseCmdButton,
                    colRect,
                    SpotBtnName,
                    TacticalIconFactory.GetSpotPullBackSprite(),
                    "Spot & Pull Back / Masked Move\nLeft-Click: Advance until enemy spotted, then reverse outside range.\nRight-Click (or J): Plot Covered / Dead-Ground Masked Route.",
                    eModBtnKind.SpotAndPullBack);

                CreateModButton(
                    __instance.attackCmdButton,
                    colRect,
                    ShootBtnName,
                    TacticalIconFactory.GetShootScootSprite(),
                    "Shoot & Scoot\nAdvance to attack once (one volley), then reverse outside enemy range.",
                    eModBtnKind.ShootAndScoot);

                CreateModButton(
                    __instance.reverseCmdButton,
                    colRect,
                    OverlayBtnName,
                    TacticalIconFactory.GetVisionOverlaySprite(),
                    "Tactical Vision & Threat Map\nLeft-Click: Cycle Mode (Off -> Blind Spots -> Kill-Zones -> Combined)\nRight-Click (or Shift+U): Customize Line Width, Brightness & Style",
                    eModBtnKind.VisionOverlay);

                var aligner = colObj.AddComponent<ModColumnAligner>();
                aligner.stopParent = stopParent;
                aligner.attackParent = attackParent;
                aligner.sampleButton = __instance.attackCmdButton.GetComponent<RectTransform>();
                aligner.modGrid = modGrid;

                LayoutRebuilder.ForceRebuildLayoutImmediate(colRect);

                Plugin.Log.LogInfo($"Injected 1x3 Tactical Orders column left of Stop column (cellSize={cellSize}, spacing={spacing}).");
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
                iconRef.color = new Color32(238, 183, 92, 255);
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
}
