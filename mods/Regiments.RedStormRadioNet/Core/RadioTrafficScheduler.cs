using System;
using System.Collections.Generic;

namespace Regiments.RedStormRadioNet
{
    /// <summary>
    /// Exact integer mirror of birdseye.Regiments.eVoiceReportNationality in MainAssembly.dll
    /// (verified across all 11 Winds of Change factions).
    /// </summary>
    public enum eRadioNationality
    {
        American = 0,
        Soviet = 1,
        German = 2,
        EGerman = 3,
        British = 4,
        Belgian = 5,
        French = 6,
        Polish = 7,
        Czech = 8,
        Canadian = 9,
        Dutch = 10
    }

    public enum eRadioStressTier
    {
        Calm = 0,
        Elevated = 1,
        High = 2,
        Critical = 3
    }

    public enum eRadioPriorityTier
    {
        Tier1Routine = 1,
        Tier2Contact = 2,
        Tier3Combat = 3,
        Tier4Critical = 4
    }

    public enum eRadioEventCategory
    {
        InitialContact = 0,
        UnderFire = 1,
        FlankPenetration = 2,
        AtgmStrike = 3,
        CasualtyTaken = 4,
        EnemyDestroyed = 5,
        AmmoCritical = 6,
        Panic = 7,
        UnitLost = 8,
        SigintWarning = 9
    }

    public readonly struct RadioEventInput
    {
        private readonly bool _explicitNotTransition;
        private readonly bool _explicitNonPenetrating;

        public int PlatoonId { get; }
        public int PlatoonOrdinal { get; }
        public int NationalityEnumId { get; }
        public string UnitShortName { get; }
        public eRadioEventCategory Category { get; }
        public eRadioStressTier Stress { get; }
        public string CardinalDir { get; }
        public string EventCode { get; }
        public bool IsFrontalHit { get; }

        public bool IsStateTransition => !_explicitNotTransition;
        public bool DidPenetrate => !_explicitNonPenetrating;
        public bool IsFrontalBounce => IsFrontalHit && !DidPenetrate;

        public RadioEventInput(
            int platoonId,
            int platoonOrdinal,
            int nationalityEnumId,
            string unitShortName,
            eRadioEventCategory category,
            eRadioStressTier stress,
            string cardinalDir = "",
            string eventCode = null,
            bool isStateTransition = true,
            bool isFrontalHit = false,
            bool didPenetrate = true)
        {
            PlatoonId = platoonId;
            PlatoonOrdinal = platoonOrdinal;
            NationalityEnumId = nationalityEnumId;
            UnitShortName = unitShortName ?? string.Empty;
            Category = category;
            Stress = stress;
            CardinalDir = cardinalDir ?? string.Empty;
            EventCode = eventCode;
            IsFrontalHit = isFrontalHit;
            _explicitNotTransition = !isStateTransition;
            _explicitNonPenetrating = !didPenetrate;
        }

        public static RadioEventInput CreateStateTransition(
            int platoonId,
            int platoonOrdinal,
            int nationalityEnumId,
            string unitShortName,
            eRadioEventCategory category,
            eRadioStressTier stress,
            string cardinalDir = "",
            string eventCode = null)
        {
            return new RadioEventInput(
                platoonId: platoonId,
                platoonOrdinal: platoonOrdinal,
                nationalityEnumId: nationalityEnumId,
                unitShortName: unitShortName,
                category: category,
                stress: stress,
                cardinalDir: cardinalDir,
                eventCode: eventCode,
                isStateTransition: true,
                isFrontalHit: false,
                didPenetrate: true);
        }

        public static RadioEventInput CreateArmorHit(
            int platoonId,
            int platoonOrdinal,
            int nationalityEnumId,
            string unitShortName,
            eRadioStressTier stress,
            string cardinalDir,
            bool isFrontalHit,
            bool didPenetrate,
            bool isAtgm)
        {
            eRadioEventCategory category;
            if (isAtgm)
                category = eRadioEventCategory.AtgmStrike;
            else if (!isFrontalHit && didPenetrate)
                category = eRadioEventCategory.FlankPenetration;
            else
                category = eRadioEventCategory.UnderFire;

            return new RadioEventInput(
                platoonId: platoonId,
                platoonOrdinal: platoonOrdinal,
                nationalityEnumId: nationalityEnumId,
                unitShortName: unitShortName,
                category: category,
                stress: stress,
                cardinalDir: cardinalDir,
                eventCode: null,
                isStateTransition: true,
                isFrontalHit: isFrontalHit,
                didPenetrate: didPenetrate);
        }

        public static RadioEventInput CreateSigintWarning(
            int nationalityEnumId,
            string cardinalDir = "",
            int waveId = 0)
        {
            return new RadioEventInput(
                platoonId: -1000 - Math.Abs(waveId),
                platoonOrdinal: 0,
                nationalityEnumId: nationalityEnumId,
                unitShortName: string.Empty,
                category: eRadioEventCategory.SigintWarning,
                stress: eRadioStressTier.Critical,
                cardinalDir: cardinalDir,
                eventCode: "SIGINT",
                isStateTransition: true,
                isFrontalHit: false,
                didPenetrate: true);
        }
    }

    public readonly struct FormattedRadioLine
    {
        public int NationalityEnumId { get; }
        public eRadioNationality ResolvedNationality { get; }
        public bool UsedFallbackNationality { get; }
        public string NationalityTag { get; }
        public string Callsign { get; }
        public string UnitShortName { get; }
        public eRadioStressTier Stress { get; }
        public string CardinalDir { get; }
        public string EventCode { get; }
        public string Transcript { get; }
        public string TickerText { get; }
        public string VoicePackKey { get; }

        public FormattedRadioLine(
            int nationalityEnumId,
            eRadioNationality resolvedNationality,
            bool usedFallbackNationality,
            string nationalityTag,
            string callsign,
            string unitShortName,
            eRadioStressTier stress,
            string cardinalDir,
            string eventCode,
            string transcript,
            string tickerText,
            string voicePackKey)
        {
            NationalityEnumId = nationalityEnumId;
            ResolvedNationality = resolvedNationality;
            UsedFallbackNationality = usedFallbackNationality;
            NationalityTag = nationalityTag ?? "TF";
            Callsign = callsign ?? "ELEMENT-1";
            UnitShortName = unitShortName ?? string.Empty;
            Stress = stress;
            CardinalDir = cardinalDir ?? string.Empty;
            EventCode = eventCode ?? "REPORT";
            Transcript = transcript ?? string.Empty;
            TickerText = tickerText ?? string.Empty;
            VoicePackKey = voicePackKey ?? string.Empty;
        }
    }

    public readonly struct QueuedRadioMessage
    {
        public int PlatoonId { get; }
        public int PlatoonOrdinal { get; }
        public int NationalityEnumId { get; }
        public string UnitShortName { get; }
        public eRadioEventCategory Category { get; }
        public eRadioPriorityTier Priority { get; }
        public eRadioStressTier Stress { get; }
        public string CardinalDir { get; }
        public string EventCode { get; }
        public float EnqueuedAtUnscaledSec { get; }
        public float PoppedAtUnscaledSec { get; }
        public FormattedRadioLine FormattedLine { get; }

        public QueuedRadioMessage(
            int platoonId,
            int platoonOrdinal,
            int nationalityEnumId,
            string unitShortName,
            eRadioEventCategory category,
            eRadioPriorityTier priority,
            eRadioStressTier stress,
            string cardinalDir,
            string eventCode,
            float enqueuedAtUnscaledSec,
            float poppedAtUnscaledSec,
            FormattedRadioLine formattedLine)
        {
            PlatoonId = platoonId;
            PlatoonOrdinal = platoonOrdinal;
            NationalityEnumId = nationalityEnumId;
            UnitShortName = unitShortName ?? string.Empty;
            Category = category;
            Priority = priority;
            Stress = stress;
            CardinalDir = cardinalDir ?? string.Empty;
            EventCode = eventCode ?? "REPORT";
            EnqueuedAtUnscaledSec = enqueuedAtUnscaledSec;
            PoppedAtUnscaledSec = poppedAtUnscaledSec;
            FormattedLine = formattedLine;
        }
    }

    /// <summary>
    /// Pure System.* anti-fatigue Cold War VHF traffic scheduler:
    /// - Ignores non-state-transition ticks and routine non-penetrating frontal bounces.
    /// - Enforces sub-65ms duplicate burst suppression.
    /// - Enforces 25.0s per-platoon-category cooldown.
    /// - Enforces 4.5s global radio silence spacing (preempted only by Tier-4 SIGINT / UnitLost / Panic).
    /// - Caps queue depth at 2 and silently expires queued items older than 5.0s TTL.
    /// </summary>
    public sealed class RadioTrafficScheduler
    {
        public const float DuplicateDropWindowSec = 0.065f;
        public const float PlatoonCategoryCooldownSec = 25.0f;
        public const float GlobalSilenceGapSec = 4.5f;
        public const float MessageTtlSec = 5.0f;
        public const int MaxQueueDepth = 2;

        private readonly struct PlatoonBurstStamp
        {
            public readonly float TimeSec;
            public readonly eRadioPriorityTier Priority;

            public PlatoonBurstStamp(float timeSec, eRadioPriorityTier priority)
            {
                TimeSec = timeSec;
                Priority = priority;
            }
        }

        private readonly struct PendingEntry
        {
            public readonly long Sequence;
            public readonly RadioEventInput Input;
            public readonly string CanonicalEventCode;
            public readonly eRadioPriorityTier Priority;
            public readonly float EnqueuedAtSec;
            public readonly FormattedRadioLine FormattedLine;

            public PendingEntry(
                long sequence,
                RadioEventInput input,
                string canonicalEventCode,
                eRadioPriorityTier priority,
                float enqueuedAtSec,
                FormattedRadioLine formattedLine)
            {
                Sequence = sequence;
                Input = input;
                CanonicalEventCode = canonicalEventCode;
                Priority = priority;
                EnqueuedAtSec = enqueuedAtSec;
                FormattedLine = formattedLine;
            }

            public QueuedRadioMessage ToPoppedMessage(float poppedAtSec)
            {
                return new QueuedRadioMessage(
                    platoonId: Input.PlatoonId,
                    platoonOrdinal: Input.PlatoonOrdinal,
                    nationalityEnumId: Input.NationalityEnumId,
                    unitShortName: Input.UnitShortName,
                    category: Input.Category,
                    priority: Priority,
                    stress: Input.Stress,
                    cardinalDir: Input.CardinalDir,
                    eventCode: CanonicalEventCode,
                    enqueuedAtUnscaledSec: EnqueuedAtSec,
                    poppedAtUnscaledSec: poppedAtSec,
                    formattedLine: FormattedLine);
            }
        }

        private readonly List<PendingEntry> _queue = new List<PendingEntry>(MaxQueueDepth + 1);
        private readonly Dictionary<long, float> _lastAcceptedByPlatoonCategory = new Dictionary<long, float>(64);
        private readonly Dictionary<int, PlatoonBurstStamp> _lastBurstByPlatoon = new Dictionary<int, PlatoonBurstStamp>(32);

        private long _nextSequence;
        private bool _hasPoppedAny;
        private float _lastPopUnscaledSec = float.NegativeInfinity;
        private float _globalSilenceGapSec = GlobalSilenceGapSec;
        private float _platoonCategoryCooldownSec = PlatoonCategoryCooldownSec;

        public int QueuedCount => _queue.Count;
        public float LastPopUnscaledSec => _lastPopUnscaledSec;
        public float ActiveGlobalSilenceGapSec => _globalSilenceGapSec;
        public float ActivePlatoonCategoryCooldownSec => _platoonCategoryCooldownSec;

        public void SetPacing(float globalSilenceGapSec, float platoonCategoryCooldownSec)
        {
            _globalSilenceGapSec = Math.Max(GlobalSilenceGapSec, globalSilenceGapSec);
            _platoonCategoryCooldownSec = Math.Max(PlatoonCategoryCooldownSec, platoonCategoryCooldownSec);
        }

        public static bool IsNativeEnglishNationality(eRadioNationality nat)
        {
            return nat == eRadioNationality.American
                || nat == eRadioNationality.British
                || nat == eRadioNationality.Canadian;
        }

        public void Reset()
        {
            _queue.Clear();
            _lastAcceptedByPlatoonCategory.Clear();
            _lastBurstByPlatoon.Clear();
            _nextSequence = 0;
            _hasPoppedAny = false;
            _lastPopUnscaledSec = float.NegativeInfinity;
        }

        public bool TrySubmitEvent(RadioEventInput evt, float nowUnscaledSec)
        {
            if (float.IsNaN(nowUnscaledSec) || float.IsInfinity(nowUnscaledSec))
                return false;

            PurgeExpired(nowUnscaledSec);

            // 1. State-transition & non-penetrating frontal bounce filter (Review Focus #1).
            if (!evt.IsStateTransition)
                return false;

            if (!evt.DidPenetrate || evt.IsFrontalBounce)
                return false;

            string canonicalCode = ResolveCanonicalEventCode(evt.Category, evt.EventCode);
            eRadioPriorityTier priority = ClassifyPriority(evt.Category, canonicalCode);

            // 2. < 65 ms duplicate burst drop per platoon (allows strictly higher Tier-4 escalation through).
            if (_lastBurstByPlatoon.TryGetValue(evt.PlatoonId, out PlatoonBurstStamp lastBurst))
            {
                float dtBurst = nowUnscaledSec - lastBurst.TimeSec;
                if (dtBurst >= 0f && dtBurst < DuplicateDropWindowSec && priority <= lastBurst.Priority)
                    return false;
            }

            // 3. Per-platoon-category cooldown (25.0s default; configurable via SetPacing).
            long cooldownKey = MakePlatoonCategoryKey(evt.PlatoonId, evt.Category);
            if (_lastAcceptedByPlatoonCategory.TryGetValue(cooldownKey, out float lastAcceptedSec))
            {
                float dtCooldown = nowUnscaledSec - lastAcceptedSec;
                if (dtCooldown >= 0f && dtCooldown < _platoonCategoryCooldownSec)
                    return false;
            }

            // If this platoon already has a lower-priority pending report in the queue and escalated to Tier-4,
            // replace its pending entry cleanly before enforcing MaxQueueDepth.
            if (priority == eRadioPriorityTier.Tier4Critical)
            {
                for (int i = _queue.Count - 1; i >= 0; i--)
                {
                    if (_queue[i].Input.PlatoonId == evt.PlatoonId && _queue[i].Priority < priority)
                        _queue.RemoveAt(i);
                }
            }

            // 4. MaxQueueDepth = 2 cap (drop stale low-priority traffic rather than queueing old barks).
            if (_queue.Count >= MaxQueueDepth)
            {
                int victimIdx = FindEvictionCandidateIndex();
                if (victimIdx < 0 || priority < _queue[victimIdx].Priority)
                    return false;

                _queue.RemoveAt(victimIdx);
            }

            FormattedRadioLine formatted = NationalityCallsignFormatter.FormatBrevity(
                nationalityEnumId: evt.NationalityEnumId,
                platoonOrdinal: evt.PlatoonOrdinal,
                unitShortName: evt.UnitShortName,
                stress: evt.Stress,
                cardinalDir: evt.CardinalDir,
                eventCode: canonicalCode);

            var entry = new PendingEntry(
                sequence: ++_nextSequence,
                input: evt,
                canonicalEventCode: canonicalCode,
                priority: priority,
                enqueuedAtSec: nowUnscaledSec,
                formattedLine: formatted);

            _queue.Add(entry);
            _lastBurstByPlatoon[evt.PlatoonId] = new PlatoonBurstStamp(nowUnscaledSec, priority);
            _lastAcceptedByPlatoonCategory[cooldownKey] = nowUnscaledSec;
            return true;
        }

        public bool TryPopNextReady(float nowUnscaledSec, out QueuedRadioMessage msg)
        {
            msg = default;

            if (float.IsNaN(nowUnscaledSec) || float.IsInfinity(nowUnscaledSec))
                return false;

            // 1. Drop queued transmissions older than 5.0s TTL silently (Review Focus #5).
            PurgeExpired(nowUnscaledSec);

            if (_queue.Count == 0)
                return false;

            // 2. Select highest-priority pending item (FIFO tie-break).
            int bestIdx = 0;
            for (int i = 1; i < _queue.Count; i++)
            {
                PendingEntry candidate = _queue[i];
                PendingEntry currentBest = _queue[bestIdx];
                if (candidate.Priority > currentBest.Priority ||
                    (candidate.Priority == currentBest.Priority && candidate.Sequence < currentBest.Sequence))
                {
                    bestIdx = i;
                }
            }

            PendingEntry best = _queue[bestIdx];

            // 3. Enforce global radio silence gap (preempted strictly by Tier-4 SIGINT / UnitLost / Panic).
            bool isTier4Preempt = best.Priority == eRadioPriorityTier.Tier4Critical;
            if (!isTier4Preempt && _hasPoppedAny)
            {
                float sinceLastPop = nowUnscaledSec - _lastPopUnscaledSec;
                if (sinceLastPop >= 0f && sinceLastPop < _globalSilenceGapSec)
                    return false;
            }

            _queue.RemoveAt(bestIdx);
            _hasPoppedAny = true;
            _lastPopUnscaledSec = nowUnscaledSec;
            msg = best.ToPoppedMessage(nowUnscaledSec);
            return true;
        }

        public bool HasQueuedTier4Critical(float nowUnscaledSec)
        {
            if (float.IsNaN(nowUnscaledSec) || float.IsInfinity(nowUnscaledSec))
                return false;

            PurgeExpired(nowUnscaledSec);
            for (int i = 0; i < _queue.Count; i++)
            {
                if (_queue[i].Priority == eRadioPriorityTier.Tier4Critical)
                    return true;
            }
            return false;
        }

        public static string ResolveCanonicalEventCode(eRadioEventCategory category, string explicitEventCode)
        {
            if (!string.IsNullOrWhiteSpace(explicitEventCode))
                return explicitEventCode.Trim().ToUpperInvariant();

            switch (category)
            {
                case eRadioEventCategory.InitialContact:
                    return "CONTACT";
                case eRadioEventCategory.UnderFire:
                    return "UNDER_FIRE";
                case eRadioEventCategory.FlankPenetration:
                    return "FLANK_HIT";
                case eRadioEventCategory.AtgmStrike:
                    return "ATGM_HIT";
                case eRadioEventCategory.CasualtyTaken:
                    return "CASUALTY";
                case eRadioEventCategory.EnemyDestroyed:
                    return "TARGET_DESTROYED";
                case eRadioEventCategory.AmmoCritical:
                    return "AMMO_LOW";
                case eRadioEventCategory.Panic:
                    return "PANIC";
                case eRadioEventCategory.UnitLost:
                    return "UNIT_LOST";
                case eRadioEventCategory.SigintWarning:
                    return "SIGINT";
                default:
                    return "REPORT";
            }
        }

        public static eRadioPriorityTier ClassifyPriority(eRadioEventCategory category, string canonicalEventCode)
        {
            if (category == eRadioEventCategory.SigintWarning ||
                category == eRadioEventCategory.UnitLost ||
                category == eRadioEventCategory.Panic)
            {
                return eRadioPriorityTier.Tier4Critical;
            }

            if (!string.IsNullOrEmpty(canonicalEventCode))
            {
                if (string.Equals(canonicalEventCode, "SIGINT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(canonicalEventCode, "UNIT_LOST", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(canonicalEventCode, "PANIC", StringComparison.OrdinalIgnoreCase))
                {
                    return eRadioPriorityTier.Tier4Critical;
                }
            }

            switch (category)
            {
                case eRadioEventCategory.FlankPenetration:
                case eRadioEventCategory.AtgmStrike:
                case eRadioEventCategory.CasualtyTaken:
                case eRadioEventCategory.UnderFire:
                    return eRadioPriorityTier.Tier3Combat;
                case eRadioEventCategory.InitialContact:
                case eRadioEventCategory.EnemyDestroyed:
                    return eRadioPriorityTier.Tier2Contact;
                default:
                    return eRadioPriorityTier.Tier1Routine;
            }
        }

        private void PurgeExpired(float nowUnscaledSec)
        {
            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                float ageSec = nowUnscaledSec - _queue[i].EnqueuedAtSec;
                if (ageSec > MessageTtlSec)
                    _queue.RemoveAt(i);
            }
        }

        private int FindEvictionCandidateIndex()
        {
            if (_queue.Count == 0)
                return -1;

            int victimIdx = 0;
            for (int i = 1; i < _queue.Count; i++)
            {
                PendingEntry candidate = _queue[i];
                PendingEntry currentVictim = _queue[victimIdx];
                if (candidate.Priority < currentVictim.Priority ||
                    (candidate.Priority == currentVictim.Priority && candidate.Sequence < currentVictim.Sequence))
                {
                    victimIdx = i;
                }
            }
            return victimIdx;
        }

        private static long MakePlatoonCategoryKey(int platoonId, eRadioEventCategory category)
        {
            return ((long)platoonId << 32) | (uint)category;
        }
    }

    public readonly struct RadioDuckState
    {
        public static RadioDuckState Unducked => default;

        public float DuckProgress { get; }
        public float SmoothFactor => DuckProgress * DuckProgress * (3.0f - 2.0f * DuckProgress);
        public float MusicGain => 1.0f + (RadioDuckingCurve.DuckedMusicGain - 1.0f) * SmoothFactor;
        public float AmbientGain => 1.0f + (RadioDuckingCurve.DuckedAmbientGain - 1.0f) * SmoothFactor;
        public bool IsDucked => DuckProgress > 0.0001f;

        public RadioDuckState(float duckProgress)
        {
            if (float.IsNaN(duckProgress) || duckProgress <= 0f)
                DuckProgress = 0f;
            else if (duckProgress >= 1f)
                DuckProgress = 1f;
            else
                DuckProgress = duckProgress;
        }
    }

    /// <summary>
    /// 60 Hz Hermite SmoothStep S-curve music & ambience ducking calculator.
    /// Suppressed when muted or effectiveVoiceVolume <= 0.001f, and frozen during Alt-Tab focus loss.
    /// </summary>
    public static class RadioDuckingCurve
    {
        public const float DuckedMusicGain = 0.68f;
        public const float DuckedAmbientGain = 0.84f;
        public const float MinAudibleVoiceVolume = 0.001f;
        public const float ReferenceTickHz = 60.0f;
        public const float AttackDurationSec = 0.15f;
        public const float ReleaseDurationSec = 0.35f;

        public static RadioDuckState Step(
            RadioDuckState state,
            bool isVoicePlaying,
            float effectiveVoiceVolume,
            bool isMuted,
            bool appIsFocused,
            float unscaledDt)
        {
            // Freeze ducking gain strictly in place while application lacks focus (Review Focus #2).
            if (!appIsFocused)
                return state;

            // Never duck when Shift+F9 muted or effective voice volume is at/near 0% (Review Focus #2).
            if (isMuted || float.IsNaN(effectiveVoiceVolume) || effectiveVoiceVolume <= MinAudibleVoiceVolume)
                return RadioDuckState.Unducked;

            if (float.IsNaN(unscaledDt) || float.IsInfinity(unscaledDt) || unscaledDt <= 0f)
                return state;

            float nextProgress = isVoicePlaying
                ? state.DuckProgress + (unscaledDt / AttackDurationSec)
                : state.DuckProgress - (unscaledDt / ReleaseDurationSec);

            return new RadioDuckState(nextProgress);
        }
    }

    /// <summary>
    /// Formats restrained, clipped Cold War VHF military callsigns and brevity lines across all
    /// 11 Winds of Change nationalities (plus deterministic fallback for unknown enum IDs).
    /// </summary>
    public static class NationalityCallsignFormatter
    {
        private readonly struct FactionRadioProfile
        {
            public readonly eRadioNationality Nationality;
            public readonly string Tag;
            public readonly string HqCallsign;
            public readonly string ClosingProword;
            public readonly string[] CallsignStems;

            public FactionRadioProfile(
                eRadioNationality nationality,
                string tag,
                string hqCallsign,
                string closingProword,
                string[] callsignStems)
            {
                Nationality = nationality;
                Tag = tag;
                HqCallsign = hqCallsign;
                ClosingProword = closingProword;
                CallsignStems = callsignStems;
            }
        }

        // Indexed 0..10 in exact MainAssembly.dll birdseye.Regiments.eVoiceReportNationality order.
        private static readonly FactionRadioProfile[] Profiles =
        {
            // 0 = American (US V / VII Corps)
            new FactionRadioProfile(
                eRadioNationality.American,
                "US",
                "TOC",
                "OUT.",
                new[] { "ALPHA", "BRAVO", "CHARLIE", "SABER", "ANVIL", "SPEAR" }),

            // 1 = Soviet (GSFG / Western Strategic Direction)
            new FactionRadioProfile(
                eRadioNationality.Soviet,
                "USSR",
                "ZARYA",
                "KONETS.",
                new[] { "GRANIT", "BURAN", "KEDR", "URAL", "VOLGA", "BAIKAL" }),

            // 2 = German (West German Bundeswehr III. Korps)
            new FactionRadioProfile(
                eRadioNationality.German,
                "FRG",
                "LEITSTELLE",
                "ENDE.",
                new[] { "LUCHS", "MARDER", "ADLER", "FALKE", "BISON", "GREIF" }),

            // 3 = EGerman (East German NVA)
            new FactionRadioProfile(
                eRadioNationality.EGerman,
                "GDR",
                "ZENTRALE",
                "ENDE.",
                new[] { "ELBE", "ODER", "SPREE", "HARZ", "SAALE", "BROCKEN" }),

            // 4 = British (BAOR 1st British Corps)
            new FactionRadioProfile(
                eRadioNationality.British,
                "UK",
                "ZERO",
                "OUT.",
                new[] { "SUNRAY", "IRONSIDE", "TALON", "DRAGOON", "HUSSAR", "LANCER" }),

            // 5 = Belgian (I(BE) Corps)
            new FactionRadioProfile(
                eRadioNationality.Belgian,
                "BEL",
                "POSTE-1",
                "OUT.",
                new[] { "ARDENNE", "MEUSE", "BRABANT", "YSER", "SAMBRE", "CONDROZ" }),

            // 6 = French (French 1st Army / IIe Corps)
            new FactionRadioProfile(
                eRadioNationality.French,
                "FRA",
                "PC-1",
                "TERMINE.",
                new[] { "VERDUN", "MARNE", "VALMY", "KLEBER", "HOCHE", "TURENNE" }),

            // 7 = Polish (Polish People's Army / LWP)
            new FactionRadioProfile(
                eRadioNationality.Polish,
                "POL",
                "BAZA",
                "BEZ ODBIORU.",
                new[] { "WISLA", "ORZEL", "WARTA", "TATRY", "SOKOL", "GRYF" }),

            // 8 = Czech (Czechoslovak People's Army / CSLA)
            new FactionRadioProfile(
                eRadioNationality.Czech,
                "CSLA",
                "STAB",
                "KONEC.",
                new[] { "VLTAVA", "MORAVA", "TATRA", "DUKLA", "BLANIK", "SUMAVA" }),

            // 9 = Canadian (4 CMBG)
            new FactionRadioProfile(
                eRadioNationality.Canadian,
                "CAN",
                "ZERO-ACTUAL",
                "OUT.",
                new[] { "STRATHCONA", "MAPLE", "HURON", "CARIBOU", "KOOTENAY", "FUNDY" }),

            // 10 = Dutch (1(NL) Corps)
            new FactionRadioProfile(
                eRadioNationality.Dutch,
                "NLD",
                "POST-0",
                "UIT.",
                new[] { "ORANJE", "WAAL", "IJSSEL", "VELUWE", "MAAS", "TWENTE" })
        };

        private static readonly FactionRadioProfile FallbackProfile = new FactionRadioProfile(
            eRadioNationality.American,
            "TF",
            "CONTROL",
            "OUT.",
            new[] { "ELEMENT", "VANGUARD", "SENTINEL", "NOMAD" });

        public static FormattedRadioLine FormatBrevity(
            int nationalityEnumId,
            int platoonOrdinal,
            string unitShortName,
            eRadioStressTier stress,
            string cardinalDir,
            string eventCode)
        {
            bool usedFallback = nationalityEnumId < 0 || nationalityEnumId >= Profiles.Length;
            FactionRadioProfile profile = usedFallback ? FallbackProfile : Profiles[nationalityEnumId];

            string cleanCode = NormalizeToken(eventCode, "REPORT");
            string cleanDir = NormalizeToken(cardinalDir, string.Empty);
            string cleanUnit = SanitizeUnitName(unitShortName);
            eRadioStressTier safeStress = NormalizeStress(stress);

            bool isSigint = string.Equals(cleanCode, "SIGINT", StringComparison.Ordinal);
            int safeOrdinal = platoonOrdinal <= 0 ? 1 : platoonOrdinal;
            string stem = profile.CallsignStems[(safeOrdinal - 1) % profile.CallsignStems.Length];
            string callsign = isSigint && platoonOrdinal <= 0
                ? profile.HqCallsign
                : $"{stem}-{safeOrdinal}";

            string tacticalClause = BuildTacticalClause(cleanCode, safeStress);
            string bearingClause = string.IsNullOrEmpty(cleanDir) ? string.Empty : $", {cleanDir}";
            string unitClause = string.IsNullOrEmpty(cleanUnit) ? string.Empty : $", {cleanUnit}";

            string transcript = $"{callsign}{unitClause}. {tacticalClause}{bearingClause}. {profile.ClosingProword}";
            string tickerUnit = string.IsNullOrEmpty(cleanUnit) ? string.Empty : $" ({cleanUnit})";
            string tickerText = $"[VHF/{profile.Tag}] {callsign}{tickerUnit}: {tacticalClause}{bearingClause}. {profile.ClosingProword}";
            string voicePackKey = $"{profile.Tag.ToLowerInvariant()}/{cleanCode.ToLowerInvariant()}_{StressToken(safeStress)}";

            return new FormattedRadioLine(
                nationalityEnumId: nationalityEnumId,
                resolvedNationality: profile.Nationality,
                usedFallbackNationality: usedFallback,
                nationalityTag: profile.Tag,
                callsign: callsign,
                unitShortName: cleanUnit,
                stress: safeStress,
                cardinalDir: cleanDir,
                eventCode: cleanCode,
                transcript: transcript,
                tickerText: tickerText,
                voicePackKey: voicePackKey);
        }

        private static string BuildTacticalClause(string cleanCode, eRadioStressTier stress)
        {
            switch (cleanCode)
            {
                case "CONTACT":
                    return stress >= eRadioStressTier.High ? "HEAVY CONTACT" : "CONTACT";
                case "UNDER_FIRE":
                    return stress >= eRadioStressTier.High ? "TAKING PENETRATING FIRE" : "TAKING EFFECTIVE FIRE";
                case "FLANK_HIT":
                    return "FLANK PENETRATION";
                case "ATGM_HIT":
                    return "MISSILE STRIKE ON ARMOR";
                case "CASUALTY":
                    return stress >= eRadioStressTier.Critical ? "HEAVY CASUALTIES" : "VEHICLE LOST";
                case "TARGET_DESTROYED":
                    return "TARGET DESTROYED";
                case "AMMO_LOW":
                    return "AMMUNITION LOW";
                case "PANIC":
                    return "COHESION BROKEN, FALLING BACK";
                case "UNIT_LOST":
                    return "ELEMENT WIPED OUT";
                case "SIGINT":
                    return "SIGINT INTERCEPT, HOSTILE COUNTERATTACK AXIS";
                default:
                    return stress >= eRadioStressTier.Critical ? $"PRIORITY {cleanCode}" : cleanCode;
            }
        }

        private static eRadioStressTier NormalizeStress(eRadioStressTier stress)
        {
            if (stress < eRadioStressTier.Calm)
                return eRadioStressTier.Calm;
            if (stress > eRadioStressTier.Critical)
                return eRadioStressTier.Critical;
            return stress;
        }

        private static string StressToken(eRadioStressTier stress)
        {
            switch (stress)
            {
                case eRadioStressTier.Calm:
                    return "calm";
                case eRadioStressTier.Elevated:
                    return "elevated";
                case eRadioStressTier.High:
                    return "high";
                default:
                    return "critical";
            }
        }

        private static string NormalizeToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return fallback;

            string trimmed = raw.Trim().ToUpperInvariant().Replace("!", string.Empty);
            return trimmed.Length == 0 ? fallback : trimmed;
        }

        private static string SanitizeUnitName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            string trimmed = raw.Trim().Replace("!", string.Empty);
            if (trimmed.Length > 20)
                trimmed = trimmed.Substring(0, 20).Trim();
            return trimmed.ToUpperInvariant();
        }
    }
}
