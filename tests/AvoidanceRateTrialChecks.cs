using FlightLab;

static partial class ExplorationBatch
{
    static void RateTrialChecks(string root, string dir, Action<string, bool> check)
    {
        var plan = BearingPlan(rate: true);
        var prior = AvoidLayout.All.Concat(CrossingHoldout()).Concat(RouteLayouts())
            .Concat(BearingLayouts()).Concat(TimingLayouts());
        var layouts = RateLayouts();
        check("v6 frozen registration, new layouts, complete cases and controls",
            Hash(Path.Combine(root, "docs", "flybrain-rate-v6-plan.md")) == RatePlanHash &&
            plan.Length == 768 && plan.Select(c => c.Name()).Distinct().Count() == 768 &&
            layouts.Count(Conflict) == 4 && layouts.Select(l => l with { Name = "" }).Distinct().Count() == 8 &&
            layouts.All(l => prior.All(p => p != l with { Name = p.Name })) &&
            plan.All(c => plan.Contains(c.Baseline())));

        check("fixed wait development plan frozen",
            Hash(Path.Combine(root, "docs", "flybrain-wait-cost-plan.md")) == CostRegistration);
        var controlCase = plan.First(c => c.Bearing == BearingMode.Wait && c.View == ViewMode.Full &&
            c.Driver == Pilot.Direct);
        bool RejectOverride(AvoidCase trial, int window)
        {
            try { AvoidFlight(root, dir, trial, null, null, null, RouteSteps, window); }
            catch (InvalidDataException ex) when (ex.Message == "AF-04 invalid fixed wait control") { return true; }
            return false;
        }
        check("only bounded direct full-vision Wait can use an explicit release",
            RejectOverride(controlCase, 22) && RejectOverride(controlCase, 33) &&
            RejectOverride(controlCase with { Driver = Pilot.Neural }, 28) &&
            RejectOverride(controlCase with { Bearing = BearingMode.Rate }, 28) &&
            RejectOverride(controlCase with { View = ViewMode.Image }, 28));

        // Exercise the real capture and offline replay paths on seen geometry only.
        foreach (var view in Enum.GetValues<ViewMode>())
        foreach (var (layout, clear) in new[] { (TimingLayouts()[0], false), (TimingLayouts()[2], true) })
        {
            var c = new AvoidCase(layout, 15, Pilot.Rule, view)
                { Bearing = BearingMode.Rate, Variant = VisualVariant.Wide, Assisted = true };
            var run = AvoidFlight(root, dir, c, null, null, null, RouteSteps);
            var replay = AvoidFlight(root, dir, c, run.Run, null, null, RouteSteps);
            var control = AvoidFlight(root, dir, c.Baseline(), null, null, null, RouteSteps);
            var samples = replay.Bearings!;
            var pair = CompareAvoid(replay, control);
            bool suppress = clear && view == ViewMode.Full;
            check($"Rate {layout.Name} {view} delayed stereo, lock and equal wait",
                samples.Take(23).All(s => s.Waiting && s.Suppressed && s.Rate == null) &&
                samples[23] is { Tick: 138, Waiting: false, Rate.Window: 23 } &&
                samples.Skip(23).All(s => s.Suppressed == suppress && s.Rate == samples[23].Rate) &&
                samples.All(s => s.StereoHistory == (view == ViewMode.Full) && s.ChangePx == null) &&
                (view == ViewMode.Full ? samples[23].Rate!.Shift != null : samples[23].Rate!.State == RateState.Unavailable) &&
                (suppress ? pair is { FirstPulse: 138, FirstAction: 139, SameWorld: false }
                    : pair is { FirstPulse: null, FirstAction: null, SameWorld: true }));
        }
        var rows = (from l in layouts from h in new[] { 15, -15 }
                    select new RateDirection(l.Name, h, Conflict(l), null, null,
                        new(OpenEnd.Complete, 20, true), new(OpenEnd.Complete, 18, true),
                        new(OpenEnd.Complete, 20, l.Name != "Q08"),
                        new(OpenEnd.Complete, 32, Conflict(l)), new(OpenEnd.Complete, 20, Conflict(l)))).ToArray();
        RateScore Edit(int i, RateDirection row)
        {
            var changed = rows.ToArray();
            changed[i] = row;
            return ScoreRate(changed);
        }
        var first = rows[0];
        check("v6 exact margins, one clear gain vs Early sufficient",
            ScoreRate(rows) is { MeetsTarget: true, ImprovedGroups: 4 });
        check("v6 no Early gain or a lost Drift clear group vetoes",
            !ScoreRate(rows.Select(r => r with { Early = r.Rate }).ToArray()).MeetsTarget &&
            !Edit(4, rows[4] with { Rate = rows[4].Rate with { Pass = false } }).MeetsTarget);
        check("v6 any conflict loss vs same-clock controls or over 12 m vs Return vetoes",
            !Edit(0, first with { Early = first.Early with { MinimumM = 20.01 } }).MeetsTarget &&
            !Edit(0, first with { Wait23 = first.Wait23 with { MinimumM = 20.01 } }).MeetsTarget &&
            !Edit(0, first with { Return = first.Return with { MinimumM = 32.01 } }).MeetsTarget);
        check("v6 early termination never earns a clearance gain or hides a new failure",
            Edit(0, first with { Rate = new(OpenEnd.Contact, 30, false) }) is
                { ImprovedGroups: 3, MeetsTarget: false } score &&
            score.Pairs.Where(p => p.Conflict).All(p => p.AddedFailures == 1 && p.LostCompletions == 1));
        bool rejected = false;
        try { Edit(0, rows[1]); }
        catch (InvalidDataException) { rejected = true; }
        check("v6 missing mirror rejected", rejected);
    }
}
