using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using birdseye.Regiments;
using birdseye.Regiments.GUI.PlayerGUI.Command;
using birdseye.Regiments.Platoons;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 2B: Raycast-blocking uGUI Crisis & Flank Alert Pills parented inside the MainUI Canvas.
    /// - Left-Click (or press ` Backquote): Centers tactical camera on the crisis platoon and selects it
    ///   (Shift + Left-Click centers camera without changing current unit selection).
    /// - Right-Click: Dismisses the pill immediately.
    /// - Respects ToggleGUIUserAction (I key) automatically because it lives inside the MainUI Canvas hierarchy.
    /// </summary>
    internal class TacticalCrisisAlertsHUD : MonoBehaviour
    {
        private const int MaxVisiblePills = 3;
        private const float PillLifetimeSeconds = 7.5f;
        private const float PerPlatoonCooldownSeconds = 15.0f;

        private struct CrisisCooldownKey : System.IEquatable<CrisisCooldownKey>
        {
            public int platoonId;
            public int categoryGroup;

            public bool Equals(CrisisCooldownKey other) => platoonId == other.platoonId && categoryGroup == other.categoryGroup;
            public override bool Equals(object obj) => obj is CrisisCooldownKey other && Equals(other);
            public override int GetHashCode() => (platoonId * 397) ^ categoryGroup;
        }

        private sealed class ActiveAlertRecord
        {
            public PlatoonCore platoon;
            public Vector3 fallbackPos;
            public eTacticalCrisisKind kind;
            public string text;
            public float spawnUnscaledTime;
        }

        private sealed class PillSlotUI
        {
            public GameObject rootGo;
            public RectTransform rect;
            public CanvasGroup canvasGroup;
            public Image bgImage;
            public Image accentBar;
            public TextMeshProUGUI labelTmp;
            public Text fallbackText;
            public int boundSlotIndex;
        }

        private static TacticalCrisisAlertsHUD _instance;

        private readonly List<ActiveAlertRecord> _activeAlerts = new List<ActiveAlertRecord>(MaxVisiblePills + 1);
        private readonly Dictionary<CrisisCooldownKey, float> _cooldowns = new Dictionary<CrisisCooldownKey, float>(64);
        private readonly PillSlotUI[] _slots = new PillSlotUI[MaxVisiblePills];

        private RectTransform _containerRect;
        private TMP_FontAsset _cachedTmpFont;
        private Font _cachedBuiltinFont;
        private float _refitPollTimer;
        private PlatoonCore _latestCrisisPlatoon;
        private Vector3 _latestCrisisPos;
        private bool _hasLatestCrisis;

        public static TacticalCrisisAlertsHUD EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_TacticalCrisisAlertsHUD");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TacticalCrisisAlertsHUD>();
            }
            return _instance;
        }

        public static void AttachToHudCanvas(Transform hudCanvasTransform)
        {
            EnsureInstance().EnsureBuiltUnderCanvas(hudCanvasTransform);
        }

        private void Awake()
        {
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.PlayerCrisisTriggered += OnPlayerCrisisTriggered;
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
            TacticalEventBus.PlatoonRemoved += OnPlatoonRemoved;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.PlayerCrisisTriggered -= OnPlayerCrisisTriggered;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            TacticalEventBus.PlatoonRemoved -= OnPlatoonRemoved;
        }

        private void OnBattleSceneUnloading()
        {
            _activeAlerts.Clear();
            _cooldowns.Clear();
            _latestCrisisPlatoon = null;
            _hasLatestCrisis = false;
            _containerRect = null;
        }

        private void OnPlatoonRemoved(PlatoonCore plt, PlatoonDeathEventData pded)
        {
            // Keep active UnitLost alert clickable via fallbackPos even if entire platoon just died!
        }

        private void EnsureBuiltUnderCanvas(Transform canvasRoot)
        {
            if (canvasRoot == null)
                return;

            if (_containerRect != null && _containerRect.gameObject != null && _containerRect.transform.IsChildOf(canvasRoot))
                return;

            Transform existing = canvasRoot.Find("Mod_CrisisAlertsContainer");
            if (existing != null)
                Destroy(existing.gameObject);

            if (_cachedTmpFont == null)
            {
                var anyTmp = canvasRoot.GetComponentInChildren<TextMeshProUGUI>(true);
                if (anyTmp != null)
                    _cachedTmpFont = anyTmp.font;
            }
            if (_cachedBuiltinFont == null)
            {
                _cachedBuiltinFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }

            var containerGo = new GameObject("Mod_CrisisAlertsContainer", typeof(RectTransform));
            containerGo.layer = canvasRoot.gameObject.layer;
            _containerRect = containerGo.GetComponent<RectTransform>();
            _containerRect.SetParent(canvasRoot, false);

            // Upper-left HUD corridor immediately right of MissionTasksPanel & EventCardCounter (zero objective overlap!)
            _containerRect.anchorMin = new Vector2(0f, 1f);
            _containerRect.anchorMax = new Vector2(0f, 1f);
            _containerRect.pivot = new Vector2(0f, 1f);
            _containerRect.anchoredPosition = new Vector2(298f, -48f);
            _containerRect.sizeDelta = new Vector2(276f, MaxVisiblePills * 38f);

            for (int i = 0; i < MaxVisiblePills; i++)
            {
                _slots[i] = BuildPillSlot(i, _containerRect);
            }

            RefreshSlotVisuals();
        }

        private PillSlotUI BuildPillSlot(int slotIndex, RectTransform parent)
        {
            var slot = new PillSlotUI { boundSlotIndex = slotIndex };

            var pillGo = new GameObject($"Mod_CrisisPill_{slotIndex}", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(CanvasGroup));
            pillGo.layer = parent.gameObject.layer;
            var rt = pillGo.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(0f, -slotIndex * 38f);
            rt.sizeDelta = new Vector2(272f, 33f);

            var bg = pillGo.GetComponent<Image>();
            bg.color = new Color32(15, 18, 23, 232);
            bg.raycastTarget = true; // Blocks EventSystem world click-through!

            var cg = pillGo.GetComponent<CanvasGroup>();
            cg.interactable = true;
            cg.blocksRaycasts = true;

            var clickProxy = pillGo.AddComponent<CrisisPillClickHandler>();
            clickProxy.owner = this;
            clickProxy.slotIndex = slotIndex;

            // Left accent stripe (4px wide)
            var accentGo = new GameObject("AccentBar", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            accentGo.layer = parent.gameObject.layer;
            var accentRt = accentGo.GetComponent<RectTransform>();
            accentRt.SetParent(rt, false);
            accentRt.anchorMin = new Vector2(0f, 0f);
            accentRt.anchorMax = new Vector2(0f, 1f);
            accentRt.pivot = new Vector2(0f, 0.5f);
            accentRt.anchoredPosition = Vector2.zero;
            accentRt.sizeDelta = new Vector2(4f, 0f);
            var accentImg = accentGo.GetComponent<Image>();
            accentImg.raycastTarget = false;

            // Text label
            var textGo = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer));
            textGo.layer = parent.gameObject.layer;
            var textRt = textGo.GetComponent<RectTransform>();
            textRt.SetParent(rt, false);
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = new Vector2(11f, 2f);
            textRt.offsetMax = new Vector2(-8f, -2f);

            if (_cachedTmpFont != null)
            {
                var tmp = textGo.AddComponent<TextMeshProUGUI>();
                tmp.font = _cachedTmpFont;
                tmp.fontSize = 12.5f;
                tmp.alignment = TextAlignmentOptions.MidlineLeft;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Ellipsis;
                tmp.richText = true;
                tmp.raycastTarget = false;
                tmp.color = Color.white;
                slot.labelTmp = tmp;
            }
            else
            {
                var uText = textGo.AddComponent<Text>();
                uText.font = _cachedBuiltinFont;
                uText.fontSize = 12;
                uText.alignment = TextAnchor.MiddleLeft;
                uText.horizontalOverflow = HorizontalWrapMode.Wrap;
                uText.verticalOverflow = VerticalWrapMode.Truncate;
                uText.supportRichText = true;
                uText.raycastTarget = false;
                uText.color = Color.white;
                slot.fallbackText = uText;
            }

            slot.rootGo = pillGo;
            slot.rect = rt;
            slot.canvasGroup = cg;
            slot.bgImage = bg;
            slot.accentBar = accentImg;
            pillGo.SetActive(false);
            return slot;
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            TacticalEventBus.UpdateSelectionCache();

            // 1 Hz lightweight refit completion poll for friendly platoons in RefitZones
            _refitPollTimer += Time.unscaledDeltaTime;
            if (_refitPollTimer >= 1.0f)
            {
                _refitPollTimer = 0f;
                TacticalEventBus.PollPlayerRefitCompletions();
            }

            // Ensure container attached if CommandPanel is active
            if (_containerRect == null && CommandPanel.active != null)
            {
                var canvas = CommandPanel.active.GetComponentInParent<Canvas>();
                if (canvas != null)
                    EnsureBuiltUnderCanvas(canvas.rootCanvas.transform);
            }

            // Jump-to-latest-crisis hotkey (` Backquote by default; Shift + ` preserves unit selection)
            if (Plugin.EnableCrisisAlerts != null && Plugin.EnableCrisisAlerts.Value
                && TacticalEventBus.IsTacticalGameplayInputAllowed()
                && !TacticalEventBus.IsAnyModifierHeld())
            {
                KeyCode jumpKey = Plugin.CrisisJumpHotkey != null ? Plugin.CrisisJumpHotkey.Value : KeyCode.BackQuote;
                if (jumpKey != KeyCode.None && Input.GetKeyDown(jumpKey) && _hasLatestCrisis)
                {
                    bool keepSelection = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                    JumpToRecord(_latestCrisisPlatoon, _latestCrisisPos, selectPlatoon: !keepSelection);
                }
            }

            // Expire & fade active pills on Time.unscaledTime (works smoothly while paused!)
            if (_activeAlerts.Count > 0)
            {
                float now = Time.unscaledTime;
                bool removed = false;
                for (int i = _activeAlerts.Count - 1; i >= 0; i--)
                {
                    if (now - _activeAlerts[i].spawnUnscaledTime >= PillLifetimeSeconds)
                    {
                        _activeAlerts.RemoveAt(i);
                        removed = true;
                    }
                }

                if (removed)
                    RefreshSlotVisuals();
                else
                    UpdateSlotFades(now);
            }
        }

        private void OnPlayerCrisisTriggered(PlatoonCore plt, eTacticalCrisisKind kind, string summary)
        {
            if (Plugin.EnableCrisisAlerts != null && !Plugin.EnableCrisisAlerts.Value)
                return;
            if (plt == null)
                return;

            // Combat damage / panic alerts only fire if the platoon is off-screen!
            // RefitComplete & CriticalAmmo fire even near screen edge so logistics rotations aren't missed.
            bool isCombatCrisis = kind == eTacticalCrisisKind.FlankOrRearPenetration
                               || kind == eTacticalCrisisKind.GuidedAtgmHit
                               || kind == eTacticalCrisisKind.UnitLost
                               || kind == eTacticalCrisisKind.Panic;

            if (isCombatCrisis && !TacticalEventBus.IsPositionOffScreen(plt.cachedPosition))
                return;

            int group = GetCooldownCategory(kind);
            var key = new CrisisCooldownKey { platoonId = plt.cachedInstanceID, categoryGroup = group };
            float now = Time.unscaledTime;

            // Allow UnitLost to upgrade an existing FlankHit alert on the same platoon, otherwise enforce 15s cooldown
            if (kind != eTacticalCrisisKind.UnitLost
                && _cooldowns.TryGetValue(key, out float lastTime)
                && (now - lastTime) < PerPlatoonCooldownSeconds)
            {
                return;
            }
            _cooldowns[key] = now;

            _latestCrisisPlatoon = plt;
            _latestCrisisPos = plt.cachedPosition;
            _hasLatestCrisis = true;

            // Update in-place if this platoon already has a visible pill of the same category
            for (int i = 0; i < _activeAlerts.Count; i++)
            {
                if (_activeAlerts[i].platoon == plt && GetCooldownCategory(_activeAlerts[i].kind) == group)
                {
                    _activeAlerts[i].kind = kind;
                    _activeAlerts[i].text = FormatAlertRichText(kind, summary);
                    _activeAlerts[i].fallbackPos = plt.cachedPosition;
                    _activeAlerts[i].spawnUnscaledTime = now;
                    RefreshSlotVisuals();
                    return;
                }
            }

            if (_activeAlerts.Count >= MaxVisiblePills)
            {
                _activeAlerts.RemoveAt(_activeAlerts.Count - 1);
            }

            _activeAlerts.Insert(0, new ActiveAlertRecord
            {
                platoon = plt,
                fallbackPos = plt.cachedPosition,
                kind = kind,
                text = FormatAlertRichText(kind, summary),
                spawnUnscaledTime = now
            });

            RefreshSlotVisuals();
        }

        private static int GetCooldownCategory(eTacticalCrisisKind kind)
        {
            switch (kind)
            {
                case eTacticalCrisisKind.FlankOrRearPenetration:
                case eTacticalCrisisKind.GuidedAtgmHit:
                case eTacticalCrisisKind.UnitLost:
                    return 1;
                case eTacticalCrisisKind.Panic:
                    return 2;
                case eTacticalCrisisKind.CriticalAmmo:
                    return 3;
                default:
                    return 4;
            }
        }

        private static string FormatAlertRichText(eTacticalCrisisKind kind, string summary)
        {
            switch (kind)
            {
                case eTacticalCrisisKind.UnitLost:
                    return $"<color=#FF6E6A><b>☠ {summary}</b></color>";
                case eTacticalCrisisKind.GuidedAtgmHit:
                case eTacticalCrisisKind.FlankOrRearPenetration:
                    return $"<color=#FF8478><b>⚠ {summary}</b></color>";
                case eTacticalCrisisKind.Panic:
                    return $"<color=#F5BC54><b>⚡ {summary}</b></color>";
                case eTacticalCrisisKind.CriticalAmmo:
                    return $"<color=#F2C464><b>⛽ {summary}</b></color>";
                case eTacticalCrisisKind.RefitComplete:
                    return $"<color=#6CE89E><b>✓ {summary}</b></color>";
                default:
                    return $"<color=#8AD4FF><b>◉ {summary}</b></color>";
            }
        }

        private static Color32 GetAccentColor(eTacticalCrisisKind kind)
        {
            switch (kind)
            {
                case eTacticalCrisisKind.UnitLost:
                case eTacticalCrisisKind.GuidedAtgmHit:
                case eTacticalCrisisKind.FlankOrRearPenetration:
                    return new Color32(238, 72, 66, 255);
                case eTacticalCrisisKind.Panic:
                case eTacticalCrisisKind.CriticalAmmo:
                    return new Color32(242, 184, 72, 255);
                case eTacticalCrisisKind.RefitComplete:
                    return new Color32(88, 224, 142, 255);
                default:
                    return new Color32(110, 198, 250, 255);
            }
        }

        private void RefreshSlotVisuals()
        {
            if (_containerRect == null)
                return;

            float now = Time.unscaledTime;
            for (int i = 0; i < MaxVisiblePills; i++)
            {
                PillSlotUI slot = _slots[i];
                if (slot == null || slot.rootGo == null)
                    continue;

                if (i < _activeAlerts.Count)
                {
                    ActiveAlertRecord rec = _activeAlerts[i];
                    slot.accentBar.color = GetAccentColor(rec.kind);
                    if (slot.labelTmp != null)
                        slot.labelTmp.text = rec.text;
                    else if (slot.fallbackText != null)
                        slot.fallbackText.text = rec.text;

                    float age = now - rec.spawnUnscaledTime;
                    slot.canvasGroup.alpha = ComputePillAlpha(age);
                    if (!slot.rootGo.activeSelf)
                        slot.rootGo.SetActive(true);
                }
                else
                {
                    if (slot.rootGo.activeSelf)
                        slot.rootGo.SetActive(false);
                }
            }
        }

        private void UpdateSlotFades(float now)
        {
            if (_containerRect == null)
                return;

            for (int i = 0; i < _activeAlerts.Count && i < MaxVisiblePills; i++)
            {
                PillSlotUI slot = _slots[i];
                if (slot != null && slot.canvasGroup != null)
                {
                    slot.canvasGroup.alpha = ComputePillAlpha(now - _activeAlerts[i].spawnUnscaledTime);
                }
            }
        }

        private static float ComputePillAlpha(float age)
        {
            if (age < 0.15f)
                return Mathf.Clamp01(age / 0.15f);
            float rem = PillLifetimeSeconds - age;
            if (rem < 1.2f)
                return Mathf.Clamp01(rem / 1.2f);
            return 1f;
        }

        internal void OnPillClicked(int slotIndex, PointerEventData.InputButton button)
        {
            if (slotIndex < 0 || slotIndex >= _activeAlerts.Count)
                return;

            if (button == PointerEventData.InputButton.Right)
            {
                ActiveAlertRecord rightRec = _activeAlerts[slotIndex];
                if (rightRec.kind == eTacticalCrisisKind.RefitComplete && rightRec.platoon != null)
                {
                    RefitRotationManager.EnsureInstance().TryDispatchReturnToSavedPost(rightRec.platoon);
                }
                _activeAlerts.RemoveAt(slotIndex);
                RefreshSlotVisuals();
                return;
            }

            if (button == PointerEventData.InputButton.Left)
            {
                ActiveAlertRecord rec = _activeAlerts[slotIndex];
                bool keepSelection = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                JumpToRecord(rec.platoon, rec.fallbackPos, selectPlatoon: !keepSelection);
            }
        }

        internal void OnPillHoverChanged(int slotIndex, bool hovered)
        {
            if (slotIndex < 0 || slotIndex >= MaxVisiblePills)
                return;
            PillSlotUI slot = _slots[slotIndex];
            if (slot?.bgImage != null)
            {
                slot.bgImage.color = hovered
                    ? new Color32(34, 41, 52, 246)
                    : new Color32(15, 18, 23, 232);
            }
        }

        private static void JumpToRecord(PlatoonCore plt, Vector3 fallbackPos, bool selectPlatoon)
        {
            if (plt != null && plt.isNotNull)
            {
                TacticalEventBus.JumpCameraToPlatoon(plt, selectPlatoon);
            }
            else if (birdseye.Regiments.Cameras.RegimentsCameraController.active != null)
            {
                birdseye.Regiments.Cameras.RegimentsCameraController.active.CenterCameraOnPos(fallbackPos);
            }
        }

        private sealed class CrisisPillClickHandler : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
        {
            public TacticalCrisisAlertsHUD owner;
            public int slotIndex;

            public void OnPointerClick(PointerEventData eventData)
            {
                if (owner != null && eventData != null)
                    owner.OnPillClicked(slotIndex, eventData.button);
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                owner?.OnPillHoverChanged(slotIndex, true);
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                owner?.OnPillHoverChanged(slotIndex, false);
            }
        }
    }
}
