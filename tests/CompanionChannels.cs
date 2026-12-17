using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    // Withdrawn uses the existing delivery filter. The other three arms
    // operate on an independent copy after delivery and before Stimulus.
    enum Channel { Full, Bearing, Elevation, Angles, Withdrawn }
    sealed record FixedChannel(PilotType Pilot, Channel Arm, Decision Original, Decision Actual,
        bool SignalChanged, bool PulsesChanged, bool ReadoutChanged, bool AppliedChanged);

    static IEnumerable<Neighbour> FixedMarkers()
    {
        yield return default;
        yield return new(true, 0, 0, 0);
        foreach (float sign in new[] { -1f, 1f })
        foreach (float angle in new[] { MathF.BitDecrement(.0625f), .0625f, MathF.BitIncrement(.0625f), .1875f, 1.04f })
            yield return new(true, sign * angle, angle / 2, 0);
    }

    static IEnumerable<FixedChannel> FixedChannels(LandmarkFit fit)
    {
        var own = OpenSense.Capture(Flight.Level());
        // Same committed visible / missing / returned prefix for each independent fixture.
        var filter = new MaskAfterReturn(new TwinScene(true, true, false), Trial.AOnly, SelectedWindows);
        var pose = PairPose.Capture(Flight.Level());
        PairRequest Sample(int window, Neighbour other) => new(Guid.Empty, Seat.A, Guid.Empty, window,
            window * WindowSteps, new(own, other, PairSignal.None));
        var seen = new Neighbour(true, .25f, 0, 0);
        int release = 2 + SelectedWindows;
        for (int i = 0; i < release; i++) filter.Commit(Sample(i, i == 1 ? default : seen));
        var prior = new SearchState(release, release - 1, 1, null);
        foreach (var pilot in Enum.GetValues<PilotType>())
        foreach (var marker in FixedMarkers())
        {
            var direct = pilot == PilotType.Direct ? fit : null;
            var q = Sample(release, marker);
            var full = Propose(q, prior, Assist.LastSide, direct, true);
            var original = full.Decision;
            foreach (var arm in Enum.GetValues<Channel>().Skip(1))
            {
                bool withdraw = arm == Channel.Withdrawn;
                var request = withdraw ? q with { Sense = filter.Observe(Seat.A, pose, pose) } : q;
                var p = Propose(request, prior, Assist.LastSide, direct, true, withdraw ? Channel.Full : arm);
                var d = p.Decision;
                bool Changed(int i) => i switch
                {
                    0 => arm != Channel.Elevation, 5 => withdraw, 7 => arm != Channel.Bearing, _ => false
                };
                if (d.Request != request || !withdraw && p.Next != full.Next || d.Applied.Pitch != original.Applied.Pitch ||
                    d.Applied.Thrust != original.Applied.Thrust ||
                    d.Signal.Where((v, i) => v != (Changed(i) ? 0 : original.Signal[i])).Any() ||
                    d.Pulses.Where((v, i) => v != (Changed(i / 2) ? 0 : original.Pulses[i])).Any())
                    throw new InvalidDataException($"MA-04 fixed input drift {pilot} {arm} {marker}");
                bool pulse = !original.Pulses.SequenceEqual(d.Pulses);
                bool applied = original.Applied != d.Applied;
                bool expect = arm != Channel.Elevation && (direct == null ? marker.Azimuth != 0 :
                    original.Pulses[0] != original.Pulses[1]);
                if (applied != expect || (original.Lateral != d.Lateral) != expect)
                    throw new InvalidDataException($"MA-04 unexpected fixed output {pilot} {arm} {marker}");
                yield return new(pilot, arm, original, d, !original.Signal.SequenceEqual(d.Signal),
                    pulse, original.Lateral != d.Lateral, applied);
            }
        }
    }

    static void RunFixedChannels(string root, LandmarkFit fit, string? verify)
    {
        var rows = FixedChannels(fit).ToArray();
        var path = ReportFiles(root, "turns-fixed", verify, new()
        {
            ["fixed.json"] = new { Format = "FLY-004/ma-04-turns-fixed-v1", FrozenCandidate, FrozenPlan, Rows = rows }
        });
        Console.WriteLine($"PASS MA-04 {rows.Length} fixed channel comparisons: {path}");
    }
}
