using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

sealed record LearningCase(int Seed, LevelCase Case);

sealed record TrainPlan(LearningCase[] Train, LearningCase[] Validation, LearningCase[] Holdout)
{
    public const string FileName = "flybrain-train-v1.json";
    public const string Fingerprint = "DD65988131E8AE65864B257E13FEA3B19F2F3505740FC0E1E8B7D0986841C629";
    public static TrainPlan Read(string file, LevelSuite suite)
    {
        var bytes = File.ReadAllBytes(file);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != Fingerprint)
            throw new InvalidDataException("Unrecognized training split");
        var plan = JsonSerializer.Deserialize<TrainPlan>(bytes, LevelLog.Json)!;
        var seeds = suite.Seeds.ToHashSet();
        var ids = new HashSet<string>();
        var conditions = new HashSet<string>();
        void Accept(LevelCase c)
        {
            if (!ids.Add(c.Id) || !conditions.Add(JsonSerializer.Serialize(c with { Id = "" }, LevelLog.Json)))
                throw new InvalidDataException("Repeated case or physical configuration");
        }
        foreach (var c in suite.Cases) Accept(c);
        foreach (var r in plan.Train.Concat(plan.Validation).Concat(plan.Holdout))
        {
            Accept(r.Case);
            if (!seeds.Add(r.Seed)) throw new InvalidDataException("Reused seed");
        }
        return plan;
    }

    // Teacher observations are paired with the command for the following six transitions.
    static object Demonstrate(LevelSuite suite, LearningCase item)
    {
        var plane = suite.InitialState(item.Case);
        var judge = new LevelEvaluation(suite);
        var examples = new List<object>();
        Controls held = default;
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                var w = LevelBaseline.Decide(LevelGroup.R, suite.Observe(plane), examples.Count, k);
                held = w.Applied;
                if (!judge.Decide(k, held)) throw new InvalidDataException("Teacher clock");
                examples.Add(new { w.Observation, Target = new[] { held.Pitch, held.Roll, held.Yaw, held.Thrust } });
            }
            float wind = item.Case.WindAt(k);
            plane.Wind = new(wind, 0, 0);
            plane.Advance(held);
            LevelBaseline.CheckState(plane, wind, held);
            judge.Commit(k + 1, suite.Errors(suite.Observe(plane)), held, LevelBaseline.Interruption(plane));
        }
        var score = judge.Finish();
        Console.WriteLine($"R {item.Case.Id} {score.Failure ?? "pass"}");
        if (!score.Passed) throw new InvalidDataException("Teacher failed " + item.Case.Id);
        return new { item.Case.Id, item.Seed, Score = score, Windows = examples };
    }

    public static void Fit(string root)
    {
        string home = Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_HOME")
            ?? throw new InvalidOperationException("Prepare a verified CPU build first");
        string file = Path.Combine(root, "docs", FileName);
        var suite = LevelSuite.Load(root);
        var plan = Read(file, suite);
        string dir = Path.GetFullPath(Path.Combine(home, "candidates", $"b1-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"));
        if (dir.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose an external research directory");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        File.Copy(file, Path.Combine(dir, FileName));
        File.Copy(Path.Combine(root, "docs", LevelSuite.FileName), Path.Combine(dir, "suite.json"));
        foreach (var (name, split) in new[] { ("train", plan.Train), ("validation", plan.Validation) })
        {
            using var teacher = File.CreateText(Path.Combine(dir, name + ".jsonl"));
            foreach (var row in split)
                teacher.WriteLine(JsonSerializer.Serialize(Demonstrate(suite, row), LevelLog.Json));
        }
        string python = Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Missing research Python");
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, WorkingDirectory = root,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain", "train_b1.py"), dir }
        };
        info.Environment["OPENBLAS_NUM_THREADS"] = "1";
        using var process = Process.Start(info) ?? throw new IOException("Failed to start learner");
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(Path.Combine(dir, "frozen.json")))
            throw new InvalidDataException("Training incomplete. No model selected.");
        Console.WriteLine($"Frozen B1 {dir}");
    }
}
