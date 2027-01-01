using FlightLab;

static partial class ExplorationBatch
{
    const string TimingProtocol = "FLY-003/af-04-timing-v5";
    const string TimingPlanHash = "E9DD0C5E9298A1872A8DCA43D1506B8BE0A806A76C42EA09366C49B9DF7EEE4F";

    static AvoidLayout[] TimingLayouts()
    {
        var blocks = from block in new[] { (F: 575, V: 34), (F: 655, V: 36) }
                     from d in new[] { -11, 11, -20, 20 } select (block.F, block.V, d);
        return blocks.Select((p, i) =>
            new AvoidLayout($"T{i + 1:00}", (float)(p.d - p.F * p.V / 100.0), p.F, p.V, 0, 8)).ToArray();
    }

    sealed record TimingTrial(OpenEnd End, double MinimumM, bool Pass);
    sealed record TimingDirection(string Layout, int Heading, bool Conflict, bool Suppressed, bool? ExcessTurn,
        TimingTrial Early, TimingTrial Drift, TimingTrial Return, TimingTrial Wait23)
    {
        public double VsDriftM => Early.MinimumM - Drift.MinimumM;
        public double VsReturnM => Early.MinimumM - Return.MinimumM;
        public double VsWait23M => Early.MinimumM - Wait23.MinimumM;
    }

    static TimingDirection TimingRow(AvoidCase c, Dictionary<AvoidCase, AvoidTrace> block,
        Dictionary<AvoidCase, (OpenEnd End, RouteResult Result)> measurements)
    {
        bool conflict = Conflict(c.Layout);
        TimingTrial Trial(BearingMode mode)
        {
            var key = c with { Bearing = mode };
            var (end, result) = measurements[key];
            return new(end, block[key].Run.MinimumM!.Value, end == OpenEnd.Complete &&
                (conflict ? result.RecoveredStep.HasValue : result.ExcessTurn == false));
        }
        var sample = block[c].Bearings!.First(s => !s.Waiting);
        return new(c.Layout.Name, c.Heading, conflict, sample.Suppressed, measurements[c].Result.ExcessTurn,
            Trial(BearingMode.Early), Trial(BearingMode.Drift), Trial(BearingMode.Off), Trial(BearingMode.Wait23));
    }

    sealed record TimingPair(bool Conflict, string Control, int ControlComplete, int EarlyComplete,
        int ControlPass, int EarlyPass, int Gained, int Lost, int LostCompletions, int AddedFailures, bool MeetsTarget);
    sealed record TimingScore(TimingPair[] Pairs, int ImprovedGroups, int DriftLosses, int ReturnLossesOver12M,
        int ConflictSuppressed, int ClearOpened, int ClearExcessTurns, bool ClearancePass, bool MeetsTarget);

    static TimingScore ScoreTiming(IReadOnlyList<TimingDirection> rows)
    {
        var expected = from l in TimingLayouts() from h in new[] { 15, -15 } select (l.Name, h, Conflict(l));
        if (rows.Count != 16 || !expected.ToHashSet().SetEquals(rows.Select(r => (r.Layout, r.Heading, r.Conflict))))
            throw new InvalidDataException("AF-04 incomplete timing matrix");
        var pairs = new List<TimingPair>();
        foreach (bool conflict in new[] { true, false })
        foreach (string name in new[] { "Drift", "Return", "Wait23" })
        {
            TimingTrial Control(TimingDirection r) => name switch
            {
                "Drift" => r.Drift, "Return" => r.Return, _ => r.Wait23
            };
            var layer = rows.Where(r => r.Conflict == conflict).ToArray();
            var groups = layer.GroupBy(r => r.Layout).Select(g => new
            {
                Before = g.All(r => Control(r).Pass),
                After = g.All(r => r.Early.Pass),
                ControlComplete = g.All(r => Control(r).End == OpenEnd.Complete),
                EarlyComplete = g.All(r => r.Early.End == OpenEnd.Complete)
            }).ToArray();
            int gained = groups.Count(g => !g.Before && g.After);
            int lost = groups.Count(g => g.Before && !g.After);
            int lostComplete = groups.Count(g => g.ControlComplete && !g.EarlyComplete);
            int failures = layer.Count(r => r.Early.End != OpenEnd.Complete && r.Early.End != Control(r).End);
            int passed = groups.Count(g => g.After);
            bool meets = passed >= 3 && lostComplete == 0 && failures == 0 &&
                (conflict || name == "Drift" ? lost == 0 : gained - lost >= 2);
            pairs.Add(new(conflict, name, groups.Count(g => g.ControlComplete), groups.Count(g => g.EarlyComplete),
                groups.Count(g => g.Before), passed, gained, lost, lostComplete, failures, meets));
        }
        var hazards = rows.Where(r => r.Conflict).ToArray();
        int improved = hazards.GroupBy(r => r.Layout).Count(g =>
            g.All(r => r.Early.End == OpenEnd.Complete && r.VsDriftM >= 2));
        int losses = hazards.Count(r => r.VsDriftM < 0);
        int over = hazards.Count(r => r.VsReturnM < -12);
        bool clearance = improved >= 3 && losses == 0 && over == 0;
        return new(pairs.ToArray(), improved, losses, over, hazards.Count(r => r.Suppressed),
            rows.Count(r => !r.Conflict && !r.Suppressed), rows.Count(r => !r.Conflict && r.ExcessTurn == true),
            clearance, clearance && pairs.All(p => p.MeetsTarget));
    }
}
