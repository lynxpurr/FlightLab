using FlightLab;
using System.Text.Json;

static partial class FlightStudy
{
    public const string HoldoutUsage = "FlyBrain.cmd holdout fly|verify <inputs.json> <proof.json> <fit> [--jobs N|batch]";
    const string HoldoutFile = "flybrain-holdout-v1.json";
    const string FrozenFile = "flybrain-holdout-models-v1.json";
    const string FrozenHash = "db0df38e42eaa2d0af45da2df345892a8659715d2eb3177c853a2ef93d43f275";
    sealed record Block(int Seed, double[] Phase, FeedbackDev.Sample[] Cases);
    sealed record Registration(string Version, int TrainingWindows, int RecoveryTicks, int TickTolerance,
        double WindToleranceMps, double TargetToleranceDeg, string[] Arms, Block[] Blocks);
    sealed record Trial(Solver Engine, string Pilot, int Seed, string Case)
    {
        public string Key => $"{Engine}-{Pilot}-{Seed}-{Case}";
    }
    sealed record HoldoutContext(string Dir, Registration Plan, Setup Setup, B1Controls.Direct Direct);
    sealed record HoldoutManifest(string Version, string Models, Dictionary<string,string> Sources,
        Dictionary<string,string> Files);

    static void Guard(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    static Registration ReadRegistration(string root)
    {
        string docs = Path.Combine(root, "docs");
        Guard(Hash(Path.Combine(docs, FrozenFile)) == FrozenHash, "Changed holdout identities");
        var frozen = Read(docs, FrozenFile);
        Guard(Hash(Path.Combine(docs, HoldoutFile)) == frozen.GetProperty("Schedule").GetString(),
            "Changed holdout registration");
        var plan = Read(docs, HoldoutFile).Deserialize<Registration>(LevelLog.Json)!;
        Guard(plan.TrainingWindows == 0 && plan.Blocks.Length == 2 && plan.Arms.Length == 12 &&
            plan.Blocks.Select(b => b.Seed).Distinct().Count() == 2 &&
            plan.Blocks.All(b => b.Cases.Length == 9 && b.Cases[0].Kind == "trim" &&
                b.Cases.Count(c => c.Kind == "pair") == 4 && b.Cases.Count(c => c.Kind == "wind") == 2 &&
                b.Cases.Count(c => c.Kind == "target") == 2) &&
            plan.Blocks.SelectMany(b => b.Cases).Select(c => c.Id).Distinct().Count() == 18,
            "Invalid block or case denominator");
        return plan;
    }

    static HoldoutContext PrepareHoldout(string root, string file, string proof, string fit, string dir)
    {
        var plan = ReadRegistration(root);
        var frozen = Read(Path.Combine(root, "docs"), FrozenFile);
        var setup = LoadSetup(root, file, proof, fit);
        var info = setup.Schedule.Identity;
        var controls = Read(Path.GetDirectoryName(file)!, Path.GetFileName(file)).GetProperty("Controls").GetString()!;
        string d = Path.GetFullPath(controls, Path.GetDirectoryName(file)!);
        string Value(string key) => frozen.GetProperty(key).GetString()!;
        Guard(info.Plan == Value("Attribution") && setup.Parent.Protocol.Model == Value("Parent") &&
            setup.Parent.Protocol.Mapping == Value("Mapping") &&
            Hash(Path.Combine(setup.Parent.Folder, "weights.json")) == Value("Weights") &&
            Hash(Path.Combine(d, "direct.json")) == Value("Direct") &&
            Json(info.Models) == Json(frozen.GetProperty("Models")) &&
            Json(info.Targets) == Json(frozen.GetProperty("Targets")), "Substituted holdout model or graph");
        return new(dir, plan, setup, new B1Controls.Direct(d, setup.Parent.Folder, Value("Parent")));
    }

    static Trial[] ScheduleFor(Registration plan) =>
        (from name in plan.Arms from engine in Engines from block in plan.Blocks from c in block.Cases
            select new Trial(engine, name, block.Seed, c.Id)).ToArray();

    static void SaveHoldout(string dir, Trial trial, FeedbackDev.Trace trace, List<string> signals)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trial.json"), Json(trial));
        File.WriteAllLines(Path.Combine(dir, "state.csv"), trace.States.Prepend(FeedbackDev.Header));
        File.WriteAllLines(Path.Combine(dir, "windows.jsonl"), trace.Windows);
        File.WriteAllText(Path.Combine(dir, "events.json"), Json(trace.Events));
        File.WriteAllLines(Path.Combine(dir, "signals.jsonl"), signals);
    }

    static (FeedbackDev.Trace, string[]) ReadHoldout(string dir, Trial trial)
    {
        Guard(File.ReadAllText(Path.Combine(dir, "trial.json")) == Json(trial), "Trial identity or readout mismatch");
        var states = File.ReadAllLines(Path.Combine(dir, "state.csv"));
        Guard(states.FirstOrDefault() == FeedbackDev.Header, "Incorrect holdout state header");
        var trace = new FeedbackDev.Trace(states[1..], File.ReadAllLines(Path.Combine(dir, "windows.jsonl")),
            Read(dir, "events.json").Deserialize<FeedbackDev.JumpRecord[]>(LevelLog.Json)!);
        return (trace, File.ReadAllLines(Path.Combine(dir, "signals.jsonl")));
    }

    static HoldoutManifest Inventory(HoldoutContext ctx, Trial[] trials)
    {
        string[] sources = ["tests/FeedbackHoldout.cs", "tests/FeedbackHoldoutPilot.cs", "tests/FeedbackHoldoutReport.cs",
            "tests/FeedbackHoldoutChecks.cs", "tests/FeedbackDev.cs", "tests/FeedbackDevReplay.cs",
            "tests/B1Controls.cs", "core/FlyBrainClient.cs"];
        var keys = trials.Select(t => t.Key).ToHashSet();
        Guard(keys.Count == 432 && keys.SetEquals(Directory.GetDirectories(ctx.Dir).Select(p => Path.GetFileName(p)!)),
            "Unexpected, missing or duplicate holdout folders");
        string[] leaves = ["trial.json", "state.csv", "events.json", "windows.jsonl", "signals.jsonl"];
        var names = trials.SelectMany(t => leaves.Select(n => $"{t.Key}/{n}"))
            .Concat([HoldoutFile, FrozenFile, "schedule.json", "summary.json", "pairs.csv", "episodes.csv", "identity.json"]);
        var digests = names.ToDictionary(n => n, n => Hash(Path.Combine(ctx.Dir, n)));
        return new(ctx.Plan.Version, FrozenHash, sources.ToDictionary(n => n,
            n => Hash(Path.Combine(ctx.Setup.Root, n))), digests);
    }

    static void ProcessHoldout(HoldoutContext ctx, bool generate, int jobs)
    {
        string dir = ctx.Dir;
        string PathOf(string name) => Path.Combine(dir, name);
        var trials = ScheduleFor(ctx.Plan);
        void Match(string name, string content)
        {
            if (generate) File.WriteAllText(PathOf(name), content);
            Guard(File.ReadAllText(PathOf(name)) == content, "Holdout mismatch: " + name);
        }
        foreach (var file in new[] { HoldoutFile, FrozenFile })
        {
            string src = Path.Combine(ctx.Setup.Root, "docs", file);
            if (generate) File.Copy(src, PathOf(file));
            Guard(Hash(src) == Hash(PathOf(file)), "Holdout plan changed");
        }
        Match("identity.json", Json(ctx.Setup.Schedule.Identity));
        Match("schedule.json", Json(trials));
        if (!generate)
        {
            Guard(File.ReadAllText(PathOf("status.txt")) == "complete", "Incomplete holdout batch");
            Match("manifest.json", Json(Inventory(ctx, trials)));
        }

        using var loaders = new SemaphoreSlim(2);
        var rows = new List<FeedbackDev.Result>();
        foreach (string baseline in new[] { "Z", "R" })
            rows.AddRange(RunCondition(ctx, baseline, generate, loaders));
        ValidateBaselines(rows);
        HoldoutChecks(ctx, trials);
        Console.WriteLine("Z/R task gates and holdout rejection checks passed.");
        var candidates = ctx.Plan.Arms.Except(["Z", "R"]).ToArray();
        var parts = new List<FeedbackDev.Result>[candidates.Length];
        Parallel.For(0, parts.Length, new ParallelOptions { MaxDegreeOfParallelism = jobs },
            i => parts[i] = RunCondition(ctx, candidates[i], generate, loaders));
        foreach (var p in parts) rows.AddRange(p);
        Guard(trials.Select(t => (t.Engine, t.Pilot, t.Case)).SequenceEqual(
            rows.Select(r => (r.Engine, r.Pilot, r.Case))), "Incomplete holdout grid");
        var pairs = HoldoutPairs(ctx.Plan, rows);
        Match("episodes.csv", FeedbackDev.Csv(rows));
        Match("pairs.csv", PairTable(pairs));
        Match("summary.json", Json(new { Rows = rows, Pairs = pairs }));
        if (generate) Match("manifest.json", Json(Inventory(ctx, trials)));
        Console.WriteLine($"Verified {rows.Count} episodes, {rows.Sum(r => r.Level.Steps)} steps, {pairs.Count} paired comparisons.");
    }

    public static void Holdout(string root, string[] args)
    {
        bool fly = args is ["fly", _, _, _] or ["fly", _, _, _, "--jobs", _];
        if (!fly && args is not ["verify", _, _, _, _]) throw new ArgumentException(HoldoutUsage);
        int jobs = args.Length == 6 ? int.Parse(args[5]) : 1;
        if (jobs is < 1 or > 6) throw new ArgumentException("Expected 1 to 6 jobs");
        string dir = fly ? Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-holdout-{Guid.NewGuid():N}")
            : Path.GetFullPath(args[4]);
        var ctx = PrepareHoldout(root, Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), Path.GetFullPath(args[3]), dir);
        if (!fly) { ProcessHoldout(ctx, false, jobs); return; }
        Console.WriteLine(dir);
        Directory.CreateDirectory(dir);
        void Status(string value) => File.WriteAllText(Path.Combine(dir, "status.txt"), value);
        Status("running");
        try { ProcessHoldout(ctx, true, jobs); Status("complete"); }
        catch { Status("incomplete"); throw; }
    }
}
