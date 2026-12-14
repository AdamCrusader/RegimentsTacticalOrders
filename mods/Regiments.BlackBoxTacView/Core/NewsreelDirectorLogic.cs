using System;
using System.Collections.Generic;
using RegimentsTacticalOrders;

namespace Regiments.BlackBoxTacView
{
    /// <summary>
    /// Immutable camera cut descriptor for the Shift+F7 1989 VHS Highlight Newsreel.
    /// Review Focus #5: Stores strictly world-space .rbb coordinates (<see cref="FocusPosition"/>,
    /// <see cref="FocusAltitudeMeters"/>, <see cref="CameraLookFromHint"/>) so the newsreel camera
    /// never dereferences despawned live <c>PlatoonCore.transform</c> instances.
    /// </summary>
    internal readonly struct NewsreelCut
    {
        public readonly float StartTimeSec;
        public readonly float EndTimeSec;
        public readonly float PeakTimeSec;
        public readonly float IntensityScore;
        public readonly Float2 FocusPosition;
        public readonly float FocusAltitudeMeters;
        public readonly Float2 CameraLookFromHint;
        public readonly eRbbCombatEventKind HeadlineEventKind;
        public readonly int PrimaryTargetUnitId;
        public readonly int EventCount;

        public float DurationSec => EndTimeSec - StartTimeSec;

        public NewsreelCut(
            float startTimeSec,
            float endTimeSec,
            float peakTimeSec,
            float intensityScore,
            Float2 focusPosition,
            float focusAltitudeMeters,
            Float2 cameraLookFromHint,
            eRbbCombatEventKind headlineEventKind,
            int primaryTargetUnitId,
            int eventCount)
        {
            StartTimeSec = startTimeSec;
            EndTimeSec = endTimeSec;
            PeakTimeSec = peakTimeSec;
            IntensityScore = intensityScore;
            FocusPosition = focusPosition;
            FocusAltitudeMeters = focusAltitudeMeters;
            CameraLookFromHint = cameraLookFromHint;
            HeadlineEventKind = headlineEventKind;
            PrimaryTargetUnitId = primaryTargetUnitId;
            EventCount = eventCount;
        }
    }

    /// <summary>
    /// Pure System.* combat-intensity scorer and non-overlapping 90-second highlight cut selector.
    /// Ranks dense combined-arms kills, platoon wipes, air shootdowns, and artillery barrages,
    /// selects non-overlapping windows within <c>maxTotalSeconds</c> (default 90s), and orders
    /// the resulting cuts chronologically for VHS newsreel playback.
    /// </summary>
    internal static class NewsreelDirectorLogic
    {
        public const float DefaultMaxTotalSeconds = 90f;
        public const float DefaultCutDurationSec = 6.0f;
        public const float MinCutDurationSec = 3.0f;
        public const float DefaultLeadInSec = 2.0f;
        public const float CameraStandoffMeters = 180f;

        public static List<NewsreelCut> BuildHighlightCuts(
            IReadOnlyList<RbbCombatEvent> events,
            float maxTotalSeconds = DefaultMaxTotalSeconds)
        {
            var result = new List<NewsreelCut>();
            if (events == null || events.Count == 0 || float.IsNaN(maxTotalSeconds) || float.IsInfinity(maxTotalSeconds) || maxTotalSeconds <= 0f)
                return result;

            var validEvents = new List<(RbbCombatEvent Event, float Score)>(events.Count);
            for (int i = 0; i < events.Count; i++)
            {
                RbbCombatEvent ev = events[i];
                if (float.IsNaN(ev.TimeSec) || float.IsInfinity(ev.TimeSec) || ev.TimeSec < 0f)
                    continue;
                if (float.IsNaN(ev.TargetPos.X) || float.IsNaN(ev.TargetPos.Z))
                    continue;

                float score = ScoreEvent(ev);
                if (score > 0f)
                {
                    validEvents.Add((ev, score));
                }
            }

            if (validEvents.Count == 0)
                return result;

            validEvents.Sort((a, b) => a.Event.TimeSec.CompareTo(b.Event.TimeSec));

            float targetDuration = Math.Min(DefaultCutDurationSec, maxTotalSeconds);
            float minDuration = Math.Min(MinCutDurationSec, targetDuration);
            float leadIn = Math.Min(DefaultLeadInSec, targetDuration * 0.35f);

            float remainingBudget = maxTotalSeconds;

            while (remainingBudget >= minDuration - 1e-4f)
            {
                float desiredDuration = Math.Min(targetDuration, remainingBudget);
                if (desiredDuration < minDuration - 1e-4f)
                    break;

                bool foundCandidate = false;
                NewsreelCut bestCandidate = default;

                for (int i = 0; i < validEvents.Count; i++)
                {
                    float anchorTime = validEvents[i].Event.TimeSec;
                    if (IsTimestampInsideAnyCut(anchorTime, result))
                        continue;

                    if (!TryFitNonOverlappingWindow(
                        anchorTime,
                        desiredDuration,
                        minDuration,
                        leadIn,
                        result,
                        out float winStart,
                        out float winEnd))
                    {
                        continue;
                    }

                    NewsreelCut candidate = BuildCutForWindow(validEvents, winStart, winEnd);
                    if (candidate.EventCount <= 0 || candidate.IntensityScore <= 0f)
                        continue;

                    if (!foundCandidate
                        || candidate.IntensityScore > bestCandidate.IntensityScore + 1e-4f
                        || (Math.Abs(candidate.IntensityScore - bestCandidate.IntensityScore) <= 1e-4f
                            && candidate.StartTimeSec < bestCandidate.StartTimeSec))
                    {
                        bestCandidate = candidate;
                        foundCandidate = true;
                    }
                }

                if (!foundCandidate)
                    break;

                result.Add(bestCandidate);
                remainingBudget -= bestCandidate.DurationSec;
            }

            // Sort selected peak cuts chronologically for battle-narrative VHS playback
            result.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            return result;
        }

        public static float ScoreEvent(RbbCombatEvent ev)
        {
            float baseScore;
            switch (ev.Kind)
            {
                case eRbbCombatEventKind.PlatoonWiped:
                    baseScore = 100f;
                    break;
                case eRbbCombatEventKind.AirDowned:
                    baseScore = 85f;
                    break;
                case eRbbCombatEventKind.UnitKill:
                    baseScore = 45f;
                    break;
                case eRbbCombatEventKind.ArtilleryImpact:
                    baseScore = 25f;
                    break;
                case eRbbCombatEventKind.DamageHit:
                default:
                    baseScore = 8f;
                    break;
            }

            float categoryBonus;
            switch (ev.BallisticCategory)
            {
                case eRbbBallisticCategory.Atgm:
                case eRbbBallisticCategory.AntiAir:
                    categoryBonus = 10f;
                    break;
                case eRbbBallisticCategory.KineticSabot:
                    categoryBonus = 8f;
                    break;
                case eRbbBallisticCategory.HighExplosive:
                    categoryBonus = 5f;
                    break;
                default:
                    categoryBonus = 0f;
                    break;
            }

            float dmg = float.IsNaN(ev.DamageAmount) || float.IsInfinity(ev.DamageAmount) || ev.DamageAmount < 0f
                ? 0f
                : Math.Min(50f, ev.DamageAmount * 0.5f);

            return baseScore + categoryBonus + dmg;
        }

        private static bool IsTimestampInsideAnyCut(float timeSec, List<NewsreelCut> existingCuts)
        {
            for (int i = 0; i < existingCuts.Count; i++)
            {
                NewsreelCut c = existingCuts[i];
                if (timeSec >= c.StartTimeSec && timeSec <= c.EndTimeSec)
                    return true;
            }
            return false;
        }

        private static bool TryFitNonOverlappingWindow(
            float anchorTime,
            float desiredDuration,
            float minDuration,
            float leadIn,
            List<NewsreelCut> existingCuts,
            out float winStart,
            out float winEnd)
        {
            // Find the tightest free interval [lowerBound, upperBound] around anchorTime
            float lowerBound = 0f;
            float upperBound = float.PositiveInfinity;

            for (int i = 0; i < existingCuts.Count; i++)
            {
                NewsreelCut cut = existingCuts[i];
                if (cut.EndTimeSec <= anchorTime && cut.EndTimeSec > lowerBound)
                {
                    lowerBound = cut.EndTimeSec;
                }
                else if (cut.StartTimeSec >= anchorTime && cut.StartTimeSec < upperBound)
                {
                    upperBound = cut.StartTimeSec;
                }
                else if (anchorTime > cut.StartTimeSec && anchorTime < cut.EndTimeSec)
                {
                    winStart = 0f;
                    winEnd = 0f;
                    return false;
                }
            }

            float availableSpan = upperBound - lowerBound;
            if (availableSpan < minDuration - 1e-4f)
            {
                winStart = 0f;
                winEnd = 0f;
                return false;
            }

            float actualDuration = Math.Min(desiredDuration, availableSpan);
            winStart = anchorTime - Math.Min(leadIn, actualDuration * 0.4f);

            if (winStart < lowerBound)
            {
                winStart = lowerBound;
            }
            if (winStart + actualDuration > upperBound)
            {
                winStart = upperBound - actualDuration;
                if (winStart < lowerBound)
                    winStart = lowerBound;
            }

            winEnd = winStart + actualDuration;
            return winEnd > winStart && (winEnd - winStart) >= minDuration - 1e-4f;
        }

        private static NewsreelCut BuildCutForWindow(
            List<(RbbCombatEvent Event, float Score)> sortedEvents,
            float winStart,
            float winEnd)
        {
            float totalScore = 0f;
            float weightedX = 0f;
            float weightedZ = 0f;
            float weightedAlt = 0f;
            int count = 0;

            float bestSingleScore = -1f;
            RbbCombatEvent peakEvent = default;

            for (int i = 0; i < sortedEvents.Count; i++)
            {
                RbbCombatEvent ev = sortedEvents[i].Event;
                if (ev.TimeSec < winStart - 1e-5f)
                    continue;
                if (ev.TimeSec > winEnd + 1e-5f)
                    break;

                float s = sortedEvents[i].Score;
                totalScore += s;
                weightedX += ev.TargetPos.X * s;
                weightedZ += ev.TargetPos.Z * s;
                weightedAlt += ev.TargetAltMeters * s;
                count++;

                if (s > bestSingleScore)
                {
                    bestSingleScore = s;
                    peakEvent = ev;
                }
            }

            if (count == 0 || totalScore <= 0f)
                return default;

            var focusPos = new Float2(weightedX / totalScore, weightedZ / totalScore);
            float focusAlt = weightedAlt / totalScore;

            Float2 lookFromHint;
            if (peakEvent.HasShooterOrigin)
            {
                Float2 toShooter = peakEvent.ShooterPos - focusPos;
                if (toShooter.LengthSq > 25f)
                {
                    // Offset slightly flank-ward of the incoming shot axis for dramatic 1989 newsreel framing
                    Float2 dir = toShooter.Normalized().RotateRad(0.35f);
                    lookFromHint = focusPos + dir * CameraStandoffMeters;
                }
                else
                {
                    lookFromHint = focusPos + new Float2(-125f, -125f);
                }
            }
            else
            {
                lookFromHint = focusPos + new Float2(-125f, -125f);
            }

            return new NewsreelCut(
                startTimeSec: winStart,
                endTimeSec: winEnd,
                peakTimeSec: peakEvent.TimeSec,
                intensityScore: totalScore,
                focusPosition: focusPos,
                focusAltitudeMeters: focusAlt,
                cameraLookFromHint: lookFromHint,
                headlineEventKind: peakEvent.Kind,
                primaryTargetUnitId: peakEvent.TargetUnitId,
                eventCount: count);
        }
    }
}
