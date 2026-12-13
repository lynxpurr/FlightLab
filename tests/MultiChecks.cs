using FlightLab;
using System.Text.Json.Nodes;
using System.Globalization;

sealed partial class WindChecks
{
    public int RunMulti(params Solver[] engines)
    {
        var project = Project();
        var sources = ApproachTraffic.Load(project, WindConfig.Load(project));
        var profiles = MultiTraffic.Load(project, sources);
        Check(profiles.Select(p => p.Seed).SequenceEqual([55001, 55002, 55003]) &&
            profiles.All(p => p.Traffic!.Turns!.Count == 1), "multi-aircraft samples and turn schedules");
        CheckTurnGeometry(project, sources, profiles);
        foreach (var mode in engines)
        {
            using var physics = new Dynamics(project);
            physics.Select(mode);
            var runs = new List<Flight[]>();
            var controls = new List<Flight[]>();
            var single = sources.ToDictionary(p => p.Seed, p => Fly(physics, p.Start()));
            foreach (var profile in profiles)
            {
                var run = Fly(physics, profile.Start());
                var end = run[^1];
                var w = end.Weather!;
                var t = w.Traffic!;
                var label = $"{mode} {profile.Seed}";
                string info = string.Join(" ", t.Group!.Aircraft.Select(a =>
                    $"{a.Id} alert={a.State.FirstAlert?.Tick} min={a.State.Closest.Gap.Metres:F3}@{a.State.Closest.Tick}"));
                Check(profile.Trial.Reject(end) == null && t.FirstLoss == null && end.PastTraffic &&
                    t.Group.Aircraft.All(a => a.State.Closest.Gap.Metres >= profile.Traffic!.RequiredClearanceM) &&
                    t.Group.Aircraft.MinBy(a => a.State.Closest.Gap.Metres)!.State.Closest == t.Closest,
                    $"{label} {end.WindOutcome} {info} escape={w.Escape?.Tick} turn={w.Avoid} end={w.Tick}");
                var original = single[profile.Traffic!.SourceSeed!.Value];
                var repeat = Fly(physics, profile.Start());
                Check(run.Length == repeat.Length && run.Zip(repeat).All(p => Same(p.First, p.Second)),
                    $"{label} repeat committed traffic, per-aircraft forecasts and decisions");
                Check(t.Group.Aircraft.All(a => mode == Solver.Compare
                    ? a.State.ReferenceClosest?.Gap.Metres >= profile.Traffic.RequiredClearanceM
                    : a.State.ReferenceClosest == null), $"{label} independent reference minima");
                if (!profile.ExpectClimb)
                {
                    Check(t.FirstAlert == null && w.Escape == null && w.Avoid == null && end.Landed &&
                        original.Length == run.Length && original.Zip(run).All(p => SamePlane(p.First, p.Second)),
                        $"{label} no spurious manoeuvre, matches 54001");
                }
                else
                {
                    var a = t.Group.Aircraft[0].State;
                    var b = t.Group.Aircraft[1].State;
                    Check(w.Escape is { TrafficId: "A" } && w.Escape.Tick == a.FirstAlert?.Tick + 1 &&
                        w.Avoid is { TrafficId: "B" } && w.Avoid.Tick == b.FirstAlert?.Tick + 1 &&
                        w.Avoid.Tick > w.Escape.Tick && w.Avoid.Tick < b.Closest.Tick &&
                        Math.Sign(w.Avoid.TargetX) == (profile.Seed == 55002 ? 1 : -1) &&
                        w.Touch == null && end.GoAround && w.Tick > Math.Max(a.Closest.Tick, b.Closest.Tick),
                        $"{label} first crossing triggers climb, second threat changes course");
                    int alert = b.FirstAlert!.Tick;
                    Check(run.Take(alert + 1).Zip(original).All(p => SamePlane(p.First, p.Second)) &&
                        run[alert + 1].Input != original[alert + 1].Input, $"{label} no early steering");
                    if (profile.Seed == 55002)
                    {
                        Check(run[alert].Weather!.Traffic!.Group!.Aircraft.All(m => m.State.Conflict),
                            $"{label} overlapping alerts stay visible even while escaping");
                        var f = run[alert];
                        var pose = f.Weather!.Traffic!.Group!.Aircraft[1].Pose;
                        var r = CoastPoint.FromPosition(f.Pos) - pose.Center;
                        double dt = profile.Traffic.LookaheadSeconds;
                        var along = new CoastPoint(r.X + dt * (f.Vel.X - pose.Vx), r.H + dt * f.Vel.Y,
                            r.S - dt * (f.Vel.Z - pose.Vz));
                        Check(CoastGap.Sweep("B", r, along, 21, 15).Violation == null &&
                            b.FirstAlert.Gap.Metres < 15, $"{label} turning forecast catches a conflict missed by the tangent");
                    }
                    foreach (int step in new[] { alert - 1, alert, alert + 1, b.Closest.Tick - 1 })
                    {
                        var resumed = Fly(physics, run[step].Copy(), restore: true);
                        Check(resumed.Length + step == run.Length && run.Skip(step).Zip(resumed).All(p => Same(p.First, p.Second)),
                            $"{label} restore full group and steering at {step}");
                    }
                    var straight = ReplayApproachInputs(physics, run, alert, original);
                    var conflict = straight[^1].Weather!.Traffic!;
                    Check(conflict.FirstLoss?.Tick < conflict.ContactTick && conflict.Step.Gap.ObjectId == "B" &&
                        conflict.Closest.Gap.Metres <= 0 && conflict.Group!.Aircraft[0].State.FirstLoss == null &&
                        straight[^1].Weather!.Avoid == null && straight[^1].Failure != "",
                        $"{label} replay 54002 climb without sidestep loss={conflict.FirstLoss?.Tick} contact={conflict.ContactTick} gap={conflict.Closest.Gap.Metres:F2}");
                    controls.Add(straight);
                }
                runs.Add(run);
            }
            var report = WindReport.Save(Path.Combine(project, "reports"), runs, controls);
            VerifyMultiReport(report, [.. runs, .. controls]);
            Check(true, $"{mode} player and per-aircraft telemetry, closest steps, manoeuvres and control runs");
            Console.WriteLine($"Multi report: {report}");
        }
        return passed;
    }

    void CheckTurnGeometry(string project, IReadOnlyList<WindProfile> sources, IReadOnlyList<WindProfile> samples)
    {
        var path = samples[1].Traffic!.Turns![0];
        var s = path.Spec;
        var anchor = path.At(s.AnchorTick);
        Check(anchor.X == s.XM && anchor.Z == s.ZM && anchor.Height == 82 && anchor.Vz == 52 &&
            Math.Abs(anchor.Vx) < 1e-10 && anchor.Bank > 0 &&
            samples[2].Traffic!.Turns![0].At(s.AnchorTick).Bank < 0, "turn anchor and opposite bank");
        bool continuous = true;
        for (int k = 0; k <= s.EndTick + 1; k++)
        {
            var p = path.At(k);
            var d = path.At(k + 1).Center - p.Center;
            continuous &= Math.Abs(Math.Sqrt(d.Dot(d)) * WindConfig.Hz - s.SpeedMps) < .00001 &&
                Math.Abs(p.Vx * p.Vx + p.Vz * p.Vz - s.SpeedMps * s.SpeedMps) < 1e-8;
        }
        Check(continuous && path.At(s.StartTick).Bank == 0 && path.At(s.EndTick).Bank == 0,
            "continuous speed and straight tangents through both arc boundaries");
        string json = File.ReadAllText(Path.Combine(project, "docs", MultiTraffic.FileName));
        void Reject(string name, Action<JsonNode> change)
        {
            var root = JsonNode.Parse(json)!;
            change(root["profiles"]![0]!);
            try { MultiTraffic.Parse(root.ToJsonString(), sources); }
            catch (InvalidDataException) { Check(true, $"multi rejects {name}"); return; }
            throw new InvalidDataException($"Accepted {name}");
        }
        Reject("missing baseline", p => p["source_seed"] = 77);
        Reject("duplicate identifier", p => p["turns"]![0]!["id"] = "A");
        Reject("reversed turn times", p => p["turns"]![0]!["end_tick"] = 1600);
        Reject("nonfinite speed", p => p["turns"]![0]!["speed_mps"] = JsonNode.Parse("1e999"));
        Reject("zero turn rate", p => p["turns"]![0]!["rate_deg_s"] = 0);
        Reject("scripted traffic contact", p =>
        {
            var copy = p["turns"]![0]!.DeepClone();
            copy["id"] = "C";
            p["turns"]!.AsArray().Add(copy);
        });
        var order = JsonNode.Parse(json)!;
        var turns = order["profiles"]![1]!["turns"]!.AsArray();
        var extra = turns[0]!.DeepClone();
        extra["id"] = "C";
        extra["height_m"] = 210;
        turns.Add(extra);
        var first = MultiTraffic.Parse(order.ToJsonString(), sources)[1].Start();
        turns.RemoveAt(1);
        turns.Insert(0, extra);
        var second = MultiTraffic.Parse(order.ToJsonString(), sources)[1].Start();
        while (!first.WindFinished && first.Weather!.Tick < 7000)
        {
            first.Advance(default);
            second.Advance(default);
            if (!SamePlane(first, second) || first.Weather!.Traffic != second.Weather!.Traffic ||
                first.Weather.Avoid != second.Weather.Avoid)
                throw new InvalidDataException("Aircraft order affected guidance");
        }
        Check(first.GoAround && first.WindFinished && first.Weather!.Traffic!.Group!.Aircraft.Count == 3,
            "three scripted aircraft stay deterministic when schedule order changes");
    }

    static void VerifyMultiReport(string index, Flight[][] runs)
    {
        var directory = Path.GetDirectoryName(index)!;
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "summary.json")))!;
        var summaries = json["Runs"]!.AsArray();
        if (json["Suite"]!.GetValue<string>() != MultiTraffic.SuiteId || summaries.Count != runs.Length)
            throw new InvalidDataException("Wrong multi-aircraft suite");
        using var trace = File.ReadLines(Path.Combine(directory, "telemetry.csv")).GetEnumerator();
        using var traffic = File.ReadLines(Path.Combine(directory, "aircraft.csv")).GetEnumerator();
        static Dictionary<string, int> Header(IEnumerator<string> lines)
        {
            if (!lines.MoveNext()) throw new InvalidDataException("Missing CSV header");
            return lines.Current.Split(',').Select((name, i) => (name, i)).ToDictionary(v => v.name, v => v.i);
        }
        var head = Header(trace);
        var cols = Header(traffic);
        for (int i = 0; i < runs.Length; i++)
        {
            var w = runs[i][^1].Weather!;
            var summary = summaries[i]!;
            if (summary["Seed"]!.GetValue<int>() != w.Profile.Seed ||
                summary["EndTick"]!.GetValue<int>() != w.Tick ||
                summary["ReplayedClimbInputs"]!.GetValue<bool>() != (i >= 3) ||
                summary["MinimumTrafficGapM"]!.GetValue<double>() != w.Traffic!.Closest.Gap.Metres ||
                summary["Avoid"]?["Tick"]?.GetValue<int>() != w.Avoid?.Tick ||
                summary["Traffic"]!["ContactTick"]?.GetValue<int>() != w.Traffic.ContactTick)
                throw new InvalidDataException("Invalid multi-aircraft summary");
            foreach (var f in runs[i])
            {
                var state = f.Weather!;
                var group = state.Traffic!;
                if (!trace.MoveNext()) throw new InvalidDataException("Missing main aircraft");
                var row = trace.Current.Split(',');
                if (row.Length != head.Count || row[head["run_id"]] != (i + 1).ToString() ||
                    row[head["tick"]] != state.Tick.ToString() || row[head["traffic_id"]] != group.Step.Gap.ObjectId ||
                    row[head["min_gap_id"]] != group.Closest.Gap.ObjectId ||
                    row[head["forecast_id"]] != group.Forecast.Gap.ObjectId ||
                    bool.Parse(row[head["avoid_decision"]]) != (state.Avoid?.Tick == state.Tick))
                    throw new InvalidDataException("Incorrect group event or identity");
                foreach (var m in group.Group!.Aircraft)
                {
                    if (!traffic.MoveNext()) throw new InvalidDataException("Missing traffic");
                    var values = traffic.Current.Split(',');
                    string Get(string name) => values[cols[name]];
                    double Number(string name) => double.Parse(Get(name), CultureInfo.InvariantCulture);
                    var a = m.State;
                    if (values.Length != cols.Count || Number("run_id") != i + 1 || Number("tick") != state.Tick ||
                        Get("id") != m.Id || Number("x_m") != m.Pose.X || Number("z_m") != m.Pose.Z ||
                        Number("y_m") != m.Pose.Height || Number("vx_mps") != m.Pose.Vx || Number("vz_mps") != m.Pose.Vz ||
                        Number("step_gap_m") != a.Step.Gap.Metres || Number("min_gap_m") != a.Closest.Gap.Metres ||
                        Number("forecast_gap_m") != a.Forecast.Gap.Metres || Number("min_gap_tick") != a.Closest.Tick ||
                        bool.Parse(Get("first_alert")) != (state.Tick == a.FirstAlert?.Tick) ||
                        bool.Parse(Get("first_loss")) != (state.Tick == a.FirstLoss?.Tick) ||
                        bool.Parse(Get("contact")) != (state.Tick == a.ContactTick))
                        throw new InvalidDataException($"Invalid per-aircraft record {i + 1}/{state.Tick}/{m.Id}");
                }
            }
        }
        if (trace.MoveNext() || traffic.MoveNext()) throw new InvalidDataException("Extra multi-aircraft data");
    }
}
