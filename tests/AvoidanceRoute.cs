using FlightLab;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    const string RouteProtocol = "FLY-003/af-04-route-v3";
    const string RoutePlanHash = "8AEBF464792A19A5694657B83DE9F3751476C4DDC0342065B63199E270721608";
    const int RouteSteps = 24 * 120;

    // Separate external yaw assist. No observer coordinates or encounter clock.
    sealed record HeadingSample(double Compass, double Angle, double Integral, bool Seen, int Missing,
        Steering Readout, double Correction);

    sealed class HeadingMemory
    {
        double? initial;
        double integral;
        bool seen;
        int missing;

        public HeadingSample Update(double compass, bool visible, Steering readout)
        {
            initial ??= compass;
            double angle = Math.IEEERemainder(compass - initial.Value, 2 * Math.PI);
            integral += .05 * Math.Sin(angle);
            seen |= visible;
            missing = visible || !seen ? 0 : missing + 1;
            double correction = missing < 10 ? 0 : Math.Clamp(-5.7 * angle - 2 * integral, -.65, .65);
            return new(compass, angle, integral, seen, missing, readout, correction);
        }
    }

    static AvoidLayout[] RouteLayouts()
    {
        var geometries = from v in new[] { 32, 38 } from d in new[] { -5, 5, -36, 36 } select (v, d);
        return geometries.Select((p, i) =>
            new AvoidLayout($"R{i + 1:00}", (float)(p.d - 6.3 * p.v), 630, p.v, 0, 8)).ToArray();
    }

    static AvoidCase[] RoutePlan() =>
        (from layout in RouteLayouts() from heading in new[] { 15, -15 }
         from mode in new[] { (VisualVariant.Original, false), (VisualVariant.Wide, false), (VisualVariant.Wide, true) }
         from driver in new[] { Pilot.Direct, Pilot.Neural } from view in Enum.GetValues<ViewMode>()
         select new AvoidCase(layout, heading, driver, view) { Variant = mode.Item1, Assisted = mode.Item2 }).ToArray();

    static bool Conflict(AvoidLayout l) => l.Name is "R01" or "R02" or "R05" or "R06" or "G01" or "G02" or "G05" or "G06" or
        "T01" or "T02" or "T05" or "T06" or "Q01" or "Q02" or "Q05" or "Q06";

    // Run the prescribed reference before any tested controller. Compare every
    // blind world with this independent, zero-lateral trajectory during replay.
    static AvoidFrame[] RouteReference(AvoidLayout layout, int heading)
    {
        var plane = Start(heading);
        var traffic = layout.Place(heading)!;
        var frames = new List<AvoidFrame> { new(Snapshot(0, plane, null), traffic.At(0), null) };
        Controls action = default;
        for (int t = 1; t <= RouteSteps; t++)
        {
            if ((t - 1) % WindowSteps == 0)
                action = LandmarkControl.Combine(OpenSense.Capture(plane), default).Applied;
            var before = plane.Pos;
            plane.Advance(action);
            LevelBaseline.CheckState(plane, 0, action);
            var gap = traffic.Gap(before, plane.Pos, t);
            var end = Termination(plane, t, RouteSteps);
            if (gap.Violation == CoastViolation.Contact) end = OpenEnd.Contact;
            frames.Add(new(Snapshot(t, plane, end), traffic.At(t), gap));
            if (end != null) break;
        }
        if (frames[^1].Aircraft.End != (Conflict(layout) ? OpenEnd.Contact : OpenEnd.Complete) ||
            frames.Any(f => f.Gap?.Violation == CoastViolation.Contact) != Conflict(layout))
            throw new InvalidDataException($"AF-04 reference classification mismatch {layout.Name} {heading}");
        return frames.ToArray();
    }

    // A qualifying window consists of the six *applied* steps after a decision.
    static int? RecoveryStep(RoutePoint[] route, OpenEnd end, int? closest)
    {
        if (end != OpenEnd.Complete || closest == null) return null;
        int consecutive = 0;
        for (int t = closest.Value + (WindowSteps - closest.Value % WindowSteps) % WindowSteps;
             t + WindowSteps < route.Length; t += WindowSteps)
        {
            bool inside = true;
            for (int i = t + 1; i <= t + WindowSteps; i++)
                inside &= Math.Abs(route[i].OffsetM) <= 10 && Math.Abs(route[i].VelocityMps) <= 1;
            consecutive = inside ? consecutive + 1 : 0;
            if (consecutive == 20) return t + WindowSteps;
        }
        return null;
    }

    sealed record RouteCost(double PeakM, double Effort);
    static RouteCost Cost(AvoidTrace trace, RoutePoint[] course, int through)
    {
        double peak = 0, effort = 0;
        for (int i = 1; i <= through; i++)
        {
            var u = trace.World[i].Aircraft.Applied;
            peak = Math.Max(peak, Math.Abs(course[i].OffsetM));
            effort += Math.Abs((double)u.Roll) + Math.Abs(u.Yaw);
        }
        return new(peak, effort / 120);
    }

    sealed record CommonCost(string Control, int Step, RouteCost Current, RouteCost Baseline);
    sealed record RouteResult(string Name, bool Conflict, double ReferenceM, double MinimumChangeM,
        RouteCost Actual, double? FinalSpeedMps, int? RecoveredStep, double? AfterClosestS,
        bool? ExcessTurn, CommonCost? Comparison);

    static bool ExcessTurn(RouteCost cost, double speed, double change) =>
        cost.Effort > 0 && (cost.PeakM > 14 || Math.Abs(speed) > 1 || change < -5);

    static RouteResult MeasureRoute(AvoidCase c, AvoidTrace trace, AvoidFrame[] reference, AvoidTrace? baseline)
    {
        if (c.View == ViewMode.Blind && !trace.World.SequenceEqual(reference))
            throw new InvalidDataException($"AF-04 blind reference mismatch {c.Name()}");
        var r = trace.Run;
        if (r.End is not (OpenEnd.Complete or OpenEnd.Contact or OpenEnd.Boundary) ||
            r.End == OpenEnd.Complete && r.Steps != RouteSteps || r.MinimumM == null || r.ClosestStep == null)
            throw new InvalidDataException($"AF-04 invalid route end {c.Name()}");
        var course = RouteSeries(trace);
        int? recovered = RecoveryStep(course, r.End, r.ClosestStep);
        double gap = reference.Skip(1).Min(f => f.Gap!.Value.Metres);
        double change = r.MinimumM.Value - gap;
        var cost = Cost(trace, course, r.Steps);
        double? speed = r.End == OpenEnd.Complete ? Math.Abs(course[^1].VelocityMps) : null;
        CommonCost? common = null;
        if (baseline != null)
        {
            int step = Math.Min(r.Steps, baseline.Run.Steps);
            common = new(baseline.Run.Name, step, Cost(trace, course, step), Cost(baseline, RouteSeries(baseline), step));
        }
        return new(c.Name(), Conflict(c.Layout), gap, change, cost, speed, recovered, (recovered - r.ClosestStep) / 120.0,
            !Conflict(c.Layout) && speed != null ? ExcessTurn(cost, speed.Value, change) : null, common);
    }

    sealed record RouteScore(bool Conflict, int OriginalComplete, int WideComplete, int ReturnComplete,
        int OriginalPass, int WidePass, int ReturnPass, int Gained, int Lost, int LostCompletions, int AddedFailures, bool MeetsTarget);

    static RouteScore ScoreRoute(bool conflict, IReadOnlyDictionary<AvoidCase, (OpenEnd End, RouteResult Result)> rows)
    {
        int original = 0, wide = 0, assisted = 0, originalPass = 0, widePass = 0, assistedPass = 0;
        int gained = 0, lost = 0, lostCompletions = 0, added = 0;
        foreach (var layout in RouteLayouts().Where(l => Conflict(l) == conflict))
        {
            var directions = new[] { 15, -15 };
            (OpenEnd End, bool Pass) Trial(int h, VisualVariant variant, bool assist)
            {
                var key = new AvoidCase(layout, h, Pilot.Neural, ViewMode.Full) { Variant = variant, Assisted = assist };
                if (!rows.TryGetValue(key, out var row) || row.Result.Conflict != conflict ||
                    row.End is not (OpenEnd.Complete or OpenEnd.Contact or OpenEnd.Boundary))
                    throw new InvalidDataException($"AF-04 missing or invalid route {key.Name()}");
                return (row.End, row.End == OpenEnd.Complete &&
                    (conflict ? row.Result.RecoveredStep != null : row.Result.ExcessTurn == false));
            }
            var a = directions.Select(h => Trial(h, VisualVariant.Original, false)).ToArray();
            var b = directions.Select(h => Trial(h, VisualVariant.Wide, false)).ToArray();
            var c = directions.Select(h => Trial(h, VisualVariant.Wide, true)).ToArray();
            if (a.All(t => t.End == OpenEnd.Complete)) original++;
            if (b.All(t => t.End == OpenEnd.Complete)) wide++;
            if (c.All(t => t.End == OpenEnd.Complete)) assisted++;
            else if (b.All(t => t.End == OpenEnd.Complete)) lostCompletions++;
            if (a.All(t => t.Pass)) originalPass++;
            bool before = b.All(t => t.Pass), after = c.All(t => t.Pass);
            if (before) widePass++;
            if (after) assistedPass++;
            if (after && !before) gained++;
            if (before && !after) lost++;
            added += b.Zip(c).Count(p => p.Second.End != OpenEnd.Complete && p.Second.End != p.First.End);
        }
        return new(conflict, original, wide, assisted, originalPass, widePass, assistedPass, gained, lost,
            lostCompletions, added, gained - lost >= 2 && lostCompletions == 0 && added == 0);
    }
}
