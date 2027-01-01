using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    const int ReleaseSteps = SelectedWindows * WindowSteps;
    sealed record ControlSample(int Tick, int Steps, bool Visible, bool Overridden, Controls Pilot, Controls Applied);
    sealed record ReleaseSeat(int? Returned, int? Due, int? Released, int OverrideSteps, double TurnDegrees,
        ControlSample? Before, ControlSample? AtDue);
    sealed record Extent(bool AtStart, int? FirstEnter, int? FirstExit, bool ToEnd);
    sealed record ReleasePost(int From, int Windows, int VisibleA, int VisibleB, int Mutual, int Neither,
        PostSpans Spans, Extent Distance, Extent Heading, Extent Joint, Maintenance Score);
    sealed record ReleaseRow(string Key, SearchCase Basis, Trial Release, Assessment Flight,
        ReleaseSeat A, ReleaseSeat B, ReleasePost? Post, FeedbackRow Contrast, double GapChangeM,
        double TurnChangeA, double TurnChangeB, bool AddedFailure, bool RemovedFailure);

    static IEnumerable<SearchCase> ReleaseBasis() => SearchMatrix().Where(c =>
        c.Switch == Trial.Both && c.View == Mode.Dual && c.Layout.Name.StartsWith('H') &&
        c.Assist is Assist.LastSide or Assist.FixedLeft or Assist.FixedRight);

    static SearchPilots ReleaseFlight(string root, SearchCase c, LandmarkFit fit, Trial release,
        Trial mask = Trial.Off, int maskWindows = 1, Trial stop = Trial.Off)
    {
        var scene = c.Scene();
        var model = c.Pilot == PilotType.Direct ? fit : null;
        TurnRule Rule(Seat seat) => new(TurnMode.Opposite, SelectedWindows, Enabled(release, seat), Enabled(stop, seat));
        var a = Rule(Seat.A);
        var b = Rule(Seat.B);
        var pair = FlySearch(root, scene, c.For(Seat.A), c.For(Seat.B), model, c.Layout.Mirror, a, b, mask, maskWindows);
        VerifySearch(scene, pair, c.For(Seat.A), c.For(Seat.B), model, a, b, mask, maskWindows);
        return pair;
    }

    static ReleaseSeat ReleaseDetail(SearchPilots pair, Seat seat, bool release)
    {
        var info = TurnDetail(pair, seat);
        int? due = info.Reacquired + ReleaseSteps;
        int stop = pair.Run.Frames[^1].Tick;
        int? released = release && due < stop ? due : null;
        int expected = info.Reacquired is int start ? (released ?? stop) - start : 0;
        if (info.ActiveSteps != expected || info.Trigger != info.Reacquired)
            throw new InvalidDataException("MA-04 inconsistent release timing");
        ControlSample? SampleAt(int? sample)
        {
            if (sample is not int t || t >= stop) return null;
            var d = pair.Run.Log(seat)[t / WindowSteps];
            bool active = pair.Actions[(int)seat].Any(action => action.Tick == t);
            if (active != (released == null || t < released))
                throw new InvalidDataException("MA-04 inconsistent control ownership");
            return new(t, Math.Min(WindowSteps, stop - t), d.Request.Sense.Other.Visible, active,
                UnderlyingPilot(pair, seat, d), d.Applied);
        }
        return new(info.Reacquired, due, released, info.ActiveSteps, info.TurnDegrees,
            SampleAt(due - WindowSteps), SampleAt(due));
    }

    // Only the observer uses the later of the two local boundaries.
    static ReleasePost? ObserveRelease(string key, Trace run, Assessment f, ReleaseSeat a, ReleaseSeat b)
    {
        if (f.Events.Reunion == null || a.Due == null || b.Due == null) return null;
        int from = Math.Max(f.Events.Reunion.Confirmed, Math.Max(a.Due.Value, b.Due.Value));
        if (from > f.Steps) return null;
        var score = Maintain(run.Frames, from, f.End);
        var spans = Ranges(run, InspectPost(key, run, from, score), score);
        Extent Describe(SpanSteps[] ranges)
        {
            var first = ranges.FirstOrDefault();
            return new(first?.Start == from, first?.Start, first?.Last < f.Steps ? first.Last + 1 : null,
                first?.Last == f.Steps);
        }
        int va = 0, vb = 0, both = 0, neither = 0;
        for (int i = from / WindowSteps; i < f.Windows; i++)
        {
            bool x = run.A[i].Request.Sense.Other.Visible;
            bool y = run.B[i].Request.Sense.Other.Visible;
            if (x) va++;
            if (y) vb++;
            if (x && y) both++;
            if (!x && !y) neither++;
        }
        return new(from, f.Windows - from / WindowSteps, va, vb, both, neither, spans,
            Describe(spans.InBand), Describe(spans.Aligned), Describe(spans.Joint), score);
    }

    static string ReleaseKey(SearchCase basis, Trial release, Trial? stop) =>
        $"{basis.Key}-Release-{release}" + (stop == null ? "" : $"-Stop-{stop}");

    static ReleaseRow MeasureRelease(SearchCase basis, Trial release, SearchPilots pair, SearchPilots held,
        ReleaseRow? reference, Trial? stop = null)
    {
        Trial intervention = stop ?? release;
        Trial baseline = stop == null ? Trial.Off : Trial.Both;
        if (intervention == Trial.Off ? reference != null || held != pair :
            reference == null || reference.Release != baseline || reference.Basis != basis ||
            reference.Key != ReleaseKey(basis, baseline, stop == null ? null : Trial.Off))
            throw new InvalidDataException("MA-04 wrong release reference");
        string key = ReleaseKey(basis, release, stop);
        var run = pair.Run;
        var flight = Assess(run, true, true, key);
        var a = ReleaseDetail(pair, Seat.A, Enabled(release, Seat.A));
        var b = ReleaseDetail(pair, Seat.B, Enabled(release, Seat.B));
        var post = ObserveRelease(key, run, flight, a, b);
        var delta = CompareFeedback(key, TurnMode.Opposite, Trial.Off, held, pair, releaseChange: intervention);
        var prev = reference?.Flight ?? flight;
        return new(key, basis, release, flight, a, b, post, delta, flight.MinimumM - prev.MinimumM,
            a.TurnDegrees - (reference?.A ?? a).TurnDegrees, b.TurnDegrees - (reference?.B ?? b).TurnDegrees,
            prev.End == OpenEnd.Complete && flight.End != OpenEnd.Complete,
            prev.End != OpenEnd.Complete && flight.End == OpenEnd.Complete);
    }

    static object ReleaseGroups(List<ReleaseRow> rows) => rows.GroupBy(r => new
        { r.Basis.Pilot, r.Basis.Assist, r.Release }).Select(g =>
    {
        var pairs = g.GroupBy(r => PairName(r.Basis.Layout)).Select(p =>
        {
            var x = p.Single(r => !r.Basis.Layout.Mirror);
            var y = p.Single(r => r.Basis.Layout.Mirror);
            return new { Layout = p.Key, Original = x.Key, Mirror = y.Key,
                Sustained = x.Post?.Score.Sustained == true && y.Post?.Score.Sustained == true };
        }).ToArray();
        var post = g.Select(r => r.Post).OfType<ReleasePost>().ToArray();
        return new
        {
            g.Key, Flights = g.Count(), Ends = g.CountBy(r => r.Flight.End).ToDictionary(),
            Reunited = g.Count(r => r.Flight.Events.Scored), Whole = g.Count(r => r.Flight.Together.Sustained),
            AfterReunion = g.Count(r => r.Flight.AfterReunion?.Sustained == true),
            Observed = post.Length, Sustained = post.Count(p => p.Score.Sustained),
            BothDirections = pairs.Count(p => p.Sustained), Pairs = pairs,
            Windows = post.Sum(p => p.Windows), Mutual = post.Sum(p => p.Mutual), Neither = post.Sum(p => p.Neither),
            MinimumM = g.Min(r => r.Flight.MinimumM), Added = g.Count(r => r.AddedFailure),
            Removed = g.Count(r => r.RemovedFailure)
        };
    }).ToArray();

    static void RunRelease(string root, LandmarkFit fit, string? verify)
    {
        var rows = new List<ReleaseRow>();
        var probes = new List<ReleaseProbe>();
        foreach (var basis in ReleaseBasis())
        {
            var held = ReleaseFlight(root, basis, fit, Trial.Off);
            var reference = MeasureRelease(basis, Trial.Off, held, held, null);
            rows.Add(reference);
            foreach (var release in Plan.Skip(1))
            {
                var pair = ReleaseFlight(root, basis, fit, release);
                var row = MeasureRelease(basis, release, pair, held, reference);
                rows.Add(row);
                if (release != Trial.Both) continue;
                foreach (int delay in new[] { 1, SelectedWindows })
                foreach (var mask in Plan.Skip(1))
                {
                    var probe = ReleaseFlight(root, basis, fit, release, mask, delay);
                    probes.Add(MeasureProbe(row, pair, probe, mask, delay));
                }
            }
            if (rows.Count % 40 == 0) Console.WriteLine($"MA-04 release {rows.Count} normal, {probes.Count} masked");
        }
        var path = ReportFiles(root, "turns-release", verify, new()
        {
            ["flights.json"] = rows, ["probes.json"] = probes,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-release-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows,
                Flights = rows.Count, Steps = rows.Sum(r => r.Flight.Steps), Groups = ReleaseGroups(rows),
                Probes = probes.Count, ProbeSteps = probes.Sum(r => r.Contrast.Steps), ProbeGroups = ProbeGroups(probes)
            }
        });
        Console.WriteLine($"PASS MA-04 release {rows.Count} normal and {probes.Count} masked with replay: {path}");
    }
}
