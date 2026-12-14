using FlightLab;
using System.Text.Json;
using System.Text.Json.Nodes;

static partial class CoastProtocolBatch
{
    const string PlanHash = "9C227BC1432F23489BC7A9B7F04D669B0F9431E735EDE272E1CB88B24958301C";
    sealed record Layout(int A, int B, int C, int Offset, int Shift, int Seed);
    sealed record Reserve(int[] A, int[] B, int[] C, int[] Offset, int[][] Shift, int Seed);
    sealed record TrainingPlan(string Format, string SuiteSha256, string TeacherSha256, string MappingSourceSha256,
        Layout[] Train, Layout[] Validation, string[] FitCases, string[] BlindCases, Reserve Blind,
        string Candidate, int PhaseSeed, double[] Ridge, int NeuralSteps, int StimulusCapHz,
        string Selection, string Primary, string Regression, string[] Engines, int MinPass, int MinPerCase, int MaxContact);
    sealed record SealedLayouts(string Salt, Layout[] Layouts);
    sealed record Course(string Split, Id Id, CoastConfig Config);
    sealed record Teaching(string PlanHash, string Commitment, Episode[] Train, Episode[] Validation);

    static TrainingPlan ReadPlan(string root)
    {
        string file = Path.Combine(root, "docs", "flybrain-coast-train-v1.json");
        if (Hash(file) != PlanHash) throw new InvalidDataException("CT-04 plan changed");
        var plan = JsonSerializer.Deserialize<TrainingPlan>(File.ReadAllText(file), Json)!;
        if (Hash(Path.Combine(root, "flybrain", "coast.py")) != plan.TeacherSha256 ||
            Hash(Path.Combine(root, "docs", "flybrain-coast-v1.json")) != plan.SuiteSha256 || plan.SuiteSha256 != SuiteHash)
            throw new InvalidDataException("CT-04 teacher or coast suite drift");
        return plan;
    }

    static CoastConfig LayoutConfig(string root, Layout layout)
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "docs", "flybrain-coast-v1.json")))!;
        var gates = data["gates"]!;
        var objects = data["objects"]!;
        gates["A"]![2] = layout.A;
        gates["C"]![2] = layout.C;
        objects["beacon_A"]!["at"]![2] = layout.A;
        objects["beacon_C"]!["at"]![2] = layout.C;
        foreach (string gate in new[] { "B", "L", "R" }) gates[gate]![2] = layout.B;
        gates["L"]![0] = -layout.Offset;
        gates["R"]![0] = layout.Offset;
        objects["arch"]!["at"]![2] = layout.B;
        foreach (string name in new[] { "commuter", "balloon" })
        {
            var frames = objects[name]!["keyframes"]!.AsArray();
            double vx = (frames[1]![1]!.GetValue<double>() - frames[0]![1]!.GetValue<double>()) * 120 /
                frames[1]![0]!.GetValue<double>();
            foreach (var frame in frames)
            {
                frame![1] = frame[1]!.GetValue<double>() - vx * (layout.B - 1700) / 100;
                frame[3] = frame[3]!.GetValue<int>() + layout.B - 1700;
            }
        }
        data["variants"] = JsonSerializer.SerializeToNode(new[] {
            new { seed = layout.Seed, mirror = 1, motion_shift_ticks = layout.Shift },
            new { seed = layout.Seed + 1, mirror = -1, motion_shift_ticks = layout.Shift }
        });
        return CoastConfig.Parse(data.ToJsonString());
    }

    static IEnumerable<Course> Courses(string root, string split, Layout[] layouts, string[] cases, Solver solver, string policy)
    {
        var configs = layouts.Select(layout => LayoutConfig(root, layout)).ToArray();
        foreach (var name in cases)
        foreach (var config in configs)
        foreach (var variant in config.Variants)
        {
            config.Preflight(name, variant.Seed);
            yield return new(split, new(solver, policy, name, variant.Seed), config);
        }
    }

    static void CheckReserve(TrainingPlan plan, SealedLayouts reserve)
    {
        var b = plan.Blind;
        var seen = plan.Train.Concat(plan.Validation).Append(new(600, 1700, 2800, 100, 0, 52001))
            .Append(new(600, 1700, 2800, 100, 120, 52003)).ToList();
        if (reserve.Salt.Length != 64 || !reserve.Salt.All(char.IsAsciiHexDigit) || reserve.Layouts.Length != 2)
            throw new InvalidDataException("Invalid holdout reservation");
        for (int i = 0; i < 2; i++)
        {
            var r = reserve.Layouts[i];
            if (!b.A.Contains(r.A) || !b.B.Contains(r.B) || !b.C.Contains(r.C) || !b.Offset.Contains(r.Offset) ||
                r.Shift < b.Shift[i][0] || r.Shift > b.Shift[i][1] || r.Seed != b.Seed + 2 * i ||
                seen.Any(x => x.A == r.A || x.B == r.B || x.C == r.C || x.Offset == r.Offset ||
                    x.Shift == r.Shift || Math.Abs(x.Seed - r.Seed) < 2))
                throw new InvalidDataException("Overlapping or invalid held-out coast layout");
            seen.Add(r);
        }
    }

    public static void CheckPartitions(string root, Action<string, bool> check)
    {
        var plan = ReadPlan(root);
        var b = plan.Blind;
        Layout Example(int i) => new(b.A[i], b.B[i], b.C[i], b.Offset[i], b.Shift[i][0], b.Seed + 2*i);
        var synthetic = new SealedLayouts(new string('0', 64), [Example(0), Example(1)]);
        CheckReserve(plan, synthetic);
        bool Reject(Layout layout)
        {
            try { CheckReserve(plan, synthetic with { Layouts = [Example(0), layout] }); return false; }
            catch (InvalidDataException) { return true; }
        }
        check("coast partitions reject reuse across layouts and the public regression",
            Reject(Example(0)) && Reject(plan.Train[0]) && Reject(Example(1) with { Seed = 52002 }) &&
            Reject(Example(1) with { Shift = 120 }) && Reject(Example(1) with { B = Example(0).B }));
        var fit = Courses(root, "train", plan.Train, plan.FitCases, Solver.Native, "R")
            .Concat(Courses(root, "validation", plan.Validation, plan.FitCases, Solver.Native, "R")).ToArray();
        var evaluation = EvaluationPlan(root, plan, synthetic).ToArray();
        check("coast held-out dual traffic and 120 complete evaluation episodes",
            fit.Count(c => c.Split == "train") == 16 && fit.Count(c => c.Split == "validation") == 8 &&
            fit.All(c => c.Id.Case != "S5") && fit.Select(c => c.Id).Distinct().Count() == 24 &&
            evaluation.Select(c => c.Id).Distinct().Count() == 120 &&
            evaluation.Count(c => c.Split == "blind") == 80 && evaluation.Count(c => c.Id.Case == "S5") == 24 &&
            !fit.Select(c => c.Id.Seed).Intersect(evaluation.Select(c => c.Id.Seed)).Any());
    }

    static string Commitment(string file)
    {
        var digest = File.ReadAllText(file).Trim();
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) throw new InvalidDataException("Expected SHA-256 commitment");
        return digest.ToUpperInvariant();
    }

    public static void Fit(string root, string commitment, string folder, string candidate)
    {
        string manifest = Path.Combine(folder, "teacher.json");
        string digest = Hash(manifest);
        Teacher(root, commitment, folder, verify: true);
        RunPython(root, "train_coast.py", folder, candidate, digest);
    }

    static void RunPython(string root, string script, string first, string second, string digest)
    {
        string python = Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_PYTHON");
        var start = new System.Diagnostics.ProcessStartInfo(python)
        {
            UseShellExecute = false, WorkingDirectory = root,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain", script), first, second, digest }
        };
        start.Environment["OPENBLAS_NUM_THREADS"] = "1";
        using var worker = System.Diagnostics.Process.Start(start) ?? throw new IOException("Cannot start " + script);
        worker.WaitForExit();
        if (worker.ExitCode != 0) throw new InvalidDataException(script + " failed");
    }

    public static void Teacher(string root, string commitmentFile, string folder, bool verify)
    {
        string commitment = Commitment(commitmentFile);
        var plan = ReadPlan(root);
        var level = LevelSuite.Load(root);
        var train = Courses(root, "train", plan.Train, plan.FitCases, Solver.Native, "R").ToArray();
        var validation = Courses(root, "validation", plan.Validation, plan.FitCases, Solver.Native, "R").ToArray();
        string file = Path.Combine(folder, "teacher.json");
        if (!verify)
        {
            if (Directory.Exists(folder)) throw new IOException("Use a fresh teacher directory");
            Directory.CreateDirectory(folder);
            using var physics = new Dynamics(root);
            Episode Fly(Course c)
            {
                var result = Capture(root, Path.Combine(folder, c.Id.Folder), c.Id, level, c.Config, physics);
                Console.WriteLine($"{c.Split} {c.Id.Folder} {result.Score.Gates} {result.Score.FirstViolation?.Reason ?? "pass"}");
                return result;
            }
            var summary = new Teaching(PlanHash, commitment, train.Select(Fly).ToArray(), validation.Select(Fly).ToArray());
            File.WriteAllText(file, JsonSerializer.Serialize(summary, Json));
        }
        var saved = JsonSerializer.Deserialize<Teaching>(File.ReadAllText(file), Json)!;
        var episodes = saved.Train.Concat(saved.Validation).ToArray();
        if (saved.Commitment != commitment || saved.PlanHash != PlanHash ||
            !saved.Train.Select(e => e.Id).SequenceEqual(train.Select(c => c.Id)) ||
            !saved.Validation.Select(e => e.Id).SequenceEqual(validation.Select(c => c.Id)) ||
            episodes.Select(e => e.Session).Distinct().Count() != episodes.Length || episodes.Any(e => !e.Score.Passed))
            throw new InvalidDataException("Incomplete, changed or failed coastal teacher split");
        foreach (var (episode, course) in episodes.Zip(train.Concat(validation)))
            Replay(Path.Combine(folder, course.Id.Folder), episode, course.Config, level);
        Console.WriteLine($"Verified {train.Length} train + {validation.Length} validation teacher episodes. SHA-256 {Hash(file)}");
    }
}
