using FlightLab;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

sealed record LevelId(Solver Engine, LevelGroup Group, string Case, int Seed)
{
    public string Folder => $"{Engine}-{Group}-{Case}-{Seed}";
}

sealed record LevelEpisode(LevelId Id, LevelResult Score);
sealed record LevelGroupResult(Solver Engine, LevelGroup Group, LevelTally Tally);
sealed record LevelSummary(List<LevelEpisode> Episodes, LevelGroupResult[] Groups);

static class LevelBatch
{
    sealed record Manifest(string Format, string Status, string SuiteSha256, string EngineMode, int Planned, int Recorded,
        Dictionary<string, string> Sources, Dictionary<string, string> Files, object EnvironmentInfo);

    const string Version = "FLY-001/level-v1/baseline-2";
    static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static LevelId[] Plan(LevelSuite suite, string mode)
    {
        Solver[] engines = mode switch
        {
            "native" => [Solver.Native],
            "chrono" => [Solver.Chrono],
            "both" => [Solver.Native, Solver.Chrono],
            _ => throw new ArgumentException("Expected level [native|chrono|both]")
        };
        return (from engine in engines from policy in new[] { LevelGroup.Z, LevelGroup.R }
            from c in suite.Cases from seed in suite.Seeds select new LevelId(engine, policy, c.Id, seed)).ToArray();
    }

    static LevelSummary Summarize(LevelSuite suite, List<LevelEpisode> rows)
    {
        var groups = rows.GroupBy(r => (r.Id.Engine, r.Id.Group)).Select(g => new LevelGroupResult(g.Key.Engine,
            g.Key.Group, LevelTally.Count(suite, g.Select(r => (r.Id.Case, r.Id.Seed, r.Score.Passed))))).ToArray();
        return new(rows, groups);
    }

    static void Print(LevelSummary summary)
    {
        foreach (var g in summary.Groups)
            Console.WriteLine($"{g.Engine} {g.Group}  {g.Tally.Passed}/{g.Tally.Total}  trim {g.Tally.TrimPassed}  " +
                $"meets task thresholds: {g.Tally.MeetsTarget}");
    }

    static string Csv(LevelSuite suite, LevelId[] plan, List<LevelEpisode> completed, List<double> times)
    {
        var lines = new List<string>
        {
            "engine,group,case,seed,diagnostic,status,ticks,windows,scored,failed_at,reason,settled_at," +
            "rmse_height,rmse_speed,rmse_heading,rmse_bank,max_height,max_speed,max_heading,max_bank,elapsed_ms"
        };
        foreach (var id in plan)
        {
            string key = $"{id.Engine},{id.Group},{id.Case},{id.Seed},{suite.Diagnostic(id.Case)}";
            int index = completed.FindIndex(x => x.Id == id);
            if (index < 0) { lines.Add(key + ",pending" + new string(',', 15)); continue; }
            var r = completed[index].Score;
            var e = r.Rmse;
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"{key},{(r.Passed ? "pass" : "fail")},{r.Steps},{r.Windows},{r.Scored},{r.FailedAt},{r.Failure},{r.SettledAt}," +
                $"{e?.HeightM},{e?.AirspeedMps},{e?.HeadingDeg},{e?.BankDeg},{r.Peak.HeightM},{r.Peak.AirspeedMps}," +
                $"{r.Peak.HeadingDeg},{r.Peak.BankDeg},{times[index]}"));
        }
        return string.Join("\n", lines) + "\n";
    }

    public static void Run(string root, string mode)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "docs", LevelSuite.FileName));
        var suite = LevelSuite.Parse(bytes);
        var plan = Plan(suite, mode);
        var name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        string dir = Path.Combine(root, "reports", "flybrain", name);
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        var sources = Directory.GetFiles(Path.Combine(root, "core"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(root, "tests"), "Level*.cs"))
            .Append(Path.Combine(root, "chrono_scene", "bridge.py"))
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'), Hash);
        var files = new Dictionary<string, string>();
        var completed = new List<LevelEpisode>();
        var times = new List<double>();
        var traces = new List<List<LevelAxes>>();
        var latency = new List<double>();
        var info = new
        {
            Baseline = "6687051a5c2346745e486ec6a1ddd88a5e9a0eb0", Protocol = 1,
            RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture, Environment.ProcessorCount,
            Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            Physics = mode switch { "native" => "Native", "both" => "Native + PyChrono 10 / FLCH0003", _ => "PyChrono 10 / FLCH0003" },
            Command = $"run.cmd level {mode}", suite.PhysicsHz, suite.ControlHz,
            NeuralBackend = "none", BrainSteps = 0, Random = "deterministic", Autopilot = false
        };

        string PathOf(string file) => Path.Combine(dir, file);
        void Save(string status)
        {
            var manifest = new Manifest(Version, status, LevelSuite.Sha256, mode, plan.Length, completed.Count, sources, files, info);
            File.WriteAllText(PathOf("manifest.tmp"), JsonSerializer.Serialize(manifest, LevelLog.Json));
            File.Move(PathOf("manifest.tmp"), PathOf("manifest.json"), true);
        }
        Save("running");
        try
        {
            File.WriteAllBytes(PathOf("suite.json"), bytes);
            LevelSuite.Parse(File.ReadAllBytes(PathOf("suite.json")));
            File.WriteAllText(PathOf("episodes.csv"), Csv(suite, plan, completed, times));
            using var physics = new Dynamics(root);
            foreach (var id in plan)
            {
                if (id.Engine != physics.Mode) physics.Select(id.Engine);
                var c = suite.Cases.Single(x => x.Id == id.Case);
                var trace = new List<LevelAxes>();
                long start = Stopwatch.GetTimestamp();
                var result = LevelLog.Record(PathOf(id.Folder), suite, physics, c, id.Group, trace, latency);
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                traces.Add(trace);
                completed.Add(new(id, result));
                foreach (string file in new[] { id.Folder + "/state.csv", id.Folder + "/windows.jsonl" })
                    files.Add(file, Hash(PathOf(file)));
                File.WriteAllText(PathOf("episodes.csv"), Csv(suite, plan, completed, times));
                Save("running");
            }
            var summary = Summarize(suite, completed);
            File.WriteAllText(PathOf("summary.json"), JsonSerializer.Serialize(summary, LevelLog.Json));
            File.WriteAllText(PathOf("index.html"), LevelPage.Render(suite, summary, traces, latency, mode));
            foreach (string file in new[] { "episodes.csv", "summary.json", "index.html" }) files.Add(file, Hash(PathOf(file)));
            Save("complete");
            Print(summary);
        }
        catch
        {
            Save("incomplete");
            throw;
        }
    }

    public static void Replay(string dir)
    {
        string PathOf(string file) => Path.Combine(dir, file);
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(PathOf("manifest.json")), LevelLog.Json);
        if (m == null || m.Format != Version || m.Status != "complete" || m.SuiteSha256 != LevelSuite.Sha256)
            throw new InvalidDataException("Missing or incomplete level manifest");
        var suite = LevelSuite.Parse(File.ReadAllBytes(PathOf("suite.json")));
        var plan = Plan(suite, m.EngineMode);
        if (m.Planned != plan.Length || m.Recorded != plan.Length || m.Files.Count != 2 * plan.Length + 3 ||
            !Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(plan.Select(id => id.Folder)))
            throw new InvalidDataException("Level batch does not match the expected episode set");
        void Verify(string file)
        {
            if (!m.Files.TryGetValue(file, out string? hash) || hash != Hash(PathOf(file)))
                throw new InvalidDataException($"Level file hash mismatch: {file}");
        }
        var completed = new List<LevelEpisode>();
        foreach (var id in plan)
        {
            Verify(id.Folder + "/state.csv");
            Verify(id.Folder + "/windows.jsonl");
            var result = LevelLog.Replay(PathOf(id.Folder), suite, suite.Cases.Single(c => c.Id == id.Case), id.Group);
            completed.Add(new(id, result));
        }
        var summary = Summarize(suite, completed);
        foreach (string file in new[] { "episodes.csv", "summary.json", "index.html" }) Verify(file);
        if (JsonSerializer.Serialize(summary, LevelLog.Json) != File.ReadAllText(PathOf("summary.json")))
            throw new InvalidDataException("Recomputed results differ from level summary");
        // Wall-clock durations cannot be recovered from flight data. Check them separately.
        var csv = File.ReadAllLines(PathOf("episodes.csv"));
        var times = csv.Skip(1).Select(row => double.Parse(row.Split(',')[^1], CultureInfo.InvariantCulture)).ToList();
        if (times.Count != completed.Count || times.Any(t => !double.IsFinite(t) || t < 0) ||
            Csv(suite, plan, completed, times) != string.Join("\n", csv) + "\n")
            throw new InvalidDataException("Recomputed results differ from episode table");
        Print(summary);
        Console.WriteLine($"Verified {completed.Count} episodes from recorded states and windows.");
    }
}
