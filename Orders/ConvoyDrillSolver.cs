using System;
using System.Collections.Generic;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Feature 1.2 Pure-C# Headless Solver:
    /// - Computes exact 300m arc-length follower slots along a leader's 25m road breadcrumb polyline.
    /// - Enforces Under-Actual-Fire scatter gating (ignores passive enemy spotting; triggers strictly on
    ///   sustained underFireStatus or actual damage received in the last 2 seconds).
    /// - Computes alternating left/right (+/-135m) lateral battle-line scatter slots orthogonal to incoming threat bearing.
    /// - Zero UnityEngine dependencies so unit tests execute directly against production code.
    /// </summary>
    internal static class ConvoyDrillSolver
    {
        public const float DefaultSpacingMeters = 300f;
        public const float DefaultBreadcrumbStepMeters = 25f;
        public const float DefaultLateralScatterMeters = 135f;
        public const float RecentDamageWindowSeconds = 2.0f;

        /// <summary>
        /// Walks backward from the leader's latest breadcrumb (<c>leaderBreadcrumbs[Count - 1]</c>) toward the oldest
        /// tail breadcrumb (<c>leaderBreadcrumbs[0]</c>), placing follower <c>k</c> at exact arc-length
        /// <c>(k + 1) * spacingMeters</c> behind the leader. If recorded arc-length is shorter than the requested
        /// interval (e.g. immediately after engaging convoy mode), extrapolates rearward along the tail tangent.
        /// </summary>
        public static Float2[] ComputeConvoyTrailPositions(
            IReadOnlyList<Float2> leaderBreadcrumbs,
            int followerCount,
            float spacingMeters = DefaultSpacingMeters)
        {
            if (followerCount <= 0)
                return Array.Empty<Float2>();

            var slots = new Float2[followerCount];
            if (leaderBreadcrumbs == null || leaderBreadcrumbs.Count == 0)
                return slots;

            if (leaderBreadcrumbs.Count == 1)
            {
                Float2 only = leaderBreadcrumbs[0];
                for (int i = 0; i < followerCount; i++)
                    slots[i] = only;
                return slots;
            }

            float interval = spacingMeters > 1f ? spacingMeters : 1f;

            // Determine rearward tangent at the oldest breadcrumb [0] for clean initial extrapolation
            Float2 tailBackDir = Float2.Zero;
            Float2 tailPt = leaderBreadcrumbs[0];
            for (int i = 1; i < leaderBreadcrumbs.Count; i++)
            {
                Float2 delta = tailPt - leaderBreadcrumbs[i];
                if (delta.LengthSq > 1e-4f)
                {
                    tailBackDir = delta.Normalized();
                    break;
                }
            }

            int segHeadIdx = leaderBreadcrumbs.Count - 1;
            float accumulatedBeforeSeg = 0f;

            for (int f = 0; f < followerCount; f++)
            {
                float targetBackDist = (f + 1) * interval;

                while (segHeadIdx > 0)
                {
                    Float2 a = leaderBreadcrumbs[segHeadIdx];
                    Float2 b = leaderBreadcrumbs[segHeadIdx - 1];
                    float segLen = Float2.Distance(a, b);

                    if (segLen <= 1e-5f)
                    {
                        segHeadIdx--;
                        continue;
                    }

                    if (accumulatedBeforeSeg + segLen >= targetBackDist - 1e-4f)
                    {
                        float withinSeg = targetBackDist - accumulatedBeforeSeg;
                        float t = Clamp01(withinSeg / segLen);
                        slots[f] = a + (b - a) * t;
                        break;
                    }

                    accumulatedBeforeSeg += segLen;
                    segHeadIdx--;
                }

                if (segHeadIdx == 0)
                {
                    float remaining = Math.Max(0f, targetBackDist - accumulatedBeforeSeg);
                    slots[f] = tailBackDir.LengthSq > 0.5f
                        ? (tailPt + tailBackDir * remaining)
                        : tailPt;
                }
            }

            return slots;
        }

        /// <summary>
        /// Review Focus #3: Returns true ONLY when at least one convoy member is under actual incoming fire
        /// (<paramref name="anyMemberUnderFireStatus"/>) or suffered actual damage within the last 2 seconds
        /// (<paramref name="anyMemberDamagedLast2Sec"/>). Passive enemy spotting
        /// (<paramref name="anyMemberMerelySpottedEnemy"/>) MUST NEVER break up a road-march column.
        /// </summary>
        public static bool ShouldTriggerUnderFireScatter(
            bool anyMemberUnderFireStatus,
            bool anyMemberDamagedLast2Sec,
            bool anyMemberMerelySpottedEnemy)
        {
            _ = anyMemberMerelySpottedEnemy;
            return anyMemberUnderFireStatus || anyMemberDamagedLast2Sec;
        }

        /// <summary>
        /// Computes alternating left/right (+/-<paramref name="lateralOffsetMeters"/>) battle-line scatter slots
        /// orthogonal to <paramref name="incomingThreatDir"/> so road-bound platoons immediately break out of
        /// artillery/ambush kill-zones facing the threat.
        /// </summary>
        public static Float2[] ComputeLateralScatterSlots(
            Float2[] currentMemberPositions,
            Float2 incomingThreatDir,
            float lateralOffsetMeters = DefaultLateralScatterMeters)
        {
            if (currentMemberPositions == null || currentMemberPositions.Length == 0)
                return Array.Empty<Float2>();

            float offset = Math.Abs(lateralOffsetMeters);
            Float2 threatUnit = incomingThreatDir.Normalized();

            if (threatUnit.LengthSq < 1e-6f)
            {
                if (currentMemberPositions.Length >= 2)
                {
                    threatUnit = (currentMemberPositions[0] - currentMemberPositions[currentMemberPositions.Length - 1]).Normalized();
                }
                if (threatUnit.LengthSq < 1e-6f)
                {
                    threatUnit = new Float2(0f, 1f);
                }
            }

            // Unit vector orthogonal (90 deg right in XZ ground plane) to incomingThreatDir
            var rightPerp = new Float2(threatUnit.Z, -threatUnit.X);

            var slots = new Float2[currentMemberPositions.Length];
            for (int i = 0; i < currentMemberPositions.Length; i++)
            {
                float sideSign = (i & 1) == 0 ? 1f : -1f;
                slots[i] = currentMemberPositions[i] + rightPerp * (sideSign * offset);
            }

            return slots;
        }

        /// <summary>
        /// Appends a new leader breadcrumb when the leader has moved at least <paramref name="minStepMeters"/> (25m),
        /// subdividing large leaps and pruning excess tail history beyond <c>(maxFollowers + 2) * spacingMeters</c>.
        /// </summary>
        public static bool TryAppendLeaderBreadcrumb(
            List<Float2> breadcrumbs,
            Float2 currentLeaderPos,
            int maxFollowers,
            float minStepMeters = DefaultBreadcrumbStepMeters,
            float spacingMeters = DefaultSpacingMeters)
        {
            if (breadcrumbs == null)
                return false;

            float step = minStepMeters > 2f ? minStepMeters : DefaultBreadcrumbStepMeters;
            if (breadcrumbs.Count == 0)
            {
                breadcrumbs.Add(currentLeaderPos);
                return true;
            }

            Float2 last = breadcrumbs[breadcrumbs.Count - 1];
            Float2 delta = currentLeaderPos - last;
            float dist = delta.Length;
            if (dist < step)
                return false;

            if (dist >= step * 2f)
            {
                int subSegments = Math.Min(64, (int)Math.Floor(dist / step));
                Float2 dir = delta / dist;
                for (int s = 1; s < subSegments; s++)
                {
                    breadcrumbs.Add(last + dir * (s * step));
                }
            }

            breadcrumbs.Add(currentLeaderPos);
            TrimTailBreadcrumbs(breadcrumbs, maxFollowers, spacingMeters);
            return true;
        }

        /// <summary>
        /// Smooth proportional speed factor [0..1] for trailers so fast-moving columns maintain 300m intervals
        /// without accordion-bunching behind a slower or halting leader.
        /// </summary>
        public static float ComputeFollowerSpeedFactor(
            float gapToAheadMeters,
            float distToSlotMeters,
            bool leaderIsMoving,
            float spacingMeters = DefaultSpacingMeters)
        {
            float interval = spacingMeters > 1f ? spacingMeters : DefaultSpacingMeters;

            if (!leaderIsMoving)
            {
                if (gapToAheadMeters <= interval * 0.94f || distToSlotMeters <= 20f)
                    return 0f;

                float settleRamp = Clamp01((distToSlotMeters - 20f) / 100f);
                return Math.Min(0.85f, Math.Max(0.18f, settleRamp));
            }

            float ratio = gapToAheadMeters / interval;
            if (ratio < 0.35f)
                return 0.15f;

            if (ratio < 0.95f)
            {
                float t = (ratio - 0.35f) / 0.60f;
                return 0.15f + t * 0.80f;
            }

            if (ratio <= 1.10f)
            {
                float t = (ratio - 0.95f) / 0.15f;
                return 0.95f + t * 0.05f;
            }

            return 1.0f;
        }

        /// <summary>
        /// Projects <paramref name="memberPos"/> onto the leader's breadcrumb polyline (including rearward tail
        /// extrapolation) and returns its arc-length depth in meters behind the leader head (<c>breadcrumbs[Count - 1]</c>).
        /// </summary>
        public static float MeasureArcDepthBehindLeader(
            IReadOnlyList<Float2> leaderBreadcrumbs,
            Float2 memberPos)
        {
            if (leaderBreadcrumbs == null || leaderBreadcrumbs.Count == 0)
                return 0f;

            if (leaderBreadcrumbs.Count == 1)
                return Float2.Distance(leaderBreadcrumbs[0], memberPos);

            float bestDistSq = float.MaxValue;
            float bestArcDepth = 0f;
            float accumulated = 0f;

            for (int i = leaderBreadcrumbs.Count - 1; i > 0; i--)
            {
                Float2 a = leaderBreadcrumbs[i];
                Float2 b = leaderBreadcrumbs[i - 1];
                Float2 ab = b - a;
                float segLenSq = ab.LengthSq;
                if (segLenSq <= 1e-8f)
                    continue;

                float segLen = (float)Math.Sqrt(segLenSq);
                float t = Clamp01(Float2.Dot(memberPos - a, ab) / segLenSq);
                Float2 proj = a + ab * t;
                float dSq = Float2.DistanceSq(memberPos, proj);

                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestArcDepth = accumulated + t * segLen;
                }

                accumulated += segLen;
            }

            // Check rearward extrapolation beyond the oldest tail breadcrumb [0]
            Float2 tailPt = leaderBreadcrumbs[0];
            for (int i = 1; i < leaderBreadcrumbs.Count; i++)
            {
                Float2 delta = tailPt - leaderBreadcrumbs[i];
                if (delta.LengthSq > 1e-4f)
                {
                    Float2 tailBackDir = delta.Normalized();
                    float beyond = Float2.Dot(memberPos - tailPt, tailBackDir);
                    if (beyond > 0f)
                    {
                        Float2 proj = tailPt + tailBackDir * beyond;
                        float dSq = Float2.DistanceSq(memberPos, proj);
                        if (dSq <= bestDistSq + 1e-3f)
                        {
                            bestArcDepth = accumulated + beyond;
                        }
                    }
                    break;
                }
            }

            return bestArcDepth;
        }

        private static void TrimTailBreadcrumbs(List<Float2> breadcrumbs, int maxFollowers, float spacingMeters)
        {
            float interval = spacingMeters > 1f ? spacingMeters : DefaultSpacingMeters;
            float retainMeters = (Math.Max(1, maxFollowers) + 2) * interval;

            float totalLen = 0f;
            int keepFromIndex = 0;
            for (int i = breadcrumbs.Count - 1; i > 0; i--)
            {
                totalLen += Float2.Distance(breadcrumbs[i], breadcrumbs[i - 1]);
                if (totalLen >= retainMeters)
                {
                    keepFromIndex = i - 1;
                    break;
                }
            }

            if (keepFromIndex > 0)
            {
                breadcrumbs.RemoveRange(0, keepFromIndex);
            }
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }
    }
}
