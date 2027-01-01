using FlightLab;
using System.Text.Json;
using static FlightLab.Exploration;
using static FlightLab.PairClock;
using static ExplorationBatch;

static partial class EncounterBatch
{
    const int Steps = 8 * 120, PulseWindow = 20;
    const float PulseYaw = .65f;
    enum Driver { Teacher, Neural, Direct }
    enum Mode { Masked, Live, Replay, PilotPulse, PilotControl, NpcPulse, NpcControl }
    sealed record Trial(int Heading, Driver Driver, Mode Mode)
    {
        public string Name() => $"{Heading}-{Driver}-{Mode}";
        public EncounterScene Scene() => new(Heading, Mode == Mode.Masked);
        public Seat? Script() => Mode switch
        {
            Mode.Replay or Mode.PilotControl => Scene().Npc,
            Mode.NpcControl => Scene().Pilot,
            _ => null
        };
        public Seat? Pulse() => Mode switch
        {
            Mode.PilotPulse or Mode.PilotControl => Scene().Pilot,
            Mode.NpcPulse or Mode.NpcControl => Scene().Npc,
            _ => null
        };
    }
    sealed record Id(Guid Run, Guid A, Guid B)
    {
        public Guid For(Seat seat) => seat == Seat.A ? A : B;
    }
    sealed record Command(PairRequest Request, Panorama? Marker, double[]? Signal, int[]? Pulses,
        LandmarkBrain.Response? Brain, Controls Raw, string RollSource, string YawSource, Controls Applied);
    sealed record Receipt(Trial Case, Id Id, string Hash, PairBatch.Stats Stats, int PilotWindows, int NpcWindows);
    sealed class History(Trial trial)
    {
        public readonly Trial Case = trial;
        public readonly List<PairFrame> Frames = new(Steps + 1);
        public readonly List<Command> Pilot = new(), Npc = new();
        public List<Command> Log(Seat seat) => seat == Case.Scene().Pilot ? Pilot : Npc;
    }

    static Trial[] Plan(bool neural)
    {
        Driver[] drivers = neural ? [Driver.Neural, Driver.Direct] : [Driver.Teacher];
        return (from h in new[] { 15, -15 } from d in drivers from m in Enum.GetValues<Mode>()
            select new Trial(h, d, m)).ToArray();
    }

    static Command Decide(Trial trial, PairRequest request, Baseline? baseline, LandmarkBrain? worker, string? saved)
    {
        var local = request.Sense;
        Panorama? marker = null;
        double[]? signal = null;
        int[]? pulses = null;
        LandmarkBrain.Response? brain = null;
        Controls raw, applied;
        string source = "parallel-v1";
        if (request.Seat == trial.Scene().Pilot)
        {
            marker = EncounterScene.View(local);
            signal = LandmarkControl.Encode(local.Own, marker.Value);
            pulses = LandmarkControl.Stimulus(signal);
            if (trial.Driver == Driver.Neural)
            {
                string session = request.Session.ToString("N");
                brain = worker != null ? worker.Step(session, request.Window, pulses) :
                    JsonSerializer.Deserialize<Command>(saved ?? throw new InvalidDataException("Missing MA-02 window"), Json)?.Brain
                    ?? throw new InvalidDataException("Missing MA-02 neural response");
                brain.Check(session, request.Window);
            }
            var steering = trial.Driver == Driver.Teacher ? LandmarkControl.Teacher(signal)
                : baseline!.Readout.FromCounts(brain?.Counts ?? pulses);
            (raw, applied) = LandmarkControl.Combine(local.Own, steering);
            source = trial.Driver.ToString();
        }
        else (raw, applied) = PairBatch.Rule(local);
        bool pulse = request.Window == PulseWindow && trial.Pulse() == request.Seat;
        if (pulse) applied.Yaw = PulseYaw * Math.Sign(trial.Heading) * (request.Seat == trial.Scene().Pilot ? -1 : 1);
        return new(request, marker, signal, pulses, brain, raw, source, pulse ? "diagnostic" : source, applied);
    }

    static (History History, Receipt Receipt) FlightLog(string root, string batch, Trial trial, History? live,
        Baseline? baseline, LandmarkBrain? worker, Receipt? prior)
    {
        bool replay = prior != null;
        string file = Path.Combine(batch, trial.Name() + ".jsonl");
        if (replay && (prior!.Case != trial || Hash(file) != prior.Hash))
            throw new InvalidDataException($"Changed MA-02 log {trial.Name()}");
        using var input = replay ? File.OpenText(file) : null;
        using var output = replay ? null : new StreamWriter(File.Open(file, FileMode.CreateNew));
        var scene = trial.Scene();
        var script = trial.Script();
        PairTrack? track = script is Seat s ? new(s, tick => live!.Frames[tick].At(s)) : null;
        using var clock = replay ? null : new PairClock(root, Steps, reverse: trial.Heading < 0, track: track, scene: scene);
        var id = prior?.Id ?? new Id(clock!.Run, clock.Session(Seat.A), clock.Session(Seat.B));
        var run = new History(trial);
        var a = scene.Start(Seat.A);
        var b = scene.Start(Seat.B);
        var pa = PairPose.Capture(a);
        var pb = PairPose.Capture(b);
        var start = new PairFrame(0, pa, pb, Sweep(pa, pb, pa, pb), null);
        if (clock != null && clock.Frame != start) throw new InvalidDataException("MA-02 start mismatch");
        if (trial.Driver == Driver.Neural && script != scene.Pilot) worker?.Reset(id.For(scene.Pilot).ToString("N"));

        void Match<T>(T value, string? line)
        {
            if (!replay) output!.WriteLine(Encode(value));
            else if (Encode(value) != line)
                throw new InvalidDataException($"MA-02 replay mismatch {trial.Name()} near step {run.Frames.Count}");
        }
        void Commit(PairFrame frame)
        {
            Match(frame, input?.ReadLine());
            run.Frames.Add(frame);
        }
        void Control(Seat seat, PairFrame frame)
        {
            if (seat == script) return;
            var sense = scene.Observe(seat, frame.At(seat), frame.At(Peer(seat)));
            var req = new PairRequest(id.Run, seat, id.For(seat), frame.Tick / WindowSteps, frame.Tick, sense);
            if (clock != null && clock.Request(seat) != req) throw new InvalidDataException("MA-02 snapshot mismatch");
            var line = input?.ReadLine();
            var cmd = Decide(trial, req, baseline, worker, line);
            if (clock != null && !clock.Reply(seat, req, new(cmd.Applied, PairSignal.None)))
                throw new InvalidDataException(clock.Failure);
            Match(cmd, line);
            run.Log(seat).Add(cmd);
        }
        PairPose Advance(Seat seat, Flight plane, int next)
        {
            if (seat == script) return live!.Frames[next].At(seat);
            var axes = run.Log(seat)[^1].Applied;
            plane.Advance(axes);
            LevelBaseline.CheckState(plane, 0, axes);
            if (Termination(plane, next, null) != null) throw new InvalidDataException("MA-02 aircraft terminated early");
            return PairPose.Capture(plane);
        }

        Commit(start);
        for (int k = 0; k < Steps; k++)
        {
            var before = run.Frames[k];
            if (k % WindowSteps == 0)
            {
                try { Control(Seat.A, before); Control(Seat.B, before); }
                catch { clock?.Interrupt(OpenEnd.Fault); throw; }
            }
            if (clock != null)
            {
                if (!clock.TryStep() || clock.End != (k + 1 == Steps ? OpenEnd.Complete : null))
                    throw new InvalidDataException($"MA-02 {trial.Name()} step {k + 1}: {clock.Failure ?? clock.End?.ToString()}");
                Commit(clock.Frame);
            }
            else
            {
                // Replay derives each command from the previous committed world. It
                // never feeds recorded axes or positions into the live aircraft.
                pa = Advance(Seat.A, a, k + 1);
                pb = Advance(Seat.B, b, k + 1);
                var gap = Sweep(before.A, before.B, pa, pb);
                if (gap.Metres <= 0) throw new InvalidDataException("MA-02 unexpected contact");
                Commit(new(k + 1, pa, pb, gap, k + 1 == Steps ? OpenEnd.Complete : null));
            }
        }
        if (input is { EndOfStream: false }) throw new InvalidDataException("Extra MA-02 record");
        output?.Close();
        var receipt = new Receipt(trial, id, prior?.Hash ?? Hash(file), PairBatch.Measure(run.Frames),
            run.Pilot.Count, run.Npc.Count);
        if (prior != null && receipt != prior) throw new InvalidDataException("MA-02 outcome mismatch");
        return (run, receipt);
    }
}
