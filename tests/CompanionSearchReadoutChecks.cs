using FlightLab;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    sealed class FirstLossScene : IPairScene
    {
        public Flight Start(Seat seat) => PairClock.StartPlane(seat, false);
        public PairSense Observe(Seat seat, PairPose self, PairPose peer)
        {
            int w = (int)Math.Round(self.Time * 120 / WindowSteps);
            bool visible = seat == A ? w is 1 or 3 : w is 1 or 2 or 5;
            float azimuth = seat == B && w == 2 ? 0 : .08f;
            return new(self.Local, visible ? new(true, azimuth, 0, 0) : default, PairSignal.None);
        }
    }

    static void CheckSearchReadout(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var fit = Fixture().Readout;
        var prior = new SearchState(604, 4, 0, null);
        check("first search includes zero bearing at 600 windows and expires at 601",
            InFirstSearch(prior, new(1, null), default) &&
            !InFirstSearch(prior with { Windows = 605 }, new(1, null), default));
        check("first search requires acquisition and excludes return and later losses",
            !InFirstSearch(prior with { LastSeen = null }, default, default) &&
            !InFirstSearch(prior, new(1, null), new(true, 0, 0, 0)) &&
            !InFirstSearch(prior, new(1, 3), default));

        foreach (var mix in new[] { SearchMix.TQ, SearchMix.DC })
        foreach (int side in new[] { -1, 0, 1 })
        {
            double[] x = [side, 0, .0625, -.1875, .3125, 0, 0, 0, 0];
            var pulses = Stimulus(x);
            var original = x.ToArray();
            var actual = FactorDecoder(mix, fit)(x, pulses);
            var expected = mix == SearchMix.TQ ? Teacher([side, 0, 0, -.25, .25]) : fit.Continuous(original);
            check($"search factor {mix} preserves input and signed ties {side}",
                actual == expected && x.SequenceEqual(original) && pulses.SequenceEqual(Stimulus(original)));
        }
        reject("invalid search factor", "invalid search factor", () => FactorDecoder(SearchMix.Exchange, fit));

        foreach (var mix in Enum.GetValues<SearchMix>())
        foreach (bool fromTeacher in new[] { true, false })
        {
            var direct = fromTeacher ? null : fit;
            string label = $"{mix}, from teacher={fromTeacher}";
            var rule = new TurnRule(TurnMode.Opposite, 2, true, true, SearchExchange: fit, Mix: mix);
            Steering Expected(Decision d, bool searching)
            {
                if (!searching) return direct?.FromCounts(d.Pulses) ?? Teacher(d.Signal);
                return mix switch
                {
                    SearchMix.TQ => Teacher(Differences(d.Pulses)),
                    SearchMix.DC => fit.Continuous(d.Signal),
                    _ => fromTeacher ? fit.FromCounts(d.Pulses) : Teacher(d.Signal)
                };
            }
            using var clock = new PairClock(root, 60, scene: new FirstLossScene());
            var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, direct, rule, rule);
            while (clock.End == null)
            {
                if (clock.Tick % WindowSteps == 0)
                {
                    int windows = clock.Windows;
                    if (!pair.Prepare(B) || pair.Step()) throw new InvalidDataException("early search commit");
                    clock.Paused = true;
                    if (pair.Prepare(A) || pair.Step() || pair.State(A).Windows != windows ||
                        pair.State(B).Windows != windows) throw new InvalidDataException("paused search advanced");
                    clock.Paused = false;
                    if (!pair.Prepare(A)) throw new InvalidDataException("lost first search sample");
                }
                if (!pair.Step()) throw new InvalidDataException("stalled search");
            }
            bool Valid(Seat seat, int lost, int back, int side)
            {
                var log = pair.Run.Log(seat);
                for (int w = 0; w < log.Count; w++)
                {
                    var d = log[w];
                    bool searching = w >= lost && w < back;
                    var lateral = Expected(d, searching);
                    if (w >= back && w < back+2)
                    {
                        var action = pair.Actions[(int)seat][w-back];
                        var before = Output.Decode(d.Request, lateral).Applied;
                        if (action.BeforeYaw != before.Yaw || action.BeforeRoll != before.Roll) return false;
                    }
                    else if (d.Lateral != lateral) return false;
                    if (searching && (d.Signal[0] != side || d.Request.Sense.Other.Visible)) return false;
                }
                return pair.Actions[(int)seat].Count == 2;
            }
            check($"first search local switch, return and second loss {label}",
                Valid(A, 2, 3, 1) && Valid(B, 3, 5, 0));
            using var fresh = new PairClock(root, 1, scene: new FirstLossScene());
            var reset = new SearchPilots(fresh, Assist.LastSide, Assist.LastSide, direct, rule, rule);
            check($"first search cleared on reset {label}",
                reset.Prepare(A) && reset.Prepare(B) && reset.Step() &&
                reset.State(A).LastSeen == null && reset.State(B).LastSeen == null &&
                reset.TurnHistory(A) == default && reset.TurnHistory(B) == default);

            var interrupted = SearchReadoutRule(fit, 190) with { Mix = mix };
            var shortGap = interrupted with { Windows = 2, Offset = 1, Duration = 2 };
            using var pulse = new PairClock(root, 66, scene: new RecoveryScene());
            var cut = new SearchPilots(pulse, Assist.LastSide, Assist.LastSide, direct, shortGap, shortGap);
            while (pulse.End == null)
            {
                if (pulse.Tick % WindowSteps == 0 && (!cut.Prepare(A) || !cut.Prepare(B)) || !cut.Step())
                    throw new InvalidDataException("stalled search gap");
            }
            bool ValidGap(Seat seat, int back)
            {
                var log = cut.Run.Log(seat);
                for (int w = 0; w < log.Count; w++)
                {
                    if (w >= back && w < back+2) continue;
                    var d = log[w];
                    bool search = w > 0 && w < back;
                    bool gap = w >= back+3 && w < back+5;
                    var marker = d.Request.Sense.Other;
                    double value = search ? 1 : !marker.Visible || gap ? 0 : marker.Azimuth;
                    if (d.Signal[0] != value || d.Signal[5] != (marker.Visible ? 1 : 0) ||
                        !d.Pulses.SequenceEqual(Stimulus(d.Signal)) ||
                        d.Lateral != Expected(d, search)) return false;
                }
                return true;
            }
            check($"search exchange then asynchronous bearing gap {label}",
                ValidGap(A, 2) && ValidGap(B, 4) && !cut.Run.B[8].Request.Sense.Other.Visible);
            var scene = new Scene(HoldoutPlan().Layouts[2]);
            var real = rule with { Windows = SelectedWindows };
            var run = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, direct, true, real, real);
            VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, direct, real, real);
            reject($"missing B search exchange {label}", "control differs B",
                () => VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, direct,
                    real, real with { SearchExchange = null }));

            if (mix != SearchMix.Exchange)
            {
                var other = mix == SearchMix.TQ ? SearchMix.DC : SearchMix.TQ;
                reject($"wrong search factor {label}", "control differs B",
                    () => VerifySearch(scene, run, Assist.LastSide, Assist.LastSide, direct,
                        real, real with { Mix = other }));
            }
            var masked = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, direct, true, interrupted, interrupted);
            void Replay(TurnRule test) =>
                VerifySearch(scene, masked, Assist.LastSide, Assist.LastSide, direct, test, test);
            Replay(interrupted);
            foreach (int shift in new[] { -1, 1 })
                reject($"search gap shifted {shift} window {label}", "control differs",
                    () => Replay(interrupted with { Offset = interrupted.Offset + shift }));
        }
    }
}
