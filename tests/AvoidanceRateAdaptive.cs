using FlightLab;

static partial class ExplorationBatch
{
    enum WaitPolicy { Adaptive, EqualTime }
    enum WaitFailure { View, MissingEye, Unbounded }

    // One instance per run. The control estimates its own stopping time
    // even when it will ignore the sign of the final decision.
    sealed class AdaptiveWait(Guid session, ViewMode view, WaitPolicy policy)
    {
        readonly RateHistory? history = view == ViewMode.Full ? new(256) : null;
        readonly RateDecision decision = new(RateRule.Quarter, true);
        int next = 1;

        public RateChoice? Choice => decision.Choice;
        public bool Waiting => Choice == null;
        public bool Suppressed => Waiting || policy == WaitPolicy.Adaptive && Choice!.State == RateState.Above;
        public int? FirstUncertain { get; private set; }
        public int? FailedAt { get; private set; }
        public WaitFailure? Failure { get; private set; }
        public OpenEnd? End { get; private set; }

        public RateSpan? Deliver(Guid id, int n, int tick, Exposure? image)
        {
            if (End != null || id == Guid.Empty || id != session || n != next || tick != n * Exploration.WindowSteps ||
                image == null || image.Tick != tick - VisualSensor.Delay)
                throw new InvalidDataException("AF-04 adaptive delivery clock or session");
            next++;
            if (!Waiting) return null;

            RateSpan? span = null;
            if (Failure == null)
            {
                if (history == null) Failure = WaitFailure.View;
                else if (image.Left == null || image.Right == null) Failure = WaitFailure.MissingEye;
                else
                {
                    span = history.Add(tick, image);
                    if (!history.Available) Failure = WaitFailure.Unbounded;
                }
                if (Failure != null) FailedAt = n;
            }
            if (n >= 23 && decision.Decide(n, span) == null) FirstUncertain ??= n;
            return span;
        }

        public void Finish(OpenEnd end)
        {
            if (End != null) throw new InvalidDataException("AF-04 duplicate end");
            End = end;
        }
    }
}
