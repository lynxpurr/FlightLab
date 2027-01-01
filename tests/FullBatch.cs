using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static System.Globalization.CultureInfo;

static class FullBatch
{
    const string Format = "FLY-001/level-v1/full-1";
    sealed record Session(string Id, int Hz)
    {
        public string Group => Hz == 0 ? "Z" : $"A1-{Hz}";
        public string Folder => $"Native-{Id}-{Group}";
        public IEnumerable<string> Files => Hz == 0 ? ["state.csv", "windows.jsonl"] :
            ["state.csv", "windows.jsonl", "wire.jsonl", "pacing.jsonl"];
    }
    static readonly Session[] Plan = [
        new("trim", 0), new("high", 0), new("low", 0), new("trim", 600),
        new("high", 600), new("low", 600), new("high", 300), new("low", 300), new("high", 900), new("low", 900)];
    static readonly string[] Common = ["suite.json", "model.json", "mapping.json", "validation.json",
        "summary.json", "episodes.csv", "index.html"];
    sealed record Manifest(string Format, string Status, string Suite, int Seed, string Model, string Mapping,
        Dictionary<string, string> Sources, Dictionary<string, string> Files, object Runtime);
    sealed record Pace(int Seq, double Start, double Decision, double Finish);
    sealed record Timing(double LoadMs, double ResetMs, double WireP95Ms, double DecisionP99Ms,
        double FinishP95Ms, double FinishP99Ms, double MaxMs, int Late, double LastCommitMs);
    sealed record Row(string Folder, string? Episode, LevelResult Score, int Spikes, int PeakActive,
        int Touched, int NonzeroWindows, int[] Counts, Timing? Time);

    static string Json<T>(T value) => JsonSerializer.Serialize(value, LevelLog.Json);
    static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    static double Percentile(IEnumerable<double> values, double p)
    {
        var sorted = values.Order().ToArray();
        return sorted[(int)Math.Ceiling(sorted.Length * p) - 1];
    }

    static LevelResult Record(string root, string dir, LevelSuite suite, Session s)
    {
        Directory.CreateDirectory(dir);
        using var solver = new Dynamics(root);
        solver.Select(Solver.Native);
        var scenario = suite.Cases.Single(x => x.Id == s.Id);
        if (s.Hz == 0) return LevelLog.Record(dir, suite, solver, scenario, LevelGroup.Z, [], []);
        using var state = File.CreateText(Path.Combine(dir, "state.csv"));
        using var windows = File.CreateText(Path.Combine(dir, "windows.jsonl"));
        using var wire = File.CreateText(Path.Combine(dir, "wire.jsonl"));
        using var pacing = File.CreateText(Path.Combine(dir, "pacing.jsonl"));
        using var run = new ExperimentRunner(root, solver, suite, scenario, suite.Seeds[0], $"full-{s.Hz}",
            exchange => wire.WriteLine(Json(exchange)));
        void Frame() => state.WriteLine(LevelLog.State(run.Tick, run.Plane, s.Group, suite.Errors(suite.Observe(run.Plane))));
        try
        {
            state.WriteLine(LevelLog.Header);
            Frame();
            run.Pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
            var clock = new Stopwatch();
            double decision = 0;
            run.Decision += w =>
            {
                decision = clock.Elapsed.TotalMilliseconds;
                windows.WriteLine(Json(w));
            };
            // Absolute release times. Never skip, duplicate or overlap control requests.
            clock.Start();
            while (run.Result == null && run.Stage != ExperimentStage.Closing)
            {
                int seq = run.Tick / suite.ControlTicks;
                double remaining = 50.0 * seq - clock.Elapsed.TotalMilliseconds;
                while (remaining > 0)
                {
                    Thread.Sleep(Math.Max(1, (int)remaining));
                    remaining = 50.0 * seq - clock.Elapsed.TotalMilliseconds;
                }
                double start = clock.Elapsed.TotalMilliseconds;
                if (run.TryStep() || run.Stage != ExperimentStage.Waiting)
                    throw new InvalidDataException(run.Error ?? "Expected one pending request");
                for (int j = 0; j < suite.ControlTicks && run.Stage != ExperimentStage.Closing; j++)
                {
                    int before = run.Tick;
                    MockBatch.Advance(run);
                    if (run.Tick != before + 1) throw new InvalidDataException(run.Error ?? "Missing frame");
                    Frame();
                }
                pacing.WriteLine(Json(new Pace(seq, start, decision, clock.Elapsed.TotalMilliseconds)));
            }
            MockBatch.Advance(run);
            if (run.Stage != ExperimentStage.Complete) throw new InvalidDataException(run.Error);
            return run.Result!;
        }
        finally
        {
            run.Dispose();
            run.Cleanup.GetAwaiter().GetResult();
        }
    }

    static Row Replay(string dir, LevelSuite suite, Session s, BrainProtocol protocol, string? recompute)
    {
        var scenario = suite.Cases.Single(x => x.Id == s.Id);
        if (s.Hz == 0)
            return new(s.Folder, null, LevelLog.Replay(dir, suite, scenario, LevelGroup.Z), 0, 0, 0, 0, [], null);
        using var wire = File.OpenText(Path.Combine(dir, "wire.jsonl"));
        using var pace = File.OpenText(Path.Combine(dir, "pacing.jsonl"));
        BrainExchange Next()
        {
            var x = JsonSerializer.Deserialize<BrainExchange>(wire.ReadLine() ?? "", LevelLog.Json);
            if (x == null || !double.IsFinite(x.ElapsedMs) || x.ElapsedMs < 0)
                throw new InvalidDataException("Bad exchange");
            return x;
        }
        var hello = Next();
        if (hello.Request != protocol.Hello) throw new InvalidDataException("Missing handshake");
        protocol.Ready(hello.Reply);
        var reset = Next();
        string episode = JsonElement.Parse(reset.Request).GetProperty("episode").GetString() ?? "";
        if (!Guid.TryParseExact(episode, "N", out _) || reset.Request != protocol.Reset(episode, suite.Seeds[0]))
            throw new InvalidDataException("Reset identity mismatch");
        BrainProtocol.ResetOk(reset.Reply, episode);
        using var worker = recompute == null ? null :
            new FlyBrainClient(recompute, $"full-{s.Hz}", "", new(), null, CancellationToken.None);
        worker?.Reset(episode, suite.Seeds[0]);
        int spikes = 0, peak = 0, touched = 0, moving = 0;
        int[] counts = new int[8];
        var wireTimes = new List<double>();
        var decision = new List<double>();
        var end = new List<double>();
        double last = 0;
        var score = LevelLog.Replay(dir, suite, scenario, s.Group, w =>
        {
            var x = Next();
            if (x.Request != BrainProtocol.Step(episode, w.Seq, w.Tick, w.Observation) ||
                !BrainProtocol.Action(x.Reply, episode, w.Seq, w.Tick).SequenceEqual(w.Raw) || w.DecisionMs != x.ElapsedMs)
                throw new InvalidDataException($"Wire mismatch at {w.Tick}");
            var brain = protocol.Readout(x.Reply, w.Seq, w.Observation, w.Raw);
            if (worker != null)
            {
                var o = w.Observation;
                var frame = new LevelObservation(o[0], o[1], o[2], o[3], o[4], o[5], o[6], o[7], o[8], o[9], o[10], o[11]);
                if (!worker.Decide(frame, w.Seq, w.Tick).Raw.SequenceEqual(w.Raw) || Json(worker.Latest) != Json(brain))
                    throw new InvalidDataException($"Different spikes or action at {w.Tick}");
            }
            var p = JsonSerializer.Deserialize<Pace>(pace.ReadLine() ?? "", LevelLog.Json);
            double release = w.Seq * 50;
            if (p == null || p.Seq != w.Seq || !double.IsFinite(p.Finish) ||
                !(p.Start >= Math.Max(last, release) && p.Decision + .001 >= p.Start + x.ElapsedMs &&
                  p.Finish >= p.Decision) || brain.Touched < touched)
                throw new InvalidDataException($"Invalid timing or state at {w.Seq}");
            last = p.Finish;
            wireTimes.Add(x.ElapsedMs);
            decision.Add(p.Decision - p.Start);
            end.Add(last - release);
            spikes += brain.Spikes;
            peak = Math.Max(peak, brain.Active);
            touched = brain.Touched;
            if (w.Raw.Any(v => v != 0)) moving++;
            for (int i = 0; i < 8; i++) counts[i] += brain.Counts[i];
        }, 500);
        var close = Next();
        if (close.Request != BrainProtocol.Close || wire.ReadLine() != null || pace.ReadLine() != null ||
            (s.Id == "trim" && score.Steps != suite.Duration))
            throw new InvalidDataException("Incomplete trim or invalid session records");
        BrainProtocol.Closed(close.Reply);
        worker?.Close();
        var times = new Timing(hello.ElapsedMs, reset.ElapsedMs, Percentile(wireTimes, .95), Percentile(decision, .99),
            Percentile(end, .95), Percentile(end, .99), end.Max(), end.Count(x => x > 50), last);
        return new(s.Folder, episode, score, spikes, peak, touched, moving, counts, times);
    }

    static string Table(IEnumerable<Row> rows, int seed)
    {
        var csv = new StringBuilder("session,seed,episode,steps,windows,passed,reason,failed_at,height_rmse,speed_rmse,heading_rmse,bank_rmse,spikes,nonzero_windows,commit_p99_ms,late,last_ms\n");
        foreach (var r in rows)
        {
            var s = r.Score;
            var e = s.Rmse;
            csv.Append(string.Create(InvariantCulture,
                $"{r.Folder},{seed},{r.Episode},{s.Steps},{s.Windows},{s.Passed},{s.Failure},{s.FailedAt},{e?.HeightM},{e?.AirspeedMps},{e?.HeadingDeg},{e?.BankDeg},{r.Spikes},{r.NonzeroWindows},{r.Time?.FinishP99Ms},{r.Time?.Late},{r.Time?.LastCommitMs}\n"));
        }
        return csv.ToString();
    }

    static string Page(IEnumerable<Row> rows)
    {
        var page = new StringBuilder("""
            <!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>FlyBrain · A1</title>
            <style>body{max-width:1160px;margin:5vh auto;padding:20px;font:16px system-ui;color:#142f46}
            table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}td,th{padding:12px;text-align:right;border-bottom:1px solid #ccd8df}
            td:first-child,th:first-child{text-align:left}a{color:#006c70}b{color:#a04415}</style>
            <h1>全脑闭环诊断　·　Native</h1>
            <p>A1 固定映射，未经训练。Z 保持零动作。仅用首个种子，配平单列。表中高度为末 10 秒均方根误差。</p>
            <table><tr><th>用例与刺激增量 Hz</th><th>窗数</th><th>脉冲</th><th>非零动作窗</th><th>高度 m</th><th>提交 P99 ms</th><th>超期窗</th><th>计分</th></tr>
            """);
        foreach (var r in rows)
        {
            string status = r.Score.Passed ? "通过" : $"<b>{r.Score.Failure}</b>";
            page.Append(string.Create(InvariantCulture,
                $"<tr><td><a href='{r.Folder}/state.csv'>{r.Folder}</a></td><td>{r.Score.Windows}</td><td>{r.Spikes}</td><td>{r.NonzeroWindows}</td><td>{r.Score.Rmse?.HeightM:F2}</td><td>{r.Time?.FinishP99Ms:F2}</td><td>{r.Time?.Late}</td><td>{status}</td></tr>"));
        }
        return page.Append("""
            </table><p>每 50 ms 释放一窗。提交延迟包括调度、通信、500 个神经步及 6 个物理步。超过 50 ms 计为超期。未计入启动和关闭。Z 不限速。</p>
            <p>短时无界面诊断，仅检验闭环。未验证稳定恢复、连接结构贡献或双引擎耐久性能。</p>
            <p><a href="episodes.csv">回合表</a> · <a href="summary.json">误差与时延</a> · <a href="mapping.json">通道与串扰</a> · <a href="manifest.json">复现实验</a></p></html>
            """).ToString();
    }

    public static void Run(string root)
    {
        var suite = LevelSuite.Load(root);
        var (profile, folder) = BrainProtocol.Active(600);
        string dir = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-full-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        string PathOf(string name) => Path.Combine(dir, name);
        var sources = new[] { "core", "tests" }.SelectMany(d => Directory.GetFiles(Path.Combine(root, d), "*.cs"))
            .Append(Path.Combine(root, "FlyBrain.cmd"))
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), Hash);
        var files = new Dictionary<string, string>();
        var runtime = new {
            Protocol = 1, Backend = "full", Target = "sparse-cpu", Engine = "Native", BrainSteps = 500, DtUs = 100,
            suite.PhysicsHz, suite.ControlHz, Timeouts = new BrainTimeouts(), CloseMs = 2000,
            Environment.ProcessorCount, Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            Framework = Environment.Version.ToString(), OS = Environment.OSVersion.ToString(), Autopilot = false,
            Command = "FlyBrain.cmd check --backend full", Plan = Plan.Select(s => s.Folder).ToArray()
        };
        var rows = new List<Row>();
        void Save(string status)
        {
            File.WriteAllText(PathOf("episodes.csv"), Table(rows, suite.Seeds[0]));
            files["episodes.csv"] = Hash(PathOf("episodes.csv"));
            File.WriteAllText(PathOf("manifest.tmp"), Json(new Manifest(Format, status, LevelSuite.Sha256,
                suite.Seeds[0], profile.Model, profile.Mapping, sources, files, runtime)));
            File.Move(PathOf("manifest.tmp"), PathOf("manifest.json"), true);
        }
        Save("running");
        try
        {
            File.Copy(Path.Combine(root, "docs", LevelSuite.FileName), PathOf("suite.json"));
            foreach (string name in new[] { "model.json", "mapping.json", "validation.json" })
                File.Copy(Path.Combine(folder, name), PathOf(name));
            foreach (var s in Plan)
            {
                string path = PathOf(s.Folder);
                var live = Record(root, path, suite, s);
                var row = Replay(path, suite, s, profile with { Strength = s.Hz }, null);
                if (Json(row.Score) != Json(live)) throw new InvalidDataException("Replay disagrees with aircraft");
                rows.Add(row);
                foreach (var file in s.Files) files[s.Folder + "/" + file] = Hash(Path.Combine(path, file));
                Console.WriteLine($"{s.Folder} {row.Score.Windows} windows, {row.Spikes} spikes, {row.NonzeroWindows} active commands, P99 {row.Time?.FinishP99Ms:F2} ms, late {row.Time?.Late}, score {row.Score.Failure ?? "pass"}");
                Save("running");
            }
            File.WriteAllText(PathOf("summary.json"), Json(rows));
            File.WriteAllText(PathOf("index.html"), Page(rows));
            foreach (string file in Common) files[file] = Hash(PathOf(file));
            Save("complete");
            Verify(dir);
        }
        catch (Exception error)
        {
            File.WriteAllText(PathOf("failure.txt"), error.Message);
            Save("incomplete");
            throw;
        }
    }

    public static void Verify(string dir, string? recompute = null)
    {
        string PathOf(string name) => Path.Combine(dir, name);
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(PathOf("manifest.json")), LevelLog.Json);
        var suite = LevelSuite.Parse(File.ReadAllBytes(PathOf("suite.json")));
        var names = Plan.SelectMany(s => s.Files.Select(a => s.Folder + "/" + a)).Concat(Common).ToArray();
        if (m == null || m.Format != Format || m.Status != "complete" || m.Suite != LevelSuite.Sha256 ||
            m.Seed != suite.Seeds[0] || m.Files.Count != names.Length ||
            !Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(Plan.Select(s => s.Folder)))
            throw new InvalidDataException("Invalid full-1 batch");
        foreach (var name in names)
            if (!m.Files.TryGetValue(name, out var hash) || Hash(PathOf(name)) != hash)
                throw new InvalidDataException($"Full hash mismatch: {name}");
        var model = JsonElement.Parse(File.ReadAllBytes(PathOf("model.json")));
        if (m.Model != m.Files["model.json"] || m.Mapping != m.Files["mapping.json"] ||
            model.GetProperty("mapping.json").GetString() != m.Mapping ||
            model.GetProperty("validation.json").GetString() != m.Files["validation.json"] ||
            (recompute != null && BrainProtocol.Active(600).Protocol != new BrainProtocol(m.Model, m.Mapping, 600)))
            throw new InvalidDataException("Model or mapping mismatch");
        var rows = Plan.Select(s => Replay(PathOf(s.Folder), suite, s,
            new BrainProtocol(m.Model, m.Mapping, s.Hz), recompute)).ToArray();
        if (rows.Where(r => r.Time != null).Select(r => r.Episode).Distinct().Count() != Plan.Count(s => s.Hz > 0) ||
            Json(rows) != File.ReadAllText(PathOf("summary.json")) ||
            Table(rows, m.Seed) != File.ReadAllText(PathOf("episodes.csv")) || Page(rows) != File.ReadAllText(PathOf("index.html")))
            throw new InvalidDataException("Full batch summaries or session IDs differ");
        Console.WriteLine($"PASS full-1: {rows.Length} records, {rows.Where(r => r.Time != null).Sum(r => r.Score.Windows)} neural windows verified" +
            (recompute == null ? " offline" : " including spike hashes from a fresh CPU simulation"));
    }
}
