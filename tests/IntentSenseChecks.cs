using System.Security.Cryptography;
using System.Text;
using FlightLab;

// Typed synthetic observations only. No flight state, scene generation or scoring.
static class IntentSenseChecks
{
    const string Version = "FLY-007/sense-draft-v1";
    const float Az = MathF.PI / 3, El = MathF.PI / 6;
    readonly record struct Marker(bool Visible, float? Azimuth = null, float? Elevation = null);
    readonly record struct Observation(string Version, int Tick, float Bank, float Y, float Z, Marker Tower, Marker Arch);

    static byte[] Encode(Observation obs, (byte A, byte B) cue, int tick)
    {
        if (obs.Version != Version || obs.Tick != tick || tick < 0 || tick % 6 != 0 || cue.A + cue.B > 1)
            throw new InvalidDataException("Unexpected version, time or cue");

        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream);
        void Number(float value, float limit)
        {
            if (!float.IsFinite(value) || MathF.Abs(value) > limit)
                throw new InvalidDataException("Invalid synthetic scalar");
            output.Write(value == 0 ? 0f : value);
        }
        void Landmark(Marker marker)
        {
            if (marker.Visible != marker.Azimuth.HasValue || marker.Visible != marker.Elevation.HasValue)
                throw new InvalidDataException("Visibility and angles disagree");
            output.Write(marker.Visible);
            if (!marker.Visible) return;
            Number(marker.Azimuth!.Value, Az);
            Number(marker.Elevation!.Value, El);
        }
        output.Write(cue.A);
        output.Write(cue.B);
        Number(obs.Bank, MathF.PI);
        Number(obs.Y, float.MaxValue);
        Number(obs.Z, float.MaxValue);
        Landmark(obs.Tower);
        Landmark(obs.Arch);
        return stream.ToArray();
    }

    // §12.4.12. Use hand-constructed field types only. No capture, projection or flight.
    static Marker ReadMarker(Bearing b)
    {
        if (b.Visible) return new(true, b.Azimuth, b.Elevation);
        if (b != default) throw new InvalidDataException("Hidden bearing has non-default angles");
        return new(false);
    }

    static Observation Lateral(OpenRequest request, Panorama scene)
    {
        var local = request.Sense;
        return new(Version, request.Tick, local.Bank, local.BodyRate.Y, local.BodyRate.Z,
            ReadMarker(scene.Spire), ReadMarker(scene.Arch));
    }

    static (float Height, float Airspeed, float Climb, float X, float Throttle) Longitudinal(OpenSense s)
        => (s.Height, s.Airspeed, s.Climb, s.BodyRate.X, s.Throttle);

    static void CheckFields()
    {
        OpenSense own = new(200, 84, -3, .0625f, .25f, new(.75f, -.125f, .5f), .375f, .625f);
        OpenRequest request = new(Guid.Empty, 0, 0, own);
        Panorama view = new(new(true, -Az, El), new(true, Az, -El));
        Observation expected = new(Version, 0, .25f, -.125f, .5f, new(true, -Az, El), new(true, Az, -El));
        if (Exploration.WindowSteps != 6 || Lateral(request, view) != expected ||
            Longitudinal(own) != (200f, 84f, -3f, .75f, .375f))
            throw new InvalidDataException("Unexpected local field or axis order");

        var changed = own with { Height = 250, Airspeed = 82, Climb = 0, BodyRate = new(-1, -.125f, .5f),
            Throttle = .75f, Pitch = -.25f, Power = .5f };
        if (Lateral(request with { Sense = changed }, view) != expected ||
            Longitudinal(changed) != (250f, 82f, 0f, -1f, .75f))
            throw new InvalidDataException("Auxiliary fields changed lateral input");

        var next = own with { Bank = -.25f, BodyRate = new(.75f, .125f, -.5f), Pitch = 0, Power = 0 };
        var actual = Lateral(request with { Window = 1, Tick = 6, Sense = next }, new(default, new(true, 0, 0)));
        Observation second = new(Version, 6, -.25f, .125f, -.5f, new(false), new(true, 0, 0));
        if (actual != second || Longitudinal(next) != Longitudinal(own) ||
            Convert.ToHexStringLower(Encode(actual, (1, 0), 6)) != "0100000080be0000003e000000bf00010000000000000000")
            throw new InvalidDataException("Hidden and centered slots or auxiliary input disagree");

        try { ReadMarker(new(false, Az, 0)); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("Stale hidden angles accepted");
    }

    public static void Run(string[] options)
    {
        CheckFields();
        Marker center = new(true, 0, -0f);
        Marker[] markers = [new(false), center, new(true, -Az, El), new(true, Az, -El)];
        (byte, byte)[] cues = [(1, 0), (0, 1), (0, 0)];
        Observation baseline = new(Version, 0, .25f, -.125f, .5f, center, center);
        var lines = new StringBuilder();
        void Append(byte[] sample) => lines.Append(Convert.ToHexStringLower(sample)).Append('\n');
        foreach (int t in new[] { 0, 6 })
        foreach (var cue in cues)
        foreach (var tower in markers)
        foreach (var arch in markers)
            Append(Encode(baseline with { Tick = t, Tower = tower, Arch = arch }, cue, t));

        (float Limit, Func<float, Observation> Set)[] fields = [
            (MathF.PI, v => baseline with { Bank = v }),
            (Az, v => baseline with { Tower = center with { Azimuth = v } }),
            (El, v => baseline with { Tower = center with { Elevation = v } }),
            (Az, v => baseline with { Arch = center with { Azimuth = v } }),
            (El, v => baseline with { Arch = center with { Elevation = v } })
        ];
        foreach (var (limit, set) in fields)
        foreach (int sign in new[] { 1, -1 })
        {
            Append(Encode(set(sign * MathF.BitDecrement(limit)), (1, 0), 0));
            Append(Encode(set(sign * limit), (1, 0), 0));
            Reject(set(sign * MathF.BitIncrement(limit)), (1, 0));
            lines.Append("reject\n");
        }
        Reject(baseline with { Tick = 6 }, (1, 0));
        Reject(baseline with { Version = "FLY-007/frame-v1" }, (1, 0));
        Reject(baseline with { Tower = new(false, 0, 0) }, (1, 0));
        Reject(baseline with { Arch = new(true, 0) }, (1, 0));
        Reject(baseline with { Y = float.PositiveInfinity }, (0, 0));
        Reject(baseline with { Z = float.NaN }, (0, 1));
        Reject(baseline, (1, 1));

        byte[] raw = Encoding.ASCII.GetBytes(lines.ToString());
        string hash = Convert.ToHexStringLower(SHA256.HashData(raw));
        if (options is ["--verify", var source])
        {
            var saved = File.ReadAllBytes(source);
            int common = raw.AsSpan().CommonPrefixLength(saved);
            if (common != raw.Length || common != saved.Length)
            {
                int line = raw.AsSpan(0, common).Count((byte)'\n') + 1;
                throw new InvalidDataException($"Input byte mismatch on line {line}");
            }
        }
        if (hash != "c1fe233db9e577e9e697b433abf486cf813e2886a43c8e5ddca182e01d25cb2a")
            throw new InvalidDataException($"Unexpected synthetic input digest {hash}");
        if (options is ["--write", var path])
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                file.Write(raw);
            if (!File.ReadAllBytes(path).SequenceEqual(raw))
                throw new InvalidDataException("Saved input vectors differ");
        }
        Console.WriteLine($"PASS FLY-007 synthetic input: 96 grid, 20 boundary, 10 rejected {hash}");
    }

    static void Reject(Observation obs, (byte, byte) cue)
    {
        try { Encode(obs, cue, 0); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("Invalid input accepted");
    }
}
