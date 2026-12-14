using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Networking;
using birdseye.Regiments;
using birdseye.Regiments.Audio;
using birdseye.Regiments.Commanders;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.SceneManagement;
using birdseye.Regiments.UserActions;
using RegimentsAudioSettings = birdseye.Regiments.Settings.AudioSettings;

namespace Regiments.RedStormRadioNet
{
    /// <summary>
    /// Zero-hitch VHF Radio Net playback engine, 60 Hz SmoothStep Music/Ambience ducker,
    /// 1989 green-phosphor NATO VHF Comms Ticker, and F9 Settings / Shift+F9 Mute controller.
    /// </summary>
    public sealed class RadioAudioEngine : MonoBehaviour
    {
        private struct ActiveTickerDisplay
        {
            public bool IsVisible;
            public string Text;
            public string FrequencyLabel;
            public bool IsCriticalAlert;
            public bool IsStatusToast;
            public float ShownAtUnscaledSec;
            public float HoldDurationSec;
        }

        private struct CommsLogItem
        {
            public string TimeStamp;
            public string TickerText;
            public bool IsCritical;
        }

        public static RadioAudioEngine Instance { get; private set; }

        // Cached reflection members on AudioVolumeManager (verified at compile/test time against MainAssembly.dll)
        internal static readonly FieldInfo FiMasterMixer =
            typeof(AudioVolumeManager).GetField("masterMixer", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static readonly MethodInfo MiAudioLevelToDb =
            typeof(AudioVolumeManager).GetMethod("AudioLevelToDB", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly Func<AudioVolumeManager, float, float, float, float, float> FnAudioLevelToDb =
            CreateAudioLevelToDbDelegate();

        private const int MaxRecentCommsLog = 8;
        private const int ProceduralSquelchSampleRate = 24000;

        private readonly RadioTrafficScheduler _scheduler = new RadioTrafficScheduler();
        private readonly VoicePackCatalog _packCatalog = new VoicePackCatalog();
        private readonly List<CommsLogItem> _recentLog = new List<CommsLogItem>(MaxRecentCommsLog + 1);
        private readonly Dictionary<int, float> _pendingStereoPanByPlatoon = new Dictionary<int, float>(32);

        private AudioSource _voiceSourceA;
        private AudioSource _voiceSourceB;
        private AudioSource _squelchSource;
        private AudioClip _ownedClipA;
        private AudioClip _ownedClipB;
        private AudioClip _proceduralSquelchClip;

        private bool _activeSlotIsB;
        private float _fadeOutRemainingA;
        private float _fadeOutStartVolA;
        private float _fadeOutRemainingB;
        private float _fadeOutStartVolB;

        private long _playSeq;
        private bool _isAsyncPackTxActive;
        private float _fallbackTxHoldUntilUnscaledSec;
        private float _suppressNativeDuplicateUntilUnscaledSec;

        private RadioDuckState _duckState = RadioDuckState.Unducked;
        private bool _wasMixerDuckedLastStep;
        private bool _appIsFocused = true;
        private bool _pausedVoiceForUnfocusedApp;

        private ActiveTickerDisplay _activeTicker;
        private bool _isSettingsPanelOpen;
        private static int _lastEscapeConsumedFrame = -1;
        private Rect _panelRect = new Rect(18f, 272f, 440f, 410f);

        // Cached IMGUI resources
        private Texture2D _whiteTex;
        private GUIStyle _tickerTextStyle;
        private GUIStyle _tickerBadgeStyle;
        private GUIStyle _panelTitleStyle;
        private GUIStyle _panelLabelStyle;
        private GUIStyle _panelSmallStyle;
        private GUIStyle _panelButtonStyle;

        internal RadioTrafficScheduler Scheduler => _scheduler;
        internal VoicePackCatalog PackCatalog => _packCatalog;
        public int IndexedPackClipCount => _packCatalog.TotalClipFiles;
        public bool IsMuted => RadioNetPlugin.MuteRadioNet != null && RadioNetPlugin.MuteRadioNet.Value;
        public bool IsSettingsPanelOpen => _isSettingsPanelOpen;

        public bool IsCustomPackAudioActive =>
            _isAsyncPackTxActive
            || (_voiceSourceA != null && _voiceSourceA.isPlaying && _fadeOutRemainingA <= 0f)
            || (_voiceSourceB != null && _voiceSourceB.isPlaying && _fadeOutRemainingB <= 0f);

        private static Func<AudioVolumeManager, float, float, float, float, float> CreateAudioLevelToDbDelegate()
        {
            if (MiAudioLevelToDb == null)
                return null;

            try
            {
                return (Func<AudioVolumeManager, float, float, float, float, float>)Delegate.CreateDelegate(
                    typeof(Func<AudioVolumeManager, float, float, float, float, float>),
                    MiAudioLevelToDb);
            }
            catch
            {
                return null;
            }
        }

        private bool _mixerSyncedOnce;

        private void Awake()
        {
            useGUILayout = false;
            Instance = this;
            _appIsFocused = Application.isFocused;

            _voiceSourceA = CreateDedicated2DSource("RedStormVoiceSlotA");
            _voiceSourceB = CreateDedicated2DSource("RedStormVoiceSlotB");
            _squelchSource = CreateDedicated2DSource("RedStormVhfSquelch");
            _proceduralSquelchClip = BuildProceduralVhfSquelchClip();
        }

        private AudioSource CreateDedicated2DSource(string childName)
        {
            var child = new GameObject(childName);
            child.transform.SetParent(transform, false);
            var src = child.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 0f;
            src.dopplerLevel = 0f;
            src.priority = 32;
            return src;
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _appIsFocused = hasFocus;

            bool keepInBg = true;
            if (SettingsManager.active != null && SettingsManager.active.audioSettings != null)
            {
                keepInBg = SettingsManager.active.audioSettings.KeepInBackground;
            }

            if (!hasFocus && !keepInBg)
            {
                AudioSource active = GetActiveVoiceSource();
                if (active != null && active.isPlaying)
                {
                    active.Pause();
                    _pausedVoiceForUnfocusedApp = true;
                }
            }
            else if (hasFocus && _pausedVoiceForUnfocusedApp)
            {
                _pausedVoiceForUnfocusedApp = false;
                AudioSource active = GetActiveVoiceSource();
                if (active != null)
                {
                    active.UnPause();
                }
            }
        }

        private void OnDestroy()
        {
            ResetMixerDuckingImmediate();
            StopAllPlaybackImmediate();

            if (_proceduralSquelchClip != null)
            {
                Destroy(_proceduralSquelchClip);
                _proceduralSquelchClip = null;
            }

            if (_whiteTex != null)
            {
                Destroy(_whiteTex);
                _whiteTex = null;
            }

            if (Instance == this)
                Instance = null;
        }

        public int IndexVoicePacksFromDisk(string packsRootDir)
        {
            int count = _packCatalog.IndexDirectory(packsRootDir);
            RadioNetPlugin.DebugLog($"Indexed {count} voice pack clips across {_packCatalog.DistinctKeyCount} brevity keys from '{packsRootDir}'.");
            return count;
        }

        public void OnSceneUnloadOrEnd()
        {
            _playSeq++;
            _isAsyncPackTxActive = false;
            _fallbackTxHoldUntilUnscaledSec = 0f;
            _suppressNativeDuplicateUntilUnscaledSec = 0f;
            _scheduler.Reset();
            _pendingStereoPanByPlatoon.Clear();
            _recentLog.Clear();
            _activeTicker.IsVisible = false;
            _isSettingsPanelOpen = false;
            StopAllPlaybackImmediate();
            ResetMixerDuckingImmediate();
        }

        public void OnGuiToggleModeChanged(ToggleGUIUserAction.eGUIToggleModes mode)
        {
            if (mode != ToggleGUIUserAction.eGUIToggleModes.All)
            {
                _isSettingsPanelOpen = false;
            }
        }

        public void OnVanillaAudioMixerUpdated(AudioVolumeManager avm, RegimentsAudioSettings settings)
        {
            if (_duckState.IsDucked && avm != null && settings != null)
            {
                ApplyDuckStateToMasterMixer(avm, settings, _duckState);
            }
        }

        public bool SubmitRadioEvent(RadioEventInput evt, float stereoPanHint = 0f)
        {
            float now = Time.unscaledTime;
            bool accepted = _scheduler.TrySubmitEvent(evt, now);
            if (accepted)
            {
                _pendingStereoPanByPlatoon[evt.PlatoonId] = RadioVolumeMath.ClampSubtleStereoPan(stereoPanHint);
            }
            return accepted;
        }

        internal bool ShouldSuppressVanillaUnitBark()
        {
            if (IsMuted)
                return true;

            // When an external pack clip is actively playing (or was triggered within 0.30s), prevent overlapping vanilla bark.
            if (IsCustomPackAudioActive)
                return true;

            if (Time.unscaledTime < _suppressNativeDuplicateUntilUnscaledSec)
                return true;

            return false;
        }

        private void Update()
        {
            bool inScene = GameQueries.isInScene && GameQueries.isSceneSetupDone;
            if (!inScene)
            {
                if (!_mixerSyncedOnce)
                {
                    SyncOutputMixerGroups();
                }
                if (!_wasMixerDuckedLastStep && !_isSettingsPanelOpen && !_activeTicker.IsVisible && !IsCustomPackAudioActive)
                {
                    return;
                }
            }
            else
            {
                SyncOutputMixerGroups();
            }

            HandleHotkeys();

            float unscaledDt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
            float now = Time.unscaledTime;

            StepClickFreeCrossfades(unscaledDt);

            if (inScene)
            {
                float cfgGap = RadioNetPlugin.GlobalSilenceGapSeconds != null
                    ? Mathf.Clamp(RadioNetPlugin.GlobalSilenceGapSeconds.Value, RadioTrafficScheduler.GlobalSilenceGapSec, 25.0f)
                    : 10.5f;
                _scheduler.SetPacing(cfgGap, Mathf.Max(38.0f, cfgGap * 3.5f));

                // Pop next scheduled message if radio channel is free, or immediately if a Tier-4 alert preempts!
                bool channelBusy = IsTransmittingVoiceOrHold(now);
                if (!channelBusy || HasQueuedTier4Preemption())
                {
                    if (_scheduler.TryPopNextReady(now, out QueuedRadioMessage nextMsg))
                    {
                        BeginTransmission(nextMsg, now);
                    }
                }
            }

            Step60HzMusicAndAmbientDucking(unscaledDt, now);
            StepTickerLifetime(now);
        }

        private bool HasQueuedTier4Preemption()
        {
            // Only preempt an active voice clip when a genuine Tier-4 Critical alert is queued and non-expired.
            float now = Time.unscaledTime;
            return (now - _scheduler.LastPopUnscaledSec) >= 0.35f && _scheduler.HasQueuedTier4Critical(now);
        }

        private bool IsTransmittingVoiceOrHold(float nowUnscaledSec)
        {
            if (IsCustomPackAudioActive)
                return true;

            if (nowUnscaledSec < _fallbackTxHoldUntilUnscaledSec)
                return true;

            if (_squelchSource != null && _squelchSource.isPlaying)
                return true;

            return false;
        }

        private void HandleHotkeys()
        {
            if (!GameQueries.isInScene || !GameQueries.isSceneSetupDone)
                return;

            if (GameController.active != null && GameController.active.isEndOfSession)
            {
                if (_isSettingsPanelOpen)
                    _isSettingsPanelOpen = false;
                return;
            }

            if (_isSettingsPanelOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                _isSettingsPanelOpen = false;
                _lastEscapeConsumedFrame = Time.frameCount;
                return;
            }

            if (InputStateController.active != null && InputStateController.active.isInputDisabled)
                return;

            KeyCode key = RadioNetPlugin.SettingsPanelHotkey != null
                ? RadioNetPlugin.SettingsPanelHotkey.Value
                : KeyCode.F9;

            if (!Input.GetKeyDown(key))
                return;

            bool ctrlOrAlt = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (ctrlOrAlt)
                return;

            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (shiftHeld)
            {
                ToggleMute();
            }
            else if (!IsHudHiddenForScreenshot())
            {
                _isSettingsPanelOpen = !_isSettingsPanelOpen;
            }
        }

        internal static bool ShouldConsumeBattleEscape()
        {
            if (_lastEscapeConsumedFrame == Time.frameCount)
                return true;

            if (Instance != null && Instance._isSettingsPanelOpen)
            {
                Instance._isSettingsPanelOpen = false;
                _lastEscapeConsumedFrame = Time.frameCount;
                return true;
            }

            return false;
        }

        public void ToggleMute()
        {
            if (RadioNetPlugin.MuteRadioNet == null)
                return;

            bool nextMuted = !RadioNetPlugin.MuteRadioNet.Value;
            RadioNetPlugin.MuteRadioNet.Value = nextMuted;

            if (nextMuted)
            {
                _playSeq++;
                _isAsyncPackTxActive = false;
                _fallbackTxHoldUntilUnscaledSec = 0f;
                FadeOutActiveVoiceSlots();
                if (_squelchSource != null && _squelchSource.isPlaying)
                    _squelchSource.Stop();
                ResetMixerDuckingImmediate();
                ShowStatusToast("[VHF/NET] RADIO SILENCE ENGAGED (SHIFT+F9 MUTED)", isAlert: true);
            }
            else
            {
                PlayVhfSquelchClick(volumeScale: 0.65f);
                ShowStatusToast("[VHF/NET] VHF TACTICAL NET ONLINE", isAlert: false);
            }
        }

        private void ShowStatusToast(string text, bool isAlert)
        {
            _activeTicker = new ActiveTickerDisplay
            {
                IsVisible = true,
                Text = text,
                FrequencyLabel = isAlert ? "MUTE" : "46.55 MHz",
                IsCriticalAlert = isAlert,
                IsStatusToast = true,
                ShownAtUnscaledSec = Time.unscaledTime,
                HoldDurationSec = 2.6f
            };
        }

        private void BeginTransmission(QueuedRadioMessage msg, float nowUnscaledSec)
        {
            float pan = 0f;
            if (_pendingStereoPanByPlatoon.TryGetValue(msg.PlatoonId, out float cachedPan))
            {
                pan = cachedPan;
                _pendingStereoPanByPlatoon.Remove(msg.PlatoonId);
            }

            // HQ SIGINT alerts always stay dead-center (0.0 pan).
            if (msg.Category == eRadioEventCategory.SigintWarning)
                pan = 0f;

            bool isCritical = msg.Priority == eRadioPriorityTier.Tier4Critical;
            float holdSec = RadioNetPlugin.TickerHoldSeconds != null
                ? Mathf.Clamp(RadioNetPlugin.TickerHoldSeconds.Value, 2.0f, 15.0f)
                : 5.5f;

            _activeTicker = new ActiveTickerDisplay
            {
                IsVisible = true,
                Text = msg.FormattedLine.TickerText,
                FrequencyLabel = ResolveFactionFrequencyLabel(msg.FormattedLine.ResolvedNationality),
                IsCriticalAlert = isCritical,
                IsStatusToast = false,
                ShownAtUnscaledSec = nowUnscaledSec,
                HoldDurationSec = holdSec
            };

            AppendRecentCommsLog(msg.FormattedLine.TickerText, isCritical);

            if (IsMuted)
                return;

            float effectiveVol = ResolveCurrentEffectiveVoiceVolume();
            if (effectiveVol <= RadioDuckingCurve.MinAudibleVoiceVolume)
                return;

            // Play external English VHF pack clips for native-English factions (US/UK/CA), or for all factions if toggled ON in F9.
            // Non-English factions (Soviet/German/French/WP) default to authentic VHF squelch + ticker + native game language voices.
            bool allowExternalEnglishPack = RadioTrafficScheduler.IsNativeEnglishNationality(msg.FormattedLine.ResolvedNationality)
                || (RadioNetPlugin.PlayEnglishPackForNonEnglishFactions != null && RadioNetPlugin.PlayEnglishPackForNonEnglishFactions.Value);

            if (allowExternalEnglishPack && _packCatalog.TryResolveClip(msg.FormattedLine.VoicePackKey, out VoiceClipEntry clipEntry))
            {
                long token = ++_playSeq;
                _isAsyncPackTxActive = true;
                _suppressNativeDuplicateUntilUnscaledSec = nowUnscaledSec + 2.5f;
                FadeOutActiveVoiceSlots();
                StartCoroutine(LoadAndPlayPackClipCoroutine(clipEntry, pan, token));
                return;
            }

            // Out-of-the-box empty voice pack fallback (Review Focus #3):
            // Play crisp VHF squelch click + optional native VoiceReportsManager nationality voice bark + live Comms Ticker with 0 errors!
            _playSeq++;
            _isAsyncPackTxActive = false;
            PlayVhfSquelchClick(volumeScale: 0.78f);
            _fallbackTxHoldUntilUnscaledSec = nowUnscaledSec + 1.15f;

            if (RadioNetPlugin.EnableNativeVoiceFallback == null || RadioNetPlugin.EnableNativeVoiceFallback.Value)
            {
                TriggerNativeFallbackIfNeeded(msg);
            }
        }

        private IEnumerator LoadAndPlayPackClipCoroutine(VoiceClipEntry entry, float stereoPan, long seqToken)
        {
            AudioType unityAudioType = entry.Format == eRadioPackAudioFormat.Wav
                ? AudioType.WAV
                : AudioType.OGGVORBIS;

            using (UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(entry.FileUri, unityAudioType))
            {
                if (req.downloadHandler is DownloadHandlerAudioClip dlAudio)
                {
                    dlAudio.streamAudio = true;
                }

                yield return req.SendWebRequest();

                if (seqToken != _playSeq)
                {
                    DestroyDownloadedClipSafely(req);
                    yield break;
                }

                bool failed = req.result != UnityWebRequest.Result.Success;
                AudioClip loadedClip = null;
                if (!failed)
                {
                    try
                    {
                        loadedClip = DownloadHandlerAudioClip.GetContent(req);
                    }
                    catch
                    {
                        loadedClip = null;
                    }
                }

                if (loadedClip == null || IsMuted)
                {
                    if (loadedClip != null)
                        Destroy(loadedClip);
                    _isAsyncPackTxActive = false;
                    if (!IsMuted)
                        PlayVhfSquelchClick(volumeScale: 0.75f);
                    yield break;
                }

                // 1. Opening VHF squelch break
                float squelchWait = PlayVhfSquelchClick(volumeScale: 0.80f);
                if (squelchWait > 0.01f)
                {
                    yield return new WaitForSecondsRealtime(Mathf.Min(0.085f, squelchWait * 0.65f));
                }

                if (seqToken != _playSeq || IsMuted)
                {
                    Destroy(loadedClip);
                    if (seqToken == _playSeq)
                        _isAsyncPackTxActive = false;
                    yield break;
                }

                // 2. Play streamed pack clip on next ping-pong AudioSource slot
                AudioSource slot = AcquireNextPingPongVoiceSlot(loadedClip);
                if (slot == null)
                {
                    Destroy(loadedClip);
                    if (seqToken == _playSeq)
                        _isAsyncPackTxActive = false;
                    yield break;
                }

                slot.panStereo = stereoPan;
                slot.volume = ComputeSourceOutputVolume(baseScale: 0.88f);
                slot.clip = loadedClip;
                slot.Play();

                float clipDuration = Mathf.Max(0.15f, loadedClip.length);
                float elapsed = 0f;
                while (elapsed < clipDuration)
                {
                    if (seqToken != _playSeq || IsMuted)
                    {
                        if (seqToken == _playSeq)
                            _isAsyncPackTxActive = false;
                        yield break;
                    }

                    if (_appIsFocused || !_pausedVoiceForUnfocusedApp)
                    {
                        elapsed += Time.unscaledDeltaTime;
                        if (slot != null)
                            slot.volume = ComputeSourceOutputVolume(baseScale: 0.88f);
                    }
                    yield return null;
                }

                if (seqToken == _playSeq && !IsMuted)
                {
                    PlayVhfSquelchClick(volumeScale: 0.62f);
                }

                if (seqToken == _playSeq)
                {
                    _isAsyncPackTxActive = false;
                }
            }
        }

        private static void DestroyDownloadedClipSafely(UnityWebRequest req)
        {
            if (req == null || req.result != UnityWebRequest.Result.Success)
                return;

            try
            {
                AudioClip orphan = DownloadHandlerAudioClip.GetContent(req);
                if (orphan != null)
                    Destroy(orphan);
            }
            catch { }
        }

        private AudioSource AcquireNextPingPongVoiceSlot(AudioClip incomingClip)
        {
            FadeOutActiveVoiceSlots();
            _activeSlotIsB = !_activeSlotIsB;

            if (_activeSlotIsB)
            {
                if (_voiceSourceB != null)
                    _voiceSourceB.Stop();
                if (_ownedClipB != null)
                {
                    Destroy(_ownedClipB);
                    _ownedClipB = null;
                }
                _fadeOutRemainingB = 0f;
                _ownedClipB = incomingClip;
                return _voiceSourceB;
            }
            else
            {
                if (_voiceSourceA != null)
                    _voiceSourceA.Stop();
                if (_ownedClipA != null)
                {
                    Destroy(_ownedClipA);
                    _ownedClipA = null;
                }
                _fadeOutRemainingA = 0f;
                _ownedClipA = incomingClip;
                return _voiceSourceA;
            }
        }

        private AudioSource GetActiveVoiceSource()
        {
            return _activeSlotIsB ? _voiceSourceB : _voiceSourceA;
        }

        private void FadeOutActiveVoiceSlots()
        {
            if (_voiceSourceA != null && _voiceSourceA.isPlaying && _fadeOutRemainingA <= 0f)
            {
                _fadeOutStartVolA = Mathf.Max(0.001f, _voiceSourceA.volume);
                _fadeOutRemainingA = RadioVolumeMath.CrossfadeDurationSec;
            }

            if (_voiceSourceB != null && _voiceSourceB.isPlaying && _fadeOutRemainingB <= 0f)
            {
                _fadeOutStartVolB = Mathf.Max(0.001f, _voiceSourceB.volume);
                _fadeOutRemainingB = RadioVolumeMath.CrossfadeDurationSec;
            }
        }

        private void StepClickFreeCrossfades(float unscaledDt)
        {
            if (_fadeOutRemainingA > 0f)
            {
                _fadeOutRemainingA -= unscaledDt;
                if (_fadeOutRemainingA <= 0f || _voiceSourceA == null || !_voiceSourceA.isPlaying)
                {
                    _fadeOutRemainingA = 0f;
                    if (_voiceSourceA != null)
                    {
                        _voiceSourceA.Stop();
                        _voiceSourceA.clip = null;
                    }
                    if (_ownedClipA != null)
                    {
                        Destroy(_ownedClipA);
                        _ownedClipA = null;
                    }
                }
                else
                {
                    float t = Mathf.Clamp01(_fadeOutRemainingA / RadioVolumeMath.CrossfadeDurationSec);
                    float raisedCosine = 0.5f * (1.0f - Mathf.Cos(t * Mathf.PI));
                    _voiceSourceA.volume = _fadeOutStartVolA * raisedCosine;
                }
            }

            if (_fadeOutRemainingB > 0f)
            {
                _fadeOutRemainingB -= unscaledDt;
                if (_fadeOutRemainingB <= 0f || _voiceSourceB == null || !_voiceSourceB.isPlaying)
                {
                    _fadeOutRemainingB = 0f;
                    if (_voiceSourceB != null)
                    {
                        _voiceSourceB.Stop();
                        _voiceSourceB.clip = null;
                    }
                    if (_ownedClipB != null)
                    {
                        Destroy(_ownedClipB);
                        _ownedClipB = null;
                    }
                }
                else
                {
                    float t = Mathf.Clamp01(_fadeOutRemainingB / RadioVolumeMath.CrossfadeDurationSec);
                    float raisedCosine = 0.5f * (1.0f - Mathf.Cos(t * Mathf.PI));
                    _voiceSourceB.volume = _fadeOutStartVolB * raisedCosine;
                }
            }
        }

        private void StopAllPlaybackImmediate()
        {
            _fadeOutRemainingA = 0f;
            _fadeOutRemainingB = 0f;

            if (_voiceSourceA != null)
            {
                _voiceSourceA.Stop();
                _voiceSourceA.clip = null;
            }
            if (_voiceSourceB != null)
            {
                _voiceSourceB.Stop();
                _voiceSourceB.clip = null;
            }
            if (_squelchSource != null)
            {
                _squelchSource.Stop();
                _squelchSource.clip = null;
            }

            if (_ownedClipA != null)
            {
                Destroy(_ownedClipA);
                _ownedClipA = null;
            }
            if (_ownedClipB != null)
            {
                Destroy(_ownedClipB);
                _ownedClipB = null;
            }
        }

        private float PlayVhfSquelchClick(float volumeScale)
        {
            if (_squelchSource == null || IsMuted)
                return 0f;

            float eff = ResolveCurrentEffectiveVoiceVolume();
            if (eff <= RadioDuckingCurve.MinAudibleVoiceVolume)
                return 0f;

            AudioClip squelchClip = ResolveSquelchClip();
            if (squelchClip == null)
                return 0f;

            _squelchSource.volume = ComputeSourceOutputVolume(baseScale: 0.28f * volumeScale);
            _squelchSource.PlayOneShot(squelchClip);
            return squelchClip.length;
        }

        private AudioClip ResolveSquelchClip()
        {
            VoiceReportsManager vrm = VoiceReportsManager.active;
            if (vrm != null && vrm.radioSquelchs != null && vrm.radioSquelchs.Count > 0)
            {
                int startIdx = Time.frameCount % vrm.radioSquelchs.Count;
                for (int i = 0; i < vrm.radioSquelchs.Count; i++)
                {
                    AudioClip candidate = vrm.radioSquelchs[(startIdx + i) % vrm.radioSquelchs.Count];
                    if (candidate != null)
                        return candidate;
                }
            }

            if (_proceduralSquelchClip == null)
            {
                _proceduralSquelchClip = BuildProceduralVhfSquelchClip();
            }
            return _proceduralSquelchClip;
        }

        /// <summary>
        /// Synthesizes a 52 ms 24 kHz mono Cold War VHF FM squelch tail burst in RAM once at startup
        /// so squelch works with 0 errors even outside battle scenes or if radioSquelchs is empty.
        /// </summary>
        private static AudioClip BuildProceduralVhfSquelchClip()
        {
            const int samplesCount = 1248; // 52 ms @ 24,000 Hz
            var samples = new float[samplesCount];
            uint lfsr = 0xACE1u;
            float bpPrev1 = 0f;
            float bpPrev2 = 0f;

            for (int i = 0; i < samplesCount; i++)
            {
                float t = (float)i / ProceduralSquelchSampleRate;
                float norm = (float)i / (samplesCount - 1);

                // Deterministic LFSR white noise + 1,180 Hz FM discriminator click
                uint bit = ((lfsr >> 0) ^ (lfsr >> 2) ^ (lfsr >> 3) ^ (lfsr >> 5)) & 1u;
                lfsr = (lfsr >> 1) | (bit << 15);
                float white = ((lfsr / 32768.0f) - 1.0f);

                // Simple 300..3400 Hz VHF bandpass approximation
                float lp = bpPrev1 + 0.42f * (white - bpPrev1);
                bpPrev1 = lp;
                float hp = lp - (bpPrev2 + 0.08f * (lp - bpPrev2));
                bpPrev2 += 0.08f * (lp - bpPrev2);

                float toneClick = Mathf.Sin(2.0f * Mathf.PI * 1180.0f * t) * Mathf.Exp(-norm * 6.5f);
                float env = Mathf.Sin(Mathf.Clamp01(norm * 8.0f) * (Mathf.PI * 0.5f)) * (1.0f - norm * 0.85f);
                // Smooth 5 ms tail fade to prevent click at end of buffer
                if (norm > 0.85f)
                    env *= (1.0f - norm) / 0.15f;

                samples[i] = Mathf.Clamp((hp * 0.34f + toneClick * 0.22f) * env, -0.65f, 0.65f);
            }

            AudioClip clip = AudioClip.Create("RedStormProceduralVhfSquelch", samplesCount, 1, ProceduralSquelchSampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static void TriggerNativeFallbackIfNeeded(QueuedRadioMessage msg)
        {
            // Only dispatch native fallback for mod-originated events where vanilla did NOT already enqueue its own report
            // (e.g., SigintWarning or UnitLost / FlankPenetration when vanillaVoiceReportsManager is idle).
            if (msg.Category != eRadioEventCategory.SigintWarning
                && msg.Category != eRadioEventCategory.UnitLost)
            {
                return;
            }

            VoiceReportsManager vrm = VoiceReportsManager.active;
            if (vrm == null || vrm.isAudioMessagePlaying)
                return;

            Commander playerCmdr = GameQueries.activePlayer;
            if (playerCmdr == null)
                return;

            eVoiceReportTypes nativeType = msg.Category == eRadioEventCategory.UnitLost
                ? eVoiceReportTypes.Die
                : eVoiceReportTypes.UnderAttack;

            eVoiceReportNationality nat = (eVoiceReportNationality)(int)msg.FormattedLine.ResolvedNationality;
            try
            {
                vrm.AddVoiceReport(nativeType, playerCmdr, nat);
            }
            catch { }
        }

        private void SyncOutputMixerGroups()
        {
            AudioVolumeManager avm = AudioVolumeManager.active;
            if (avm == null)
                return;

            AudioMixerGroup voiceGroup = avm.ChVoiceReports;
            if (voiceGroup == null)
                return;

            if (_voiceSourceA != null && _voiceSourceA.outputAudioMixerGroup != voiceGroup)
                _voiceSourceA.outputAudioMixerGroup = voiceGroup;
            if (_voiceSourceB != null && _voiceSourceB.outputAudioMixerGroup != voiceGroup)
                _voiceSourceB.outputAudioMixerGroup = voiceGroup;
            if (_squelchSource != null && _squelchSource.outputAudioMixerGroup != voiceGroup)
                _squelchSource.outputAudioMixerGroup = voiceGroup;
            _mixerSyncedOnce = true;
        }

        private float ResolveCurrentEffectiveVoiceVolume()
        {
            float master = 1.0f;
            float voice = 1.0f;
            if (SettingsManager.active != null && SettingsManager.active.audioSettings != null)
            {
                RegimentsAudioSettings s = SettingsManager.active.audioSettings;
                master = s.MasterVolume;
                voice = s.VoiceVolume;
            }

            float modGain = RadioNetPlugin.RadioNetGain != null ? RadioNetPlugin.RadioNetGain.Value : 1.0f;
            return RadioVolumeMath.ComputeEffectiveVoiceVolume(master, voice, modGain);
        }

        private float ComputeSourceOutputVolume(float baseScale)
        {
            if (IsMuted)
                return 0f;

            float modGain = RadioNetPlugin.RadioNetGain != null
                ? Mathf.Clamp(RadioNetPlugin.RadioNetGain.Value, 0f, 2.5f)
                : 1.0f;

            // If routed through ChVoiceReports, Unity's masterMixer already applies MasterVolume & VoiceVolume.
            bool hasMixerGroup = _voiceSourceA != null && _voiceSourceA.outputAudioMixerGroup != null;
            if (hasMixerGroup)
            {
                if (ResolveCurrentEffectiveVoiceVolume() <= RadioDuckingCurve.MinAudibleVoiceVolume)
                    return 0f;
                return Mathf.Clamp(baseScale * modGain, 0f, 1.0f);
            }

            return Mathf.Clamp(baseScale * ResolveCurrentEffectiveVoiceVolume(), 0f, 1.0f);
        }

        private void Step60HzMusicAndAmbientDucking(float unscaledDt, float nowUnscaledSec)
        {
            bool duckingEnabled = RadioNetPlugin.EnableMusicDucking == null || RadioNetPlugin.EnableMusicDucking.Value;
            bool isVoiceSpeaking = IsCustomPackAudioActive
                || (nowUnscaledSec < _fallbackTxHoldUntilUnscaledSec)
                || (VoiceReportsManager.active != null && VoiceReportsManager.active.isAudioMessagePlaying);

            float effectiveVoiceVol = ResolveCurrentEffectiveVoiceVolume();
            bool mutedForDuck = IsMuted || !duckingEnabled;

            _duckState = RadioDuckingCurve.Step(
                state: _duckState,
                isVoicePlaying: isVoiceSpeaking,
                effectiveVoiceVolume: effectiveVoiceVol,
                isMuted: mutedForDuck,
                appIsFocused: _appIsFocused,
                unscaledDt: unscaledDt);

            bool isDuckedNow = _duckState.IsDucked;
            if (!isDuckedNow && !_wasMixerDuckedLastStep)
                return;

            _wasMixerDuckedLastStep = isDuckedNow;

            AudioVolumeManager avm = AudioVolumeManager.active;
            RegimentsAudioSettings settings = SettingsManager.active != null ? SettingsManager.active.audioSettings : null;
            if (avm != null && settings != null)
            {
                ApplyDuckStateToMasterMixer(avm, settings, isDuckedNow ? _duckState : RadioDuckState.Unducked);
            }
        }

        private static void ApplyDuckStateToMasterMixer(
            AudioVolumeManager avm,
            RegimentsAudioSettings settings,
            RadioDuckState duckState)
        {
            if (avm == null || settings == null || FiMasterMixer == null || FnAudioLevelToDb == null)
                return;

            AudioMixer mixer = FiMasterMixer.GetValue(avm) as AudioMixer;
            if (mixer == null)
                return;

            float musicDbOffset = RadioVolumeMath.GainMultiplierToDbOffset(duckState.MusicGain);
            float ambientDbOffset = RadioVolumeMath.GainMultiplierToDbOffset(duckState.AmbientGain);

            float baseMusicDb = FnAudioLevelToDb(avm, settings.MusicVolume, 0.1f, 1.0f, 2.0f);
            float baseAmbientDb = FnAudioLevelToDb(avm, settings.AmbientVolume, 0.1f, 1.0f, 2.0f);
            float baseChatterDb = FnAudioLevelToDb(avm, settings.RadioChatterVolume, 0.1f, 1.0f, 2.0f);

            // Duck Music (0.68x -> -3.35 dB) and Ambient/Chatter (0.84x -> -1.51 dB); NEVER touch uiVolume or effectsVolume!
            mixer.SetFloat("musicVolume", Mathf.Max(-80f, baseMusicDb + musicDbOffset));
            mixer.SetFloat("natureVolume", Mathf.Max(-80f, baseAmbientDb + ambientDbOffset));
            mixer.SetFloat("combatVolume", Mathf.Max(-80f, baseAmbientDb + ambientDbOffset));
            mixer.SetFloat("chatterVolume", Mathf.Max(-80f, baseChatterDb + ambientDbOffset));
        }

        public void ResetMixerDuckingImmediate()
        {
            _duckState = RadioDuckState.Unducked;
            _wasMixerDuckedLastStep = false;

            AudioVolumeManager avm = AudioVolumeManager.active;
            RegimentsAudioSettings settings = SettingsManager.active != null ? SettingsManager.active.audioSettings : null;
            if (avm != null && settings != null)
            {
                ApplyDuckStateToMasterMixer(avm, settings, RadioDuckState.Unducked);
            }
        }

        private void StepTickerLifetime(float nowUnscaledSec)
        {
            if (!_activeTicker.IsVisible)
                return;

            float elapsed = nowUnscaledSec - _activeTicker.ShownAtUnscaledSec;
            if (elapsed >= _activeTicker.HoldDurationSec)
            {
                _activeTicker.IsVisible = false;
            }
        }

        private static bool IsHudHiddenForScreenshot()
        {
            ToggleGUIUserAction toggle = ToggleGUIUserAction.active;
            if (toggle != null && toggle.currentMode != ToggleGUIUserAction.eGUIToggleModes.All)
                return true;

            return false;
        }

        private void AppendRecentCommsLog(string tickerText, bool isCritical)
        {
            if (string.IsNullOrEmpty(tickerText))
                return;

            int sec = Mathf.Max(0, Mathf.RoundToInt(Time.timeSinceLevelLoad));
            string stamp = $"{(sec / 60):D2}:{(sec % 60):D2}";

            _recentLog.Insert(0, new CommsLogItem
            {
                TimeStamp = stamp,
                TickerText = tickerText,
                IsCritical = isCritical
            });

            while (_recentLog.Count > MaxRecentCommsLog)
            {
                _recentLog.RemoveAt(_recentLog.Count - 1);
            }
        }

        private static string ResolveFactionFrequencyLabel(eRadioNationality nat)
        {
            switch (nat)
            {
                case eRadioNationality.Soviet:
                case eRadioNationality.EGerman:
                case eRadioNationality.Polish:
                case eRadioNationality.Czech:
                    return "R-123M 42.25 MHz";
                case eRadioNationality.British:
                case eRadioNationality.Canadian:
                    return "CLANSMAN 47.00 MHz";
                case eRadioNationality.German:
                case eRadioNationality.Dutch:
                case eRadioNationality.Belgian:
                    return "SEM-35 51.40 MHz";
                case eRadioNationality.French:
                    return "TR-VP-213 49.75 MHz";
                default:
                    return "SINCGARS 46.55 MHz";
            }
        }

        private void OnGUI()
        {
            // Respect 'I' key HUD hide mode for clean screenshots!
            if (IsHudHiddenForScreenshot())
                return;

            bool showTicker = (RadioNetPlugin.ShowVhfTicker == null || RadioNetPlugin.ShowVhfTicker.Value)
                || _activeTicker.IsStatusToast;
            bool drawTicker = _activeTicker.IsVisible && showTicker;
            bool drawPanel = _isSettingsPanelOpen;

            if (!drawTicker && !drawPanel)
                return;

            EnsureGuiStyles();

            float uiScale = Mathf.Clamp(Screen.height / 1080f, 0.5f, 2.5f);
            float vw = Screen.width / uiScale;
            float vh = Screen.height / uiScale;
            Matrix4x4 prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));

            try
            {
                if (drawTicker)
                {
                    DrawGreenPhosphorVhfTicker(vw);
                }

                if (drawPanel)
                {
                    DrawF9RadioNetSettingsPanel(vw, vh);
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void DrawGreenPhosphorVhfTicker(float vw)
        {
            float now = Time.unscaledTime;
            float age = Mathf.Max(0f, now - _activeTicker.ShownAtUnscaledSec);
            float hold = Mathf.Max(0.5f, _activeTicker.HoldDurationSec);

            float fadeIn = Mathf.Clamp01(age / 0.08f);
            float fadeOut = Mathf.Clamp01((hold - age) / 0.35f);
            float alpha = fadeIn * fadeOut;
            if (alpha <= 0.01f)
                return;

            float tickerW = Mathf.Clamp(vw * 0.36f, 460f, 640f);
            var barRect = new Rect((vw - tickerW) * 0.5f, 78f, tickerW, 34f);

            Color bgCol = new Color(0.035f, 0.070f, 0.045f, 0.88f * alpha);
            Color borderCol = _activeTicker.IsCriticalAlert
                ? new Color(1.00f, 0.64f, 0.18f, 0.92f * alpha)
                : new Color(0.24f, 0.90f, 0.44f, 0.78f * alpha);

            DrawSolidRect(barRect, bgCol);
            // Subtle CRT phosphor horizontal scanline bands
            for (float sy = barRect.y + 4f; sy < barRect.yMax - 2f; sy += 6f)
            {
                DrawSolidRect(new Rect(barRect.x + 2f, sy, barRect.width - 4f, 1f), new Color(0.16f, 0.48f, 0.24f, 0.14f * alpha));
            }
            DrawBorderRect(barRect, borderCol, 1.5f);

            bool txLive = !IsMuted && IsTransmittingVoiceOrHold(now);
            string txPrefix = IsMuted
                ? "MUTE"
                : (txLive ? "TX" : "RX");

            Color badgeBg = _activeTicker.IsCriticalAlert
                ? new Color(0.42f, 0.20f, 0.04f, 0.92f * alpha)
                : new Color(0.08f, 0.24f, 0.12f, 0.92f * alpha);

            var badgeRect = new Rect(barRect.x + 5f, barRect.y + 5f, 146f, barRect.height - 10f);
            DrawSolidRect(badgeRect, badgeBg);
            DrawBorderRect(badgeRect, borderCol, 1f);

            Color prevGuiColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);

            _tickerBadgeStyle.normal.textColor = _activeTicker.IsCriticalAlert
                ? new Color(1.00f, 0.78f, 0.30f, 1f)
                : new Color(0.42f, 1.00f, 0.58f, 1f);
            GUI.Label(badgeRect, $"{txPrefix} | {_activeTicker.FrequencyLabel}", _tickerBadgeStyle);

            var textRect = new Rect(badgeRect.xMax + 8f, barRect.y + 3f, barRect.xMax - badgeRect.xMax - 14f, barRect.height - 6f);
            _tickerTextStyle.normal.textColor = _activeTicker.IsCriticalAlert
                ? new Color(1.00f, 0.84f, 0.42f, 1f)
                : new Color(0.56f, 1.00f, 0.66f, 1f);
            GUI.Label(textRect, _activeTicker.Text ?? string.Empty, _tickerTextStyle);

            GUI.color = prevGuiColor;
        }

        private void DrawF9RadioNetSettingsPanel(float vw, float vh)
        {
            _panelRect.x = Mathf.Clamp(_panelRect.x, 8f, Mathf.Max(8f, vw - _panelRect.width - 8f));
            _panelRect.y = Mathf.Clamp(_panelRect.y, 8f, Mathf.Max(8f, vh - _panelRect.height - 8f));

            DrawSolidRect(_panelRect, new Color(0.035f, 0.062f, 0.044f, 0.95f));
            DrawBorderRect(_panelRect, new Color(0.28f, 0.92f, 0.48f, 0.88f), 1.5f);

            float x = _panelRect.x + 14f;
            float y = _panelRect.y + 10f;
            float w = _panelRect.width - 28f;

            GUI.Label(new Rect(x, y, w - 34f, 24f), "RED STORM VHF RADIO NET [F9]", _panelTitleStyle);
            if (GUI.Button(new Rect(_panelRect.xMax - 36f, y, 24f, 22f), "X", _panelButtonStyle))
            {
                _isSettingsPanelOpen = false;
                return;
            }
            y += 28f;

            string packBadge = _packCatalog.HasAnyClips
                ? $"PACKS READY: {_packCatalog.TotalClipFiles} CLIPS ({_packCatalog.DistinctKeyCount} KEYS)"
                : "PACKS: 0 EXTERNAL CLIPS (VHF SQUELCH + NATIVE + TICKER ACTIVE)";
            GUI.Label(new Rect(x, y, w, 18f), packBadge, _panelSmallStyle);
            y += 22f;

            string duckStatus = $"DUCKING: MUSIC {_duckState.MusicGain:0.00}x | AMBIENT {_duckState.AmbientGain:0.00}x | EFF VOL {ResolveCurrentEffectiveVoiceVolume():0.00}";
            GUI.Label(new Rect(x, y, w, 18f), duckStatus, _panelSmallStyle);
            y += 26f;

            // Row 1: Mute Toggle (Shift+F9) + Test Button
            string muteLabel = IsMuted ? "UNMUTE RADIO NET (SHIFT+F9)" : "MUTE RADIO NET (SHIFT+F9)";
            if (GUI.Button(new Rect(x, y, w * 0.56f, 26f), muteLabel, _panelButtonStyle))
            {
                ToggleMute();
            }

            if (GUI.Button(new Rect(x + w * 0.58f, y, w * 0.42f, 26f), "RADIO CHECK", _panelButtonStyle))
            {
                int natId = (int)BattleCommsHooks.ResolvePlayerDefaultNationality();
                var testEvt = RadioEventInput.CreateStateTransition(
                    platoonId: -9999,
                    platoonOrdinal: 1,
                    nationalityEnumId: natId,
                    unitShortName: "HQ NET",
                    category: eRadioEventCategory.InitialContact,
                    stress: eRadioStressTier.Calm,
                    cardinalDir: "NORTH",
                    eventCode: "RADIO_CHECK");
                BeginTransmission(
                    new QueuedRadioMessage(
                        platoonId: testEvt.PlatoonId,
                        platoonOrdinal: 1,
                        nationalityEnumId: natId,
                        unitShortName: "HQ NET",
                        category: eRadioEventCategory.InitialContact,
                        priority: eRadioPriorityTier.Tier2Contact,
                        stress: eRadioStressTier.Calm,
                        cardinalDir: "NORTH",
                        eventCode: "RADIO_CHECK",
                        enqueuedAtUnscaledSec: Time.unscaledTime,
                        poppedAtUnscaledSec: Time.unscaledTime,
                        formattedLine: NationalityCallsignFormatter.FormatBrevity(
                            natId, 1, "HQ NET", eRadioStressTier.Calm, "NORTH", "CONTACT")),
                    Time.unscaledTime);
            }
            y += 34f;

            // Row 2: Gain Slider (0% .. 250%)
            float gain = RadioNetPlugin.RadioNetGain != null ? RadioNetPlugin.RadioNetGain.Value : 1.0f;
            GUI.Label(new Rect(x, y, 185f, 20f), $"Radio Gain: {Mathf.RoundToInt(gain * 100f)}%", _panelLabelStyle);
            float nextGain = GUI.HorizontalSlider(new Rect(x + 190f, y + 5f, w - 190f, 18f), gain, 0.0f, 2.5f);
            if (RadioNetPlugin.RadioNetGain != null && Mathf.Abs(nextGain - gain) > 0.005f)
            {
                RadioNetPlugin.RadioNetGain.Value = Mathf.Round(nextGain * 20f) / 20f;
            }
            y += 28f;

            // Row 3: Ticker Hold Duration Slider (2.0s .. 12.0s)
            float hold = RadioNetPlugin.TickerHoldSeconds != null ? RadioNetPlugin.TickerHoldSeconds.Value : 5.5f;
            GUI.Label(new Rect(x, y, 185f, 20f), $"Ticker Hold: {hold:F1}s", _panelLabelStyle);
            float nextHold = GUI.HorizontalSlider(new Rect(x + 190f, y + 5f, w - 190f, 18f), hold, 2.0f, 12.0f);
            if (RadioNetPlugin.TickerHoldSeconds != null && Mathf.Abs(nextHold - hold) > 0.05f)
            {
                RadioNetPlugin.TickerHoldSeconds.Value = Mathf.Round(nextHold * 2f) / 2f;
            }
            y += 30f;

            // Row 3b: Radio Chatter Gap Slider (4.5s .. 20.0s)
            float gapSec = RadioNetPlugin.GlobalSilenceGapSeconds != null ? RadioNetPlugin.GlobalSilenceGapSeconds.Value : 10.5f;
            GUI.Label(new Rect(x, y, 185f, 20f), $"Radio Gap: {gapSec:F1}s", _panelLabelStyle);
            float nextGap = GUI.HorizontalSlider(new Rect(x + 190f, y + 5f, w - 190f, 18f), gapSec, 4.5f, 20.0f);
            if (RadioNetPlugin.GlobalSilenceGapSeconds != null && Mathf.Abs(nextGap - gapSec) > 0.1f)
            {
                RadioNetPlugin.GlobalSilenceGapSeconds.Value = Mathf.Round(nextGap * 2f) / 2f;
            }
            y += 28f;

            // Row 4: Ducking + Ticker toggles
            bool duckOn = RadioNetPlugin.EnableMusicDucking == null || RadioNetPlugin.EnableMusicDucking.Value;
            if (GUI.Button(new Rect(x, y, w * 0.49f, 24f), duckOn ? "[ON] 60Hz Music Ducking" : "[OFF] 60Hz Music Ducking", _panelButtonStyle))
            {
                if (RadioNetPlugin.EnableMusicDucking != null)
                {
                    RadioNetPlugin.EnableMusicDucking.Value = !duckOn;
                    if (duckOn)
                        ResetMixerDuckingImmediate();
                }
            }

            bool tickerOn = RadioNetPlugin.ShowVhfTicker == null || RadioNetPlugin.ShowVhfTicker.Value;
            if (GUI.Button(new Rect(x + w * 0.51f, y, w * 0.49f, 24f), tickerOn ? "[ON] VHF Comms Ticker" : "[OFF] VHF Comms Ticker", _panelButtonStyle))
            {
                if (RadioNetPlugin.ShowVhfTicker != null)
                    RadioNetPlugin.ShowVhfTicker.Value = !tickerOn;
            }
            y += 28f;

            // Row 5: English Voice Pack scope + Rescan
            bool engAll = RadioNetPlugin.PlayEnglishPackForNonEnglishFactions != null && RadioNetPlugin.PlayEnglishPackForNonEnglishFactions.Value;
            string engLabel = engAll ? "VOICES: ENGLISH ON ALL FACTIONS" : "VOICES: NATO-EN ONLY (NATIVE RU/DE/FR)";
            if (GUI.Button(new Rect(x, y, w * 0.72f, 24f), engLabel, _panelButtonStyle))
            {
                if (RadioNetPlugin.PlayEnglishPackForNonEnglishFactions != null)
                    RadioNetPlugin.PlayEnglishPackForNonEnglishFactions.Value = !engAll;
            }

            if (GUI.Button(new Rect(x + w * 0.74f, y, w * 0.26f, 24f), "RESCAN", _panelButtonStyle))
            {
                int found = IndexVoicePacksFromDisk(RadioNetPlugin.GetVoicePacksDirectoryPath());
                ShowStatusToast($"[VHF/NET] INDEXED {found} VOICE PACK CLIPS", isAlert: false);
            }
            y += 30f;

            // Recent VHF Traffic Log
            GUI.Label(new Rect(x, y, w, 20f), $"RECENT VHF TRAFFIC LOG ({gapSec:F1}s GAP / PLAYER PLATOONS ONLY):", _panelSmallStyle);
            y += 20f;

            var logBox = new Rect(x, y, w, _panelRect.yMax - y - 12f);
            DrawSolidRect(logBox, new Color(0.02f, 0.04f, 0.025f, 0.90f));
            DrawBorderRect(logBox, new Color(0.18f, 0.56f, 0.28f, 0.65f), 1f);

            if (_recentLog.Count == 0)
            {
                GUI.Label(new Rect(logBox.x + 8f, logBox.y + 8f, logBox.width - 16f, 20f), "Standing by on tactical frequency...", _panelSmallStyle);
            }
            else
            {
                float ly = logBox.y + 6f;
                for (int i = 0; i < _recentLog.Count && ly + 18f <= logBox.yMax; i++)
                {
                    CommsLogItem item = _recentLog[i];
                    _panelSmallStyle.normal.textColor = item.IsCritical
                        ? new Color(1.00f, 0.78f, 0.34f, 0.96f)
                        : new Color(0.50f, 0.96f, 0.60f, 0.94f);
                    GUI.Label(new Rect(logBox.x + 8f, ly, logBox.width - 16f, 18f), $"[{item.TimeStamp}] {item.TickerText}", _panelSmallStyle);
                    ly += 19f;
                }
                _panelSmallStyle.normal.textColor = new Color(0.46f, 0.90f, 0.56f, 0.92f);
            }
        }

        private void EnsureGuiStyles()
        {
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply();
            }

            if (_tickerTextStyle != null)
                return;

            _tickerTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip,
                normal = { textColor = new Color(0.56f, 1.00f, 0.66f, 1f) }
            };

            _tickerBadgeStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                clipping = TextClipping.Clip,
                normal = { textColor = new Color(0.42f, 1.00f, 0.58f, 1f) }
            };

            _panelTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.48f, 1.00f, 0.62f, 1f) }
            };

            _panelLabelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.72f, 0.98f, 0.78f, 1f) }
            };

            _panelSmallStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip,
                normal = { textColor = new Color(0.46f, 0.90f, 0.56f, 0.92f) }
            };

            _panelButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.62f, 1.00f, 0.70f, 1f) }
            };
        }

        private void DrawSolidRect(Rect rect, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _whiteTex);
            GUI.color = prev;
        }

        private void DrawBorderRect(Rect rect, Color color, float thickness)
        {
            DrawSolidRect(new Rect(rect.x, rect.y, rect.width, thickness), color);
            DrawSolidRect(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
            DrawSolidRect(new Rect(rect.x, rect.y, thickness, rect.height), color);
            DrawSolidRect(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
        }
    }

    [HarmonyPatch(typeof(SessionMenuUserAction), "ProcessEscape")]
    internal static class Patch_RadioNet_SessionMenuUserAction_ProcessEscape
    {
        private static bool Prefix()
        {
            return !RadioAudioEngine.ShouldConsumeBattleEscape();
        }
    }
}
