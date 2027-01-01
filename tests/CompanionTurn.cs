using FlightLab;
using static FlightLab.LandmarkControl;

static partial class CompanionBatch
{
    // These are lateral action overrides. Leave the input encoding and the
    // underlying pilot intact so the unassisted command is available to audit.
    enum TurnMode { Off, Level, FirstSide, Opposite }
    enum SwitchAt { Restore, Release, GapStart }
    readonly record struct TurnRule(TurnMode Mode, int Windows, bool Release = false, bool StopSearch = false,
        Channel Zero = Channel.Full, int Offset = 0, int? Duration = null, RecoveryMode? Recovery = null,
        LandmarkFit? SwapCoefficients = null, SwitchAt Switch = SwitchAt.Restore, LandmarkFit? SearchExchange = null,
        SearchMix Mix = SearchMix.Exchange);
    readonly record struct TurnState(int? FirstSide, int? Returned);
    sealed record TurnAction(int Tick, int Steps, bool Visible, int Direction, float BeforeRoll, float BeforeYaw,
        float Roll, float Yaw);
    const int TurnWindows = 100;

    static TurnState ObserveTurn(TurnState history, SearchState prior, Neighbour marker)
    {
        if (!marker.Visible) return history;
        if (history.FirstSide == null) return new(Math.Sign(marker.Azimuth), null);
        if (history.Returned == null && prior.LastSeen < prior.Windows - 1)
            return history with { Returned = prior.Windows };
        return history;
    }

    // Rebuild the trigger from delivered local bits, including the opening
    // sample. No score, common event time or partner history enters this path.
    static TurnState TurnPrefix(List<Decision> log, Neighbour current)
    {
        int? first = null;
        bool lost = false;
        for (int i = 0; i <= log.Count; i++)
        {
            var other = i == log.Count ? current : log[i].Request.Sense.Other;
            if (!other.Visible) lost |= first.HasValue;
            else if (lost) return new(first, i);
            else first ??= Math.Sign(other.Azimuth);
        }
        return new(first, null);
    }

    static Proposal ApplyTurn(Proposal pilot, TurnRule rule, TurnState state)
    {
        var mode = rule.Mode;
        if (mode == TurnMode.Off) return pilot;
        if (state.Returned is not int from) return pilot with { Turn = state };
        var d = pilot.Decision;
        var q = d.Request;
        // The original pilot has kept its own observation history throughout.
        // Retain the consumed trigger so another loss cannot restart the turn.
        if (rule.Release && q.Window - from >= rule.Windows) return pilot with { Turn = state };
        int sign = mode switch
        {
            TurnMode.FirstSide => state.FirstSide!.Value,
            TurnMode.Opposite => -state.FirstSide!.Value,
            _ => 0
        };
        int direction = q.Window - from < rule.Windows ? sign : 0;
        var own = q.Sense.Own;
        var lateral = new Steering(-own.Bank + .12 * own.BodyRate.Z, direction);
        var (raw, applied) = Combine(own, lateral);
        var action = new TurnAction(q.Tick, Exploration.WindowSteps, q.Sense.Other.Visible, direction,
            d.Applied.Roll, d.Applied.Yaw, applied.Roll, applied.Yaw);
        return pilot with
        {
            Decision = d with { Lateral = lateral, Raw = raw, Applied = applied },
            Turn = state, Override = action
        };
    }
}
