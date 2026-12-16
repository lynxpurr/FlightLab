using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    sealed record LateControl(string Key, SearchCase Basis, Assessment Flight, ReleaseSeat A, ReleaseSeat B);
    sealed record TerminalGeometry(int From, int EndTick, OpenEnd End, PostSpans? Spans, int TerminalSteps, bool MeetsLimit);
    sealed record LateTrial(ReleaseProbe Probe, TerminalGeometry Full, TerminalGeometry Withdrawn);

    // Report only geometry for the diagnostic. A mask changes the delivered
    // visibility history, so never derive a normal-vision score from it.
    static TerminalGeometry Terminal(string key, Trace run, int from)
    {
        var last = run.Frames[^1];
        var end = last.End!.Value;
        if (last.Tick < from) return new(from, last.Tick, end, null, 0, false);
        var kept = Maintain(run.Frames, from, end);
        var spans = Ranges(run, InspectPost(key, run, from, kept), kept);
        var tail = spans.Joint.LastOrDefault();
        int steps = tail?.Last == last.Tick ? tail.Intervals : 0;
        return new(from, last.Tick, end, spans, steps, steps >= TogetherSteps && end == OpenEnd.Complete);
    }

    static void RunDelayed(string root, LandmarkFit fit, string? verify, bool channels)
    {
        using var report = channels ? new ChannelReport(root, verify) : null;
        int[] offsets = [0, 100, 300];
        var controls = new List<LateControl>();
        var trials = new List<LateTrial>();
        foreach (var c in MainTurns())
        {
            var key = ReleaseKey(c, Trial.Both, Trial.Both);
            var pair = ReleaseFlight(root, c, fit, Trial.Both, stop: Trial.Both);
            var a = ReleaseDetail(pair, Seat.A, true);
            var b = ReleaseDetail(pair, Seat.B, true);
            if (a.Released == null || b.Released == null)
                throw new InvalidDataException($"MA-04 missing release in delayed control {key}");
            controls.Add(new(key, c, Assess(pair.Run, true, true, key), a, b));
            report?.Record(key, c, pair.Run);
            foreach (int offset in offsets)
            {
                int delay = SelectedWindows + offset;
                int from = Math.Max(a.Released.Value, b.Released.Value) + offset * WindowSteps;
                var full = Terminal(key, pair.Run, from);
                foreach (var mask in Plan.Skip(1))
                {
                    var test = ReleaseFlight(root, c, fit, Trial.Both, mask, delay, Trial.Both);
                    var p = CompareProbe(key, c, pair, test, mask, delay);
                    // Each flight supplies its own local clocks. Only the
                    // post-flight report uses the later of the two deadlines.
                    var delta = p.Contrast;
                    if (delta.A.Returned != a.Returned || delta.B.Returned != b.Returned)
                        throw new InvalidDataException($"MA-04 mismatched return prefix {delta.Key}");
                    trials.Add(new(p, full, Terminal(delta.Key, test.Run, from)));
                    report?.Compare(root, fit, controls[^1], pair, test, trials[^1]);
                }
            }
        }
        if (report != null)
        {
            report.Finish(controls, trials, offsets);
            return;
        }
        var transitions = trials.GroupBy(t => new { t.Probe.Pilot, t.Probe.DelayWindows, t.Probe.Contrast.Mask })
            .Select(g => new
            {
                g.Key, Flights = g.Count(), Kept = g.Count(t => t.Full.MeetsLimit && t.Withdrawn.MeetsLimit),
                Lost = g.Count(t => t.Full.MeetsLimit && !t.Withdrawn.MeetsLimit),
                Gained = g.Count(t => !t.Full.MeetsLimit && t.Withdrawn.MeetsLimit),
                Neither = g.Count(t => !t.Full.MeetsLimit && !t.Withdrawn.MeetsLimit)
            }).ToArray();
        var path = ReportFiles(root, "turns-delayed", verify, new()
        {
            ["controls.json"] = controls, ["trials.json"] = trials,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-delayed-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows, TogetherSteps,
                Offsets = offsets, Controls = controls.Count, Probes = trials.Count,
                Steps = controls.Sum(r => r.Flight.Steps) + trials.Sum(r => r.Withdrawn.EndTick),
                ProbeGroups = ProbeGroups(trials.Select(t => t.Probe).ToList()), Transitions = transitions
            }
        });
        Console.WriteLine($"PASS MA-04 delayed withdrawal {controls.Count} controls and {trials.Count} probes: {path}");
    }
}
