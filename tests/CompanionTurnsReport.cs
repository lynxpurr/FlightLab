using FlightLab;
using static ExplorationBatch;

static partial class CompanionBatch
{
    sealed record TurnCase(SearchCase Basis, TurnMode Mode, Trial Seats)
    {
        public string Key => $"{Basis.Key}-{Mode}-{Seats}";
        public TurnRule For(Seat seat, int windows) => Enabled(Seats, seat) ? new(Mode, windows) : default;
    }
    sealed record TurnSeat(float? FirstBearing, float? ReturnBearing, int? Reacquired, int? LostAgain,
        int? Trigger, int? FirstActionChange, int ActiveSteps, double TurnDegrees);
    sealed record TurnRow(TurnCase Case, Assessment Flight, TurnSeat A, TurnSeat B, PostMeeting? Post);

    static TurnSeat TurnDetail(SearchPilots pair, Seat seat)
    {
        var log = pair.Run.Log(seat);
        var actions = pair.Actions[(int)seat];
        int first = log.FindIndex(d => d.Request.Sense.Other.Visible);
        int lost = first < 0 ? -1 : log.FindIndex(first, d => !d.Request.Sense.Other.Visible);
        int back = lost < 0 ? -1 : log.FindIndex(lost, d => d.Request.Sense.Other.Visible);
        int next = back < 0 ? -1 : log.FindIndex(back, d => !d.Request.Sense.Other.Visible);
        float? Azimuth(int i) => i < 0 ? null : log[i].Request.Sense.Other.Azimuth / Flight.Rad;
        int? Sample(int i) => i < 0 ? null : log[i].Request.Tick;
        var change = actions.FirstOrDefault(a => a.Roll != a.BeforeRoll || a.Yaw != a.BeforeYaw);
        var trigger = actions.FirstOrDefault()?.Tick;
        return new(Azimuth(first), Azimuth(back), Sample(back), Sample(next), trigger, change?.Tick + 1,
            actions.Sum(a => Math.Min(a.Steps, pair.Run.Frames[^1].Tick - a.Tick)), Turn(pair.Run, seat));
    }

    static (TurnRow Row, SearchPilots Pair) TurnFlight(string root, TurnCase c, LandmarkFit fit, int windows = TurnWindows)
    {
        var basis = c.Basis;
        var scene = basis.Scene();
        var model = basis.Pilot == PilotType.Direct ? fit : null;
        var a = c.For(Seat.A, windows);
        var b = c.For(Seat.B, windows);
        var searchA = basis.For(Seat.A);
        var searchB = basis.For(Seat.B);
        var pair = FlySearch(root, scene, searchA, searchB, model, basis.Layout.Mirror, a, b);
        VerifySearch(scene, pair, searchA, searchB, model, a, b);
        var f = Assess(pair.Run, scene.SeeA, scene.SeeB, c.Key);
        var post = f.Events.Reunion == null ? null : InspectPost(c.Key, pair.Run, f.Events.Reunion.Confirmed, f.AfterReunion!);
        return (new(c, f, TurnDetail(pair, Seat.A), TurnDetail(pair, Seat.B), post), pair);
    }

    static IEnumerable<SearchCase> MainTurns() => SearchMatrix().Where(c =>
        c.Assist == Assist.LastSide && c.Switch == Trial.Both && c.View == Mode.Dual && c.Layout.Name.StartsWith('H'));

    public static void Turns(string root, string stage, string source, string? verify)
    {
        var model = BaselineForPair(root, Path.GetFullPath(source), null);
        if (stage is "release-reference" or "release-timing")
        {
            RunReleaseTiming(root, model.Readout, verify, stage);
            return;
        }
        if (stage is "search-readout" or "search-gaps" or "search-factors")
        {
            RunSearchReadout(root, model.Readout, verify, stage);
            return;
        }
        if (stage is "coefficients" or "switch-time")
        {
            RunCoefficients(root, model.Readout, verify, stage == "switch-time");
            return;
        }
        if (stage == "gaps")
        {
            RunGaps(root, model.Readout, verify);
            return;
        }
        if (stage == "fixed")
        {
            RunFixedChannels(root, model.Readout, verify);
            return;
        }
        if (stage is "delayed" or "channels")
        {
            RunDelayed(root, model.Readout, verify, stage == "channels");
            return;
        }
        if (stage == "stop-search")
        {
            RunStopSearch(root, model.Readout, verify);
            return;
        }
        if (stage == "release")
        {
            RunRelease(root, model.Readout, verify);
            return;
        }
        if (stage == "feedback")
        {
            RunFeedback(root, model.Readout, verify);
            return;
        }
        if (stage == "matrix")
        {
            RunTurnMatrix(root, model.Readout, verify);
            return;
        }
        if (stage == "duration")
        {
            var trials = new List<object>();
            foreach (int windows in new[] { 80, 90, 100, 110, 120 })
            {
                var flights = MainTurns().Select(basis => TurnFlight(root,
                    new(basis, TurnMode.Opposite, Trial.Both), model.Readout, windows).Row).ToArray();
                trials.Add(new { Windows = windows, Rows = flights });
                Console.WriteLine($"MA-04 {windows} windows: {flights.Count(r => r.Flight.AfterReunion?.Sustained == true)} sustained");
            }
            var path = ReportFiles(root, "turns-duration", verify, new()
            {
                ["duration.json"] = new { Format = "FLY-004/ma-04-turns-duration-v1", FrozenCandidate, FrozenPlan, Trials = trials }
            });
            Console.WriteLine($"PASS MA-04 turn duration: {path}");
            return;
        }
        if (stage != "pilot") throw new InvalidDataException("Expected MA-04 pilot");
        var rows = new List<TurnRow>();
        foreach (var basis in MainTurns())
        foreach (var mode in new[] { TurnMode.Off, TurnMode.Level, TurnMode.FirstSide, TurnMode.Opposite })
        {
            var c = new TurnCase(basis, mode, mode == TurnMode.Off ? Trial.Off : Trial.Both);
            rows.Add(TurnFlight(root, c, model.Readout).Row);
        }
        var folder = ReportFiles(root, "turns-pilot", verify, new()
        {
            ["pilot.json"] = new { Format = "FLY-004/ma-04-turns-pilot-v1", FrozenCandidate, FrozenPlan, TurnWindows, Rows = rows }
        });
        Console.WriteLine($"PASS MA-04 turn pilot {rows.Count} development flights: {folder}");
    }
}
