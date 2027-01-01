using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

public sealed record LevelCase(string Id, float DeltaHeightM = 0, float DeltaAirspeedMps = 0,
    float HeadingDeg = 0, float BankDeg = 0, [property: JsonPropertyName("wind_x_mps")] float WindXMps = 0,
    IReadOnlyList<int>? WindTicks = null)
{
    // k is the source tick of a transition. The resulting state is numbered k + 1.
    public float WindAt(int k) => WindTicks is [var start, var stop] && k >= start && k < stop ? WindXMps : 0;
}

public sealed class LevelSuite
{
    public const string FileName = "flybrain-level-v1.json";
    public const string Sha256 = "056DB00C5A707792F160B4500265972289841DB9985ABABFCCEC884C4F0B7114";

    sealed record Config(string Spec, string Suite, int PhysicsHz, int ControlHz, double BrainSecondsPerSimSecond,
        int DurationTicks, int ScoreFromTickExclusive, LevelAxes Target, string Initial, int[] Seeds,
        string[] DiagnosticOnly, LevelCase[] Cases, LevelAxes MaxFinalRmse, LevelAxes MaxFullAbsError,
        int MinPassTotal, int MinPassPerCase, int MinExtraPassesVsEachControl);

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    readonly Config data;
    public IReadOnlyList<LevelCase> Cases { get; }
    public IReadOnlyList<int> Seeds { get; }
    public int PhysicsHz => data.PhysicsHz;
    public int ControlHz => data.ControlHz;
    public int ControlTicks => PhysicsHz / ControlHz;
    public int Duration => data.DurationTicks;
    public int ScoreAfter => data.ScoreFromTickExclusive;
    public LevelAxes Target => data.Target;
    public LevelAxes FinalLimit => data.MaxFinalRmse;
    public LevelAxes FullLimit => data.MaxFullAbsError;
    public int MinTotal => data.MinPassTotal;
    public int MinPerCase => data.MinPassPerCase;
    public bool Diagnostic(string id) => data.DiagnosticOnly.Contains(id);

    LevelSuite(Config config)
    {
        data = config;
        Seeds = Array.AsReadOnly(data.Seeds);
        Cases = Array.AsReadOnly(data.Cases.Select(c => c.WindTicks == null ? c :
            c with { WindTicks = Array.AsReadOnly(c.WindTicks.ToArray()) }).ToArray());
    }

    public static LevelSuite Load(string project) => Parse(File.ReadAllBytes(Path.Combine(project, "docs", FileName)));

    public static LevelSuite Parse(ReadOnlySpan<byte> bytes)
    {
        var d = JsonSerializer.Deserialize<Config>(bytes, Options) ?? throw new InvalidDataException("Missing level suite");
        if (d.Spec != "FLY-001" || d.Suite != "level-v1" || d.Initial != "Flight.Level" ||
            d.PhysicsHz <= 0 || 1f / d.PhysicsHz != Flight.StepTime || d.ControlHz <= 0 ||
            d.PhysicsHz % d.ControlHz != 0 || d.DurationTicks % (d.PhysicsHz / d.ControlHz) != 0 ||
            d.ScoreFromTickExclusive < 0 || d.ScoreFromTickExclusive >= d.DurationTicks)
            throw new InvalidDataException("Invalid level protocol or clock");
        if (d.DiagnosticOnly is not ["trim"] || d.Cases.Any(c => c == null || string.IsNullOrWhiteSpace(c.Id)) ||
            d.Cases.Select(c => c.Id).Distinct().Count() != d.Cases.Length || !d.Cases.Any(c => c.Id == "trim") ||
            d.Seeds.Distinct().Count() != d.Seeds.Length || d.MinPassPerCase <= 0 || d.MinPassPerCase > d.Seeds.Length ||
            d.MinPassTotal <= 0 || d.MinPassTotal > (d.Cases.Length - d.DiagnosticOnly.Length) * d.Seeds.Length)
            throw new InvalidDataException("Invalid level cases, seeds or denominator");
        foreach (var c in d.Cases)
        {
            if (c.WindTicks == null ? c.WindXMps != 0 :
                c.WindTicks is not [var a, var b] || a < 0 || a >= b || b > d.DurationTicks || c.WindXMps == 0)
                throw new InvalidDataException($"Invalid wind interval for {c.Id}");
        }
        // A structurally valid edit must not silently redefine an existing benchmark.
        if (Convert.ToHexString(SHA256.HashData(bytes)) != Sha256)
            throw new InvalidDataException("level-v1 SHA-256 mismatch. Restore the frozen UTF-8/LF suite or version the change.");
        return new(d);
    }

    public Flight Start(LevelCase c)
    {
        if (!Cases.Contains(c)) throw new ArgumentException("Unknown level case", nameof(c));
        return InitialState(c);
    }

    internal Flight InitialState(LevelCase c)
    {
        var f = Flight.Level();
        f.Auto = f.Suspended = default;
        f.Pos.Y = (float)Target.HeightM + c.DeltaHeightM;
        float yaw = ((float)Target.HeadingDeg + c.HeadingDeg) * Flight.Rad;
        float bank = ((float)Target.BankDeg + c.BankDeg) * Flight.Rad;
        f.Att = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -bank));
        f.Wind = Vector3.Zero;
        f.Vel = f.Nose * ((float)Target.AirspeedMps + c.DeltaAirspeedMps);
        return f;
    }

    internal static double Wrap(double radians) =>
        radians - 2 * Math.PI * Math.Floor((radians + Math.PI) / (2 * Math.PI));

    public LevelObservation Observe(Flight f) => new(Target.HeightM - f.Pos.Y, Target.AirspeedMps - f.Speed,
        Wrap(Target.HeadingDeg * Math.PI / 180 - Math.Atan2(f.Nose.X, -f.Nose.Z)),
        f.Vel.Y, f.Pitch, f.Bank, f.Omega.X, f.Omega.Y, f.Omega.Z, f.Alpha, f.Throttle, f.Power);

    public LevelAxes Errors(LevelObservation o) => new(o.HeightErrorM, o.SpeedErrorMps, o.HeadingErrorRad * 180 / Math.PI,
        Target.BankDeg - o.BankRad * 180 / Math.PI);
}

// Policy inputs deliberately omit case, seed, tick, future wind and aircraft handles.
public readonly record struct LevelObservation(double HeightErrorM, double SpeedErrorMps, double HeadingErrorRad,
    double VerticalMps, double PitchRad, double BankRad, double OmegaX, double OmegaY, double OmegaZ,
    double AlphaRad, double Throttle, double Power)
{
    public double[] Values() => [HeightErrorM, SpeedErrorMps, HeadingErrorRad, VerticalMps, PitchRad, BankRad,
        OmegaX, OmegaY, OmegaZ, AlphaRad, Throttle, Power];
}
