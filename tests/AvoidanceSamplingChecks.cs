using FlightLab;

static partial class ExplorationBatch
{
    static void SamplingChecks(string root, string dir, Action<string, bool> check)
    {
        // Already-seen geometry. Only the shared waiting interval matters.
        var c = new AvoidCase(TimingLayouts().Single(l => l.Name == "T03"), 15, Pilot.Rule, ViewMode.Full)
            { Variant = VisualVariant.Wide, Assisted = true, Bearing = BearingMode.Drift };
        AvoidTrace Fly(AvoidCase trial) => AvoidFlight(root, dir, trial, null, null, null, RouteSteps);
        var trace = Fly(c);
        var early = Fly(c with { Bearing = BearingMode.Early });
        var times = ObservationTimes(c, trace, early);
        var mirror = c with { Heading = -15 };
        var opposite = ObservationTimes(mirror, Fly(mirror), null);
        check("sampling keeps exposure, delivery, interval and actual gates separate",
            times.Length == 17 && times[0] is { Window: 16, IntervalSeconds: .4m } &&
            times[7] is { ExposureStep: 132, DeliveryStep: 138, DeliverySeconds: 1.15m, IntervalSeconds: .75m } &&
            times[^1] is { ExposureStep: 186, DeliveryStep: 192, DeliverySeconds: 1.6m, IntervalSeconds: 1.2m } &&
            times.All(t => t.DriftSuppressed == (t.Window == 32 ? trace.Bearings![32].Suppressed : (bool?)null) &&
                t.EarlySuppressed == (t.Window == 23 ? early.Bearings![23].Suppressed : (bool?)null)) &&
            opposite.All(t => t.EarlySuppressed == null));
        check("signed drift, rate, bias and mirror on a shared history",
            times[7].Projected.SignedPx < 0 && times[7].Delivered.SignedPx < 0 &&
            times.Zip(opposite).All(p => Math.Abs(p.First.Delivered.SignedPx + p.Second.Delivered.SignedPx) < 1e-9m &&
                Math.Abs(p.First.Projected.SignedPx + p.Second.Projected.SignedPx) < .00001m) &&
            times.All(t => t.Delivered.SignedPxPerSecond == t.Delivered.SignedPx / t.IntervalSeconds &&
                t.BiasPx == t.Delivered.SignedPx - t.Projected.SignedPx));
        check("sampling uses strict absolute pixel threshold, never rate",
            new DriftReading(-.35m, -1) is { MarginPx: 0, Above: false } &&
            new DriftReading(.35001m, .3m).Above && new DriftReading(-.35001m, -.3m).Above);

        var later = early.Inputs.ToList();
        later[23] = later[23] with { Captured = new(138, null, null) };
        check("unused Early exposure at the decision cannot affect any Drift reading",
            ObservationTimes(c, trace, early with { Inputs = later }).SequenceEqual(times));

        bool Reject(AvoidTrace changed, AvoidCase trial)
        {
            try { ObservationTimes(trial, changed, null); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        var inputs = trace.Inputs.ToList();
        inputs[22] = inputs[22] with { Captured = inputs[22].Captured with { Tick = 138 } };
        var world = trace.World.ToList();
        world[132] = world[138];
        check("sampling rejects swapped ticks and single-frame input",
            Reject(trace with { Inputs = inputs }, c) && Reject(trace with { World = world }, c) &&
            Reject(trace, c with { View = ViewMode.Image }));
    }
}
