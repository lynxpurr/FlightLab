using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

public readonly record struct TrafficPose(double X, double Height, double Z, double Vx, double Vz, double Bank)
{
    internal CoastPoint Center => new(X, Height, -Z);
}

// Heading is clockwise from -Z. The two straight legs are tangent to the circular arc.
public sealed record TurnSpec(string Id, int StartTick, int AnchorTick, int EndTick,
    [property: JsonPropertyName("x_m")] double XM, double HeightM,
    [property: JsonPropertyName("z_m")] double ZM, double SpeedMps, double HeadingDeg, double RateDegS);

public sealed class TurnTrack
{
    public TurnSpec Spec { get; }
    readonly TrafficPose[] arc;
    internal TurnTrack(TurnSpec spec)
    {
        Spec = spec;
        double angle = spec.HeadingDeg * Math.PI / 180;
        double rate = spec.RateDegS * Math.PI / 180;
        double radius = spec.SpeedMps / rate;
        arc = new TrafficPose[spec.EndTick - spec.StartTick + 1];
        for (int i = 0; i < arc.Length; i++)
        {
            double a = angle + (spec.StartTick + i - spec.AnchorTick) * rate / WindConfig.Hz;
            double roll = Math.Min(1, Math.Min(i, arc.Length - 1 - i) / (WindConfig.Hz * .5));
            arc[i] = new(spec.XM + radius * (Math.Cos(angle) - Math.Cos(a)), spec.HeightM,
                spec.ZM + radius * (Math.Sin(angle) - Math.Sin(a)),
                spec.SpeedMps * Math.Sin(a), -spec.SpeedMps * Math.Cos(a),
                Math.Atan(spec.SpeedMps * rate / 9.81) * roll);
        }
    }

    public TrafficPose At(int tick)
    {
        int k = Math.Clamp(tick, Spec.StartTick, Spec.EndTick);
        var p = arc[k - Spec.StartTick];
        double dt = (tick - k) / (double)WindConfig.Hz;
        return dt == 0 ? p : p with { X = p.X + p.Vx * dt, Z = p.Z + p.Vz * dt };
    }

    // Extrapolate the player's current ground velocity against the published traffic route.
    // Each curved segment uses the same 120 Hz chords as actual contact detection.
    internal CoastGap Predict(TrafficPlan plan, int tick, Vector3 pos, Vector3 vel)
    {
        var start = CoastPoint.FromPosition(pos) - At(tick).Center;
        var best = new CoastGap(Spec.Id, double.PositiveInfinity, 0, null);
        int last = tick + plan.LookaheadTicks;
        for (int k = tick; k < last;)
        {
            int next = k < Spec.StartTick ? Math.Min(last, Spec.StartTick) : k >= Spec.EndTick ? last : k + 1;
            double dt = (next - tick) / (double)WindConfig.Hz;
            var own = new CoastPoint(pos.X + vel.X * dt, pos.Y + vel.Y * dt, -pos.Z - vel.Z * dt);
            var end = own - At(next).Center;
            var gap = CoastGap.Sweep(Spec.Id, start, end, plan.PlayerRadiusM + plan.TrafficRadiusM, plan.RequiredClearanceM);
            if (gap.Metres < best.Metres)
                best = gap with { Fraction = (k - tick + gap.Fraction * (next - k)) / plan.LookaheadTicks };
            start = end;
            k = next;
        }
        return best;
    }
}

public sealed record TrafficMember(string Id, TrafficPose Pose, TrafficState State);

// A snapshot keeps independent per-aircraft histories. The aggregate may change its closest
// aircraft, forecast threat and historical minimum independently on any step.
public sealed class TrafficGroup : IEquatable<TrafficGroup>
{
    public IReadOnlyList<TrafficMember> Aircraft { get; }
    internal TrafficGroup(TrafficMember[] aircraft) => Aircraft = Array.AsReadOnly(aircraft);
    public bool Equals(TrafficGroup? other) => other != null && Aircraft.SequenceEqual(other.Aircraft);
    public override bool Equals(object? obj) => obj is TrafficGroup other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Aircraft.Count, Aircraft[0]);
}

public static class MultiTraffic
{
    public const string SuiteId = "approach-multi-v1";
    public const string FileName = SuiteId + ".json";
    sealed record Case(int Seed, string Name, int SourceSeed, string Expected, TurnSpec[] Turns);
    sealed record Schedule(string Suite, string Status, int PhysicsHz, Case[] Profiles);

    public static IReadOnlyList<WindProfile> Load(string root, IReadOnlyList<WindProfile> sources) =>
        Parse(File.ReadAllText(Path.Combine(root, "docs", FileName)), sources);

    internal static IReadOnlyList<WindProfile> Parse(string json, IReadOnlyList<WindProfile> sources)
    {
        Schedule d;
        try
        {
            d = JsonSerializer.Deserialize<Schedule>(json, WindConfig.Json) ?? throw new InvalidDataException("Missing traffic suite");
        }
        catch (JsonException ex) { throw new InvalidDataException($"Turning traffic {ex.Path}: {ex.Message}", ex); }
        if (d.Suite != SuiteId || d.Status != "sample" || d.PhysicsHz != WindConfig.Hz || d.Profiles.Length == 0)
            throw new InvalidDataException("Invalid multi-aircraft suite");
        var seeds = sources.Select(p => p.Seed).ToHashSet();
        var profiles = new List<WindProfile>();
        foreach (var p in d.Profiles)
        {
            if (p == null || p.Seed <= 0 || !seeds.Add(p.Seed) || string.IsNullOrWhiteSpace(p.Name) ||
                p.Expected is not ("Landed" or "GoAround") || p.Turns.Length == 0 || p.Turns.Any(a => a == null) ||
                sources.SingleOrDefault(s => s.Seed == p.SourceSeed) is not { Traffic: { } source } wind)
                throw new InvalidDataException("Invalid multi-aircraft sample or source seed");
            var tracks = new List<TurnTrack>();
            var ids = new HashSet<string> { "A" };
            foreach (var turn in p.Turns.OrderBy(t => t.Id, StringComparer.Ordinal))
            {
                if (turn.Id.Length != 1 || !char.IsAsciiLetterUpper(turn.Id[0]) || !ids.Add(turn.Id) ||
                    turn.StartTick < 0 || turn.StartTick >= turn.AnchorTick || turn.AnchorTick >= turn.EndTick ||
                    turn.EndTick > 55 * WindConfig.Hz || !double.IsFinite(turn.XM) || !double.IsFinite(turn.ZM) ||
                    !double.IsFinite(turn.HeightM) || turn.HeightM <= source.TrafficRadiusM ||
                    !double.IsFinite(turn.HeadingDeg) || turn.SpeedMps is <= 0 or > 250 ||
                    Math.Abs(turn.RateDegS) is < .01 or > 90)
                    throw new InvalidDataException($"Invalid turn or duplicate aircraft in {p.Seed}");
                var track = new TurnTrack(turn);
                if (track.At(turn.StartTick).Vz <= 0 || track.At(turn.EndTick).Vz <= 0 ||
                    Math.Abs(turn.RateDegS) * (turn.EndTick - turn.StartTick) / WindConfig.Hz >= 180)
                    throw new InvalidDataException("Expected an oncoming turn");
                tracks.Add(track);
            }
            var plan = source with { SourceSeed = p.SourceSeed, Turns = tracks.AsReadOnly() };
            var profile = new WindProfile(p.Seed, p.Name, wind.OffsetM, p.Expected == "GoAround", wind.Keys.ToArray())
                { Traffic = plan };
            var start = profile.Start().Weather!.Traffic!;
            if (start.FirstLoss != null || start.Group!.Aircraft.Any(a =>
                !double.IsFinite(a.State.Step.Gap.Metres) || !double.IsFinite(a.State.Forecast.Gap.Metres)))
                throw new InvalidDataException("Invalid multi-aircraft spawn");
            ValidateRoutes(plan);
            profiles.Add(profile);
        }
        return profiles.AsReadOnly();
    }

    // Check scripted aircraft against each other for the whole assisted approach window.
    static void ValidateRoutes(TrafficPlan plan)
    {
        var before = new CoastPoint[plan.Turns!.Count + 1];
        var after = new CoastPoint[before.Length];
        for (int tick = 0; tick <= 55 * WindConfig.Hz; tick++)
        {
            after[0] = new(plan.XAt(tick), plan.HeightM, -plan.ZM);
            for (int i = 1; i < after.Length; i++)
            {
                after[i] = plan.Turns[i - 1].At(tick).Center;
                for (int j = 0; j < i; j++)
                {
                    var end = after[i] - after[j];
                    var start = tick == 0 ? end : before[i] - before[j];
                    if (CoastGap.Sweep(plan.Id, start, end, 2 * plan.TrafficRadiusM, plan.RequiredClearanceM).Violation != null)
                        throw new InvalidDataException($"Conflicting scripted routes at step {tick}");
                }
            }
            (before, after) = (after, before);
        }
    }
}
