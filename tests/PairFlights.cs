using FlightLab;
using static FlightLab.Exploration;
using static FlightLab.PairClock;

static partial class PairBatch
{
    const int Steps = 10 * 120, PulseWindow = 20;
    const float PulseYaw = .28f;
    sealed record Trial(string Name, bool ReverseSolve = false, bool ReverseReply = false, bool Swap = false,
        bool Signals = false, Seat? Script = null, Seat? Pulse = null);

    static IEnumerable<Trial> Plan()
    {
        foreach (bool radio in new[] { false, true })
        {
            string key = radio ? "signals" : "parallel";
            yield return new(key, Signals: radio);
            yield return new(key + "-solve", ReverseSolve: true, Signals: radio);
            yield return new(key + "-reply", ReverseReply: true, Signals: radio);
            yield return new(key + "-both", true, true, Signals: radio);
        }
        yield return new("swap", Swap: true);
        foreach (var actor in Enum.GetValues<Seat>())
        {
            yield return new($"{actor}-replay", Script: Peer(actor));
            yield return new($"{actor}-pulse", Pulse: actor);
            yield return new($"{actor}-control", Script: Peer(actor), Pulse: actor);
        }
    }

    sealed record Identity(Guid Run, Guid A, Guid B)
    {
        public Guid Session(Seat seat) => seat == Seat.A ? A : B;
    }
    sealed record Decision(PairRequest Request, Controls Raw, string YawSource, PairAction Response);
    sealed class History(Trial trial, Identity id)
    {
        public readonly Trial Case = trial;
        public readonly Identity Id = id;
        public readonly List<PairFrame> Frames = new(Steps + 1);
        readonly List<Decision> a = new(), b = new();
        public List<Decision> Log(Seat seat) => seat == Seat.A ? a : b;
        public PairPose Pose(Seat seat, int tick) => Frames[tick].At(seat);
    }

    // The rule sees one local slot. Run, seat, track type and perturbations stay outside.
    internal static (Controls Raw, Controls Applied) Rule(PairSense sense)
    {
        var n = sense.Other;
        float bias = n.Visible ? Math.Clamp((n.Range - 100) * .003f, -.09f, .09f) * MathF.Sin(n.Azimuth) : 0;
        return LandmarkControl.Combine(sense.Own, new Steering(-.4 * sense.Own.Bank, bias));
    }

    static Decision Decide(PairRequest request, Trial trial)
    {
        var (raw, axes) = Rule(request.Sense);
        bool pulse = trial.Pulse == request.Seat && request.Window == PulseWindow;
        if (pulse) axes.Yaw = PulseYaw;
        var sent = !trial.Signals || !request.Sense.Other.Visible ? PairSignal.None : request.Window switch
        {
            0 => PairSignal.Invite,
            1 when request.Sense.Received == PairSignal.Invite => PairSignal.Reply,
            2 when request.Sense.Received == PairSignal.Reply => PairSignal.Leave,
            _ => PairSignal.None
        };
        return new(request, raw, pulse ? "diagnostic" : "rule", new(axes, sent));
    }

    static History Fly(string root, Trial trial, History? baseline)
    {
        PairTrack? track = trial.Script is Seat s ? new(s, tick => baseline!.Pose(s, tick)) : null;
        using var clock = new PairClock(root, Steps, trial.ReverseSolve, trial.Swap, trial.Signals, track);
        var result = new History(trial, new(clock.Run, clock.Session(Seat.A), clock.Session(Seat.B)));
        result.Frames.Add(clock.Frame);
        Decision? Prepare(Seat seat)
        {
            if (seat == trial.Script) return null;
            var request = clock.Request(seat) ?? throw new InvalidOperationException("Missing MA-01 request");
            var decision = Decide(request, trial);
            result.Log(seat).Add(decision);
            return decision;
        }
        void Deliver(Decision? d)
        {
            if (d != null && !clock.Reply(d.Request.Seat, d.Request, d.Response))
                throw new InvalidOperationException(clock.Failure);
        }
        while (clock.End == null)
        {
            if (clock.Tick % WindowSteps == 0)
            {
                var first = Prepare(trial.ReverseSolve ? Seat.B : Seat.A);
                var second = Prepare(trial.ReverseSolve ? Seat.A : Seat.B);
                var a = trial.ReverseSolve ? second : first;
                var b = trial.ReverseSolve ? first : second;
                Deliver(trial.ReverseReply ? b : a);
                Deliver(trial.ReverseReply ? a : b);
            }
            if (!clock.TryStep()) throw new InvalidOperationException(clock.Failure ?? "MA-01 stalled");
            result.Frames.Add(clock.Frame);
        }
        if (clock.End != OpenEnd.Complete) throw new InvalidDataException($"MA-01 {trial.Name}: {clock.End}");
        return result;
    }

    // Offline reconstruction never calls the scheduler or trusts an action from the recording.
    static History Rebuild(Trial trial, Identity id, History? baseline)
    {
        var result = new History(trial, id);
        var a = StartPlane(Seat.A, trial.Swap);
        var b = StartPlane(Seat.B, trial.Swap);
        var initialA = PairPose.Capture(a);
        var initialB = PairPose.Capture(b);
        result.Frames.Add(new(0, initialA, initialB, Sweep(initialA, initialB, initialA, initialB), null));
        for (int k = 0; k < Steps; k++)
        {
            var before = result.Frames[k];
            int window = k / WindowSteps;
            PairPose Advance(Seat seat, Flight f)
            {
                if (trial.Script == seat) return baseline!.Pose(seat, k + 1);
                var log = result.Log(seat);
                if (k % WindowSteps == 0)
                {
                    var peer = Peer(seat);
                    var signal = trial.Signals && window > 0 ? result.Log(peer)[window - 1].Response.Sent : PairSignal.None;
                    var sense = Observe(before.At(seat), before.At(peer), signal);
                    log.Add(Decide(new(id.Run, seat, id.Session(seat), window, k, sense), trial));
                }
                var axes = log[window].Response.Axes;
                f.Advance(axes);
                LevelBaseline.CheckState(f, 0, axes);
                if (Termination(f, k + 1, null) != null) throw new InvalidDataException("Unexpected MA-01 terminal state");
                return PairPose.Capture(f);
            }
            var nextA = Advance(Seat.A, a);
            var nextB = Advance(Seat.B, b);
            var gap = Sweep(before.A, before.B, nextA, nextB);
            if (gap.Metres <= 0) throw new InvalidDataException("Unexpected MA-01 contact");
            result.Frames.Add(new(k + 1, nextA, nextB, gap, k + 1 == Steps ? OpenEnd.Complete : null));
        }
        return result;
    }
}
