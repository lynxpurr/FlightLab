using System.Numerics;

namespace FlightLab;

// AF-01 has no target, gates, traffic, reward or automatic steering. The observer
// owns the bounds and the clock. Only local measurements leave the simulation.
internal readonly record struct OpenSense(float Height, float Airspeed, float Climb, float Pitch,
    float Bank, Vector3 BodyRate, float Throttle, float Power)
{
    public static OpenSense Capture(Flight f) =>
        new(f.Pos.Y, f.Speed, f.Vel.Y, f.Pitch, f.Bank, f.Omega, f.Throttle, f.Power);
}

internal readonly record struct OpenRequest(Guid Session, int Window, int Tick, OpenSense Sense);
internal enum OpenEnd { Complete, Boundary, Contact, Takeover, Fault, Exit }

internal sealed class Exploration : IDisposable
{
    public const int WindowSteps = 6;
    public const int ShortSteps = 60 * 120;
    public const int HalfWidth = 10_000;
    readonly Dynamics physics;
    readonly int? horizon;
    readonly Guid session = Guid.NewGuid();
    OpenRequest? pending;
    Controls? reply;
    Controls held;

    public Guid Session => session;
    public Flight Plane { get; }
    public int Tick { get; private set; }
    public int Windows { get; private set; }
    public OpenEnd? End { get; private set; }
    public bool Paused { get; set; }
    public bool Reviewing { get; set; }
    bool Frozen => End != null || Paused || Reviewing;

    public static Flight Start(int heading)
    {
        if (heading is not (-15 or 15)) throw new ArgumentOutOfRangeException(nameof(heading));
        var f = Flight.Level();
        f.Att = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -heading * Flight.Rad));
        f.Vel = 100 * f.Nose;
        return f;
    }

    public Exploration(string root, int heading, int? horizon = ShortSteps)
    {
        if (horizon is <= 0) throw new ArgumentOutOfRangeException(nameof(horizon));
        this.horizon = horizon;
        Plane = Start(heading);
        physics = new Dynamics(root);
        physics.Bind(Plane);
        LevelBaseline.CheckState(Plane, 0, default);
    }

    public OpenRequest? Request()
    {
        if (Frozen || Tick % WindowSteps != 0 || pending != null) return null;
        return pending = new OpenRequest(session, Windows, Tick, OpenSense.Capture(Plane));
    }

    // A reply may arrive during pause or review. It is applied only at the next commit.
    public bool Reply(OpenRequest request, Controls action)
    {
        if (End != null || pending != request || reply != null) return false;
        if (action.Brake || !Axis(action.Pitch) || !Axis(action.Roll) || !Axis(action.Yaw) || !Axis(action.Thrust))
        {
            Interrupt(OpenEnd.Fault);
            throw new InvalidDataException("AF-01 requires four finite normalized axes");
        }
        reply = action;
        return true;

        static bool Axis(float u) => u is >= -1 and <= 1;
    }

    public bool TryStep()
    {
        if (Frozen) return false;
        if (Tick % WindowSteps == 0)
        {
            if (reply == null) return false;
            held = reply.Value;
            pending = null;
            reply = null;
            Windows++;
        }
        physics.Step(Plane, held);
        LevelBaseline.CheckState(Plane, 0, held);
        Tick++;
        End = Termination(Plane, Tick, horizon);
        return true;
    }

    public static OpenEnd? Termination(Flight f, int tick, int? horizon)
    {
        if (f.Ground || f.Landed || f.Contacts > 0 || f.Pos.Y <= Flight.Wheel) return OpenEnd.Contact;
        if (f.End) return OpenEnd.Fault;
        if (Math.Abs(f.Pos.X) > HalfWidth || Math.Abs(f.Pos.Z) > HalfWidth) return OpenEnd.Boundary;
        return tick == horizon ? OpenEnd.Complete : null;
    }

    public void Interrupt(OpenEnd reason)
    {
        if (reason is not (OpenEnd.Takeover or OpenEnd.Fault or OpenEnd.Exit))
            throw new ArgumentOutOfRangeException(nameof(reason));
        End ??= reason;
        pending = null;
        reply = null;
    }

    public void Dispose()
    {
        Interrupt(OpenEnd.Exit);
        physics.Dispose();
    }
}
