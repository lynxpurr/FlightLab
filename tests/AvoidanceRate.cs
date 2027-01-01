using FlightLab;
using Bounds = SmallDiscBounds.Range;

static partial class ExplorationBatch
{
    enum RateRule { Pixels, DriftRate, Quarter }
    enum RateState { BelowOrEqual, Above, Uncertain, Unavailable }
    readonly record struct RateSpan(decimal Low, decimal High)
    {
        public RateState Compare(int n, RateRule rule)
        {
            // Compare in pixel units without rounding a repeating rate.
            (decimal factor, decimal limit) = rule switch
            {
                RateRule.Pixels => (1m, DriftLimit),
                RateRule.DriftRate => (480m, 7 * (n - 8)),
                RateRule.Quarter => (80m, n - 8),
                _ => throw new ArgumentOutOfRangeException(nameof(rule))
            };
            if (Low * factor > limit || High * factor < -limit) return RateState.Above;
            return Low * factor >= -limit && High * factor <= limit
                ? RateState.BelowOrEqual : RateState.Uncertain;
        }
    }

    // No access to the observer's frame, pose, projection or layout.
    // Retain only the first sum and a ring of eight most recent stereo centres.
    sealed class RateHistory(int resolution)
    {
        readonly Bounds[] ring = new Bounds[8];
        Bounds first;
        int count;
        public bool Available { get; private set; } = true;
        public int Boxes { get; private set; }

        public RateSpan? Add(int tick, Exposure? delivered)
        {
            if (tick != ++count * Exploration.WindowSteps ||
                delivered != null && delivered.Tick != tick - VisualSensor.Delay)
                throw new InvalidDataException("AF-04 rate delivery clock");
            if (!Available) return null;
            Bounds? centre = null;
            if (delivered != null)
            {
                centre = EstimateEyes(delivered, resolution, out int boxes).Centre;
                Boxes += boxes;
            }
            if (!centre.HasValue)
            {
                Available = false;
                return null;
            }
            var c = centre.Value;
            if (count <= 8) first = new(first.Low + c.Low, first.High + c.High);
            ring[(count - 1) % 8] = c;
            if (count < 23) return null;
            double low = 0, high = 0;
            foreach (var r in ring) { low += r.Low; high += r.High; }
            return new((decimal)((low - first.High) / 8), (decimal)((high - first.Low) / 8));
        }
    }

    sealed record RateChoice(int Window, RateSpan? Shift, RateState State)
    {
        public bool Suppressed => State == RateState.Above;
    }

    sealed class RateDecision(RateRule rule, bool extend)
    {
        public RateChoice? Choice { get; private set; }
        int next = 23;
        public RateChoice? Decide(int n, RateSpan? shift)
        {
            if (Choice != null) return Choice;
            if (n != next++) throw new InvalidDataException("AF-04 rate decision clock");
            var state = shift?.Compare(n, rule) ?? RateState.Unavailable;
            if (extend && state == RateState.Uncertain && n < 32) return null;
            return Choice = new(n, shift, state);
        }
    }
}
