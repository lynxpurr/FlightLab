using FlightLab;
using System.Text.Json;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;

static partial class ExplorationBatch
{
    sealed record AvoidCase(AvoidLayout Layout, int Heading, Pilot Driver, ViewMode View)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public VisualVariant Variant { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Assisted { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public BearingMode Bearing { get; init; }
        public AvoidCase Baseline() => Bearing switch
        {
            BearingMode.Drift => this with { Bearing = BearingMode.Wait },
            BearingMode.Early or BearingMode.Rate => this with { Bearing = BearingMode.Wait23 },
            BearingMode.Wait or BearingMode.Wait23 => this with { Bearing = BearingMode.Off },
            _ => Assisted ? this with { Assisted = false } : this with { Variant = VisualVariant.Original }
        };
        public string Label() => Bearing != BearingMode.Off ? Bearing.ToString() : Assisted ? "Return" : Variant.ToString();
        public string Name() => $"{Layout.Name}-{(Heading > 0 ? "R" : "L")}-{Driver}-{View}" +
            (Variant == VisualVariant.Original ? "" : $"-{Label()}");
    }

    sealed record AvoidRun(string Name, Guid Session, string Hash, int Steps, int Windows, OpenEnd End,
        int? ClosestStep, double? MinimumM, int Seen, int Flow, int CountDifferences);
    sealed record AvoidTrace(AvoidRun Run, List<AvoidFrame> World, List<AvoidDecision> Inputs,
        List<HeadingSample>? Headings = null, List<BearingSample>? Bearings = null);

    static AvoidTrace AvoidFlight(string root, string dir, AvoidCase trial, AvoidRun? saved,
        LandmarkCandidate? model, LandmarkBrain? worker, int horizon = AvoidLayout.Steps, int? waitWindow = null)
    {
        if (waitWindow != null && (waitWindow is < 23 or > 32 || trial.Bearing != BearingMode.Wait ||
            trial.View != ViewMode.Full || trial.Driver != Pilot.Direct))
            throw new InvalidDataException("AF-04 invalid fixed wait control");
        var obstacle = trial.Layout.Place(trial.Heading);
        var file = Path.Combine(dir, trial.Name() + ".jsonl");
        if (saved != null && (saved.Name != trial.Name() || saved.Hash != Hash(file)))
            throw new InvalidDataException("AF-04 changed log");
        using var reader = saved != null ? File.OpenText(file) : null;
        using var writer = saved == null ? new StreamWriter(File.Open(file, FileMode.CreateNew)) { NewLine = "\n" } : null;
        using var live = saved == null ? new Exploration(root, trial.Heading, horizon) : null;
        var assist = trial.Assisted ? new HeadingMemory() : null;
        var headings = trial.Assisted ? new List<HeadingSample>() : null;
        var filter = trial.Bearing == BearingMode.Off ? null :
            new BearingHistory(UsesDrift(trial.Bearing) && trial.View == ViewMode.Full,
                waitWindow * WindowSteps ?? DecisionTick(trial.Bearing),
                trial.Bearing == BearingMode.Rate);
        var bearings = filter == null ? null : new List<BearingSample>();
        var plane = live?.Plane ?? Start(trial.Heading);
        Guid session = saved?.Session ?? live!.Session;
        var id = session.ToString("N");
        bool rim = trial.Variant == VisualVariant.Rim && trial.View == ViewMode.Full;
        var camera = new DelayedVision(rim);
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
            // Replay independently indexes the preceding exposures.
            AvoidInput input;
            if (live != null) input = AvoidInput.Capture(request, plane, obstacle, trial.View, camera, trial.Variant);
            else
            {
                var image = VisualSensor.Capture(tick, plane.Pos, plane.Att, obstacle?.At(tick), trial.Layout.Radius,
                    trial.View == ViewMode.Blind);
                var prior = n == 0 ? null : decisions[n - 1].Captured;
                var reading = prior == null ? null : VisualSensor.Read(prior, n < 2 ? null : decisions[n - 2].Captured, rim);
                var encoded = VisualAvoidance.Encode(request.Sense, reading, trial.View == ViewMode.Full, trial.Variant);
                input = new(request, image, prior, reading, encoded, Stimulus(encoded));
            }
            var delivered = input.Delivered;
            if (delivered?.Tick != (tick == 0 ? (int?)null : tick - VisualSensor.Delay))
                throw new InvalidDataException("AF-04 camera latency");
            if (filter != null)
            {
                input = filter.Filter(input, out var sample);
                bearings!.Add(sample);
            }
            var pulses = input.Pulses;
            string? line = reader?.ReadLine();
            LandmarkBrain.Response? brain = null;
            if (trial.Driver == Pilot.Neural)
            {
                brain = worker != null ? worker.Step(id, n, pulses) :
                    JsonSerializer.Deserialize<AvoidDecision>(line ?? throw new EndOfStreamException(), Json)?.Brain
                    ?? throw new InvalidDataException("Missing AF-04 neural response");
                brain.Check(id, n);
            }
            var lateral = Steer(trial.Driver, input.Signal, pulses, brain, model, n);
            HeadingSample? heading = null;
            if (assist != null)
            {
                var nose = plane.Nose;
                heading = assist.Update(Math.Atan2(nose.X, -nose.Z), input.Signal[5] > 0, lateral);
                lateral = lateral with { Yaw = lateral.Yaw + heading.Correction };
            }
            var decision = input.Decide(lateral, brain);
            var applied = decision.Applied;
            Match(decision, line);
            if (heading != null)
            {
                Match(heading, reader?.ReadLine());
                headings!.Add(heading);
            }
            if (bearings != null) Match(bearings[^1], reader?.ReadLine());
            decisions.Add(decision);
            if (live != null && !live.Reply(request, applied)) throw new InvalidDataException("AF-04 reply");
            for (int i = 0; i < WindowSteps && end == null; i++)
            {
                var before = plane.Pos;
                if (live == null) plane.Advance(applied);
                else if (!live.TryStep()) throw new InvalidDataException("AF-04 clock stalled");
                tick++;
                LevelBaseline.CheckState(plane, 0, applied);
                end = Termination(plane, tick, horizon);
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
        return new(run, world, decisions, headings, bearings);
    }
}
