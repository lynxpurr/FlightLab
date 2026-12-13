using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

// One scripted commuter flies a straight, level path. The source of time is WindRun.Tick.
public sealed record TrafficPlan(int WindSeed, int CrossingTick, double SpeedXMps, double HeightM, double ZM,
    double PlayerRadiusM, double TrafficRadiusM, double RequiredClearanceM, int LookaheadTicks)
{
    public string Id => "commuter";
    public double XAt(int tick) => SpeedXMps * (tick - (double)CrossingTick) / WindConfig.Hz;
    public double LookaheadSeconds => LookaheadTicks / (double)WindConfig.Hz;
    CoastPoint Center(int tick) => new(XAt(tick), HeightM, -ZM);

    CoastGap Gap(CoastPoint start, CoastPoint end) =>
        CoastGap.Sweep(Id, start, end, PlayerRadiusM + TrafficRadiusM, RequiredClearanceM);

    // Use only the committed position and ground velocity. No future controls or solver steps.
    internal CoastGap Predict(int tick, Vector3 pos, Vector3 vel)
    {
        var r = CoastPoint.FromPosition(pos) - Center(tick);
        var end = new CoastPoint(r.X + (vel.X - SpeedXMps) * LookaheadSeconds,
            r.H + vel.Y * LookaheadSeconds, r.S - vel.Z * LookaheadSeconds);
        return Gap(r, end);
    }

    internal TrafficState Sample(int tick, TrafficState? previous, Vector3 start, Flight f, Vector3? referenceStart = null)
    {
        var before = Center(Math.Max(0, tick - 1));
        var after = Center(tick);
        TrafficRange Measure(Vector3 a, Vector3 b) =>
            new(tick, Gap(CoastPoint.FromPosition(a) - before, CoastPoint.FromPosition(b) - after));
        var step = Measure(start, f.Pos);
        var closest = previous == null || step.Gap.Metres < previous.Closest.Gap.Metres ? step : previous.Closest;
        var firstLoss = previous?.FirstLoss ?? (step.Gap.Violation == null ? null : step);
        var contact = previous?.ContactTick ?? (step.Gap.Violation == CoastViolation.Contact ? tick : (int?)null);
        var forecast = new TrafficRange(tick, Predict(tick, f.Pos, f.Vel));
        var alert = previous?.FirstAlert ?? (forecast.Gap.Violation == null ? null : forecast);
        var shadow = previous?.ReferenceClosest;
        int? shadowContact = previous?.ReferenceContactTick;
        if (referenceStart is { } from && f.Reference is { } reference)
        {
            var other = Measure(from, reference.Pos);
            if (shadow == null || other.Gap.Metres < shadow.Gap.Metres) shadow = other;
            if (other.Gap.Violation == CoastViolation.Contact) shadowContact ??= tick;
        }
        return new(after.X, step, closest, firstLoss, contact, forecast, alert, shadow, shadowContact);
    }

    // Keep observing the pass even if the aircraft reaches climb height before the crossing.
    public bool Passed(float z) => z < ZM - PlayerRadiusM - TrafficRadiusM - RequiredClearanceM;
}

public sealed record TrafficRange(int Tick, CoastGap Gap);
public sealed record TrafficState(double X, TrafficRange Step, TrafficRange Closest, TrafficRange? FirstLoss,
    int? ContactTick, TrafficRange Forecast, TrafficRange? FirstAlert, TrafficRange? ReferenceClosest, int? ReferenceContactTick)
{
    public bool Conflict => Forecast.Gap.Violation != null;
}

public static class ApproachTraffic
{
    public const string SuiteId = "approach-traffic-v1";
    public const string FileName = SuiteId + ".json";
    sealed record Case(int Seed, string Name, int CrossingTick, string Expected);
    sealed record Schedule(string Suite, string Status, int PhysicsHz, int WindSeed, double PlayerRadiusM,
        double TrafficRadiusM, double RequiredClearanceM, int LookaheadTicks, double SpeedXMps,
        double HeightM, [property: JsonPropertyName("z_m")] double ZM, Case[] Profiles);

    public static IReadOnlyList<WindProfile> Load(string project, WindConfig wind) =>
        Parse(File.ReadAllText(Path.Combine(project, "docs", FileName)), wind);

    internal static IReadOnlyList<WindProfile> Parse(string json, WindConfig wind)
    {
        Schedule d;
        try
        {
            d = JsonSerializer.Deserialize<Schedule>(json, WindConfig.Json) ?? throw new InvalidDataException("Missing traffic suite");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Approach traffic {ex.Path}: {ex.Message}", ex);
        }

        var source = wind.Profiles.SingleOrDefault(p => p.Seed == d.WindSeed);
        static bool Positive(double value) => value > 0 && double.IsFinite(value);
        if (d.Suite != SuiteId || d.Status != "sample" || d.PhysicsHz != WindConfig.Hz || d.Profiles.Length == 0 ||
            source == null || !Positive(d.PlayerRadiusM) || !Positive(d.TrafficRadiusM) || !Positive(d.RequiredClearanceM) ||
            d.LookaheadTicks <= 0 || !Positive(Math.Abs(d.SpeedXMps)) || !double.IsFinite(d.HeightM) ||
            d.HeightM <= d.TrafficRadiusM || !double.IsFinite(d.ZM) || d.ZM >= source.Start().Pos.Z || d.ZM <= Flight.LandingAimZ)
            throw new InvalidDataException("Invalid approach traffic geometry, clock or source wind");

        var result = new List<WindProfile>();
        foreach (var item in d.Profiles)
        {
            if (item == null || item.Seed <= 0 || string.IsNullOrWhiteSpace(item.Name) ||
                item.Expected is not ("Landed" or "GoAround") || item.CrossingTick <= 0 ||
                wind.Profiles.Any(p => p.Seed == item.Seed) || result.Any(p => p.Seed == item.Seed))
                throw new InvalidDataException("Invalid approach traffic sample or duplicate seed");
            var plan = new TrafficPlan(source.Seed, item.CrossingTick, d.SpeedXMps, d.HeightM, d.ZM,
                d.PlayerRadiusM, d.TrafficRadiusM, d.RequiredClearanceM, d.LookaheadTicks);
            var profile = new WindProfile(item.Seed, item.Name, source.OffsetM, item.Expected == "GoAround", source.Keys.ToArray())
                { Traffic = plan };
            var spawn = profile.Start().Weather!.Traffic!;
            if (!double.IsFinite(spawn.Step.Gap.Metres) || !double.IsFinite(spawn.Forecast.Gap.Metres) || spawn.FirstLoss != null)
                throw new InvalidDataException($"Invalid initial separation for {item.Seed}");
            result.Add(profile);
        }
        return result.AsReadOnly();
    }
}
