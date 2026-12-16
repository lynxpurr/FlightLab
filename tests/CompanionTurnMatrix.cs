using FlightLab;
using System.Numerics;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    const int SelectedWindows = 90;
    sealed record SpanSteps(int Start, int Last)
    {
        public int Intervals => Last - Start;
    }
    sealed record PostSpans(SpanSteps[] InBand, SpanSteps[] Aligned, SpanSteps[] Joint);
    sealed record TurnComparison(string Key, string Reference, int? FirstChangedFrame,
        bool MissedA, bool MissedB, bool LostReunion, bool GainedReunion, bool AddedFailure, bool RemovedFailure,
        double GapChangeM, double TurnChangeA, double TurnChangeB);
    sealed record TurnLog(string Key, TurnAction[] A, TurnAction[] B);

    // Vary each seat separately on H02-H08. Keep H01 and Shallow in
    // every view, including one-sided returns and runs without a trigger.
    static IEnumerable<TurnCase> TurnMatrix()
    {
        foreach (var c in SearchMatrix())
        {
            bool guard = PairName(c.Layout) is "H01" or "Shallow";
            if (guard)
            {
                if (c.Switch is not (Trial.Off or Trial.Both)) continue;
            }
            else if (c.Switch != Trial.Both || c.Assist == Assist.Decay) continue;
            yield return new(c, TurnMode.Off, Trial.Off);
            if (guard)
            {
                yield return new(c, TurnMode.Opposite, Trial.Both);
                continue;
            }
            foreach (var mode in new[] { TurnMode.Level, TurnMode.FirstSide, TurnMode.Opposite })
            foreach (var seats in new[] { Trial.AOnly, Trial.BOnly, Trial.Both })
                yield return new(c, mode, seats);
        }
    }

    // Endpoints are inclusive. One isolated frame contributes no interval.
    static PostSpans? Ranges(Trace run, TurnRow row)
    {
        if (row.Post is not { } post) return null;
        return Ranges(run, post, row.Flight.AfterReunion!);
    }

    static PostSpans Ranges(Trace run, PostMeeting post, Maintenance score)
    {
        var band = new List<SpanSteps>();
        var aligned = new List<SpanSteps>();
        var joint = new List<SpanSteps>();
        static void Add(List<SpanSteps> ranges, int tick)
        {
            if (ranges.Count > 0 && ranges[^1].Last == tick - 1)
                ranges[^1] = ranges[^1] with { Last = tick };
            else ranges.Add(new(tick, tick));
        }
        foreach (var f in run.Frames.Skip(post.From))
        {
            float distance = Vector3.Distance(f.A.Position, f.B.Position);
            float diff = Math.Abs(TwinObservation.Heading(f.A) - TwinObservation.Heading(f.B));
            bool near = distance is >= NearM and <= FarM;
            bool parallel = diff <= HeadingDegrees || 360 - diff <= HeadingDegrees;
            if (near) Add(band, f.Tick);
            if (parallel) Add(aligned, f.Tick);
            if (near && parallel) Add(joint, f.Tick);
        }
        static int Count(List<SpanSteps> ranges) => ranges.Sum(r => r.Intervals + 1);
        if (Count(band) != post.InBand || Count(aligned) != post.Aligned || Count(joint) != post.Joint ||
            joint.Select(r => r.Intervals).DefaultIfEmpty().Max() != post.LongestSteps ||
            joint.FirstOrDefault(r => r.Intervals >= TogetherSteps)?.Start != score.Start)
            throw new InvalidDataException($"MA-04 inconsistent post-turn spans {post.Key}");
        return new(band.ToArray(), aligned.ToArray(), joint.ToArray());
    }

    static TurnComparison CompareTurns(TurnRow test, Trace run, TurnRow basis, Trace reference)
    {
        if (basis.Case.Basis != test.Case.Basis || basis.Case.Mode != TurnMode.Off || basis.Case.Seats != Trial.Off)
            throw new InvalidDataException("MA-04 wrong turn reference");
        int? first = null;
        for (int i = 0; i < Math.Min(run.Frames.Count, reference.Frames.Count); i++)
            if (run.Frames[i] != reference.Frames[i]) { first = i; break; }
        var a = test.A.FirstActionChange;
        var b = test.B.FirstActionChange;
        int? changed = a == null ? b : b == null ? a : Math.Min(a.Value, b.Value);
        if (first != changed || first == null && run.Frames.Count != reference.Frames.Count)
            throw new InvalidDataException($"MA-04 change without local action {test.Case.Key}");
        var x = test.Flight;
        var y = basis.Flight;
        return new(test.Case.Key, basis.Case.Key, first, basis.A.Reacquired != null && test.A.Reacquired == null,
            basis.B.Reacquired != null && test.B.Reacquired == null, y.Events.Scored && !x.Events.Scored,
            x.Events.Scored && !y.Events.Scored, x.End != OpenEnd.Complete && x.End != y.End,
            y.End != OpenEnd.Complete && x.End != y.End, x.MinimumM - y.MinimumM,
            test.A.TurnDegrees - basis.A.TurnDegrees, test.B.TurnDegrees - basis.B.TurnDegrees);
    }

    static object TurnGroups(List<TurnRow> rows, Dictionary<string, TurnComparison> comparisons)
    {
        return rows.GroupBy(r => new
        {
            Block = PairName(r.Case.Basis.Layout) switch { "H01" => "H01", "Shallow" => "Shallow", _ => "H02-H08" },
            r.Case.Basis.View, r.Case.Basis.Pilot, r.Case.Basis.Assist, r.Case.Mode, r.Case.Seats
        }).Select(group =>
        {
            var flights = group.Select(r => r.Flight).ToArray();
            var pairs = group.GroupBy(r => PairName(r.Case.Basis.Layout)).Select(g =>
            {
                var x = g.Single(r => !r.Case.Basis.Layout.Mirror);
                var y = g.Single(r => r.Case.Basis.Layout.Mirror);
                return new { Layout = g.Key, Original = x.Case.Key, Mirror = y.Case.Key,
                    BothReunited = x.Flight.Events.Scored && y.Flight.Events.Scored,
                    BothSustained = x.Flight.AfterReunion?.Sustained == true && y.Flight.AfterReunion?.Sustained == true };
            }).ToArray();
            var changes = group.Select(r => comparisons[r.Case.Key]).ToArray();
            var post = group.Select(r => r.Post).OfType<PostMeeting>().ToArray();
            return new
            {
                group.Key, Flights = flights.Length, Outcomes = flights.CountBy(f => f.Outcome).ToDictionary(),
                Reunited = flights.Count(f => f.Events.Scored), Sustained = flights.Count(f => f.Together.Sustained),
                PostSamples = post.Length, ConfirmedThenStopped = post.Count(p => p.End != OpenEnd.Complete),
                PostSustained = post.Length == 0 ? (int?)null : flights.Count(f => f.AfterReunion?.Sustained == true),
                InBandFrames = post.Sum(p => p.InBand), AlignedFrames = post.Sum(p => p.Aligned),
                JointFrames = post.Sum(p => p.Joint), MinimumM = flights.Min(f => f.MinimumM),
                MissedReturns = changes.Count(c => c.MissedA || c.MissedB),
                LostReunions = changes.Count(c => c.LostReunion), GainedReunions = changes.Count(c => c.GainedReunion),
                AddedFailures = changes.Count(c => c.AddedFailure), RemovedFailures = changes.Count(c => c.RemovedFailure),
                Pairs = pairs, BothDirections = pairs.Count(p => p.BothSustained)
            };
        }).ToArray();
    }

    static void RunTurnMatrix(string root, LandmarkFit fit, string? verify)
    {
        var rows = new List<TurnRow>();
        var actions = new List<TurnLog>();
        var changes = new Dictionary<string, TurnComparison>();
        var spans = new Dictionary<string, PostSpans?>();
        foreach (var group in TurnMatrix().GroupBy(c => c.Basis))
        {
            var original = group.Single(c => c.Mode == TurnMode.Off);
            var basis = TurnFlight(root, original, fit);
            foreach (var c in group)
            {
                var (row, pair) = c == original ? basis : TurnFlight(root, c, fit, SelectedWindows);
                var run = pair.Run;
                TurnAction[] Log(Seat seat)
                {
                    var log = pair.Actions[(int)seat];
                    var detail = seat == Seat.A ? row.A : row.B;
                    int? expected = c.For(seat, SelectedWindows).Mode == TurnMode.Off ? null : detail.Reacquired;
                    var entries = log.Select(a => a with { Steps = Math.Min(WindowSteps, row.Flight.Steps - a.Tick) }).ToArray();
                    if (detail.Trigger != expected || entries.Sum(a => a.Steps) != detail.ActiveSteps)
                        throw new InvalidDataException($"MA-04 turn duration {c.Key} {seat}");
                    return entries;
                }
                rows.Add(row);
                actions.Add(new(c.Key, Log(Seat.A), Log(Seat.B)));
                changes.Add(c.Key, CompareTurns(row, run, basis.Row, basis.Pair.Run));
                spans.Add(c.Key, Ranges(run, row));
                if (rows.Count % 100 == 0) Console.WriteLine($"MA-04 turns {rows.Count} replayed");
            }
        }
        var folder = ReportFiles(root, "turns-matrix", verify, new()
        {
            ["flights.json"] = rows, ["actions.json"] = actions, ["contrasts.json"] = changes, ["spans.json"] = spans,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-matrix-v1", FrozenCandidate, FrozenPlan, Hz = 120, WindowSteps, ShortSteps,
                SelectedWindows, Engine = Solver.Native, Flights = rows.Count, Steps = rows.Sum(r => r.Flight.Steps),
                Groups = TurnGroups(rows, changes)
            }
        });
        Console.WriteLine($"PASS MA-04 turns {rows.Count} flights with replay: {folder}");
    }
}
