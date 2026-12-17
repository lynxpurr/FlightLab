using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    static void CheckRecovery(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var fit = Fixture().Readout;
        var own = OpenSense.Capture(Flight.Level()) with { Bank = .08f, BodyRate = new Vector3(0, -.04f, .11f) };
        foreach (var direct in new LandmarkFit?[] { null, fit })
        foreach (var mode in Enum.GetValues<RecoveryMode>())
        {
            bool valid = true;
            foreach (var marker in FixedMarkers())
            {
                var sense = new PairSense(own, marker, PairSignal.None);
                var original = LocalSearch(sense, default, Assist.LastSide, direct, true);
                var changed = LocalSearch(sense, default, Assist.LastSide, direct, true, recovery: mode);
                var x = original.Signal[..5];
                for (int i = 0; i < x.Length; i++)
                    if (i == 0 ? mode is RecoveryMode.Bearing or RecoveryMode.Both :
                        mode is RecoveryMode.Body or RecoveryMode.Both)
                        x[i] = Math.Round(x[i] * 8) / 8;
                var expected = direct?.Continuous(x) ?? Teacher(x);
                var (raw, applied) = Combine(own, expected);
                valid &= changed.Signal.SequenceEqual(original.Signal) && changed.Pulses.SequenceEqual(original.Pulses) &&
                    changed.Next == original.Next && changed.Command.Lateral == expected &&
                    changed.Command.Raw == raw && changed.Command.Applied == applied &&
                    (mode != (direct == null ? RecoveryMode.Continuous : RecoveryMode.Both) ||
                     changed.Command == original.Command);
            }
            check($"recovery fixed inputs, signed ties and hidden markers {direct != null}/{mode}", valid);
        }
        var limit = new LandmarkFit([2, 0, 0, 0, 0], [-2, 0, 0, 0, 0]);
        var visible = new PairSense(own, new(true, .92f, 0, 0), PairSignal.None);
        var clipped = LocalSearch(visible, default, Assist.LastSide, limit, true, recovery: RecoveryMode.Bearing);
        check("recovery keeps raw and limited axes separate", clipped.Command.Raw is { Roll: 1.75f, Yaw: -1.75f }
            && clipped.Command.Applied is { Roll: 1, Yaw: -1 } && clipped.Signal[0] == .92f);
        reject("readout during the gap", "before restoration", () =>
            LocalSearch(visible, default, Assist.LastSide, fit, true, Channel.Bearing, RecoveryMode.Body));
        reject("second marker in recovery", "invalid recovery input", () =>
            Recovered(new double[9], [0, 0, 1, .. new int[15]], fit, RecoveryMode.Continuous));

        // A returns at window 2, B at 4. Use a short fixture with R at 6 and 8.
        var rule = new TurnRule(TurnMode.Opposite, 2, true, true, Channel.Bearing, 1, 1, RecoveryMode.Bearing);
        using var clock = new PairClock(root, 66, scene: new RecoveryScene());
        var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, null, rule, rule);
        while (clock.End == null)
        {
            if (clock.Tick % WindowSteps == 0)
            {
                int w = clock.Windows;
                if (!pair.Prepare(A) || pair.Step()) throw new InvalidDataException("early recovery step");
                clock.Paused = true;
                if (pair.Prepare(B) || pair.Step()) throw new InvalidDataException("recovery on pause");
                clock.Paused = false;
                if (!pair.Prepare(B)) throw new InvalidDataException("missing recovery proposal");
                clock.Reviewing = true;
                if (pair.Step() || pair.State(A).Windows != w || pair.State(B).Windows != w ||
                    pair.Run.A.Count != w || pair.Run.B.Count != w)
                    throw new InvalidDataException("premature recovery commit");
                clock.Reviewing = false;
            }
            if (!pair.Step()) throw new InvalidDataException("stalled recovery fixture");
        }
        bool Quantized(Decision d) => d.Signal[0] == .08f && d.Pulses[0] == 1 &&
            d.Lateral == Teacher([.125, .. d.Signal[1..]]) && d.Lateral != Teacher(d.Signal);
        var left = pair.Run.A;
        var right = pair.Run.B;
        check("only the first seat switches at its own R, pause and review preserve both clocks",
            left[5].Signal[0] == 0 && Quantized(left[6]) && right[6].Signal[0] == .08f &&
            right[6].Lateral == Teacher(right[6].Signal) && right[7].Signal[0] == 0);
        check("unseen recovery window does not restart the local timer or replay a marker",
            !right[8].Request.Sense.Other.Visible && right[8].Signal[0] == 0 &&
            Quantized(right[9]) && Quantized(right[10]) && pair.TurnHistory(B).Returned == 4);
        using var fresh = new PairClock(root, 1, scene: new RecoveryScene());
        var reset = new SearchPilots(fresh, Assist.LastSide, Assist.LastSide, null, rule, rule);
        check("new pair discards both recovery clocks", reset.Prepare(B) && reset.Prepare(A) && reset.Step() &&
            reset.TurnHistory(A).Returned == null && reset.TurnHistory(B).Returned == null &&
            !Quantized(reset.Run.A.Single()) && !Quantized(reset.Run.B.Single()));

        var scene = new Scene(HoldoutPlan().Layouts[2]);
        var full = new TurnRule(TurnMode.Opposite, SelectedWindows, true, true, Channel.Full, 100, 20, RecoveryMode.Body);
        var changedPair = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, fit, false, full, full);
        void Replay(TurnRule b) => VerifySearch(scene, changedPair, Assist.LastSide, Assist.LastSide, fit, full, b);
        Replay(full);
        reject("single-seat recovery a window early", "control differs B", () => Replay(full with { Duration = 19 }));
        reject("single-seat recovery a window late", "control differs B", () => Replay(full with { Duration = 21 }));
        reject("missing switch without gap", "control differs B", () => Replay(full with { Recovery = null }));
    }

    sealed class RecoveryScene : IPairScene
    {
        public Flight Start(Seat seat) => PairClock.StartPlane(seat, false);
        public PairSense Observe(Seat seat, PairPose self, PairPose peer)
        {
            int w = (int)Math.Round(self.Time * 120 / WindowSteps);
            bool visible = w == 0 || (seat == A ? w >= 2 : w >= 4 && w != 8);
            return new(self.Local, visible ? new(true, .08f, .12f, 0) : default, PairSignal.None);
        }
    }
}
