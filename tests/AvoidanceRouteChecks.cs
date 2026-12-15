using FlightLab;

static partial class ExplorationBatch
{
    static void OnsetChecks(AvoidTrace template, Action<string, bool> check)
    {
        var fit = new LandmarkFit([1, 0, 0, 0, 0], [0, 1, 0, 0, 0]);
        LandmarkBrain.Response Echo(int n, int[] pulses) =>
            new("reset", n, 500 * (n + 1), pulses, pulses.Sum(), new string('0', 64));
        var inputs = template.Inputs.Take(2).Select((d, n) =>
        {
            var pulses = new int[18];
            if (n == 1) { pulses[1] = 2; pulses[2] = 3; pulses[6] = 1; }
            var command = fit.FromCounts(pulses);
            return d with { Pulses = pulses, Brain = Echo(n, pulses) with { Session = "saved" },
                Applied = LandmarkControl.Combine(d.Request.Sense, command with { Yaw = command.Yaw + .25 }).Applied };
        }).ToList();
        var trace = template with { Run = template.Run with { Steps = 7, Windows = 2 }, Inputs = inputs,
            Headings = [new(0, 0, 0, true, 10, default, .25), new(0, 0, 0, true, 11, default, .25)] };
        var before = Encode(trace);
        var rows = new List<OnsetRow>();
        var reference = OnsetPass(trace, OnsetProbe.Reference, fit, Echo, rows.Add);
        var direction = OnsetPass(trace, OnsetProbe.Direction, fit, Echo, rows.Add);
        var motion = OnsetPass(trace, OnsetProbe.Motion, fit, Echo, rows.Add);
        check("fixed pulse probes leave feedback, archived correction and source intact",
            reference is { ChangedCommands: 0, FirstChangedStep: null } && Encode(trace) == before &&
            rows[3].Neural is { Roll: 0, Yaw: .625f } && rows[5].Neural is { Roll: -.25f, Yaw: .25f } &&
            rows[3].Pulses[6] == 1 && rows[5].Pulses[6] == 1);
        check("probe distinguishes decision from applied partial window", new[] { direction, motion }.All(r =>
            r is { FirstInput: 6, FirstChangedStep: 7, LastChangedStep: 7, ChangedInputs: 1, DirectDifferences: 0 }));
        try
        {
            OnsetPass(trace, OnsetProbe.Motion, fit, (n, p) => Echo(n, p) with { Spikes = 41 }, _ => { });
            throw new InvalidDataException("accepted changed onset prefix");
        }
        catch (InvalidDataException e) when (e.Message.Contains("onset reference mismatch"))
        {
            check("reject altered neural evidence even before first modified pulse", true);
        }
    }

    static void RouteChecks(string root, string dir, Action<string, bool> check)
    {
        var plan = RoutePlan();
        var layouts = RouteLayouts();
        var previous = AvoidLayout.All.Concat(CrossingHoldout());
        check("route registration, unique geometries, mirrors and controls",
            Hash(Path.Combine(root, "docs", "flybrain-route-v3-plan.md")) == RoutePlanHash &&
            plan.Select(c => c.Name()).Distinct().Count() == 288 && layouts.Count(Conflict) == 4 &&
            layouts.Select(l => l with { Name = "" }).Distinct().Count() == 8 &&
            layouts.All(l => previous.All(p => p != l with { Name = p.Name })) &&
            plan.Where(c => c.Assisted).All(c => c.Variant == VisualVariant.Wide && plan.Contains(c.Baseline())));

        var memory = new HeadingMemory();
        memory.Update(Math.PI - .1, false, default);
        check("never enable before seeing a target", Enumerable.Range(0, 20).All(_ =>
            memory.Update(-Math.PI + .1, false, default) is { Angle: > .19 and < .21, Correction: 0, Missing: 0 }));
        memory.Update(-Math.PI + .1, true, default);
        check("ten missing deliveries enable bounded yaw, reacquisition cancels it",
            Enumerable.Range(0, 9).All(_ => memory.Update(-Math.PI + .1, false, default).Correction == 0) &&
            memory.Update(-Math.PI + .1, false, default) is { Missing: 10, Correction: -.65 } &&
            memory.Update(-Math.PI + .1, true, default) is { Missing: 0, Correction: 0 });

        var points = Enumerable.Repeat(new RoutePoint(-10, 1), 253).ToArray();
        check("recovery needs twenty complete windows strictly after closest and completion",
            RecoveryStep(points, OpenEnd.Complete, 6) == 126 && RecoveryStep(points, OpenEnd.Complete, 7) == 132 &&
            RecoveryStep(points[..132], OpenEnd.Complete, 7) == null &&
            RecoveryStep(points, OpenEnd.Contact, 6) == null && RecoveryStep(points, OpenEnd.Boundary, 6) == null &&
            RecoveryStep(points, OpenEnd.Complete, null) == null);
        points[131] = new(0, -1.001);
        points[133] = new(10.001, 0);
        check("single off-window steps reset recovery even at zero speed or on center",
            RecoveryStep(points, OpenEnd.Complete, 7) == null && RecoveryStep(points[..133], OpenEnd.Complete, 7) == null);
        check("strict turn thresholds, zero-command exception and signed clearance loss",
            !ExcessTurn(new(14, 1), -1, -5) && !ExcessTurn(new(20, 0), 5, -6) &&
            ExcessTurn(new(14.1, 1), 0, 50) && ExcessTurn(new(0, 1), -1.1, 0) && ExcessTurn(new(0, 1), 0, -5.1));

        var rows = plan.Where(c => c.Driver == Pilot.Neural && c.View == ViewMode.Full).ToDictionary(c => c, c =>
        {
            bool conflict = Conflict(c.Layout);
            var row = new RouteResult(c.Name(), conflict, 0, 0, new(0, 0), 0, c.Assisted && conflict ? 120 : null,
                null, conflict ? null : !c.Assisted, null);
            return (End: OpenEnd.Complete, Result: row);
        });
        check("score conflict recovery and clear turns separately",
            ScoreRoute(true, rows) is { Gained: 4, MeetsTarget: true } &&
            ScoreRoute(false, rows) is { Gained: 4, MeetsTarget: true });
        var key = plan.First(c => c.Assisted && c.Driver == Pilot.Neural && c.View == ViewMode.Full);
        rows[key] = (OpenEnd.Contact, rows[key].Result);
        check("new failure in one direction vetoes a three-group net improvement",
            ScoreRoute(true, rows) is { Gained: 3, LostCompletions: 1, AddedFailures: 1, MeetsTarget: false });
        rows.Remove(key);
        try
        {
            ScoreRoute(true, rows);
            throw new InvalidDataException("accepted missing route");
        }
        catch (InvalidDataException e) when (e.Message.Contains("missing or invalid route"))
        {
            check("reject missing route", true);
        }

        // Exercise assist on a development geometry, never train on a held-out run.
        var scene = new AvoidCase(AvoidLayout.All.Single(l => l.Name == "Offset"), 15, Pilot.Rule, ViewMode.Full)
            { Variant = VisualVariant.Wide, Assisted = true };
        var baseline = AvoidFlight(root, dir, scene.Baseline(), null, null, null, RouteSteps);
        var live = AvoidFlight(root, dir, scene, null, null, null, RouteSteps);
        var replay = AvoidFlight(root, dir, scene, live.Run, null, null, RouteSteps);
        var reference = RouteReference(scene.Layout, scene.Heading);
        var blind = scene with { View = ViewMode.Blind };
        var hidden = AvoidFlight(root, dir, blind, null, null, null, RouteSteps);
        var observation = MeasureRoute(scene, replay, reference, baseline);
        var lastSeen = live.Inputs.Last(d => d.Signal[5] > 0).Request.Tick;
        check("on known offset geometry assist waits for ten missing windows, independent replay matches",
            CompareAvoid(live, baseline).FirstAction == lastSeen + 61 && live.World.SequenceEqual(replay.World) &&
            observation.Comparison?.Step == Math.Min(live.Run.Steps, baseline.Run.Steps));
        var report = System.Text.Json.JsonSerializer.SerializeToElement(AvoidPlot(scene, replay, baseline, observation), Json);
        check("signed direction and motion pulses use separate pairs",
            report.GetProperty("Inputs").EnumerateArray().Select((d, i) =>
            {
                var pulses = replay.Inputs[i].Pulses;
                return d.GetProperty("Direction").GetInt32() == pulses[0] - pulses[1] &&
                    d.GetProperty("Motion").GetInt32() == pulses[2] - pulses[3];
            }).All(ok => ok));
        check("assisted report distinguishes command from applied step and uses the Wide control",
            report.GetProperty("Variant").GetString() == "Return" &&
            report.GetProperty("Inputs").EnumerateArray().TakeWhile(d => d.GetProperty("AssistYaw").GetDouble() == 0)
                .Count() * 6 == lastSeen + 60 && replay.Headings!.SequenceEqual(live.Headings!) &&
            report.GetProperty("Metrics").GetProperty("Comparison").GetProperty("Control").GetString() == baseline.Run.Name);
        check("blinded assist reproduces zero reference throughout",
            MeasureRoute(blind, hidden, reference, null) is { ExcessTurn: false, Actual.Effort: 0, MinimumChangeM: 0 });
        var log = Path.Combine(dir, scene.Name() + ".jsonl");
        var records = File.ReadAllLines(log);
        records[2] = "{}";
        File.WriteAllLines(log, records);
        try
        {
            AvoidFlight(root, dir, scene, live.Run with { Hash = Hash(log) }, null, null, RouteSteps);
            throw new InvalidDataException("accepted altered heading sample");
        }
        catch (InvalidDataException e) when (e.Message.Contains("replay mismatch"))
        {
            check("rehashed assist record still requires exact reconstruction", true);
        }
    }
}
