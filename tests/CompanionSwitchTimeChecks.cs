using FlightLab;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    static void CheckSwitchTime(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var fit = Fixture().Readout;
        foreach (var at in new[] { SwitchAt.Release, SwitchAt.GapStart })
        foreach (bool fromTeacher in new[] { true, false })
        {
            string label = $"{at}, from teacher={fromTeacher}";
            var prior = fromTeacher ? null : fit;
            var rule = new TurnRule(TurnMode.Opposite, 2, true, true, Channel.Bearing, 1, 1, null, fit, at);
            using var clock = new PairClock(root, 66, scene: new RecoveryScene());
            var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, prior, rule, rule);
            while (clock.End == null)
            {
                if (clock.Tick % WindowSteps == 0)
                {
                    int w = clock.Windows;
                    if (!pair.Prepare(A) || pair.Step()) throw new InvalidDataException("early timing commit");
                    clock.Paused = true;
                    if (pair.Prepare(B) || pair.Step() || pair.State(A).Windows != w || pair.State(B).Windows != w)
                        throw new InvalidDataException("timing drift on pause");
                    clock.Paused = false;
                    if (!pair.Prepare(B)) throw new InvalidDataException("missing timing proposal");
                }
                if (!pair.Step()) throw new InvalidDataException("timing fixture stalled");
            }
            bool Valid(Seat seat, int release)
            {
                var log = pair.Run.Log(seat);
                int start = release + 1;
                if (log[release-1].Applied.Yaw != -1 || log[start].Signal[0] != 0 || log[start].Signal[5] != 1)
                    return false;
                for (int w = release; w < log.Count; w++)
                {
                    var d = log[w];
                    var x = d.Signal;
                    bool changed = w >= (at == SwitchAt.Release ? release : start);
                    bool teacher = fromTeacher != changed;
                    if (d.Pulses.SequenceEqual(Stimulus(x)) &&
                        d.Lateral == (teacher ? Teacher(x) : fit.FromCounts(d.Pulses)) &&
                        x[0] == (w == start || !d.Request.Sense.Other.Visible ? 0 : .08f)) continue;
                    return false;
                }
                return true;
            }
            check($"timed readout respects asynchronous release and masked interval {label}",
                Valid(A, 4) && Valid(B, 6) && !pair.Run.B[8].Request.Sense.Other.Visible);
            using var fresh = new PairClock(root, 1, scene: new RecoveryScene());
            var reset = new SearchPilots(fresh, Assist.LastSide, Assist.LastSide, prior, rule, rule);
            check($"timed switch cleared on reset {label}", reset.Prepare(B) && reset.Prepare(A) && reset.Step() &&
                new[] { reset.Run.A.Single(), reset.Run.B.Single() }.All(d =>
                    d.Lateral == (prior?.FromCounts(d.Pulses) ?? Teacher(d.Signal))));

            var scene = new Scene(HoldoutPlan().Layouts[2]);
            var full = rule with { Windows = SelectedWindows, Zero = Channel.Full, Offset = 100, Duration = GapWindows };
            var flown = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, prior, true, full, full);
            void Replay(TurnRule b) => VerifySearch(scene, flown, Assist.LastSide, Assist.LastSide, prior, full, b);
            Replay(full);
            reject($"missing earlier readout switch {label}", "control differs B",
                () => Replay(full with { SwapCoefficients = null }));
            foreach (int shift in new[] { -1, 1 })
            {
                var wrong = at == SwitchAt.Release ? full with { Windows = full.Windows + shift } :
                    full with { Offset = full.Offset + shift };
                string reason = at == SwitchAt.Release && shift == 1 ? "turn mismatch B" : "control differs B";
                reject($"timed switch off by {shift} window {label}", reason, () => Replay(wrong));
            }
        }
    }
}
