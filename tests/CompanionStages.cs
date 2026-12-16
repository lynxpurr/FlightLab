using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    // Observer only. Each segment consists exclusively of fully flown windows.
    sealed record Segment(int Start, int Windows)
    {
        public int Until => Start + Windows * WindowSteps;
    }
    sealed record Milestone(int Start, int LastSample, int Confirmed);
    sealed record SeatStages(int? First, int? Lost, int? FirstRecall, int? Returned,
        Segment[] Visible, Segment[] Absent, Segment[] Recall);
    sealed record AfterLoss(int RemainingSteps, int RemainingWindows, int? A, int? B, int? Mutual,
        int? DelayA, int? DelayB, int? DelayMutual, int LongestMutualWindows);
    sealed record Events(SeatStages A, SeatStages B, string Discovery, Milestone? FirstMutual,
        Milestone? Separation, AfterLoss? After, Milestone? Reunion, int? ReunionDelay, bool Scored, string Progress);
    sealed record Maintenance(int? Start, int? Confirmed, int? LongestStart, int LongestSteps, bool Sustained);
    sealed record TailSeat(bool Visible, int? HistoryAge, Controls Applied);
    sealed record Tail(int Sample, int FirstApplied, TailSeat A, TailSeat B);
    sealed record Assessment(int Steps, int Windows, int TailSteps, Tail? Partial, OpenEnd End,
        double MinimumM, int ClosestStep, double FinalM, string Outcome, Events Events,
        Maintenance Together, Maintenance? AfterReunion);

    static Segment[] Segments(IEnumerable<bool> flags)
    {
        var result = new List<Segment>();
        int tick = 0, length = 0;
        foreach (bool flag in flags.Append(false))
        {
            if (flag) length++;
            else if (length > 0)
            {
                result.Add(new(tick - length * WindowSteps, length));
                length = 0;
            }
            tick += WindowSteps;
        }
        return result.ToArray();
    }

    readonly record struct Sample(bool A, bool B, bool RecallA = false, bool RecallB = false);

    // Derive the first qualifying intervals from maximal runs, independently
    // of the counter-based ObserveMeeting implementation used in results.json.
    static Events Timeline(Sample[] samples, int steps, OpenEnd end)
    {
        if (end is not (OpenEnd.Complete or OpenEnd.Contact or OpenEnd.Boundary))
            throw new InvalidDataException("MA-04 technical termination");
        if (samples.Length != steps / WindowSteps || samples.Any(s => s.A && s.RecallA || s.B && s.RecallB))
            throw new InvalidDataException("MA-04 inconsistent complete windows");
        SeatStages History(Func<Sample, bool> visible, Func<Sample, bool> recall)
        {
            var seen = Segments(samples.Select(visible));
            var unseen = Segments(samples.Select(s => !visible(s)));
            var cache = Segments(samples.Select(recall));
            return new(seen.FirstOrDefault()?.Start, unseen.FirstOrDefault(i => i.Start > 0)?.Start,
                cache.FirstOrDefault()?.Start, seen.ElementAtOrDefault(1)?.Start, seen, unseen, cache);
        }

        static Milestone? First(Segment[] runs, int? from, int required)
        {
            var span = runs.FirstOrDefault(r => r.Start >= from && r.Windows >= required);
            if (span == null) return null;
            int confirm = span.Start + required * WindowSteps;
            return new(span.Start, confirm - WindowSteps, confirm);
        }

        var a = History(s => s.A, s => s.RecallA);
        var b = History(s => s.B, s => s.RecallB);
        var mutual = Segments(samples.Select(s => s.A && s.B));
        var absent = Segments(samples.Select(s => !s.A && !s.B));
        var first = First(mutual, 0, 1);
        var loss = First(absent, first?.Confirmed, 20);
        var reunion = First(mutual, loss?.Confirmed, 20);
        string discovery = first != null ? "Mutual" : (a.First, b.First) switch
        {
            (null, null) => "Neither", (_, null) => "AOnly", (null, _) => "BOnly", _ => "Asynchronous"
        };
        AfterLoss? after = null;
        if (loss != null)
        {
            int from = loss.Confirmed;
            int? x = First(a.Visible, from, 1)?.Start, y = First(b.Visible, from, 1)?.Start;
            int? both = First(mutual, from, 1)?.Start;
            after = new(steps - from, (steps - from) / WindowSteps, x, y, both, x - from, y - from, both - from,
                mutual.Where(r => r.Start >= from).Select(r => r.Windows).DefaultIfEmpty().Max());
        }
        bool scored = reunion != null && end == OpenEnd.Complete;
        string progress = first == null ? discovery : after == null ? "NoSeparation" :
            reunion != null ? scored ? "Reunited" : "StoppedAfterReunion" :
            after.Mutual != null ? "ShortMutual" : after.A == null && after.B == null ? "NoReturn" :
            after.A != null && after.B != null ? "AsynchronousReturn" : after.A != null ? "AReturn" : "BReturn";
        return new(a, b, discovery, first, loss, after, reunion, reunion?.Start - loss?.Start, scored, progress);
    }

    // Count intervals with two eligible endpoints. Start again at the
    // confirmation frame so that no part of a preceding streak carries over.
    static Maintenance Maintain(List<PairFrame> frames, int from, OpenEnd end)
    {
        int? start = null, best = null;
        int streak = 0, longest = 0;
        bool previous = false;
        for (int i = from; i < frames.Count; i++)
        {
            var frame = frames[i];
            float distance = Vector3.Distance(frame.A.Position, frame.B.Position);
            float angle = Math.Abs(TwinObservation.Heading(frame.A) - TwinObservation.Heading(frame.B));
            bool eligible = distance is >= NearM and <= FarM && Math.Min(angle, 360 - angle) <= HeadingDegrees;
            streak = previous && eligible ? streak + 1 : 0;
            previous = eligible;
            if (streak == TogetherSteps) start ??= i - streak;
            if (streak > longest) { longest = streak; best = i - streak; }
        }
        return new(start, start + TogetherSteps, best, longest, start != null && end == OpenEnd.Complete);
    }

    static Assessment Assess(Episode episode) =>
        Assess(episode.Run, episode.Case.Sees(Seat.A), episode.Case.Sees(Seat.B), episode.Case.Name());

    static Assessment Assess(Trace run, bool seeA, bool seeB, string name)
    {
        var last = run.Frames[^1];
        int count = last.Tick / WindowSteps, tail = last.Tick % WindowSteps;
        int decisions = count + (tail > 0 ? 1 : 0);
        if (run.A.Count != decisions || run.B.Count != decisions || run.Frames.Count != last.Tick + 1 ||
            run.Frames.Where((f, i) => f.Tick != i || (f.End != null) != (i == last.Tick)).Any() ||
            last.End == OpenEnd.Complete && last.Tick != ShortSteps)
            throw new InvalidDataException("MA-04 incomplete timeline");
        var samples = new Sample[count];
        for (int i = 0; i < decisions; i++)
        {
            var a = run.A[i];
            var b = run.B[i];
            bool Valid(Decision d, Seat seat, Guid session) => d.Request.Run == run.Id.Run &&
                d.Request.Session == session && d.Request.Seat == seat && d.Request.Window == i &&
                d.Request.Tick == i * WindowSteps && run.Frames[d.Request.Tick + 1].At(seat).Applied == d.Applied;
            if (!Valid(a, Seat.A, run.Id.A) || !Valid(b, Seat.B, run.Id.B))
                throw new InvalidDataException("MA-04 decision order or application");
            if (i < count) samples[i] = new(a.Request.Sense.Other.Visible, b.Request.Sense.Other.Visible,
                a.History?.Age > 0, b.History?.Age > 0);
        }
        static TailSeat Partial(Decision d) => new(d.Request.Sense.Other.Visible, d.History?.Age, d.Applied);
        Tail? partial = tail == 0 ? null : new(last.Tick - tail, last.Tick - tail + 1, Partial(run.A[^1]), Partial(run.B[^1]));
        var end = last.End!.Value;
        var events = Timeline(samples, last.Tick, end);
        var whole = Maintain(run.Frames, 0, end);
        var post = events.Reunion == null ? null : Maintain(run.Frames, events.Reunion.Confirmed, end);
        var meeting = ObserveMeeting(samples.Select(s => (s.A, s.B)), end);
        var sight = InspectSight(run, meeting, seeA, seeB, name);
        int window = 0;
        foreach (var interval in sight.Intervals)
        {
            if (interval.Start != window * WindowSteps || interval.Windows <= 0)
                throw new InvalidDataException("MA-04 broken sight interval");
            for (int j = 0; j < interval.Windows; j++, window++)
                if (window >= count || (samples[window].A, samples[window].B) !=
                    (interval.A == Sight.Visible, interval.B == Sight.Visible))
                    throw new InvalidDataException("MA-04 sight interval mismatch");
        }
        if (window != count || events.A.Visible.Sum(s => s.Windows) != sight.SeenA ||
            events.B.Visible.Sum(s => s.Windows) != sight.SeenB || events.A.Recall.Sum(s => s.Windows) != sight.RecallA ||
            events.B.Recall.Sum(s => s.Windows) != sight.RecallB || meeting != new Meeting(events.FirstMutual?.Start,
                events.Separation?.Start, events.Reunion?.Start, events.Scored) ||
            Together(run.Frames, end) != new Duration(whole.LongestSteps, whole.Sustained))
            throw new InvalidDataException($"MA-04 stage disagreement {name}");
        var nearest = run.Frames.MinBy(f => f.Gap.Metres)!;
        return new(last.Tick, count, tail, partial, end, nearest.Gap.Metres, nearest.Tick, last.Gap.Metres,
            sight.Outcome, events, whole, post);
    }
}
