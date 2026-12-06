using System;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal enum OverlayReadiness { Hidden, Waiting, Ready }

    internal sealed class OverlayStability
    {
        internal const int ObservationTimeout = 1500;
        private const int SettleTime = 320;
        private const int RecoverySettleTime = 560;
        private const int InteractiveTimeout = 950;
        private const int UncertainHoldTime = 720;

        private (string Match, int Round)? candidate, presented;
        private long firstCandidateAt, recentCandidateAt, presentedAt;
        private int samples;
        private bool confirmed;
        private bool recovering;
        private string animationMatch;
        private int lastAnimatedRound;

        internal void Observe(FrameObservation frame, bool confirmedBattle, long now, bool waitingForFrame = false)
        {
            if (!frame.Foreground || frame.Phase == FramePhase.Rest || frame.Phase == FramePhase.Setup || frame.Phase == FramePhase.Settlement)
            {
                Suspend();
                return;
            }

            if (frame.Phase != FramePhase.AutoBattle || !frame.Round.HasValue || string.IsNullOrWhiteSpace(frame.MatchId) ||
                (!frame.CounterTrusted && !frame.PracticeAllowed))
            {
                if (!waitingForFrame)
                {
                    recovering |= presented.HasValue;
                    presented = null;
                }
                candidate = null;
                confirmed = false;
                return;
            }

            var key = (Match: frame.MatchId, Round: frame.Round.Value);
            if (candidate != key || now - recentCandidateAt > ObservationTimeout)
            {
                candidate = key;
                firstCandidateAt = now;
                samples = 0;
            }
            samples = Math.Min(3, samples + 1);
            recentCandidateAt = now;
            confirmed = confirmedBattle;
            if (confirmed && presented == key) presentedAt = now;
        }

        internal OverlayReadiness GetReadiness(long now, bool currentlyVisible)
        {
            int settleTime = recovering ? RecoverySettleTime : SettleTime;
            if (candidate.HasValue && confirmed && samples >= 3 && recentCandidateAt - firstCandidateAt >= settleTime &&
                now - recentCandidateAt <= InteractiveTimeout)
                return OverlayReadiness.Ready;

            int holdTime = candidate.HasValue && presented == candidate && confirmed ? ObservationTimeout : UncertainHoldTime;
            return currentlyVisible && presented.HasValue && now - presentedAt <= holdTime
                ? OverlayReadiness.Waiting : OverlayReadiness.Hidden;
        }

        internal bool ShouldAnimate => candidate.HasValue &&
            (candidate.Value.Match != animationMatch || candidate.Value.Round > lastAnimatedRound);

        internal void MarkPresented()
        {
            if (!candidate.HasValue) return;
            if (ShouldAnimate)
            {
                animationMatch = candidate.Value.Match;
                lastAnimatedRound = candidate.Value.Round;
            }
            presented = candidate;
            presentedAt = recentCandidateAt;
            recovering = false;
        }

        internal void Suspend()
        {
            candidate = null;
            presented = null;
            confirmed = false;
            recovering = false;
        }
    }
}
