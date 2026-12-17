using FlightLab;
using static ExplorationBatch;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    enum TimingCell { TC, TQ, DC, DQ }

    static (TurnRule Rule, string Key) TimingRule(SearchCase basis, LandmarkFit fit, TimingCell cell, int windows)
    {
        if (windows is not (89 or 90 or 91)) throw new InvalidDataException("MA-04 invalid timing");
        var original = basis.Pilot == PilotType.Teacher ? TimingCell.TC : TimingCell.DQ;
        var rule = new TurnRule(TurnMode.Opposite, windows, true, true);
        string key = ReleaseKey(basis, Trial.Both, Trial.Both);
        if (cell != original)
        {
            var mix = cell switch
            {
                TimingCell.TQ => SearchMix.TQ,
                TimingCell.DC => SearchMix.DC,
                TimingCell.TC or TimingCell.DQ => SearchMix.Exchange,
                _ => throw new InvalidDataException("MA-04 invalid timing cell")
            };
            rule = rule with { SearchExchange = fit, Mix = mix };
            key = basis.Key + "-SearchReadout" + (mix == SearchMix.Exchange ? "" : $"-{mix}");
        }
        return (rule, windows == SelectedWindows ? key : $"{key}-Timing-{windows}");
    }

    static void RunReleaseTiming(string root, LandmarkFit fit, string? verify, string stage)
    {
        int[] durations = stage switch
        {
            "release-reference" => [SelectedWindows],
            "release-timing" => [89, 91],
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        using var journal = new ChannelJournal(root, $"turns-{stage}", verify);
        var entries = new List<RecoveryEntry>();
        var outcomes = new List<object>();
        foreach (var basis in MainTurns())
        foreach (var cell in Enum.GetValues<TimingCell>())
        foreach (int windows in durations)
        {
            var (rule, key) = TimingRule(basis, fit, cell, windows);
            var scene = basis.Scene();
            var direct = basis.Pilot == PilotType.Direct ? fit : null;
            var pair = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, direct, basis.Layout.Mirror, rule, rule);
            VerifySearch(scene, pair, Assist.LastSide, Assist.LastSide, direct, rule, rule);
            var run = pair.Run;
            int bytes = journal.Record(key, basis, run, recovery: true);
            var terminal = Terminal(key, run, 0);
            entries.Add(new(key, bytes, terminal.End, terminal.EndTick));
            int? Return(Seat seat) => TurnPrefix(run.Log(seat), default).Returned * WindowSteps;
            outcomes.Add(new { Key = key, Cell = cell, Windows = windows, ReturnA = Return(A),
                ReturnB = Return(B), terminal.MeetsLimit });
        }
        if (journal.Count != 112 * durations.Length || entries.Select(e => e.Key).Distinct().Count() != journal.Count)
            throw new InvalidDataException("MA-04 incomplete timing matrix");
        int steps = entries.Sum(e => e.Steps);
        var path = journal.Finish(new()
        {
            ["summary.json"] = new
            {
                Format = $"FLY-004/ma-04-turns-{stage}-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SearchLimit, ReferenceWindows = SelectedWindows,
                Durations = durations, TogetherSteps, Flights = entries.Count, Steps = steps,
                Ends = entries.CountBy(e => e.End).ToDictionary(), Entries = entries, Outcomes = outcomes
            }
        });
        Console.WriteLine($"PASS MA-04 {stage} {journal.Count} flights with replay, {steps} steps: {path}");
    }

    static void CheckReleaseTiming(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var fit = Fixture().Readout;
        var basis = MainTurns().First();
        reject("invalid timing", "invalid timing", () => TimingRule(basis, fit, TimingCell.TC, 88));
        foreach (int n in new[] { 89, 90, 91 })
        {
            var (rule, _) = TimingRule(basis, fit, TimingCell.DC, n);
            using var clock = new PairClock(root, 600, scene: new FirstLossScene());
            var pair = new SearchPilots(clock, Assist.LastSide, Assist.LastSide, null, rule, rule);
            while (clock.End == null)
            {
                if (clock.Tick % WindowSteps == 0 && (!pair.Prepare(B) || !pair.Prepare(A)) || !pair.Step())
                    throw new InvalidDataException("MA-04 stalled timing check");
            }
            bool Valid(Seat seat, int back)
            {
                int i = back+n;
                var log = pair.Run.Log(seat);
                var actions = pair.Actions[(int)seat];
                return actions.Count == n && actions[0].Tick == back * WindowSteps &&
                    actions[^1].Tick == (i-1) * WindowSteps && log[i-1].Signal[0] == 1 &&
                    log[i-1].Applied.Yaw == -1 && log[i].Signal[0] == 0 && log[i].Lateral == Teacher(log[i].Signal);
            }
            check($"asynchronous timing turn and stop {n}", Valid(A, 3) && Valid(B, 5));
            using var reset = new PairClock(root, 6, scene: new FirstLossScene());
            var fresh = new SearchPilots(reset, Assist.LastSide, Assist.LastSide, null, rule, rule);
            check($"timing reset before return {n}", fresh.Prepare(A) && fresh.Prepare(B) && fresh.Step() &&
                fresh.TurnHistory(A) == default && fresh.TurnHistory(B) == default);
        }
    }
}
