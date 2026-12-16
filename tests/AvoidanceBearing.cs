using FlightLab;

static partial class ExplorationBatch
{
    const string BearingProtocol = "FLY-003/af-04-bearing-v4";
    const string BearingPlanHash = "47608D8FA998181A8A4F1D7376C986462F646EA12391E7B8160B068CCA9029D0";
    const int BearingDecision = 32 * Exploration.WindowSteps;
    const decimal DriftLimit = .35m;

    enum BearingMode { Off, Wait, Drift, Wait23, Early, Rate }
    static int DecisionTick(BearingMode mode) =>
        mode is BearingMode.Wait23 or BearingMode.Early or BearingMode.Rate ? 23 * Exploration.WindowSteps : BearingDecision;
    static bool UsesDrift(BearingMode mode) => mode is BearingMode.Drift or BearingMode.Early or BearingMode.Rate;
    sealed record BearingSample(int Tick, bool Waiting, bool Suppressed, bool StereoHistory,
        decimal? ChangePx, double RawDirection, double RawMotion)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public RateChoice? Rate { get; init; }
    }

    // Only already-delivered stereo readings are eligible. Freeze the
    // decision even if a target later disappears or the vehicle starts turning.
    sealed class BearingHistory(bool measure, int decision = BearingDecision, bool rate = false)
    {
        // Accumulate decimal pixels so eight identical 0.35 shifts stay on
        // the registered inclusive boundary rather than drifting above it.
        readonly RateHistory? history = rate && measure ? new(256) : null;
        readonly RateDecision? policy = rate ? new(RateRule.Quarter, false) : null;
        decimal first, last;
        bool available = measure;
        decimal? change;
        int next;

        public BearingSample Update(int tick, VisualReading? delivered, double direction, double motion, Exposure? pixels = null)
        {
            if (tick != next) throw new InvalidDataException("AF-04 discontinuous bearing history");
            next += Exploration.WindowSteps;
            if (policy != null)
            {
                if (tick > 0 && tick <= decision)
                {
                    var shift = history?.Add(tick, pixels);
                    if (tick == decision) policy.Decide(tick / Exploration.WindowSteps, shift);
                }
                bool pending = tick < decision;
                return new(tick, pending, pending || policy.Choice!.Suppressed, history?.Available == true,
                    null, direction, motion) { Rate = policy.Choice };
            }
            if (available && tick > 0 && tick <= decision)
            {
                if (delivered is { Left: { } l, Right: { } r })
                {
                    if (delivered.Tick != tick - VisualSensor.Delay)
                        throw new InvalidDataException("AF-04 bearing delivery time");
                    int frame = tick / Exploration.WindowSteps;
                    decimal centre = ((decimal)l.X + (decimal)r.X) / 2;
                    if (frame <= 8) first += centre;
                    if (tick > decision - 8 * Exploration.WindowSteps) last += centre;
                    if (tick == decision) change = Math.Abs(last - first) / 8;
                }
                else available = false;
            }
            bool waiting = tick < decision;
            return new(tick, waiting, waiting || change > DriftLimit, available, change, direction, motion);
        }

        public AvoidInput Filter(AvoidInput input, out BearingSample sample)
        {
            sample = Update(input.Request.Tick, input.Delivered, input.Signal[0], input.Signal[1], input.Pixels);
            return sample.Suppressed ? SuppressMotion(input) : input;
        }
    }

    static AvoidInput SuppressMotion(AvoidInput input)
    {
        var signal = input.Signal.ToArray();
        signal[0] = signal[1] = 0;
        return input with { Signal = signal, Pulses = LandmarkControl.Stimulus(signal) };
    }

    static AvoidLayout[] BearingLayouts()
    {
        var blocks = from block in new[] { (F: 590, V: 33), (F: 670, V: 37) }
                     from d in new[] { -4, 4, -39, 39 } select (block.F, block.V, d);
        return blocks.Select((p, i) =>
            new AvoidLayout($"G{i + 1:00}", (float)(p.d - p.F * p.V / 100.0), p.F, p.V, 0, 8)).ToArray();
    }

    static AvoidCase[] BearingPlan(bool timing = false, bool rate = false)
    {
        var modes = new List<(VisualVariant Variant, bool Assist, BearingMode Mode)>
        {
            (VisualVariant.Original, false, BearingMode.Off),
            (VisualVariant.Wide, false, BearingMode.Off),
            (VisualVariant.Wide, true, BearingMode.Off),
            (VisualVariant.Wide, true, BearingMode.Wait),
            (VisualVariant.Wide, true, BearingMode.Drift)
        };
        if (timing || rate)
        {
            modes.Add((VisualVariant.Wide, true, BearingMode.Wait23));
            modes.Add((VisualVariant.Wide, true, BearingMode.Early));
        }
        if (rate) modes.Add((VisualVariant.Wide, true, BearingMode.Rate));
        return (from layout in rate ? RateLayouts() : timing ? TimingLayouts() : BearingLayouts()
         from heading in new[] { 15, -15 } from mode in modes
         from driver in new[] { Pilot.Direct, Pilot.Neural } from view in Enum.GetValues<ViewMode>()
         select new AvoidCase(layout, heading, driver, view)
             { Variant = mode.Variant, Assisted = mode.Assist, Bearing = mode.Mode }).ToArray();
    }

    sealed record BearingPair(bool Conflict, string Control, int ControlComplete, int DriftComplete,
        int ControlPass, int DriftPass, int Gained, int Lost, int LostCompletions, int AddedFailures, bool MeetsTarget);
    sealed record BearingScore(BearingPair[] Pairs, bool MeetsTarget);

    // Both directions must pass, and a single new failure vetoes the comparison.
    static BearingScore ScoreBearing(IReadOnlyDictionary<AvoidCase, (OpenEnd End, RouteResult Result)> rows)
    {
        var pairs = new List<BearingPair>();
        foreach (bool conflict in new[] { true, false })
        foreach (var control in new[] { BearingMode.Off, BearingMode.Wait })
        {
            int aComplete = 0, bComplete = 0, aPass = 0, bPass = 0;
            int gained = 0, lost = 0, lostCompletions = 0, failures = 0;
            foreach (var layout in BearingLayouts().Where(l => Conflict(l) == conflict))
            {
                bool ca = true, cb = true, pa = true, pb = true;
                foreach (int heading in new[] { 15, -15 })
                {
                    (OpenEnd End, bool Pass) Trial(BearingMode mode)
                    {
                        var c = new AvoidCase(layout, heading, Pilot.Neural, ViewMode.Full)
                            { Variant = VisualVariant.Wide, Assisted = true, Bearing = mode };
                        if (!rows.TryGetValue(c, out var row) || row.Result.Conflict != conflict ||
                            row.End is not (OpenEnd.Complete or OpenEnd.Boundary or OpenEnd.Contact))
                            throw new InvalidDataException($"AF-04 missing or invalid bearing result {c.Name()}");
                        return (row.End, row.End == OpenEnd.Complete &&
                            (conflict ? row.Result.RecoveredStep != null : row.Result.ExcessTurn == false));
                    }
                    var a = Trial(control);
                    var b = Trial(BearingMode.Drift);
                    ca &= a.End == OpenEnd.Complete;
                    cb &= b.End == OpenEnd.Complete;
                    pa &= a.Pass;
                    pb &= b.Pass;
                    if (b.End != OpenEnd.Complete && b.End != a.End) failures++;
                }
                if (ca) aComplete++;
                if (cb) bComplete++;
                if (pa) aPass++;
                if (pb) bPass++;
                if (ca && !cb) lostCompletions++;
                if (pa && !pb) lost++;
                if (!pa && pb) gained++;
            }
            bool passes = conflict ? bPass >= 3 && lost == 0 : gained - lost >= 2;
            pairs.Add(new(conflict, control == BearingMode.Off ? "Return" : "Wait", aComplete, bComplete,
                aPass, bPass, gained, lost, lostCompletions, failures, passes && lostCompletions == 0 && failures == 0));
        }
        return new(pairs.ToArray(), pairs.All(p => p.MeetsTarget));
    }
}
