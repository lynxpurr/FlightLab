using FlightLab;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    static void AdaptiveChecks(string root, Action<string, bool> check)
    {
        // Every eight-window mean touches the growing threshold until the
        // selected delivery moves the spot by one pixel in either direction.
        Exposure Image(int n, int sign = 1, int resolve = 33, int change = 0)
        {
            double shift = n < 16 ? 0 : .1875 + .1 * ((n - 16) / 8);
            if (n == resolve) shift += change;
            var eye = VisualSensor.Render(43.2 + sign * shift, 31.6, .7)!;
            return new((n - 1) * 6, eye, eye);
        }
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        foreach (int sign in new[] { -1, 1 })
        {
            var edge = sign > 0 ? new RateSpan(.1875m, .20m) : new RateSpan(-.20m, -.1875m);
            check($"adaptive inclusive interval {sign}", edge.Compare(23, RateRule.Quarter) == RateState.Uncertain &&
                edge.Compare(24, RateRule.Quarter) == RateState.BelowOrEqual &&
                new RateSpan(-.1875m, .1875m).Compare(23, RateRule.Quarter) == RateState.BelowOrEqual);
            foreach (int change in new[] { -1, 1 })
            foreach (int stop in Enumerable.Range(23, 10))
            {
                var test = new AdaptiveWait(a, ViewMode.Full, WaitPolicy.Adaptive);
                var control = new AdaptiveWait(b, ViewMode.Full, WaitPolicy.EqualTime);
                bool valid = test.Waiting && test.Suppressed && control.Suppressed;
                for (int n = 1; n <= stop; n++)
                {
                    void Push(AdaptiveWait path, Guid id) => path.Deliver(id, n, 6 * n, Image(n, sign, stop, change));
                    if (n % 2 == 0) { Push(test, a); Push(control, b); }
                    else { Push(control, b); Push(test, a); }
                    valid &= test.Choice == control.Choice && test.Waiting == (n < stop) &&
                        test.Suppressed == (n < stop || change > 0) && control.Suppressed == (n < stop);
                }
                var locked = test.Choice;
                test.Deliver(a, stop + 1, 6 * (stop + 1), new(stop * 6, null, null));
                control.Deliver(b, stop + 1, 6 * (stop + 1), Image(stop + 1, -sign, stop + 1, -change));
                check($"adaptive stereo {sign} first decision {stop} change {change}", valid &&
                    locked?.Window == stop && locked.State == (change > 0 ? RateState.Above : RateState.BelowOrEqual) &&
                    test.FirstUncertain == (stop == 23 ? null : 23) && test.Choice == locked && control.Choice == locked &&
                    test.Failure == null && test.Suppressed == (change > 0) && !control.Suppressed);
            }
        }

        AdaptiveWait Series(ViewMode view, int last, int gap = 0, bool clipped = false,
            WaitPolicy policy = WaitPolicy.Adaptive)
        {
            var session = policy == WaitPolicy.Adaptive ? a : b;
            var path = new AdaptiveWait(session, view, policy);
            for (int n = 1; n <= last; n++)
            {
                var image = Image(n);
                if (n == gap) image = image with { Left = clipped ? image.Left! with { X = 0 } : null };
                path.Deliver(session, n, n * 6, image);
            }
            return path;
        }
        check("adaptive deadline resolves after a final reading", Series(ViewMode.Full, 32) is
            { FirstUncertain: 23, Choice: { Window: 32, State: RateState.Uncertain }, Suppressed: false });
        check("adaptive missing eye and unsupported prefix stop accumulation",
            Enumerable.Range(1, 32).All(n => Series(ViewMode.Full, 32, n) is
                { Failure: WaitFailure.MissingEye, Suppressed: false, Choice.State: RateState.Unavailable } p &&
                p.FailedAt == n && p.Choice.Window == Math.Max(23, n)) &&
            Series(ViewMode.Full, 32, 14, true) is { Failure: WaitFailure.Unbounded, Choice.Window: 23 } &&
            Series(ViewMode.Full, 32, 32, true) is { Failure: WaitFailure.Unbounded, Choice.Window: 32 });
        check("adaptive single and masked bypass estimation even with valid pixels",
            new[] { ViewMode.Image, ViewMode.Blind }.All(v => Series(v, 32) is
                { Failure: WaitFailure.View, Suppressed: false, Choice: { Window: 23, State: RateState.Unavailable } }));
        foreach (var view in Enum.GetValues<ViewMode>())
        {
            bool SameFallback(int gap, bool clipped)
            {
                var path = Series(view, 33, gap, clipped);
                var control = Series(view, 33, gap, clipped, WaitPolicy.EqualTime);
                return path.Choice == control.Choice && path.Failure == control.Failure &&
                    path.FailedAt == control.FailedAt && path.FirstUncertain == control.FirstUncertain &&
                    !path.Suppressed && !control.Suppressed;
            }
            check($"adaptive independent fallback and late lock {view}",
                SameFallback(0, false) && SameFallback(23, false) &&
                SameFallback(25, true) && SameFallback(32, false));
        }
        var early = Series(ViewMode.Full, 24);
        early.Finish(OpenEnd.Contact);
        check("adaptive early stop preserves the pending state", early is
            { End: OpenEnd.Contact, FirstUncertain: 23, Waiting: true, Choice: null });
        bool Reject(AdaptiveWait path, Guid id, int n, int tick, Exposure? image)
        {
            try { path.Deliver(id, n, tick, image); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        var clock = Series(ViewMode.Full, 2);
        check("adaptive delivery rejects missing, repeated, reordered, stale, shifted and post-end records",
            Reject(clock, a, 4, 24, Image(4)) && Reject(clock, a, 2, 12, Image(2)) &&
            Reject(clock, a, 1, 6, Image(1)) && Reject(clock, b, 3, 18, Image(3)) &&
            Reject(clock, a, 3, 12, Image(3)) && Reject(clock, a, 3, 18, Image(4)) &&
            Reject(clock, a, 3, 18, null) && Reject(early, a, 25, 150, Image(25)) &&
            Reject(Series(ViewMode.Full, 32), a, 34, 204, Image(34)));
        clock.Deliver(a, 3, 18, Image(3));
        foreach (bool reverse in new[] { false, true })
        {
            var left = new AdaptiveWait(a, ViewMode.Full, WaitPolicy.EqualTime);
            var right = new AdaptiveWait(b, ViewMode.Full, WaitPolicy.Adaptive);
            for (int n = 1; n <= 32; n++)
            {
                if (reverse) left.Deliver(a, n, n * 6, Image(n, 1, 30, 1));
                right.Deliver(b, n, n * 6, Image(n, 1, 24, -1));
                if (!reverse) left.Deliver(a, n, n * 6, Image(n, 1, 30, 1));
            }
            check($"adaptive fresh independent clocks reverse={reverse}", left.Choice is
                { Window: 30, State: RateState.Above } && right.Choice is { Window: 24, State: RateState.BelowOrEqual } &&
                !left.Suppressed && !right.Suppressed);
        }
        AdaptiveFeedbackChecks(root, check);
    }

    // Short rule-only feedback check on seen layouts. Each side owns the
    // physics, delay line, assist and readout. No scored trial or saved archive.
    static void AdaptiveFeedbackChecks(string root, Action<string, bool> check)
    {
        foreach (var (index, stop) in new[] { (6, 29), (7, 31) })
        {
            var layout = RateLayouts()[index];
            (AvoidTrace Trace, RateChoice? Choice) Run(WaitPolicy policy)
            {
                using var sim = new Exploration(root, 15, 216);
                var obstacle = layout.Place(15)!;
                var gate = new AdaptiveWait(sim.Session, ViewMode.Full, policy);
                var camera = new DelayedVision(false);
                var assist = new HeadingMemory();
                var inputs = new List<AvoidDecision>();
                AvoidFrame Frame() => new(Snapshot(sim.Tick, sim.Plane, sim.End), obstacle.At(sim.Tick), null);
                var world = new List<AvoidFrame> { Frame() };
                while (sim.End == null)
                {
                    var request = sim.Request()!.Value;
                    var input = AvoidInput.Capture(request, sim.Plane, obstacle, ViewMode.Full, camera, VisualVariant.Wide);
                    if (request.Window > 0) gate.Deliver(request.Session, request.Window, request.Tick, input.Pixels);
                    if (gate.Suppressed) input = SuppressMotion(input);
                    var steering = LandmarkControl.Teacher(input.Signal);
                    var nose = sim.Plane.Nose;
                    var heading = assist.Update(Math.Atan2(nose.X, -nose.Z), input.Signal[5] > 0, steering);
                    var decision = input.Decide(steering with { Yaw = steering.Yaw + heading.Correction }, null);
                    inputs.Add(decision);
                    if (!sim.Reply(request, decision.Applied)) throw new InvalidDataException("adaptive reply");
                    for (int i = 0; i < WindowSteps && sim.End == null; i++)
                    {
                        if (!sim.TryStep()) throw new InvalidDataException("adaptive step");
                        world.Add(Frame());
                    }
                }
                var run = new AvoidRun(policy.ToString(), sim.Session, "", sim.Tick, inputs.Count, sim.End.Value,
                    null, null, 0, 0, 0);
                return (new(run, world, inputs), gate.Choice);
            }
            var (test, decision) = Run(WaitPolicy.Adaptive);
            var (control, other) = Run(WaitPolicy.EqualTime);
            RequireCommonCrops(test, control, stop);
            var pair = CompareAvoid(test, control);
            int tick = stop * WindowSteps;
            check($"adaptive rule {layout.Name} decision={stop} pulse={pair.FirstPulse} action={pair.FirstAction} position={pair.FirstPosition}",
                decision == other && decision?.Window == stop && test.Run.Session != control.Run.Session &&
                test.World.Take(tick + 1).SequenceEqual(control.World.Take(tick + 1)) &&
                pair.FirstPulse >= tick && pair.FirstAction > tick && pair.FirstPosition >= pair.FirstAction);
        }
    }
}
