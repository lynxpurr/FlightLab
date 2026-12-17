using FlightLab;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    sealed record CoefficientPair(string Layout, PilotType Pilot, PilotType After, int Delay, RecoveryMode Mode,
        RecoveryScore Full, RecoveryScore Gap, RecoveryChange AgainstFull, string Status, double? DeltaMargin);

    // Cross-coefficient comparisons use the prior journals offline. This runner
    // sees only the frozen model and the same development grid as recovery.
    static void RunCoefficients(string root, LandmarkFit fit, string? verify)
    {
        using var journal = new ChannelJournal(root, "turns-coefficients", verify);
        var entries = new List<RecoveryEntry>();
        var pairs = new List<CoefficientPair>();
        int[] delays = [190, 390];
        foreach (var c in MainTurns())
        foreach (int delay in delays)
        foreach (var mode in RecoveryModes(c))
        {
            var after = c.Pilot == PilotType.Teacher ? PilotType.Direct : PilotType.Teacher;
            (Trace Run, RecoveryScore Score) Fly(bool gap)
            {
                string arm = gap ? "Gap" : "Full";
                string key = $"{c.Key}-Coefficients-{after}-{delay}-{mode}-{arm}";
                var run = FlyRecovery(root, c, fit, delay, gap, mode, swap: true);
                int size = journal.Record(key, c, run, recovery: true);
                var last = run.Frames[^1];
                entries.Add(new(key, size, last.End!.Value, last.Tick));
                return (run, RecoveryOutcome(key, run, delay));
            }
            var (full, a) = Fly(false);
            var (gap, b) = Fly(true);
            if (a.RestoreA != b.RestoreA || a.RestoreB != b.RestoreB)
                throw new InvalidDataException($"MA-04 coefficient clock drift {b.Key}");
            int start = Math.Min(a.RestoreA, a.RestoreB) - GapWindows * WindowSteps;
            pairs.Add(new(c.Layout.Name, c.Pilot, after, delay, mode, a, b,
                RecoveryDifference(b.Key, full, gap, start), RecoveryStatus(a, b), b.Margin - a.Margin));
            if (pairs.Count % 56 == 0)
                Console.WriteLine($"MA-04 coefficients {journal.Count} flights, {pairs.Count} pairs");
        }
        if (journal.Count != 448 || pairs.Count != 224 || entries.Select(e => e.Key).Distinct().Count() != 448)
            throw new InvalidDataException("MA-04 incomplete coefficient matrix");
        int steps = entries.Sum(e => e.Steps);
        var path = journal.Finish(new()
        {
            ["pairs.json"] = pairs,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-coefficients-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows, TogetherSteps,
                GapWindows, Delays = delays, Flights = entries.Count, Steps = steps,
                Ends = entries.CountBy(e => e.End).ToDictionary(), Entries = entries, Pairs = pairs.Count
            }
        });
        Console.WriteLine($"PASS MA-04 coefficients {journal.Count} flights with replay, {steps} steps: {path}");
    }
}
