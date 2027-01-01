using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

public sealed record WindKey(int Tick, float XMps);

public sealed class WindProfile
{
    public int Seed { get; }
    public string Name { get; }
    public float OffsetM { get; }
    public bool ExpectClimb { get; }
    public IReadOnlyList<WindKey> Keys { get; }
    public TrafficPlan? Traffic { get; init; }

    internal WindProfile(int seed, string name, float offset, bool climb, WindKey[] keys)
    {
        Seed = seed;
        Name = name;
        OffsetM = offset;
        ExpectClimb = climb;
        Keys = Array.AsReadOnly(keys);
    }

    // Tick zero is the preview. Step k reads the wind at k before guidance and integration.
    public Vector3 At(int tick)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        for (int i = 1; i < Keys.Count; i++)
        {
            var b = Keys[i];
            if (tick >= b.Tick) continue;
            var a = Keys[i - 1];
            float fraction = (float)(tick - a.Tick) / (b.Tick - a.Tick);
            return new(float.Lerp(a.XMps, b.XMps, fraction), 0, 0);
        }
        return new(Keys[^1].XMps, 0, 0);
    }

    public Trial Trial => new(Name, Lesson.Approach, OffsetM, At(0).X, ExpectClimb: ExpectClimb);

    public Flight Start()
    {
        var f = Trial.Start();
        f.Weather = new(this, Traffic: Traffic?.Sample(0, null, f.Pos, f));
        return f;
    }
}

public sealed class WindConfig
{
    public const int Hz = 120;
    public const string FileName = "approach-wind-v1.json";
    sealed record Sample(int Seed, string Name, float OffsetM, string Expected, WindKey[] Keys);
    sealed record Suite([property: JsonPropertyName("suite")] string SuiteId, string Status, int PhysicsHz, int PreviewSeed, Sample[] Profiles);
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    public IReadOnlyList<WindProfile> Profiles { get; }
    public int PreviewIndex { get; }
    public WindProfile Select(int seed) => Profiles.SingleOrDefault(p => p.Seed == seed)
        ?? throw new ArgumentException($"Unknown wind seed {seed}", nameof(seed));

    public static WindConfig Load(string project) =>
        Parse(File.ReadAllText(Path.Combine(project, "docs", FileName)));

    internal static WindConfig Parse(string text)
    {
        try
        {
            return new(JsonSerializer.Deserialize<Suite>(text, Json) ?? throw new InvalidDataException("Missing wind suite"));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Wind profile {ex.Path}: {ex.Message}", ex);
        }
    }

    WindConfig(Suite data)
    {
        if (data.SuiteId != "approach-wind-v1" || data.PhysicsHz != Hz || data.Status != "sample")
            throw new InvalidDataException("Expected approach-wind-v1 samples at 120 Hz");
        var profiles = new List<WindProfile>();
        foreach (var p in data.Profiles)
        {
            if (p == null || profiles.Any(q => q.Seed == p.Seed))
                throw new InvalidDataException("Missing wind profile or duplicate seed");
            if (string.IsNullOrWhiteSpace(p.Name) || !float.IsFinite(p.OffsetM) ||
                p.Expected is not ("Landed" or "GoAround") || p.Keys.Length == 0)
                throw new InvalidDataException($"Invalid wind profile {p.Seed}");
            int previous = -1;
            foreach (var key in p.Keys)
            {
                if (key == null || key.Tick <= previous || (previous < 0 && key.Tick != 0) || !float.IsFinite(key.XMps))
                    throw new InvalidDataException($"Wind {p.Seed}: expected finite keys with increasing ticks from zero");
                previous = key.Tick;
            }
            profiles.Add(new(p.Seed, p.Name, p.OffsetM, p.Expected == "GoAround", p.Keys));
        }
        PreviewIndex = profiles.FindIndex(p => p.Seed == data.PreviewSeed);
        if (PreviewIndex < 0) throw new InvalidDataException("Missing wind preview seed");
        Profiles = profiles.AsReadOnly();
    }
}

public sealed record Touchdown(int Tick, float X, float Z, float Sink)
{
    public float DeltaZ => Z - Flight.LandingAimZ;
}
public sealed record EscapeDecision(int Tick, float X, float Height, string? TrafficId = null);
public sealed record Avoidance(int Tick, string TrafficId, float TargetX);

// Every field is immutable so a Flight.Copy can retain this exact point in the approach.
public sealed record WindRun(WindProfile Profile, int Tick = 0, Touchdown? Touch = null, EscapeDecision? Escape = null,
    TrafficState? Traffic = null, Avoidance? Avoid = null)
{
    internal WindRun Commit(Flight f, Vector3 start, Vector3? referenceStart)
    {
        int next = Tick + 1;
        var touch = Touch;
        if (touch == null && f.Ground) touch = new(next, f.Pos.X, f.Pos.Z, f.Sink);
        var escape = Escape;
        if (escape == null && f.Auto.Phase == Leg.Escape)
            escape = new(next, f.Pos.X, f.ApproachHeight, Traffic?.Conflict == true ? Traffic.Forecast.Gap.ObjectId : null);
        return new(Profile, next, touch, escape, Profile.Traffic?.Sample(next, Traffic, start, f, referenceStart),
            Avoid ?? f.Auto.Avoid);
    }
}
