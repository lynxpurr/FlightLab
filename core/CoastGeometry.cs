using System.Numerics;

namespace FlightLab;

// Metres, with positive S along the course. Keep geometric thresholds in double precision.
public readonly record struct CoastPoint(double X, double H, double S)
{
    public static CoastPoint FromPosition(Vector3 position) => new(position.X, position.Y, -position.Z);

    public CoastPoint Mirror(int sign) => new(X * sign, H, S);

    public static CoastPoint operator -(CoastPoint a, CoastPoint b) => new(a.X - b.X, a.H - b.H, a.S - b.S);
    public double Dot(CoastPoint other) => X * other.X + H * other.H + S * other.S;

    public CoastPoint Lerp(CoastPoint end, double fraction) =>
        new(double.Lerp(X, end.X, fraction), double.Lerp(H, end.H, fraction), double.Lerp(S, end.S, fraction));
}

public enum CoastViolation
{
    Contact, InsufficientClearance, MissedGate, OutOfBounds, Takeover, FlightFailure,
    SolverFault, Timeout, IncompleteWindow, UnstableFinish
}
public readonly record struct CoastGap(string ObjectId, double Metres, double Fraction, CoastViolation? Violation)
{
    // Player minus traffic at each end of the interval, in metres.
    internal static CoastGap Sweep(string id, CoastPoint start, CoastPoint end, double radii, double clearance)
    {
        var delta = end - start;
        double lengthSquared = delta.Dot(delta);
        double fraction = lengthSquared == 0 ? 0 : Math.Clamp(-start.Dot(delta) / lengthSquared, 0, 1);
        var offset = start.Lerp(end, fraction);
        double gap = Math.Sqrt(offset.Dot(offset)) - radii;
        CoastViolation? violation = gap <= 0 ? CoastViolation.Contact :
            gap < clearance ? CoastViolation.InsufficientClearance : null;
        return new(id, gap, fraction, violation);
    }
}
public readonly record struct CoastCrossing(int Tick, CoastPoint Point, string? GateId);
public record CoastGate(string Id, CoastPoint Center);
public enum CoastKind { Solid, Traffic, Drifter }
public sealed record CoastSphere(string Id, CoastPoint Center, double Radius,
    CoastKind Kind = CoastKind.Solid, CoastPoint Velocity = default);

// Keyframes are in player ticks after the configured time shift. No mutable animation clock.
internal sealed class CoastTrack(CoastSphere body, (double Tick, CoastPoint Point)[]? frames = null, int hz = 0)
{
    public bool Moving => frames != null;

    public CoastSphere At(int tick)
    {
        if (frames == null) return body;
        int i = 0;
        // At a knot use the outgoing slope, except at the final endpoint.
        while (i + 2 < frames.Length && tick >= frames[i + 1].Tick) i++;
        var a = frames[i];
        var b = frames[i + 1];
        double duration = b.Tick - a.Tick;
        var d = b.Point - a.Point;
        double t = (tick - a.Tick) / duration;
        var center = t == 1 ? b.Point : new CoastPoint(a.Point.X + t * d.X, a.Point.H + t * d.H, a.Point.S + t * d.S);
        return body with { Center = center, Velocity = new(d.X * hz / duration, d.H * hz / duration, d.S * hz / duration) };
    }
}

// One instance per run. The caller owns the clock and decides when to stop sampling.
public sealed class CoastGeometry
{
    readonly double playerRadius, requiredClearance;
    List<CoastCrossing> crossings = new();
    readonly CoastTrack[] tracks;
    readonly int maxTicks;
    int sampledTick;
    public bool HasMotion { get; }
    public IReadOnlyList<CoastSphere> Solids { get; private set; }
    public IReadOnlyList<CoastPoint> Beacons { get; }
    public IReadOnlyList<IReadOnlyList<CoastGate>> Stages { get; }
    public double GateRadius { get; }
    public int StageCount => Stages.Count;
    public IReadOnlyList<CoastGate> NextGates => crossings.Count < StageCount ? Stages[crossings.Count] : [];
    public IReadOnlyList<CoastCrossing> Crossings { get; private set; }
    public CoastGap? Closest { get; private set; }
    public int? ClosestTick { get; private set; }
    public (int Tick, CoastViolation Reason)? FirstViolation { get; private set; }
    public int? ContactTick { get; private set; }
    public (int Tick, string ObjectId)? ReferenceContact { get; private set; }

    internal CoastGeometry(CoastGate[][] stages, CoastTrack[] tracks, CoastPoint[] beacons, double gateRadius,
        double playerRadius, double requiredClearance, int maxTicks)
    {
        Stages = Array.AsReadOnly(stages.Select(stage => Array.AsReadOnly(stage)).ToArray());
        this.tracks = tracks;
        this.maxTicks = maxTicks;
        HasMotion = tracks.Any(track => track.Moving);
        Solids = Sample(0);
        Beacons = Array.AsReadOnly(beacons);
        GateRadius = gateRadius;
        this.playerRadius = playerRadius;
        this.requiredClearance = requiredClearance;
        Crossings = crossings.AsReadOnly();
    }

    public IReadOnlyList<CoastSphere> Sample(int tick)
    {
        if (tick < 0 || tick > maxTicks) throw new ArgumentOutOfRangeException(nameof(tick));
        var states = new CoastSphere[tracks.Length];
        for (int i = 0; i < states.Length; i++) states[i] = tracks[i].At(tick);
        return Array.AsReadOnly(states);
    }

    internal CoastGeometry Copy()
    {
        // Course objects are immutable. A replay branch owns its crossing history.
        var copy = (CoastGeometry)MemberwiseClone();
        copy.crossings = new(crossings);
        copy.Crossings = copy.crossings.AsReadOnly();
        return copy;
    }

    // Freeze the current layout for spawn and static segment probes.
    public CoastGap? Measure(CoastPoint start, CoastPoint end) => Measure(start, end, Solids);

    CoastGap? Measure(CoastPoint start, CoastPoint end, IReadOnlyList<CoastSphere> next)
    {
        CoastGap? nearest = null;
        for (int i = 0; i < Solids.Count; i++)
        {
            var sphere = Solids[i];
            var relative = start - sphere.Center;
            var final = end - next[i].Center;
            var gap = CoastGap.Sweep(sphere.Id, relative, final, playerRadius + sphere.Radius, requiredClearance);
            if (!nearest.HasValue || gap.Metres < nearest.Value.Metres) nearest = gap;
        }
        return nearest;
    }

    public CoastGap? Observe(int tick, CoastPoint start, CoastPoint end,
        (CoastPoint Start, CoastPoint End)? reference = null)
    {
        // Integer knots and consecutive steps guarantee one linear segment per moving body.
        if (HasMotion && tick != sampledTick + 1)
            throw new InvalidOperationException($"Expected coastal tick {sampledTick + 1}, received {tick}");
        var next = HasMotion ? Sample(tick) : Solids;
        var nearest = Measure(start, end, next);
        if (ReferenceContact == null && reference is { } other &&
            Measure(other.Start, other.End, next) is { Violation: CoastViolation.Contact } hit)
            ReferenceContact = (tick, hit.ObjectId);
        Solids = next;
        sampledTick = tick;
        // Record contact before a simultaneous miss, but retain the crossing either way.
        if (nearest is { } gap)
        {
            if (Closest == null || gap.Metres < Closest.Value.Metres)
            {
                Closest = gap;
                ClosestTick = tick;
            }
            if (gap.Violation is { } violation) FirstViolation ??= (tick, violation);
            if (gap.Violation == CoastViolation.Contact) ContactTick ??= tick;
        }

        while (crossings.Count < StageCount)
        {
            var candidates = NextGates;
            double plane = candidates[0].Center.S;
            if (!(start.S < plane && plane <= end.S)) break;
            double fraction = (plane - start.S) / (end.S - start.S);
            var point = start.Lerp(end, fraction) with { S = plane };
            string? gateId = null;
            foreach (var gate in candidates)
            {
                var offset = point - gate.Center;
                if (offset.Dot(offset) <= GateRadius * GateRadius)
                {
                    gateId = gate.Id;
                    break;
                }
            }
            crossings.Add(new(tick, point, gateId));
            if (gateId == null) FirstViolation ??= (tick, CoastViolation.MissedGate);
        }
        return nearest;
    }
}
