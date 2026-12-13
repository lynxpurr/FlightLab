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
public readonly record struct CoastGap(string ObjectId, double Metres, double Fraction, CoastViolation? Violation);
public readonly record struct CoastCrossing(int Tick, CoastPoint Point, string? GateId);
public record CoastGate(string Id, CoastPoint Center);
public record CoastSphere(string Id, CoastPoint Center, double Radius);

// One instance per run. The caller owns the clock and decides when to stop sampling.
public sealed class CoastGeometry
{
    readonly double playerRadius, requiredClearance;
    List<CoastCrossing> crossings = new();
    public IReadOnlyList<CoastSphere> Solids { get; }
    public IReadOnlyList<CoastPoint> Beacons { get; }
    public IReadOnlyList<IReadOnlyList<CoastGate>> Stages { get; }
    public double GateRadius { get; }
    public int StageCount => Stages.Count;
    public IReadOnlyList<CoastGate> NextGates => crossings.Count < StageCount ? Stages[crossings.Count] : [];
    public IReadOnlyList<CoastCrossing> Crossings { get; private set; }
    public CoastGap? Closest { get; private set; }
    public (int Tick, CoastViolation Reason)? FirstViolation { get; private set; }
    public int? ContactTick { get; private set; }

    internal CoastGeometry(CoastGate[][] stages, CoastSphere[] solids, CoastPoint[] beacons, double gateRadius,
        double playerRadius, double requiredClearance)
    {
        Stages = Array.AsReadOnly(stages.Select(stage => Array.AsReadOnly(stage)).ToArray());
        Solids = Array.AsReadOnly(solids);
        Beacons = Array.AsReadOnly(beacons);
        GateRadius = gateRadius;
        this.playerRadius = playerRadius;
        this.requiredClearance = requiredClearance;
        Crossings = crossings.AsReadOnly();
    }

    internal CoastGeometry Copy()
    {
        // Course objects are immutable. A replay branch owns its crossing history.
        var copy = (CoastGeometry)MemberwiseClone();
        copy.crossings = new(crossings);
        copy.Crossings = copy.crossings.AsReadOnly();
        return copy;
    }

    // Project the sphere centre onto the entire step, including both endpoints.
    public CoastGap? Measure(CoastPoint start, CoastPoint end)
    {
        CoastGap? nearest = null;
        var delta = end - start;
        double lengthSquared = delta.Dot(delta);
        foreach (var sphere in Solids)
        {
            var relative = start - sphere.Center;
            double fraction = lengthSquared == 0 ? 0 : Math.Clamp(-relative.Dot(delta) / lengthSquared, 0, 1);
            var offset = relative.Lerp(end - sphere.Center, fraction);
            double gap = Math.Sqrt(offset.Dot(offset)) - (playerRadius + sphere.Radius);
            if (nearest.HasValue && gap >= nearest.Value.Metres) continue;
            CoastViolation? violation = gap <= 0 ? CoastViolation.Contact :
                gap < requiredClearance ? CoastViolation.InsufficientClearance : null;
            nearest = new(sphere.Id, gap, fraction, violation);
        }
        return nearest;
    }

    public CoastGap? Observe(int tick, CoastPoint start, CoastPoint end)
    {
        // Record contact before a simultaneous miss, but retain the crossing either way.
        var nearest = Measure(start, end);
        if (nearest is { } gap)
        {
            if (Closest == null || gap.Metres < Closest.Value.Metres) Closest = gap;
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
