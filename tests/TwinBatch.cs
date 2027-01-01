using System.Text.Json;
using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class TwinBatch
{
    const string Version = "FLY-004/ma-03-dev-v2";
    sealed record Results(string Format, bool Neural, string PlanHash, string ResourceHash, Receipt[] Runs, Effects Effects);

    static Results Execute(string root, string dir, string? source, bool verify, bool recompute = false, bool render = false)
    {
        bool neural = source != null;
        var plan = Plan(neural);
        if (recompute && !neural) throw new InvalidDataException("MA-03 recomputation requires AF-02");
        string summary = Path.Combine(dir, "summary.json");
        string planFile = Path.Combine(dir, "plan.json");
        string measurements = Path.Combine(dir, "resources.json");
        Results? saved = null;
        Resources? recorded = null;
        if (verify)
        {
            saved = JsonSerializer.Deserialize<Results>(File.ReadAllText(summary), Json)
                ?? throw new InvalidDataException("Missing MA-03 summary");
            var names = plan.Select(t => t.ToString()).Concat(["summary.json", "plan.json", "resources.json"]);
            if (saved.Format != Version || saved.Neural != neural || saved.Runs.Any(r => r == null) ||
                !saved.Runs.Select(r => r.Trial).SequenceEqual(plan) ||
                !Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(names))
                throw new InvalidDataException("MA-03 plan, files or source mismatch");
            if (Hash(measurements) != saved.ResourceHash) throw new InvalidDataException("Changed MA-03 resources");
            recorded = JsonSerializer.Deserialize<Resources>(File.ReadAllText(measurements), Json)!;
            if (recorded.Alive != 0 || recorded.Started != (neural ? 8 : 0) ||
                recorded.Launchers < 0 || recorded.Launchers > recorded.Started ||
                recorded.CleanCloses != (neural ? 4 : 0) || recorded.ForcedStops != (neural ? 4 : 0) ||
                recorded.PauseTakeover != neural || recorded.StallTimeout != neural ||
                !recorded.Trials.Keys.SequenceEqual(plan) || recorded.Trials.Values.Any(v => v == null))
                throw new InvalidDataException("Invalid MA-03 worker evidence");
        }
        else
        {
            if (Directory.Exists(dir)) throw new IOException("Choose a new MA-03 directory");
            var relative = Path.GetRelativePath(root, dir);
            if (neural && !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Keep MA-03 neural evidence outside the checkout");
        }

        var model = source == null ? null : BaselineForPair(root, source, null);
        var contract = Encode(new
        {
            Format = Version, Engine = Solver.Native, Hz = 120, WindowSteps, SoloSteps, PairSteps,
            TwinScene.Offset, TwinScene.Stagger, TwinScene.Heading, PairClock.Radius,
            Marker = "AF-02 spire", PitchThrust = "height-speed-v1", Communications = false,
            RandomStream = (int?)null, InitialPhase = "reset", Candidate = neural ? FrozenCandidate : null,
            SourcePlan = neural ? FrozenPlan : null, model?.Sources,
            Trials = plan.Select(t => new { Trial = t, Independent = Individual(t),
                RollYaw = !neural ? "Teacher" : t == Trial.Direct ? "Direct" : "Neural",
                Layout = Individual(t) ? null : Scene(t), Reverse = t == Trial.Order, SwapWorkers = t == Trial.Binding })
        });
        if (verify)
        {
            if (File.ReadAllText(planFile) != contract || Hash(planFile) != saved!.PlanHash)
                throw new InvalidDataException("Changed MA-03 contract");
        }
        else
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(planFile, contract);
            Console.WriteLine($"MA-03 records: {dir}");
        }
        var ids = model?.Sources.Select(s => s.Session).ToHashSet() ?? new HashSet<Guid>();
        void Validate(Receipt r)
        {
            if (r.Id.Run == Guid.Empty || r.Id.A == Guid.Empty || r.Id.B == Guid.Empty ||
                (r.Id.B == null) != (r.Trial == Trial.Solo) || !ids.Add(r.Id.Run) || !ids.Add(r.Id.A) ||
                r.Id.B is Guid b && !ids.Add(b))
                throw new InvalidDataException("MA-03 missing or duplicate identity");
        }
        if (saved != null) foreach (var r in saved.Runs) Validate(r);
        using var pool = model != null && (!verify || recompute) ? new Workers(root, model) : null;
        LandmarkBrain? a = null, b = null;
        var times = new Dictionary<Trial, Timing>();
        var runs = new Dictionary<Trial, Trace>();
        var receipts = new List<Receipt>();
        foreach (var t in plan)
        {
            if (pool != null && t != Trial.Direct)
            {
                a ??= pool.Start();
                if (t != Trial.Solo) b ??= pool.Start();
            }
            var result = FlightRun(root, dir, t, model, a, b, saved?.Runs[receipts.Count], recorded?.Trials[t]);
            if (saved == null) Validate(result.Receipt);
            times.Add(t, result.Timing);
            runs.Add(t, result.Trace);
            receipts.Add(result.Receipt);
            if (!verify)
                Console.WriteLine($"MA-03 {t}: {result.Timing.Speed:F2}x, P95 {result.Timing.World.Latency.P95:F3} ms");
            if (t == Trial.Reset && pool != null)
            {
                // Gate mutual visibility on both successful replays and worker cleanup.
                pool.Finish(force: false);
                if (!verify) { pool.Fault(takeover: true); pool.Fault(takeover: false); }
                a = b = null;
            }
            if (t == Trial.Binding && pool != null)
            {
                pool.Finish(force: false);
                a = b = null;
            }
        }

        var effects = Analyze(runs);
        if (!verify) File.WriteAllText(measurements, Encode(new Resources(pool?.Started ?? 0, pool?.Launchers ?? 0, pool?.Alive ?? 0,
            pool?.Closed ?? 0, pool?.Stopped ?? 0, neural, neural, times)));
        var report = new Results(Version, neural, Hash(planFile), Hash(measurements), receipts.ToArray(), effects);
        if (!verify) File.WriteAllText(summary, Encode(report));
        else if (Encode(report) != Encode(saved)) throw new InvalidDataException("MA-03 summary mismatch");
        else if (render) Report(root, runs, report, recorded!, Hash(summary));
        return report;
    }

    public static void Run(string root, string mode, string? target = null, string? source = null)
    {
        var dir = Path.GetFullPath(target ?? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma03-{Guid.NewGuid():N}"));
        if (mode is "check" or "neural") Execute(root, dir, source, false);
        var report = Execute(root, dir, source, true, mode == "recompute", mode == "report");
        var effects = report.Effects;
        Console.WriteLine($"PASS MA-03 {mode}: {report.Runs.Count(r => !Individual(r.Trial))} paired runs, " +
            $"{effects.NeuralWindows} paired neural windows, {effects.UnequalCounts} unequal pulse/count vectors");
        Console.WriteLine($"MA-03 feedback A {Encode(effects.FeedbackA)}");
        Console.WriteLine($"MA-03 feedback B {Encode(effects.FeedbackB)}");
    }
}
