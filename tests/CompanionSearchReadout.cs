using FlightLab;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    // Coefficients (teacher or direct) and body representation (continuous or quantized).
    enum SearchMix { Exchange, TQ, DC }

    static SearchDecoder FactorDecoder(SearchMix mix, LandmarkFit fit) => mix switch
    {
        SearchMix.TQ => (signal, pulses) => Recovered(signal, pulses, null, RecoveryMode.Body),
        SearchMix.DC => (signal, pulses) => Recovered(signal, pulses, fit, RecoveryMode.Continuous),
        _ => throw new InvalidDataException("MA-04 invalid search factor")
    };

    static bool InFirstSearch(SearchState prior, TurnState turn, Neighbour other) =>
        !other.Visible && turn.Returned == null && prior.LastSeen is int last &&
        prior.Windows - last is > 0 and <= SearchLimit;

    static TurnRule SearchReadoutRule(LandmarkFit fit, int? delay) =>
        new(TurnMode.Opposite, SelectedWindows, true, true,
            delay == null ? Channel.Full : Channel.Bearing, (delay ?? SelectedWindows) - SelectedWindows,
            delay == null ? null : GapWindows, SearchExchange: fit);

    static void RunSearchReadout(string root, LandmarkFit fit, string? verify, string stage)
    {
        using var journal = new ChannelJournal(root, $"turns-{stage}", verify);
        bool factors = stage == "search-factors";
        SearchMix[] mixes = factors ? [SearchMix.TQ, SearchMix.DC] : [SearchMix.Exchange];
        int?[] delays = stage switch
        {
            "search-readout" => [null],
            "search-gaps" => [190, 390],
            "search-factors" => [null, 190, 390],
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        var entries = new List<RecoveryEntry>();
        var outcomes = new List<object>();
        foreach (var basis in MainTurns())
        foreach (var mix in mixes)
        foreach (var delay in delays)
        {
            var scene = basis.Scene();
            var direct = basis.Pilot == PilotType.Direct ? fit : null;
            var rule = SearchReadoutRule(fit, delay) with { Mix = mix };
            var pair = FlySearch(root, scene, Assist.LastSide, Assist.LastSide, direct, basis.Layout.Mirror, rule, rule);
            VerifySearch(scene, pair, Assist.LastSide, Assist.LastSide, direct, rule, rule);
            var run = pair.Run;
            string key = $"{basis.Key}-SearchReadout";
            if (factors) key += $"-{mix}";
            if (delay != null) key += $"-{delay}-Bearing-Gap-{GapWindows}";
            int bytes = journal.Record(key, basis, run, recovery: true);
            var terminal = Terminal(key, run, 0);
            entries.Add(new(key, bytes, terminal.End, terminal.EndTick));
            int? Return(Seat seat) => TurnPrefix(run.Log(seat), default).Returned * WindowSteps;
            int? a = Return(Seat.A), b = Return(Seat.B);
            outcomes.Add(factors
                ? new { Key = key, ReturnA = a, ReturnB = b, terminal.MeetsLimit, Mix = mix, Delay = delay,
                    GapWindows = delay == null ? 0 : GapWindows }
                : delay == null
                ? new { Key = key, ReturnA = a, ReturnB = b, terminal.MeetsLimit }
                : new { Key = key, ReturnA = a, ReturnB = b, terminal.MeetsLimit, Delay = delay, GapWindows });
        }
        if (journal.Count != 28 * mixes.Length * delays.Length || entries.Select(e => e.Key).Distinct().Count() != journal.Count)
            throw new InvalidDataException("MA-04 incomplete search readout matrix");
        int steps = entries.Sum(e => e.Steps);
        var path = journal.Finish(new()
        {
            ["summary.json"] = new
            {
                Format = $"FLY-004/ma-04-turns-{stage}-v1", FrozenCandidate, FrozenPlan,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SearchLimit, SelectedWindows,
                TogetherSteps, Flights = entries.Count, Steps = steps,
                Ends = entries.CountBy(e => e.End).ToDictionary(), Entries = entries, Outcomes = outcomes
            }
        });
        Console.WriteLine($"PASS MA-04 {stage} {journal.Count} flights with replay, {steps} steps: {path}");
    }
}
