using FlightLab;
using System.Text.Json;
using static ExplorationBatch;

static partial class EncounterBatch
{
    const string Version = "FLY-004/ma-02-dev-v1";
    sealed record Results(string Format, bool Neural, string PlanHash, Receipt[] Runs, Comparison[] Comparisons);

    static Results Execute(string root, string dir, string? source, bool verify, bool recompute = false, bool report = false)
    {
        bool neural = source != null;
        if (recompute && !neural) throw new InvalidDataException("MA-02 recompute needs AF-02 evidence");
        var plan = Plan(neural);
        string summary = Path.Combine(dir, "summary.json");
        string planFile = Path.Combine(dir, "plan.json");
        Results? saved = null;
        if (verify)
        {
            saved = JsonSerializer.Deserialize<Results>(File.ReadAllText(summary), Json)
                ?? throw new InvalidDataException("Missing MA-02 summary");
            var names = plan.Select(t => t.Name() + ".jsonl").Append("summary.json").Append("plan.json");
            if (saved.Format != Version || saved.Neural != neural || saved.Runs.Any(r => r == null) ||
                !saved.Runs.Select(r => r.Case).SequenceEqual(plan) ||
                !Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(names))
                throw new InvalidDataException("Wrong MA-02 plan, files or AF-02 source");
        }
        else
        {
            if (Directory.Exists(dir)) throw new IOException("Choose a new MA-02 directory");
            string relative = Path.GetRelativePath(root, dir);
            if (neural && !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Keep neural MA-02 logs outside the checkout");
        }

        using var worker = neural && (!verify || recompute) ? new LandmarkBrain(root) : null;
        var baseline = source == null ? null : BaselineForPair(root, source, worker);
        var contract = Encode(new
        {
            Format = Version, Solver = Solver.Native, Hz = 120, Exploration.WindowSteps, Steps, PulseWindow, PulseYaw,
            EncounterScene.Side, EncounterScene.Forward, PairClock.Radius, Marker = "AF-02 spire", Communication = false,
            PitchThrust = "AF-02 height-speed-v1", Npc = "MA-01 parallel-v1", Seed = (int?)null,
            Candidate = neural ? FrozenCandidate : null, SourcePlan = neural ? FrozenPlan : null, baseline?.Sources,
            Trials = plan.Select(t => new { Case = t, t.Scene().Pilot, t.Scene().Npc, Script = t.Script(), Pulse = t.Pulse() })
        });
        if (verify)
        {
            if (File.ReadAllText(planFile) != contract || Hash(planFile) != saved!.PlanHash)
                throw new InvalidDataException("Changed MA-02 contract");
        }
        else
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(planFile, contract);
            Console.WriteLine($"MA-02 records: {dir}");
        }
        var ids = baseline?.Sources.Select(s => s.Session).ToHashSet() ?? new HashSet<Guid>();
        void Check(Id id)
        {
            foreach (var key in new[] { id.Run, id.A, id.B })
                if (key == Guid.Empty || !ids.Add(key)) throw new InvalidDataException("Invalid MA-02 identity");
        }
        if (saved != null) foreach (var r in saved.Runs) Check(r.Id);
        var runs = new Dictionary<Trial, History>();
        var receipts = new List<Receipt>();
        foreach (var trial in plan)
        {
            var live = runs.GetValueOrDefault(trial with { Mode = Mode.Live });
            var (history, receipt) = FlightLog(root, dir, trial, live, baseline, worker, saved?.Runs[receipts.Count]);
            if (!verify) Check(receipt.Id);
            receipts.Add(receipt);
            runs.Add(trial, history);
        }
        worker?.Close();
        var result = new Results(Version, neural, Hash(planFile), receipts.ToArray(), Compare(runs, baseline));
        if (!verify) File.WriteAllText(summary, Encode(result));
        else if (Encode(result) != Encode(saved)) throw new InvalidDataException("MA-02 comparison mismatch");
        else
        {
            var direct = DirectComparison(runs);
            if (neural) Console.WriteLine($"MA-02 direct comparison: {direct.Equal}/{direct.Total} identical worlds, " +
                $"{direct.DifferentCounts}/{direct.Windows} count vectors differ from input pulses");
            if (report) Report(root, result, runs, direct, Hash(summary));
        }
        return result;
    }

    public static void Run(string root, string mode, string? target = null, string? source = null)
    {
        string dir = Path.GetFullPath(target ?? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma02-{Guid.NewGuid():N}"));
        if (mode is "check" or "neural") Execute(root, dir, source, false);
        var result = Execute(root, dir, source, true, mode == "recompute", mode == "report");
        int windows = result.Runs.Where(r => r.Case.Driver == Driver.Neural).Sum(r => r.PilotWindows);
        Console.WriteLine($"PASS MA-02 {mode}: {result.Runs.Length} runs, {result.Runs.Length * Steps} joint steps, " +
            $"{windows} neural windows, minimum gap {result.Runs.Min(r => r.Stats.MinGapM):F2} m");
        static string Actions(Feedback f) => $"{f.Peer.Action?.ToString() ?? "none"}/{f.Return.Action?.ToString() ?? "none"}";
        foreach (var row in result.Comparisons)
            Console.WriteLine($"{row.Heading} {row.Driver}: presence {row.Presence.Action}, " +
                $"pilot pulse response/return {Actions(row.FromPilot)}, NPC pulse response/return {Actions(row.FromNpc)}");
    }
}
