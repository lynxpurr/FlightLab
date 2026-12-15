using System.Numerics;

namespace FlightLab;

// Observer-only measurements. Visibility comes from the last applied control
// window, not from re-projecting a marker at the display or camera frame rate.
internal readonly record struct TwinSight(bool Visible, int? LostTick, int Returns)
{
    public TwinSight Observe(PairRequest request)
    {
        bool now = request.Sense.Other.Visible;
        return new(now, LostTick ?? (Visible && !now ? request.Tick : null),
            Returns + (!Visible && now && LostTick.HasValue ? 1 : 0));
    }
}

internal readonly record struct TwinObservation(double Minimum, double Seconds, int NearestTick, TwinSight A, TwinSight B)
{
    public static TwinObservation Start(PairFrame frame) => new(frame.Gap.Metres, 0, 0, default, default);

    public TwinObservation Next(PairFrame frame, TwinLive.Decision[] pair)
    {
        var next = this;
        if (frame.Gap.Metres < Minimum)
            next = next with { Minimum = frame.Gap.Metres, NearestTick = frame.Tick,
                Seconds = (frame.Tick - 1 + frame.Gap.Fraction) / 120 };
        if ((frame.Tick - 1) % Exploration.WindowSteps == 0)
            next = next with { A = A.Observe(pair[0].Request), B = B.Observe(pair[1].Request) };
        return next;
    }

    public static float Heading(PairPose pose)
    {
        var forward = Vector3.Transform(-Vector3.UnitZ, pose.Attitude);
        return MathF.Atan2(forward.X, -forward.Z) / Flight.Rad;
    }

    public static bool Approaching(PairFrame f) =>
        Vector3.Dot(f.A.Position - f.B.Position, f.A.Velocity - f.B.Velocity) < 0;
}
