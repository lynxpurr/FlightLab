using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class TwinBatch
{
    sealed record Difference(int? Sense, int? Pulses, int? Spikes, int? Counts, int? Action, int? Position,
        float MaxDistanceM);
    sealed record Effects(Difference PresenceA, Difference PresenceB, Difference FeedbackA, Difference FeedbackB,
        Difference? DirectA, Difference? DirectB, int NeuralWindows, int UnequalCounts);

    static Difference Compare(Trace test, Trace control, Seat seat, bool direct = false)
    {
        var a = test.Log(seat);
        var b = control.Log(seat);
        int? First(Func<Sample, Sample, bool> changed)
        {
            for (int i = 0; i < a.Count; i++)
                if (changed(a[i], b[i])) return i * WindowSteps;
            return null;
        }
        int? sense = First((x, y) => x.Request.Sense != y.Request.Sense || x.View != y.View);
        int? pulses = First((x, y) => !x.Pulses.SequenceEqual(y.Pulses));
        int? spikes = First((x, y) => x.Brain != null && y.Brain != null && x.Brain.Digest != y.Brain.Digest);
        int? counts = First((x, y) => x.Brain != null && !x.Brain.Counts.SequenceEqual(y.Brain?.Counts ?? y.Pulses));
        int? action = null, position = null;
        float max = 0;
        for (int k = 0; k <= PairSteps; k++)
        {
            var x = test.At(seat, k);
            var y = control.At(seat, k);
            if (x.Applied != y.Applied) action ??= k;
            if (x.Position != y.Position) position ??= k;
            max = Math.Max(max, Vector3.Distance(x.Position, y.Position));
        }
        static bool Early(int? effect, int? cause, int lag = 0) =>
            effect != null && (cause == null || effect < cause + lag);
        if (Early(pulses, sense) || Early(spikes, pulses) || !direct && Early(counts, spikes) ||
            Early(action, a[0].Brain == null ? sense : counts, 1) || Early(position, action))
            throw new InvalidDataException("MA-03 response precedes input");
        return new(sense, pulses, spikes, counts, action, position, max);
    }

    static Effects Analyze(Dictionary<Trial, Trace> runs)
    {
        var both = runs[Trial.Both];
        var blind = runs[Trial.Blind];
        var aOnly = runs[Trial.AOnly];
        var bOnly = runs[Trial.BOnly];
        bool neural = runs.TryGetValue(Trial.Direct, out var direct);
        static void Same(Trace x, Seat i, Trace y, Seat j)
        {
            if (!x.Log(i).Select(s => Encode(Normalize(s))).SequenceEqual(y.Log(j).Select(s => Encode(Normalize(s)))) ||
                !x.Frames.Select(f => f.End).SequenceEqual(y.Frames.Select(f => f.End)) ||
                Enumerable.Range(0, x.Frames.Count).Any(k => x.At(i, k) != y.At(j, k)))
                throw new InvalidDataException($"MA-03 aligned histories differ for {i}/{j}");
        }
        Same(blind, Seat.A, bOnly, Seat.A);
        Same(blind, Seat.B, aOnly, Seat.B);
        foreach (Seat seat in Enum.GetValues<Seat>())
        {
            Same(both, seat, runs[Trial.Order], seat);
            Same(both, seat, runs[Trial.Swap], PairClock.Peer(seat));
            if (neural) Same(both, seat, runs[Trial.Binding], seat);
        }
        foreach (var trial in new[] { Trial.Order, Trial.Swap, Trial.Binding }.Where(runs.ContainsKey))
            if (!both.Frames.Select(f => f.Gap).SequenceEqual(runs[trial].Frames.Select(f => f.Gap)))
                throw new InvalidDataException("MA-03 inconsistent separation");
        if (neural)
        {
            Same(runs[Trial.Solo], Seat.A, runs[Trial.Isolated], Seat.A);
            Same(runs[Trial.Isolated], Seat.A, runs[Trial.Reset], Seat.B);
            Same(runs[Trial.Isolated], Seat.B, runs[Trial.Reset], Seat.A);
        }

        // Keep the observer's own channel open. Only the companion's ability
        // to see the observer differs. It must move before feedback is visible.
        var presenceA = Compare(aOnly, blind, Seat.A);
        var presenceB = Compare(bOnly, blind, Seat.B);
        var feedbackA = Compare(both, aOnly, Seat.A);
        var feedbackB = Compare(both, bOnly, Seat.B);
        static void CheckFeedback(Trace live, Trace one, Seat other, Difference d)
        {
            if (d.Sense is int k && live.At(other, k).Position == one.At(other, k).Position)
                throw new InvalidDataException("MA-03 feedback without a changed companion position");
        }
        CheckFeedback(both, aOnly, Seat.B, feedbackA);
        CheckFeedback(both, bOnly, Seat.A, feedbackB);
        var windows = runs.Where(p => !Individual(p.Key)).SelectMany(p => p.Value.A.Concat(p.Value.B))
            .Where(w => w.Brain != null).ToArray();
        return new(presenceA, presenceB, feedbackA, feedbackB,
            direct == null ? null : Compare(both, direct, Seat.A, true),
            direct == null ? null : Compare(both, direct, Seat.B, true),
            windows.Length, windows.Count(w => !w.Brain!.Counts.SequenceEqual(w.Pulses)));
    }
}
