using System.Numerics;

namespace FlightLab;

// The observer advances the scripted object on the same 120 Hz time base as
// the aircraft. Only the renderer may read this record on the control path.
internal sealed record VisualObstacle(string Name, Vector3 Centre, Vector3 Velocity, float Radius)
{
    public Vector3 At(int tick)
    {
        // Round only the final position, not the tick-to-seconds conversion.
        double time = tick / 120.0;
        return new((float)(Centre.X + Velocity.X * time), (float)(Centre.Y + Velocity.Y * time),
            (float)(Centre.Z + Velocity.Z * time));
    }

    public CoastGap Gap(Vector3 before, Vector3 after, int tick) =>
        CoastGap.Sweep(Name, CoastPoint.FromPosition(before) - CoastPoint.FromPosition(At(tick - 1)),
            CoastPoint.FromPosition(after) - CoastPoint.FromPosition(At(tick)), Radius + PairClock.Radius, 0);
}

internal enum VisualVariant { Original, Rim, Wide }

internal static class VisualAvoidance
{
    // This is a hand-authored repulsion code, not a property learned by AF-02.
    // Keep the same 18 signed pulse channels and the frozen two-axis readout.
    public static double[] Encode(OpenSense own, VisualReading? image, bool motion,
        VisualVariant variant = VisualVariant.Original)
    {
        var x = LandmarkControl.Encode(own, default);
        if (image == null) return x;
        var eyes = new[] { image.Left, image.Right }.OfType<EyeReading>().ToArray();
        if (eyes.Length == 0) return x;
        double offset = eyes.Average(e => e.X) - VisualSensor.Width / 2.0;
        double width = variant == VisualVariant.Wide ? VisualSensor.Width / 2.0 : 20;
        double strength = Math.Min(1, eyes.Average(e => e.Area) / 8) * Math.Max(0, 1 - Math.Abs(offset) / width);
        x[0] = Math.Abs(offset) < .05 ? 0 : -Math.Sign(offset) * strength;
        x[5] = 1;
        x[7] = 1 - 2 * eyes.Average(e => e.Y) / VisualSensor.Height;
        if (!motion) return x;
        var dx = eyes.Average(e => (double?)e.Flow?.X ?? (variant == VisualVariant.Rim ? e.EdgeX : null));
        if (dx.HasValue)
        {
            x[1] = -Math.Clamp(dx.Value / 3, -1, 1);
            x[6] = 1;
        }
        x[8] = Math.Clamp(eyes.Average(e => e.AreaChange ?? 0) / 8, -1, 1);
        return x;
    }
}
