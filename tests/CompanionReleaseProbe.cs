using FlightLab;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    // These are delivered sample ticks, including any partial final decision.
    // Differences are computed only over the shared prefix of the two logs.
    sealed record ProbeLog(int[] Visible, int[] Marker, int[] Pulse, int[] Pilot, int[] Applied);
    sealed record ReleaseProbe(string Reference, int DelayWindows, PilotType Pilot, Assist Assist,
        FeedbackRow Contrast, ProbeLog A, ProbeLog B);

    static ReleaseProbe MeasureProbe(ReleaseRow row, SearchPilots control, SearchPilots test, Trial mask, int delay)
    {
        if (row.Release != Trial.Both || mask == Trial.Off || delay is not (1 or SelectedWindows))
            throw new InvalidDataException("MA-04 invalid release probe");
        return CompareProbe(row.Key, row.Basis, control, test, mask, delay);
    }

    static ReleaseProbe CompareProbe(string reference, SearchCase basis, SearchPilots control, SearchPilots test,
        Trial mask, int delay)
    {
        string key = $"{reference}-Mask-{mask}-{delay}";
        var delta = CompareFeedback(key, TurnMode.Opposite, mask, control, test, delay);
        ProbeLog Log(Seat seat)
        {
            var x = control.Run.Log(seat);
            var y = test.Run.Log(seat);
            var detail = seat == Seat.A ? delta.A : delta.B;
            var visible = y.Where(d => d.Request.Sense.Other.Visible).Select(d => d.Request.Tick).ToArray();
            int[] Differences(Func<Decision, Decision, bool> changed) => x.Zip(y)
                .Where(d => changed(d.First, d.Second)).Select(d => d.Second.Request.Tick).ToArray();
            var log = new ProbeLog(visible,
                Differences((a, b) => a.Request.Sense.Other != b.Request.Sense.Other),
                Differences((a, b) => !a.Pulses.SequenceEqual(b.Pulses)),
                Differences((a, b) => UnderlyingPilot(control, seat, a) != UnderlyingPilot(test, seat, b)),
                Differences((a, b) => a.Applied != b.Applied));
            if (visible.Any(t => t >= detail.MaskFrom) || log.Pilot.Length != detail.ChangedPilotWindows ||
                log.Applied.Length != detail.ChangedAppliedWindows)
                throw new InvalidDataException($"MA-04 release probe log {key} {seat}");
            return log;
        }
        int? firstRelease = new[] { delta.A.Returned, delta.B.Returned }.Min() + ReleaseSteps;
        if (delta.FirstFrameDifference != null && (firstRelease == null || delta.FirstFrameDifference <= firstRelease))
            throw new InvalidDataException("MA-04 marker changed flight while both seats were overridden");
        return new(reference, delay, basis.Pilot, basis.Assist, delta, Log(Seat.A), Log(Seat.B));
    }

    static object ProbeGroups(List<ReleaseProbe> probes) => probes.GroupBy(p =>
        new { p.Pilot, p.Assist, p.DelayWindows, p.Contrast.Mask }).Select(g => new
    {
        g.Key, Flights = g.Count(), Identical = g.Count(p => p.Contrast.SameFlight),
        Ends = g.CountBy(p => p.Contrast.End).ToDictionary(),
        MarkerChanged = g.Count(p => p.A.Marker.Length + p.B.Marker.Length > 0),
        PilotChanged = g.Count(p => p.A.Pilot.Length + p.B.Pilot.Length > 0),
        AppliedChanged = g.Count(p => p.A.Applied.Length + p.B.Applied.Length > 0),
        PilotWindows = g.Sum(p => p.A.Pilot.Length + p.B.Pilot.Length),
        AppliedWindows = g.Sum(p => p.A.Applied.Length + p.B.Applied.Length)
    }).ToArray();
}
