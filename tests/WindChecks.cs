using FlightLab;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

sealed partial class WindChecks
{
    int passed;
    void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidDataException($"Wind check failed: {name}");
        Console.WriteLine($"PASS {name}");
        passed++;
    }

    static string Project()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "project.godot"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Cannot locate FlightLab");
    }

    public int Run(params Solver[] engines)
    {
        var project = Project();
        var config = WindConfig.Load(project);
        CheckConfig(config, File.ReadAllText(Path.Combine(project, "docs", WindConfig.FileName)));
        foreach (var mode in engines)
        {
            using var physics = new Dynamics(project);
            physics.Select(mode);
            var runs = new List<Flight[]>();
            foreach (var profile in config.Profiles)
            {
                var run = Fly(physics, profile.Start());
                var end = run[^1];
                var weather = end.Weather!;
                string label = $"{mode} {profile.Seed}";
                string? why = profile.Trial.Reject(end);
                string info = $"{label} {end.Auto.Phase} end={weather.Tick} landing={end.Landed} goAround={end.GoAround}" +
                    $" touch={weather.Touch} escape={weather.Escape} {why}";
                Check(why == null && (profile.ExpectClimb
                    ? weather.Escape != null && weather.Touch == null && !end.Ground && end.Vel.Y > 0
                    : weather.Escape == null && weather.Touch != null && end.Landed && !end.GoAround), info);
                var repeat = Fly(physics, profile.Start());
                Check(run.Length == repeat.Length && run.Zip(repeat).All(p => Same(p.First, p.Second)),
                    $"{label} repeat all committed states and events");
                if (profile.Seed == 53002)
                {
                    var baseline = Fly(physics, Trial.Plan[1].Start());
                    Check(baseline.Length == run.Length && run.Zip(baseline).All(p => SamePlane(p.First, p.Second)),
                        $"{label} reproduces F6 fixed crosswind");
                }
                if (profile.Seed is 53003 or 53004)
                {
                    const int point = 1380;
                    var resumed = Fly(physics, run[point].Copy(), restore: true);
                    Check(resumed.Length + point == run.Length && run.Skip(point).Zip(resumed).All(p => Same(p.First, p.Second)),
                        $"{label} mid-gust checkpoint to terminal state");
                }
                runs.Add(run);
            }
            var mild = runs.Single(r => r[0].Weather!.Profile.Seed == 53003);
            var strong = runs.Single(r => r[0].Weather!.Profile.Seed == 53004);
            Check(mild.Take(1321).Zip(strong).All(pair => SamePlane(pair.First, pair.Second)) &&
                mild[1321].Wind != strong[1321].Wind && mild[1321].Input != strong[1321].Input,
                $"{mode} profiles first affect guidance at step 1321");
            var report = WindReport.Save(Path.Combine(project, "reports"), runs);
            VerifyReport(report, runs);
            Check(true, $"{mode} exported wind, velocities, events and empty traffic gaps");
            Console.WriteLine($"Wind report: {report}");
        }
        return passed;
    }

    static void VerifyReport(string report, List<Flight[]> runs)
    {
        var root = Path.GetDirectoryName(report)!;
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "summary.json")))!["Runs"]!.AsArray();
        using var rows = File.ReadLines(Path.Combine(root, "telemetry.csv")).GetEnumerator();
        if (!rows.MoveNext() || data.Count != runs.Count) throw new InvalidDataException("Incomplete wind report");
        var names = rows.Current.Split(',');
        var columns = names.Select((name, i) => (name, i)).ToDictionary(item => item.name, item => item.i);
        int runId = 0;
        foreach (var trace in runs)
        {
            var weather = trace[^1].Weather!;
            var summary = data[runId++]!;
            var traffic = weather.Traffic;
            var expected = traffic?.ContactTick != null ? "进近未完成" : weather.Profile.ExpectClimb ? "复飞完成" : "着陆停稳";
            if (summary["Seed"]!.GetValue<int>() != weather.Profile.Seed || summary["RunId"]!.GetValue<int>() != runId ||
                summary["StartTick"]!.GetValue<int>() != 0 || summary["EndTick"]!.GetValue<int>() != trace.Length - 1 ||
                summary["Outcome"]!.GetValue<string>() != expected ||
                !summary.AsObject().ContainsKey("MinimumTrafficGapM") || summary["MinimumTrafficGapM"]?.GetValue<double>() != traffic?.Closest.Gap.Metres ||
                summary["Traffic"]?["FirstAlert"]?["Tick"]?.GetValue<int>() != traffic?.FirstAlert?.Tick ||
                summary["Traffic"]?["Closest"]?["Tick"]?.GetValue<int>() != traffic?.Closest.Tick ||
                summary["Traffic"]?["FirstLoss"]?["Tick"]?.GetValue<int>() != traffic?.FirstLoss?.Tick ||
                summary["Traffic"]?["ContactTick"]?.GetValue<int>() != traffic?.ContactTick ||
                summary["ReplayedLandingInputs"]!.GetValue<bool>() != (traffic?.ContactTick != null) ||
                summary["Touchdown"]?["Tick"]?.GetValue<int>() != weather.Touch?.Tick ||
                summary["Escape"]?["Tick"]?.GetValue<int>() != weather.Escape?.Tick)
                throw new InvalidDataException("Wind summary events differ");
            for (int tick = 0; tick < trace.Length; tick++)
            {
                if (!rows.MoveNext()) throw new InvalidDataException("Truncated wind telemetry");
                var fields = rows.Current.Split(',');
                string Get(string key) => fields[columns[key]];
                float Number(string key) => float.Parse(Get(key), CultureInfo.InvariantCulture);
                var wind = new Vector3(Number("wind_x_mps"), Number("wind_y_mps"), Number("wind_z_mps"));
                var velocity = new Vector3(Number("vx_mps"), Number("vy_mps"), Number("vz_mps"));
                if (fields.Length != names.Length || Number("seed") != weather.Profile.Seed || Number("tick") != tick ||
                    wind != weather.Profile.At(tick) || velocity != trace[tick].Vel || (traffic == null && Get("traffic_gap_m") != "") ||
                    Number("ground_speed_mps") != new Vector2(velocity.X, velocity.Z).Length() ||
                    Number("airspeed_mps") != (velocity - wind).Length() ||
                    (Get("touch_x_m") != "") != (weather.Touch?.Tick == tick) ||
                    bool.Parse(Get("escape_decision")) != (weather.Escape?.Tick == tick) ||
                    trace[tick].Reference is { } other && Number("reference_wind_x_mps") != other.Wind.X)
                    throw new InvalidDataException($"Inconsistent wind telemetry at {weather.Profile.Seed}/{tick}");
                if (traffic != null) VerifyTrafficRow(Get, trace, tick, runId);
            }
        }
        if (rows.MoveNext()) throw new InvalidDataException("Unexpected wind telemetry");
    }

    static bool SamePlane(Flight a, Flight b) =>
        a.Pos == b.Pos && a.Att == b.Att && a.Vel == b.Vel && a.Wind == b.Wind && a.Input == b.Input &&
        a.Ground == b.Ground && a.Auto.Phase == b.Auto.Phase && a.Failure == b.Failure && a.Sink == b.Sink &&
        a.Landed == b.Landed && a.GoAround == b.GoAround && a.Throttle == b.Throttle &&
        (a.Reference == null ? b.Reference == null : b.Reference != null && SamePlane(a.Reference, b.Reference));

    static bool Same(Flight a, Flight b) => SamePlane(a, b) && a.Weather == b.Weather;

    static Flight[] Fly(Dynamics physics, Flight f, bool restore = false)
    {
        physics.Bind(f, restore);
        var trace = new List<Flight> { f.Copy() };
        while (!f.End && !f.Auto.Done && !f.WindFinished)
        {
            bool frozen = f.Reference?.End == true;
            int tick = (f.Weather?.Tick ?? 0) + 1;
            physics.Step(f, default);
            if (f.Weather is { } w && (w.Tick != tick || f.Wind != w.Profile.At(tick) ||
                (f.Air + f.Wind - f.Vel).Length() > .00001f ||
                f.Reference is { } other && !frozen && (other.Wind != f.Wind || other.Input != f.Input ||
                    other.Time != f.Time || (other.Air + other.Wind - other.Vel).Length() > .00001f)))
                throw new InvalidDataException($"{physics.Mode} invalid wind or reference at {tick}");
            trace.Add(f.Copy());
        }
        return trace.ToArray();
    }

    void CheckConfig(WindConfig config, string json)
    {
        var a = config.Select(53003);
        var b = config.Select(53004);
        Check(config.Profiles.Count == 4 && config.Profiles[config.PreviewIndex] == a &&
            config.Select(53001).At(2000) == Vector3.Zero && config.Select(53002).At(2000) == new Vector3(4, 0, 0),
            "wind seed selection and constant controls");
        Check(a.At(1319).X == -12 && a.At(1320).X == -12 && Math.Abs(a.At(1321).X + 11.85) < .00001 &&
            a.At(1380).X == -3 && b.At(1380).X == 0 && a.At(1440).X == 6 && b.At(4000).X == 12,
            "wind transition endpoints, interpolation and final hold");
        var f = a.Start();
        for (int i = 0; i < 1380; i++) f.Advance(default);
        var copy = f.Copy();
        f.Advance(default);
        Check(copy.Weather?.Tick == 1380 && copy.Wind.X == -3 && f.Wind != copy.Wind && a.Start().Wind.X == -12,
            "wind snapshot isolation and reset");
        void Reject(string label, Action<JsonNode> edit)
        {
            var data = JsonNode.Parse(json)!;
            edit(data);
            try { WindConfig.Parse(data.ToJsonString()); }
            catch (InvalidDataException) { Check(true, $"wind rejects {label}"); return; }
            throw new InvalidDataException($"Accepted invalid wind config: {label}");
        }
        Reject("wrong frequency", n => n["physics_hz"] = 60);
        Reject("duplicate seed", n => n["profiles"]![0]!["seed"] = 53002);
        Reject("unknown preview", n => n["preview_seed"] = 0);
        Reject("missing initial wind", n => n["profiles"]![0]!["keys"]![0]!["tick"] = 1);
        Reject("duplicate tick", n => n["profiles"]![2]!["keys"]![2]!["tick"] = 1320);
        Reject("nonfinite wind", n => n["profiles"]![1]!["keys"]![0]!["x_mps"] = JsonNode.Parse("1e999"));
        Reject("invalid outcome", n => n["profiles"]![1]!["expected"] = "Other");
    }
}
