using FlightLab;
using System.Numerics;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    // Keep the original seat identities when reflecting the whole encounter.
    sealed record Layout(string Name, int Offset, int Stagger, int Heading, bool Mirror)
    {
        public static readonly Layout Original = new("Original", TwinScene.Offset, TwinScene.Stagger, TwinScene.Heading, false);
        public static readonly Layout[] Development = [Original, Original with { Name = "Mirror", Mirror = true }];
    }

    sealed record Scene(Layout Layout, bool SeeA = true, bool SeeB = true) : IPairScene
    {
        public Flight Start(Seat seat)
        {
            var plane = Flight.Level();
            int sign = (seat == Seat.A ? 1 : -1) * (Layout.Mirror ? -1 : 1);
            plane.Pos.X = -sign * Layout.Offset;
            plane.Pos.Z = seat == Seat.A ? 0 : -Layout.Stagger;
            plane.Att = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -sign * Layout.Heading * Flight.Rad));
            plane.Vel = 100 * plane.Nose;
            return plane;
        }

        readonly TwinScene sensor = new(SeeA, SeeB, false);
        public PairSense Observe(Seat seat, PairPose self, PairPose other) => sensor.Observe(seat, self, other);
    }

    sealed record Entry(string Name, Identity Id, string Hash, int NeuralWindows);
    sealed record Index(string Stage, string PlanHash, Entry[] Runs, string ResultsHash);
    sealed record StudyPlan(string Format, Layout[] Layouts, string[] Cases, string Control);

    sealed class Evidence : IDisposable
    {
        readonly StreamReader? reader;
        readonly StreamWriter? writer;
        readonly string file;
        int line;
        public int Windows { get; private set; }

        public Evidence(string dir, string name, Entry? saved)
        {
            file = Path.Combine(dir, name + ".jsonl");
            if (saved == null) writer = new StreamWriter(File.Open(file, FileMode.CreateNew)) { NewLine = "\n" };
            else
            {
                if (Hash(file) != saved.Hash) throw new InvalidDataException($"MA-04 digest mismatch {name}");
                reader = File.OpenText(file);
            }
        }

        public void Match<T>(T row)
        {
            line++;
            if (writer != null) writer.WriteLine(Encode(row));
            else if (reader!.ReadLine() != Encode(row))
                throw new InvalidDataException($"MA-04 replay mismatch {Path.GetFileName(file)} line {line}");
        }

        // This is the only field taken from a saved flight during offline replay.
        // In recompute mode the worker supplies it again, including the spike hash.
        public LandmarkBrain.Response Reply(PairRequest q, Task<LandmarkBrain.Response>? work)
        {
            var answer = work?.GetAwaiter().GetResult() ??
                JsonSerializer.Deserialize<LandmarkBrain.Response>(reader?.ReadLine() ??
                    throw new InvalidDataException("Missing MA-04 brain row"), Json)
                ?? throw new InvalidDataException("Missing MA-04 brain response");
            answer.Check(q.Session.ToString("N"), q.Window);
            if (work != null) Match(answer);
            else line++;
            Windows++;
            return answer;
        }

        public string Finish()
        {
            writer?.Close();
            if (reader is { EndOfStream: false }) throw new InvalidDataException("Extra MA-04 record");
            return Hash(file);
        }
        public void Dispose() { reader?.Dispose(); writer?.Dispose(); }
    }

    // Exactly one reset per active seat and case. All requests for a window
    // are dispatched before either result is consumed.
    sealed class StudyRun(string dir, StudyPlan plan, Baseline model, Index? saved,
        LandmarkBrain? a, LandmarkBrain? b)
    {
        public readonly List<Entry> Entries = [];
        public readonly List<object> Results = [];
        public Dictionary<string, object>? Tracks { get; init; }
        public Action<Episode>? Inspect { get; init; }
        public readonly LandmarkFit Readout = model.Readout;
        public readonly Layout[] Layouts = plan.Layouts;
        readonly HashSet<Guid> ids = model.Sources.Select(s => s.Session).ToHashSet();
        public bool Replay => saved != null;
        public LandmarkBrain? Worker(Seat seat) => seat == Seat.A ? a : b;

        public T Case<T>(string name, PairClock? clock, bool useA, bool useB, Func<Identity, Evidence, T> execute)
        {
            int n = Entries.Count;
            if (name != plan.Cases[n]) throw new InvalidDataException("Unexpected MA-04 order");
            var prior = saved?.Runs[n];
            Identity id = prior?.Id ?? new(clock?.Run ?? Guid.NewGuid(), clock?.Session(Seat.A) ?? Guid.NewGuid(),
                clock?.Session(Seat.B) ?? Guid.NewGuid());
            if (!ids.Add(id.Run) || !ids.Add(id.A) || !ids.Add(id.B) || ids.Contains(Guid.Empty))
                throw new InvalidDataException("Invalid MA-04 session");
            using var log = new Evidence(dir, name, prior);
            if (useA) a?.Reset(id.A.ToString("N"));
            if (useB) b?.Reset(id.B.ToString("N"));
            var result = execute(id, log);
            var entry = new Entry(name, id, log.Finish(), log.Windows);
            if (prior != null && prior != entry) throw new InvalidDataException("MA-04 changed receipt");
            Entries.Add(entry);
            if (!Replay || a != null) Console.WriteLine($"MA-04 {n + 1}/{plan.Cases.Length} {name}: {log.Windows} neural windows");
            return result;
        }
    }

    static StudyPlan StudyProtocol(string stage) => stage switch
    {
        "signals" => SignalPlan(),
        "roles" => RolePlan(),
        "dual" => DualPlan(Layout.Development, stage),
        "layouts" => DualPlan(ExtraLayouts(), stage),
        "visibility" => VisibilityPlan(),
        "holdout" => HoldoutPlan(),
        _ => throw new InvalidDataException("Unknown MA-04 study")
    };

    static StudyRun StudyPass(string root, string stage, string dir, Baseline model, Index? saved, bool compute,
        Dictionary<string, object>? tracks = null, List<SightRow>? sight = null, Action<Episode>? inspect = null)
    {
        var plan = StudyProtocol(stage);
        string file = Path.Combine(dir, "plan.json"), output = Path.Combine(dir, "results.json");
        string contract = Encode(new
        {
            Plan = plan, Engine = Solver.Native, Hz = 120, WindowSteps, Steps = ShortSteps, PairClock.Radius,
            Encoder = "local-azimuth-linear-v1", CompanionMemory.Lifetime, Marker = "AF-02 spire",
            PitchThrust = "height-speed-v1", Communications = false, FrozenCandidate, FrozenPlan,
            model.Network, model.Sources
        });
        if (saved == null) File.WriteAllText(file, contract);
        else
        {
            var files = plan.Cases.Select(c => c + ".jsonl").Concat(["plan.json", "results.json", "summary.json"]);
            if (File.ReadAllText(file) != contract || Hash(file) != saved.PlanHash || saved.Runs.Any(r => r?.Id == null) ||
                !saved.Runs.Select(r => r.Name).SequenceEqual(plan.Cases) || Hash(output) != saved.ResultsHash ||
                !Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(files))
                throw new InvalidDataException("MA-04 study plan, results or inventory mismatch");
        }
        using var pool = compute ? new TwinBatch.Workers(root, model) : null;
        if (stage == "dual" && saved == null)
        {
            pool!.Fault(takeover: true);
            pool.Fault(takeover: false);
        }
        var study = new StudyRun(dir, plan, model, saved, pool?.Start(), pool?.Start()) { Tracks = tracks, Inspect = inspect };
        switch (stage)
        {
            case "signals": Signals(study); break;
            case "roles": Roles(root, study); break;
            case "dual" or "layouts": Dual(root, study, sight: sight); break;
            case "visibility": Visibility(root, study); break;
            case "holdout": Dual(root, study, holdout: true, sight: sight); break;
        }
        pool?.Finish(force: false);
        if (study.Entries.Count != plan.Cases.Length) throw new InvalidDataException("Incomplete MA-04 study");
        string results = Encode(study.Results);
        if (saved == null)
        {
            File.WriteAllText(output, results);
            var manifest = new Index(stage, Hash(file), study.Entries.ToArray(), Hash(output));
            File.WriteAllText(Path.Combine(dir, "summary.json"), Encode(manifest));
        }
        else CheckResults(output, saved, results);
        string method = !compute ? "offline" : saved == null ? "recorded" : "recomputed";
        Console.WriteLine($"PASS MA-04 {stage} {method}: {study.Entries.Count} cases, " +
            $"{study.Entries.Sum(r => r.NeuralWindows)} neural windows, {pool?.Closed ?? 0} workers closed");
        return study;
    }

    static void CheckResults(string file, Index saved, string rebuilt)
    {
        if (Hash(file) != saved.ResultsHash || File.ReadAllText(file) != rebuilt)
            throw new InvalidDataException("MA-04 study results differ");
    }

    public static void Study(string root, string mode, string target, string source)
    {
        string dir = Path.GetFullPath(target);
        var model = BaselineForPair(root, Path.GetFullPath(source), null);
        if (mode is not ("verify" or "recompute"))
        {
            var relative = Path.GetRelativePath(root, dir);
            if (Directory.Exists(dir) || !Path.IsPathRooted(relative) &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Choose a new MA-04 directory outside the checkout");
            Directory.CreateDirectory(dir);
            StudyPass(root, mode, dir, model, null, true);
        }
        var saved = ReadIndex(dir);
        StudyPass(root, saved.Stage, dir, model, saved, mode == "recompute");
    }

    static Index ReadIndex(string dir) =>
        JsonSerializer.Deserialize<Index>(File.ReadAllText(Path.Combine(dir, "summary.json")), Json)
            ?? throw new InvalidDataException("Missing MA-04 study");
}
