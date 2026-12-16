using FlightLab;

static partial class ExplorationBatch
{
    static void RateChecks(Action<string, bool> check)
    {
        foreach (int sign in new[] { -1, 1 })
        {
            foreach (var (rule, limit) in new[] { (RateRule.Pixels, .35m), (RateRule.DriftRate, .21875m),
                (RateRule.Quarter, .1875m) })
            {
                RateState State(decimal delta) => new RateSpan(sign * (limit + delta),
                    sign * (limit + delta)).Compare(23, rule);
                check($"rate equality {rule} {sign}", State(0) == RateState.BelowOrEqual &&
                    State(.000001m) == RateState.Above && State(-.000001m) == RateState.BelowOrEqual);
            }
        }
        var border = new RateSpan(-.2m, .1m);
        var wait = new RateDecision(RateRule.Quarter, true);
        check("fixed fallback opens, bounded wait uses the current spacing and locks at equality",
            new RateDecision(RateRule.Quarter, false).Decide(23, border) is
                { Window: 23, Suppressed: false, State: RateState.Uncertain } &&
            wait.Decide(23, border) == null &&
            wait.Decide(24, border) is { Window: 24, State: RateState.BelowOrEqual } &&
            wait.Decide(25, new(1, 2)) is { Window: 24, Suppressed: false });
        var deadline = new RateDecision(RateRule.DriftRate, true);
        check("bounded wait stops by 32 and never suppresses uncertainty",
            Enumerable.Range(23, 9).All(n => deadline.Decide(n, new(-.5m, .5m)) == null) &&
            deadline.Decide(32, new(-.5m, .5m)) is { Window: 32, Suppressed: false, State: RateState.Uncertain });
        var broken = new RateDecision(RateRule.Quarter, true);
        check("missing after uncertainty opens immediately", broken.Decide(23, border) == null &&
            broken.Decide(24, null) is { Window: 24, State: RateState.Unavailable, Suppressed: false });

        var eye = VisualSensor.Render(43.2, 31.6, .5)!;
        RateSpan? Measure(int gap, bool unsupported = false)
        {
            var history = new RateHistory(128);
            RateSpan? shift = null;
            for (int i = 1; i <= 23; i++)
            {
                var image = eye with { X = eye.X + (i <= 8 ? 0 : i <= 15 ? 4 : 1) };
                var right = i != gap ? image : unsupported ? image with { X = 0 } : null;
                shift = history.Add(i * 6, new((i - 1) * 6, image, right));
            }
            return shift;
        }
        check("rate uses only the two eight-window sums but requires every intervening stereo delivery",
            Measure(0) is { Low: > .35m and <= 1m, High: >= 1m } &&
            Enumerable.Range(1, 23).All(i => Measure(i) == null) && Measure(12, true) == null);
        var moving = Enumerable.Range(0, 32).Select(i =>
        {
            var spot = eye with { X = eye.X + (i < 15 ? 0 : 1) };
            return new Exposure(i * 6, spot, spot);
        }).ToArray();
        var series = RateWindows("known", 256, moving);
        moving[23] = moving[23] with { Left = null };
        var gap = RateWindows("gap", 256, moving);
        check("later loss invalidates continuing readings but never the locked wait decision",
            series.Readings.Length == 10 && series.IfWaiting is { Window: 23, Suppressed: true } &&
            gap.IfWaiting == series.IfWaiting && gap.Readings[0] == series.Readings[0] &&
            gap.Readings.Skip(1).All(s => s.State == RateState.Unavailable));
        bool shortHistory = false;
        try { RateWindows("short", 256, moving.Take(31)); }
        catch (InvalidDataException) { shortHistory = true; }
        check("waiting history requires the full control through 32", shortHistory);

        bool Reject(int tick, int exposure)
        {
            try { new RateHistory(128).Add(tick, new(exposure, eye, eye)); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        check("rate rejects skipped delivery or current exposure", Reject(12, 6) && Reject(6, 6));
    }
}
