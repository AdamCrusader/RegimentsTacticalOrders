using System;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using birdseye.Regiments;
using birdseye.Regiments.GUI.PlayerGUI;
using birdseye.Regiments.Platoons;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 2A: Fixes vanilla TimeScalePanel's index=2 desync bug, guarantees 0.25x/0.50x/0.75x/1.00x/1.50x/2.00x
    /// on runtime prefab instances, adds keyboard speed hotkeys ([ slower, ] faster, \ 1-key tactical slow-mo toggle),
    /// and drives opt-in Ambush Auto-Slow on Time.unscaledTime while respecting PauseManager.
    /// </summary>
    internal class TacticalTimeController : MonoBehaviour
    {
        private static TacticalTimeController _instance;

        private static readonly FieldInfo ValuesField = AccessTools.Field(typeof(TimeScalePanel), "values");
        private static readonly FieldInfo IndexField = AccessTools.Field(typeof(TimeScalePanel), "index");

        private static readonly float[] StandardSpeedLadder = { 0.5f, 0.75f, 1f, 1.5f, 2f };
        private static readonly float[] QuarterSpeedLadder = { 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f };

        private static TimeScalePanel _activePanel;
        private static bool _suppressManualOverrideCancel;

        // Tactical 1-key Slow-Mo Toggle (\)
        private float _savedToggleNormalSpeed = 1f;

        // Ambush Auto-Slow state (tracked strictly on Time.unscaledTime)
        private bool _autoSlowActive;
        private float _preAutoSlowSpeed = 1f;
        private float _appliedAutoSlowScale = 0.5f;
        private float _autoSlowExpireUnscaledTime;
        private float _lastAutoSlowTriggerUnscaledTime = -999f;
        private string _autoSlowBannerMessage = "";
        private int _cachedBannerTenths = -1;
        private string _cachedFullBannerRichText = "";

        internal static bool IsAmbushAutoSlowBannerVisible =>
            _instance != null && _instance._autoSlowActive && !string.IsNullOrEmpty(_instance._autoSlowBannerMessage);

        private GUIStyle _toastStyle;
        private Texture2D _toastBgTex;
        private Texture2D _toastBorderTex;

        public static TacticalTimeController EnsureInstance()
        {
            if (_instance == null)
            {
                var go = new GameObject("Mod_TacticalTimeController");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TacticalTimeController>();
            }
            return _instance;
        }

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            TacticalEventBus.EnsureInitialized();
            TacticalEventBus.PlayerCrisisTriggered += OnPlayerCrisisTriggered;
            TacticalEventBus.BattleSceneUnloading += OnBattleSceneUnloading;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            TacticalEventBus.PlayerCrisisTriggered -= OnPlayerCrisisTriggered;
            TacticalEventBus.BattleSceneUnloading -= OnBattleSceneUnloading;
            if (_toastBgTex != null) Destroy(_toastBgTex);
            if (_toastBorderTex != null) Destroy(_toastBorderTex);
        }

        private void OnBattleSceneUnloading()
        {
            _autoSlowActive = false;
            _autoSlowBannerMessage = "";
            _activePanel = null;
            _savedToggleNormalSpeed = 1f;
        }

        public static void RegisterAndSyncPanel(TimeScalePanel panel)
        {
            if (panel == null)
                return;

            _activePanel = panel;
            EnsureInstance();
            SyncPanelLadderAndIndex(panel);
        }

        public static void SyncActivePanelIfPresent()
        {
            if (_activePanel != null)
            {
                SyncPanelLadderAndIndex(_activePanel);
            }
        }

        private static void SyncPanelLadderAndIndex(TimeScalePanel panel)
        {
            if (panel == null || ValuesField == null || IndexField == null)
                return;

            bool includeQuarter = Plugin.IncludeQuarterSpeed != null && Plugin.IncludeQuarterSpeed.Value;
            float[] src = includeQuarter ? QuarterSpeedLadder : StandardSpeedLadder;
            float[] copy = new float[src.Length];
            Array.Copy(src, copy, src.Length);
            ValuesField.SetValue(panel, copy);

            float currentTarget = (TimeScaleController.active != null && TimeScaleController.active.customTimeScale > 0.05f)
                ? TimeScaleController.active.customTimeScale
                : 1f;

            int bestIdx = FindClosestIndex(copy, currentTarget);
            bool paused = PauseManager.active != null && PauseManager.active.isPaused;
            IndexField.SetValue(panel, bestIdx);

            if (TimeScaleController.active != null)
            {
                TimeScaleController.active.customTimeScale = copy[bestIdx];
            }

            if (panel.value != null)
            {
                panel.value.text = paused ? "---" : ("x" + copy[bestIdx].ToString("f2"));
            }
        }

        private static int FindClosestIndex(float[] arr, float target)
        {
            int best = 0;
            float bestDiff = float.MaxValue;
            for (int i = 0; i < arr.Length; i++)
            {
                float d = Mathf.Abs(arr[i] - target);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            return best;
        }

        internal static void NotifyManualPanelButtonClicked()
        {
            if (_suppressManualOverrideCancel || _instance == null)
                return;

            if (_instance._autoSlowActive)
            {
                _instance._autoSlowActive = false;
                _instance._autoSlowBannerMessage = "";
                Plugin.DebugLog("[TacticalTime] Manual speed button clicked -> cancelled active Auto-Slow restore.");
            }
        }

        private void Update()
        {
            if (!GameQueries.isInScene)
                return;

            // 1. Check Ambush Auto-Slow expiration using unscaled wall-clock time
            if (_autoSlowActive && Time.unscaledTime >= _autoSlowExpireUnscaledTime)
            {
                EndAutoSlowAndRestoreSpeed();
            }

            // 2. Keyboard speed controls (only when normal tactical gameplay input is active and no modifiers including Shift are held)
            if (!TacticalEventBus.IsTacticalGameplayInputAllowed() || TacticalEventBus.IsAnyModifierIncludingShiftHeld())
                return;

            KeyCode slowerKey = Plugin.SpeedDownHotkey != null ? Plugin.SpeedDownHotkey.Value : KeyCode.LeftBracket;
            KeyCode fasterKey = Plugin.SpeedUpHotkey != null ? Plugin.SpeedUpHotkey.Value : KeyCode.RightBracket;
            KeyCode toggleKey = Plugin.SlowMoToggleHotkey != null ? Plugin.SlowMoToggleHotkey.Value : KeyCode.Backslash;

            if (slowerKey != KeyCode.None && Input.GetKeyDown(slowerKey))
            {
                CancelAutoSlowOnManualInput();
                StepSpeed(-1);
            }
            else if (fasterKey != KeyCode.None && Input.GetKeyDown(fasterKey))
            {
                CancelAutoSlowOnManualInput();
                StepSpeed(+1);
            }
            else if (toggleKey != KeyCode.None && Input.GetKeyDown(toggleKey))
            {
                CancelAutoSlowOnManualInput();
                ToggleTacticalSlowMo();
            }
        }

        private void CancelAutoSlowOnManualInput()
        {
            if (_autoSlowActive)
            {
                _autoSlowActive = false;
                _autoSlowBannerMessage = "";
            }
        }

        private void StepSpeed(int delta)
        {
            EnsureActivePanelFound();
            if (_activePanel == null || ValuesField == null || IndexField == null || TimeScaleController.active == null)
                return;

            if (!(ValuesField.GetValue(_activePanel) is float[] arr) || arr.Length == 0)
            {
                SyncPanelLadderAndIndex(_activePanel);
                arr = ValuesField.GetValue(_activePanel) as float[];
                if (arr == null || arr.Length == 0)
                    return;
            }

            bool isPaused = PauseManager.active != null && PauseManager.active.isPaused;
            int curIdx = (int)IndexField.GetValue(_activePanel);
            if (curIdx < 0 || curIdx >= arr.Length)
                curIdx = FindClosestIndex(arr, TimeScaleController.active.customTimeScale);

            if (isPaused)
            {
                // Speed Down ([) while paused stays paused! Speed Up (]) unpauses onto current or minimum ladder speed (matching vanilla > button).
                if (delta > 0)
                {
                    int nextIdx = Mathf.Clamp(curIdx, 0, arr.Length - 1);
                    ApplySpeedByIndex(arr, nextIdx, unpauseIfPaused: true);
                }
                return;
            }

            if (delta < 0 && curIdx == 0 && PauseManager.active != null)
            {
                // Stepping down below minimum speed pauses the battle (matching vanilla TimeScalePanel.LessButtonClickHandler 1:1)
                _suppressManualOverrideCancel = true;
                try
                {
                    PauseManager.active.Pause();
                    IndexField.SetValue(_activePanel, -1);
                    if (_activePanel.value != null)
                        _activePanel.value.text = "---";
                }
                finally
                {
                    _suppressManualOverrideCancel = false;
                }
                return;
            }

            int targetIdx = Mathf.Clamp(curIdx + delta, 0, arr.Length - 1);
            ApplySpeedByIndex(arr, targetIdx, unpauseIfPaused: false);
        }

        private void ToggleTacticalSlowMo()
        {
            EnsureActivePanelFound();
            if (_activePanel == null || ValuesField == null || IndexField == null || TimeScaleController.active == null)
                return;

            if (!(ValuesField.GetValue(_activePanel) is float[] arr) || arr.Length == 0)
            {
                SyncPanelLadderAndIndex(_activePanel);
                arr = ValuesField.GetValue(_activePanel) as float[];
                if (arr == null || arr.Length == 0)
                    return;
            }

            float targetSlow = Plugin.TacticalSlowMoTarget != null ? Mathf.Clamp(Plugin.TacticalSlowMoTarget.Value, 0.25f, 0.75f) : 0.5f;
            float current = TimeScaleController.active.customTimeScale;
            bool isPaused = PauseManager.active != null && PauseManager.active.isPaused;

            if (!isPaused && current <= 0.80f)
            {
                // Restore back to normal speed (>= 1.0x)
                float restore = _savedToggleNormalSpeed >= 0.95f ? _savedToggleNormalSpeed : 1f;
                int restoreIdx = FindClosestIndex(arr, restore);
                ApplySpeedByIndex(arr, restoreIdx, unpauseIfPaused: false);
            }
            else
            {
                if (current >= 0.95f)
                    _savedToggleNormalSpeed = current;
                int slowIdx = FindClosestIndex(arr, targetSlow);
                ApplySpeedByIndex(arr, slowIdx, unpauseIfPaused: true);
            }
        }

        private static void EnsureActivePanelFound()
        {
            if (_activePanel == null)
                _activePanel = FindObjectOfType<TimeScalePanel>();
        }

        private static void ApplySpeedByIndex(float[] arr, int index, bool unpauseIfPaused)
        {
            if (_activePanel == null || TimeScaleController.active == null || IndexField == null)
                return;

            _suppressManualOverrideCancel = true;
            try
            {
                index = Mathf.Clamp(index, 0, arr.Length - 1);
                IndexField.SetValue(_activePanel, index);
                TimeScaleController.active.customTimeScale = arr[index];

                bool isPaused = PauseManager.active != null && PauseManager.active.isPaused;
                if (isPaused && unpauseIfPaused)
                {
                    PauseManager.active.Unpause();
                    isPaused = false;
                }

                if (_activePanel.value != null)
                {
                    _activePanel.value.text = isPaused ? "---" : ("x" + arr[index].ToString("f2"));
                }
            }
            finally
            {
                _suppressManualOverrideCancel = false;
            }
        }

        private void OnPlayerCrisisTriggered(PlatoonCore plt, eTacticalCrisisKind kind, string summary)
        {
            if (Plugin.EnableAmbushAutoSlow == null || !Plugin.EnableAmbushAutoSlow.Value)
                return;

            // Only combat crises trigger Ambush Auto-Slow
            if (kind != eTacticalCrisisKind.FlankOrRearPenetration
                && kind != eTacticalCrisisKind.GuidedAtgmHit
                && kind != eTacticalCrisisKind.UnitLost
                && kind != eTacticalCrisisKind.Panic)
            {
                return;
            }

            if (plt == null || !plt.isNotNull || TimeScaleController.active == null || !TacticalEventBus.IsTacticalGameplayInputAllowed())
                return;

            // Never override manual Pause!
            if (PauseManager.active != null && PauseManager.active.isPaused)
                return;

            // Only trigger when playing at >= 1.0x and the crisis occurred off-screen
            float currentScale = TimeScaleController.active.customTimeScale;
            if (!_autoSlowActive && currentScale < 0.98f)
                return;

            if (!TacticalEventBus.IsPositionOffScreen(plt.cachedPosition))
                return;

            float now = Time.unscaledTime;
            if (!_autoSlowActive && (now - _lastAutoSlowTriggerUnscaledTime) < 12f)
                return;

            EnsureActivePanelFound();
            if (_activePanel == null || !(ValuesField?.GetValue(_activePanel) is float[] arr) || arr.Length == 0)
                return;

            float targetSlow = Plugin.TacticalSlowMoTarget != null ? Mathf.Clamp(Plugin.TacticalSlowMoTarget.Value, 0.25f, 0.75f) : 0.5f;
            int slowIdx = FindClosestIndex(arr, targetSlow);

            if (!_autoSlowActive)
            {
                _preAutoSlowSpeed = currentScale;
                _appliedAutoSlowScale = arr[slowIdx];
                _autoSlowActive = true;
                _lastAutoSlowTriggerUnscaledTime = now;
                ApplySpeedByIndex(arr, slowIdx, unpauseIfPaused: false);
            }

            _autoSlowExpireUnscaledTime = now + 6.0f;
            _autoSlowBannerMessage = $"⏱ AUTO-SLOW (x{arr[slowIdx]:0.00}) — {summary}";
            _cachedBannerTenths = -1;
        }

        private void EndAutoSlowAndRestoreSpeed()
        {
            _autoSlowActive = false;
            _autoSlowBannerMessage = "";
            _cachedBannerTenths = -1;

            EnsureActivePanelFound();
            if (_activePanel == null || TimeScaleController.active == null || !(ValuesField?.GetValue(_activePanel) is float[] arr) || arr.Length == 0)
                return;

            // Only restore if customTimeScale wasn't changed externally (e.g. F2 TimeScaleUserAction or mission script)
            if (!Mathf.Approximately(TimeScaleController.active.customTimeScale, _appliedAutoSlowScale))
                return;

            int restoreIdx = FindClosestIndex(arr, Mathf.Max(1f, _preAutoSlowSpeed));
            // Respect PauseManager.isPaused: ApplySpeedByIndex updates customTimeScale (so unpausing restores 1.0x) without forcing unpause!
            ApplySpeedByIndex(arr, restoreIdx, unpauseIfPaused: false);
        }

        private void OnGUI()
        {
            if (!_autoSlowActive || string.IsNullOrEmpty(_autoSlowBannerMessage))
                return;
            if (!GameQueries.isInScene || Event.current.type != EventType.Repaint || !TacticalEventBus.IsMainHudVisible())
                return;

            TacticalUiScaler.BeginScaledGui(out Matrix4x4 prevMatrix, out _, out float vw, out _);
            try
            {
                EnsureStyles();
                float rem = Mathf.Max(0f, _autoSlowExpireUnscaledTime - Time.unscaledTime);
                int tenths = Mathf.RoundToInt(rem * 10f);
                if (tenths != _cachedBannerTenths)
                {
                    _cachedBannerTenths = tenths;
                    _cachedFullBannerRichText = $"<color=#F2B84B><b>{_autoSlowBannerMessage}</b></color>  <color=#AAB4C2>({tenths * 0.1f:F1}s)</color>";
                }

                float w = 420f;
                float h = 24f;
                float y = TacticalUiScaler.GetTopCenterToastY(isRefitToast: false);
                Rect r = new Rect((vw - w) * 0.5f, y, w, h);

                GUI.DrawTexture(r, _toastBgTex);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), _toastBorderTex);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), _toastBorderTex);
                GUI.Label(r, _cachedFullBannerRichText, _toastStyle);
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void EnsureStyles()
        {
            if (_toastBgTex == null)
            {
                _toastBgTex = new Texture2D(1, 1);
                _toastBgTex.SetPixel(0, 0, new Color32(14, 16, 20, 232));
                _toastBgTex.Apply();
            }
            if (_toastBorderTex == null)
            {
                _toastBorderTex = new Texture2D(1, 1);
                _toastBorderTex.SetPixel(0, 0, new Color32(242, 184, 75, 225));
                _toastBorderTex.Apply();
            }
            if (_toastStyle == null)
            {
                _toastStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    richText = true
                };
                _toastStyle.normal.textColor = Color.white;
            }
        }
    }

    [HarmonyPatch(typeof(TimeScalePanel), "OnEnable")]
    internal static class TimeScalePanelOnEnablePatch
    {
        private static void Postfix(TimeScalePanel __instance)
        {
            TacticalTimeController.RegisterAndSyncPanel(__instance);
        }
    }

    [HarmonyPatch(typeof(TimeScalePanel), "LessButtonClickHandler")]
    internal static class TimeScalePanelLessClickPatch
    {
        private static void Prefix()
        {
            TacticalTimeController.NotifyManualPanelButtonClicked();
        }
    }

    [HarmonyPatch(typeof(TimeScalePanel), "MoreButtonClickHandler")]
    internal static class TimeScalePanelMoreClickPatch
    {
        private static void Prefix()
        {
            TacticalTimeController.NotifyManualPanelButtonClicked();
        }
    }
}
