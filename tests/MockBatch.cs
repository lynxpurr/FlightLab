using FlightLab;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static System.Globalization.CultureInfo;

static class MockBatch
{
    const string Format = "FLY-001/level-v1/mock-1";
    sealed record Case(Solver Engine, string Id, string Policy)
    {
        public string Folder => $"{Engine}-{Id}-{Policy}";
        public string Group => "mock-" + Policy;
    }
    sealed record Row(string Folder, string Episode, LevelResult Result, double P95Ms);
    sealed record Manifest(string Format, string Status, bool Chrono, string Suite, int Seed,
        Dictionary<string,string> Sources, Dictionary<string,string> Files, object Runtime);
    static readonly string[] Artifacts = ["state.csv", "windows.jsonl", "wire.jsonl"];
    static readonly string[] Summary = ["episodes.csv", "summary.json", "index.html"];
    static Case[] Plan(bool chrono) => chrono
        ? [new(Solver.Native, "trim", "zero"), new(Solver.Native, "mixed1", "feedback"),
           new(Solver.Chrono, "mixed1", "feedback"), new(Solver.Compare, "mixed1", "feedback")]
        : [new(Solver.Native, "trim", "zero"), new(Solver.Native, "mixed1", "feedback")];

    static string Json<T>(T value) => JsonSerializer.Serialize(value, LevelLog.Json);
    static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    static double P95(List<double> times) => times.Order().ElementAt((int)Math.Ceiling(times.Count * .95) - 1);

    // Headless callers may block. Only TryStep consumes a completed reply or observes a failure.
    internal static void Advance(ExperimentRunner run)
    {
        run.Pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        run.TryStep();
    }

    static Row Record(string root, string dir, LevelSuite suite, Case c, int seed)
    {
        Directory.CreateDirectory(dir);
        using var solver = new Dynamics(root);
        solver.Select(c.Engine);
        var scenario = suite.Cases.Single(x => x.Id == c.Id);
        var baseline = new List<string>();
        if (c.Policy == "zero")
            LevelBaseline.Fly(solver, suite, scenario, LevelGroup.Z,
                (k, f, e) => baseline.Add(LevelLog.State(k, f, c.Group, e)));
        using var state = File.CreateText(Path.Combine(dir, "state.csv"));
        using var windows = File.CreateText(Path.Combine(dir, "windows.jsonl"));
        using var wire = File.CreateText(Path.Combine(dir, "wire.jsonl"));
        using var run = new ExperimentRunner(root, solver, suite, scenario, seed, c.Policy,
            exchange => wire.WriteLine(Json(exchange)));
        var times = new List<double>();
        void Frame()
        {
            var line = LevelLog.State(run.Tick, run.Plane, c.Group, suite.Errors(suite.Observe(run.Plane)));
            if (baseline.Count > 0 && baseline[run.Tick] != line)
                throw new InvalidDataException($"External zero differs from Z at {run.Tick}");
            state.WriteLine(line);
        }
        try
        {
            state.WriteLine(LevelLog.Header);
            Frame();
            run.Decision += w => { windows.WriteLine(Json(w)); times.Add(w.DecisionMs); };
            while (run.Result == null)
            {
                int before = run.Tick;
                Advance(run);
                if (run.Tick != before) Frame();
            }
            var score = run.Result;
            if (run.Stage != ExperimentStage.Complete || score.Steps != 3600 || score.Windows != 600 ||
                score.Scored != 1200 || times.Count != 600 || (c.Policy == "zero" && !score.Passed) ||
                (c.Policy == "feedback" && score.Variation.Any(v => v == 0)))
                throw new InvalidDataException(run.Error ?? $"Incomplete or ineffective mock diagnostic {c.Folder}");
            Console.WriteLine($"PASS {c.Folder}: {score.Windows} requests, {score.Steps + 1} frames, " +
                (c.Policy == "zero" ? "identical to local Z" : "four axes varied"));
            return new(c.Folder, run.Episode, score, P95(times));
        }
        finally
        {
            run.Dispose();
            run.Cleanup.GetAwaiter().GetResult();
        }
    }

    static Row Rebuild(string dir, LevelSuite suite, Case c, int seed, string model)
    {
        using var wire = File.OpenText(Path.Combine(dir, "wire.jsonl"));
        BrainExchange Next()
        {
            var x = JsonSerializer.Deserialize<BrainExchange>(wire.ReadLine() ?? "", LevelLog.Json);
            if (x == null || !double.IsFinite(x.ElapsedMs) || x.ElapsedMs < 0)
                throw new InvalidDataException("Bad exchange");
            return x;
        }
        var protocol = new BrainProtocol(model, BrainProtocol.MappingFor(c.Policy));
        var hello = Next();
        if (hello.Request != protocol.Hello) throw new InvalidDataException("Missing handshake");
        protocol.Ready(hello.Reply);
        var reset = Next();
        string episode = JsonElement.Parse(reset.Request).GetProperty("episode").GetString() ?? "";
        if (!Guid.TryParseExact(episode, "N", out _) || reset.Request != protocol.Reset(episode, seed))
            throw new InvalidDataException("Reset identity mismatch");
        BrainProtocol.ResetOk(reset.Reply, episode);
        var times = new List<double>();
        var score = LevelLog.Replay(dir, suite, suite.Cases.Single(x => x.Id == c.Id), c.Group, w =>
        {
            var x = Next();
            if (x.Request != BrainProtocol.Step(episode, w.Seq, w.Tick, w.Observation) ||
                !BrainProtocol.Action(x.Reply, episode, w.Seq, w.Tick).SequenceEqual(w.Raw) ||
                w.DecisionMs != x.ElapsedMs || (c.Policy == "zero" && w.Raw.Any(a => a != 0)))
                throw new InvalidDataException($"Wire mismatch at {w.Tick}");
            times.Add(x.ElapsedMs);
        });
        var close = Next();
        if (close.Request != BrainProtocol.Close || wire.ReadLine() != null || times.Count != 600 || score.Steps != 3600)
            throw new InvalidDataException("Incomplete session or trailing exchanges");
        BrainProtocol.Closed(close.Reply);
        return new(c.Folder, episode, score, P95(times));
    }

    static string Table(List<Row> rows)
    {
        var csv = new StringBuilder("session,episode,steps,windows,scored,passed,failed_at,reason,wire_p95_ms\n");
        foreach (var r in rows)
        {
            var s = r.Result;
            csv.Append(string.Create(InvariantCulture,
                $"{r.Folder},{r.Episode},{s.Steps},{s.Windows},{s.Scored},{s.Passed},{s.FailedAt},{s.Failure},{r.P95Ms}\n"));
        }
        return csv.ToString();
    }

    static string Page(List<Row> rows)
    {
        var html = new StringBuilder("""
            <!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>模拟数据 · FlyBrain M2</title>
            <style>body{max-width:980px;margin:6vh auto;padding:24px;font:16px system-ui;color:#153447}
            table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}td,th{padding:12px;text-align:right;border-bottom:1px solid #ccd8df}
            td:first-child,th:first-child{text-align:left}a{color:#006c70}b{color:#a04415}</style>
            <h1>外部控制诊断　<b>模拟数据</b></h1>
            <p>每个回合 30 秒。零动作逐帧对照本地 Z，反馈策略只检查四轴控制链路。Compare 共用主机输入，单列诊断。</p>
            <p>平飞失分不代表通信故障。本批没有神经推进，不计入正式任务成绩。</p>
            <table><tr><th>会话与通信记录</th><th>请求</th><th>状态帧</th><th>通信 P95 (ms)</th><th>平飞判定</th></tr>
            """);
        foreach (var r in rows)
            html.Append($"<tr><td><a href='{r.Folder}/wire.jsonl'>{r.Folder}</a></td><td>{r.Result.Windows}</td>" +
                $"<td>{r.Result.Steps + 1}</td><td>{r.P95Ms:F3}</td><td>{r.Result.Failure ?? "通过"}</td></tr>");
        return html.Append("</table><p><a href='episodes.csv'>回合表</a> · <a href='manifest.json'>运行清单</a></p></html>").ToString();
    }

    public static string Run(string root, bool chrono)
    {
        var suite = LevelSuite.Load(root);
        int seed = suite.Seeds[0];
        string dir = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-mock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        string PathOf(string name) => Path.Combine(dir, name);
        var sources = new[] { "core", "tests" }.SelectMany(d => Directory.GetFiles(Path.Combine(root, d), "*.cs"))
            .Append(Path.Combine(root,"FlyBrain.cmd")).Append(Path.Combine(root,"flybrain","mock.py")).Append(Path.Combine(root,"chrono_scene","bridge.py"))
            .ToDictionary(f => Path.GetRelativePath(root,f).Replace('\\','/'), Hash);
        var files = new Dictionary<string,string>();
        var runtime = new {
            Protocol = 1, Backend = "mock", BrainSteps = 0, suite.PhysicsHz, suite.ControlHz, Timeouts = new BrainTimeouts(),
            CloseMs = 2000, Environment.ProcessorCount, Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            Framework = Environment.Version.ToString(), OS = Environment.OSVersion.ToString(), Autopilot = false,
            Command = "FlyBrain.cmd check --backend mock" + (chrono ? " --chrono" : "")
        };
        var rows = new List<Row>();
        void Save(string status)
        {
            File.WriteAllText(PathOf("episodes.csv"), Table(rows));
            files["episodes.csv"] = Hash(PathOf("episodes.csv"));
            File.WriteAllText(PathOf("manifest.tmp"), Json(new Manifest(Format, status, chrono, LevelSuite.Sha256,
                seed, sources, files, runtime)));
            File.Move(PathOf("manifest.tmp"), PathOf("manifest.json"), true);
        }
        Save("running");
        try
        {
            File.Copy(Path.Combine(root, "docs", LevelSuite.FileName), PathOf("suite.json"));
            foreach (var c in Plan(chrono))
            {
                rows.Add(Record(root, PathOf(c.Folder), suite, c, seed));
                foreach (var file in Artifacts)
                {
                    string name = c.Folder + "/" + file;
                    files.Add(name, Hash(PathOf(name)));
                }
                Save("running");
            }
            File.WriteAllText(PathOf("summary.json"), Json(rows));
            File.WriteAllText(PathOf("index.html"), Page(rows));
            foreach (string file in Summary) files[file] = Hash(PathOf(file));
            Save("complete");
            Verify(dir);
            return dir;
        }
        catch (Exception error)
        {
            File.WriteAllText(PathOf("failure.txt"), error.Message);
            Save("incomplete");
            throw;
        }
    }

    public static void Verify(string dir)
    {
        string PathOf(string name) => Path.Combine(dir,name);
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(PathOf("manifest.json")), LevelLog.Json);
        var suite = LevelSuite.Parse(File.ReadAllBytes(PathOf("suite.json")));
        if (m == null || m.Format != Format || m.Status != "complete" || m.Suite != LevelSuite.Sha256 ||
            m.Seed != suite.Seeds[0]) throw new InvalidDataException("Not a complete mock-1 batch");
        var plan = Plan(m.Chrono);
        if (!Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(plan.Select(c => c.Folder)) ||
            m.Files.Count != Summary.Length + plan.Length * Artifacts.Length)
            throw new InvalidDataException("Incorrect session set");
        foreach (var name in plan.SelectMany(c => Artifacts.Select(a => c.Folder + "/" + a)).Concat(Summary))
            if (!m.Files.TryGetValue(name, out var hash) || Hash(PathOf(name)) != hash)
                throw new InvalidDataException($"Mock hash mismatch: {name}");
        var rows = plan.Select(c => Rebuild(PathOf(c.Folder), suite, c, m.Seed, m.Sources["flybrain/mock.py"])).ToList();
        if (rows[0].Result is not { Passed: true, Steps: 3600, Scored: 1200 } ||
            rows.Skip(1).Any(r => r.Result.Variation.Any(x => x == 0)))
            throw new InvalidDataException("Mock check lost trim or axis coverage");
        if (rows.Select(r => r.Episode).Distinct().Count() != plan.Length ||
            Json(rows) != File.ReadAllText(PathOf("summary.json")) || Table(rows) != File.ReadAllText(PathOf("episodes.csv")))
            throw new InvalidDataException("Mock results or session IDs differ");
        Console.WriteLine($"PASS mock-1: {rows.Count} sessions verified from state, windows and protocol exchanges");
    }
}
