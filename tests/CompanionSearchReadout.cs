using FlightLab;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    static bool InFirstSearch(SearchState prior, TurnState turn, Neighbour other) =>
        !other.Visible && turn.Returned == null && prior.LastSeen is int last &&
        prior.Windows - last is > 0 and <= SearchLimit;

    static void RunSearchReadout(string root, LandmarkFit fit, string? verify)
    {
        using var journal = new ChannelJournal(root, "turns-search-readout", verify);
        var entries = new List<RecoveryEntry>();
        var outcomes = new List<object>();
        foreach (var basis in MainTurns())
        {
            var scene = basis.Scene();
            var direct = basis.Pilot == PilotType.Direct ? fit : null;
            var rule = new TurnRule(TurnMode.Opposite, SelectedWindows, true, true, SearchExchange: fit);
            var pair = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, direct, basis.Layout.Mirror, rule, rule);
            VerifySearch(scene, pair, Assist.LastSide, Assist.LastSide, direct, rule, rule);
            var run = pair.Run;
            string key = $"{basis.Key}-SearchReadout";
            int bytes = journal.Record(key, basis, run, recovery: true);
            var terminal = Terminal(key, run, 0);
            entries.Add(new(key, bytes, terminal.End, terminal.EndTick));
            int? Return(Seat seat) => TurnPrefix(run.Log(seat), default).Returned * WindowSteps;
            outcomes.Add(new
            {
                Key = key, ReturnA = Return(Seat.A), ReturnB = Return(Seat.B), terminal.MeetsLimit
            });
        }
        if (journal.Count != 28 || entries.Select(e => e.Key).Distinct().Count() != 28)
            throw new InvalidDataException("MA-04 incomplete search readout matrix");
        int steps = entries.Sum(e => e.Steps);
        var path = journal.Finish(new()
        {
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-search-readout-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SearchLimit, SelectedWindows,
                TogetherSteps, Flights = entries.Count, Steps = steps,
                Ends = entries.CountBy(e => e.End).ToDictionary(), Entries = entries, Outcomes = outcomes
            }
        });
        Console.WriteLine($"PASS MA-04 search-readout {journal.Count} flights with replay, {steps} steps: {path}");
    }
}
