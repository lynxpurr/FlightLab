using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    enum PilotType { Teacher, Direct }
    sealed record SearchCase(Layout Layout, Mode View, PilotType Pilot, Assist Assist, Trial Switch)
    {
        public string Key => $"{Layout.Name}-{View}-{Pilot}-{Assist}-{Switch}";
        public Assist For(Seat seat) => Enabled(Switch, seat) ? Assist : Assist.Off;
        public Scene Scene() => new(Layout, View is Mode.Dual or Mode.ASees, View is Mode.Dual or Mode.BSees);
    }
    sealed record Effort(int ActiveWindows, int ActiveSteps, int ChangedWindows, double TurnDegrees);
    sealed record SearchRow(SearchCase Case, Assessment Flight, Effort A, Effort B);
    sealed record ActionLog(string Key, Adjustment[] A, Adjustment[] B);
    sealed record SearchDelta(string Key, string Control, double GapChangeM, double TurnChangeA, double TurnChangeB,
        bool GainedMutual, bool LostMutual, bool LostSeparation, bool NewFailure, bool RemovedFailure);

    static IEnumerable<SearchCase> SearchMatrix()
    {
        // Only previously flown layouts. Include both fixed turn signs in
        // both orientations. Neither is chosen from the partner flight.
        foreach (var layout in HoldoutPlan().Layouts.Concat(VisibilityPlan().Layouts))
        {
            bool shallow = PairName(layout) == "Shallow", first = PairName(layout) == "H01";
            Mode[] modes = first || shallow ? [Mode.Dual, Mode.ASees, Mode.BSees, Mode.Blind] : [Mode.Dual];
            foreach (var view in modes)
            foreach (var pilot in Enum.GetValues<PilotType>())
            {
                yield return new(layout, view, pilot, Assist.Off, Trial.Off);
                foreach (var assist in Enum.GetValues<Assist>().Skip(1))
                {
                    bool scan = assist is Assist.ScanLeft or Assist.ScanRight;
                    if (!shallow && scan != first) continue;
                    foreach (var seats in Plan.Skip(1))
                        yield return new(layout, view, pilot, assist, seats);
                }
            }
        }
    }

    static double Turn(Trace trace, Seat seat)
    {
        double total = 0;
        float prior = TwinObservation.Heading(trace.Frames[0].At(seat));
        foreach (var frame in trace.Frames.Skip(1))
        {
            float current = TwinObservation.Heading(frame.At(seat));
            float diff = Math.Abs(current - prior);
            total += Math.Min(diff, 360 - diff);
            prior = current;
        }
        return total;
    }

    static SearchPilots FlySearch(string root, IPairScene scene, Assist a, Assist b, LandmarkFit? direct, bool reverse,
        TurnRule turnA = default, TurnRule turnB = default, Trial mask = Trial.Off, int maskWindows = 1)
    {
        var filter = mask == Trial.Off ? null : new MaskAfterReturn(scene, mask, maskWindows);
        using var clock = new PairClock(root, ShortSteps, reverse: reverse, scene: filter ?? scene);
        var pair = new SearchPilots(clock, a, b, direct, turnA, turnB);
        Seat first = reverse ? Seat.B : Seat.A;
        while (clock.End == null)
        {
            if (clock.Tick % WindowSteps == 0 && (!pair.Prepare(first) || !pair.Prepare(PairClock.Peer(first))) ||
                !pair.Step()) throw new InvalidDataException($"MA-04 search stalled at {clock.Tick}: {clock.Failure}");
            if (filter != null && clock.Tick % WindowSteps == 1)
            {
                filter.Commit(pair.Run.A[^1].Request);
                filter.Commit(pair.Run.B[^1].Request);
            }
        }
        return pair;
    }

    static (SearchRow, ActionLog, Trace) SearchFlight(string root, SearchCase c, LandmarkFit readout)
    {
        var scene = c.Scene();
        var a = c.For(Seat.A);
        var b = c.For(Seat.B);
        var model = c.Pilot == PilotType.Direct ? readout : null;
        var pair = FlySearch(root, scene, a, b, model, c.Layout.Mirror);
        VerifySearch(scene, pair, a, b, model);
        var run = pair.Run;
        var flight = Assess(run, scene.SeeA, scene.SeeB, c.Key);
        Adjustment[] Changes(Seat seat) => pair.Changes[(int)seat].Select(x =>
            x with { Steps = Math.Min(x.Steps, flight.Steps - x.Sample) }).ToArray();
        var changes = new ActionLog(c.Key, Changes(Seat.A), Changes(Seat.B));
        Effort Cost(Seat seat, Adjustment[] list) => new(list.Length, list.Sum(v => v.Steps),
            list.Count(v => v.RollBefore != v.RollAfter || v.YawBefore != v.YawAfter), Turn(run, seat));
        return (new(c, flight, Cost(Seat.A, changes.A), Cost(Seat.B, changes.B)), changes, run);
    }

    static SearchDelta Delta(SearchRow test, SearchRow control)
    {
        var x = test.Flight;
        var y = control.Flight;
        return new(test.Case.Key, control.Case.Key, x.MinimumM - y.MinimumM,
            test.A.TurnDegrees - control.A.TurnDegrees, test.B.TurnDegrees - control.B.TurnDegrees,
            x.Events.FirstMutual != null && y.Events.FirstMutual == null,
            x.Events.FirstMutual == null && y.Events.FirstMutual != null,
            x.Events.Separation == null && y.Events.Separation != null,
            x.End != y.End && x.End != OpenEnd.Complete, x.End != y.End && y.End != OpenEnd.Complete);
    }

    public static void Search(string root, string source, string? verify)
    {
        var model = BaselineForPair(root, Path.GetFullPath(source), null);
        var rows = new Dictionary<SearchCase, SearchRow>();
        var changes = new List<ActionLog>();
        var post = new List<PostMeeting>();
        var controls = new List<FixedComparison>();
        foreach (var group in SearchMatrix().GroupBy(c => (c.Layout, c.View, c.Pilot)))
        {
            var traces = new Dictionary<Assist, (SearchCase Case, Trace Run)>();
            foreach (var c in group)
            {
                var (row, actions, run) = SearchFlight(root, c, model.Readout);
                rows.Add(c, row);
                changes.Add(actions);
                if (row.Flight.Events.Reunion is { } reunion)
                    post.Add(InspectPost(c.Key, run, reunion.Confirmed, row.Flight.AfterReunion!));
                if (c.Switch == Trial.Both && c.Assist is Assist.LastSide or Assist.FixedLeft or Assist.FixedRight)
                    traces.Add(c.Assist, (c, run));
                if (rows.Count % 100 == 0) Console.WriteLine($"MA-04 search {rows.Count} verified");
            }
            if (!traces.TryGetValue(Assist.LastSide, out var basis)) continue;
            foreach (var sign in new[] { Assist.FixedLeft, Assist.FixedRight })
            {
                var control = traces[sign];
                controls.Add(CompareFixed(basis.Case, basis.Run, control.Case, control.Run));
            }
        }
        var diffs = rows.Values.Select(row =>
            Delta(row, rows[row.Case with { Assist = Assist.Off, Switch = Trial.Off }])).ToDictionary(d => d.Key);
        var groups = rows.Values.GroupBy(r => new
        {
            Block = PairName(r.Case.Layout) switch { "H01" => "H01", "Shallow" => "Shallow", _ => "H02-H08" },
            r.Case.View, r.Case.Pilot, r.Case.Assist, r.Case.Switch
        }).Select(g =>
        {
            var pairs = g.GroupBy(r => PairName(r.Case.Layout)).ToArray();
            if (pairs.Any(p => p.Count() != 2 || p.Count(r => r.Case.Layout.Mirror) != 1))
                throw new InvalidDataException("Unpaired MA-04 search flight");
            var delta = g.Select(r => diffs[r.Case.Key]).ToArray();
            var f = g.Select(r => r.Flight).ToArray();
            return new
            {
                g.Key, Flights = f.Length, Outcomes = f.CountBy(r => r.Outcome).ToDictionary(),
                Mutual = f.Count(r => r.Events.FirstMutual != null), GainedMutual = delta.Count(d => d.GainedMutual),
                LostMutual = delta.Count(d => d.LostMutual), Separated = f.Count(r => r.Events.Separation != null),
                LostSeparation = delta.Count(d => d.LostSeparation),
                A = f.Count(r => r.Events.After?.A != null), B = f.Count(r => r.Events.After?.B != null),
                MutualReturns = f.Count(r => r.Events.After?.Mutual != null), Reunited = f.Count(r => r.Events.Scored),
                BothDirections = pairs.Count(p => p.All(r => r.Flight.Events.Scored)),
                Together = f.Count(r => r.Together.Sustained), PostSamples = f.Count(r => r.AfterReunion != null),
                PostSustained = f.Any(r => r.AfterReunion != null) ? f.Count(r => r.AfterReunion?.Sustained == true) : (int?)null,
                MinimumM = f.Min(r => r.MinimumM), AddedFailures = delta.Count(d => d.NewFailure),
                RemovedFailures = delta.Count(d => d.RemovedFailure), ActiveStepsA = g.Sum(r => r.A.ActiveSteps),
                ActiveStepsB = g.Sum(r => r.B.ActiveSteps), TurnChangeA = delta.Sum(d => d.TurnChangeA),
                TurnChangeB = delta.Sum(d => d.TurnChangeB)
            };
        }).ToArray();
        var folder = ReportFiles(root, "search", verify, new()
        {
            ["flights.json"] = rows.Values.ToArray(), ["actions.json"] = changes, ["contrasts.json"] = diffs.Values.ToArray(),
            ["audit.json"] = new { FixedComparisons = controls, AfterReunion = post },
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-search-dev-v1", FrozenCandidate, FrozenPlan, Hz = 120, WindowSteps, ShortSteps,
                SweepLeg, SearchLimit, CompanionMemory.Lifetime, Channel = 0, Engine = Solver.Native,
                Flights = rows.Count, Steps = rows.Values.Sum(r => r.Flight.Steps), Groups = groups
            }
        });
        Console.WriteLine($"PASS MA-04 search {rows.Count} development flights with independent replay: {folder}");
    }
}
