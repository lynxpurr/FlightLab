using FlightLab;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static class TrainedBatch
{
    const string Format = "FLY-001/B1-1";
    sealed record Item(string Split, LearningCase Trial)
    {
        public string Key => $"{Split}-{Trial.Case.Id}-{Trial.Seed}";
    }
    sealed record Row(string Key, string Episode, LevelResult Result, int Spikes, int Nonzero, int[] Silent,
        int[] Clipped, double P99Ms);
    static string Json<T>(T value) => JsonSerializer.Serialize(value, LevelLog.Json);
    static string Hash(string name)
    {
        using var stream = File.OpenRead(name);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    static Item[] Plan(TrainPlan p, LevelSuite suite, string phase)
    {
        if (phase == "validation") return p.Validation.Select(x => new Item("validation", x)).ToArray();
        return (phase == "native" ? p.Holdout : []).Select(x => new Item("holdout", x)).Concat(
            from c in suite.Cases from seed in suite.Seeds select new Item("public", new(seed, c))).ToArray();
    }

    static string Output(string root, string tag)
    {
        string dir = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-b1-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        return dir;
    }

    sealed class Stats
    {
        readonly int[] silent = new int[18], clipped = new int[4];
        readonly List<double> ms = [];
        int spikes, moving, touched;
        public void Add(LevelWindow w, BrainReadout b)
        {
            if (w.Seq != ms.Count || w.BrainSteps != 500 || b.Touched < touched)
                throw new InvalidDataException("B1 sequence or continuity");
            touched = b.Touched;
            ms.Add(w.DecisionMs);
            spikes += b.Spikes;
            if (w.Applied != default) moving++;
            for (int i = 0; i < 18; i++) if (b.Counts[i] == 0) silent[i]++;
            for (int i = 0; i < 4; i++) if (Math.Abs(w.Raw[i]) > 1) clipped[i]++;
        }
        public Row Finish(string key, string episode, LevelResult result) =>
            new(key, episode, result, spikes, moving, silent, clipped,
                ms.Order().ElementAt((int)Math.Ceiling(ms.Count * .99) - 1));
    }

    static Row Fly(string dir, LevelSuite suite, Item item, FlyBrainClient brain, Dynamics physics)
    {
        Directory.CreateDirectory(dir);
        using var state = File.CreateText(Path.Combine(dir, "state.csv"));
        using var windows = File.CreateText(Path.Combine(dir, "windows.jsonl"));
        string episode = Guid.NewGuid().ToString("N");
        var c = item.Trial.Case;
        var f = item.Split == "public" ? suite.Start(c) : suite.InitialState(c);
        physics.Bind(f);
        var judge = new LevelEvaluation(suite);
        var stats = new Stats();
        Controls held = default;
        LevelBaseline.CheckState(f, 0, held);
        brain.Reset(episode, item.Trial.Seed);
        state.WriteLine(LevelLog.Header);
        state.WriteLine(LevelLog.State(0, f, "B", suite.Errors(suite.Observe(f))));
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                var w = brain.Decide(suite.Observe(f), k / suite.ControlTicks, k);
                if (!judge.Decide(k, w.Applied)) throw new InvalidDataException("B1 action clock");
                held = w.Applied;
                stats.Add(w, brain.Latest!);
                windows.WriteLine(Json(w));
            }
            float wind = c.WindAt(k);
            f.Wind = new(wind, 0, 0);
            physics.Step(f, held);
            LevelBaseline.CheckState(f, wind, held);
            var stop = LevelBaseline.Interruption(f);
            var e = suite.Errors(suite.Observe(f));
            judge.Commit(k + 1, e, held, stop);
            state.WriteLine(LevelLog.State(k + 1, f, "B", e));
            if (stop != null) break;
        }
        var row = stats.Finish(item.Key, episode, judge.Finish());
        var r = row.Result;
        Console.WriteLine($"{item.Key} {r.Failure ?? "pass"} {r.Steps}  rmse {r.Rmse?.HeightM:F2} {r.Rmse?.AirspeedMps:F2} {r.Rmse?.HeadingDeg:F2} {r.Rmse?.BankDeg:F2}  spikes {row.Spikes}");
        return row;
    }
    sealed record Manifest(string Version, string Phase, string Model, string Status, int Finished,
        string Cpu, string Runtime, Dictionary<string,string> Sources, Dictionary<string,string> Files);

    static void CheckTraining(string root, string folder, JsonElement model)
    {
        void Check(string key, string baseDir, string suffix = "")
        {
            foreach (var part in model.GetProperty(key).EnumerateObject())
            {
                string name = suffix.Length == 0 ? part.Name : part.Name.ToLowerInvariant() + suffix;
                if (Path.IsPathRooted(name) || name.Contains("..") ||
                    Hash(Path.Combine(baseDir, name)) != part.Value.GetString())
                    throw new InvalidDataException("Changed training evidence " + name);
            }
        }
        Check("teacher_source", root);
        Check("sources", Path.Combine(root, "flybrain"));
        Check("teacher", folder);
        Check("split_hashes", folder, "-plan.json");
        Check("evidence", Path.Combine(folder, "features"));
    }

    static (B1Profile Spec, LevelSuite Suite, Item[] Items) Read(string dir, string phase)
    {
        if (phase is not ("native" or "chrono" or "validation")) throw new InvalidDataException("Invalid B1 phase");
        var spec = new B1Profile(dir);
        var suite = LevelSuite.Parse(File.ReadAllBytes(Path.Combine(dir, "suite.json")));
        var p = TrainPlan.Read(Path.Combine(dir, TrainPlan.FileName), suite);
        var model = JsonElement.Parse(File.ReadAllBytes(Path.Combine(dir, "model.json")));
        if (model.GetProperty("suite").GetString() != LevelSuite.Sha256.ToLowerInvariant() ||
            model.GetProperty("plan").GetString() != TrainPlan.Fingerprint.ToLowerInvariant() ||
            spec.Decode(new int[18]).Any(x => x != 0))
            throw new InvalidDataException("B1 plan, suite or zero-response check failed");
        return (spec, suite, Plan(p, suite, phase));
    }

    static Dictionary<string,string> Digests(string dir, Item[] items)
    {
        var paths = B1Profile.Files.Concat([TrainPlan.FileName, "suite.json", "wire.jsonl", "summary.json", "episodes.csv", "index.html"])
            .Concat(items.SelectMany(x => new[] { x.Key + "/state.csv", x.Key + "/windows.jsonl" }));
        return paths.ToDictionary(x => x, x => Hash(Path.Combine(dir, x)));
    }

    public static void Run(string root, string candidate, string phase, string? native = null)
    {
        candidate = Path.GetFullPath(candidate);
        var (spec, suite, items) = Read(candidate, phase);
        CheckTraining(root, candidate, JsonElement.Parse(File.ReadAllBytes(Path.Combine(candidate, "model.json"))));
        if (phase == "chrono" && (native == null || !Verify(native, null, spec.Protocol.Model)))
            throw new InvalidDataException("Native must pass first with the same B1");
        string dir = Output(root, phase);
        foreach (var name in B1Profile.Files.Concat([TrainPlan.FileName, "suite.json"]))
            File.Copy(Path.Combine(candidate, name), Path.Combine(dir, name));
        string[] sources = ["core/Dynamics.cs", "core/B1Profile.cs", "core/FlyBrainClient.cs", "tests/TrainedBatch.cs",
            "tests/LevelLog.cs", "core/LevelEvaluation.cs", "core/LevelSuite.cs", "core/Flight.cs", "flybrain/b1.py"];
        var fingerprints = sources.ToDictionary(name => name, name => Hash(Path.Combine(root, name)));
        var rows = new List<Row>();
        void Mark(string status)
        {
            var m = new Manifest(Format, phase, spec.Protocol.Model, status, rows.Count,
                Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown", Environment.Version.ToString(),
                fingerprints, status == "complete" ? Digests(dir, items) : []);
            string path = Path.Combine(dir, "manifest.json");
            File.WriteAllText(path + ".tmp", Json(m));
            File.Move(path + ".tmp", path, true);
        }
        Mark("running");
        try
        {
            using (var physics = new Dynamics(root))
            using (var log = File.CreateText(Path.Combine(dir, "wire.jsonl")))
            using (var brain = new FlyBrainClient(root, "b1", "", new(), x => log.WriteLine(Json(x)), CancellationToken.None, spec))
            {
                physics.Select(phase == "chrono" ? Solver.Chrono : Solver.Native);
                foreach (var item in items)
                {
                    rows.Add(Fly(Path.Combine(dir, item.Key), suite, item, brain, physics));
                    log.Flush();
                    Mark("running");
                }
                brain.Close();
            }
            Report(dir, phase, spec, suite, items, rows, false);
            Mark("complete");
            Verify(dir);
        }
        catch
        {
            Mark("incomplete");
            throw;
        }
    }

    static bool Report(string dir, string phase, B1Profile spec, LevelSuite suite, Item[] items, List<Row> rows, bool verify)
    {
        var pairs = items.Zip(rows).ToArray();
        var independent = pairs.Where(p => p.First.Split != "public").ToArray();
        int passed = independent.Count(p => p.Second.Result.Passed);
        var tally = phase == "validation" ? null : LevelTally.Count(suite, pairs.Where(p => p.First.Split == "public")
            .Select(p => (p.First.Trial.Case.Id, p.First.Trial.Seed, p.Second.Result.Passed)));
        string title = $"B1 · {phase} · " + (tally == null ? "" :
            $"level-v1 {tally.Passed}/32 · trim {tally.TrimPassed}/4") +
            (independent.Length == 0 ? "" : $" · {(tally == null ? "validation" : "holdout")} {passed}/{independent.Length}");
        var csv = new StringBuilder("key,episode,steps,windows,passed,failure,height_m,speed_mps,heading_deg,bank_deg,spikes,nonzero,p99_ms\n");
        var html = new StringBuilder("<!doctype html><meta charset=utf-8><title>" + title + "</title>" +
            "<style>body{font:16px system-ui;background:#0e2334;color:#edf4fa;margin:4%}a{color:#81dbef}" +
            "td,th{padding:7px;text-align:right;border-bottom:1px solid #345}td:first-child{text-align:left}" +
            ".bad{color:#ffa470}svg{vertical-align:middle}</style><h2>" + title + "</h2><code>" +
            spec.Protocol.Model + "</code><p>末 10 秒均方根误差 · 折线为全程高度误差 ±80 m · 延迟为单回合通信往返。" +
            "本表只评价平飞。连接结构贡献和持续实时性能另测。</p><p><a href='summary.json'>完整指标</a> · " +
            "<a href='episodes.csv'>CSV</a> · <a href='manifest.json'>批次清单</a> · FlyBrain.cmd verify --run &lt;批次目录&gt; [--recompute]</p>" +
            "<table><tr><th>回合</th><th>判定</th><th>高度 m</th><th>空速 m/s</th><th>航向 °</th><th>横滚 °</th>" +
            "<th>高度曲线</th><th>非零窗</th><th>放电数</th><th>P99 ms</th></tr>");
        foreach (var r in rows)
        {
            var e = r.Result;
            var a = e.Rmse;
            csv.Append(FormattableString.Invariant($"{r.Key},{r.Episode},{e.Steps},{e.Windows},{e.Passed},{e.Failure},{a?.HeightM},{a?.AirspeedMps},{a?.HeadingDeg},{a?.BankDeg},{r.Spikes},{r.Nonzero},{r.P99Ms}\n"));
            var points = File.ReadLines(Path.Combine(dir, r.Key, "state.csv")).Skip(1).Where((_, i) => i % 30 == 0)
                .Select((s,i) => FormattableString.Invariant($"{i},{20 - double.Parse(s.Split(',')[^4], CultureInfo.InvariantCulture)/4:F2}"));
            html.Append($"<tr><td><a href='{r.Key}/state.csv'>{r.Key}</a></td><td class='{(e.Passed ? "" : "bad")}'>{e.Failure ?? "通过"}</td>");
            html.Append(FormattableString.Invariant($"<td>{a?.HeightM:F2}</td><td>{a?.AirspeedMps:F2}</td><td>{a?.HeadingDeg:F2}</td><td>{a?.BankDeg:F2}</td>"));
            html.Append($"<td><svg width='121' height='40'><path d='M0,20H120' stroke='#576874'/><polyline points='{string.Join(' ', points)}' fill='none' stroke='#72ecc1'/></svg></td>");
            html.Append(FormattableString.Invariant($"<td><a href='{r.Key}/windows.jsonl'>{r.Nonzero}/{e.Windows}</a></td><td>{r.Spikes}</td><td>{r.P99Ms:F2}</td></tr>"));
        }
        void Save(string name, string value)
        {
            var path = Path.Combine(dir, name);
            if (!verify) File.WriteAllText(path, value);
            else if (File.ReadAllText(path) != value) throw new InvalidDataException("B1 report mismatch " + name);
        }
        Save("episodes.csv", csv.ToString());
        Save("index.html", html.Append("</table>").ToString());
        Save("summary.json", Json(new { phase, spec.Protocol.Model, Tally = tally, IndependentPassed = passed, Rows = rows }));
        if (verify) Console.WriteLine($"Verified {title}");
        return tally?.MeetsTarget ?? passed == independent.Length;
    }

    public static bool Verify(string dir, string? root = null, string? requiredNative = null)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")), LevelLog.Json)
            ?? throw new InvalidDataException("Missing B1 manifest");
        var (spec, suite, items) = Read(dir, manifest.Phase);
        if (manifest.Version != Format || manifest.Status != "complete" || manifest.Finished != items.Length ||
            manifest.Model != spec.Protocol.Model || Json(manifest.Files) != Json(Digests(dir, items)) ||
            requiredNative != null && (manifest.Phase != "native" || requiredNative != manifest.Model))
            throw new InvalidDataException("Incomplete or changed B1 batch");
        using var wire = File.OpenText(Path.Combine(dir, "wire.jsonl"));
        BrainExchange Next()
        {
            var x = JsonSerializer.Deserialize<BrainExchange>(wire.ReadLine() ?? "", LevelLog.Json);
            if (x == null || !double.IsFinite(x.ElapsedMs) || x.ElapsedMs < 0)
                throw new InvalidDataException("Invalid B1 exchange");
            return x;
        }
        var hello = Next();
        if (hello.Request != spec.Protocol.Hello) throw new InvalidDataException("Missing B1 handshake");
        spec.Protocol.Ready(hello.Reply);
        using var worker = root == null ? null : new FlyBrainClient(root, "b1", "", new(), null, CancellationToken.None, spec);
        var episodes = new HashSet<string>();
        var rows = new List<Row>();
        foreach (var item in items)
        {
            var reset = Next();
            string episode = JsonElement.Parse(reset.Request).GetProperty("episode").GetString() ?? "";
            if (!Guid.TryParseExact(episode, "N", out _) || !episodes.Add(episode) ||
                reset.Request != spec.Protocol.Reset(episode, item.Trial.Seed))
                throw new InvalidDataException("Invalid B1 reset");
            BrainProtocol.ResetOk(reset.Reply, episode);
            worker?.Reset(episode, item.Trial.Seed);
            var stats = new Stats();
            var score = LevelLog.Replay(Path.Combine(dir, item.Key), suite, item.Trial.Case, "B", w =>
            {
                var x = Next();
                var o = w.Observation;
                if (x.Request != BrainProtocol.Step(episode, w.Seq, w.Tick, o) || w.DecisionMs != x.ElapsedMs)
                    throw new InvalidDataException("B1 observation or clock mismatch");
                var u = BrainProtocol.Action(x.Reply, episode, w.Seq, w.Tick);
                var b = spec.Verify(x.Reply, w.Seq, u, out var raw);
                if (!raw.SequenceEqual(w.Raw)) throw new InvalidDataException("B1 action mismatch");
                stats.Add(w, b);
                if (worker == null) return;
                var frame = new LevelObservation(o[0], o[1], o[2], o[3], o[4], o[5], o[6], o[7], o[8], o[9], o[10], o[11]);
                if (!worker.Decide(frame, w.Seq, w.Tick).Raw.SequenceEqual(raw) || Json(worker.Latest) != Json(b))
                    throw new InvalidDataException($"B1 replay diverged at {item.Key} tick {w.Tick}");
            }, 500, item.Split != "public");
            rows.Add(stats.Finish(item.Key, episode, score));
        }
        var close = Next();
        if (close.Request != BrainProtocol.Close || wire.ReadLine() != null)
            throw new InvalidDataException("B1 wire length mismatch");
        BrainProtocol.Closed(close.Reply);
        worker?.Close();
        return Report(dir, manifest.Phase, spec, suite, items, rows, true);
    }
}
