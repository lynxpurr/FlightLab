using FlightLab;
using System.Diagnostics;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Exploration;
using static FlightLab.PairClock;

static partial class TwinBatch
{
    const int PairSteps = TwinScene.Steps, SoloSteps = 2400;
    enum Trial { Solo, Isolated, Reset, Blind, AOnly, BOnly, Both, Order, Swap, Binding, Direct }
    static Trial[] Plan(bool neural) => neural ? Enum.GetValues<Trial>() :
        [Trial.Blind, Trial.AOnly, Trial.BOnly, Trial.Both, Trial.Order, Trial.Swap];
    static bool Individual(Trial t) => t is Trial.Solo or Trial.Isolated or Trial.Reset;
    static TwinScene Scene(Trial t) => new(t is not (Trial.Blind or Trial.BOnly),
        t is not (Trial.Blind or Trial.AOnly), t == Trial.Swap);
    static (int Heading, Arrangement Layout) Reference(Trial t, Seat seat) =>
        (t == Trial.Reset) != (seat == Seat.A) ? (15, Arrangement.SpireOnly) : (-15, Arrangement.Empty);
    sealed record Id(Guid Run, Guid A, Guid? B);
    sealed record Receipt(Trial Trial, Id Id, string World, string A, string? B, PairBatch.Stats? Stats);
    sealed record Frame(int Tick, PairPose A, PairPose? B, CoastGap? Gap, OpenEnd? End);
    sealed class Trace
    {
        public readonly List<Frame> Frames = new();
        public readonly List<Sample> A = new(), B = new();
        public List<Sample> Log(Seat seat) => seat == Seat.A ? A : B;
        public PairPose At(Seat seat, int step) => seat == Seat.A ? Frames[step].A : Frames[step].B!.Value;
    }

    // Only saved neural counts may drive offline verification. Every other field
    // is reconstructed, including each local observation and raw control.
    sealed class Ledger : IDisposable
    {
        readonly string file;
        readonly StreamReader? input;
        readonly StreamWriter? output;
        int line;
        public Ledger(string dir, string name, bool verify, string? digest)
        {
            file = Path.Combine(dir, name + ".jsonl");
            if (!verify) output = new StreamWriter(File.Open(file, FileMode.CreateNew));
            else
            {
                if (!File.Exists(file) || Hash(file) != digest) throw new InvalidDataException($"MA-03 log {name}");
                input = File.OpenText(file);
            }
        }
        public string? Read() => input?.ReadLine();
        public void Match<T>(T item, string? saved)
        {
            line++;
            if (output != null) output.WriteLine(Encode(item));
            else if (saved != Encode(item)) throw new InvalidDataException($"MA-03 replay mismatch {Path.GetFileName(file)}:{line}");
        }
        public long Finish()
        {
            output?.Close();
            if (input is { EndOfStream: false }) throw new InvalidDataException("Extra MA-03 record");
            return new FileInfo(file).Length;
        }
        public string Digest() => Hash(file);
        public void Dispose() { input?.Dispose(); output?.Dispose(); }
    }

    sealed record Pending(OpenRequest Request, Panorama View, double[] Signal, int[] Pulses, string? Saved);
    sealed record Answer(LandmarkBrain.Response? Brain, double Milliseconds);

    static async Task<Answer> Ask(Pending p, LandmarkBrain? worker, bool neural)
    {
        long start = Stopwatch.GetTimestamp();
        LandmarkBrain.Response? brain = null;
        if (neural)
        {
            string session = p.Request.Session.ToString("N");
            brain = worker != null ? await worker.StepAsync(session, p.Request.Window, p.Pulses).ConfigureAwait(false)
                : JsonSerializer.Deserialize<Sample>(p.Saved ?? throw new InvalidDataException("Missing MA-03 reply"), Json)?.Brain
                    ?? throw new InvalidDataException("Missing MA-03 neural evidence");
            brain.Check(session, p.Request.Window);
        }
        return new(brain, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    static Sample Decode(Pending p, Answer reply, Baseline? model)
    {
        var steering = model == null ? LandmarkControl.Teacher(p.Signal) :
            model.Readout.FromCounts(reply.Brain?.Counts ?? p.Pulses);
        var (raw, applied) = LandmarkControl.Combine(p.Request.Sense, steering);
        return new(p.Request, p.View, p.Signal, p.Pulses, reply.Brain, steering, raw, applied);
    }

    static Sample Normalize(Sample s) => s with { Request = s.Request with { Session = default },
        Brain = s.Brain == null ? null : s.Brain with { Session = "" } };

    static (Trace Trace, Receipt Receipt, Timing Timing) FlightRun(string root, string batch, Trial t, Baseline? model,
        LandmarkBrain? first, LandmarkBrain? second, Receipt? prior, Timing? timing)
    {
        bool replay = prior != null, isolated = Individual(t), solo = t == Trial.Solo;
        bool neural = model != null && t != Trial.Direct;
        int steps = isolated ? SoloSteps : PairSteps;
        string dir = Path.Combine(batch, t.ToString());
        if (!replay) Directory.CreateDirectory(dir);
        using var world = new Ledger(dir, "world", replay, prior?.World);
        using var logA = new Ledger(dir, "A", replay, prior?.A);
        using var logB = solo ? null : new Ledger(dir, "B", replay, prior?.B);
        if (Directory.EnumerateFileSystemEntries(dir).Count() != (solo ? 2 : 3))
            throw new InvalidDataException("Unexpected MA-03 log");
        var scene = Scene(t);
        var refA = Reference(t, Seat.A);
        var refB = Reference(t, Seat.B);
        var soloA = isolated ? model!.Neural[refA] : null;
        var soloB = isolated && !solo ? model!.Neural[refB] : null;
        using var clock = replay || isolated ? null : new PairClock(root, steps, reverse: t == Trial.Order, scene: scene);
        using var singleA = !replay && isolated ? new Exploration(root, refA.Heading, steps) : null;
        using var singleB = !replay && isolated && !solo ? new Exploration(root, refB.Heading, steps) : null;
        var a = singleA?.Plane ?? (isolated ? Start(refA.Heading) : scene.Start(Seat.A));
        var b = singleB?.Plane ?? (isolated ? Start(refB.Heading) : scene.Start(Seat.B));
        var id = prior?.Id ?? new Id(clock?.Run ?? Guid.NewGuid(), clock?.Session(Seat.A) ?? singleA!.Session,
            clock?.Session(Seat.B) ?? singleB?.Session);
        var run = new Trace();
        if (t == Trial.Binding) (first, second) = (second, first);
        if (!neural) first = second = null;
        first?.Reset(id.A.ToString("N"));
        if (!solo) second?.Reset(id.B!.Value.ToString("N"));
        var markersA = isolated ? LandmarkScene.Create(refA.Heading, refA.Layout, false) : default;
        var markersB = isolated ? LandmarkScene.Create(refB.Heading, refB.Layout, false) : default;
        using var meter = replay ? null : new Meter(first, second);

        void Save(Frame frame)
        {
            if (isolated && frame.Tick > 0 && (frame.A.Position != soloA!.Positions[frame.Tick - 1] ||
                !solo && frame.B!.Value.Position != soloB!.Positions[frame.Tick - 1]))
                throw new InvalidDataException("MA-03 isolated trajectory changed");
            world.Match(frame, world.Read());
            run.Frames.Add(frame);
        }
        Frame Snapshot(int k)
        {
            if (clock != null)
            {
                var f = clock.Frame;
                if (f.Tick != k) throw new InvalidDataException("MA-03 shared clock drift");
                return new(k, f.A, f.B, f.Gap, f.End);
            }
            var left = PairPose.Capture(a);
            var right = PairPose.Capture(b);
            CoastGap? gap = isolated ? null : k == 0 ? Sweep(left, right, left, right) :
                Sweep(run.Frames[^1].A, run.Frames[^1].B!.Value, left, right);
            if (gap?.Metres <= 0) throw new InvalidDataException("MA-03 unexpected contact");
            return new(k, left, solo ? null : right, gap, k == steps ? OpenEnd.Complete : null);
        }
        Save(Snapshot(0));

        for (int k = 0; k < steps; k += WindowSteps)
        {
            var frame = run.Frames[^1];
            PairRequest? pairA = null, pairB = null;
            Pending Prepare(Seat seat)
            {
                bool left = seat == Seat.A;
                var pose = left ? frame.A : frame.B!.Value;
                var req = new OpenRequest(left ? id.A : id.B!.Value, k / WindowSteps, k, pose.Local);
                Panorama view;
                if (isolated)
                {
                    if (!replay && (left ? singleA : singleB)!.Request() != req)
                        throw new InvalidDataException("MA-03 isolated window mismatch");
                    view = left ? markersA.See(a) : markersB.See(b);
                }
                else
                {
                    var sense = scene.Observe(seat, pose, left ? frame.B!.Value : frame.A);
                    var pair = new PairRequest(id.Run, seat, req.Session, req.Window, k, sense);
                    if (clock != null && clock.Request(seat) != pair)
                        throw new InvalidDataException("MA-03 paired window mismatch");
                    if (left) pairA = pair; else pairB = pair;
                    view = EncounterScene.View(sense);
                }
                var signal = LandmarkControl.Encode(req.Sense, view);
                return new(req, view, signal, LandmarkControl.Stimulus(signal), (left ? logA : logB)!.Read());
            }

            void Apply(Seat seat, Pending p, Answer answer)
            {
                bool left = seat == Seat.A;
                var sample = Decode(p, answer, model);
                if (isolated && Encode(Normalize(sample)) != Encode(Normalize((left ? soloA : soloB)!.Decisions[k / WindowSteps])))
                    throw new InvalidDataException($"MA-03 {seat} failed to reproduce AF-02 window {k / WindowSteps}");
                (left ? logA : logB)!.Match(sample, p.Saved);
                run.Log(seat).Add(sample);
                if (replay) return;
                bool accepted = clock != null ?
                    clock.Reply(seat, (left ? pairA : pairB)!.Value, new(sample.Applied, PairSignal.None)) :
                    (left ? singleA : singleB)!.Reply(p.Request, sample.Applied);
                if (!accepted) throw new InvalidDataException("MA-03 rejected response");
            }

            var pa = Prepare(Seat.A);
            var pb = solo ? null : Prepare(Seat.B);
            bool reverse = t == Trial.Order;
            long start = Stopwatch.GetTimestamp();
            // Start both exchanges before awaiting either. Only the clock owner
            // validates and latches actions, even if the second worker finishes first.
            var one = reverse ? Ask(pb!, second, neural) : Ask(pa, first, neural);
            var two = solo ? null : reverse ? Ask(pa, first, neural) : Ask(pb!, second, neural);
            try
            {
                if (two != null) Task.WhenAll(one, two).GetAwaiter().GetResult();
                var ra = (reverse ? two! : one).GetAwaiter().GetResult();
                var rb = (reverse ? one : two)?.GetAwaiter().GetResult();
                meter?.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds, ra.Milliseconds, rb?.Milliseconds);
                if (reverse) Apply(Seat.B, pb!, rb!);
                Apply(Seat.A, pa, ra);
                if (!solo && !reverse) Apply(Seat.B, pb!, rb!);
            }
            catch { clock?.Interrupt(OpenEnd.Fault); throw; }

            for (int i = 1; i <= WindowSteps; i++)
            {
                int next = k + i;
                void Step(Flight plane, Exploration? flight, Controls axes)
                {
                    if (flight == null) plane.Advance(axes);
                    else if (!flight.TryStep()) throw new InvalidDataException("MA-03 isolated clock stalled");
                    LevelBaseline.CheckState(plane, 0, axes);
                    if (Termination(plane, next, null) != null) throw new InvalidDataException("MA-03 early termination");
                }
                if (clock != null)
                {
                    if (!clock.TryStep() || clock.End != (next == steps ? OpenEnd.Complete : null))
                        throw new InvalidDataException($"MA-03 {t} step {next}: {clock.Failure ?? clock.End?.ToString()}");
                }
                else
                {
                    Step(a, singleA, run.A[^1].Applied);
                    if (!solo) Step(b, singleB, run.B[^1].Applied);
                }
                Save(Snapshot(next));
            }
        }
        long bytes = world.Finish(), bytesA = logA.Finish(), bytesB = logB?.Finish() ?? 0;
        var measured = timing ?? meter!.Finish(bytes, bytesA, bytesB);
        ValidateTiming(measured, steps / WindowSteps, bytes, bytesA, bytesB, neural);
        var stats = isolated ? null : PairBatch.Measure(run.Frames.Select(f =>
            new PairFrame(f.Tick, f.A, f.B!.Value, f.Gap!.Value, f.End)).ToArray());
        var receipt = new Receipt(t, id, world.Digest(), logA.Digest(), logB?.Digest(), stats);
        if (prior != null && prior != receipt) throw new InvalidDataException("MA-03 receipt mismatch");
        return (run, receipt, measured);
    }
}
