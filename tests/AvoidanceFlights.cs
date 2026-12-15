using FlightLab;
using System.Numerics;
using System.Text.Json;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;

static partial class ExplorationBatch
{
    const int AvoidSteps = 12 * 120;
    enum ViewMode { Blind, Image, Full }
    sealed record AvoidLayout(string Name, float Right, float Forward, float Drift, float Speed, float Radius)
    {
        public VisualObstacle? Place(int heading)
        {
            if (Radius == 0) return null;
            var start = Start(heading);
            Vector3 Offset(float x, float z) => start.Right * (Math.Sign(heading) * x) + start.Nose * z;
            return new(Name, start.Pos + Offset(Right, Forward), Offset(Drift, Speed), Radius);
        }
    }
    static readonly AvoidLayout[] VisualLayouts =
    [
        new("Empty", 0, 0, 0, 0, 0),
        new("Post", 9, 650, 0, 0, 14),
        new("Offset", 46, 760, 0, 0, 16),
        new("Opposite", 8, 930, 0, -55, 8),
        new("Crossing", -210, 600, 35, 0, 8)
    ];
    sealed record AvoidCase(AvoidLayout Layout, int Heading, Pilot Driver, ViewMode View)
    {
        public string Name() => $"{Layout.Name}-{(Heading > 0 ? "R" : "L")}-{Driver}-{View}";
    }

    sealed record AvoidDecision(OpenRequest Request, Exposure Captured, VisualReading? Delivered,
        double[] Signal, int[] Pulses, LandmarkBrain.Response? Brain, Steering Lateral, Controls Raw, Controls Applied);
    sealed record AvoidFrame(State Aircraft, Vector3? Centre, CoastGap? Gap);
    sealed record AvoidRun(string Name, Guid Session, string Hash, int Steps, int Windows, OpenEnd End,
        int? ClosestStep, double? MinimumM, int Seen, int Flow, int CountDifferences);
    sealed record AvoidTrace(AvoidRun Run, List<AvoidFrame> World, List<AvoidDecision> Inputs);

    static AvoidTrace AvoidFlight(string root, string dir, AvoidCase trial, AvoidRun? saved,
        LandmarkCandidate? model, LandmarkBrain? worker)
    {
        var obstacle = trial.Layout.Place(trial.Heading);
        var file = Path.Combine(dir, trial.Name() + ".jsonl");
        if (saved != null && (saved.Name != trial.Name() || saved.Hash != Hash(file)))
            throw new InvalidDataException("AF-04 changed log");
        using var reader = saved != null ? File.OpenText(file) : null;
        using var writer = saved == null ? new StreamWriter(File.Open(file, FileMode.CreateNew)) { NewLine = "\n" } : null;
        using var live = saved == null ? new Exploration(root, trial.Heading, AvoidSteps) : null;
        var plane = live?.Plane ?? Start(trial.Heading);
        Guid session = saved?.Session ?? live!.Session;
        var id = session.ToString("N");
        var camera = new DelayedVision();
        var decisions = new List<AvoidDecision>();
        var world = new List<AvoidFrame>();
        int tick = 0;
        OpenEnd? end = null;
        if (trial.Driver == Pilot.Neural) worker?.Reset(id);

        void Match<T>(T row, string? line)
        {
            if (writer != null) writer.WriteLine(Encode(row));
            else if (line != Encode(row)) throw new InvalidDataException($"AF-04 replay mismatch {trial.Name()} step {tick}");
        }
        void Frame(CoastGap? gap)
        {
            var frame = new AvoidFrame(Snapshot(tick, plane, end), obstacle?.At(tick), gap);
            Match(frame, reader?.ReadLine());
            world.Add(frame);
        }
        Frame(null);
        while (end == null)
        {
            int n = decisions.Count;
            var request = live == null ? new OpenRequest(session, n, tick, OpenSense.Capture(plane)) :
                live.Request() ?? throw new InvalidDataException("Missing AF-04 request");
            var image = VisualSensor.Capture(tick, plane.Pos, plane.Att, obstacle?.At(tick), trial.Layout.Radius,
                trial.View == ViewMode.Blind);
            // Replay indexes rebuilt exposures directly, independent of the live delay line.
            var delivered = live != null ? camera.Push(image) : n == 0 ? null :
                VisualSensor.Read(decisions[n - 1].Captured, n < 2 ? null : decisions[n - 2].Captured);
            if (delivered?.Tick != (tick == 0 ? (int?)null : tick - VisualSensor.Delay))
                throw new InvalidDataException("AF-04 camera latency");
            var signal = VisualAvoidance.Encode(request.Sense, delivered, trial.View == ViewMode.Full);
            var pulses = Stimulus(signal);
            string? line = reader?.ReadLine();
            LandmarkBrain.Response? brain = null;
            if (trial.Driver == Pilot.Neural)
            {
                brain = worker != null ? worker.Step(id, n, pulses) :
                    JsonSerializer.Deserialize<AvoidDecision>(line ?? throw new EndOfStreamException(), Json)?.Brain
                    ?? throw new InvalidDataException("Missing AF-04 neural response");
                brain.Check(id, n);
            }
            var lateral = Steer(trial.Driver, signal, pulses, brain, model, n);
            var (raw, applied) = Combine(request.Sense, lateral);
            var decision = new AvoidDecision(request, image, delivered, signal, pulses, brain, lateral, raw, applied);
            Match(decision, line);
            decisions.Add(decision);
            if (live != null && !live.Reply(request, applied)) throw new InvalidDataException("AF-04 reply");
            for (int i = 0; i < WindowSteps && end == null; i++)
            {
                var before = plane.Pos;
                if (live == null) plane.Advance(applied);
                else if (!live.TryStep()) throw new InvalidDataException("AF-04 clock stalled");
                tick++;
                LevelBaseline.CheckState(plane, 0, applied);
                end = Termination(plane, tick, AvoidSteps);
                if (end == OpenEnd.Fault || live != null && (live.Tick != tick || live.End != end || live.Windows != n + 1))
                    throw new InvalidDataException("AF-04 physics or clock failure");
                var gap = obstacle?.Gap(before, plane.Pos, tick);
                if (gap?.Violation == CoastViolation.Contact) end = OpenEnd.Contact;
                Frame(gap);
            }
        }
        if (reader is { EndOfStream: false }) throw new InvalidDataException("AF-04 extra record");
        writer?.Close();
        var nearest = world.Where(f => f.Gap != null).MinBy(f => f.Gap!.Value.Metres);
        var run = new AvoidRun(trial.Name(), session, saved?.Hash ?? Hash(file), tick, decisions.Count, end.Value,
            nearest?.Aircraft.Tick, nearest?.Gap?.Metres, decisions.Count(d => d.Signal[5] > 0),
            decisions.Count(d => d.Signal[6] > 0),
            decisions.Count(d => d.Brain != null && !d.Brain.Counts.SequenceEqual(d.Pulses)));
        if (saved != null && run != saved) throw new InvalidDataException("AF-04 result mismatch");
        return new(run, world, decisions);
    }
}
