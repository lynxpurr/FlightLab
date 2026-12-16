using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    // Deliver the first local return, then suppress subsequent markers.
    // Observe is pure. Only successful joint steps advance the two filters.
    sealed class MaskAfterReturn(IPairScene scene, Trial mask, int maskWindows) : IPairScene
    {
        enum Phase { Waiting, Seen, Lost, Returned }
        readonly int[] elapsed = new int[2];
        readonly Phase[] phases = new Phase[2];
        public Flight Start(Seat seat) => scene.Start(seat);
        public PairSense Observe(Seat seat, PairPose self, PairPose other) =>
            elapsed[(int)seat] >= maskWindows ? new(self.Local, default, PairSignal.None) : scene.Observe(seat, self, other);

        public void Commit(PairRequest request)
        {
            if (!Enabled(mask, request.Seat)) return;
            ref var state = ref phases[(int)request.Seat];
            state = (state, request.Sense.Other.Visible) switch
            {
                (Phase.Waiting, true) => Phase.Seen,
                (Phase.Seen, false) => Phase.Lost,
                (Phase.Lost, true) => Phase.Returned,
                _ => state
            };
            if (state == Phase.Returned) elapsed[(int)request.Seat]++;
        }
    }

    sealed record FeedbackSeat(int? Returned, int? MaskFrom, int? FirstMarkerDifference, int? FirstPulseDifference,
        int? FirstPilotDifference, int? FirstAppliedDifference, int ChangedPilotWindows, int ChangedAppliedWindows);
    sealed record FeedbackRow(string Key, TurnMode Mode, Trial Mask, int Steps, OpenEnd End, int CommonFrames,
        FeedbackSeat A, FeedbackSeat B, int? FirstFrameDifference, bool SameFlight);

    static Controls UnderlyingPilot(SearchPilots p, Seat seat, Decision d)
    {
        var actions = p.Actions[(int)seat];
        if (actions.Count == 0 || d.Request.Tick < actions[0].Tick || d.Request.Tick > actions[^1].Tick) return d.Applied;
        var a = actions[(d.Request.Tick - actions[0].Tick) / WindowSteps];
        if (a.Tick != d.Request.Tick) throw new InvalidDataException("MA-04 feedback action timing");
        return d.Applied with { Roll = a.BeforeRoll, Yaw = a.BeforeYaw };
    }

    static FeedbackRow CompareFeedback(string key, TurnMode mode, Trial mask, SearchPilots control, SearchPilots test,
        int maskWindows = 1, Trial releaseChange = Trial.Off)
    {
        var x = control.Run;
        var y = test.Run;
        int common = Math.Min(x.Frames.Count, y.Frames.Count);
        int? frame = null;
        for (int i = 0; i < common; i++)
            if (x.Frames[i] != y.Frames[i]) { frame = i; break; }

        FeedbackSeat Compare(Seat seat)
        {
            var back = TurnDetail(test, seat).Reacquired;
            int? from = Enabled(mask, seat) ? back + maskWindows * WindowSteps : null;
            int? marker = null, pulse = null, pilot = null, applied = null;
            int changed = 0, flown = 0;
            foreach (var (a, b) in x.Log(seat).Zip(y.Log(seat)))
            {
                int t = b.Request.Tick;
                if (t >= from && b.Request.Sense.Other.Visible)
                    throw new InvalidDataException("MA-04 marker leaked after return");
                if (a.Request.Sense.Other != b.Request.Sense.Other) marker ??= t;
                if (!a.Pulses.SequenceEqual(b.Pulses)) pulse ??= t;
                if (UnderlyingPilot(control, seat, a) != UnderlyingPilot(test, seat, b)) { pilot ??= t + 1; changed++; }
                if (a.Applied != b.Applied) { applied ??= t + 1; flown++; }
            }
            return new(back, from, marker, pulse, pilot, applied, changed, flown);
        }
        var left = Compare(Seat.A);
        var right = Compare(Seat.B);
        int? first = new[] { left.FirstAppliedDifference, right.FirstAppliedDifference }.Min();
        int? from = new[] { left.MaskFrom, right.MaskFrom,
            Enabled(releaseChange, Seat.A) ? left.Returned + SelectedWindows * WindowSteps : null,
            Enabled(releaseChange, Seat.B) ? right.Returned + SelectedWindows * WindowSteps : null }.Min();
        if (frame != first || frame == null && x.Frames.Count != y.Frames.Count ||
            first != null && (from == null || first <= from))
            throw new InvalidDataException($"MA-04 unexplained feedback divergence {key}");
        var end = y.Frames[^1];
        return new(key, mode, mask, end.Tick, end.End!.Value, common, left, right, frame, frame == null);
    }

    static void RunFeedback(string root, LandmarkFit fit, string? verify)
    {
        var rows = new List<FeedbackRow>();
        foreach (var c in MainTurns())
        foreach (var mode in new[] { TurnMode.Off, TurnMode.Opposite })
        {
            var scene = c.Scene();
            var direct = c.Pilot == PilotType.Direct ? fit : null;
            var rule = new TurnRule(mode, SelectedWindows);
            SearchPilots Fly(Trial mask)
            {
                var pair = FlySearch(root, scene, c.Assist, c.Assist, direct, c.Layout.Mirror, rule, rule, mask);
                VerifySearch(scene, pair, c.Assist, c.Assist, direct, rule, rule, mask);
                return pair;
            }
            var reference = Fly(Trial.Off);
            foreach (var mask in Plan)
            {
                var test = mask == Trial.Off ? reference : Fly(mask);
                rows.Add(CompareFeedback(c.Key, mode, mask, reference, test));
            }
        }
        var groups = rows.GroupBy(r => new { r.Mode, r.Mask }).Select(g => new
        {
            g.Key, Flights = g.Count(), Identical = g.Count(r => r.SameFlight),
            Ends = g.CountBy(r => r.End).ToDictionary(),
            ChangedPilotWindows = g.Sum(r => r.A.ChangedPilotWindows + r.B.ChangedPilotWindows),
            ChangedAppliedWindows = g.Sum(r => r.A.ChangedAppliedWindows + r.B.ChangedAppliedWindows)
        }).ToArray();
        var path = ReportFiles(root, "turns-feedback", verify, new()
        {
            ["feedback.json"] = new
            {
                Format = "FLY-004/ma-04-turns-feedback-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows,
                Flights = rows.Count, Steps = rows.Sum(r => r.Steps), Groups = groups, Rows = rows
            }
        });
        Console.WriteLine($"PASS MA-04 feedback {rows.Count} flights with independent replay: {path}");
    }
}
