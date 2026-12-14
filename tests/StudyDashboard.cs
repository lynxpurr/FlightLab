using FlightLab;
using System.Globalization;
using System.Text;
using System.Text.Json;

static partial class FlightStudy
{
    sealed record Inputs(string Native, string Chrono, string Controls, string A, string B2,
        string Feedback, string[] W, string[]? Endurance);
    sealed record Cell(string Engine, string Group, string Case, int Seed, LevelResult Score);
    sealed record Comparison(string Engine, string Group, LevelTally Tally, int Both, int OnlyB,
        int OnlyControl, int Neither, double? MeanHeightRmse, double Variation);
    sealed record ClockResult(string Engine, double Ratio, int Frames, int Windows, double P95Ms,
        double P99Ms, double TakeoverP95Ms, bool Passed);

    public static void VerifyClock(string folder, string model)
    {
        Console.WriteLine(Json(CheckClock(folder, new B1Profile(model))));
    }

    static ClockResult CheckClock(string folder, B1Profile profile)
    {
        var m = Read(folder, "manifest.json");
        var s = Read(folder, "summary.json");
        string engine = s.GetProperty("Engine").GetString()!;
        int frames = s.GetProperty("RenderedFrames").GetInt32();
        if (m.GetProperty("Status").GetString() != "complete" || m.GetProperty("Version").GetString() != "endurance-1" ||
            m.GetProperty("Short").GetBoolean() || s.GetProperty("Short").GetBoolean() ||
            m.GetProperty("Model").GetString() != profile.Protocol.Model || m.GetProperty("Mapping").GetString() != profile.Protocol.Mapping ||
            m.GetProperty("Engine").GetString() != engine || engine is not ("Native" or "Chrono") ||
            m.GetProperty("Steps").GetInt32() != 72600 || m.GetProperty("Warmup").GetInt32() != 600 ||
            m.GetProperty("Takeovers").GetInt32() != 20 || s.GetProperty("Steps").GetInt32() != 72000 ||
            s.GetProperty("Windows").GetInt32() != 12000 || frames < 1) throw new InvalidDataException("Incomplete endurance run");
        var ms = new List<double>();
        int seq = 0;
        foreach (string line in File.ReadLines(Path.Combine(folder, "windows.jsonl")))
        {
            var data = JsonElement.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var w = data.GetProperty("Window").Deserialize<LevelWindow>(LevelLog.Json)!;
            var b = data.GetProperty("Brain").Deserialize<BrainReadout>(LevelLog.Json)!;
            double response = data.GetProperty("ResponseMs").GetDouble();
            if (w.Tick != seq * 6 || w.Seq != seq || w.BrainSteps != 500 || w.Applied != CountFilter.Clip(w.Raw) ||
                w.Raw.Length != 4 || w.Observation.Length != 12 || !double.IsFinite(response) ||
                !(w.DecisionMs >= 0 && response >= w.DecisionMs) ||
                profile.Decode(b.Counts).Zip(w.Raw).Any(x => !(Math.Abs(x.First - x.Second) <= 1e-10)))
                throw new InvalidDataException("Invalid endurance window " + seq);
            if (seq++ >= 100) ms.Add(response);
        }
        var handoffs = s.GetProperty("TakeoverMs").Deserialize<double[]>()!;
        if (ms.Count != 12000 || handoffs.Length != 20 || handoffs.Any(h => !double.IsFinite(h) || h <= 0))
            throw new InvalidDataException("Incomplete endurance samples");
        double ratio = 600 / s.GetProperty("Seconds").GetDouble();
        ms.Sort();
        double p95 = ms[11399], p99 = ms[11879], handoff = handoffs.Order().ElementAt(18);
        bool passed = ratio >= .98 && p95 <= 40 && p99 <= 50 && handoff <= 100;
        if (!double.IsFinite(ratio) || ratio <= 0 || ratio != s.GetProperty("Ratio").GetDouble() ||
            p95 != s.GetProperty("P95Ms").GetDouble() || p99 != s.GetProperty("P99Ms").GetDouble() ||
            handoff != s.GetProperty("TakeoverP95Ms").GetDouble() || passed != s.GetProperty("Passed").GetBoolean())
            throw new InvalidDataException("Inconsistent endurance timing");
        return new(engine, ratio, frames, ms.Count, p95, p99, handoff, passed);
    }

    public static void Dashboard(string root, string file)
    {
        var inputs = JsonSerializer.Deserialize<Inputs>(File.ReadAllText(file), LevelLog.Json)!;
        string PathOf(string name) => Path.GetFullPath(name, Path.GetDirectoryName(Path.GetFullPath(file))!);
        var native = PathOf(inputs.Native);
        var chrono = PathOf(inputs.Chrono);
        var controls = PathOf(inputs.Controls);
        var suite = LevelSuite.Load(root);
        var config = FeedbackPlan.Read(Path.Combine(root, "docs", FeedbackPlan.FileName));
        B1Controls.Run(root, native, chrono, null, controls);
        var profile = new B1Profile(native);
        string model = profile.Protocol.Model;
        var b1 = Read(native, "model.json");
        var cells = new List<Cell>();
        foreach (var r in Read(controls, "summary.json").GetProperty("Rows").EnumerateArray())
            cells.Add(new(r.GetProperty("Engine").GetString()!, r.GetProperty("Group").GetString()!,
                r.GetProperty("Case").GetString()!, r.GetProperty("Seed").GetInt32(), r.GetProperty("Result").Deserialize<LevelResult>(LevelLog.Json)!));

        var networks = new List<object>();
        var traces = new List<object>();
        var studyFiles = new Dictionary<string,string>();
        var tags = new[] { "A", "B2", "feedback" }.Concat(config.RewireSeeds.Select(s => "W" + s)).ToArray();
        if (inputs.W.Length != config.RewireSeeds.Length) throw new InvalidDataException("Expected all W controls");
        var paths = new[] { inputs.A, inputs.B2, inputs.Feedback }.Concat(inputs.W).Select(PathOf);
        foreach (var (tag, path) in tags.Zip(paths))
        {
            Verify(path);
            var m = Read(path, "manifest.json").Deserialize<Manifest>(LevelLog.Json)!;
            var expected = tag == "A" ? b1.GetProperty("profile").GetProperty("model").GetString() : model;
            var meta = Read(path, "model.json");
            if (tag != (m.Mode == "W" ? "W" + m.Network : m.Mode) ||
                (m.Mode == "W" ? meta.GetProperty("parent").GetString() : m.Model) != expected ||
                m.Mode == "feedback" && Hash(Path.Combine(path, "direct.json")) != Hash(Path.Combine(controls, "direct.json")))
                throw new InvalidDataException("Wrong group or parent " + tag);
            studyFiles.Add(tag, Hash(Path.Combine(path, "manifest.json")));
            var rows = Read(path, "summary.json").GetProperty("Rows").Deserialize<Row[]>(LevelLog.Json)!;
            if (m.Mode == "W")
            {
                var audit = meta.GetProperty("audit");
                if (m.Mapping != profile.Protocol.Mapping ||
                    Json(meta.GetProperty("teacher")) != Json(b1.GetProperty("teacher")) ||
                    Json(meta.GetProperty("splits")) != Json(b1.GetProperty("split_hashes")) ||
                    meta.GetProperty("n_train").GetInt32() != 9600 || meta.GetProperty("n_validation").GetInt32() != 3600 ||
                    !meta.GetProperty("penalties").Deserialize<double[]>()!.SequenceEqual(new[] { .01, .1, 1, 10, 100 }))
                    throw new InvalidDataException("W training mismatch");
                networks.Add(new { Audit = audit, Rank = meta.GetProperty("rank").GetInt32(),
                    Penalty = meta.GetProperty("selected").GetDouble(), Spikes = rows.Sum(r => r.Spikes),
                    Readout = rows.Sum(r => r.ReadoutSpikes), Nonzero = rows.Sum(r => r.Nonzero) });
            }
            if (m.Mode == "feedback")
            {
                foreach (var r in rows.Where(r => r.EventTick.HasValue))
                {
                    var dir = Path.Combine(path, $"{r.Engine}-{r.Group}-{r.Case}-{r.Seed}");
                    // Keep 20 Hz, including the exact injection and the state immediately before it.
                    var samples = File.ReadLines(Path.Combine(dir, "state.csv")).Skip(1)
                        .Where((_, i) => i % 6 == 0)
                        .Select(line => line.Split(',').TakeLast(4).Select(v => Math.Round(double.Parse(v, CultureInfo.InvariantCulture), 5)).ToArray());
                    var axes = File.ReadLines(Path.Combine(dir, "windows.jsonl"))
                        .Select(s => JsonSerializer.Deserialize<LevelWindow>(s, LevelLog.Json)!.Applied)
                        .Select(a => new[] { a.Pitch, a.Roll, a.Yaw, a.Thrust }.Select(v => Math.Round(v, 5)).ToArray());
                    traces.Add(new { r.Engine, r.Case, r.Group, r.EventTick, r.Recovered, r.RecoveryTicks,
                        r.Score.Failure, r.Score.Variation, Errors = samples.ToArray(), Actions = axes.ToArray() });
                }
            }
            else cells.AddRange(rows.Select(r => new Cell(r.Engine, tag, r.Case, r.Seed, r.Score)));
        }

        var comparisons = new List<Comparison>();
        var stats = new List<object>();
        var csv = new StringBuilder("engine,group,case,seed,passed,failure,height,speed,heading,bank,pitch_tv,roll_tv,yaw_tv,thrust_tv\n");
        foreach (var engine in new[] { "Native", "Chrono" })
        {
            var byGroup = cells.Where(c => c.Engine == engine).GroupBy(c => c.Group);
            var b = byGroup.Single(g => g.Key == "B").ToDictionary(c => (c.Case, c.Seed));
            foreach (var group in byGroup)
            {
                var tally = LevelTally.Count(suite, group.Select(c => (c.Case, c.Seed, c.Score.Passed)));
                int[] matrix = new int[4];
                var trials = group.Where(c => !suite.Diagnostic(c.Case)).ToArray();
                foreach (var r in group)
                {
                    var result = r.Score;
                    var a = result.Rmse;
                    csv.Append(FormattableString.Invariant($"{engine},{group.Key},{r.Case},{r.Seed},{result.Passed},{result.Failure},{a?.HeightM},{a?.AirspeedMps},{a?.HeadingDeg},{a?.BankDeg},{result.Variation[0]},{result.Variation[1]},{result.Variation[2]},{result.Variation[3]}\n"));
                    if (!suite.Diagnostic(r.Case))
                        matrix[(b[(r.Case, r.Seed)].Score.Passed ? 0 : 2) + (result.Passed ? 0 : 1)]++;
                }
                comparisons.Add(new(engine, group.Key, tally, matrix[0], matrix[1], matrix[2], matrix[3],
                    trials.All(t => t.Score.Rmse != null) ? trials.Average(t => t.Score.Rmse!.Value.HeightM) : null,
                    trials.Average(t => t.Score.Variation.Sum())));
            }
            var table = comparisons.Where(t => t.Engine == engine).ToDictionary(t => t.Group);
            bool beats(string name) => table[name].OnlyB - table[name].OnlyControl >= config.MinPairedDifference;
            stats.Add(new { Engine = engine, E2 = table["B"].Tally.MeetsTarget,
                Activity = table["B"].Tally.MeetsTarget && beats("Z") && beats("S") && beats("T"),
                Topology = beats("D") && config.RewireSeeds.All(s => beats("W" + s)) });
        }
        var clocks = (inputs.Endurance ?? []).Select(x => CheckClock(PathOf(x), profile)).ToArray();
        if (clocks.Length != 0 && (clocks.Length != 2 || clocks.Select(c => c.Engine).Distinct().Count() != 2))
            throw new InvalidDataException("Two different endurance engines required");
        var data = new { Model = model, StudyFiles = studyFiles, Groups = comparisons, Stats = stats,
            Networks = networks, Traces = traces, Clocks = clocks };
        var output = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-matrix-{Guid.NewGuid():N}");
        var template = File.ReadAllText(Path.Combine(root, "tests", "StudyPage.html"));
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "episodes.csv"), csv.ToString());
        File.WriteAllText(Path.Combine(output, "summary.json"), Json(data));
        File.WriteAllText(Path.Combine(output, "index.html"), template.Replace("/*STUDY_DATA*/", Json(data)));
        Console.WriteLine(output);
    }
}
