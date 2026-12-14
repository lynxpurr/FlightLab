using FlightLab;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Exploration;
using static FlightLab.PairClock;

static partial class PairBatch
{
    const int Grid = 100;
    sealed record Contract(string Format, Solver Engine, int Hz, int WindowSteps, int Steps, int RadiusM,
        int RangeM, int HalfAzimuthDeg, int HalfElevationDeg, int GridM, int PulseWindow, float PulseYaw,
        string Controller, string PitchThrust, string RollYaw, string? Model, int? Seed);
    static readonly Contract Protocol = new("FLY-004/ma-01-v1", Solver.Native, 120, WindowSteps, Steps,
        Radius, PairClock.Range, HalfAzimuth, HalfElevation, Grid, PulseWindow, PulseYaw, "parallel-v1",
        "AF-02 vertical", "local rule with marked diagnostic yaw", null, null);
    internal sealed record Stats(double MinGapM, int ClosestStep, double Fraction, int CellsA, int CellsB, int Union, int Common);
    sealed record Receipt(Trial Case, Identity Id, Stats Stats, string World, string? A, string? B);
    sealed record Effect(Seat Actor, int PulseStep, int? PeerSense, int? PeerAction, int? PeerPosition,
        int? ReturnSense, int? ReturnAction, int? ReturnPosition, float FinalOffsetM);
    sealed record Manifest(Contract Protocol, Receipt[] Runs, Effect[] Effects);

    internal static Stats Measure(IReadOnlyList<PairFrame> frames)
    {
        var closest = frames.Skip(1).MinBy(f => f.Gap.Metres)!;
        HashSet<(int, int)> Cells(Seat seat) => frames.Select(f =>
        {
            var p = f.At(seat).Position;
            return ((int)Math.Floor(p.X / Grid), (int)Math.Floor(-p.Z / Grid));
        }).ToHashSet();
        var a = Cells(Seat.A);
        var b = Cells(Seat.B);
        return new(closest.Gap.Metres, closest.Tick, closest.Gap.Fraction, a.Count, b.Count,
            a.Union(b).Count(), a.Intersect(b).Count());
    }

    // Align by aircraft, ignoring only the per-run identities. A role swap changes the seat labels.
    static Effect[] Compare(Dictionary<string, History> runs)
    {
        var baseline = runs["parallel"];
        foreach (var run in runs.Values.Where(h => h.Case.Pulse == null))
        {
            var expected = run.Case.Signals ? runs["signals"] : baseline;
            for (int i = 0; i <= Steps; i++)
            {
                var f = run.Frames[i];
                if (run.Case.Swap) f = f with { A = f.B, B = f.A };
                if (f != expected.Frames[i]) throw new InvalidDataException($"MA-01 world mismatch {run.Case.Name} step {i}");
            }
            foreach (var seat in Enum.GetValues<Seat>())
            {
                if (seat == run.Case.Script) continue;
                var reference = expected.Log(run.Case.Swap ? Peer(seat) : seat);
                var log = run.Log(seat);
                for (int i = 0; i < Steps / WindowSteps; i++)
                {
                    var d = log[i];
                    var aligned = d.Request with { Run = expected.Id.Run, Seat = reference[i].Request.Seat,
                        Session = reference[i].Request.Session };
                    if (d with { Request = aligned } != reference[i])
                        throw new InvalidDataException($"MA-01 decision mismatch {run.Case.Name} {seat} window {i}");
                }
            }
        }
        return Enum.GetValues<Seat>().Select(actor =>
        {
            var peer = Peer(actor);
            var live = runs[$"{actor}-pulse"];
            var script = runs[$"{actor}-control"];
            int? Sense(History other, Seat who) => live.Log(who).Zip(other.Log(who))
                .Where(pair => pair.First.Request.Sense != pair.Second.Request.Sense)
                .Select(pair => (int?)pair.First.Request.Tick).FirstOrDefault();
            int? Action(History other, Seat who) => live.Frames.Zip(other.Frames)
                .Where(pair => pair.First.At(who).Applied != pair.Second.At(who).Applied)
                .Select(pair => (int?)pair.First.Tick).FirstOrDefault();
            int? Position(History other, Seat who) => live.Frames.Zip(other.Frames)
                .Where(pair => pair.First.At(who).Position != pair.Second.At(who).Position)
                .Select(pair => (int?)pair.First.Tick).FirstOrDefault();
            int pulse = PulseWindow * WindowSteps + 1;
            var effect = new Effect(actor, pulse, Sense(baseline, peer), Action(baseline, peer), Position(baseline, peer),
                Sense(script, actor), Action(script, actor), Position(script, actor),
                (live.Pose(actor, Steps).Position - script.Pose(actor, Steps).Position).Length());
            static bool Early(int? response, int? cause) => response != null && (cause == null || response <= cause);
            if (Action(baseline, actor) != pulse || Early(effect.PeerSense, pulse) ||
                Early(effect.PeerAction, effect.PeerSense) || Early(effect.ReturnSense, effect.PeerAction) ||
                effect.ReturnSense != null && (effect.PeerPosition == null || effect.ReturnSense < effect.PeerPosition) ||
                Early(effect.ReturnAction, effect.ReturnSense))
                throw new InvalidDataException($"MA-01 causal order violated for {actor}");
            return effect;
        }).ToArray();
    }

    static Receipt Records(string root, History run, Receipt? expected)
    {
        string dir = Path.Combine(root, run.Case.Name);
        if (expected == null) Directory.CreateDirectory(dir);
        var files = new List<string>();
        string Stream<T>(string name, IEnumerable<T> rows, string? digest)
        {
            files.Add(name);
            string file = Path.Combine(dir, name);
            if (expected == null)
            {
                using var writer = new StreamWriter(File.Open(file, FileMode.CreateNew));
                foreach (var row in rows) writer.WriteLine(Encode(row));
            }
            else
            {
                if (!File.Exists(file) || Hash(file) != digest)
                    throw new InvalidDataException($"Missing or changed MA-01 log {run.Case.Name}/{name}");
                using var reader = File.OpenText(file);
                int line = 0;
                foreach (var row in rows)
                {
                    line++;
                    if (reader.ReadLine() != Encode(row))
                        throw new InvalidDataException($"MA-01 replay mismatch {run.Case.Name}/{name} line {line}");
                }
                if (!reader.EndOfStream) throw new InvalidDataException("Extra MA-01 record");
                return digest!;
            }
            return Hash(file);
        }
        var receipt = new Receipt(run.Case, run.Id, Measure(run.Frames),
            Stream("world.jsonl", run.Frames, expected?.World),
            run.Case.Script == Seat.A ? null : Stream("A.jsonl", run.Log(Seat.A), expected?.A),
            run.Case.Script == Seat.B ? null : Stream("B.jsonl", run.Log(Seat.B), expected?.B));
        if (!Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(files))
            throw new InvalidDataException("Unexpected MA-01 log");
        return receipt;
    }

    static Manifest Execute(string? root, string batch, string? reportRoot = null)
    {
        bool verify = root == null;
        string summary = Path.Combine(batch, "summary.json");
        var plan = Plan().ToArray();
        Manifest? recorded = null;
        if (verify)
        {
            recorded = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(summary), Json)
                ?? throw new InvalidDataException("Missing MA-01 manifest");
            if (recorded.Protocol != Protocol || recorded.Runs.Any(r => r == null) ||
                !recorded.Runs.Select(r => r.Case).SequenceEqual(plan) ||
                !Directory.EnumerateFileSystemEntries(batch).Select(Path.GetFileName).ToHashSet()
                    .SetEquals(plan.Select(c => c.Name).Append("summary.json")))
                throw new InvalidDataException("Incorrect MA-01 plan");
            var ids = recorded.Runs.SelectMany(r => new[] { r.Id.Run, r.Id.A, r.Id.B }).ToHashSet();
            if (ids.Contains(Guid.Empty) || ids.Count != 3 * plan.Length)
                throw new InvalidDataException("Invalid MA-01 identities");
        }

        var runs = new Dictionary<string, History>();
        var receipts = new List<Receipt>();
        foreach (var trial in plan)
        {
            var prior = recorded?.Runs[receipts.Count];
            var baseline = runs.GetValueOrDefault("parallel");
            var run = verify ? Rebuild(trial, prior!.Id, baseline) : Fly(root!, trial, baseline);
            receipts.Add(Records(batch, run, prior));
            runs.Add(trial.Name, run);
        }
        var result = new Manifest(Protocol, receipts.ToArray(), Compare(runs));
        if (!verify) File.WriteAllText(summary, Encode(result));
        else if (Encode(result) != Encode(recorded)) throw new InvalidDataException("Incorrect MA-01 results");
        else if (reportRoot != null) Report(reportRoot, runs, result, Hash(summary));
        return result;
    }

    static void Report(string root, Dictionary<string, History> runs, Manifest result, string hash)
    {
        var pairs = result.Effects.Select(e =>
        {
            var live = runs[$"{e.Actor}-pulse"];
            var scripted = runs[$"{e.Actor}-control"];
            float[][] Delta(Seat seat, History other) => live.Frames.Zip(other.Frames, (x, y) =>
            {
                var a = x.At(seat);
                var b = y.At(seat);
                return new[] { (a.Position - b.Position).Length(), a.Applied.Yaw - b.Applied.Yaw };
            }).ToArray();
            return new { Event = e, Peer = Delta(Peer(e.Actor), runs["parallel"]), Return = Delta(e.Actor, scripted) };
        });
        string html = File.ReadAllText(Path.Combine(root, "tests", "PairPage.html"))
            .Replace("__MA01__", Encode(new { Pairs = pairs, Steps, Protocol.Hz, Hash = hash }));
        string dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma01-report-{Guid.NewGuid():N}")).FullName;
        string path = Path.Combine(dir, "index.html");
        File.WriteAllText(path, html);
        Console.WriteLine($"MA-01 report: {path}");
    }

    public static void Record(string root)
    {
        string batch = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma01-{Guid.NewGuid():N}")).FullName;
        Console.WriteLine($"MA-01 records: {batch}");
        Execute(root, batch);
        Verify(batch);
    }

    public static void Verify(string batch, string? reportRoot = null)
    {
        var result = Execute(null, batch, reportRoot);
        Console.WriteLine($"PASS MA-01: {result.Runs.Length} runs, {Steps} joint steps each. " +
            $"Parallel minimum gap {result.Runs[0].Stats.MinGapM:F3} m.");
        foreach (var e in result.Effects) Console.WriteLine(Encode(e));
    }
}
