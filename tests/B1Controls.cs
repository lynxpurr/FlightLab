using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Independent aircraft for every cell. T reuses counts, never controls or a trajectory of states.
static class B1Controls
{
    static readonly string[] Groups = ["Z", "R", "S", "T", "D"];
    static string Json<T>(T value) => JsonSerializer.Serialize(value, LevelLog.Json);
    static JsonElement Read(string dir, string name) => JsonElement.Parse(File.ReadAllBytes(Path.Combine(dir, name)),
        new JsonDocumentOptions { AllowDuplicateProperties = false });
    static string Hash(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    sealed record Row(string Engine, string Group, string Case, int Seed, LevelResult Result);
    sealed record Pair(string Engine, string Group, LevelTally Tally, int Both, int OnlyB, int OnlyControl, int Neither);
    sealed record Manifest(string Format, string Status, string Model, string Native, string Chrono,
        string Direct, int Finished, string? Summary, Dictionary<string,string>? Files);

    internal sealed class Direct
    {
        readonly double[][] weights;
        readonly double[] center, scales;
        readonly int[] indices;
        public Direct(string dir, string batch, string model)
        {
            var fit = Read(dir, "direct.json");
            var map = Read(batch, "mapping.json");
            if (fit.GetProperty("model").GetString() != model || fit.GetProperty("parameters").GetInt32() != 18)
                throw new InvalidDataException("D fit mismatch");
            weights = fit.GetProperty("weights").Deserialize<double[][]>()!;
            center = map.GetProperty("center").Deserialize<double[]>()!;
            scales = map.GetProperty("scales").Deserialize<double[]>()!;
            indices = map.GetProperty("indices").Deserialize<int[]>()!;
            if (weights.Length != 9 || weights.Any(w => w.Length != 4 || !w.All(double.IsFinite)) ||
                scales.Length != 9 || scales.Any(s => !(s > 0)) || center.Length != 9 || indices.Length != 9)
                throw new InvalidDataException("D dimensions");
        }
        public double[] Decide(double[] o)
        {
            var result = new double[4];
            for (int i = 0; i < indices.Length; i++)
            {
                double x = Math.Clamp((o[indices[i]] - center[i]) / scales[i], -1, 1);
                for (int j = 0; j < 4; j++) result[j] += x * weights[i][j];
            }
            return result;
        }
    }

    static void Fit(string root, string candidate, string output)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Missing research Python"))
        {
            UseShellExecute = false, WorkingDirectory = root,
            ArgumentList = { "-I", "-B", Path.Combine(root, "flybrain", "direct_b1.py"), Path.GetFullPath(candidate), output }
        };
        info.Environment["OPENBLAS_NUM_THREADS"] = "1";
        using var job = Process.Start(info) ?? throw new IOException("Failed to start D fit");
        job.WaitForExit();
        if (job.ExitCode != 0) throw new InvalidDataException("D fit failed");
    }

    static Dictionary<string,List<int[]>> LoadCounts(string batch, out int matches)
    {
        var result = new Dictionary<string,List<int[]>>();
        var equal = new Dictionary<string,int>();
        foreach (string line in File.ReadLines(Path.Combine(batch, "wire.jsonl")))
        {
            var reply = JsonElement.Parse(JsonSerializer.Deserialize<BrainExchange>(line, LevelLog.Json)!.Reply);
            if (reply.GetProperty("type").GetString() != "action") continue;
            string id = reply.GetProperty("episode").GetString()!;
            if (!result.TryGetValue(id, out var list)) result.Add(id, list = []);
            if (reply.GetProperty("seq").GetInt32() != list.Count) throw new InvalidDataException("Missing T source window");
            int[] counts = reply.GetProperty("counts").Deserialize<int[]>()!;
            list.Add(counts);
            if (counts.Select(x => x * 20).SequenceEqual(reply.GetProperty("rates").Deserialize<int[]>()!))
                equal[id] = equal.GetValueOrDefault(id) + 1;
        }
        // The source batch and the episode-to-key mapping were independently reconstructed first.
        var rows = Read(batch, "summary.json").GetProperty("Rows").EnumerateArray().ToArray();
        matches = rows.Where(r => r.GetProperty("Key").GetString()!.StartsWith("public-") &&
            !r.GetProperty("Key").GetString()!.StartsWith("public-trim-"))
            .Sum(r => equal.GetValueOrDefault(r.GetProperty("Episode").GetString()!));
        return rows
            .ToDictionary(r => r.GetProperty("Key").GetString()!, r => result[r.GetProperty("Episode").GetString()!]);
    }

    static void Record(string dir, LevelSuite suite, Dynamics physics, LevelCase c, string group, Func<double[],int,double[]> action)
    {
        Directory.CreateDirectory(dir);
        if (group is "Z" or "R")
        {
            LevelLog.Record(dir, suite, physics, c, Enum.Parse<LevelGroup>(group), [], []);
            return;
        }
        using var state = File.CreateText(Path.Combine(dir, "state.csv"));
        using var windows = File.CreateText(Path.Combine(dir, "windows.jsonl"));
        var f = suite.Start(c);
        physics.Bind(f);
        Controls held = default;
        LevelBaseline.CheckState(f, 0, held);
        state.WriteLine(LevelLog.Header);
        state.WriteLine(LevelLog.State(0, f, group, suite.Errors(suite.Observe(f))));
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                int seq = k / suite.ControlTicks;
                var obs = suite.Observe(f).Values();
                long start = Stopwatch.GetTimestamp();
                var u = action(obs, seq);
                float Limit(int i) => (float)Math.Clamp(u[i], -1, 1);
                held = new(Limit(0), Limit(1), Limit(2), Limit(3), false);
                windows.WriteLine(Json(new LevelWindow(seq, k, obs, u, held, Stopwatch.GetElapsedTime(start).TotalMilliseconds, 0)));
            }
            float wind = c.WindAt(k);
            f.Wind = new(wind, 0, 0);
            physics.Step(f, held);
            LevelBaseline.CheckState(f, wind, held);
            state.WriteLine(LevelLog.State(k + 1, f, group, suite.Errors(suite.Observe(f))));
            if (LevelBaseline.Interruption(f) != null) break;
        }
    }

    static double[] Baseline(string group, double[] o, int seq) =>
        LevelBaseline.Decide(Enum.Parse<LevelGroup>(group),
            new(o[0], o[1], o[2], o[3], o[4], o[5], o[6], o[7], o[8], o[9], o[10], o[11]), seq, seq * 6).Raw;

    public static void Run(string root, string native, string chrono, string? candidate, string? replay = null)
    {
        bool verify = replay != null;
        string dir = replay ?? Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-controls-{Guid.NewGuid():N}");
        var suite = LevelSuite.Load(root);
        var spec = new B1Profile(native);
        string model = spec.Protocol.Model;
        if (!TrainedBatch.Verify(native, null, model) || !TrainedBatch.Verify(chrono) ||
            Read(chrono, "manifest.json").GetProperty("Phase").GetString() != "chrono" ||
            new B1Profile(chrono).Protocol != spec.Protocol)
            throw new InvalidDataException("Same frozen passing candidate required on both engines");
        Console.WriteLine(dir);
        var rows = new List<Row>();
        var pairs = new List<Pair>();
        var traces = new List<object>();
        var files = new Dictionary<string,string>();
        var links = new List<string>();
        if (!verify) Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "manifest.json");
        string direct = Path.Combine(dir, "direct.json");
        string summary = Path.Combine(dir, "summary.json");
        string nHash = Hash(Path.Combine(native, "manifest.json")), cHash = Hash(Path.Combine(chrono, "manifest.json"));
        void Mark(string status)
        {
            var m = new Manifest("FLY-001/B1-controls-1", status, model, nHash, cHash, File.Exists(direct) ? Hash(direct) : "",
                rows.Count, status == "complete" ? Hash(summary) : null, status == "complete" ? files : null);
            if (verify)
            {
                if (File.ReadAllText(path) != Json(m)) throw new InvalidDataException("B1 control manifest mismatch");
                return;
            }
            File.WriteAllText(path + ".tmp", Json(m));
            File.Move(path + ".tmp", path, true);
        }
        try
        {
            if (!verify)
            {
                Mark("running");
                File.Copy(Path.Combine(native, "suite.json"), Path.Combine(dir, "suite.json"));
                Fit(root, candidate!, direct);
            }
            files.Add("suite.json", Hash(Path.Combine(dir, "suite.json")));
            if (files["suite.json"] != LevelSuite.Sha256.ToLowerInvariant()) throw new InvalidDataException("Control suite drift");
            var d = new Direct(dir, native, model);
            using var physics = verify ? null : new Dynamics(root);
            foreach (var (engine, batch) in new[] { (Solver.Native, native), (Solver.Chrono, chrono) })
            {
                string name = engine.ToString();
                physics?.Select(engine);
                var counts = LoadCounts(batch, out var matches);
                links.Add($"{name} 的正式扰动中，{matches} / 19200 个窗口的全部 18 个下游计数与各自输入脉冲数相等。");
                foreach (var c in suite.Cases)
                foreach (int seed in suite.Seeds)
                {
                    string key = $"public-{c.Id}-{seed}";
                    var source = counts[key];
                    if (source.Count != 600) throw new InvalidDataException($"Incomplete T pair {key}");
                    var b = LevelLog.Replay(Path.Combine(batch, key), suite, c, "B", null, 500);
                    rows.Add(new(name, "B", c.Id, seed, b));
                    traces.Add(Trace(Path.Combine(batch, key)));
                    foreach (var group in Groups)
                    {
                        string folder = Path.Combine(dir, $"{name}-{group}-{c.Id}-{seed}");
                        double[] Decide(double[] obs, int seq) => group switch
                        {
                            "S" => spec.Decode(new int[18]),
                            "T" => spec.Decode(source[(seq + 300) % 600]),
                            "D" => d.Decide(obs),
                            _ => Baseline(group, obs, seq)
                        };
                        if (physics != null) Record(folder, suite, physics, c, group, Decide);
                        var result = LevelLog.Replay(folder, suite, c, group, w =>
                        {
                            if (!Decide(w.Observation, w.Seq).SequenceEqual(w.Raw))
                                throw new InvalidDataException($"Wrong control action {folder} at {w.Seq}");
                        });
                        rows.Add(new(name, group, c.Id, seed, result));
                        traces.Add(Trace(folder));
                        foreach (string file in new[] { "state.csv", "windows.jsonl" })
                            files.Add(Path.GetFileName(folder) + "/" + file, Hash(Path.Combine(folder, file)));
                    }
                    if (!verify) Mark("running");
                }
                var matrix = rows.Where(r => r.Engine == name).ToDictionary(r => (r.Group, r.Case, r.Seed));
                foreach (var group in Groups.Prepend("B"))
                {
                    var all = rows.Where(r => r.Engine == name && r.Group == group).ToArray();
                    var tally = LevelTally.Count(suite, all.Select(r => (r.Case, r.Seed, r.Result.Passed)));
                    int[] cells = new int[4];
                    foreach (var r in all.Where(r => !suite.Diagnostic(r.Case)))
                    {
                        bool first = matrix[("B", r.Case, r.Seed)].Result.Passed;
                        cells[(first ? 0 : 2) + (r.Result.Passed ? 0 : 1)]++;
                    }
                    pairs.Add(new(name, group, tally, cells[0], cells[1], cells[2], cells[3]));
                    Console.WriteLine($"{name} {group} {tally.Passed}/32 trim {tally.TrimPassed}/4 · {string.Join('/', cells)}");
                }
            }
            Save(dir, pairs, rows, traces, links, verify);
            foreach (string file in new[] { "episodes.csv", "index.html" }) files.Add(file, Hash(Path.Combine(dir, file)));
            Mark("complete");
        }
        catch
        {
            if (!verify) Mark("incomplete");
            throw;
        }
    }

    static object Trace(string dir)
    {
        // Tick 0 plus one sample per quarter second. The scorer still uses all 3,600 steps.
        var data = File.ReadLines(Path.Combine(dir, "state.csv")).Skip(1).Where((_, i) => i % 30 == 0)
            .Select(line => line.Split(',').TakeLast(4).Select(s => Math.Round(double.Parse(s,
                System.Globalization.CultureInfo.InvariantCulture), 5)).ToArray()).ToArray();
        return data;
    }

    static string Panel(List<Row> rows, List<object> traces)
    {
        var data = rows.Select((r, i) => new { r.Engine, r.Group, r.Case, r.Seed, r.Result.Rmse,
            r.Result.Variation, r.Result.SettledAt, Series = traces[i] });
        return $$$"""
        <style>
        .panel{background:#152e43;border:1px solid #355066;padding:18px;border-radius:12px;max-width:1030px}
        select,button{font:inherit;color:#f2f7fa;background:#203f57;border:1px solid #49627a;border-radius:6px;padding:6px}
        .legend{display:flex;flex-wrap:wrap;gap:16px;margin:12px 0}
        #plot{width:100%;max-height:360px;display:block}#plot text{font:14px system-ui;fill:#b8cfdf}
        .table{overflow:auto}.muted{color:#b8cfdf;font-size:14px}
        </style>
        <div class="panel"><b>同初态轨迹</b>　
        <select id="engine" aria-label="求解器"></select>
        <select id="scene" aria-label="初态"></select>
        <select id="seed" aria-label="种子"></select>
        <select id="axis" aria-label="误差"><option>高度 m</option><option>空速 m/s</option><option>航向 °</option><option>横滚 °</option></select>
        <div id="legend" class="legend"></div>
        <svg id="plot" viewBox="0 0 900 285" role="img" aria-label="误差随仿真时间的变化"></svg>
        <p class="muted">横轴为仿真秒数。阴影标出计分末窗，虚线为均方根误差阈值。曲线每 0.25 秒取一点，计分使用每一步。取消勾选可放大其余曲线。</p>
        <div class="table"><table><thead><tr><th>组别</th><th>末窗误差</th><th>持续达标 s</th><th>俯仰变化</th>
        <th>滚转变化</th><th>偏航变化</th><th>推力变化</th></tr></thead><tbody id="metrics"></tbody></table></div>
        <p class="muted">各轴变化为整段相邻动作差绝对值之和，值越大说明动作调整越多。持续达标按四项瞬时误差计算。</p></div>
        <script>
        const rows={{{Json(data)}}};
        const el=id=>document.getElementById(id);
        for(const [id,key] of [['engine','Engine'],['scene','Case'],['seed','Seed']]){
          for(const value of new Set(rows.map(r=>r[key])))el(id).add(new Option(value,value));
          el(id).onchange=draw;
        }
        el('scene').value='high';
        el('axis').onchange=draw;
        const colors={Z:'#a3b5d8',S:'#e4b8ee',R:'#bfc7b5',D:'#70c5ff',T:'#ffb057',B:'#60e4bb'};
        const names={B:'全脑读出',Z:'零输入',S:'静默',T:'错时',D:'直接映射',R:'规则'};
        for(const g of ['B','T','Z','D','S','R']){
          el('legend').insertAdjacentHTML('beforeend','<label style="color:'+colors[g]+'"><input type="checkbox" id="show'+g+'">'+g+' '+names[g]+'</label>');
          el('show'+g).checked='BTZD'.includes(g);
          el('show'+g).onchange=draw;
        }
        function draw(){
          const k=el('axis').selectedIndex, limit=[5,2,3,3][k];
          const selected=rows.filter(r=>r.Engine===el('engine').value && r.Case===el('scene').value &&
            r.Seed===Number(el('seed').value) && el('show'+r.Group).checked);
          const peak=Math.max(.0001,...selected.flatMap(r=>r.Series.map(p=>Math.abs(p[k]))));
          const max=peak*1.12, y=v=>128-112*v/max;
          let svg='<rect x="600" width="264" y="16" height="224" fill="#233e51"/>';
          for(let i=0;i<=6;i++){
            const x=72+132*i;
            svg+='<path d="M'+x+',16v224" stroke="#3c5367"/><text x="'+x+'" y="267" text-anchor="middle">'+5*i+' s</text>';
          }
          for(const v of [-max,-max/2,0,max/2,max]){
            svg+='<path d="M72,'+y(v)+'h792" stroke="'+(v?'#3c5367':'#8298a9')+'"/><text x="63" y="'+(y(v)+5)+'" text-anchor="end">'+Number(v.toPrecision(3))+'</text>';
          }
          if(limit<max)for(const m of [-limit,limit])svg+='<path d="M600,'+y(m)+'h264" stroke="#c49a6c" stroke-dasharray="6,5"/>';
          for(const g of Object.keys(colors)){
            const r=selected.find(r=>r.Group===g);
            if(!r)continue;
            const points=r.Series.map((p,i)=>(72+6.6*i)+','+y(p[k])).join(' ');
            svg+='<polyline points="'+points+'" fill="none" stroke="'+colors[g]+'" stroke-width="2.3"/>';
          }
          el('plot').innerHTML=svg;
          el('metrics').innerHTML=selected.map(r=>'<tr><td style="color:'+colors[r.Group]+'">'+r.Group+'</td><td>'+
            (r.Rmse?Object.values(r.Rmse)[k].toFixed(4):'—')+'</td><td>'+(r.SettledAt==null?'—':(r.SettledAt/120).toFixed(2))+
            '</td>'+r.Variation.map(v=>'<td>'+v.toFixed(3)+'</td>').join('')+'</tr>').join('');
        }
        draw();
        </script>
        """;
    }

    static void Save(string dir, List<Pair> pairs, List<Row> rows, List<object> traces, List<string> links, bool verify)
    {
        var html = new StringBuilder("<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width, initial-scale=1'><title>B1 平飞对照</title>" +
            "<style>body{font:16px system-ui;background:#0e2334;color:#edf4fa;margin:4%}a{color:#81dbef}" +
            "td,th{padding:7px;text-align:right;border-bottom:1px solid #345}th{color:#72ecc1}</style>" +
            "<h2>B1 平飞对照 · level-v1</h2><p>B 全脑读出　Z 零操纵　R 规则驾驶　S 读出静默　T 计数移位 15 秒　D 直接映射</p>" +
            "<p>每个引擎独立闭环。配对统计仅含 32 个扰动回合，配平单列。T 按原 B 轨迹离线回放。未测试随机重连。</p>" +
            Panel(rows, traces) + "<h3>按初态与种子配对</h3><p>" + string.Join(" ", links) + "</p>" +
            "<table><tr><th>求解器</th><th>组别</th><th>扰动通过</th><th>配平通过</th><th>双成功</th><th>仅 B 成功</th>" +
            "<th>仅对照成功</th><th>双失败</th></tr>");
        foreach (var p in pairs)
            html.Append($"<tr><td>{p.Engine}</td><td>{p.Group}</td><td>{p.Tally.Passed}/32</td><td>{p.Tally.TrimPassed}/4</td>" +
                $"<td>{p.Both}</td><td>{p.OnlyB}</td><td>{p.OnlyControl}</td><td>{p.Neither}</td></tr>");
        html.Append("</table><p><a href='summary.json'>完整指标</a> · <a href='episodes.csv'>逐回合 CSV</a></p>" +
            "<h3>末 10 秒均方根误差</h3><table><tr><th>求解器</th><th>组别</th><th>初态</th><th>种子</th><th>判定</th>" +
            "<th>高度 m</th><th>空速 m/s</th><th>航向 °</th><th>横滚 °</th></tr>");
        var csv = new StringBuilder("engine,group,case,seed,passed,steps,failure,failed_at,height_m,speed_mps,heading_deg,bank_deg\n");
        foreach (var r in rows)
        {
            var e = r.Result;
            var a = e.Rmse;
            csv.Append(FormattableString.Invariant($"{r.Engine},{r.Group},{r.Case},{r.Seed},{e.Passed},{e.Steps},{e.Failure},{e.FailedAt},{a?.HeightM},{a?.AirspeedMps},{a?.HeadingDeg},{a?.BankDeg}\n"));
            html.Append($"<tr><td>{r.Engine}</td><td>{r.Group}</td><td>{r.Case}</td><td>{r.Seed}</td><td>{e.Failure ?? "通过"}</td>");
            html.Append(FormattableString.Invariant($"<td>{a?.HeightM:F3}</td><td>{a?.AirspeedMps:F3}</td><td>{a?.HeadingDeg:F3}</td><td>{a?.BankDeg:F3}</td></tr>"));
        }
        void Output(string name, string text)
        {
            string file = Path.Combine(dir, name);
            if (!verify) File.WriteAllText(file, text);
            else if (File.ReadAllText(file) != text) throw new InvalidDataException("Control report mismatch " + name);
        }
        Output("index.html", html.Append("</table>").ToString());
        Output("episodes.csv", csv.ToString());
        Output("summary.json", Json(new { Pairs = pairs, Rows = rows, Agreement = links }));
    }
}
