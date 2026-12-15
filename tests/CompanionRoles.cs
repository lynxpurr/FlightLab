using FlightLab;
using static FlightLab.PairClock;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    static IEnumerable<Condition> RoleCases(Layout layout, Seat observer)
    {
        foreach (var driver in Enum.GetValues<Driver>())
        foreach (var mode in new[] { Mode.Live, Mode.Replay })
        {
            yield return new(layout, driver, mode, observer, Trial.Off);
            yield return new(layout, driver, mode, observer, observer == Seat.A ? Trial.AOnly : Trial.BOnly);
        }
    }

    static StudyPlan RolePlan() => new("FLY-004/ma-04-roles-v1", Layout.Development,
        (from layout in Layout.Development from seat in Enum.GetValues<Seat>()
            from c in RoleCases(layout, seat) select c.Name()).ToArray(),
        "Observer vs continuous teacher; replay uses that driver's own live off peer; peer memory always off");

    static object Outcome(Episode episode)
    {
        var run = episode.Run;
        var end = run.Frames[^1];
        var nearest = run.Frames.MinBy(f => f.Gap.Metres)!;
        object? Pilot(Seat seat)
        {
            if (seat == episode.Case.Script()) return null;
            var log = run.Log(seat);
            var brain = episode.Responses[(int)seat];
            if (log.Count != (end.Tick + WindowSteps - 1) / WindowSteps ||
                brain.Count != (episode.Case.Neural(seat) ? log.Count : 0))
                throw new InvalidDataException("MA-04 missing decisions");
            return new
            {
                Windows = log.Count, NeuralWindows = brain.Count,
                Sight = log.Aggregate(default(TwinSight), (s, d) => s.Observe(d.Request)),
                Recalled = log.Count(d => d.History is { Age: > 0 }),
                UnequalCounts = brain.Zip(log).Count(p => !p.First.Counts.SequenceEqual(p.Second.Pulses)),
                FinalHeading = TwinObservation.Heading(end.At(seat))
            };
        }
        return new
        {
            Case = episode.Case.Name(), Steps = end.Tick, end.End, MinimumM = nearest.Gap.Metres,
            ClosestStep = nearest.Tick, FinalM = end.Gap.Metres, A = Pilot(Seat.A), B = Pilot(Seat.B)
        };
    }

    static object Contrast(Episode test, Episode control, Seat seat)
    {
        var x = test.Run;
        var y = control.Run;
        var log = x.Log(seat);
        var reference = y.Log(seat);
        if (log.Count == 0 || reference.Count == 0)
            throw new InvalidDataException("MA-04 compared a scripted pilot");
        Difference Diff(Func<Decision, Decision, bool> changed) => DifferenceOf(log, reference, changed);
        var perception = Diff((a, b) => a.Request.Sense.Other != b.Request.Sense.Other);
        var encoding = Diff((a, b) => !a.Signal.SequenceEqual(b.Signal));
        var pulses = Diff((a, b) => !a.Pulses.SequenceEqual(b.Pulses));
        var bx = test.Responses[(int)seat];
        var by = control.Responses[(int)seat];
        var spikes = bx.Count > 0 && by.Count > 0 ? DifferenceOf(bx, by, (a, b) => a.Digest != b.Digest) : null;
        var counts = DifferenceOf(bx.Count > 0 ? bx.Select(r => r.Counts) : log.Select(d => d.Pulses),
            by.Count > 0 ? by.Select(r => r.Counts) : reference.Select(d => d.Pulses),
            (a, b) => !a.SequenceEqual(b));
        var steering = Diff((a, b) => a.Lateral != b.Lateral);
        var action = Diff((a, b) => a.Applied != b.Applied);
        int? firstAction = action.FirstTick + 1;
        int? firstPosition = null;
        int last = Math.Min(x.Frames.Count, y.Frames.Count) - 1;
        float peak = 0, offset = 0;
        for (int k = 0; k <= last; k++)
        {
            var a = x.Frames[k].At(seat);
            var b = y.Frames[k].At(seat);
            if (a.Position != b.Position) firstPosition ??= k;
            offset = (a.Position - b.Position).Length();
            peak = Math.Max(peak, offset);
        }
        if (firstPosition is int pos && !(firstAction <= pos) ||
            steering.FirstTick is int steer && !(counts.FirstTick <= steer) ||
            action.FirstTick is int act && !(steering.FirstTick <= act))
            throw new InvalidDataException("MA-04 action or position precedes readout");
        if (test.Case.Driver == control.Case.Driver && test.Case.Sees(seat) == control.Case.Sees(seat) &&
            Enabled(test.Case.Memory, seat) == Enabled(control.Case.Memory, seat))
        {
            // The only potential cause is the companion's response.
            if (encoding.FirstTick is int k && !(perception.FirstTick <= k) ||
                perception.FirstTick is int p && (x.Frames[p].At(seat) != y.Frames[p].At(seat) ||
                    x.Frames[p].At(Peer(seat)).Position == y.Frames[p].At(Peer(seat)).Position))
                throw new InvalidDataException("MA-04 unobserved companion feedback");
        }
        return new
        {
            Test = test.Case.Name(), Control = control.Case.Name(), Seat = seat, Perception = perception,
            Encoding = encoding, Pulses = pulses, Spikes = spikes, Counts = counts, Steering = steering,
            ActionWindows = action.Windows, FirstAction = firstAction, FirstPosition = firstPosition,
            PeakOffsetM = peak, FinalOffsetM = offset, LastCommonStep = last,
            SameWorld = x.Frames.SequenceEqual(y.Frames)
        };
    }

    static void Roles(string root, StudyRun study)
    {
        foreach (var layout in study.Layouts)
        foreach (var seat in Enum.GetValues<Seat>())
        {
            var runs = new Dictionary<Condition, Episode>();
            foreach (var c in RoleCases(layout, seat))
            {
                var baseline = c with { Mode = Mode.Live, Memory = Trial.Off };
                var episode = ClosedLoop(root, study, c, c.Mode == Mode.Replay ? runs[baseline] : null);
                runs.Add(c, episode);
                study.Results.Add(Outcome(episode));
                if (c.Mode == Mode.Replay)
                {
                    var live = runs[c with { Mode = Mode.Live }];
                    if (c.Memory == Trial.Off && !episode.Run.Frames.SequenceEqual(live.Run.Frames))
                        throw new InvalidDataException("MA-04 replay did not restore live baseline");
                    study.Results.Add(Contrast(live, episode, seat));
                }
                if (c.Memory != Trial.Off)
                    study.Results.Add(Contrast(episode, runs[c with { Memory = Trial.Off }], seat));
                if (c.Driver == Driver.Neural)
                    study.Results.Add(Contrast(episode, runs[c with { Driver = Driver.Direct }], seat));
            }
            PlotGroup(study, runs);
        }
    }
}
