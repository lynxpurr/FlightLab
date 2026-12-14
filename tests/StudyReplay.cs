using FlightLab;
using System.Text;
using System.Text.Json;

static partial class FlightStudy
{
    static Dictionary<string,string> Digests(string dir, string mode, Entry[] entries)
    {
        var files = new List<string> { "suite.json", FeedbackPlan.FileName, "schedule.json", "wire.jsonl",
            "model.json", "mapping.json", "summary.json", "episodes.csv" };
        if (mode != "A") files.AddRange(["weights.json", "frozen.json"]);
        if (mode == "feedback") files.Add("direct.json");
        foreach (var e in entries)
        {
            files.Add(e.Key + "/state.csv");
            files.Add(e.Key + "/windows.jsonl");
            if (e.Shock != null) files.Add(e.Key + "/before.csv");
        }
        return files.ToDictionary(x => x, x => Hash(Path.Combine(dir, x)));
    }

    static int? Recovery(string dir, Entry e, LevelSuite suite)
    {
        if (e.Shock is not { } shock) return null;
        var f = suite.Start(e.Initial);
        string before = File.ReadAllText(Path.Combine(dir, "before.csv"));
        LevelLog.Restore(before, f);
        LevelBaseline.CheckState(f, 0, f.Input);
        string Frame() => LevelLog.State(shock.Tick, f, e.Group, suite.Errors(suite.Observe(f)));
        if (before != Frame()) throw new InvalidDataException("Corrupt pre-event frame");
        shock.Apply(f);
        if (e.Engine == Solver.Native) f.Travel = default;
        var lines = File.ReadLines(Path.Combine(dir, "state.csv")).Skip(shock.Tick + 1);
        if (Frame() != lines.First()) throw new InvalidDataException("Event timing or state mismatch");
        int? settled = null;
        int ticks = 0;
        foreach (var line in lines)
        {
            LevelLog.Restore(line, f);
            var v = suite.Errors(suite.Observe(f));
            if (v.Map(Math.Abs).Excess(suite.FinalLimit) == null) settled ??= ticks;
            else settled = null;
            ticks++;
        }
        return settled;
    }

    public static void Verify(string dir, string? generating = null)
    {
        string FileIn(string file) => Path.Combine(dir, file);
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(FileIn("manifest.json")), LevelLog.Json)!;
        string mode = manifest.Mode;
        var suite = LevelSuite.Parse(File.ReadAllBytes(FileIn("suite.json")));
        var plan = FeedbackPlan.Read(FileIn(FeedbackPlan.FileName));
        var entries = Entries(mode, plan, suite).ToArray();
        CheckProfile(mode, dir, plan, out var profile, out var protocol, out var seed);
        if (manifest.Version != Format || manifest.Model != protocol.Model || manifest.Mapping != protocol.Mapping ||
            manifest.Network != seed || manifest.Finished != entries.Length || File.ReadAllText(FileIn("schedule.json")) != Json(entries) ||
            (generating != null ? mode != generating || manifest.Status != "running" :
                manifest.Status != "complete" || Json(manifest.Files) != Json(Digests(dir, mode, entries))))
            throw new InvalidDataException("Study incomplete or changed");
        using var wire = File.OpenText(FileIn("wire.jsonl"));
        BrainExchange Next()
        {
            var x = JsonSerializer.Deserialize<BrainExchange>(wire.ReadLine() ?? "", LevelLog.Json);
            if (x == null || !double.IsFinite(x.ElapsedMs) || x.ElapsedMs < 0)
                throw new InvalidDataException("Invalid wire exchange");
            return x;
        }
        var hello = Next();
        if (hello.Request != protocol.Hello) throw new InvalidDataException("Study handshake");
        protocol.Ready(hello.Reply);
        var rows = new List<Row>();
        var tape = new List<double[]>();
        var episodes = new HashSet<string>();
        var direct = mode == "feedback" ? new B1Controls.Direct(dir, dir, protocol.Model) : null;
        var csv = new StringBuilder("engine,group,case,seed,tick,passed,failure,height,speed,heading,bank,recovery_ticks,recovered,spikes,readout,nonzero,p99_ms\n");
        foreach (var e in entries)
        {
            var driver = new Controller(e, plan, direct, tape);
            string episode = "";
            if (e.Neural)
            {
                var reset = Next();
                episode = JsonElement.Parse(reset.Request).GetProperty("episode").GetString()!;
                if (!Guid.TryParseExact(episode, "N", out _) || !episodes.Add(episode) ||
                    reset.Request != protocol.Reset(episode, e.Seed)) throw new InvalidDataException("Study reset");
                BrainProtocol.ResetOk(reset.Reply, episode);
            }
            int spikes = 0, readout = 0, nonzero = 0, touched = 0;
            var latency = new List<double>();
            string folder = FileIn(e.Key);
            var score = LevelLog.Replay(folder, suite, e.Initial, e.Group, w =>
            {
                double[]? raw = null;
                if (e.Neural)
                {
                    var x = Next();
                    if (x.Request != BrainProtocol.Step(episode, w.Seq, w.Tick, w.Observation) || x.ElapsedMs != w.DecisionMs)
                        throw new InvalidDataException("Study step mismatch");
                    var u = BrainProtocol.Action(x.Reply, episode, w.Seq, w.Tick);
                    raw = u;
                    var b = profile == null ? protocol.Readout(x.Reply, w.Seq, w.Observation, u) :
                        profile.Verify(x.Reply, w.Seq, u, out raw);
                    if (b.Touched < touched) throw new InvalidDataException("Brain state discontinuity");
                    touched = b.Touched;
                    spikes += b.Spikes;
                    readout += b.Counts.Sum();
                }
                if (!driver.Apply(w.Seq, w.Observation, raw).SequenceEqual(w.Raw))
                    throw new InvalidDataException($"Action mismatch {e.Key} window {w.Seq}");
                latency.Add(w.DecisionMs);
                if (w.Applied != default) nonzero++;
            }, e.Neural ? 500 : 0);
            int? recovery = Recovery(folder, e, suite);
            bool recovered = score.Passed && recovery <= plan.MaxRecoveryTicks;
            double p99 = latency.Order().ElementAt((int)Math.Ceiling(latency.Count * .99) - 1);
            rows.Add(new(e.Engine.ToString(), e.Group, e.Id, e.Seed, e.Shock?.Tick, score, recovery,
                recovered, spikes, readout, nonzero, p99));
            var a = score.Rmse;
            csv.Append(FormattableString.Invariant($"{e.Engine},{e.Group},{e.Id},{e.Seed},{e.Shock?.Tick},{score.Passed},{score.Failure},{a?.HeightM},{a?.AirspeedMps},{a?.HeadingDeg},{a?.BankDeg},{recovery},{recovered},{spikes},{readout},{nonzero},{p99}\n"));
        }
        var close = Next();
        if (close.Request != BrainProtocol.Close || wire.ReadLine() != null) throw new InvalidDataException("Study wire length");
        BrainProtocol.Closed(close.Reply);

        var totals = new Dictionary<string, LevelTally>();
        foreach (var group in rows.GroupBy(r => r.Engine + "-" + r.Group))
        {
            if (mode == "feedback")
            {
                var events = group.Where(r => r.EventTick != null).ToArray();
                if (events.Length != plan.Cases) throw new InvalidDataException("Missing feedback pair");
                Console.WriteLine($"{group.Key} recovered {events.Count(r => r.Recovered)}/{events.Length}");
            }
            else
            {
                var count = LevelTally.Count(suite, group.Select(r => (r.Case, r.Seed, r.Score.Passed)));
                totals.Add(group.Key, count);
                Console.WriteLine($"{group.Key} {count.Passed}/32 trim {count.TrimPassed}/4");
            }
        }
        void Save(string name, string data)
        {
            if (generating != null) File.WriteAllText(FileIn(name), data);
            else if (File.ReadAllText(FileIn(name)) != data) throw new InvalidDataException("Study replay mismatch " + name);
        }
        Save("summary.json", Json(new { Mode = mode, Network = seed, Totals = totals, Rows = rows }));
        Save("episodes.csv", csv.ToString());
    }
}
