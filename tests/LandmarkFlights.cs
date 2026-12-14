using FlightLab;
using System.Numerics;
using System.Text.Json;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;

static partial class ExplorationBatch
{
    const string LandmarkVersion = "FLY-003/af-02-dev-v1";
    const int LandmarkSteps = 20 * 120;
    enum Pilot { Zero, Rule, Pulse, Random, Neural, Direct, Continuous, Fixed }
    sealed record Condition(bool Demo, int Heading, Arrangement Layout, Pilot Driver)
    {
        public string Name() => $"{(Demo ? "demo" : "test")}-{Heading}-{Layout}-{Driver}";
        public bool UsesBrain() => Demo || Driver is Pilot.Neural or Pilot.Fixed;
    }

    internal sealed record Sample(OpenRequest Request, Panorama View, double[] Signal, int[] Pulses,
        LandmarkBrain.Response? Brain, Steering Lateral, Controls Raw, Controls Applied);
    sealed record Receipt(Condition Case, Guid Session, int Steps, OpenEnd End, string Hash);
    sealed record Candidate(LandmarkBrain.Identity Network, int Windows, double Penalty,
        LandmarkFit CountReadout, LandmarkFit ContinuousReadout);
    sealed record Results(string Format, bool Neural, string PlanHash, string? CandidateHash, Receipt[] Runs);
    sealed record Trace(Receipt Run, List<Sample> Decisions, List<Vector3> Positions);

    static Condition[] Cases(bool neural)
    {
        int[] headings = [-15, 15];
        var layouts = Enum.GetValues<Arrangement>();
        var demos = from h in headings from layout in layouts where layout != Arrangement.Empty
                    select new Condition(true, h, layout, Pilot.Rule);
        var tests = from h in headings from driver in Enum.GetValues<Pilot>()
                    where neural || driver is Pilot.Rule or Pilot.Zero or Pilot.Pulse or Pilot.Random
                    from layout in layouts select new Condition(false, h, layout, driver);
        return (neural ? demos.Concat(tests) : tests).ToArray();
    }

    static Steering Steer(Pilot driver, double[] signal, int[] pulses, LandmarkBrain.Response? brain,
        Candidate? model, int window) => driver switch
    {
        Pilot.Zero => default,
        Pilot.Rule => Teacher(signal),
        Pilot.Pulse => Fixed(pulses),
        Pilot.Fixed => Fixed(brain!.Counts),
        Pilot.Neural => model!.CountReadout.FromCounts(brain!.Counts),
        Pilot.Direct => model!.CountReadout.FromCounts(pulses),
        Pilot.Continuous => model!.ContinuousReadout.Continuous(signal),
        Pilot.Random => RandomTurn(window),
        _ => throw new ArgumentOutOfRangeException(nameof(driver))
    };

    // The same open-loop steering sequence in every layout. It never reads the scene.
    static Steering RandomTurn(int window)
    {
        var rng = new Random(63002 + window / 20);
        return new((rng.NextDouble() - .5) * .24, (rng.NextDouble() - .5) * .30);
    }

    static Trace FlightTrace(string root, string dir, Condition trial, Receipt? recorded, Candidate? model,
        LandmarkBrain? network)
    {
        bool replay = recorded != null;
        string file = Path.Combine(dir, trial.Name() + ".jsonl");
        if (replay && (recorded!.Case != trial || recorded.Hash != Hash(file)))
            throw new InvalidDataException("Wrong AF-02 condition or changed log");
        using var input = replay ? File.OpenText(file) : null;
        using var output = replay ? null : new StreamWriter(File.Open(file, FileMode.CreateNew));
        using var live = replay ? null : new Exploration(root, trial.Heading, LandmarkSteps);
        var plane = live?.Plane ?? Start(trial.Heading);
        Guid session = live?.Session ?? recorded!.Session;
        var scene = LandmarkScene.Create(trial.Heading, trial.Layout, trial.Demo);
        string id = session.ToString("N");
        if (trial.UsesBrain()) network?.Reset(id);
        var decisions = new List<Sample>();
        var positions = new List<Vector3>();
        int tick = 0;
        OpenEnd? end = null;

        void Compare(string expected, string? line)
        {
            if (!replay) output!.WriteLine(expected);
            else if (line != expected) throw new InvalidDataException($"{trial.Name()} tick {tick}: AF-02 log mismatch");
        }
        Compare(Encode(Snapshot(0, plane, null)), input?.ReadLine());
        while (end == null)
        {
            var request = replay ? new OpenRequest(session, tick / WindowSteps, tick, OpenSense.Capture(plane))
                : live!.Request() ?? throw new InvalidOperationException("AF-02 missing observation");
            var view = scene.See(plane);
            var signal = LandmarkControl.Encode(request.Sense, view);
            var pulses = Stimulus(signal);
            var line = input?.ReadLine();
            LandmarkBrain.Response? brain = null;
            if (trial.UsesBrain())
            {
                // Offline verification can replay saved counts. Recompute additionally
                // runs the isolated network and compares its complete spike digest.
                brain = network != null ? network.Step(id, request.Window, pulses) :
                    JsonSerializer.Deserialize<Sample>(line ?? throw new EndOfStreamException(), Json)?.Brain
                    ?? throw new InvalidDataException("Missing AF-02 neural evidence");
                brain.Check(id, request.Window);
            }
            var lateral = Steer(trial.Driver, signal, pulses, brain, model, request.Window);
            var (raw, applied) = Combine(request.Sense, lateral);
            var sample = new Sample(request, view, signal, pulses, brain, lateral, raw, applied);
            Compare(Encode(sample), line);
            decisions.Add(sample);
            if (live != null && !live.Reply(request, applied)) throw new InvalidOperationException("Stale AF-02 response");
            for (int i = 0; i < WindowSteps && end == null; i++)
            {
                if (live == null) plane.Advance(applied);
                else if (!live.TryStep()) throw new InvalidOperationException("AF-02 stalled");
                tick++;
                LevelBaseline.CheckState(plane, 0, applied);
                end = Termination(plane, tick, LandmarkSteps);
                if (live != null && (live.End != end || live.Tick != tick || live.Windows != decisions.Count))
                    throw new InvalidOperationException("AF-02 clock mismatch");
                positions.Add(plane.Pos);
                Compare(Encode(Snapshot(tick, plane, end)), input?.ReadLine());
            }
        }
        if (input is { EndOfStream: false }) throw new InvalidDataException("Extra AF-02 frames");
        output?.Close();
        var receipt = new Receipt(trial, session, tick, end.Value, recorded?.Hash ?? Hash(file));
        if (replay && recorded != receipt) throw new InvalidDataException("AF-02 terminal event mismatch");
        return new(receipt, decisions, positions);
    }

    static string Evidence(string dir, string name, string content, bool replay)
    {
        string file = Path.Combine(dir, name);
        if (replay)
        {
            if (File.ReadAllText(file) != content) throw new InvalidDataException($"Changed AF-02 {name}");
        }
        else File.WriteAllText(file, content);
        return Hash(file);
    }

    public static void Landmarks(string root, string? folder, bool replay = false, bool recompute = false, bool report = false)
    {
        string dir = Path.GetFullPath(folder ?? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af02-{Guid.NewGuid():N}"));
        string summary = Path.Combine(dir, "summary.json");
        Results? saved = replay ? JsonSerializer.Deserialize<Results>(File.ReadAllText(summary), Json)
            ?? throw new InvalidDataException("Empty AF-02 batch") : null;
        bool neural = saved?.Neural ?? (folder != null);
        if (recompute && !neural) throw new InvalidDataException("Expected a neural AF-02 batch");
        if (!replay)
        {
            if (Directory.Exists(dir)) throw new IOException("Choose a new AF-02 output directory");
            if (neural)
            {
                string relative = Path.GetRelativePath(root, dir);
                if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new IOException("Keep the neural candidate outside the checkout");
            }
            Directory.CreateDirectory(dir);
            Console.WriteLine($"AF-02 records: {dir}");
        }
        var plan = Cases(neural);
        if (saved != null && (saved.Format != LandmarkVersion || !saved.Runs.Select(r => r.Case).SequenceEqual(plan) ||
            saved.Runs.Any(r => r.Session == Guid.Empty) || saved.Runs.Select(r => r.Session).Distinct().Count() != plan.Length ||
            !Directory.EnumerateFiles(dir, "*.jsonl").Select(Path.GetFileName).ToHashSet()
                .SetEquals(plan.Select(t => t.Name() + ".jsonl"))))
            throw new InvalidDataException("Incomplete, duplicate or reordered AF-02 batch");

        string planHash = Evidence(dir, "plan.json", Encode(new
        {
            Format = LandmarkVersion, Solver = Solver.Native, Hz = 120, WindowSteps, LandmarkSteps,
            Assist = "height-speed-v1", RandomSeed = 63002, Ridge = LandmarkFit.Ridge,
            PulseProtocol = "af02-pulses-v1", ReadoutChannels = new[] { "spire", "arch", "bank", "omegaY", "omegaZ" },
            Trials = plan.Select(t => new { Case = t, Scene = LandmarkScene.Create(t.Heading, t.Layout, t.Demo) })
        }), replay);
        if (replay && planHash != saved!.PlanHash) throw new InvalidDataException("AF-02 plan digest");
        using var network = neural && (!replay || recompute) ? new LandmarkBrain(root) : null;
        var counts = new LandmarkFit.Examples();
        var continuous = new LandmarkFit.Examples();
        Candidate? model = null;
        string? fingerprint = null;
        var runs = new List<Receipt>();
        var evaluation = new List<Trace>();
        foreach (var trial in plan)
        {
            if (neural && !trial.Demo && model == null)
            {
                if (counts.Count != 8 * LandmarkSteps / WindowSteps || counts.Count != continuous.Count)
                    throw new InvalidDataException("Incomplete AF-02 demonstrations");
                var profile = network?.Profile ?? JsonSerializer.Deserialize<Candidate>(
                    File.ReadAllText(Path.Combine(dir, "candidate.json")), Json)!.Network;
                profile.Check();
                model = new(profile, counts.Count, LandmarkFit.Ridge, counts.Freeze(), continuous.Freeze());
                fingerprint = Evidence(dir, "candidate.json", Encode(model), replay);
                if (replay && fingerprint != saved!.CandidateHash) throw new InvalidDataException("AF-02 candidate digest");
                Console.WriteLine($"AF-02 readouts: {counts.Count} demonstration windows, SHA-256 {fingerprint}");
            }
            var trace = FlightTrace(root, dir, trial, saved?.Runs[runs.Count], model, network);
            runs.Add(trace.Run);
            if (!trial.Demo) evaluation.Add(trace);
            else foreach (var sample in trace.Decisions)
            {
                counts.Add(Differences(sample.Brain!.Counts), sample.Applied);
                continuous.Add(sample.Signal, sample.Applied);
            }
        }
        network?.Close();
        Evidence(dir, "pairs.csv", Pairs(evaluation), replay);
        Evidence(dir, "summary.json", Encode(new Results(LandmarkVersion, neural, planHash, fingerprint, runs.ToArray())), replay);
        if (neural) CompareCounts(evaluation);
        if (report) LandmarkReport(root, evaluation, fingerprint);
        Console.WriteLine($"AF-02 {(recompute ? "recomputed" : replay ? "verified" : "recorded")}: " +
            $"{runs.Count - evaluation.Count} demos, {evaluation.Count} evaluation runs, {runs.Sum(r => r.Steps)} steps");
    }
}
