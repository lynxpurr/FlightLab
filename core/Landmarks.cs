using System.Numerics;

namespace FlightLab;

// AF-02 synthetic coastal beacons. Positions and experiment labels stay with the
// observer. A masked slot has no angle, range, location or identity of a layout.
internal enum Arrangement { Both, Empty, Swapped, SpireOnly, ArchOnly }
internal readonly record struct Bearing(bool Visible, float Azimuth, float Elevation);
internal readonly record struct Panorama(Bearing Spire, Bearing Arch);
internal readonly record struct LandmarkScene(Vector3? Spire, Vector3? Arch)
{
    public static LandmarkScene Create(int heading, Arrangement variant, bool demonstration)
    {
        var initial = Exploration.Start(heading);
        Vector3 Site(float x, float z) =>
            initial.Pos + initial.Right * (Math.Sign(heading) * x) + initial.Nose * z;
        var a = demonstration ? Site(250, 1150) : Site(180, 1350);
        var b = demonstration ? Site(-130, 1450) : Site(-180, 1350);
        return variant switch
        {
            Arrangement.Both => new(a, b),
            Arrangement.Empty => default,
            Arrangement.Swapped => new(b, a),
            Arrangement.SpireOnly => new(a, null),
            Arrangement.ArchOnly => new(null, b),
            _ => throw new ArgumentOutOfRangeException(nameof(variant))
        };
    }

    public static Bearing Project(Vector3 origin, Quaternion attitude, Vector3? site)
    {
        if (site == null) return default;
        var delta = site.Value - origin;
        if (delta.LengthSquared() > 850 * 850) return default;
        var v = Vector3.Transform(delta, Quaternion.Conjugate(attitude));
        if (v.Z >= 0) return default;
        float az = MathF.Atan2(v.X, -v.Z);
        float el = MathF.Atan2(v.Y, MathF.Sqrt(v.X * v.X + v.Z * v.Z));
        return MathF.Abs(az) <= 60 * Flight.Rad && MathF.Abs(el) <= 30 * Flight.Rad
            ? new(true, az, el) : default;
    }

    public Panorama See(Flight f) => new(Project(f.Pos, f.Att, Spire), Project(f.Pos, f.Att, Arch));
}

internal readonly record struct Steering(double Roll, double Yaw);

internal static class LandmarkControl
{
    public static double[] Encode(OpenSense local, Panorama scene)
    {
        static double Scale(float value, double limit) => Math.Clamp(value / limit, -1, 1);
        return [
            Scale(scene.Spire.Azimuth, 1), Scale(scene.Arch.Azimuth, 1), Scale(local.Bank, .5),
            Scale(local.BodyRate.Y, .2), Scale(local.BodyRate.Z, .6),
            scene.Spire.Visible ? 1 : 0, scene.Arch.Visible ? 1 : 0,
            Scale(scene.Spire.Elevation, .5), Scale(scene.Arch.Elevation, .5)
        ];
    }

    // Signed, symmetric quantization, up to eight pulses per 50 ms window.
    public static int[] Stimulus(double[] signal)
    {
        if (signal.Length != 9 || !signal.All(x => Math.Abs(x) <= 1))
            throw new InvalidDataException("Invalid AF-02 signal");
        int[] counts = new int[18];
        for (int i = 0; i < signal.Length; i++)
            counts[2 * i + (signal[i] < 0 ? 1 : 0)] = (int)Math.Round(Math.Abs(signal[i]) * 8);
        return counts;
    }

    public static double[] Differences(int[] counts)
    {
        if (counts.Length != 18 || counts.Any(n => n is < 0 or > 23))
            throw new InvalidDataException("Expected 18 AF-02 counts");
        return Enumerable.Range(0, 9).Select(i => (counts[2 * i] - counts[2 * i + 1]) / 8.0).ToArray();
    }

    // The demonstrator has the same local inputs. Its preference is explicit.
    public static Steering Teacher(double[] x)
    {
        double bearing = x[0] + .35 * x[1];
        return new(.46 * bearing - .35 * x[2] + .11 * x[4], .58 * bearing + .07 * x[3]);
    }

    public static Steering Fixed(int[] counts)
    {
        var x = Differences(counts);
        return new(.22 * (x[0] + x[1]) - .2 * x[2], .35 * (x[0] + x[1]));
    }

    // No horizontal information enters the pitch/throttle controller.
    public static (Controls Raw, Controls Applied) Combine(OpenSense local, Steering lateral)
    {
        float climb = Math.Clamp(.25f * (600 - local.Height), -7, 7);
        float pitch = .045f * (climb - local.Climb) - .06f * local.BodyRate.X;
        float lever = Math.Clamp(Trim + .035f * (100 - local.Airspeed) + .009f * climb, 0, 1);
        var raw = new Controls(pitch, (float)lateral.Roll, (float)lateral.Yaw, 5 * (lever - local.Throttle), false);
        static float Limit(float x) => float.IsFinite(x) ? Math.Clamp(x, -1, 1) :
            throw new InvalidDataException("Nonfinite AF-02 command");
        return (raw, new(Limit(raw.Pitch), Limit(raw.Roll), Limit(raw.Yaw), Limit(raw.Thrust), false));
    }

    static readonly float Trim = Flight.Level().Throttle;
}
