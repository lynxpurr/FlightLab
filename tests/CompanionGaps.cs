using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    sealed record GapRun(int Windows, int RestoreA, int RestoreB, ChannelRun Run, ChannelPair AgainstPermanent);
    sealed record GapBlock(string Reference, PilotType Pilot, int DelayWindows, TerminalGeometry Full,
        ChannelRun Permanent, GapRun[] Interruptions);

    static void RunGaps(string root, LandmarkFit fit, string? verify)
    {
        int[] delays = [190, 390], lengths = [1, 20, 100];
        using var journal = new ChannelJournal(root, "turns-gaps", verify);
        var controls = new List<LateControl>();
        var blocks = new List<GapBlock>();
        foreach (var c in MainTurns())
        {
            string key = ReleaseKey(c, Trial.Both, Trial.Both);
            var pair = ReleaseFlight(root, c, fit, Trial.Both, stop: Trial.Both);
            var full = pair.Run;
            var a = ReleaseDetail(pair, Seat.A, true);
            var b = ReleaseDetail(pair, Seat.B, true);
            if (a.Returned is not int left || b.Returned is not int right)
                throw new InvalidDataException($"MA-04 missing gap reference clock {key}");
            controls.Add(new(key, c, Assess(full, true, true, key), a, b));
            journal.Record(key, c, full);
            foreach (int delay in delays)
            {
                // Only the observer sees the reference clocks and matched runs.
                int from = Math.Max(left, right) + delay * WindowSteps;
                string name = $"{key}-Mask-Both-{delay}-Bearing";
                ChannelRun Measure(string id, Trace run)
                {
                    if (TurnPrefix(run.A, default).Returned * WindowSteps != left ||
                        TurnPrefix(run.B, default).Returned * WindowSteps != right)
                        throw new InvalidDataException($"MA-04 changed gap prefix {id}");
                    journal.Record(id, c, run);
                    return new(id, Channel.Bearing, Terminal(id, run, from),
                        ChannelDelta(id, Channel.Full, full, Channel.Bearing, run));
                }
                var permanent = FlyChannel(root, c, fit, Trial.Both, delay, Channel.Bearing);
                var baseline = Measure(name, permanent);
                var gaps = new List<GapRun>();
                foreach (int length in lengths)
                {
                    string id = $"{name}-Gap-{length}";
                    var run = FlyChannel(root, c, fit, Trial.Both, delay, Channel.Bearing, length);
                    var actual = Measure(id, run);
                    var delta = ChannelDelta(id, Channel.Bearing, permanent, Channel.Bearing, run);
                    int restoreA = left + (delay + length) * WindowSteps;
                    int restoreB = right + (delay + length) * WindowSteps;
                    int first = Math.Min(restoreA, restoreB);
                    if (delta.FirstFrame <= first || delta.A.Signal < first || delta.B.Signal < first ||
                        baseline.AgainstFull.FirstFrame <= first &&
                        actual.AgainstFull.FirstFrame != baseline.AgainstFull.FirstFrame)
                        throw new InvalidDataException($"MA-04 interrupted prefix differs {id}");
                    gaps.Add(new(length, restoreA, restoreB, actual, delta));
                }
                blocks.Add(new(key, c.Pilot, delay, Terminal(key, full, from), baseline, gaps.ToArray()));
            }
        }
        var tests = blocks.SelectMany(b => b.Interruptions.Select(g =>
            new { b.Pilot, b.DelayWindows, g.Windows, b.Full, g.Run })).ToArray();
        var groups = tests.GroupBy(t => new { t.Pilot, t.DelayWindows, t.Windows }).Select(g => new
        {
            g.Key, Flights = g.Count(), Changed = g.Count(t => t.Run.AgainstFull.FirstFrame != null),
            Kept = g.Count(t => t.Full.MeetsLimit && t.Run.Terminal.MeetsLimit),
            Lost = g.Count(t => t.Full.MeetsLimit && !t.Run.Terminal.MeetsLimit),
            Gained = g.Count(t => !t.Full.MeetsLimit && t.Run.Terminal.MeetsLimit),
            Neither = g.Count(t => !t.Full.MeetsLimit && !t.Run.Terminal.MeetsLimit)
        }).ToArray();
        var outcomes = blocks.Select(b => b.Permanent.Terminal).Concat(tests.Select(t => t.Run.Terminal)).ToArray();
        var ends = controls.Select(c => c.Flight.End).Concat(outcomes.Select(t => t.End)).CountBy(e => e).ToDictionary();
        int steps = controls.Sum(c => c.Flight.Steps) + outcomes.Sum(t => t.EndTick);
        var path = journal.Finish(new()
        {
            ["controls.json"] = controls, ["gaps.json"] = blocks,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-gaps-v1", FrozenCandidate, FrozenPlan, Engine = Solver.Native,
                Hz = 120, WindowSteps, ShortSteps, SelectedWindows, TogetherSteps, Delays = delays, Lengths = lengths,
                Controls = controls.Count, Permanent = blocks.Count, Interruptions = tests.Length,
                Flights = journal.Count, Steps = steps, Ends = ends, Groups = groups
            }
        });
        Console.WriteLine($"PASS MA-04 gaps {journal.Count} flights with replay, {steps} steps: {path}");
    }
}
