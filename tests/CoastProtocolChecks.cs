using FlightLab;
using System.Text.Json;
using System.Text.Json.Nodes;

static class CoastProtocolChecks
{
    public static void Run(string root, CoastConfig config, Action<string, bool> check)
    {
        var level = LevelSuite.Load(root);
        var plane = Flight.Level();
        var judge = new CoastJudge(config, "S5", 52002);
        CoastObservation Read() => CoastObservation.Capture(level, plane, judge);
        var first = Read();
        check("coast v2 only A visible at reset", first.Flatten().Length == 38 &&
            first.Obs.SequenceEqual(level.Observe(plane).Values()) && first.Scene.Gates[0].SequenceEqual([1, 0, 0, 600, 38]) &&
            first.Flatten().Skip(17).All(x => x == 0));
        plane.Pos.Z = -600;
        judge.Observe(plane);
        var next = Read();
        check("coast v2 mirrored gates sorted, second body outside range", next.Scene.Gates[0].SequenceEqual([1, -100, 0, 1100, 38]) &&
            next.Scene.Gates[1].SequenceEqual([1, 100, 0, 1100, 38]) && next.Scene.Near[0].SequenceEqual([1, 0, 0, 1100, 0, 0, -100, 32]) &&
            next.Scene.Near[1][0] == 0);
        plane.Pos.Z = -900;
        judge.Observe(plane);
        var both = Read();
        check("coast v2 moving body slope with mirrored sign", both.Scene.Near[1].SequenceEqual([1, 979, 0, 900, -60, 0, -100, 12]));
        plane.Pos = new(100, 600, -1700);
        judge.Observe(plane);
        plane.Pos = new(0, 600, -2800);
        judge.Observe(plane);
        check("coast v2 no next stage after C", Read().Flatten().Skip(12).Take(10).All(x => x == 0));

        var edge = new CoastSphere("edge", new(0, 0, 1500), 20);
        var outside = new CoastSphere("outside", new(0, 0, Math.BitIncrement(1500)), 40);
        var slots = CoastObservation.Nearby([outside, edge], default, new(2, 3, 4), 9);
        check("coast v2 inclusive center range and padding", slots[0].SequenceEqual([1, 0, 0, 1500, -2, -3, -4, 20]) &&
            slots[1].All(x => x == 0));
        var a = new CoastSphere("a", new(110, 0, 0), 20);
        var b = new CoastSphere("b", new(-100, 0, 0), 10);
        slots = CoastObservation.Nearby([b, a], default, default, 9);
        check("coast v2 surface distance and ordinal tie", slots[0][1] == 110 && slots[1][1] == -100 &&
            CoastObservation.Nearby([b, a with { Radius = 21 }], default, default, 9)[0][1] == 110);
        Protocol(first, check);
        Counterfactuals(both, check);
        CoastProtocolBatch.CheckPartitions(root, check);
        CoastProtocolBatch.CheckSignalPartitions(root, check);
        CoastProtocolBatch.CheckPaired(root, check);
        Clock(root, level, config, check);
        CommitClock(root, level, config, check);
        GameRecords(check);
    }

    static void GameRecords(Action<string, bool> check)
    {
        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (InvalidDataException) { return true; }
        }
        var row = new CoastGameRecord(CoastGameRecord.Version, Guid.NewGuid().ToString("N"), CoastModel.SuiteHash,
            "R", null, Solver.Native, "S5", 52001, "Complete", 4121, 687, null,
            new("A L C", null, null, new(4121, "Finish"), null, null, null, 0, true), "", "", "");
        row.CheckComplete();
        check("CT-06 interrupted recordings cannot claim a complete score",
            new[] { "Branch", "Takeover", "Reset", "Exit", "Fault", "CloseFault", "Capture" }
                .All(end => Rejected((row with { End = end }).CheckComplete)));
        check("CT-06 rejects mismatched clocks and manual branches",
            Rejected((row with { Tick = 4120 }).CheckComplete) && Rejected((row with { Windows = 686 }).CheckComplete)
            && Rejected((row with { BranchTick = 100 }).CheckComplete) && Rejected((row with { Score = null }).CheckComplete));
        var batch = new CoastGameSet(Solver.Native, [new("a-coast-game-x", ""), new("b-coast-game-y", "")]);
        batch.Check(2);
        string old = JsonSerializer.Serialize(row, LevelLog.Json);
        string tagged = JsonSerializer.Serialize(row with { AfterCommit = true }, LevelLog.Json);
        check("CT-07 original summaries remain untagged, new schedule round-trips",
            !old.Contains("AfterCommit") && JsonSerializer.Deserialize<CoastGameRecord>(old, LevelLog.Json) == row &&
            JsonSerializer.Deserialize<CoastGameRecord>(tagged, LevelLog.Json)!.AfterCommit);
        check("CT-06 requires complete sets of distinct local recordings", Rejected(() => batch.Check(20)) &&
            Rejected(() => (batch with { Entries = [batch.Entries[0], batch.Entries[0]] }).Check(2)) &&
            Rejected(() => (batch with { Entries = [new("../a-coast-game-x", "")] }).Check(1)));
    }

    static void Counterfactuals(CoastObservation pair, Action<string, bool> check)
    {
        var original = pair.Flatten();
        var masked = CoastProtocolBatch.Visible("M", pair).Flatten();
        check("CT-05 masks both near slots only, leaving the original intact",
            masked.Take(22).SequenceEqual(original.Take(22)) && masked.Skip(22).All(v => v == 0) &&
            original[22] == 1 && original[30] == 1 && pair.Flatten().SequenceEqual(original) &&
            CoastProtocolBatch.Visible("P", pair).Flatten().SequenceEqual(original));
        var scales = Enumerable.Repeat(1.0, 9).ToArray();
        var phase = Enumerable.Repeat(.25, 9).ToArray();
        double[] weights = [1, 0, 0, 0, 0, 0, 0, 0, 0];
        var obs = pair with { Obs = new double[12] };
        obs.Obs[2] = .0625;
        Controls Step(CoastCounterfactual c, int tick) => c.Decide(obs, tick, "test", _ => { });
        var pulse = new CoastCounterfactual("P", weights, scales, phase, 300);
        var direct = new CoastCounterfactual("D", weights, scales, phase, 300);
        var silent = new CoastCounterfactual("S", weights, scales, phase, 300);
        check("CT-05 pulse carry, phase isolation, continuous direct and silence",
            Step(pulse, 0).Yaw == 0 && Step(pulse, 6).Yaw == .125 && phase[0] == .25 &&
            Step(direct, 0).Yaw == .0625 && Step(silent, 0) == default);
        var source = Enumerable.Range(0, 7).Select(i => { var row = new int[18]; row[0] = i; return row; }).ToArray();
        var shifted = new CoastCounterfactual("T", weights, scales, phase, 300, source);
        check("CT-05 T wraps at the actual source length",
            Enumerable.Range(0, 15).All(i => Step(shifted, 6*i).Yaw == (i+300)%7 / 8.0));
        bool Reject(Action probe)
        {
            try { probe(); return false; }
            catch (InvalidDataException) { return true; }
        }
        check("CT-05 rejects unpaired, empty and out-of-order controls",
            Reject(() => new CoastCounterfactual("T", weights, scales, phase, 300)) &&
            Reject(() => new CoastCounterfactual("T", weights, scales, phase, 300, [])) &&
            Reject(() => new CoastCounterfactual("P", weights, scales, phase, 300, source)) &&
            Reject(() => Step(shifted, 0)));
    }

    static void Protocol(CoastObservation obs, Action<string, bool> check)
    {
        string episode = Guid.NewGuid().ToString("N");
        static bool Reject(Action test)
        {
            try { test(); return false; }
            catch (Exception e) when (e is InvalidDataException or JsonException or InvalidOperationException or ArgumentException)
            { return true; }
        }
        static string Acknowledge(string request) => request.Replace("\"hello\"", "\"ready\"").Replace("\"reset\"", "\"reset_ok\"");
        check("coast v2 refuses v1, 12-input weights and unexpected capabilities",
            Reject(() => new CoastProtocol("b1", episode)) &&
            Reject(() => new CoastProtocol("R", episode).Start(r => Acknowledge(r).Replace("\"v\":2", "\"v\":1"))) &&
            Reject(() => new CoastProtocol("R", episode).Start(r => Acknowledge(r).Replace("\"width\":38", "\"width\":12"))) &&
            Reject(() => new CoastProtocol("R", episode).Start(r => Acknowledge(r).Replace("coast-v1", "level-v1"))));
        var protocol = new CoastProtocol("R", episode);
        protocol.Start(Acknowledge);
        string reply = JsonSerializer.Serialize(new { v = 2, type = "action", episode, seq = 0, tick = 0,
            seen = obs.Flatten(), u = new[] { 0, 0, 0, 0 } });
        bool Bad(Action<JsonNode> mutate)
        {
            var copy = JsonNode.Parse(reply)!;
            mutate(copy);
            return Reject(() => protocol.Decide(obs, 0, _ => copy.ToJsonString()));
        }
        check("coast v2 rejects stale, future, malformed or altered replies",
            Bad(m => m["episode"] = Guid.NewGuid().ToString("N")) && Bad(m => m["seq"] = 1) && Bad(m => m["tick"] = 6) &&
            Bad(m => m["seen"]![12] = 0) && Bad(m => m["u"]![1] = 1.01) && Bad(m => m["u"] = new JsonArray()) &&
            Bad(m => m["seed"] = 1) && Reject(() => protocol.Decide(obs, 0, _ => reply.Replace("{", "{\"v\":2,"))));
        string actual = "";
        protocol.Decide(obs, 0, request => { actual = request; return reply; });
        var step = JsonNode.Parse(actual)!.AsObject();
        check("coast v2 exact observation allowlist and no duplicate decision",
            step.Select(k => k.Key).ToHashSet().SetEquals(["v", "type", "episode", "tick", "seq", "obs", "scene"]) &&
            step["scene"]!.AsObject().Select(k => k.Key).ToHashSet().SetEquals(["gates", "near"]) &&
            Reject(() => protocol.Decide(obs, 0, _ => reply)));

        var model = new CoastReadout(new string('A', 64), [2, 0, 0, 0, 0, 0, 0, 0, 0]);
        var neural = new CoastProtocol("Coast-B0", episode, model);
        check("Coast-B0 requires a matching model handshake",
            Reject(() => new CoastProtocol("Coast-B0", episode)) &&
            Reject(() => new CoastProtocol("R", episode, model)) &&
            Reject(() => new CoastProtocol("Coast-B0", episode, model).Start(
                r => Acknowledge(r).Replace(model.Fingerprint, new string('B', 64)))));
        neural.Start(Acknowledge);
        var packet = JsonNode.Parse(reply)!;
        packet["u"]![2] = 1;
        var counts = new int[18];
        var rates = new int[18];
        counts[0] = 8;
        rates[0] = 160;
        packet["neural"] = JsonSerializer.SerializeToNode(new
        {
            counts, rates, raw = new[] { 0, 0, 2, 0 }, steps = 500, brain_tick = 500, active = 2, touched = 4,
            spike_count = 16, spikes_sha256 = new string('b', 64)
        });
        bool Wrong(Action<JsonNode> change)
        {
            var copy = packet.DeepClone();
            change(copy);
            return Reject(() => neural.Decide(obs, 0, _ => copy.ToJsonString()));
        }
        check("Coast-B0 rejects missing counts, altered actions, opposing stimuli and stale clocks",
            Wrong(m => m.AsObject().Remove("neural")) && Wrong(m => m["neural"]!["counts"]![0] = 7) &&
            Wrong(m => m["neural"]!["raw"]![2] = 1) && Wrong(m => m["u"]![2] = .5) &&
            Wrong(m => m["neural"]!["rates"]![1] = 20) && Wrong(m => m["neural"]!["brain_tick"] = 1000) &&
            Wrong(m => m["neural"]!["steps"] = 499) && Wrong(m => m["neural"]!["spikes_sha256"] = "short"));
        check("Coast-B0 recomputes raw yaw before clipping", neural.Decide(obs, 0, _ => packet.ToJsonString()) ==
            new Controls(0, 0, 1, 0, false));
    }

    static void CommitClock(string root, LevelSuite level, CoastConfig config, Action<string, bool> check)
    {
        using var solver = new Dynamics(root);
        var judge = new CoastJudge(config, "S5", 52001);
        var clock = new CoastStepClock();
        var release = new TaskCompletionSource<Controls>(TaskCreationOptions.RunContinuationsAsynchronously);
        var samples = new List<(int Tick, CoastObservation Input)>();
        var session = new CoastSession(level, judge, solver, (obs, k) =>
        {
            samples.Add((k, obs));
            return k == 6 ? release.Task.GetAwaiter().GetResult() : default;
        }) { Clock = clock };
        check("CT-07 first request waits for the first poll",
            !session.DispatchAfterCommit() && session.Pending == null && !session.TryStep());
        session.Pending!.GetAwaiter().GetResult();
        check("CT-07 no mid-window dispatch", Enumerable.Range(1, 5).All(k =>
            session.TryStep() && judge.Tick == k && !session.DispatchAfterCommit()) && session.TryStep());
        var expected = CoastObservation.Capture(level, session.Plane, judge).Flatten();
        session.Paused = true;
        check("CT-07 paused boundary stays idle", !session.DispatchAfterCommit() && !session.TryStep());
        session.Paused = false;
        session.Replaying = true;
        check("CT-07 review cannot dispatch", !session.DispatchAfterCommit() && session.Pending == null);
        session.Replaying = false;
        var next = new Controls(0, 0, .1f, 0, false);
        try
        {
            check("CT-07 single outstanding request cannot advance on stale controls",
                session.DispatchAfterCommit() && !session.DispatchAfterCommit() && !session.TryStep() &&
                judge.Tick == 6 && session.AppliedWindows == 1 && clock.PendingDispatch.HasValue);
            session.Paused = true;
        }
        finally { release.SetResult(next); }
        session.Pending!.GetAwaiter().GetResult();
        check("CT-07 only committed observation reaches worker",
            samples.Count == 2 && samples[0].Tick == 0 && samples[1].Tick == 6 &&
            expected.SequenceEqual(samples[1].Input.Flatten()) && !session.TryStep());
        session.Paused = false;
        check("CT-07 apply reply on step seven and hold to step twelve", Enumerable.Range(7, 6).All(k =>
            session.TryStep() && judge.Tick == k && session.Plane.Input == next) &&
            session.AppliedWindows == 2 && clock.Windows is [{ Tick: 0 }, { Tick: 6 }] &&
            clock.PendingDispatch == null);
        judge.SolverFault();
        check("CT-07 no request at a terminal boundary", !session.DispatchAfterCommit() && session.Pending == null);

        var retired = new CoastSession(level, new CoastJudge(config, "S5", 52001), solver, (_, _) => default);
        retired.TryStep();
        retired.Pending!.GetAwaiter().GetResult();
        for (int i = 0; i < 6; i++) retired.TryStep();
        retired.Retire();
        check("CT-07 no dispatch after retirement at step six", retired.Judge.Tick == 6 &&
            !retired.DispatchAfterCommit() && !retired.TryStep() && retired.Pending == null);
    }

    static void Clock(string root, LevelSuite level, CoastConfig config, Action<string, bool> check)
    {
        using var solver = new Dynamics(root);
        var judge = new CoastJudge(config, "S5", 52001);
        var bodies = judge.Geometry.Solids.ToArray();
        var release = new TaskCompletionSource<Controls>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var session = new CoastSession(level, judge, solver, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return release.Task.GetAwaiter().GetResult();
        });
        var start = session.Plane.Pos;
        try
        {
            check("coast v2 pending freezes aircraft and traffic", !session.TryStep() && !session.TryStep() &&
                judge.Tick == 0 && session.Plane.Pos == start && bodies.SequenceEqual(judge.Geometry.Solids));
            session.Paused = true;
        }
        finally { release.SetResult(default); }
        session.Pending!.GetAwaiter().GetResult();
        check("coast v2 pause holds completed response", !session.TryStep() && judge.Tick == 0 && calls == 1);
        session.Paused = false;
        session.Replaying = true;
        check("coast v2 replay holds completed response", !session.TryStep() && judge.Tick == 0 && session.Plane.Pos == start);
        session.Replaying = false;
        check("coast v2 six committed steps per decision", Enumerable.Range(1, 6).All(k => session.TryStep() && judge.Tick == k) &&
            calls == 1 && session.AppliedWindows == 1 && judge.Geometry.Solids.SequenceEqual(judge.Geometry.Sample(6)) && !session.TryStep());
        session.Retire();
        session.Pending!.GetAwaiter().GetResult();
        check("coast v2 retired session discards reply", calls == 2 && !session.TryStep() && judge.Tick == 6 && session.AppliedWindows == 1);
    }
}
