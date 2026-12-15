using FlightLab;

static partial class ExplorationBatch
{
    static void BearingChecks(string root, string dir, Action<string, bool> check)
    {
        var plan = BearingPlan();
        var prior = AvoidLayout.All.Concat(CrossingHoldout()).Concat(RouteLayouts());
        var layouts = BearingLayouts();
        check("registered bearing matrix is distinct from all earlier single-plane geometry",
            Hash(Path.Combine(root, "docs", "flybrain-bearing-v4-plan.md")) == BearingPlanHash &&
            plan.Select(c => c.Name()).Distinct().Count() == 480 && layouts.Count(Conflict) == 4 &&
            layouts.Select(l => l with { Name = "" }).Distinct().Count() == 8 &&
            layouts.All(l => prior.All(p => p != l with { Name = p.Name })) &&
            plan.All(c => plan.Contains(c.Baseline())));

        static BearingSample[] Sequence(double shift, int gap = -1, bool measure = true)
        {
            var history = new BearingHistory(measure);
            return Enumerable.Range(0, 34).Select(i =>
            {
                double x = i <= 8 ? 0 : i <= 24 || i == 33 ? 20 : shift;
                var eye = new EyeReading(48 + x, 32, 1, null, null);
                var reading = i == 0 ? null : new VisualReading((i - 1) * 6, eye, i == gap ? null : eye);
                return history.Update(i * 6, reading, .3, -.1);
            }).ToArray();
        }
        var a = Sequence(.5);
        var b = Sequence(-.5);
        check("two eight-frame means, frozen decision and reflection symmetry",
            a.Take(32).All(x => x is { Waiting: true, ChangePx: null, Suppressed: true }) &&
            a.Skip(32).All(x => x is { Waiting: false, ChangePx: .5m, Suppressed: true }) && a.SequenceEqual(b));
        check("strict drift boundary and no fallback to a single eye",
            Sequence(.35)[32] is { Suppressed: false, Waiting: false, ChangePx: .35m } &&
            Sequence(.351)[32].Suppressed && Sequence(.8, 17)[32] is { Suppressed: false, ChangePx: null } &&
            Sequence(.8, measure: false)[32] is { Suppressed: false, StereoHistory: false });
        var fixture = new AvoidCase(AvoidLayout.All.Single(l => l.Name == "Crossing"), 15, Pilot.Rule, ViewMode.Full)
            { Variant = VisualVariant.Wide, Assisted = true, Bearing = BearingMode.Drift };
        var original = AvoidFlight(root, dir, fixture, null, null, null, RouteSteps);
        var replay = AvoidFlight(root, dir, fixture, original.Run, null, null, RouteSteps);
        var wait = AvoidFlight(root, dir, fixture.Baseline(), null, null, null, RouteSteps);
        check("early bearing gate does not suppress visibility or body signals", replay.Inputs.Take(32).All(d =>
        {
            var raw = VisualAvoidance.Encode(d.Request.Sense, d.Delivered, true, VisualVariant.Wide);
            return d.Pulses.Take(4).All(x => x == 0) && d.Signal.Skip(2).SequenceEqual(raw.Skip(2));
        }) && replay.Bearings!.Take(32).Any(w => w.RawDirection != 0));
        check("constant bearing on known crossing opens at tick 192 and matches equal wait",
            replay.Bearings![32] is { ChangePx: < .35m, Suppressed: false } &&
            replay.Bearings.SequenceEqual(original.Bearings!) && replay.World.SequenceEqual(wait.World));
        var unfiltered = AvoidFlight(root, dir, fixture with { Bearing = BearingMode.Off }, null, null, null, RouteSteps);
        var pair = CompareAvoid(replay, unfiltered);
        int common = pair.LastCommonStep;
        var cost = new CommonCost(unfiltered.Run.Name, common, Cost(replay, RouteSeries(replay), common),
            Cost(unfiltered, RouteSeries(unfiltered), common));
        var plot = System.Text.Json.JsonSerializer.SerializeToElement(
            AvoidPlot(fixture, replay, wait, alternate: new(pair, cost)), Json);
        var alternate = plot.GetProperty("ReturnContrast");
        var preview = plot.GetProperty("Preview");
        check("bearing preview is confined to delivered windows 16 to 32 and ends at the recorded shift",
            preview.GetArrayLength() == 17 &&
            preview.EnumerateArray().Select((v, i) => v.GetProperty("Tick").GetInt32() == (16 + i) * 6).All(v => v) &&
            preview[16].GetProperty("ChangePx").GetDecimal() == replay.Bearings[32].ChangePx &&
            PreviewBearing(fixture.Baseline(), wait) == null);
        check("bearing report compares the same flight with Return over the shared horizon",
            alternate.GetProperty("Pair").GetProperty("Control").GetString() == unfiltered.Run.Name &&
            alternate.GetProperty("Cost").GetProperty("Step").GetInt32() == common &&
            alternate.GetProperty("Pair").GetProperty("MinimumChangeM").GetDouble() == pair.MinimumChangeM);
        check("bearing report identifies the equal wait control and frozen decision",
            plot.GetProperty("Variant").GetString() == "Drift" && plot.GetProperty("Control").GetString() == "Wait" &&
            plot.GetProperty("Bearings")[32].GetProperty("Tick").GetInt32() == 192 &&
            plot.GetProperty("Bearings")[32].GetProperty("ChangePx").GetDecimal() == replay.Bearings[32].ChangePx);
        var sample = fixture with { View = ViewMode.Image };
        var image = AvoidFlight(root, dir, sample, null, null, null, RouteSteps);
        var imageWait = AvoidFlight(root, dir, sample.Baseline(), null, null, null, RouteSteps);
        check("single frame ignores bearing history", PreviewBearing(sample, image) == null &&
            image.Bearings!.All(w => w.ChangePx == null) &&
            CompareAvoid(image, imageWait) is { FirstPulse: null, FirstAction: null, SameWorld: true });

        var blind = fixture with { View = ViewMode.Blind };
        var masked = AvoidFlight(root, dir, blind, null, null, null, RouteSteps);
        check("masked vision has neither diagnostic nor decision pixels", PreviewBearing(blind, masked) == null &&
            masked.Bearings!.All(s => !s.StereoHistory && s.ChangePx == null));
        AvoidTrace Alter(int n, bool remove)
        {
            var inputs = replay.Inputs.ToList();
            var reading = inputs[n].Delivered!;
            inputs[n] = inputs[n] with { Delivered = reading with
                { Left = remove ? null : reading.Left! with { X = 95 } } };
            return replay with { Inputs = inputs };
        }
        var prefix = PreviewBearing(fixture, replay)!;
        var later = PreviewBearing(fixture, Alter(24, false))!;
        check("future delivery cannot affect the window 23 preview", prefix[7].Tick == 138 &&
            replay.Inputs[23].Delivered!.Tick == 132 && replay.Bearings[23].Waiting &&
            later.Take(8).SequenceEqual(prefix.Take(8)) && later[8] != prefix[8]);
        check("one missing eye invalidates every dependent prefix, including gaps between means",
            PreviewBearing(fixture, Alter(12, true))!.Length == 0 &&
            PreviewBearing(fixture, Alter(23, true))!.SequenceEqual(prefix.Take(7)));
        bool RejectTime(int tick, int exposure)
        {
            var history = new BearingHistory(true);
            history.Update(0, null, 0, 0);
            var eye = new EyeReading(48, 32, 1, null, null);
            try { history.Update(tick, new(exposure, eye, eye), 0, 0); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        check("same-tick exposure, duplicate and skipped delivery are invalid",
            RejectTime(6, 6) && RejectTime(0, 0) && RejectTime(12, 6));
        check("raw crop moments use pixel centres and brightness",
            PixelCentre(new(31, 0, 2, 2, [1, 2, 0, 1])) == 32.25m);
        var rows = plan.Where(c => c.Assisted && c.Driver == Pilot.Neural && c.View == ViewMode.Full)
            .ToDictionary(c => c, c => (End: OpenEnd.Complete, Result: new RouteResult(c.Name(), Conflict(c.Layout),
                0, 0, new(0, 0), 0, Conflict(c.Layout) ? 120 : null, null,
                Conflict(c.Layout) ? null : c.Bearing != BearingMode.Drift, null)));
        check("require both comparisons and both strata", ScoreBearing(rows).MeetsTarget);
        var key = rows.Keys.First(c => c.Bearing == BearingMode.Drift && Conflict(c.Layout));
        rows[key] = (OpenEnd.Complete, rows[key].Result with { RecoveredStep = null });
        check("three recovered groups still fail when a recovery is lost", !ScoreBearing(rows).MeetsTarget);
        rows[key] = (OpenEnd.Complete, rows[key].Result with { RecoveredStep = 120 });
        var clear = rows.Keys.First(c => c.Bearing == BearingMode.Drift && !Conflict(c.Layout));
        rows[clear] = (OpenEnd.Contact, rows[clear].Result);
        check("one new failure vetoes excess turn gains", !ScoreBearing(rows).MeetsTarget);
        rows[clear] = (OpenEnd.Complete, rows[clear].Result);
        foreach (var c in rows.Keys.Where(c => c.Bearing == BearingMode.Wait && !Conflict(c.Layout)).ToArray())
            rows[c] = (OpenEnd.Complete, rows[c].Result with { ExcessTurn = false });
        var same = ScoreBearing(rows);
        check("waiting alone cannot pass the drift comparison", !same.MeetsTarget &&
            same.Pairs.Single(p => p.Control == "Return" && !p.Conflict).MeetsTarget);
    }
}
