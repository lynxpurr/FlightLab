using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

// Separate from level-v1 acceptance. The model only sees the v1 protocol, even in shock trials.
static partial class FlightStudy
{
    const string Format = "FLY-001/study-1";
    sealed record Entry(Solver Engine, string Group, LevelCase Initial, int Seed, FeedbackEvent? Shock = null)
    {
        public string Id => Shock?.Id ?? Initial.Id;
        public string Key => $"{Engine}-{Group}-{Id}-{Seed}";
        public bool Neural => Group is "A" or "W" or "B1" or "B2";
    }
    sealed record Manifest(string Version, string Mode, string Status, int Finished, string Model, string Mapping,
        int? Network, Dictionary<string,string> Sources, Dictionary<string,string> Files);
    sealed record Row(string Engine, string Group, string Case, int Seed, int? EventTick, LevelResult Score,
        int? RecoveryTicks, bool Recovered, int Spikes, int ReadoutSpikes, int Nonzero, double P99Ms);
    static string Json<T>(T obj) => JsonSerializer.Serialize(obj, LevelLog.Json);
    static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    static JsonElement Read(string dir, string file) => JsonElement.Parse(File.ReadAllBytes(Path.Combine(dir, file)),
        new JsonDocumentOptions { AllowDuplicateProperties = false });

    static IEnumerable<Entry> Entries(string mode, FeedbackPlan plan, LevelSuite suite)
    {
        foreach (Solver engine in new[] { Solver.Native, Solver.Chrono })
        {
            if (mode == "feedback")
            {
                // Identical neural seed and trim history. O uses the complete no-event B1 tape.
                const int seed = 97001;
                var trim = suite.Cases.Single(c => c.Id == "trim");
                yield return new(engine, "B1", trim, seed);
                foreach (var pulse in plan.Schedule())
                foreach (string group in new[] { "B1", "B2", "O", "R", "D" })
                    yield return new(engine, group, trim, seed, pulse);
            }
            else if (mode is "A" or "W" or "B2")
            {
                foreach (var c in suite.Cases)
                foreach (int seed in suite.Seeds)
                    yield return new(engine, mode, c, seed);
            }
            else throw new InvalidDataException("Unknown study mode");
        }
    }

    static LevelObservation Observation(double[] o) =>
        new(o[0], o[1], o[2], o[3], o[4], o[5], o[6], o[7], o[8], o[9], o[10], o[11]);

    sealed class Controller(Entry e, FeedbackPlan plan, B1Controls.Direct? direct, List<double[]> tape)
    {
        readonly CountFilter filter = new(plan.FilterAlpha);
        public double[] Apply(int seq, double[] obs, double[]? raw)
        {
            if (e.Group == "B1" && e.Shock == null)
            {
                if (seq == 0) tape.Clear();
                tape.Add(raw!);
            }
            return e.Group switch
            {
                "B2" => filter.Update(raw!),
                "O" => tape.Count == 600 ? tape[seq] : throw new InvalidDataException("Missing clean tape"),
                "D" => direct!.Decide(obs),
                "R" => LevelBaseline.Decide(LevelGroup.R, Observation(obs), seq, seq * 6).Raw,
                _ => raw!
            };
        }
    }

    static void Fly(string dir, Entry e, Dynamics physics, LevelSuite suite, FlyBrainClient client, Controller driver)
    {
        Directory.CreateDirectory(dir);
        using var state = File.CreateText(Path.Combine(dir, "state.csv"));
        using var windows = File.CreateText(Path.Combine(dir, "windows.jsonl"));
        var f = suite.Start(e.Initial);
        physics.Bind(f);
        Controls input = default;
        LevelBaseline.CheckState(f, 0, input);
        if (e.Neural) client.Reset(Guid.NewGuid().ToString("N"), e.Seed);
        state.WriteLine(LevelLog.Header);
        string Frame(int tick) => LevelLog.State(tick, f, e.Group, suite.Errors(suite.Observe(f)));
        state.WriteLine(Frame(0));
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                int seq = k / suite.ControlTicks;
                var o = suite.Observe(f);
                long start = Stopwatch.GetTimestamp();
                var w = e.Neural ? client.Decide(o, seq, k) : null;
                var raw = driver.Apply(seq, o.Values(), w?.Raw);
                input = CountFilter.Clip(raw);
                windows.WriteLine(Json(new LevelWindow(seq, k, o.Values(), raw, input,
                    w?.DecisionMs ?? Stopwatch.GetElapsedTime(start).TotalMilliseconds, w?.BrainSteps ?? 0)));
            }
            float wind = e.Initial.WindAt(k);
            f.Wind = new(wind, 0, 0);
            physics.Step(f, input);
            LevelBaseline.CheckState(f, wind, input);
            if (e.Shock is { } shock && shock.Tick == k + 1)
            {
                File.WriteAllText(Path.Combine(dir, "before.csv"), Frame(k + 1));
                shock.Apply(f);
                // Bind without restore. Chrono must not restore its pre-disturbance snapshot.
                physics.Bind(f);
                LevelBaseline.CheckState(f, wind, input);
            }
            state.WriteLine(Frame(k + 1));
            if (LevelBaseline.Interruption(f) != null) break;
        }
    }

    static void CheckProfile(string mode, string folder, FeedbackPlan plan, out B1Profile? profile,
        out BrainProtocol protocol, out int? seed)
    {
        profile = null;
        seed = null;
        if (mode == "A")
        {
            protocol = new(Hash(Path.Combine(folder, "model.json")), Hash(Path.Combine(folder, "mapping.json")), 600);
            return;
        }
        profile = new B1Profile(folder, mode == "W");
        protocol = profile.Protocol;
        if (mode != "W") return;
        var model = Read(folder, "model.json");
        var audit = model.GetProperty("audit");
        seed = audit.GetProperty("seed").GetInt32();
        if (!plan.RewireSeeds.Contains(seed.Value) || audit.GetProperty("changed").GetDouble() < plan.MinEdgeChange ||
            audit.GetProperty("loops_or_duplicates").GetInt32() != 0 || model.GetProperty("parameters").GetInt32() != 18 ||
            model.GetProperty("plan").GetString() != Hash(Path.Combine(folder, FeedbackPlan.FileName)))
            throw new InvalidDataException("Invalid W training or rewiring evidence");
    }

    public static void Run(string root, string mode, string candidate, string? directDir = null)
    {
        var suite = LevelSuite.Load(root);
        string source = mode == "A" ? BrainProtocol.Active(600).Folder : Path.GetFullPath(candidate);
        string dir = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-study-{mode}-{Guid.NewGuid():N}");
        Console.WriteLine(dir);
        Directory.CreateDirectory(dir);
        string FileIn(string file) => Path.Combine(dir, file);
        void Copy(string src, string name) => File.Copy(src, FileIn(name));
        Copy(Path.Combine(root, "docs", LevelSuite.FileName), "suite.json");
        Copy(Path.Combine(root, "docs", FeedbackPlan.FileName), FeedbackPlan.FileName);
        foreach (string file in mode == "A" ? new[] { "model.json", "mapping.json" } : B1Profile.Files)
            Copy(Path.Combine(source, file), file);
        if (mode == "feedback") Copy(Path.Combine(directDir!, "direct.json"), "direct.json");
        var plan = FeedbackPlan.Read(FileIn(FeedbackPlan.FileName));
        var entries = Entries(mode, plan, suite).ToArray();
        File.WriteAllText(FileIn("schedule.json"), Json(entries));
        CheckProfile(mode, dir, plan, out var profile, out var protocol, out int? seed);
        var direct = mode == "feedback" ? new B1Controls.Direct(dir, dir, protocol.Model) : null;
        string[] code = ["tests/FlightStudy.cs", "tests/StudyReplay.cs", "tests/LevelLog.cs", "core/Feedback.cs",
            "core/LevelEvaluation.cs", "core/LevelSuite.cs", "core/FlyBrainClient.cs", "core/B1Profile.cs",
            "core/Flight.cs", "core/Dynamics.cs", "core/LevelBaseline.cs", "tests/B1Controls.cs",
            mode == "W" ? "flybrain/w_worker.py" : mode == "A" ? "flybrain/full.py" : "flybrain/b1.py"];
        var sources = code.ToDictionary(x => x, x => Hash(Path.Combine(root, x)));
        int finished = 0;
        void Mark(string status)
        {
            var manifest = new Manifest(Format, mode, status, finished, protocol.Model, protocol.Mapping, seed, sources,
                status == "complete" ? Digests(dir, mode, entries) : []);
            File.WriteAllText(FileIn("manifest.tmp"), Json(manifest));
            File.Move(FileIn("manifest.tmp"), FileIn("manifest.json"), true);
        }
        Mark("running");
        try
        {
            var tape = new List<double[]>();
            using (var physics = new Dynamics(root))
            using (var log = File.CreateText(FileIn("wire.jsonl")))
            using (var brain = new FlyBrainClient(root, mode == "A" ? "full-600" : "b1", "", new(),
                x => log.WriteLine(Json(x)), CancellationToken.None, mode == "W" ? new B1Profile(source, true) : profile))
            {
                foreach (var e in entries)
                {
                    physics.Select(e.Engine);
                    Fly(FileIn(e.Key), e, physics, suite, brain, new(e, plan, direct, tape));
                    log.Flush();
                    finished++;
                    Mark("running");
                    Console.WriteLine($"{finished}/{entries.Length} {e.Key}");
                }
                brain.Close();
            }
            Verify(dir, mode);
            Mark("complete");
        }
        catch
        {
            Mark("incomplete");
            throw;
        }
    }
}
