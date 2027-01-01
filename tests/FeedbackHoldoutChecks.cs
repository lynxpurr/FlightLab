using FlightLab;
using System.Text.Json.Nodes;

static partial class FlightStudy
{
    static void ValidateBaselines(List<FeedbackDev.Result> rows)
    {
        Guard(rows.Count == 72 && rows.Where(r => r.Kind == "trim").All(r => r.MeetsDiagnostic),
            "Baseline trim gate failed");
        foreach (var g in rows.Where(r => r.Kind != "trim").GroupBy(r => (r.Engine, r.Kind)))
        {
            int n = g.Key.Kind == "pair" ? 8 : 4;
            int r = g.Count(x => x.Pilot == "R" && x.MeetsDiagnostic);
            int z = g.Count(x => x.Pilot == "Z" && x.MeetsDiagnostic);
            Console.WriteLine($"{g.Key} R {r}/{n} Z {z}/{n}");
            Guard(r == n && z < n, "Insufficient baseline separation");
        }
    }

    static void CheckGrid(Registration plan, Trial[] trials) =>
        Guard(trials.SequenceEqual(ScheduleFor(plan)), "Trial count, readout or order changed");

    static void HoldoutChecks(HoldoutContext ctx, Trial[] trials)
    {
        void Reject(string label, Action test)
        {
            try { test(); }
            catch (InvalidDataException) { Console.WriteLine("PASS rejected " + label); return; }
            throw new InvalidDataException("Accepted invalid " + label);
        }
        var plan = ctx.Plan;
        CheckGrid(plan, trials);
        Reject("missing episode", () => CheckGrid(plan, trials[..^1]));
        Reject("duplicate episode", () => CheckGrid(plan, [.. trials[..^1], trials[0]]));
        var copy = trials.ToArray();
        int i = Array.FindIndex(copy, t => t.Pilot == "95201-refit");
        copy[i] = copy[i] with { Pilot = "95201-frozen-B1" };
        Reject("mixed readouts", () => CheckGrid(plan, copy));
        var block = plan.Blocks[0];
        var c = block.Cases[1];
        FeedbackDev.Trace LoadCase(string id)
        {
            var t = trials.Single(x => x.Engine == Solver.Native && x.Pilot == "R" && x.Case == id);
            return ReadHoldout(Path.Combine(ctx.Dir, t.Key), t).Item1;
        }
        var trim = LoadCase(block.Cases[0].Id);
        var trace = LoadCase(c.Id);
        var suite = ctx.Setup.Suite;
        var sample = new FeedbackDev.Plan(plan.Version, plan.RecoveryTicks, block.Cases);
        FeedbackDev.Result Replay(FeedbackDev.Trace t) =>
            FeedbackDev.Replay(suite, sample, c, Solver.Native, LevelGroup.R.ToString(),
                new HoldoutPilot(ctx.Setup, ctx.Direct, "R", Solver.Native, block.Phase, replay: []).Decide, t, trim);
        var baseline = Replay(trace);
        var windows = trace.Windows.ToArray();
        int index = c.Tick / suite.ControlTicks;
        var w = JsonNode.Parse(windows[index])!;
        w["Case"] = c.Id;
        windows[index] = w.ToJsonString();
        Reject("case label in decision", () => Replay(trace with { Windows = windows }));
        w.AsObject().Remove("Case");
        var obs = w["Observation"]!.AsArray();
        obs.Add(block.Seed);
        windows[index] = w.ToJsonString();
        Reject("seed in observation", () => Replay(trace with { Windows = windows }));
        Reject("missing action", () => Replay(trace with { Windows = trace.Windows[..^1] }));
        Reject("missing event", () => Replay(trace with { Events = [] }));
        var missing = new HoldoutPilot(ctx.Setup, ctx.Direct, "direct-refit", Solver.Native, block.Phase, replay: []);
        Reject("missing neural record", () => missing.Decide(suite.Observe(suite.Start(suite.Cases.Single(x => x.Id == "trim")))));
        var tied = baseline with { RecoveryTicks = baseline.RecoveryTicks + plan.TickTolerance };
        var lost = baseline with { MeetsDiagnostic = false, RecoveryTicks = null };
        Guard(HoldoutWinner(plan, baseline, tied) == 0 &&
            HoldoutWinner(plan, baseline, tied with { RecoveryTicks = tied.RecoveryTicks + 1 }) == 1 &&
            HoldoutWinner(plan, lost, baseline) == -1 && HoldoutWinner(plan, lost, lost) == 0, "Wrong pairing rules");
    }
}
