using FlightLab;
using static FlightLab.Exploration;
using static FlightLab.PairClock;

static partial class CompanionBatch
{
    enum Trial { Off, AOnly, BOnly, Both }
    static bool Enabled(Trial trial, Seat seat) => trial == Trial.Both ||
        trial == (seat == Seat.A ? Trial.AOnly : Trial.BOnly);

    sealed record Identity(Guid Run, Guid A, Guid B);
    sealed record Decision(PairRequest Request, CompanionMemory? History, double[] Signal,
        int[] Pulses, Steering Lateral, Controls Raw, Controls Applied);

    static Decision Teach(PairRequest request, CompanionMemory? history)
    {
        var signal = CompanionMemory.Encode(request.Sense, history);
        var steering = LandmarkControl.Teacher(signal);
        var (raw, applied) = LandmarkControl.Combine(request.Sense.Own, steering);
        return new(request, history, signal, LandmarkControl.Stimulus(signal), steering, raw, applied);
    }

    // Each clock owns two independent histories. Compute tentative updates
    // with the replies, but publish neither until both solvers commit.
    sealed class Teachers(PairClock clock, Trial trial)
    {
        readonly Decision?[] staged = new Decision?[2];
        readonly Decision?[] committed = new Decision?[2];
        public Decision? Last(Seat seat) => committed[(int)seat];

        public bool Prepare(Seat seat)
        {
            if (clock.Request(seat) is not { } request) return false;
            var history = CompanionMemory.Observe(Enabled(trial, seat), Last(seat)?.History, request.Sense.Other);
            var next = Teach(request, history);
            if (!clock.Reply(seat, request, new(next.Applied, PairSignal.None))) return false;
            staged[(int)seat] = next;
            return true;
        }

        public bool TryStep()
        {
            bool opening = clock.Tick % WindowSteps == 0;
            if (opening && (staged[0] == null || staged[1] == null)) return false;
            if (!clock.TryStep()) return false;
            if (opening)
            {
                (committed[0], committed[1]) = (staged[0], staged[1]);
                Array.Clear(staged);
            }
            return true;
        }
    }

    sealed class Trace(Identity id, PairFrame initial)
    {
        public readonly Identity Id = id;
        public readonly List<PairFrame> Frames = [initial];
        public readonly List<Decision> A = [], B = [];
        public List<Decision> Log(Seat seat) => seat == Seat.A ? A : B;
    }

    static Trace Fly(string root, Trial trial, bool reverse = false, bool swap = false)
    {
        using var clock = new PairClock(root, ShortSteps, reverse: reverse, scene: new TwinScene(true, true, swap));
        var pair = new Teachers(clock, trial);
        var run = new Trace(new(clock.Run, clock.Session(Seat.A), clock.Session(Seat.B)), clock.Frame);
        var first = reverse ? Seat.B : Seat.A;
        while (clock.End == null)
        {
            bool opening = clock.Tick % WindowSteps == 0;
            if ((opening && (!pair.Prepare(first) || !pair.Prepare(Peer(first)))) || !pair.TryStep())
                throw new InvalidDataException($"MA-04 stalled at {clock.Tick}: {clock.Failure}");
            if (opening)
            {
                run.A.Add(pair.Last(Seat.A)!);
                run.B.Add(pair.Last(Seat.B)!);
            }
            run.Frames.Add(clock.Frame);
        }
        return run;
    }

    // Independent of PairClock, the incremental cache and all recorded commands.
    // Recover the last sighting by searching rebuilt local observations only.
    static Trace Rebuild(Trial trial, Identity id)
    {
        var scene = new TwinScene(true, true, false);
        var a = scene.Start(Seat.A);
        var b = scene.Start(Seat.B);
        var left = PairPose.Capture(a);
        var right = PairPose.Capture(b);
        var run = new Trace(id, new(0, left, right, Sweep(left, right, left, right), null));

        void Decide(Seat seat, Guid session, PairPose self, PairPose peer)
        {
            var log = run.Log(seat);
            var marker = LandmarkScene.Project(self.Position, self.Attitude, peer.Position);
            var sense = new PairSense(self.Local, new(marker.Visible, marker.Azimuth, marker.Elevation, 0), PairSignal.None);
            var request = new PairRequest(id.Run, seat, session, log.Count, log.Count * WindowSteps, sense);
            CompanionMemory? memory = null;
            if (Enabled(trial, seat))
            {
                if (marker.Visible) memory = new(marker.Azimuth, 0);
                else
                {
                    for (int age = 1; age <= Math.Min(log.Count, CompanionMemory.Lifetime); age++)
                    {
                        var old = log[^age].Request.Sense.Other;
                        if (!old.Visible) continue;
                        memory = new(old.Azimuth, age);
                        break;
                    }
                }
            }
            log.Add(Teach(request, memory));
        }

        for (int step = 1; step <= ShortSteps; step++)
        {
            if ((step - 1) % WindowSteps == 0)
            {
                Decide(Seat.A, id.A, left, right);
                Decide(Seat.B, id.B, right, left);
            }
            a.Advance(run.A[^1].Applied);
            b.Advance(run.B[^1].Applied);
            LevelBaseline.CheckState(a, 0, run.A[^1].Applied);
            LevelBaseline.CheckState(b, 0, run.B[^1].Applied);
            var nextA = PairPose.Capture(a);
            var nextB = PairPose.Capture(b);
            var gap = Sweep(left, right, nextA, nextB);
            var endA = Termination(a, step, null);
            var endB = Termination(b, step, null);
            OpenEnd? end = gap.Metres <= 0 || endA == OpenEnd.Contact || endB == OpenEnd.Contact
                ? OpenEnd.Contact : endA ?? endB ?? (step == ShortSteps ? OpenEnd.Complete : null);
            run.Frames.Add(new(step, nextA, nextB, gap, end));
            if (end != null) break;
            left = nextA;
            right = nextB;
        }
        return run;
    }
}
