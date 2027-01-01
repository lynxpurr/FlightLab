using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    sealed record SearchEncoding(double[] Bearing, int[] Assisted, int? FirstDifferentSample, int PostWindows);
    sealed record StopRow(Trial Stop, ReleaseRow Run, SearchEncoding A, SearchEncoding B);

    // Record the full delivered bearing stream. Other channels must always match
    // the local unassisted encoding; a missing observation never becomes visible.
    static SearchEncoding EncodingLog(SearchPilots pair, SearchPilots control, Seat seat, ReleaseSeat detail, bool stop)
    {
        var log = pair.Run.Log(seat);
        var adjustments = pair.Changes[(int)seat];
        int i = 0;
        foreach (var d in log)
        {
            int tick = d.Request.Tick;
            var raw = CompanionMemory.Encode(d.Request.Sense, null);
            if (i < adjustments.Count && adjustments[i].Sample == tick)
            {
                var a = adjustments[i++];
                if (d.Request.Sense.Other.Visible || stop && tick >= detail.Due || raw[0] != a.BearingBefore)
                    throw new InvalidDataException("MA-04 invalid post-release search");
                raw[0] = a.BearingAfter;
            }
            if (!d.Signal.SequenceEqual(raw)) throw new InvalidDataException("MA-04 unexpected search channel");
        }
        if (i != adjustments.Count) throw new InvalidDataException("MA-04 unconsumed search adjustment");
        int? first = log.Zip(control.Run.Log(seat)).Where(p => p.First.Signal[0] != p.Second.Signal[0])
            .Select(p => (int?)p.First.Request.Tick).FirstOrDefault();
        return new(log.Select(d => d.Signal[0]).ToArray(), adjustments.Select(a => a.Sample).ToArray(), first,
            adjustments.Count(a => a.Sample >= detail.Due));
    }

    static void RunStopSearch(string root, LandmarkFit fit, string? verify)
    {
        var rows = new List<StopRow>();
        var probes = new List<ReleaseProbe>();
        foreach (var basis in ReleaseBasis())
        {
            var control = ReleaseFlight(root, basis, fit, Trial.Both);
            ReleaseRow? reference = null;
            foreach (var stop in Plan)
            {
                var pair = stop == Trial.Off ? control : ReleaseFlight(root, basis, fit, Trial.Both, stop: stop);
                var row = MeasureRelease(basis, Trial.Both, pair, control, reference, stop);
                reference ??= row;
                rows.Add(new(stop, row, EncodingLog(pair, control, Seat.A, row.A, Enabled(stop, Seat.A)),
                    EncodingLog(pair, control, Seat.B, row.B, Enabled(stop, Seat.B))));
                if (stop != Trial.Both) continue;
                foreach (var mask in Plan.Skip(1))
                {
                    var probe = ReleaseFlight(root, basis, fit, Trial.Both, mask, SelectedWindows, stop);
                    probes.Add(MeasureProbe(row, pair, probe, mask, SelectedWindows));
                }
            }
            if (rows.Count % 80 == 0) Console.WriteLine($"MA-04 stop-search {rows.Count} normal, {probes.Count} masked");
        }
        var path = ReportFiles(root, "turns-stop-search", verify, new()
        {
            ["flights.json"] = rows, ["probes.json"] = probes,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-stop-search-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows, SearchLimit,
                Flights = rows.Count, Steps = rows.Sum(r => r.Run.Flight.Steps),
                Groups = rows.GroupBy(r => r.Stop).Select(g => new
                {
                    Stop = g.Key, AssistedA = g.Sum(r => r.A.PostWindows), AssistedB = g.Sum(r => r.B.PostWindows),
                    Results = ReleaseGroups(g.Select(r => r.Run).ToList())
                }).ToArray(),
                Probes = probes.Count, ProbeSteps = probes.Sum(r => r.Contrast.Steps), ProbeGroups = ProbeGroups(probes)
            }
        });
        Console.WriteLine($"PASS MA-04 stop-search {rows.Count} normal and {probes.Count} masked with replay: {path}");
    }
}
