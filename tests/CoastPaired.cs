using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static partial class CoastProtocolBatch
{
    const string FrozenHash = "DF67BE080E86FEE8E5C45A054E0AF9B94A0001E7D85FF6DED94EAE12EE3D03BE";
    const string PairedFormat = "FLY-002/coast-paired-v1";
    sealed record SignalPin(string Plan, string Commitment, string Index, string Fit, string Windows, string Report);
    sealed record PairedBatch(string Format, string Plan, string Freeze, string Worker, string Commitment,
        Guid Build, Episode[] Episodes, double[] Seconds);

    sealed record PairedModels(string Candidate, string Graphs, string File, CoastReadout Parent, SignalPin Pin,
        double[] Phase, double[] Scales, Dictionary<string, double[]> Weights, string[] Locked)
    {
        public (CoastReadout? Readout, CoastCounterfactual? Local, CoastLocked? Assets) For(string arm)
        {
            if (arm is "R" or "Z") return (null, null, null);
            if (arm == "Coast-B0") return (Parent, null, null);
            if (arm is "P" or "D")
                return (null, new(arm, Weights[arm == "P" ? "B0" : "D"], Scales, Phase, 1), null);
            if (!Locked.Contains(arm)) throw new InvalidDataException("Unregistered CT-10 arm");
            var weights = Weights[arm.EndsWith('R') ? arm : "B0"];
            var sha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(Pin.Fit + "/" + arm)));
            return (new(sha, weights, rewired: true), null, new(Graphs, File, arm));
        }
    }

    static SignalPin ReadSignalPin(string root)
    {
        string file = Path.Combine(root, "docs", "flybrain-coast-frozen-v1.json");
        if (Hash(file) != FrozenHash) throw new InvalidDataException("Changed CT-09 freeze");
        var pin = JsonSerializer.Deserialize<SignalPin>(File.ReadAllText(file), Json)!;
        if (pin.Plan != SignalHash) throw new InvalidDataException("Wrong CT-09 plan");
        return pin;
    }

    static PairedModels LoadPaired(string root, SignalPlan spec, string candidate, string graphs, string work)
    {
        var pin = ReadSignalPin(root);
        var (parent, registered) = CoastModel.Load(root, candidate);
        string fitFile = Path.Combine(work, "fit", "fit.json");
        if (!registered || parent.Fingerprint != spec.Parent || Hash(fitFile) != pin.Fit ||
            Commitment(Path.Combine(work, "fit", "frozen.sha256")) != pin.Fit ||
            Hash(Path.Combine(work, "collection", "index.json")) != pin.Index ||
            Hash(Path.Combine(work, "report", "windows.jsonl")) != pin.Windows ||
            Hash(Path.Combine(work, "report", "summary.json")) != pin.Report ||
            Hash(Path.Combine(graphs, "summary.json")) != spec.Graphs ||
            Commitment(Path.Combine(work, "reserve", "commitment.txt")) != pin.Commitment)
            throw new InvalidDataException("Changed CT-09 input or readout");
        var sources = JsonElement.Parse(File.ReadAllBytes(Path.Combine(root, "docs", "flybrain-coast-graphs-v1.json")));
        foreach (int seed in spec.LockedSeeds.Values)
            if (Hash(Path.Combine(graphs, $"CT08-{seed}.i32")) !=
                sources.GetProperty("KnownTargets").GetProperty(seed.ToString()).GetString()!.ToUpperInvariant())
                throw new InvalidDataException("CT-08 cache mismatch");
        var metadata = JsonElement.Parse(File.ReadAllBytes(fitFile));
        var model = JsonElement.Parse(File.ReadAllBytes(Path.Combine(candidate, "model.json")));
        if (metadata.GetProperty("Commitment").GetString() != pin.Commitment ||
            metadata.GetProperty("Plan").GetString() != SignalHash || metadata.GetProperty("Graphs").GetString() != spec.Graphs ||
            metadata.GetProperty("Parent").GetString() != parent.Fingerprint ||
            !JsonElement.DeepEquals(metadata.GetProperty("Scales"), model.GetProperty("mapping").GetProperty("scales")))
            throw new InvalidDataException("CT-10 fit mismatch");
        var weights = metadata.GetProperty("Fits").EnumerateObject()
            .ToDictionary(x => x.Name, x => x.Value.GetProperty("weights").Deserialize<double[]>(Json)!);
        if (!weights["B0"].SequenceEqual(model.GetProperty("weights").Deserialize<double[]>(Json)!))
            throw new InvalidDataException("Different CT-10 original readout");
        var result = new PairedModels(candidate, graphs, fitFile, parent, pin,
            metadata.GetProperty("Phase").Deserialize<double[]>(Json)!,
            metadata.GetProperty("Scales").Deserialize<double[]>(Json)!, weights,
            spec.Primary.Concat(spec.Primary.Select(arm => arm + "R")).ToArray());
        foreach (var arm in spec.Policies) result.For(arm);
        return result;
    }

    public static void CheckPaired(string root, Action<string, bool> check)
    {
        var spec = ReadSignalPlan(root);
        var pin = ReadSignalPin(root);
        check("CT-10 registered freeze and disjoint arm IDs",
            pin.Plan == SignalHash && pin.Commitment != FirstCommitment && pin.Fit != FirstFit &&
            spec.Policies.SequenceEqual(new[] { "R", "Z", "Coast-B0", "P", "D" }.Concat(spec.Primary)
                .Concat(spec.Primary.Select(arm => arm + "R"))));
        check("CT-10 cannot pass with missing episodes", !Meets(spec, []));
    }

    static bool Meets(SignalPlan plan, IEnumerable<Episode> group)
    {
        var rows = group.ToArray();
        return rows.Length == plan.Cases.Length * plan.Variants && rows.Count(e => e.Score.Passed) >= plan.MinPass &&
            rows.Count(e => e.Score.ContactTick != null) <= plan.MaxContact &&
            plan.Cases.All(c => rows.Count(e => e.Id.Case == c && e.Score.Passed) >= plan.MinPerCase);
    }

    static void PairedFlights(string root, SignalPlan spec, PairedModels models, Course[] cases, string dir,
        string worker, int jobs)
    {
        var level = LevelSuite.Load(root);
        var results = new Episode[cases.Length];
        var seconds = new double[cases.Length];
        Directory.CreateDirectory(dir);
        using (File.Open(Path.Combine(dir, "started"), FileMode.CreateNew)) { }
        // Stop before any candidate if the rule teacher fails its registered checks.
        foreach (bool teacher in new[] { true, false })
        {
            var groups = Enumerable.Range(0, cases.Length).Where(i => (cases[i].Id.Policy == "R") == teacher)
                .GroupBy(i => (cases[i].Id.Policy, cases[i].Id.Solver));
            Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = jobs }, group =>
            {
                using var physics = new Dynamics(root);
                physics.Select(group.Key.Solver);
                foreach (int i in group)
                {
                    var c = cases[i];
                    var (readout, local, assets) = models.For(c.Id.Policy);
                    var start = Stopwatch.GetTimestamp();
                    results[i] = Capture(root, Path.Combine(dir, c.Id.Folder), c.Id, level, c.Config, physics,
                        readout, readout == null ? null : models.Candidate, local, locked: assets);
                    seconds[i] = Stopwatch.GetElapsedTime(start).TotalSeconds;
                }
                var rows = group.Select(i => results[i]).ToArray();
                Console.WriteLine($"CT-10 {group.Key} {rows.Count(e => e.Score.Passed)}/20, contacts " +
                    $"{rows.Count(e => e.Score.ContactTick != null)}, meets={Meets(spec, rows)}");
            });
            if (teacher && groups.Any(g => !Meets(spec, g.Select(i => results[i]))))
                throw new InvalidDataException("Teacher below acceptance threshold, retain batch and check geometry");
        }
        if (worker != Hash(Path.Combine(root, "flybrain", "coast_locked.py")))
            throw new InvalidDataException("CT-10 worker changed during capture");
        var batch = new PairedBatch(PairedFormat, SignalHash, FrozenHash, worker, models.Pin.Commitment,
            typeof(CoastProtocolBatch).Module.ModuleVersionId, results, seconds);
        using var file = File.Open(Path.Combine(dir, "summary.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(file, batch, Json);
    }

    public static void PairedReport(string root, string action, string candidate, string graphs, string work,
        string dir, string output)
    {
        string manifest = Hash(Path.Combine(dir, "summary.json"));
        Paired(root, "verify", candidate, graphs, work, dir, 1);
        SignalWorker(root, "coast_pair_report.py", action, dir, output, manifest);
    }

    public static void Paired(string root, string action, string candidate, string graphs, string work, string dir, int jobs)
    {
        if (jobs < 1 || jobs > (action == "recompute" ? 8 : 4)) throw new ArgumentOutOfRangeException(nameof(jobs));
        bool run = action == "run";
        if (run && (Directory.Exists(dir) || new[] { root, candidate, graphs, work }.Any(basePath =>
            !Path.IsPathRooted(Path.GetRelativePath(basePath, dir)) &&
            !Path.GetRelativePath(basePath, dir).StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))))
            throw new IOException("Use a new external CT-10 directory separate from all inputs");
        var spec = ReadSignalPlan(root);
        var models = LoadPaired(root, spec, candidate, graphs, work);
        if (action == "check")
        {
            Console.WriteLine("PASS CT-10 frozen inputs and all policy identities, no layouts opened");
            return;
        }
        string worker = Hash(Path.Combine(root, "flybrain", "coast_locked.py"));
        string file = Path.Combine(work, "reserve", "private.json");
        if (Hash(file) != models.Pin.Commitment) throw new InvalidDataException("CT-10 commitment mismatch");
        var layouts = JsonSerializer.Deserialize<SealedLayouts>(File.ReadAllText(file), Json)!;
        CheckReserve(ReadPlan(root) with { Blind = spec.Fresh }, layouts);
        var cases = (from arm in spec.Policies
                     from solver in new[] { Solver.Native, Solver.Chrono }
                     from c in Courses(root, "fresh", layouts.Layouts, spec.Cases, solver, arm) select c).ToArray();
        if (cases.Length != spec.Episodes || Hash(file) != models.Pin.Commitment)
            throw new InvalidDataException("Invalid CT-10 layouts");
        if (run) PairedFlights(root, spec, models, cases, dir, worker, jobs);
        string manifest = Path.Combine(dir, "summary.json");
        var digest = Hash(manifest);
        var saved = JsonSerializer.Deserialize<PairedBatch>(File.ReadAllText(manifest), Json)!;
        if (saved.Format != PairedFormat || saved.Plan != SignalHash || saved.Freeze != FrozenHash ||
            saved.Worker != worker || saved.Commitment != models.Pin.Commitment || saved.Build == Guid.Empty ||
            saved.Seconds.Length != cases.Length || saved.Seconds.Any(t => t <= 0 || !double.IsFinite(t)) ||
            !saved.Episodes.Select(e => e.Id).SequenceEqual(cases.Select(c => c.Id)) ||
            saved.Episodes.Select(e => e.Session).Distinct().Count() != cases.Length ||
            !Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(cases.Select(c => c.Id.Folder)))
            throw new InvalidDataException("Incomplete or mismatched CT-10 batch");
        var level = LevelSuite.Load(root);
        foreach (var (row, c) in saved.Episodes.Zip(cases))
        {
            var (readout, local, _) = models.For(row.Id.Policy);
            Replay(Path.Combine(dir, row.Id.Folder), row, c.Config, level, readout, local);
        }
        foreach (var group in saved.Episodes.GroupBy(e => (e.Id.Policy, e.Id.Solver)))
        {
            if (group.Key.Policy == "R" && !Meets(spec, group))
                throw new InvalidDataException("CT-10 teacher failed");
            Console.WriteLine($"{group.Key} {group.Count(e => e.Score.Passed)}/20, meets={Meets(spec, group)}");
        }
        if (digest != Hash(manifest)) throw new InvalidDataException("Changed CT-10 summary during replay");
        Console.WriteLine($"Verified {cases.Length} CT-10 episodes. SHA-256 {digest}");
        if (action == "recompute")
            SignalWorker(root, "coast_pair_recompute.py", candidate, graphs, models.File, dir, digest, jobs.ToString());
    }
}
