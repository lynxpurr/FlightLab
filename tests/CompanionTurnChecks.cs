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
        run.Actions[0][0] = run.Actions[0][0] with { Tick = 0 };
        reject("forged return action tick", "turn mismatch", () =>
            VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, null, plan, plan));
    }
}
