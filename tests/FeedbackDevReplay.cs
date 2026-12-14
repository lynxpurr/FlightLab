using FlightLab;

static partial class FeedbackDev
{
    internal sealed record Result(Solver Engine, string Pilot, string Case, string Kind,
        int? EventTick, int? VisibleTick, int? RecoveryTicks, LevelAxes? TrackingRmse,
        bool MeetsDiagnostic, LevelResult Level);

    // Reconstruct policy decisions and errors from committed frames, without starting either solver.
    static Result Replay(LevelSuite suite, Plan plan, Sample c, Solver engine, LevelGroup pilot,
        Trace trace, Trace? trim) => Replay(suite, plan, c, engine, pilot.ToString(), Baseline(pilot), trace, trim);

    internal static Result Replay(LevelSuite suite, Plan plan, Sample c, Solver engine, string group,
        Policy pilot, Trace trace, Trace? trim)
    {
        var f = suite.Start(suite.Cases.Single(x => x.Id == "trim"));
        var score = new LevelEvaluation(suite);
        var held = default(Controls);
        Require(trace.States.Length is > 1 && trace.States.Length <= suite.Duration + 1 &&
            trace.States[0] == c.Frame(suite, f, group, 0), "Incorrect start or frame count");
        Require(trace.Events.Length == (c.Jump ? 1 : 0), "Missing or duplicate event");
        if (c.Tick > 0)
        {
            int prefix = c.Jump ? c.Tick : c.Tick + 1;
            Require(trim != null && trim.States.Length >= prefix && trace.States.Length >= prefix &&
                trace.States.Take(prefix).SequenceEqual(trim.States.Take(prefix)), "Divergence before disturbance");
            int commands = (prefix + suite.ControlTicks - 1) / suite.ControlTicks;
            Require(trace.Windows.Take(commands).SequenceEqual(trim!.Windows.Take(commands)),
                "Divergent control before disturbance");
        }

        int seq = 0, samples = 0;
        LevelAxes sums = default;
        int? recovery = null;
        JumpRecord? jump = trace.Events.SingleOrDefault();
        int? visible = c.Jump ? (c.Tick + suite.ControlTicks - 1) / suite.ControlTicks * suite.ControlTicks : null;
        if (c.Jump)
            Require(jump?.Tick == c.Tick && jump.VisibleTick == visible && visible < trace.States.Length - 1,
                "Wrong event or observation tick");

        for (int t = 1; t < trace.States.Length; ++t)
        {
            int k = t - 1;
            if (k % suite.ControlTicks == 0)
            {
                var expected = Command.Decide(pilot, c.Observe(suite, f, k), seq, k);
                Require(seq < trace.Windows.Length && trace.Windows[seq] == Json(expected),
                    $"Wrong observation or action at {k}");
                if (k == visible)
                    Require(jump!.Observation != null && expected.Observation.SequenceEqual(jump.Observation),
                        "Wrong first visible observation");
                held = expected.Applied;
                Require(score.Decide(k, held), "Command rejected");
                ++seq;
            }

            string row = trace.States[t];
            if (jump != null && t == c.Tick)
            {
                Require(jump.Before == trim!.States[t] && jump.After == row, "Jump boundary does not match trim or trace");
                Restore(jump.Before);
                c.Event.Apply(f);
                if (engine == Solver.Native) f.Travel = default;
            }
            else Restore(row);
            Check(f, c, t, held);
            Require(row == c.Frame(suite, f, group, t), $"Inconsistent state or reference at {t}");
            var errors = suite.Errors(c.Observe(suite, f, t));
            string? stop = LevelBaseline.Interruption(f);
            score.Commit(t, errors, f.Input, stop);
            Require(stop == null || t == trace.States.Length - 1, "Extra frames after termination");
            if (c.Jump && t >= c.Tick)
            {
                if (errors.Map(Math.Abs).Excess(suite.FinalLimit) == null) recovery ??= t - c.Tick;
                else recovery = null;
            }
            if (c.PeriodTicks > 0 && t > c.Tick)
            {
                sums = sums.Zip(errors, (sum, e) => sum + e * e);
                ++samples;
            }
        }
        Require(seq == trace.Windows.Length, "Extra control records");
        Require(trace.States.Length == suite.Duration + 1 || LevelBaseline.Interruption(f) != null,
            "Truncated trace");

        var result = score.Finish();
        bool complete = result.Steps == suite.Duration && LevelBaseline.Interruption(f) == null;
        if (!complete) recovery = null;
        LevelAxes? tracking = samples > 0 && complete ? sums.Map(s => Math.Sqrt(s / samples)) : null;
        bool met = c.PeriodTicks > 0
            ? tracking is { } rmse && result.Peak.Excess(suite.FullLimit) == null &&
                (c.Kind == "wind" ? rmse.AirspeedMps <= suite.FinalLimit.AirspeedMps :
                    rmse.HeadingDeg <= suite.FinalLimit.HeadingDeg)
            : result.Passed && (!c.Jump || recovery <= plan.RecoveryTicks);
        return new(engine, group, c.Id, c.Kind, jump?.Tick, visible, recovery, tracking, met, result);

        void Restore(string frame)
        {
            int end = frame.LastIndexOf(',');
            Require(end > 0, "Missing reference");
            LevelLog.Restore(frame[..end], f);
        }
    }
}
