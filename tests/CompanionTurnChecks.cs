using FlightLab;
using static FlightLab.Seat;
using static ExplorationBatch;

static partial class CompanionBatch
{
    static void CheckTurns(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var local = new PairSense(OpenSense.Capture(Flight.Level()), default, PairSignal.None);
        var id = new Identity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Proposal[] Drive(TurnRule rule, params float?[] bearings)
        {
            var log = new List<Decision>();
            var proposals = new List<Proposal>();
            SearchState prior = default;
            TurnState history = default;
            foreach (var angle in bearings)
            {
                var other = angle.HasValue ? new Neighbour(true, angle.Value, .1f, 0) : default;
                var q = new PairRequest(id.Run, A, id.A, log.Count, log.Count * 6, local with { Other = other });
                var raw = Propose(q, prior, Assist.LastSide, null);
                history = ObserveTurn(history, prior, other);
                if (history != TurnPrefix(log, other)) throw new InvalidDataException("turn trigger mismatch");
                var adjusted = ApplyTurn(raw, rule, history);
                if (adjusted.Decision.Applied.Pitch != raw.Decision.Applied.Pitch ||
                    adjusted.Decision.Applied.Thrust != raw.Decision.Applied.Thrust ||
                    adjusted.Decision.Signal != raw.Decision.Signal || adjusted.Decision.Pulses != raw.Decision.Pulses)
                    throw new InvalidDataException("turn changed vertical command or encoding");
                proposals.Add(adjusted);
                log.Add(adjusted.Decision);
                prior = adjusted.Next;
            }
            return proposals.ToArray();
        }

        var turn = new TurnRule(TurnMode.Opposite, 2);
        var sequence = Drive(turn, null, .8f, -.4f, null, -.2f, null, .1f);
        check("no turn on first discovery, continuous sight or loss", sequence.Take(4).All(p => p.Override == null) &&
            Drive(turn, null, null, null).All(p => p.Override == null));
        check("local return turns once with first bearing, then levels across another return",
            sequence[4] is { Turn: (1, 4), Override: { Tick: 24, Direction: -1, Yaw: -1 } } &&
            sequence[5].Override is { Visible: false, Direction: -1 } &&
            sequence[6] is { Turn: (1, 4), Override: { Direction: 0, Yaw: 0 } });
        check("mirror, zero angle, unmodified and level controls",
            Drive(turn, -.8f, null, .3f)[2].Override?.Yaw == 1 &&
            Drive(turn, 0, null, -.1f)[2].Override?.Yaw == 0 &&
            Drive(new(TurnMode.FirstSide, 2), .8f, null, -.2f)[2].Override?.Yaw == 1 &&
            Drive(new(TurnMode.Level, 2), .8f, null, -.2f)[2].Override?.Yaw == 0 &&
            Drive(default, .8f, null, -.2f)[2].Override == null);
        check("later markers cannot change a committed turn",
            Encode(sequence[4]) == Encode(Drive(turn, null, .8f, -.4f, null, -.2f, .6f)[4]));
        var ninety = Drive(new(TurnMode.Opposite, 90), [.5f, null, -.4f, .. new float?[90]]);
        check("90 active yaw windows stop exactly at 540 steps", ninety[91].Override?.Direction == -1 &&
            ninety[92].Override is { Tick: 552, Direction: 0 });

        var release = new TurnRule(TurnMode.Opposite, SelectedWindows, Release: true);
        float?[] stream = [.5f, null, -.4f, .. new float?[90], .2f, null, -.1f];
        var restored = Drive(release, stream);
        var plain = Drive(default, stream);
        check("handover resumes the live pilot at the exact boundary and never rearms",
            restored[91].Override?.Direction == -1 && restored[92].Adjustment?.BearingAfter == -1 &&
            restored.Skip(92).Zip(plain.Skip(92)).All(p => p.First is { Override: null, Turn.Returned: 2 } &&
                Encode(p.First.Decision) == Encode(p.Second.Decision)));
        var later = Drive(release, [.5f, null, null, null, .3f, .. new float?[90]]);
        check("independent release clocks under staggered loss", later[92].Override?.Direction == -1 &&
            later[93].Override?.Direction == -1 && later[94].Override == null);
        var filter = new MaskAfterReturn(new TwinScene(true, true, false), Trial.Both, 2);
        var left = PairPose.Capture(filter.Start(A));
        var right = PairPose.Capture(filter.Start(B));
        bool Visible(Seat seat) => filter.Observe(seat, seat == A ? left : right, seat == A ? right : left).Other.Visible;
        foreach (var i in new[] { 0, 1, 2, 3 })
        {
            filter.Commit(restored[i].Decision.Request);
            if (i < 3) filter.Commit(restored[i].Decision.Request with { Seat = B, Session = id.B });
        }
        check("mask counts committed return windows per seat even across another loss",
            !Visible(A) && Visible(B) && Visible(B));
        filter.Commit(restored[3].Decision.Request with { Seat = B, Session = id.B });
        check("second mask starts only after its own last commit", !Visible(B));

        using (var clock = new PairClock(root, 12, scene: new Occlusion()))
        {
            var pilots = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, null, turn, turn);
            bool waiting = pilots.Prepare(B) && !pilots.Step() && pilots.TurnHistory(B) == default;
            clock.Paused = true;
            bool frozen = !pilots.Prepare(A) && !pilots.Step();
            clock.Paused = false;
            bool ready = pilots.Prepare(A);
            clock.Reviewing = true;
            check("turn history waits for both commits across pause and review", waiting && frozen && ready &&
                !pilots.Step() && pilots.TurnHistory(A) == default && pilots.TurnHistory(B) == default);
            clock.Reviewing = false;
            check("distinct committed first bearings", pilots.Step() &&
                pilots.TurnHistory(A) == new TurnState(1, null) && pilots.TurnHistory(B) == new TurnState(-1, null));
        }
        foreach (var failed in Enum.GetValues<Seat>())
        {
            using var clock = new PairClock(root, 12, scene: new Occlusion(), integrate: (seat, solver, plane, axes) =>
            {
                if (seat == failed) throw new InvalidDataException("turn failure");
                solver.Step(plane, axes);
            });
            var pilots = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, null, turn, turn);
            check($"fresh turn state and rollback on {failed} fault", pilots.Prepare(A) && pilots.Prepare(B) &&
                !pilots.Step() && clock.End == OpenEnd.Fault && pilots.TurnHistory(A) == default &&
                pilots.TurnHistory(B) == default && pilots.Run.A.Count == 0 && pilots.Run.B.Count == 0);
        }

        var scene = new Scene(HoldoutPlan().Layouts[2]);
        var plan = new TurnRule(TurnMode.Opposite, 90);
        var run = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, false, plan, plan);
        var reverse = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, true, plan, plan);
        check("return turn is independent of request and solver order", run.Actions.All(l => l.Count > 90) &&
            run.Run.Frames.SequenceEqual(reverse.Run.Frames) && run.Actions[0].SequenceEqual(reverse.Actions[0]));
        VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, null, plan, plan);
        var matrix = TurnMatrix().ToArray();
        check("turn matrix preserves distinct reference flights and seat controls",
            matrix.Length == 1160 && matrix.DistinctBy(c => c.Key).Count() == matrix.Length &&
            matrix.GroupBy(c => c.Basis).Count() == 244 && matrix.GroupBy(c => c.Basis).All(g =>
                g.Count(c => c.Mode == TurnMode.Off && c.Seats == Trial.Off) == 1 &&
                g.Count() == (PairName(g.Key.Layout) is "H01" or "Shallow" ? 2 : 10)));
        var live = FlySearch(root, new TwinScene(true, true, false), Assist.LastSide, Assist.LastSide, null, false, plan);
        var swap = FlySearch(root, new TwinScene(true, true, true), Assist.LastSide, Assist.LastSide, null, true, default, plan);
        check("single-seat turn follows exchanged aircraft",
            live.Actions[0].Count > 0 && live.Actions[1].Count == 0 && swap.Actions[0].Count == 0 &&
            live.Actions[0].SequenceEqual(swap.Actions[1]) &&
            live.Run.Frames.Select(f => f with { A = f.B, B = f.A }).SequenceEqual(swap.Run.Frames));

        var basis = MainTurns().First(c => c.Layout == scene.Layout && c.Pilot == PilotType.Teacher);
        var control = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, false);
        TurnRow TestRow(SearchPilots pilots, TurnCase c)
        {
            var f = Assess(pilots.Run, true, true, c.Key);
            return new(c, f, TurnDetail(pilots, A), TurnDetail(pilots, B),
                InspectPost(c.Key, pilots.Run, f.Events.Reunion!.Confirmed, f.AfterReunion!));
        }
        var original = TestRow(control, new(basis, TurnMode.Off, Trial.Off));
        var changed = TestRow(run, new(basis, TurnMode.Opposite, Trial.Both));
        var contrast = CompareTurns(changed, run.Run, original, control.Run);
        check("H02 first real action and contiguous intervals agree with the observer",
            contrast.FirstChangedFrame == changed.A.Trigger + 1 && !contrast.AddedFailure &&
            Ranges(run.Run, changed)?.Joint is [{ Start: var first, Last: 7200, Intervals: >= 600 }] &&
            changed.Flight.AfterReunion is { Sustained: true } kept && kept.Confirmed == first + 600 &&
            Ranges(control.Run, original)?.Joint.Length == 0);
        reject("crossed turn references", "wrong turn reference", () =>
            CompareTurns(changed, run.Run, original with { Case = original.Case with
                { Basis = basis with { Assist = Assist.FixedRight } } }, control.Run));
        reject("fabricated joint frame", "inconsistent post-turn spans", () =>
            Ranges(run.Run, changed with { Post = changed.Post! with { Joint = 0 } }));
        var hidden = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, true, plan, plan, Trial.AOnly);
        VerifySearch(scene, hidden, Assist.LastSide, Assist.LastSide, null, plan, plan, Trial.AOnly);
        var cut = CompareFeedback(basis.Key, TurnMode.Opposite, Trial.AOnly, run, hidden);
        check("first local return delivered, later markers suppressed on A only",
            cut.A.Returned == changed.A.Reacquired && cut.A.MaskFrom == cut.A.Returned + 6 &&
            cut.A.FirstMarkerDifference == cut.A.MaskFrom && cut.A.FirstPulseDifference == cut.A.MaskFrom &&
            cut.B is { MaskFrom: null, FirstMarkerDifference: null, ChangedPilotWindows: 0 });
        check("post-return feedback changes underlying pilot but not overridden actions",
            cut.A.FirstPilotDifference == cut.A.MaskFrom + 1 && cut.A.ChangedPilotWindows > 0 &&
            cut.A.ChangedAppliedWindows == 0 && cut.SameFlight && cut.CommonFrames == 7201);
        reject("feedback mask omitted from replay", $"turn mismatch A at {cut.A.MaskFrom}", () =>
            VerifySearch(scene, hidden, Assist.LastSide, Assist.LastSide, null, plan, plan));
        reject("feedback mask crossed seats", $"turn mismatch A at {cut.A.MaskFrom}", () =>
            VerifySearch(scene, hidden, Assist.LastSide, Assist.LastSide, null, plan, plan, Trial.BOnly));
        var rawMask = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, false, mask: Trial.Both);
        VerifySearch(scene, rawMask, Assist.LastSide, Assist.LastSide, null, mask: Trial.Both);
        var effect = CompareFeedback(basis.Key, TurnMode.Off, Trial.Both, control, rawMask);
        check("original search responds to post-return feedback", !effect.SameFlight &&
            effect.A.FirstAppliedDifference == effect.A.MaskFrom + 1 &&
            effect.B.FirstAppliedDifference == effect.B.MaskFrom + 1 &&
            effect.FirstFrameDifference == effect.A.FirstAppliedDifference);
        var released = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, false, release, release);
        var lateCut = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, true, release, release,
            Trial.Both, SelectedWindows);
        VerifySearch(scene, lateCut, Assist.LastSide, Assist.LastSide, null, release, release, Trial.Both, SelectedWindows);
        int until = changed.A.Trigger!.Value + 540;
        check("late mask preserves turn prefix and first released sample has no override",
            released.Actions.All(x => x.Count == 90) && TurnDetail(released, A).ActiveSteps == 540 &&
            lateCut.Run.Frames.Take(until + 1).SequenceEqual(run.Run.Frames.Take(until + 1)) &&
            lateCut.Run.B.Skip(until / 6).All(d => !d.Request.Sense.Other.Visible));
        reject("continued override after release", "turn mismatch", () =>
            VerifySearch(scene, released, Assist.LastSide, Assist.LastSide, null, plan, plan));
        reject("early mask replayed as late mask", "turn mismatch", () =>
            VerifySearch(scene, hidden, Assist.LastSide, Assist.LastSide, null, plan, plan, Trial.AOnly, SelectedWindows));
        var held = MeasureRelease(basis, Trial.Off, run, run, null);
        var both = MeasureRelease(basis, Trial.Both, released, run, held);
        check("release compares the first pilot command and retains the old score separately",
            both.A.Before is { Overridden: true } && both.A.AtDue is { Overridden: false } sample &&
            sample.Applied == sample.Pilot && both.Contrast.FirstFrameDifference == until + 1 &&
            both.Post?.From == until && both.Post.Score.LongestSteps < TogetherSteps &&
            held.Post?.Score.Sustained == true);
        reject("mismatched release contrast", "wrong release reference", () =>
            MeasureRelease(basis with { Pilot = PilotType.Direct }, Trial.Both, released, run, held));
        reject("wrong marker horizon", "invalid release probe", () =>
            MeasureProbe(both, released, lateCut, Trial.Both, SelectedWindows - 1));
        var stop = release with { StopSearch = true };
        var stopped = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, true, stop, release);
        VerifySearch(scene, stopped, Assist.LastSide, Assist.LastSide, null, stop, release);
        var detail = ReleaseDetail(stopped, A, true);
        var streamA = EncodingLog(stopped, released, A, detail, true);
        check("stop search restores raw input exactly on the invisible seat's release",
            streamA.FirstDifferentSample == until && streamA.PostWindows == 0 &&
            stopped.Run.A[until / 6].Signal[0] == 0 && released.Run.A[until / 6].Signal[0] != 0 &&
            stopped.Run.Frames.Take(until + 1).SequenceEqual(released.Run.Frames.Take(until + 1)) &&
            stopped.Run.B[until / 6].Applied == released.Run.B[until / 6].Applied);
        reject("mistaken continued search after release", "control differs", () =>
            VerifySearch(scene, stopped, Assist.LastSide, Assist.LastSide, null, release, release));
        reject("search assistance exported as stopped", "invalid post-release search", () =>
            EncodingLog(released, released, A, both.A, true));
        var noMarker = local with { Other = default };
        var remembered = new SearchState(100, 95, -1, null);
        var blindRaw = LocalSearch(noMarker, remembered, Assist.LastSide, null, true);
        check("disable channel substitution without clearing local history",
            blindRaw is { Before: null, Next: { Side: -1, LastSeen: 95, Windows: 101 } } &&
            blindRaw.Signal[0] == 0 && LocalSearch(noMarker, remembered, Assist.LastSide, null).Signal[0] == -1);
        var bothRaw = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, true, stop, stop);
        var delayed = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, false, stop, stop, Trial.Both, 190);
        VerifySearch(scene, delayed, Assist.LastSide, Assist.LastSide, null, stop, stop, Trial.Both, 190);
        var probe = CompareProbe("fixture", basis, bothRaw, delayed, Trial.Both, 190);
        check("delayed withdrawal leaves every preceding command and pose unchanged",
            bothRaw.Run.Frames.Take(until + 601).SequenceEqual(delayed.Run.Frames.Take(until + 601)) &&
            probe.Contrast.B.MaskFrom == until + 600 && probe.Contrast.FirstFrameDifference == until + 601 &&
            probe.Contrast.B.FirstMarkerDifference == until + 600);
        reject("late withdrawal replayed as immediate", "control differs", () =>
            VerifySearch(scene, delayed, Assist.LastSide, Assist.LastSide, null, stop, stop, Trial.Both, 90));
        run.Actions[0][0] = run.Actions[0][0] with { Tick = 0 };
        reject("forged return action tick", "turn mismatch", () =>
            VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, null, plan, plan));
    }
}
