using System.Numerics;
using static FlightLab.Exploration;

namespace FlightLab;

internal enum Seat { A, B }
internal enum PairSignal { None, Invite, Reply, Leave }
internal readonly record struct Neighbour(bool Visible, float Azimuth, float Elevation, float Range);
internal readonly record struct PairSense(OpenSense Own, Neighbour Other, PairSignal Received);
internal readonly record struct PairRequest(Guid Run, Seat Seat, Guid Session, int Window, int Tick, PairSense Sense);
internal readonly record struct PairAction(Controls Axes, PairSignal Sent);

// A value snapshot owns no mutable Flight or solver handle. Only PairSense goes to a policy.
internal readonly record struct PairPose(Vector3 Position, Vector3 Velocity, Quaternion Attitude, OpenSense Local,
    Controls Applied, float Time)
{
    public static PairPose Capture(Flight f) => new(f.Pos, f.Vel, f.Att, OpenSense.Capture(f), f.Input, f.Time);

    public bool ValidAfter(PairPose prior) => Time == prior.Time + Flight.StepTime &&
        float.IsFinite(Position.LengthSquared()) && float.IsFinite(Velocity.LengthSquared()) &&
        Math.Abs(Attitude.LengthSquared() - 1) <= .0001f && float.IsFinite(Local.BodyRate.LengthSquared()) &&
        Local.Height == Position.Y && Local.Airspeed == Velocity.Length() && Local.Climb == Velocity.Y &&
        float.IsFinite(Local.Pitch) && float.IsFinite(Local.Bank) && Local.Throttle is >= 0 and <= 1 &&
        Local.Power is >= 0 and <= 1 && PairClock.ValidAxes(Applied);
}
internal sealed record PairTrack(Seat Seat, Func<int, PairPose> Sample);
internal interface IPairScene
{
    Flight Start(Seat seat);
    PairSense Observe(Seat seat, PairPose self, PairPose other);
}

internal sealed record PairFrame(int Tick, PairPose A, PairPose B, CoastGap Gap, OpenEnd? End)
{
    public PairPose At(Seat seat) => seat switch
    {
        Seat.A => A, Seat.B => B, _ => throw new ArgumentOutOfRangeException(nameof(seat))
    };
}

// Single-owner pump. A host can deliver replies in either order, including while frozen.
internal sealed class PairClock : IDisposable
{
    public const int Radius = 6, Range = 850, HalfAzimuth = 120, HalfElevation = 30;
    sealed class Slot(string root, Flight start)
    {
        public readonly Guid Session = Guid.NewGuid();
        public readonly Dynamics Solver = new(root);
        public Flight Plane = start;
        public PairRequest? Pending;
        public PairAction? Reply;
        public PairAction Held;
    }

    readonly Slot a, b;
    readonly int horizon;
    readonly bool reverse, signals;
    readonly PairTrack? track;
    readonly IPairScene? scene;
    readonly Action<Seat, Dynamics, Flight, Controls> integrate;
    public Guid Run { get; } = Guid.NewGuid();
    public PairFrame Frame { get; private set; }
    public int Tick => Frame.Tick;
    public int Windows => (Tick + WindowSteps - 1) / WindowSteps;
    public bool Paused { get; set; }
    public bool Reviewing { get; set; }
    public OpenEnd? End { get; private set; }
    public string? Failure { get; private set; }
    bool Frozen => Paused || Reviewing || End != null;

    Slot Get(Seat seat) => seat switch
    {
        Seat.A => a, Seat.B => b, _ => throw new ArgumentOutOfRangeException(nameof(seat))
    };
    public Guid Session(Seat seat) => Get(seat).Session;
    public static Seat Peer(Seat seat) => seat switch
    {
        Seat.A => Seat.B, Seat.B => Seat.A, _ => throw new ArgumentOutOfRangeException(nameof(seat))
    };

    public static Flight StartPlane(Seat seat, bool swap)
    {
        var f = Flight.Level();
        f.Pos.X = (seat == Seat.A) != swap ? -45 : 45;
        return f;
    }

    public PairClock(string root, int horizon, bool reverse = false, bool swap = false, bool signals = false,
        PairTrack? track = null, Action<Seat, Dynamics, Flight, Controls>? integrate = null, IPairScene? scene = null)
    {
        if (horizon <= 0) throw new ArgumentOutOfRangeException(nameof(horizon));
        if (track != null && (signals || !Enum.IsDefined(track.Seat)))
            throw new ArgumentException("MA-01 replays are silent and replace one seat");
        this.horizon = horizon;
        this.reverse = reverse;
        this.signals = signals;
        this.track = track;
        if (scene != null && (swap || signals)) throw new ArgumentException("Custom pair scenes own the starts and are silent");
        this.scene = scene;
        this.integrate = integrate ?? ((_, solver, plane, axes) => solver.Step(plane, axes));
        a = new(root, scene?.Start(Seat.A) ?? StartPlane(Seat.A, swap));
        b = new(root, scene?.Start(Seat.B) ?? StartPlane(Seat.B, swap));
        var first = PairPose.Capture(a.Plane);
        var second = PairPose.Capture(b.Plane);
        if (track != null && track.Sample(0) != (track.Seat == Seat.A ? first : second))
            throw new InvalidDataException("MA-01 track start mismatch");
        Frame = new(0, first, second, Sweep(first, second, first, second), null);
    }

    public static CoastGap Sweep(PairPose a0, PairPose b0, PairPose a1, PairPose b1)
    {
        static CoastPoint Center(PairPose p) => CoastPoint.FromPosition(p.Position);
        return CoastGap.Sweep("A-B", Center(a0) - Center(b0), Center(a1) - Center(b1), 2 * Radius, 0);
    }

    public static PairSense Observe(PairPose self, PairPose peer, PairSignal previous)
    {
        var delta = peer.Position - self.Position;
        var local = Vector3.Transform(delta, Quaternion.Conjugate(self.Attitude));
        float az = MathF.Atan2(local.X, -local.Z);
        float el = MathF.Atan2(local.Y, MathF.Sqrt(local.X * local.X + local.Z * local.Z));
        return delta.LengthSquared() <= Range * Range && MathF.Abs(az) <= HalfAzimuth * Flight.Rad &&
            MathF.Abs(el) <= HalfElevation * Flight.Rad
            ? new(self.Local, new(true, az, el, delta.Length()), previous)
            : new(self.Local, default, PairSignal.None);
    }

    public PairRequest? Request(Seat seat)
    {
        var slot = Get(seat);
        if (Frozen || Tick % WindowSteps != 0 || slot.Pending != null || track?.Seat == seat) return null;
        var peer = Peer(seat);
        // Held changes only on a joint commit, never when a reply arrives.
        var sense = scene?.Observe(seat, Frame.At(seat), Frame.At(peer))
            ?? Observe(Frame.At(seat), Frame.At(peer), Get(peer).Held.Sent);
        return slot.Pending = new(Run, seat, slot.Session, Tick / WindowSteps, Tick, sense);
    }

    internal static bool ValidAxes(Controls u)
    {
        static bool Axis(float x) => x is >= -1 and <= 1;
        return !u.Brake && Axis(u.Pitch) && Axis(u.Roll) && Axis(u.Yaw) && Axis(u.Thrust);
    }

    public bool Reply(Seat channel, PairRequest request, PairAction response)
    {
        if (End != null) return false;
        if (!Enum.IsDefined(channel)) return Fail("Unknown MA-01 reply channel");
        var slot = Get(channel);
        if (slot.Pending != request || slot.Reply != null || !ValidAxes(response.Axes) ||
            !Enum.IsDefined(response.Sent) || (!signals && response.Sent != PairSignal.None))
            return Fail($"Invalid reply for {channel} at {Tick}");
        slot.Reply = response;
        return true;
    }

    public void Timeout(PairRequest request)
    {
        var slot = Get(request.Seat);
        if (End == null && slot.Pending == request && slot.Reply == null)
            Fail($"Timeout for {request.Seat} at {Tick}");
    }

    public bool TryStep()
    {
        if (Frozen) return false;
        bool opening = Tick % WindowSteps == 0;
        bool Ready(Seat seat) => track?.Seat == seat || Get(seat).Reply != null;
        if (opening && (!Ready(Seat.A) || !Ready(Seat.B))) return false;
        int next = Tick + 1;

        (Flight Plane, PairPose Pose, OpenEnd? End) Candidate(Seat seat)
        {
            var slot = Get(seat);
            if (track?.Seat == seat)
            {
                var sample = track.Sample(next);
                if (!sample.ValidAfter(Frame.At(seat)))
                    throw new InvalidDataException("Invalid scripted pose or time");
                return (slot.Plane, sample, null);
            }
            var plane = slot.Plane.Copy();
            var axes = (opening ? slot.Reply!.Value : slot.Held).Axes;
            slot.Solver.Bind(plane, restore: true);
            integrate(seat, slot.Solver, plane, axes);
            LevelBaseline.CheckState(plane, 0, axes);
            var end = Termination(plane, next, null);
            if (plane.Time != slot.Plane.Time + Flight.StepTime || end == OpenEnd.Fault)
                throw new InvalidDataException($"Invalid Native step for {seat}");
            return (plane, PairPose.Capture(plane), end);
        }

        try
        {
            var first = Candidate(reverse ? Seat.B : Seat.A);
            var second = Candidate(reverse ? Seat.A : Seat.B);
            var (left, right) = reverse ? (second, first) : (first, second);
            var gap = Sweep(Frame.A, Frame.B, left.Pose, right.Pose);
            OpenEnd? end = gap.Metres <= 0 || left.End == OpenEnd.Contact || right.End == OpenEnd.Contact
                ? OpenEnd.Contact : left.End ?? right.End ?? (next == horizon ? OpenEnd.Complete : null);
            var frame = new PairFrame(next, left.Pose, right.Pose, gap, end);

            // Nothing above mutates either committed aircraft. Publish one complete step.
            a.Plane = left.Plane;
            b.Plane = right.Plane;
            if (opening) { Latch(a); Latch(b); }
            Frame = frame;
            End = end;
            return true;
        }
        catch (Exception error)
        {
            return Fail($"Step {next}: {error.Message}");
        }

        static void Latch(Slot slot)
        {
            slot.Held = slot.Reply.GetValueOrDefault();
            slot.Pending = null;
            slot.Reply = null;
        }
    }

    bool Fail(string message)
    {
        Failure = message;
        Interrupt(OpenEnd.Fault);
        return false;
    }

    public void Interrupt(OpenEnd reason)
    {
        if (reason is not (OpenEnd.Exit or OpenEnd.Fault or OpenEnd.Takeover))
            throw new ArgumentOutOfRangeException(nameof(reason));
        End ??= reason;
        a.Pending = b.Pending = null;
        a.Reply = b.Reply = null;
        a.Solver.Dispose();
        b.Solver.Dispose();
    }

    public void Dispose() => Interrupt(OpenEnd.Exit);
}
