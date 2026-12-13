using FlightLab;
using System.Numerics;
using System.Text.Json.Nodes;

sealed partial class WindChecks
{
    public int RunTraffic(params Solver[] engines)
    {
        string project = Project();
        var wind = WindConfig.Load(project);
        var profiles = ApproachTraffic.Load(project, wind);
        Check(profiles.Count == 2 && profiles[0] is { Seed: 54001, ExpectClimb: false } &&
            profiles[1] is { Seed: 54002, ExpectClimb: true } &&
            profiles.All(p => p.Traffic!.WindSeed == 53003 && p.Keys.SequenceEqual(wind.Select(53003).Keys)),
            "two crossing times share the same dynamic wind and approach");
        CheckTrafficConfig(project, wind);
        CheckTrafficEvents(profiles[1]);
        foreach (var mode in engines)
        {
            using var physics = new Dynamics(project);
            physics.Select(mode);
            var baseline = Fly(physics, wind.Select(53003).Start());
            var runs = new List<Flight[]>();
            Flight[]? continued = null;
            foreach (var profile in profiles)
            {
                var run = Fly(physics, profile.Start());
                var end = run[^1];
                var w = end.Weather!;
                var traffic = w.Traffic!;
                var label = $"{mode} {profile.Seed}";
                var repeat = Fly(physics, profile.Start());
                Check(run.Length == repeat.Length && run.Zip(repeat).All(p => Same(p.First, p.Second)),
                    $"{label} exact repeats including predictions and minimum clearance");
                Check(mode == Solver.Compare ? traffic.ReferenceClosest?.Gap.Metres >= profile.Traffic!.RequiredClearanceM
                    : traffic.ReferenceClosest == null, $"{label} separate reference clearance");
                var result = profile.Trial.Reject(end);
                Check(result == null && traffic.FirstLoss == null && end.PastTraffic &&
                    traffic.Closest.Gap.Metres >= profile.Traffic!.RequiredClearanceM,
                    $"{label} {end.WindOutcome} min={traffic.Closest.Gap.Metres:F4} at {traffic.Closest.Tick} " +
                    $"alert={traffic.FirstAlert?.Tick} decision={w.Escape?.Tick} stop={w.Tick} y={end.Pos.Y:F2} vy={end.Vel.Y:F2} {result}");
                if (profile.ExpectClimb)
                {
                    Check(traffic.FirstAlert != null && w.Escape?.Tick == traffic.FirstAlert.Tick + 1 &&
                        w.Escape.TrafficId == profile.Traffic!.Id && w.Touch == null &&
                        w.Escape.Tick < traffic.Closest.Tick && traffic.Closest.Tick < w.Tick &&
                        end.GoAround && !end.Landed && end.Vel.Y > 0, $"{label} predicted conflict prompts climb before crossing");
                    int alert = traffic.FirstAlert!.Tick;
                    Check(run.Take(alert + 1).Zip(baseline).All(p => SamePlane(p.First, p.Second)) &&
                        run[alert + 1].Input != baseline[alert + 1].Input && run[alert].Weather!.Escape == null &&
                        run[alert - 1].Weather!.Traffic!.FirstAlert == null,
                        $"{label} no command change before the first alert");
                    foreach (int index in new[] { alert - 1, alert, alert + 1, traffic.Closest.Tick - 1 })
                    {
                        var resumed = Fly(physics, run[index].Copy(), restore: true);
                        Check(resumed.Length + index == run.Length && run.Skip(index).Zip(resumed).All(p => Same(p.First, p.Second)),
                            $"{label} restore committed traffic and aircraft at {index}");
                    }
                    continued = ReplayApproachInputs(physics, run, alert, baseline);
                    var hit = continued[^1];
                    var events = hit.Weather!.Traffic!;
                    Check(events.FirstLoss?.Tick < events.ContactTick && events.ContactTick == hit.Weather.Tick &&
                        events.Closest.Gap.Metres <= 0 && hit.Failure == "接触通勤机" && hit.WindFinished &&
                        hit.Weather.Escape == null && !hit.GoAround && profile.Trial.Reject(hit) != null,
                        $"{label} continued 53003 inputs loss={events.FirstLoss?.Tick} contact={events.ContactTick} " +
                        $"min={events.Closest.Gap.Metres:F4} failure={hit.Failure}");
                }
                else
                {
                    Check(traffic.FirstAlert == null && w.Escape == null && w.Touch != null &&
                        baseline.Length == run.Length && baseline.Zip(run).All(p => SamePlane(p.First, p.Second)),
                        $"{label} early crossing leaves the 53003 controls and landing intact");
                }
                runs.Add(run);
            }
            var report = WindReport.Save(Path.Combine(project, "reports"), runs, [continued!]);
            VerifyReport(report, [.. runs, continued!]);
            Check(true, $"{mode} traffic telemetry, continuous clearance and all three outcomes");
            Console.WriteLine($"Traffic report: {report}");
        }
        return passed;
    }

    void CheckTrafficEvents(WindProfile profile)
    {
        var path = profile.Traffic!;
        var f = profile.Start();
        var body = new Vector3((float)path.XAt(1), (float)path.HeightM, (float)path.ZM);
        f.Reference = new Flight(Lesson.Approach) { Pos = body };
        f.FinishStep(f.Pos, body, false, Flight.StepTime);
        Check(f.Weather!.Traffic is { ReferenceContactTick: 1, FirstLoss: null, ContactTick: null } &&
            !f.End && !f.WindFinished, "traffic reference-only contact cannot terminate the main aircraft");

        f.Reference = null;
        f.Pos = body + Vector3.UnitY * 30;
        f.FinishStep(f.Pos, null, false, Flight.StepTime);
        Check(f.Weather.Traffic is { FirstLoss.Tick: 2, ContactTick: null } &&
            !f.End && profile.Trial.Reject(f) == "交通间隔不足", "non-contact separation loss prevents a pass");

        var withoutExpectation = new WindProfile(profile.Seed, profile.Name, profile.OffsetM, false, profile.Keys.ToArray())
            { Traffic = path };
        var real = profile.Start();
        var altered = withoutExpectation.Start();
        while (!real.WindFinished && real.Weather!.Tick < 7200)
        {
            real.Advance(default);
            altered.Advance(default);
            if (!SamePlane(real, altered) || real.Weather!.Traffic != altered.Weather!.Traffic)
                throw new InvalidDataException("Expected outcome affected flight or traffic");
        }
        Check(real.GoAround && real.WindFinished && real.Weather!.Escape?.TrafficId == path.Id &&
            withoutExpectation.Trial.Reject(altered) != null, "expected result changes acceptance only, not guidance");
    }

    static void VerifyTrafficRow(Func<string, string> get, Flight[] trace, int tick, int runId)
    {
        var weather = trace[tick].Weather!;
        var t = weather.Traffic!;
        var plan = weather.Profile.Traffic!;
        double Number(string key) => double.Parse(get(key), System.Globalization.CultureInfo.InvariantCulture);
        if (Number("run_id") != runId || get("traffic_id") != plan.Id ||
            Number("traffic_x_m") != plan.XAt(tick) || Number("traffic_y_m") != plan.HeightM ||
            Number("traffic_z_m") != plan.ZM || Number("traffic_vx_mps") != plan.SpeedXMps ||
            Number("traffic_gap_m") != t.Step.Gap.Metres || Number("step_fraction") != t.Step.Gap.Fraction ||
            Number("min_gap_m") != t.Closest.Gap.Metres || Number("min_gap_tick") != t.Closest.Tick ||
            Number("min_gap_fraction") != t.Closest.Gap.Fraction || Number("forecast_gap_m") != t.Forecast.Gap.Metres ||
            Number("forecast_in_s") != t.Forecast.Gap.Fraction * plan.LookaheadSeconds ||
            bool.Parse(get("conflict")) != t.Conflict || bool.Parse(get("first_alert")) != (t.FirstAlert?.Tick == tick) ||
            bool.Parse(get("first_loss")) != (t.FirstLoss?.Tick == tick) || bool.Parse(get("contact")) != (t.ContactTick == tick) ||
            bool.Parse(get("traffic_escape")) != (weather.Escape?.Tick == tick && weather.Escape.TrafficId != null) ||
            (get("reference_min_gap_m") == "" ? (double?)null : Number("reference_min_gap_m")) != t.ReferenceClosest?.Gap.Metres ||
            bool.Parse(get("reference_contact")) != (t.ReferenceContactTick == tick))
            throw new InvalidDataException($"Invalid traffic telemetry at {runId}/{tick}");
    }

    // Replay the baseline controls and configuration. Contact detection stays active.
    static Flight[] ReplayApproachInputs(Dynamics physics, Flight[] run, int alert, Flight[] baseline)
    {
        var trace = run.Take(alert + 1).ToList();
        var f = trace[^1].Copy();
        f.Auto = default;
        physics.Bind(f, true);
        for (int i = alert + 1; i < baseline.Length && !f.WindFinished; i++)
        {
            var sample = baseline[i];
            f.Gear = sample.Gear;
            f.Hook = sample.Hook;
            physics.Step(f, sample.Input);
            if (f.Pos != sample.Pos || f.Vel != sample.Vel || f.Att != sample.Att)
                throw new InvalidDataException($"Replayed inputs left the baseline at {i}");
            trace.Add(f.Copy());
        }
        return trace.ToArray();
    }

    void CheckTrafficConfig(string project, WindConfig wind)
    {
        string json = File.ReadAllText(Path.Combine(project, "docs", ApproachTraffic.FileName));
        void Reject(string name, Action<JsonNode> edit)
        {
            var data = JsonNode.Parse(json)!;
            edit(data);
            try { ApproachTraffic.Parse(data.ToJsonString(), wind); }
            catch (InvalidDataException) { Check(true, $"traffic rejects {name}"); return; }
            throw new InvalidDataException($"Accepted invalid traffic: {name}");
        }
        Reject("unknown wind", n => n["wind_seed"] = 54001);
        Reject("invalid clock", n => n["physics_hz"] = 60);
        Reject("duplicate seed", n => n["profiles"]![1]!["seed"] = 54001);
        Reject("start overlap", n => { n["z_m"] = 2099; n["height_m"] = 60; n["profiles"]![0]!["crossing_tick"] = 1; });
        Reject("zero horizon", n => n["lookahead_ticks"] = 0);
        Reject("missing crossing", n => n["profiles"]![1]!["crossing_tick"] = -1);
        Reject("nonfinite motion", n => n["speed_x_mps"] = JsonNode.Parse("1e999"));
        Reject("invalid radius", n => n["traffic_radius_m"] = 0);
        Reject("ground overlap", n => n["height_m"] = 11);
        var plan = ApproachTraffic.Parse(json, wind)[0].Traffic!;
        var crossing = plan.CrossingTick;
        var parallel = new Vector3(60, 0, 0);
        var safe = plan.Predict(crossing, new(36, 14, 1095), parallel);
        var close = plan.Predict(crossing, new(35, 14, 1095), parallel);
        var touch = plan.Predict(crossing, new(21, 14, 1095), parallel);
        Check(safe.Metres == 15 && safe.Violation == null && close.Violation == CoastViolation.InsufficientClearance &&
            touch.Violation == CoastViolation.Contact, "traffic co-moving, exact clearance and tangential contact");
        var sweep = CoastGap.Sweep(plan.Id, new(-40, 0, 0), new(40, 0, 0), 21, 15);
        Check(sweep is { Fraction: .5, Metres: -21, Violation: CoastViolation.Contact },
            "traffic swept contact with both endpoints clear");
        Check(plan.Predict(crossing, new(306, 14, 1095), default).Violation == null &&
            plan.Predict(crossing, new(305, 14, 1095), default).Violation != null &&
            plan.Predict(crossing, new(-40, 14, 1095), default).Violation == null, "finite horizon and diverging traffic");
    }
}
