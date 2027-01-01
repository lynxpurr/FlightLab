using FlightLab;
using System.Text;

static partial class FlightStudy
{
    sealed record HoldoutComparison(Solver Engine, string Kind, string Control, int Total, int Both,
        int OnlyB1, int OnlyControl, int Neither, int B1Wins, int ControlWins, int Ties, int Net, string Direction);

    static int HoldoutWinner(Registration plan, FeedbackDev.Result a, FeedbackDev.Result b)
    {
        Guard(a.Engine == b.Engine && a.Kind == b.Kind && a.Case == b.Case, "Mismatched pair");
        if (a.MeetsDiagnostic != b.MeetsDiagnostic) return a.MeetsDiagnostic ? 1 : -1;
        if (!a.MeetsDiagnostic) return 0;
        (double difference, double tolerance) = a.Kind switch
        {
            "pair" => (b.RecoveryTicks!.Value - a.RecoveryTicks!.Value, plan.TickTolerance),
            "wind" => (b.TrackingRmse!.Value.AirspeedMps - a.TrackingRmse!.Value.AirspeedMps, plan.WindToleranceMps),
            "target" => (b.TrackingRmse!.Value.HeadingDeg - a.TrackingRmse!.Value.HeadingDeg, plan.TargetToleranceDeg),
            _ => throw new InvalidDataException("Diagnostic case in scored pairs")
        };
        return Math.Abs(difference) <= tolerance ? 0 : Math.Sign(difference);
    }

    static List<HoldoutComparison> HoldoutPairs(Registration plan, List<FeedbackDev.Result> rows)
    {
        var lookup = rows.ToDictionary(r => (r.Engine, r.Pilot, r.Case));
        var pairs = new List<HoldoutComparison>();
        foreach (var engine in Engines)
        foreach (var kind in new[] { "pair", "wind", "target" })
        foreach (var name in plan.Arms.Except(["Z", "R", "B1"]))
        {
            var ids = plan.Blocks.SelectMany(b => b.Cases).Where(c => c.Kind == kind).Select(c => c.Id);
            int both = 0, onlyB = 0, onlyC = 0, neither = 0, wins = 0, losses = 0, ties = 0;
            foreach (var id in ids)
            {
                var b = lookup[(engine, "B1", id)];
                var c = lookup[(engine, name, id)];
                if (b.MeetsDiagnostic && c.MeetsDiagnostic) both++;
                else if (b.MeetsDiagnostic) onlyB++;
                else if (c.MeetsDiagnostic) onlyC++;
                else neither++;
                int winner = HoldoutWinner(plan, b, c);
                if (winner > 0) wins++;
                else if (winner < 0) losses++;
                else ties++;
            }
            int n = wins + losses + ties, net = wins - losses;
            Guard(n == (kind == "pair" ? 8 : 4), "Wrong paired denominator");
            pairs.Add(new(engine, kind, name, n, both, onlyB, onlyC, neither, wins, losses, ties, net,
                2 * net >= n ? "B1" : -2 * net >= n ? "control" : "undetermined"));
        }
        return pairs;
    }

    static string PairTable(List<HoldoutComparison> pairs)
    {
        var text = new StringBuilder("engine,kind,control,total,both,only_b1,only_control,neither,b1_wins,control_wins,ties,net_b1,direction\n");
        foreach (var p in pairs)
            text.Append(FormattableString.Invariant(
                $"{p.Engine},{p.Kind},{p.Control},{p.Total},{p.Both},{p.OnlyB1},{p.OnlyControl},{p.Neither},{p.B1Wins},{p.ControlWins},{p.Ties},{p.Net},{p.Direction}\n"));
        return text.ToString();
    }
}
