using FlightLab;
using static FlightLab.Seat;
using static ExplorationBatch;

static partial class CompanionBatch
{
    static void CheckSearch(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var hidden = new PairSense(OpenSense.Capture(Flight.Level()), default, PairSignal.None);
        PairSense Seen(float angle) => hidden with { Other = new(true, angle, .1f, 0) };
        var fit = Fixture().Readout;
        foreach (var direct in new LandmarkFit?[] { null, fit })
        {
            string driver = direct == null ? "teacher" : "direct";
            LocalControl Plan(PairSense s, SearchState state, Assist assist) => LocalSearch(s, state, assist, direct);
            LocalControl Lost(float angle, Assist assist, int age = 1)
            {
                var sight = Plan(Seen(angle), default, assist);
                return Plan(hidden, sight.Next with { Windows = age }, assist);
            }
            check($"{driver} scan uses only committed window count", new[] { 0, 19, 20, 59, 60, 79, 80 }.Select(i =>
                Plan(hidden, new(i, null, 0, null), Assist.ScanLeft).Signal[0]).SequenceEqual(new double[] { -1, -1, 1, 1, -1, -1, 0 }) &&
                Plan(hidden, default, Assist.LastSide).Before == null && Lost(.5f, Assist.ScanRight).Before == null);
            check($"{driver} last side changes sign, matched controls discard it",
                Lost(-.6f, Assist.LastSide).Signal[0] == -1 && Lost(.6f, Assist.LastSide).Signal[0] == 1 &&
                new[] { Assist.FixedLeft, Assist.FixedRight }.All(assist =>
                    Encode(Lost(-.6f, assist)) == Encode(Lost(.6f, assist))) &&
                Lost(0, Assist.LastSide).Signal[0] == 0);
            check($"{driver} shared cap, local reacquisition and fresh direction",
                new[] { Assist.FixedLeft, Assist.FixedRight, Assist.LastSide }.All(assist =>
                    Lost(.5f, assist, 600).Before != null && Lost(.5f, assist, 601).Before == null &&
                    Plan(Seen(-.5f), Lost(.5f, assist).Next, assist).Before == null) &&
                Plan(hidden, Plan(Seen(-.5f), Lost(.5f, Assist.LastSide).Next, Assist.LastSide).Next,
                    Assist.LastSide).Signal[0] == -1);
            check($"{driver} only azimuth changes, pitch and thrust identical",
                new[] { Lost(.4f, Assist.Decay), Lost(.4f, Assist.LastSide), Plan(hidden, default, Assist.ScanRight) }.All(r =>
                    r.Signal.Skip(1).SequenceEqual(Plan(hidden, default, Assist.Off).Signal.Skip(1)) &&
                    r.Before!.Applied.Pitch == r.Command.Applied.Pitch && r.Before.Applied.Thrust == r.Command.Applied.Thrust));
            var prefix = Plan(hidden, default, Assist.ScanLeft);
            string snapshot = Encode(prefix);
            _ = Plan(Seen(.8f), prefix.Next, Assist.ScanLeft);
            _ = Plan(Seen(-.8f), prefix.Next, Assist.ScanLeft);
            check($"{driver} later observations cannot mutate earlier command",
                snapshot == Encode(prefix) && snapshot == Encode(Plan(hidden, default, Assist.ScanLeft)));
        }
        var matrix = SearchMatrix().ToArray();
        check("seen-only search matrix and seat switches", matrix.Length == 780 &&
            matrix.Select(c => c.Key).Distinct().Count() == 780 &&
            matrix.All(c => c.For(A) == (c.Switch is Trial.Both or Trial.AOnly ? c.Assist : Assist.Off) &&
                c.For(B) == (c.Switch is Trial.Both or Trial.BOnly ? c.Assist : Assist.Off)));
        using (var clock = new PairClock(root, 12, scene: new Occlusion()))
        {
            var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, null);
            check("scan preparation is tentative until joint step", pair.Prepare(A) && !pair.Step() && pair.State(A) == default);
            clock.Paused = true;
            bool frozen = !pair.Step() && !pair.Prepare(B);
            clock.Paused = false;
            bool ready = pair.Prepare(B);
            clock.Reviewing = true;
            check("pause and review cannot consume a search window", frozen && ready && !pair.Step() && pair.State(B) == default);
            clock.Reviewing = false;
            check("search resumes once after both commands commit", Enumerable.Range(0, 6).All(_ => pair.Step()) &&
                pair.State(A) is { Windows: 1, LastSeen: 0, Side: 1 } && pair.State(B).Side == -1);
            var late = clock.Request(A)!.Value;
            clock.Timeout(late);
            check("late reply cannot advance either state", !clock.Reply(A, late, default) && !pair.Step() &&
                pair.State(A).Windows == 1 && pair.State(B).Windows == 1 && pair.Run.Frames.Count == 7);
        }
        foreach (var fail in Enum.GetValues<Seat>())
        {
            using var clock = new PairClock(root, 12, scene: new Occlusion(), integrate: (seat, solver, plane, axes) =>
            {
                if (seat == fail) throw new InvalidDataException("search rollback");
                solver.Step(plane, axes);
            });
            var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, fit);
            check($"search reset and {fail} solver rollback", pair.State(A) == default && pair.State(B) == default &&
                pair.Prepare(B) && pair.Prepare(A) && !pair.Step() && clock.End == OpenEnd.Fault &&
                pair.State(A) == default && pair.State(B) == default && pair.Run.Frames.Count == 1);
        }

        var scene = new Scene(HoldoutPlan().Layouts[2]);
        var original = FlySearch(root, scene, Assist.LastSide, Assist.Off, fit, false);
        var reverse = FlySearch(root, scene, Assist.LastSide, Assist.Off, fit, true);
        check("reversed search request, reply and physics order", original.Run.Frames.SequenceEqual(reverse.Run.Frames));
        VerifySearch(scene, original, Assist.LastSide, Assist.Off, fit);
        var basis = new SearchCase(scene.Layout, Mode.Dual, PilotType.Direct, Assist.LastSide, Trial.Both);
        var control = basis with { Assist = Assist.FixedLeft };
        reject("cross-layout search comparison", "Mismatched", () =>
            CompareFixed(basis, original.Run, control with { Layout = Layout.Original }, reverse.Run));
        original.Run.A[0].Signal[0] += .1;
        check("same frames alone cannot hide changed encoding", CompareFixed(basis, original.Run, control, reverse.Run)
            is { SameFlight: false, FirstDifferentSample: 0, FirstDifferentFrame: null });
        reject("changed search encoding", "control differs", () => VerifySearch(scene, original, Assist.LastSide, Assist.Off, fit));
        var blind = FlySearch(root, new Scene(Layout.Original, false, true), Assist.ScanRight, Assist.LastSide, fit, false);
        var hiddenPeer = FlySearch(root, new Scene(Layout.Original, false, false), Assist.ScanRight, Assist.Off, fit, true);
        check("hidden information cannot change masked local actions", blind.Run.A.Count == hiddenPeer.Run.A.Count &&
            blind.Run.Frames[^1].B != hiddenPeer.Run.Frames[^1].B && blind.Run.A.Zip(hiddenPeer.Run.A).All(p =>
            p.First.Request.Sense == p.Second.Request.Sense && p.First.Applied == p.Second.Applied) &&
            blind.Changes[0].Count == 80 && hiddenPeer.Changes[0].Count == 80);
        var live = FlySearch(root, new TwinScene(true, true, false), Assist.LastSide, Assist.Off, null, false);
        var swap = FlySearch(root, new TwinScene(true, true, true), Assist.Off, Assist.LastSide, null, true);
        check("search follows exchanged aircraft", live.Run.Frames.Select(f => f with { A = f.B, B = f.A })
            .SequenceEqual(swap.Run.Frames) && live.Changes[0].SequenceEqual(swap.Changes[1]));
    }
}
