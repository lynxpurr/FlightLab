using FlightLab;
using System.Text;
using System.Text.Json;

static partial class FlightStudy
{
    sealed record TrialRow(string Arm, string Case, int Seed, bool Diagnostic, LevelResult Score,
        LevelResult Reference, long Spikes, long CountTotal, double DecisionMs, double P99Ms);
    sealed record TrialGroup(Arm Arm, string Model, string? Targets, LevelTally Tally, int Both, int OnlyB,
        int OnlyControl, int Neither, int NetB, string Comparison, double MeanVariation, double MeanBVariation,
        int Settled, double? MeanSettledSeconds, double? MeanBSettledSeconds, double DecisionMs, double[] MeanSaturation);

    static TrialRow ScoreTrial(string folder, Setup setup, Arm arm, LevelCase c, int seed, string key)
    {
        var encoder = setup.Encoder(seed);
        var model = setup.Models[arm.Tag];
        using var signals = File.OpenText(Path.Combine(folder, "signals.jsonl"));
        var times = new List<double>();
        long spikes = 0, total = 0;
        var score = LevelLog.Replay(folder, setup.Suite, c, arm.Key, w =>
        {
            var signal = JsonSerializer.Deserialize<Signal>(signals.ReadLine()
                ?? throw new InvalidDataException("Missing counts " + key), LevelLog.Json)!;
            int[] counts = ReadCounts(arm, signal, w.Seq, encoder.Step(w.Observation));
            var raw = Decode(arm, model, setup.Parent, counts);
            if (!raw.SequenceEqual(w.Raw) || CountFilter.Clip(raw) != w.Applied)
                throw new InvalidDataException($"Wrong readout {arm.Key} {key} seq={w.Seq}");
            times.Add(w.DecisionMs);
            spikes += signal.Output?.Spikes ?? 0;
            total += counts.Sum();
        }, arm.BrainSteps);
        if (signals.ReadLine() != null || times.Count == 0 || times.Count != score.Windows)
            throw new InvalidDataException("Signal coverage " + key);
        return new(arm.Key, c.Id, seed, setup.Suite.Diagnostic(c.Id), score, setup.Baseline[(arm.Engine, key)],
            spikes, total, times.Sum(), times.Order().ElementAt((int)Math.Ceiling(.99 * times.Count) - 1));
    }

    static TrialGroup CompareTrials(Setup setup, Arm arm, TrialRow[] rows)
    {
        var tally = LevelTally.Count(setup.Suite, rows.Select(r => (r.Case, r.Seed, r.Score.Passed)));
        var trials = rows.Where(r => !r.Diagnostic).ToArray();
        int both = trials.Count(r => r.Reference.Passed && r.Score.Passed);
        int onlyB = trials.Count(r => r.Reference.Passed && !r.Score.Passed);
        int onlyControl = trials.Count(r => !r.Reference.Passed && r.Score.Passed);
        int neither = trials.Length - both - onlyB - onlyControl;
        int net = onlyB - onlyControl;
        var model = setup.Models[arm.Tag];
        string comparison = net >= 4 ? "B1" : net <= -4 ? "control" : "unresolved";
        double? Seconds(IEnumerable<int?> ticks) => ticks.Average(t => (double?)t / setup.Suite.PhysicsHz);
        return new(arm, model.Model, model.Targets, tally, both, onlyB, onlyControl, neither, net, comparison,
            trials.Average(r => r.Score.Variation.Sum()), trials.Average(r => r.Reference.Variation.Sum()),
            trials.Count(r => r.Score.SettledAt != null), Seconds(trials.Select(r => r.Score.SettledAt)),
            Seconds(trials.Select(r => r.Reference.SettledAt)), trials.Sum(r => r.DecisionMs),
            Enumerable.Range(0, 4).Select(i => trials.Average(r => r.Score.Saturation[i])).ToArray());
    }

    static void CheckSchedule(Schedule expected, string actual)
    {
        if (actual != Json(expected))
            throw new InvalidDataException("Source, model, graph or schedule mismatch");
    }

    static void ReplayAttribution(Setup setup, string dir, bool writing)
    {
        string PathOf(string name) => Path.Combine(dir, name);
        var schedule = setup.Schedule;
        if (File.ReadAllText(PathOf("status.txt")) != (writing ? "running" : "complete"))
            throw new InvalidDataException("Incomplete attribution run");
        CheckSchedule(schedule, File.ReadAllText(PathOf("schedule.json")));
        void Record(string name, string content)
        {
            if (writing) File.WriteAllText(PathOf(name), content);
            else if (File.ReadAllText(PathOf(name)) != content)
                throw new InvalidDataException("Attribution replay mismatch " + name);
        }
        void ExactDirectories(string folder, IEnumerable<string> names)
        {
            if (!names.ToHashSet(StringComparer.Ordinal).SetEquals(Directory.EnumerateDirectories(folder)
                .Select(d => Path.GetFileName(d))))
                throw new InvalidDataException("Missing, repeated or unexpected trial folder");
        }
        ExactDirectories(dir, schedule.Arms.Select(a => a.Key));
        var files = new Dictionary<string,string>();
        var rows = new List<TrialRow>();
        var groups = new List<TrialGroup>();
        var csv = new StringBuilder("arm,case,seed,diagnostic,passed,b1_passed,first_failure,failure_tick,windows,settled_tick,height_m,speed_mps,heading_deg,bank_deg,variation,pitch_sat,roll_sat,yaw_sat,thrust_sat,decision_ms,p99_ms,spikes,count_total\n");
        var trials = Trials(setup.Suite).ToArray();
        foreach (var arm in schedule.Arms)
        {
            ExactDirectories(PathOf(arm.Key), trials.Select(t => t.Key));
            var batch = new List<TrialRow>();
            foreach (var (c, seed, key) in trials)
            {
                var folder = $"{arm.Key}/{key}";
                var r = ScoreTrial(PathOf(folder), setup, arm, c, seed, key);
                foreach (var name in new[] { "state.csv", "windows.jsonl", "signals.jsonl" })
                    files.Add($"{folder}/{name}", Hash(PathOf($"{folder}/{name}")));
                batch.Add(r);
                var s = r.Score;
                var a = s.Rmse;
                var l = s.Saturation;
                csv.Append(FormattableString.Invariant($"{r.Arm},{c.Id},{seed},{r.Diagnostic},{s.Passed},{r.Reference.Passed},{s.Failure},{s.FailedAt},{s.Windows},{s.SettledAt},{a?.HeightM},{a?.AirspeedMps},{a?.HeadingDeg},{a?.BankDeg},{s.Variation.Sum()},{l[0]},{l[1]},{l[2]},{l[3]},{r.DecisionMs},{r.P99Ms},{r.Spikes},{r.CountTotal}\n"));
            }
            var group = CompareTrials(setup, arm, batch.ToArray());
            rows.AddRange(batch);
            groups.Add(group);
            Console.WriteLine($"{arm.Key} {group.Tally.Passed}/{group.Tally.Total} trim {group.Tally.TrimPassed}/4 " +
                $"B1-control {group.NetB} TV {group.MeanVariation:F4}");
        }
        if (rows.Count != 576 || groups.Count != 16 || rows.Count(r => r.Diagnostic) != 64)
            throw new InvalidDataException("Incomplete attribution matrix");
        Record("episodes.csv", csv.ToString());
        Record("summary.json", Json(new { Version = TrialVersion, Groups = groups, Rows = rows }));
        foreach (string name in new[] { "schedule.json", "summary.json", "episodes.csv" })
            files.Add(name, Hash(PathOf(name)));
        Record("manifest.json", Json(new { Version = TrialVersion, Files = files }));
        Console.WriteLine($"Reconstructed {rows.Count} flights, {groups.Count} paired results.");
    }
}
