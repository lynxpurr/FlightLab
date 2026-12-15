using FlightLab;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    const string Version = "FLY-004/ma-04-dev-v1";
    // Frozen MA-03 60 s teacher reference from TwinSmoke (LF, A then B).
    const string BaselineWorld = "1925C49F8DFFA3C6614BCD3AE05D74684F6373B87DDC8BD915FC5C02F458D0B7";
    const string BaselineSignals = "46149ECB5C7E83383821CA2E5232941A40569D6EBC6A19DF29033D24643B9A83";
    static readonly Trial[] Plan = Enum.GetValues<Trial>();
    static string Contract() => Encode(new
    {
        Format = Version, Engine = Solver.Native, Hz = 120, WindowSteps, Steps = ShortSteps,
        TwinScene.Offset, TwinScene.Stagger, TwinScene.Heading, PairClock.Radius,
        Marker = "AF-02 spire", Communications = false, RollYaw = "AF-02 continuous teacher",
        PitchThrust = "height-speed-v1", Encoder = "local-azimuth-linear-v1", CompanionMemory.Lifetime,
        BaselineWorld, BaselineSignals,
        Trials = Plan.Select(t => new { Trial = t, A = Enabled(t, Seat.A), B = Enabled(t, Seat.B) })
    });

    sealed record Receipt(Trial Trial, Identity Id, string World, string A, string B,
        int Steps, int WindowsPerSeat, OpenEnd End, TwinSight SightA, TwinSight SightB, double MinGapM, double FinalGapM);
    sealed record Effect(Trial Test, Trial Control, Seat Seat, int? FirstRecall, int? Sense, int? Encoding,
        int? Pulses, int? Action, int? Position, int UnequalPulseWindows, float PeakOffsetM, float FinalOffsetM);
    sealed record Summary(string Format, string PlanHash, Receipt[] Runs, Effect[] Effects);

    static Effect Compare(Dictionary<Trial, Trace> runs, Trial test, Trial control, Seat seat)
    {
        var x = runs[test];
        var y = runs[control];
        var log = x.Log(seat);
        int? Window(Func<Decision, Decision, bool> differs) => log.Zip(y.Log(seat))
            .Where(p => differs(p.First, p.Second)).Select(p => (int?)p.First.Request.Tick).FirstOrDefault();
        int? Step(Func<PairPose, PairPose, bool> differs) => x.Frames.Zip(y.Frames)
            .Where(p => differs(p.First.At(seat), p.Second.At(seat))).Select(p => (int?)p.First.Tick).FirstOrDefault();
        int? recall = Window((a, b) => (a.History is { Age: > 0 } || b.History is { Age: > 0 }) && a.History != b.History);
        int? sense = Window((a, b) => a.Request.Sense != b.Request.Sense);
        int? input = Window((a, b) => !a.Signal.SequenceEqual(b.Signal));
        var pulses = log.Zip(y.Log(seat)).Where(p => !p.First.Pulses.SequenceEqual(p.Second.Pulses))
            .Select(p => (int?)p.First.Request.Tick).ToArray();
        int? action = Step((a, b) => a.Applied != b.Applied);
        int? position = Step((a, b) => a.Position != b.Position);
        // Teacher consumes the continuous signal, not the quantized pulses.
        if (input is int k && !(sense <= k || recall <= k) ||
            pulses.FirstOrDefault() is int p && !(input <= p) || action is int u && !(input < u) ||
            position is int t && !(action <= t))
            throw new InvalidDataException($"MA-04 invalid effect order {test}/{control}/{seat}");
        // With only the peer's switch changed, any first difference must
        // arrive through its projected marker, before this seat moves.
        if (Enabled(test, seat) == Enabled(control, seat) && sense is int at)
        {
            var peer = PairClock.Peer(seat);
            if (x.Frames[at].At(seat) != y.Frames[at].At(seat) ||
                x.Frames[at].At(peer).Position == y.Frames[at].At(peer).Position ||
                log[at / WindowSteps].Request.Sense.Other == y.Log(seat)[at / WindowSteps].Request.Sense.Other)
                throw new InvalidDataException("MA-04 feedback without an observed change in the peer");
        }
        int last = Math.Min(x.Frames.Count, y.Frames.Count) - 1;
        float Offset(int tick) => (x.Frames[tick].At(seat).Position - y.Frames[tick].At(seat).Position).Length();
        return new(test, control, seat, recall, sense, input, pulses.FirstOrDefault(), action, position,
            pulses.Length, Enumerable.Range(0, last + 1).Max(Offset), Offset(last));
    }

    static Receipt Records(string dir, Trial trial, Trace run, Receipt? saved)
    {
        if (saved == null) Directory.CreateDirectory(dir);
        string Log<T>(string name, IEnumerable<T> rows, string? expected)
        {
            string file = Path.Combine(dir, name + ".jsonl");
            if (saved == null)
            {
                using var writer = new StreamWriter(File.Open(file, FileMode.CreateNew)) { NewLine = "\n" };
                foreach (var row in rows) writer.WriteLine(Encode(row));
            }
            else
            {
                if (Hash(file) != expected) throw new InvalidDataException($"Changed MA-04 log {trial}/{name}");
                using var reader = File.OpenText(file);
                int line = 0;
                foreach (var row in rows)
                {
                    line++;
                    if (reader.ReadLine() != Encode(row))
                        throw new InvalidDataException($"MA-04 replay mismatch {trial}/{name} line {line}");
                }
                if (!reader.EndOfStream) throw new InvalidDataException("Extra MA-04 record");
                return expected!;
            }
            return Hash(file);
        }

        string world = Log("world", run.Frames, saved?.World);
        string a = Log("A", run.A, saved?.A);
        string b = Log("B", run.B, saved?.B);
        if (Directory.EnumerateFileSystemEntries(dir).Count() != 3)
            throw new InvalidDataException("Unexpected MA-04 log");
        if (trial == Trial.Off)
        {
            var rows = run.A.Concat(run.B).Select(d => Encode(new object?[] { d.Pulses, null }));
            var bytes = Encoding.UTF8.GetBytes(string.Join("\n", rows) + "\n");
            if (world != BaselineWorld || Convert.ToHexString(SHA256.HashData(bytes)) != BaselineSignals)
                throw new InvalidDataException("MA-04 diverged from MA-03 teacher reference");
        }
        static TwinSight Sight(List<Decision> log) =>
            log.Aggregate(default(TwinSight), (state, d) => state.Observe(d.Request));
        var last = run.Frames[^1];
        return new(trial, run.Id, world, a, b, last.Tick, run.A.Count, last.End!.Value,
            Sight(run.A), Sight(run.B), run.Frames.Min(f => f.Gap.Metres), last.Gap.Metres);
    }

    static Summary Execute(string root, string dir, bool verify)
    {
        string plan = Path.Combine(dir, "plan.json");
        string summary = Path.Combine(dir, "summary.json");
        Summary? saved = null;
        if (verify)
        {
            saved = JsonSerializer.Deserialize<Summary>(File.ReadAllText(summary), Json)
                ?? throw new InvalidDataException("Missing MA-04 summary");
            var names = Plan.Select(t => t.ToString()).Concat(["summary.json", "plan.json"]);
            if (saved.Format != Version || File.ReadAllText(plan) != Contract() || Hash(plan) != saved.PlanHash ||
                saved.Runs.Any(r => r?.Id == null) || !saved.Runs.Select(r => r.Trial).SequenceEqual(Plan) ||
                !Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(names))
                throw new InvalidDataException("Invalid MA-04 plan or files");
        }
        else
        {
            if (Directory.Exists(dir)) throw new IOException("Choose a new MA-04 directory");
            Directory.CreateDirectory(dir);
            File.WriteAllText(plan, Contract());
        }

        var ids = new HashSet<Guid>();
        var runs = new Dictionary<Trial, Trace>();
        var receipts = new List<Receipt>();
        foreach (var trial in Plan)
        {
            var prior = saved?.Runs[receipts.Count];
            var run = prior == null ? Fly(root, trial) : Rebuild(trial, prior.Id);
            if (!ids.Add(run.Id.Run) || !ids.Add(run.Id.A) || !ids.Add(run.Id.B) || ids.Contains(Guid.Empty))
                throw new InvalidDataException("Invalid MA-04 identity");
            runs.Add(trial, run);
            receipts.Add(Records(Path.Combine(dir, trial.ToString()), trial, run, prior));
        }
        var effects = new List<Effect>();
        foreach (var seat in new[] { Seat.A, Seat.B })
        {
            var own = seat == Seat.A ? Trial.AOnly : Trial.BOnly;
            effects.Add(Compare(runs, own, Trial.Off, seat));
            effects.Add(Compare(runs, Trial.Both, Trial.Off, seat));
            effects.Add(Compare(runs, Trial.Both, own, seat));
            effects.Add(Compare(runs, seat == Seat.A ? Trial.BOnly : Trial.AOnly, Trial.Off, seat));
        }
        var result = new Summary(Version, Hash(plan), receipts.ToArray(), effects.ToArray());
        if (saved == null) File.WriteAllText(summary, Encode(result));
        else if (Encode(result) != Encode(saved)) throw new InvalidDataException("MA-04 summary mismatch");
        return result;
    }

    public static void Run(string root, string? existing = null)
    {
        string dir = existing == null ? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma04-{Guid.NewGuid():N}") : Path.GetFullPath(existing);
        if (existing == null)
        {
            Console.WriteLine($"MA-04 records: {dir}");
            Execute(root, dir, false);
        }
        var report = Execute(root, dir, true);
        foreach (var r in report.Runs)
            Console.WriteLine($"MA-04 {r.Trial}: {r.End}, {r.Steps} steps, {r.WindowsPerSeat} windows/seat, " +
                $"returns {r.SightA.Returns}/{r.SightB.Returns}, gap min {r.MinGapM:F4} m, final {r.FinalGapM:F2} m");
        foreach (var e in report.Effects) Console.WriteLine($"MA-04 {Encode(e)}");
        Console.WriteLine($"PASS MA-04 independent replay: {report.Runs.Length} teacher flights, MA-03 baseline matched");
    }
}
