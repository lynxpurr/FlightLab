using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

static partial class FlightStudy
{
    const string AttributionPlan = "flybrain-attribution-v1.json";
    const string AttributionHash = "c888465e5d4b08a52f8af9b80b911f91fe926efa09c1c595fbe2f225ad7a5712";

    static JsonElement ReadAttributionPlan(string root)
    {
        var docs = Path.Combine(root, "docs");
        if (Hash(Path.Combine(docs, AttributionPlan)) != AttributionHash)
            throw new InvalidDataException("Changed attribution-v1");
        var plan = Read(docs, AttributionPlan);
        foreach (var item in plan.GetProperty("Baselines").EnumerateObject())
            if (Hash(Path.Combine(docs, $"flybrain-{item.Name}-v1.json")) != item.Value.GetString())
                throw new InvalidDataException("Changed baseline " + item.Name);
        return plan;
    }

    static int[][] CheckParent(string dir, JsonElement plan, B1Profile profile)
    {
        var parent = plan.GetProperty("Parent");
        var mapping = Read(dir, "mapping.json");
        int[][] pairs = mapping.GetProperty("pairs").Deserialize<int[][]>()!;
        int n = plan.GetProperty("Graph").GetProperty("Nodes").GetInt32();
        if (profile.Protocol.Model != parent.GetProperty("Model").GetString() ||
            profile.Protocol.Mapping != parent.GetProperty("Mapping").GetString() ||
            Hash(Path.Combine(dir, "weights.json")) != parent.GetProperty("Weights").GetString() ||
            pairs.Length != parent.GetProperty("PairCount").GetInt32() ||
            pairs.Any(p => p.Length != 2 || p.Any(i => i < 0 || i >= n)) ||
            pairs.SelectMany(p => p).Distinct().Count() != 36 ||
            Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(pairs))) !=
                parent.GetProperty("PairsSha256").GetString())
            throw new InvalidDataException("Wrong attribution parent, weights or directed pairs");
        return pairs;
    }

    static void CheckIsolation(B1Profile profile, JsonElement mapping, Dictionary<int,double[]> phases)
    {
        // Labels never enter the controller. Vary the phase and observation, fixing all 18 counts.
        LevelWindow? reference = null;
        foreach (var (label, seed, height) in new[] { ("first", 41001, 24), ("second", 41002, 25) })
        {
            var direct = new EncodedDirect(PulseEncoder.From(mapping, phases[seed]), profile);
            var obs = new double[12];
            obs[0] = height;
            obs[4] = obs[9] = obs[11] = height - 24;
            obs[10] = mapping.GetProperty("center")[8].GetDouble();
            var (w, counts) = direct.Decide(obs, 0, 0);
            reference ??= w;
            if (counts[0] != 8 || counts.Skip(1).Any(n => n != 0) || w.Raw.All(v => v == 0) ||
                !reference.Raw.SequenceEqual(w.Raw) || reference.Applied != w.Applied)
                throw new InvalidDataException("Readout isolation failed at " + label);
            foreach (var (seq, tick) in new[] { (0, 0), (2, 12), (1, 7) })
            {
                try { direct.Decide(obs, seq, tick); }
                catch (InvalidDataException) { continue; }
                throw new InvalidDataException($"Accepted invalid direct window {seq}/{tick}");
            }
        }
    }

    static object CheckEncoding(string engine, string dir, JsonElement plan, LevelSuite suite, out int[][] pairs)
    {
        var profile = new B1Profile(dir);
        pairs = CheckParent(dir, plan, profile);
        var summary = Read(dir, "summary.json");
        if (summary.GetProperty("phase").GetString() != engine.ToLowerInvariant())
            throw new InvalidDataException("Wrong engine for " + engine);
        // Validates every manifest file, episode ID, reset seed, observation, tick and action.
        // No worker is passed. Controller performance does not decide archive integrity.
        TrainedBatch.Verify(dir);
        var mapping = Read(dir, "mapping.json");
        var phases = plan.GetProperty("Encoder").GetProperty("InitialPhase").Deserialize<Dictionary<int,double[]>>()!;
        CheckIsolation(profile, mapping, phases);
        var keys = (from c in suite.Cases where !suite.Diagnostic(c.Id) from seed in suite.Seeds
                    select (Key: $"public-{c.Id}-{seed}", Seed: seed)).ToDictionary(x => x.Key, x => x.Seed);
        var episodes = summary.GetProperty("Rows").EnumerateArray()
            .Where(r => keys.ContainsKey(r.GetProperty("Key").GetString()!))
            .ToDictionary(r => r.GetProperty("Episode").GetString()!, r => r.GetProperty("Key").GetString()!);
        int windows = 0, nonzero = 0, same = 0, nonzeroSame = 0, appliedChanged = 0, rawChanged = 0;
        double[] maxRaw = new double[4], maxApplied = new double[4];
        string? firstDifference = null;
        var completed = new HashSet<string>();
        var evaluation = plan.GetProperty("Evaluation");
        int length = evaluation.GetProperty("WindowsPerEpisode").GetInt32();
        EncodedDirect? controller = null;
        string? active = null;
        foreach (string line in File.ReadLines(Path.Combine(dir, "wire.jsonl")))
        {
            var exchange = JsonSerializer.Deserialize<BrainExchange>(line, LevelLog.Json)!;
            var req = JsonElement.Parse(exchange.Request);
            if (!req.TryGetProperty("episode", out var id) || !episodes.TryGetValue(id.GetString()!, out var key))
                continue;
            if (req.GetProperty("type").GetString() == "reset")
            {
                if (active != null || completed.Contains(key) || keys[key] != req.GetProperty("seed").GetInt32())
                    throw new InvalidDataException("Unexpected reset " + key);
                active = key;
                controller = new(PulseEncoder.From(mapping, phases[keys[key]]), profile);
                continue;
            }
            if (active != key || controller == null) throw new InvalidDataException("Missing reset " + key);
            int seq = req.GetProperty("seq").GetInt32();
            var (w, counts) = controller.Decide(req.GetProperty("obs").Deserialize<double[]>()!,
                seq, req.GetProperty("tick").GetInt32());
            // The archived response becomes visible only after the direct decision.
            var reply = JsonElement.Parse(exchange.Reply);
            var rates = reply.GetProperty("rates").Deserialize<int[]>()!;
            for (int i = 0; i < counts.Length; i++)
                if (counts[i] * 20 != rates[i])
                    throw new InvalidDataException($"{engine} {key} seq={seq} channel={i}: encoded {counts[i]*20} Hz, recorded {rates[i]} Hz");
            if (w.BrainSteps != 0) throw new InvalidDataException("Unexpected neural steps");
            bool input = counts.Any(x => x != 0);
            bool equal = counts.SequenceEqual(reply.GetProperty("counts").Deserialize<int[]>()!);
            windows++;
            if (input) nonzero++;
            if (equal) same++;
            else firstDifference ??= $"{key} seq={seq}";
            if (input && equal) nonzeroSame++;
            var raw = reply.GetProperty("raw").Deserialize<double[]>()!;
            var applied = CountFilter.Clip(raw);
            if (w.Applied != applied) appliedChanged++;
            // As in B1Profile.Verify, tolerate rounding differences between NumPy and .NET.
            bool changed = false;
            for (int axis = 0; axis < 4; axis++)
            {
                double delta = Math.Abs(w.Raw[axis] - raw[axis]);
                if (delta > 1e-10) changed = true;
                maxRaw[axis] = Math.Max(maxRaw[axis], delta);
                var diff = (double)(float)Math.Clamp(w.Raw[axis], -1, 1) - (float)Math.Clamp(raw[axis], -1, 1);
                maxApplied[axis] = Math.Max(maxApplied[axis], Math.Abs(diff));
            }
            if (changed) rawChanged++;
            if (seq == length - 1)
            {
                completed.Add(key);
                active = null;
                controller = null;
            }
        }
        if (!completed.SetEquals(keys.Keys) || completed.Count != evaluation.GetProperty("FormalPerEngine").GetInt32() ||
            windows != length * completed.Count || active != null)
            throw new InvalidDataException("Incomplete archived input for " + engine);
        return new { Engine = engine, Manifest = Hash(Path.Combine(dir, "manifest.json")),
            Episodes = completed.Count, InputsVerified = windows, EqualCounts = same,
            NonzeroInputs = nonzero, EqualNonzero = nonzeroSame, FirstCountDifference = firstDifference,
            RawChanged = rawChanged, AppliedChanged = appliedChanged, MaxRawDelta = maxRaw, MaxAppliedDelta = maxApplied };
    }

    static JsonElement[] CheckGraphs(string root, string dir, JsonElement plan)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Missing research Python"))
        {
            UseShellExecute = false, WorkingDirectory = root, RedirectStandardOutput = true,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain", "locked_rewire.py"), dir }
        };
        using var process = Process.Start(info) ?? throw new IOException("Failed to check locked graphs");
        var reports = new List<JsonElement>();
        while (process.StandardOutput.ReadLine() is string line)
        {
            var result = JsonElement.Parse(line);
            reports.Add(result);
            Console.WriteLine($"Verified locked graph {result.GetProperty("Seed")} targets {result.GetProperty("Targets")}");
        }
        process.WaitForExit();
        var seeds = plan.GetProperty("Rewire").GetProperty("Seeds").Deserialize<int[]>()!;
        if (process.ExitCode != 0 || !reports.Select(x => x.GetProperty("Seed").GetInt32()).SequenceEqual(seeds))
            throw new InvalidDataException("Incomplete graph checks");
        return reports.ToArray();
    }

    public static void Attribution(string root, string file, bool graphs)
    {
        var plan = ReadAttributionPlan(root);
        var suite = LevelSuite.Load(root);
        var inputs = JsonSerializer.Deserialize<Inputs>(File.ReadAllText(file), LevelLog.Json)!;
        string PathOf(string name) => Path.GetFullPath(name, Path.GetDirectoryName(Path.GetFullPath(file))!);
        var native = PathOf(inputs.Native);
        var archive = new[] { CheckEncoding("Native", native, plan, suite, out var pairs),
            CheckEncoding("Chrono", PathOf(inputs.Chrono), plan, suite, out _) };
        Console.WriteLine(Json(archive));
        var audits = graphs ? CheckGraphs(root, native, plan) : null;
        var sources = new[] { "tests/AttributionChecks.cs", "tests/EncodedDirect.cs", "tests/TrainedBatch.cs",
            "core/B1Profile.cs", "core/Feedback.cs", "core/LevelSuite.cs",
            "flybrain/locked_rewire.py", "flybrain/rewire.py", "flybrain/b1.py" };
        var summary = new { Version = "attribution-check-1", Plan = AttributionHash,
            Sources = sources.ToDictionary(s => s, s => Hash(Path.Combine(root, s))),
            DirectedPairs = pairs, Archive = archive, Graphs = audits };
        string dir = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-attribution-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "summary.json"), Json(summary));
        Console.WriteLine(dir);
    }
}
