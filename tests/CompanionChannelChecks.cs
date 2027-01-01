using FlightLab;
using static FlightLab.Seat;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    sealed class StaggeredMarkers : IPairScene
    {
        public Flight Start(Seat seat) => PairClock.StartPlane(seat, false);
        public PairSense Observe(Seat seat, PairPose self, PairPose peer)
        {
            int w = (int)Math.Round(self.Time * 120 / WindowSteps);
            bool seen = w == 0 || w >= (seat == A ? 2 : 4);
            return new(self.Local, seen ? new(true, .25f, -.2f, 0) : default, PairSignal.None);
        }
    }

    static void CheckChannels(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var rows = FixedChannels(Fixture().Readout).ToArray();
        check("fixed channel grid separates hidden, visible zero and withdrawal",
            rows.Length == 96 && rows.Count(r => !r.Original.Request.Sense.Other.Visible && !r.SignalChanged) == 8 &&
            rows.Count(r => r.Original.Signal[0] == 0 && r.SignalChanged && !r.AppliedChanged) == 2);
        check("elevation pulses can change without changing either readout",
            rows.Count(r => r.Arm == Channel.Elevation && r.PulsesChanged && !r.ReadoutChanged) == 12);
        foreach (int sign in new[] { -1, 1 })
        {
            var direct = rows.Where(r => r.Arm == Channel.Bearing && r.Pilot == PilotType.Direct &&
                Math.Sign(r.Original.Signal[0]) == sign).ToArray();
            check($"signed quantization below, at and above half and at saturation {sign}",
                direct.Select(r => r.Original.Pulses[0] - r.Original.Pulses[1]).SequenceEqual(
                    new[] { 0, 0, sign, 2 * sign, 8 * sign }) &&
                direct.All(r => r.SignalChanged && r.AppliedChanged == r.PulsesChanged) &&
                direct[^1].Original.Signal[0] == sign && direct[^1].Original.Signal[7] == 1);
        }
        check("mirrored bearing changes the sign of the lateral command only",
            rows.Where(r => r.Arm == Channel.Bearing && r.Original.Signal[0] > 0).All(r =>
            {
                var x = r.Original;
                var y = rows.Single(m => m.Arm == r.Arm && m.Pilot == r.Pilot && m.Original.Signal[0] == -x.Signal[0]).Original;
                return x.Applied == y.Applied with { Roll = -y.Applied.Roll, Yaw = -y.Applied.Yaw };
            }));
        // Synthetic weights exercise clipping unreachable with these frozen lateral readouts.
        var saturated = new LandmarkFit([1, 0, 2, 0, 0], [-1, 0, -2, 0, 0]);
        var own = OpenSense.Capture(Flight.Level()) with { Bank = .5f };
        var sense = new PairSense(own, new(true, .25f, 0, 0), PairSignal.None);
        LocalControl Drive(Channel arm) => LocalSearch(sense, default, Assist.LastSide, saturated, true, arm);
        var before = Drive(Channel.Full);
        var after = Drive(Channel.Bearing);
        check("distinct pulse pairs and raw commands can clip to the same applied controls",
            before.Command.Raw != after.Command.Raw && before.Command.Applied == after.Command.Applied &&
            before.Command.Applied is { Roll: 1, Yaw: -1 } && before.Next == after.Next && after.Next.Side == 1);
        reject("channel before stopping search", "invalid channel", () =>
            LocalSearch(sense, default, Assist.LastSide, null, false, Channel.Angles));
        reject("withdrawal inside encoder", "invalid channel", () => Drive(Channel.Withdrawn));

        var rule = new TurnRule(TurnMode.Opposite, 2, true, true, Channel.Angles, 1);
        using var clock = new PairClock(root, 48, scene: new StaggeredMarkers());
        var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, null, rule, rule);
        while (clock.End == null)
        {
            if (clock.Tick % WindowSteps == 0)
            {
                int n = clock.Windows;
                if (!pair.Prepare(B) || pair.Step()) throw new InvalidDataException("MA-04 premature channel commit");
                clock.Paused = true;
                bool frozen = !pair.Prepare(A) && !pair.Step();
                clock.Paused = false;
                if (!pair.Prepare(A)) throw new InvalidDataException("MA-04 missing partner");
                clock.Reviewing = true;
                if (!frozen || pair.Step() || pair.Run.B.Count != n || pair.State(A).Windows != n)
                    throw new InvalidDataException("MA-04 uncommitted channel clock");
                clock.Reviewing = false;
            }
            if (!pair.Step()) throw new InvalidDataException("MA-04 stalled channel fixture");
        }
        check("asynchronous channel clocks advance only on joint commits across pause and review",
            pair.TurnHistory(A).Returned == 2 && pair.TurnHistory(B).Returned == 4 &&
            pair.Run.A[4].Signal[0] == .25 && pair.Run.A[5].Signal[0] == 0 &&
            pair.Run.B[6].Signal[0] == .25 && pair.Run.B[7].Signal[7] == 0 &&
            pair.Run.B[7].Request.Sense.Other.Visible && pair.Run.B[7].Signal[5] == 1);
        using var shortClock = new PairClock(root, 48, scene: new StaggeredMarkers());
        var brief = rule with { Duration = 1 };
        var bounded = new SearchPilots(shortClock, Assist.LastSide, Assist.LastSide, null, brief, brief);
        while (shortClock.End == null)
        {
            if (shortClock.Tick % WindowSteps == 0 && (!bounded.Prepare(A) || !bounded.Prepare(B)) || !bounded.Step())
                throw new InvalidDataException("MA-04 stalled short gap");
        }
        check("one-window interruption ends at the local exclusive boundary",
            bounded.Run.A[5].Signal[0] == 0 && bounded.Run.A[6].Signal[0] == .25 &&
            bounded.Run.B[6].Signal[0] == .25 && bounded.Run.B[7].Signal[0] == 0);
        using var fresh = new PairClock(root, 1, scene: new StaggeredMarkers());
        var reset = new SearchPilots(fresh, Assist.LastSide, Assist.LastSide, null, rule, rule);
        check("new channel flight has no prior deadline", reset.Prepare(A) && reset.Prepare(B) && reset.Step() &&
            reset.TurnHistory(A).Returned == null && reset.Run.A.Single().Signal[0] == .25);
        var scene = new Scene(HoldoutPlan().Layouts[2]);
        var full = new TurnRule(TurnMode.Opposite, SelectedWindows, true, true);
        var cut = full with { Zero = Channel.Bearing, Offset = 100 };
        var p = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, null, false, full, cut);
        void Replay(TurnRule b) => VerifySearch(scene, p, Assist.LastSide, Assist.LastSide, null, full, b);
        Replay(cut);
        reject("permanent gap replayed as one window", "control differs B", () => Replay(cut with { Duration = 1 }));
        reject("missed single-seat channel", "control differs B", () => Replay(full));
        reject("early single-seat channel", "control differs B", () => Replay(cut with { Offset = 99 }));
        var d = p.Run.B.First(x => x.Request.Sense.Other.Azimuth != 0 && x.Signal[0] == 0);
        d.Signal[5] = 0;
        reject("altered visibility channel", "control differs B", () => Replay(cut));
        d.Signal[5] = 1;
        p.Run.B[d.Request.Window] = d with { Request = d.Request with { Sense = d.Request.Sense with { Other = default } } };
        reject("modified original request", "control differs B", () => Replay(cut));
    }
}
