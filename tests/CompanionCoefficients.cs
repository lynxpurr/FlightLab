using FlightLab;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    sealed record CoefficientPair(string Layout, PilotType Pilot, PilotType After, int Delay, RecoveryMode Mode,
        RecoveryScore Full, RecoveryScore Gap, RecoveryChange AgainstFull, string Status, double? DeltaMargin);

    sealed record TimedPair(SwitchAt Switch, CoefficientPair Pair);
    sealed record LoggedFlight(string Key, Trace Run);

    static CoefficientPair MatchCoefficients(SearchCase c, PilotType after, int delay, RecoveryMode mode,
        LoggedFlight full, LoggedFlight gap)
    {
        var a = RecoveryOutcome(full.Key, full.Run, delay);
        var b = RecoveryOutcome(gap.Key, gap.Run, delay);
        if (a.RestoreA != b.RestoreA || a.RestoreB != b.RestoreB)
            throw new InvalidDataException($"MA-04 coefficient clock drift {b.Key}");
        int start = Math.Min(a.RestoreA, a.RestoreB) - GapWindows * WindowSteps;
        return new(c.Layout.Name, c.Pilot, after, delay, mode, a, b,
            RecoveryDifference(b.Key, full.Run, gap.Run, start), RecoveryStatus(a, b), b.Margin - a.Margin);
    }

    // Cross-coefficient comparisons use the prior journals offline. This runner
    // sees only the frozen model and the same development grid as recovery.
    static void RunCoefficients(string root, LandmarkFit fit, string? verify, bool timing)
    {
        string stage = timing ? "switch-time" : "coefficients";
        using var journal = new ChannelJournal(root, $"turns-{stage}", verify);
        var entries = new List<RecoveryEntry>();
        var pairs = new List<TimedPair>();
        int[] delays = [190, 390];
        foreach (var c in MainTurns())
        {
            var after = c.Pilot == PilotType.Teacher ? PilotType.Direct : PilotType.Teacher;
            LoggedFlight Fly(string key, int delay, bool gap, RecoveryMode mode, SwitchAt at)
            {
                var run = FlyRecovery(root, c, fit, delay, gap, mode, swap: true, at: at);
                int size = journal.Record(key, c, run, recovery: true);
                var last = run.Frames[^1];
                entries.Add(new(key, size, last.End!.Value, last.Tick));
                return new(key, run);
            }

            if (timing)
            {
                // The full release-switch path does not depend on a later gap deadline.
                var mode = after == PilotType.Teacher ? RecoveryMode.Continuous : RecoveryMode.Both;
                string key = $"{c.Key}-Switch-{after}";
                var released = Fly($"{key}-Release-Full", delays[0], false, mode, SwitchAt.Release);
                foreach (int delay in delays)
                {
                    var cut = Fly($"{key}-Release-{delay}-Gap", delay, true, mode, SwitchAt.Release);
                    pairs.Add(new(SwitchAt.Release, MatchCoefficients(c, after, delay, mode, released, cut)));
                    var full = Fly($"{key}-GapStart-{delay}-Full", delay, false, mode, SwitchAt.GapStart);
                    var gap = Fly($"{key}-GapStart-{delay}-Gap", delay, true, mode, SwitchAt.GapStart);
                    pairs.Add(new(SwitchAt.GapStart, MatchCoefficients(c, after, delay, mode, full, gap)));
                }
            }
            else
            {
                foreach (int delay in delays)
                foreach (var mode in RecoveryModes(c))
                {
                    string key = $"{c.Key}-Coefficients-{after}-{delay}-{mode}";
                    var full = Fly($"{key}-Full", delay, false, mode, SwitchAt.Restore);
                    var gap = Fly($"{key}-Gap", delay, true, mode, SwitchAt.Restore);
                    pairs.Add(new(SwitchAt.Restore, MatchCoefficients(c, after, delay, mode, full, gap)));
                }
            }
            if (pairs.Count % 56 == 0)
                Console.WriteLine($"MA-04 {stage} {journal.Count} flights, {pairs.Count} pairs");
        }
        if (journal.Count != (timing ? 196 : 448) || pairs.Count != (timing ? 112 : 224) ||
            entries.Select(e => e.Key).Distinct().Count() != journal.Count)
            throw new InvalidDataException($"MA-04 incomplete {stage} matrix");
        int steps = entries.Sum(e => e.Steps);
        var path = journal.Finish(new()
        {
            ["pairs.json"] = timing ? pairs : pairs.Select(p => p.Pair).ToArray(),
            ["summary.json"] = new
            {
                Format = $"FLY-004/ma-04-turns-{stage}-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows, TogetherSteps,
                GapWindows, Delays = delays, Flights = entries.Count, Steps = steps,
                Ends = entries.CountBy(e => e.End).ToDictionary(), Entries = entries, Pairs = pairs.Count
            }
        });
        Console.WriteLine($"PASS MA-04 {stage} {journal.Count} flights with replay, {steps} steps: {path}");
    }
}
