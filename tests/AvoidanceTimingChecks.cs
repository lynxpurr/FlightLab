using FlightLab;

static partial class ExplorationBatch
{
    static void TimingChecks(string root, string dir, Action<string, bool> check)
    {
        var plan = BearingPlan(true);
        var prior = AvoidLayout.All.Concat(CrossingHoldout()).Concat(RouteLayouts()).Concat(BearingLayouts());
        var layouts = TimingLayouts();
        check("v5 registration, complete contrasts, distinct layouts and mirrors",
            Hash(Path.Combine(root, "docs", "flybrain-timing-v5-plan.md")) == TimingPlanHash &&
            plan.Length == 672 && plan.Select(c => c.Name()).Distinct().Count() == 672 &&
            layouts.Count(Conflict) == 4 && layouts.Select(l => l with { Name = "" }).Distinct().Count() == 8 &&
            layouts.All(l => prior.All(p => p != l with { Name = p.Name })) &&
            plan.All(c => plan.Contains(c.Baseline())));

        static BearingSample[] Sequence(double shift, int gap = -1)
        {
            var history = new BearingHistory(true, DecisionTick(BearingMode.Early));
            return Enumerable.Range(0, 34).Select(i =>
            {
                double x = i <= 8 ? 0 : i is >= 16 and <= 23 ? shift : 20;
                var eye = new EyeReading(48 + x, 32, 1, null, null);
                var reading = i == 0 ? null : new VisualReading((i - 1) * 6, i == gap ? null : eye, eye);
                return history.Update(i * 6, reading, .3, -.1);
            }).ToArray();
        }
        var shifted = Sequence(.351);
        check("Early waits for 23 deliveries, mirrors and never revises after 138",
            shifted.Take(23).All(s => s.Waiting && s.Suppressed && s.ChangePx == null) &&
            shifted.Skip(23).All(s => !s.Waiting && s.Suppressed && s.ChangePx == .351m) &&
            shifted.SequenceEqual(Sequence(-.351)) && shifted.SequenceEqual(Sequence(.351, 24)));
        check("Early strictly excludes equality and invalidates missing eyes anywhere",
            Sequence(.35)[23] is { ChangePx: .35m, Suppressed: false } && !Sequence(.349)[23].Suppressed &&
            Enumerable.Range(1, 23).All(i => Sequence(.8, i)[23] is
                { ChangePx: null, StereoHistory: false, Waiting: false, Suppressed: false }));

        // Only previously seen geometry for closed-loop development.
        foreach (var view in Enum.GetValues<ViewMode>())
        {
            var c = new AvoidCase(AvoidLayout.All.Single(l => l.Name == "Crossing"), 15, Pilot.Rule, view)
                { Bearing = BearingMode.Early, Variant = VisualVariant.Wide, Assisted = true };
            var early = AvoidFlight(root, dir, c, null, null, null, RouteSteps);
            var replay = AvoidFlight(root, dir, c, early.Run, null, null, RouteSteps);
            var wait = AvoidFlight(root, dir, c.Baseline(), null, null, null, RouteSteps);
            check($"v5 {view} matches equal wait on known crossing", CompareAvoid(replay, wait) is
                { FirstPulse: null, FirstAction: null, SameWorld: true } &&
                replay.Bearings![23] is { Tick: 138, Waiting: false, Suppressed: false });
            if (view != ViewMode.Full)
            {
                check($"v5 {view} disables visual history", PreviewBearing(c, replay) == null &&
                    replay.Bearings!.All(s => !s.StereoHistory && s.ChangePx == null));
                continue;
            }
            var points = PreviewBearing(c, replay)!;
            var later = replay.World.ToList();
            later[138] = later[138] with { Centre = null };
            check("observer uses exposures through 132 only at delivery 138",
                ProjectedChange(replay, 23) == ProjectedChange(replay with { World = later }, 23));
            check("Early decision uses exposure 132 and the aircraft first turns at 139",
                points.Length == 8 && points[^1].ChangePx == replay.Bearings![23].ChangePx &&
                replay.Inputs[23].Delivered!.Tick == 132 && replay.Inputs[23].Pulses.Take(4).Any(p => p > 0) &&
                replay.World.First(f => f.Aircraft.Applied.Roll != 0 || f.Aircraft.Applied.Yaw != 0).Aircraft.Tick == 139);
        }

        var origin = Exploration.Start(15);
        var pose = OpenState.Snapshot(0, origin, null);
        double Project(float side) => ProjectedCentre(new(pose,
            pose.Position + 96 * origin.Nose + side * origin.Right, null));
        check("observer projection respects camera yaw and cancels stereo baseline",
            Math.Abs(Project(0) - 48) < .0001 && Math.Abs(Project(-6) - 45) < .0001 &&
            Math.Abs(Project(6) - 51) < .0001);

        var left = new EyeImage(20, 30, 3, 1, [1, 2, 1]);
        var frame = new Exposure(132, left, left);
        var changed = left with { Gray = [2, 0, 2] };
        check("paired exposure audit distinguishes equal-centre crops, eye loss and shifted time",
            PixelCentre(left) == PixelCentre(changed) &&
            SameExposure(frame, frame with { Left = left with { Gray = [1, 2, 1] } }) &&
            !SameExposure(frame, frame with { Left = changed }) &&
            !SameExposure(frame, frame with { Right = null }) && !SameExposure(frame, frame with { Tick = 138 }));

        var rows = (from l in layouts from h in new[] { 15, -15 }
                    select new TimingDirection(l.Name, h, Conflict(l), !Conflict(l), Conflict(l) ? null : false,
                        new(OpenEnd.Complete, 20, true), new(OpenEnd.Complete, 18, true),
                        new(OpenEnd.Complete, 32, Conflict(l)), new(OpenEnd.Complete, 20, Conflict(l)))).ToArray();
        TimingScore Change(int i, TimingTrial trial)
        {
            var sample = rows.ToArray();
            sample[i] = sample[i] with { Early = trial };
            return ScoreTiming(sample);
        }
        check("v5 includes exactly 2 m gain and 12 m loss", ScoreTiming(rows).MeetsTarget);
        var shortfall = Change(0, rows[0].Early with { MinimumM = 19.999 });
        check("one direction beyond Return tolerance vetoes three gains",
            shortfall is { ImprovedGroups: 3, ReturnLossesOver12M: 1, MeetsTarget: false });
        check("no loss to Drift and no lost recovery",
            Change(0, rows[0].Early with { MinimumM = 17.99 }).DriftLosses == 1 &&
            !Change(0, rows[0].Early with { Pass = false }).MeetsTarget);
        check("loss to Drift on clear group vetoes gains against both other controls",
            !Change(4, rows[4].Early with { Pass = false }).MeetsTarget);
        check("early failure cannot count as a clearance improvement",
            Change(1, new(OpenEnd.Boundary, 30, false)) is { ImprovedGroups: 3, MeetsTarget: false });
        var partial = rows.ToArray();
        partial[0] = partial[0] with { Drift = partial[0].Drift with { MinimumM = 18.001 } };
        check("three paired gains suffice when no direction loses clearance",
            ScoreTiming(partial) is { ImprovedGroups: 3, ClearancePass: true, MeetsTarget: true });
        partial[2] = partial[2] with { Drift = partial[2].Drift with { MinimumM = 18.001 } };
        check("six individual gains across two full groups do not suffice",
            ScoreTiming(partial) is { ImprovedGroups: 2, ClearancePass: false, MeetsTarget: false });
        var noGain = rows.Select(r => r.Conflict ? r : r with { Wait23 = r.Early }).ToArray();
        check("matching equal wait cannot establish a visual benefit",
            !ScoreTiming(noGain).MeetsTarget && ScoreTiming(noGain).Pairs.Single(p =>
                p.Control == "Drift" && !p.Conflict).MeetsTarget);
        bool rejected = false;
        try { ScoreTiming(rows.Skip(1).Append(rows[1]).ToArray()); }
        catch (InvalidDataException) { rejected = true; }
        check("duplicate mirror cannot replace missing direction", rejected);
    }
}
