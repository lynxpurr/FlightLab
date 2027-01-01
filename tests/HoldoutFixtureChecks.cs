using FlightLab;

// Fast, model-free coverage of the frozen split and the comparison rules.
static partial class FlightStudy
{
    public static void CheckHoldoutFixtures(string root, Action<string,bool> check)
    {
        var plan = ReadRegistration(root);
        var trials = ScheduleFor(plan);
        void Test(string label, bool ok) => check("AT-19 " + label, ok);
        static bool Invalid(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return true; }
            return false;
        }

        CheckGrid(plan, trials);
        Test("full grid", trials.Length == 432 && trials.Select(t => t.Key).Distinct().Count() == 432 &&
            trials.GroupBy(t => (t.Pilot, t.Engine)).All(g => g.Count() == 18));
        Test("missing episode", Invalid(() => CheckGrid(plan, trials[1..])));
        Test("duplicate episode", Invalid(() => CheckGrid(plan, [trials[1], .. trials[1..]])));
        var changed = trials.ToArray();
        changed[^1] = trials[^1] with { Pilot = "95203-frozen-B1" };
        Test("readout change", Invalid(() => CheckGrid(plan, changed)));
        var previous = LevelSuite.Load(root);
        Test("new phase blocks", plan.Blocks.All(b => !previous.Seeds.Contains(b.Seed) &&
            b.Phase.Length == 9 && b.Phase.All(n => n is >= 0 and < 1)));

        var level = new LevelResult(3600, 600, 1200, null, null, default, default, null, new double[4], new double[4]);
        FeedbackDev.Result Fixture(Trial trial)
        {
            var c = plan.Blocks.Single(b => b.Seed == trial.Seed).Cases.Single(c => c.Id == trial.Case);
            return new(trial.Engine, trial.Pilot, trial.Case, c.Kind, null, null,
                c.Jump ? 600 : null, c.PeriodTicks > 0 ? new LevelAxes() : null, true, level);
        }

        var rows = trials.Select(Fixture).ToList();
        var pairs = HoldoutPairs(plan, rows);
        Test("per-engine denominators exclude trim", pairs.Count == 54 && pairs.All(p =>
            p.Total == (p.Kind == "pair" ? 8 : 4) && p.Ties == p.Total && p.Direction == "undetermined"));
        foreach (var kind in new[] { "pair", "wind", "target" })
        {
            var b = rows.First(r => r.Pilot == "B1" && r.Kind == kind);
            var c = b with { Pilot = "direct-frozen-B1" };
            var edge = kind switch
            {
                "pair" => c with { RecoveryTicks = b.RecoveryTicks + plan.TickTolerance },
                "wind" => c with { TrackingRmse = new LevelAxes(0, plan.WindToleranceMps, 0, 0) },
                _ => c with { TrackingRmse = new LevelAxes(0, 0, plan.TargetToleranceDeg, 0) }
            };
            var slower = edge with { RecoveryTicks = edge.RecoveryTicks + 1,
                TrackingRmse = edge.TrackingRmse?.Map(x => x + .001) };
            Test(kind + " inclusive tolerance", HoldoutWinner(plan, b, edge) == 0 &&
                HoldoutWinner(plan, b, slower) == 1 && HoldoutWinner(plan, slower, b) == -1);
            var failed = b with { MeetsDiagnostic = false };
            Test(kind + " retain failures", HoldoutWinner(plan, failed, c) == -1 &&
                HoldoutWinner(plan, failed, c with { MeetsDiagnostic = false }) == 0);
            Test(kind + " wrong engine", Invalid(() => HoldoutWinner(plan, b, c with { Engine = Solver.Chrono })));
        }
        var controls = rows.Select((r, i) => (r, i)).Where(x => x.r.Kind == "wind" &&
            x.r.Pilot == "direct-frozen-B1" && x.r.Engine == Solver.Native).Take(2).ToArray();
        foreach (var (row, index) in controls) rows[index] = row with { MeetsDiagnostic = false };
        var split = HoldoutPairs(plan, rows);
        Test("net threshold and engine separation", split.Count(p => p.Direction == "B1") == 1 &&
            split.Single(p => p.Direction == "B1") is { Net: 2, Total: 4, OnlyB1: 2, Engine: Solver.Native });
    }
}
