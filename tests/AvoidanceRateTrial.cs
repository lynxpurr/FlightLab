using FlightLab;

static partial class ExplorationBatch
{
    const string RateProtocol = "FLY-003/af-04-rate-v6";
    const string RatePlanHash = "959FF4B9B98E704034664C7A42406EFF65A02EB08D5FE968D6CAD2ABA85A164B";

    static AvoidLayout[] RateLayouts()
    {
        var blocks = from f in new[] { 565, 665 } from d in new[] { -12, 12, -19, 19 } select (f, d);
        return blocks.Select((p, i) =>
            new AvoidLayout($"Q{i + 1:00}", (float)(p.d - p.f * 35 / 100.0), p.f, 35, 0, 8)).ToArray();
    }

    sealed record RateDirection(string Layout, int Heading, bool Conflict, RateChoice? Decision, bool? ExcessTurn,
        TimingTrial Rate, TimingTrial Drift, TimingTrial Early, TimingTrial Return, TimingTrial Wait23);

    static RateDirection RateTrialRow(AvoidCase c, Dictionary<AvoidCase, AvoidTrace> block,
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
        var decision = block[c].Bearings!.FirstOrDefault(s => !s.Waiting)?.Rate;
        return new(c.Layout.Name, c.Heading, conflict, decision, measurements[c].Result.ExcessTurn,
            Trial(BearingMode.Rate), Trial(BearingMode.Drift), Trial(BearingMode.Early),
            Trial(BearingMode.Off), Trial(BearingMode.Wait23));
    }

    sealed record RatePair(bool Conflict, string Control, int ControlComplete, int RateComplete,
        int ControlPass, int RatePass, int Gained, int Lost, int LostCompletions, int AddedFailures, bool MeetsTarget);
    sealed record RateScore(RatePair[] Pairs, int ImprovedGroups, int DriftLosses, int EarlyLosses,
        int Wait23Losses, int ReturnLossesOver12M, int ConflictSuppressed, int ClearOpened, int ClearExcessTurns,
        int Uncertain, int Unavailable, int NoDecision, bool ClearancePass, bool MeetsTarget);

    static RateScore ScoreRate(IReadOnlyList<RateDirection> rows)
    {
        var expected = from l in RateLayouts() from h in new[] { 15, -15 } select (l.Name, h, Conflict(l));
        if (rows.Count != 16 || !expected.ToHashSet().SetEquals(rows.Select(r => (r.Layout, r.Heading, r.Conflict))))
            throw new InvalidDataException("AF-04 incomplete rate matrix");
        var pairs = new List<RatePair>();
        foreach (bool conflict in new[] { true, false })
        foreach (string name in new[] { "Drift", "Early", "Return", "Wait23" })
        {
            TimingTrial Control(RateDirection r) => name switch
            {
                "Drift" => r.Drift, "Early" => r.Early, "Return" => r.Return, _ => r.Wait23
            };
            var layer = rows.Where(r => r.Conflict == conflict).ToArray();
            int before = 0, after = 0, complete = 0, rateComplete = 0;
            int gained = 0, lost = 0, lostComplete = 0;
            foreach (var group in layer.GroupBy(r => r.Layout))
            {
                bool a = group.All(r => Control(r).Pass), b = group.All(r => r.Rate.Pass);
                bool ca = group.All(r => Control(r).End == OpenEnd.Complete);
                bool cb = group.All(r => r.Rate.End == OpenEnd.Complete);
                if (ca) complete++;
                if (cb) rateComplete++;
                if (a) before++;
                if (b) after++;
                if (b && !a) gained++;
                if (a && !b) lost++;
                if (ca && !cb) lostComplete++;
            }
            int failures = layer.Count(r => r.Rate.End != OpenEnd.Complete && r.Rate.End != Control(r).End);
            bool benefit = conflict || name == "Drift" ? lost == 0 : gained - lost >= (name == "Early" ? 1 : 2);
            pairs.Add(new(conflict, name, complete, rateComplete, before, after, gained, lost, lostComplete,
                failures, after >= 3 && benefit && lostComplete == 0 && failures == 0));
        }
        var hazards = rows.Where(r => r.Conflict).ToArray();
        int improved = hazards.GroupBy(r => r.Layout).Count(g => g.All(r =>
            r.Rate.End == OpenEnd.Complete && r.Drift.End == OpenEnd.Complete && r.Rate.MinimumM - r.Drift.MinimumM >= 2));
        int drift = hazards.Count(r => r.Rate.MinimumM < r.Drift.MinimumM);
        int early = hazards.Count(r => r.Rate.MinimumM < r.Early.MinimumM);
        int wait = hazards.Count(r => r.Rate.MinimumM < r.Wait23.MinimumM);
        int over = hazards.Count(r => r.Rate.MinimumM - r.Return.MinimumM < -12);
        bool clearance = improved >= 3 && drift + early + wait + over == 0;
        return new(pairs.ToArray(), improved, drift, early, wait, over,
            hazards.Count(r => r.Decision?.Suppressed == true),
            rows.Count(r => !r.Conflict && r.Decision?.Suppressed == false),
            rows.Count(r => !r.Conflict && r.ExcessTurn == true),
            rows.Count(r => r.Decision?.State == RateState.Uncertain),
            rows.Count(r => r.Decision?.State == RateState.Unavailable), rows.Count(r => r.Decision == null),
            clearance, clearance && pairs.All(p => p.MeetsTarget));
    }
}
