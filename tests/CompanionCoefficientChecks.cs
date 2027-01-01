using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    static void CheckCoefficients(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var fit = Fixture().Readout;
        var own = OpenSense.Capture(Flight.Level()) with { Bank = .14f, BodyRate = new Vector3(0, .031f, -.1f) };
        foreach (var mode in Enum.GetValues<RecoveryMode>())
        {
            bool valid = true;
            foreach (var marker in FixedMarkers())
            {
                var sense = new PairSense(own, marker, PairSignal.None);
                LocalControl Drive(LandmarkFit? weights) => LocalSearch(sense, default, Assist.LastSide,
                    weights, true, recovery: mode);
                var teacher = Drive(null);
                var direct = Drive(fit);
                var x = teacher.Signal[..5];
                if (mode is RecoveryMode.Bearing or RecoveryMode.Both) x[0] = Math.Round(8*x[0])/8;
                if (mode is RecoveryMode.Body or RecoveryMode.Both)
                    for (int i = 2; i <= 4; i++) x[i] = Math.Round(8*x[i])/8;
                valid &= teacher.Signal.SequenceEqual(direct.Signal) && teacher.Pulses.SequenceEqual(direct.Pulses) &&
                    teacher.Next == direct.Next && teacher.Command.Lateral == Teacher(x) &&
                    direct.Command.Lateral == fit.Continuous(x) &&
                    teacher.Command.Applied.Pitch == direct.Command.Applied.Pitch &&
                    teacher.Command.Applied.Thrust == direct.Command.Applied.Thrust;
            }
            check($"coefficient switch preserves inputs, signed ties and longitudinal controls {mode}", valid);
        }

        foreach (bool fromTeacher in new[] { true, false })
        {
            var original = fromTeacher ? null : fit;
            var rule = new TurnRule(TurnMode.Opposite, 2, true, true, Channel.Bearing, 1, 1,
                RecoveryMode.Continuous, fit);
            using var clock = new PairClock(root, 66, scene: new RecoveryScene());
            var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, original, rule, rule);
            while (clock.End == null)
            {
                if (clock.Tick % WindowSteps == 0)
                {
                    int n = clock.Windows;
                    if (!pair.Prepare(B) || pair.Step()) throw new InvalidDataException("early coefficient commit");
                    clock.Paused = true;
                    if (pair.Prepare(A) || pair.Step()) throw new InvalidDataException("coefficient change on pause");
                    clock.Paused = false;
                    if (!pair.Prepare(A)) throw new InvalidDataException("missing coefficient proposal");
                    clock.Reviewing = true;
                    if (pair.Step() || pair.Run.A.Count != n || pair.Run.B.Count != n)
                        throw new InvalidDataException("coefficient change on review");
                    clock.Reviewing = false;
                }
                if (!pair.Step()) throw new InvalidDataException("stalled coefficient fixture");
            }
            bool Before(Decision d) => d.Lateral == (original?.FromCounts(d.Pulses) ?? Teacher(d.Signal));
            bool After(Decision d) => d.Lateral == (fromTeacher ? fit.Continuous(d.Signal) : Teacher(d.Signal));
            var x = pair.Run.A;
            var y = pair.Run.B;
            check($"asynchronous coefficient exchange from teacher={fromTeacher}",
                Before(x[5]) && x[5].Signal[0] == 0 && After(x[6]) && !Before(x[6]) &&
                Before(y[6]) && !After(y[6]) && Before(y[7]) && y[7].Signal[0] == 0 &&
                !y[8].Request.Sense.Other.Visible && After(y[8]) && After(y[9]));
            using var fresh = new PairClock(root, 1, scene: new RecoveryScene());
            var reset = new SearchPilots(fresh, Assist.LastSide, Assist.LastSide, original, rule, rule);
            check($"coefficient reset from teacher={fromTeacher}", reset.Prepare(A) && reset.Prepare(B) && reset.Step() &&
                Before(reset.Run.A.Single()) && Before(reset.Run.B.Single()) && !After(reset.Run.B.Single()));

            // Full input still has a local exchange deadline. Check both possible
            // source pilots and catch a one-window error on only one seat.
            var scene = new Scene(HoldoutPlan().Layouts[2]);
            var full = rule with { Windows = SelectedWindows, Offset = 100, Duration = GapWindows, Zero = Channel.Full };
            var run = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, original, false, full, full);
            void Replay(TurnRule b) => VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, original, full, b);
            Replay(full);
            reject($"unchanged coefficients {fromTeacher}", "control differs B",
                () => Replay(full with { SwapCoefficients = null }));
            reject($"early coefficient switch {fromTeacher}", "control differs B",
                () => Replay(full with { Duration = GapWindows - 1 }));
            reject($"late coefficient switch {fromTeacher}", "control differs B",
                () => Replay(full with { Duration = GapWindows + 1 }));
        }
    }
}
