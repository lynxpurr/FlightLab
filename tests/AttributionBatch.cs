using FlightLab;
using System.Diagnostics;
using System.Text.Json;

static partial class FlightStudy
{
    const string TrialVersion = "FLY-001/attribution-1";
    static readonly string[] Readouts = ["frozen-B1", "refit"];
    static readonly Solver[] Engines = [Solver.Native, Solver.Chrono];
    sealed record BatchInfo(string Version, string Plan, string Source, string Proof,
        Dictionary<string,string> Models, Dictionary<string,string?> Targets, int[][] DirectedPairs,
        Dictionary<string,string> Archives, Dictionary<string,string> Sources);
    sealed record Schedule(BatchInfo Identity, Arm[] Arms);
    sealed record Setup(string Root, string Fit, LevelSuite Suite, B1Profile Parent, JsonElement Mapping,
        Dictionary<int,double[]> Phases, Dictionary<string,Candidate> Models, Schedule Schedule,
        Dictionary<(Solver, string),LevelResult> Baseline)
    {
        public PulseEncoder Encoder(int seed) => PulseEncoder.From(Mapping, Phases[seed]);
    }

    static void Offline(string root, string script, params string[] args)
    {
        using var p = Python(root, script, false, args);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidDataException(script + " failed");
    }

    static Setup LoadSetup(string root, string inputsFile, string proof, string fit, bool preparing = false, int jobs = 1)
    {
        var plan = ReadAttributionPlan(root);
        var suite = LevelSuite.Load(root);
        var phases = plan.GetProperty("Encoder").GetProperty("InitialPhase").Deserialize<Dictionary<int,double[]>>()!;
        var inputs = JsonSerializer.Deserialize<Inputs>(File.ReadAllText(inputsFile), LevelLog.Json)!;
        var baseline = new Dictionary<(Solver, string),LevelResult>();
        var archives = new Dictionary<string,string>();
        string Resolve(string path) => Path.GetFullPath(path, Path.GetDirectoryName(Path.GetFullPath(inputsFile))!);
        var parent = new B1Profile(Resolve(inputs.Native));
        foreach (var engine in Engines)
        {
            string path = Resolve(engine == Solver.Native ? inputs.Native : inputs.Chrono);
            var check = CheckEncoding(engine.ToString(), path, plan, suite, out _);
            Console.WriteLine(Json(check));
            archives.Add(engine.ToString(), Hash(Path.Combine(path, "manifest.json")));
            foreach (var row in Read(path, "summary.json").GetProperty("Rows").EnumerateArray())
            {
                string key = row.GetProperty("Key").GetString()!;
                if (key.StartsWith("public-", StringComparison.Ordinal))
                    baseline.Add((engine, key[7..]), row.GetProperty("Result").Deserialize<LevelResult>(LevelLog.Json)!);
            }
        }
        if (preparing) Offline(root, "attribution.py", inputsFile, proof, fit, "--jobs", jobs.ToString());
        Offline(root, "attribution_worker.py", "verify", fit, inputsFile, proof);
        var source = Read(fit, "source.json");
        var ids = Read(fit, "frozen.json").Deserialize<Dictionary<string,string>>()!;
        var tags = new[] { "direct" }.Concat(plan.GetProperty("Rewire").GetProperty("Seeds")
            .EnumerateArray().Select(x => x.GetInt32().ToString())).ToArray();
        if (!ids.Keys.SequenceEqual(tags) || Json(source.GetProperty("Archives")) != Json(archives))
            throw new InvalidDataException("Mismatched attribution archives or candidate set");
        var models = new Dictionary<string,Candidate>();
        foreach (var tag in tags)
        {
            var dir = Path.Combine(fit, tag);
            var m = Read(dir, "model.json");
            var graph = m.GetProperty("Graph");
            var weights = m.GetProperty("Weights").Deserialize<double[][]>()!;
            if (m.GetProperty("Tag").GetString() != tag || Hash(Path.Combine(dir, "model.json")) != ids[tag] ||
                m.GetProperty("Plan").GetString() != AttributionHash || m.GetProperty("Parent").GetString() != parent.Protocol.Model ||
                (tag == "direct" ? graph.ValueKind != JsonValueKind.Null :
                    Json(graph) != Json(source.GetProperty("Graphs").GetProperty(tag)) || graph.GetProperty("Preserved").GetInt32() != 18) ||
                weights.Length != 9 || weights.Any(row => row.Length != 4 || !row.All(double.IsFinite)))
                throw new InvalidDataException("Bad attribution model " + tag);
            models.Add(tag, new(tag, ids[tag], tag == "direct" ? null : graph.GetProperty("Targets").GetString(), weights));
        }
        string[] files = ["tests/AttributionController.cs", "tests/AttributionBatch.cs", "tests/AttributionReplay.cs",
            "tests/EncodedDirect.cs", "tests/AttributionChecks.cs", "tests/LevelLog.cs", "core/LevelBaseline.cs",
            "core/B1Profile.cs", "core/Dynamics.cs", "core/LevelEvaluation.cs", "core/Flight.cs", "core/LevelSuite.cs",
            "core/Feedback.cs", "chrono_scene/bridge.py", "flybrain/attribution.py", "flybrain/attribution_worker.py",
            "flybrain/locked_rewire.py", "flybrain/b1.py", "flybrain/sparse.py", "flybrain/train_b1.py"];
        var info = new BatchInfo(TrialVersion, AttributionHash, Hash(Path.Combine(fit, "source.json")), Hash(proof), ids,
            models.ToDictionary(k => k.Key, k => k.Value.Targets), CheckParent(parent.Folder, plan, parent),
            archives, files.ToDictionary(k => k, k => Hash(Path.Combine(root, k))));
        var arms = (from tag in tags from readout in Readouts from engine in Engines
                    select new Arm(tag, readout, engine)).ToArray();
        return new(root, fit, suite, parent, Read(parent.Folder, "mapping.json"), phases, models, new(info, arms), baseline);
    }

    static IEnumerable<(LevelCase Case, int Seed, string Key)> Trials(LevelSuite suite)
    {
        foreach (var c in suite.Cases)
            foreach (int seed in suite.Seeds) yield return (c, seed, $"{c.Id}-{seed}");
    }

    static void RunFlights(Setup setup, int jobs)
    {
        string dir = Path.Combine(setup.Root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-attribution-level-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        File.WriteAllText(Path.Combine(dir, "schedule.json"), Json(setup.Schedule));
        void Status(string status) => File.WriteAllText(Path.Combine(dir, "status.txt"), status);
        Status("running");
        try
        {
            // Each job owns a solver and a network. Never reuse a state between episodes.
            var groups = setup.Schedule.Arms.GroupBy(a => (a.Tag, a.Readout)).ToArray();
            // Loading and validating the full graph has a higher memory peak than steady flight.
            using var loaders = new SemaphoreSlim(2);
            LockedCounts? Load(Candidate model)
            {
                if (model.Targets == null) return null;
                loaders.Wait();
                try { return new LockedCounts(setup.Root, setup.Fit, model); }
                finally { loaders.Release(); }
            }
            Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = jobs }, group =>
            {
                var model = setup.Models[group.Key.Tag];
                using var worker = Load(model);
                using var physics = new Dynamics(setup.Root);
                foreach (var arm in group)
                {
                    physics.Select(arm.Engine);
                    int completed = 0;
                    foreach (var (c, seed, key) in Trials(setup.Suite))
                    {
                        FlyArm(Path.Combine(dir, arm.Key, key), arm, c, physics, setup.Suite, setup.Parent,
                            model, setup.Encoder(seed), worker);
                        if (completed == 0 || completed == 4)
                            ScoreTrial(Path.Combine(dir, arm.Key, key), setup, arm, c, seed, key);
                        if (++completed % 6 == 0) Console.WriteLine($"{arm.Key} {completed}/36");
                    }
                }
                worker?.Close();
            });
            ReplayAttribution(setup, dir, true);
            Status("complete");
        }
        catch { Status("incomplete"); throw; }
    }

    public static void AttributionCommand(string root, string[] args)
    {
        if (args.Length < 4) throw new ArgumentException("Expected prepare|fly|verify <inputs.json> <proof.json> <fit> [options]");
        var op = args[0];
        string file = Path.GetFullPath(args[1]), proof = Path.GetFullPath(args[2]), fit = Path.GetFullPath(args[3]);
        if (op == "verify" && args.Length == 5)
        {
            var setupForReplay = LoadSetup(root, file, proof, fit);
            var dir = Path.GetFullPath(args[4]);
            ReplayAttribution(setupForReplay, dir, false);
            CheckAttributionRejections(setupForReplay, dir);
            return;
        }
        int jobs = args[4..] switch
        {
            [] => 1,
            ["--jobs", var n] => int.Parse(n),
            _ => throw new ArgumentException("Expected --jobs <n>")
        };
        if (op is not ("prepare" or "fly") || jobs < 1 || jobs > (op == "prepare" ? 3 : 6))
            throw new ArgumentException("Invalid command or job count");
        var setup = LoadSetup(root, file, proof, fit, op == "prepare", jobs);
        if (op == "fly") RunFlights(setup, jobs);
    }
}
