using FlightLab;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;

static partial class CompanionBatch
{
    // Development only. Search assistance changes only encoder channel zero.
    // Sign and timing are local. The mask, other channels and readout stay fixed.
    enum Assist { Off, ScanLeft, ScanRight, Decay, LastSide, FixedLeft, FixedRight }
    const int SweepLeg = 20, SearchLimit = 600;
    readonly record struct SearchState(int Windows, int? LastSeen, int Side, CompanionMemory? Memory);
    sealed record LocalControl(SearchState Next, double[] Signal, int[] Pulses, Output Command, Output? Before, double RawBearing);
    sealed record Adjustment(int Sample, int Steps, double BearingBefore, double BearingAfter,
        float RollBefore, float RollAfter, float YawBefore, float YawAfter);
    sealed record Proposal(Decision Decision, SearchState Next, Adjustment? Adjustment,
        TurnState Turn = default, TurnAction? Override = null);

    // Only the lateral readout changes. Keep the observation and stimulus immutable.
    enum RecoveryMode { Continuous, Bearing, Body, Both }

    static Steering Recovered(double[] signal, int[] pulses, LandmarkFit? direct, RecoveryMode mode)
    {
        if (signal[1] != 0 || pulses[2] != 0 || pulses[3] != 0 || !Enum.IsDefined(mode))
            throw new InvalidDataException("MA-04 invalid recovery input");
        var x = signal[..5];
        double Quantized(int i) => (pulses[2*i] - pulses[2*i+1]) / 8d;
        if (mode is RecoveryMode.Bearing or RecoveryMode.Both) x[0] = Quantized(0);
        if (mode is RecoveryMode.Body or RecoveryMode.Both)
            for (int i = 2; i < x.Length; i++) x[i] = Quantized(i);
        return direct?.Continuous(x) ?? Teacher(x);
    }

    delegate Steering SearchDecoder(double[] signal, int[] pulses);

    static LocalControl LocalSearch(PairSense sense, SearchState prior, Assist assist, LandmarkFit? direct,
        bool stopSearch = false, Channel zero = Channel.Full, RecoveryMode? recovery = null,
        SearchDecoder? searchDecoder = null)
    {
        if (recovery != null && (!stopSearch || zero != Channel.Full))
            throw new InvalidDataException("MA-04 recovery before restoration");
        int window = prior.Windows;
        var other = sense.Other;
        var memory = CompanionMemory.Observe(assist == Assist.Decay, prior.Memory, other);
        int? last = other.Visible ? window : prior.LastSeen;
        int side = assist != Assist.LastSide ? 0 : other.Visible ? Math.Sign(other.Azimuth) : prior.Side;
        var state = new SearchState(window + 1, last, side, memory);
        double[] raw = CompanionMemory.Encode(sense, null);
        double[] signal = memory == null ? raw : CompanionMemory.Encode(sense, memory);
        bool active = memory?.Age > 0;
        if (!other.Visible && !stopSearch)
        {
            int? direction = null;
            if (last == null && window < 4 * SweepLeg && assist is Assist.ScanLeft or Assist.ScanRight)
            {
                int first = assist == Assist.ScanLeft ? -1 : 1;
                direction = window < SweepLeg || window >= 3 * SweepLeg ? first : -first;
            }
            else if (last != null && window - last <= SearchLimit)
            {
                direction = assist switch
                {
                    Assist.LastSide => side,
                    Assist.FixedLeft => -1,
                    Assist.FixedRight => 1,
                    _ => null
                };
            }
            if (direction.HasValue)
            {
                signal = (double[])raw.Clone();
                signal[0] = direction.Value;
                active = true;
            }
        }

        if (searchDecoder != null && (assist != Assist.LastSide || !active || other.Visible || stopSearch))
            throw new InvalidDataException("MA-04 search decoder outside first search");
        Output DecodeLocal(double[] input, int[] pulses)
        {
            var lateral = searchDecoder != null ? searchDecoder(input, pulses) :
                recovery is { } mode ? Recovered(input, pulses, direct, mode) :
                direct == null ? Teacher(input) : direct.FromCounts(pulses);
            var (requested, applied) = Combine(sense.Own, lateral);
            return new(lateral, requested, applied);
        }
        if (zero != Channel.Full)
        {
            if (!stopSearch || zero is not (Channel.Bearing or Channel.Elevation or Channel.Angles))
                throw new InvalidDataException("MA-04 invalid channel intervention");
            if (other.Visible)
            {
                signal = (double[])signal.Clone();
                if (zero is Channel.Bearing or Channel.Angles) signal[0] = 0;
                if (zero is Channel.Elevation or Channel.Angles) signal[7] = 0;
            }
        }
        var counts = Stimulus(signal);
        return new(state, signal, counts, DecodeLocal(signal, counts), active ? DecodeLocal(raw, Stimulus(raw)) : null, raw[0]);
    }

    static Proposal Propose(PairRequest q, SearchState prior, Assist assist, LandmarkFit? direct,
        bool stopSearch = false, Channel zero = Channel.Full, RecoveryMode? recovery = null,
        SearchDecoder? searchDecoder = null)
    {
        if (q.Window != prior.Windows || q.Tick != prior.Windows * WindowSteps)
            throw new InvalidDataException("Out-of-order MA-04 search observation");
        var p = LocalSearch(q.Sense, prior, assist, direct, stopSearch, zero, recovery, searchDecoder);
        var command = p.Command;
        var applied = command.Applied;
        Adjustment? change = p.Before == null ? null : new(q.Tick, WindowSteps, p.RawBearing, p.Signal[0],
            p.Before.Applied.Roll, applied.Roll, p.Before.Applied.Yaw, applied.Yaw);
        return new(new(q, p.Next.Memory, p.Signal, p.Pulses, command.Lateral, command.Raw, applied), p.Next, change);
    }

    sealed class SearchPilots(PairClock clock, Assist a, Assist b, LandmarkFit? direct,
        TurnRule turnA = default, TurnRule turnB = default)
    {
        readonly SearchState[] states = new SearchState[2];
        readonly TurnState[] turns = new TurnState[2];
        public readonly List<TurnAction>[] Actions = [[], []];
        public TurnState TurnHistory(Seat seat) => turns[(int)seat];
        readonly Proposal?[] pending = new Proposal?[2];
        public readonly Trace Run = new(new(clock.Run, clock.Session(Seat.A), clock.Session(Seat.B)), clock.Frame);
        public readonly List<Adjustment>[] Changes = [[], []];
        public SearchState State(Seat seat) => states[(int)seat];

        public bool Prepare(Seat seat)
        {
            if (clock.Request(seat) is not { } request) return false;
            var mode = seat == Seat.A ? turnA : turnB;
            int? elapsed = request.Window - TurnHistory(seat).Returned - mode.Windows;
            bool stopSearch = mode.Release && mode.StopSearch && elapsed >= 0;
            int? since = elapsed - mode.Offset;
            var zero = stopSearch && since >= 0 && (mode.Duration == null || since < mode.Duration)
                ? mode.Zero : Channel.Full;
            var recovery = stopSearch && since >= mode.Duration ? mode.Recovery : null;
            // The teacher is represented by null. Select coefficients for this proposal only.
            bool swap = mode.SwapCoefficients != null && stopSearch && mode.Switch switch
            {
                SwitchAt.Release => true,
                SwitchAt.GapStart => since >= 0,
                SwitchAt.Restore => recovery != null,
                _ => throw new InvalidDataException("MA-04 invalid switch time")
            };
            var coefficients = swap ? (direct == null ? mode.SwapCoefficients : null) : direct;
            var assist = seat == Seat.A ? a : b;
            SearchDecoder? decoder = null;
            if (mode.SearchExchange is { } fit && assist == Assist.LastSide &&
                InFirstSearch(State(seat), TurnHistory(seat), request.Sense.Other))
            {
                if (mode.Mix == SearchMix.Exchange)
                    coefficients = direct == null ? fit : null;
                else
                    decoder = FactorDecoder(mode.Mix, fit);
            }
            var proposal = Propose(request, State(seat), assist, coefficients, stopSearch, zero, recovery, decoder);
            if (mode.Mode != TurnMode.Off)
                proposal = ApplyTurn(proposal, mode, ObserveTurn(TurnHistory(seat), State(seat), request.Sense.Other));
            if (!clock.Reply(seat, request, new(proposal.Decision.Applied, PairSignal.None))) return false;
            pending[(int)seat] = proposal;
            return true;
        }

        public bool Step()
        {
            bool opening = clock.Tick % WindowSteps == 0;
            if (opening && (pending[0] == null || pending[1] == null) || !clock.TryStep()) return false;
            if (opening)
            {
                Commit(Seat.A);
                Commit(Seat.B);
            }
            Run.Frames.Add(clock.Frame);
            return true;
        }

        void Commit(Seat seat)
        {
            int i = (int)seat;
            var proposal = pending[i]!;
            states[i] = proposal.Next;
            turns[i] = proposal.Turn;
            if (proposal.Override != null) Actions[i].Add(proposal.Override);
            Run.Log(seat).Add(proposal.Decision);
            if (proposal.Adjustment != null) Changes[i].Add(proposal.Adjustment);
            pending[i] = null;
        }
    }

    // Rebuild the input from the two committed poses, then reconstruct each
    // local state from its own raw prefix. No PairClock or incremental state.
    static void VerifySearch(Scene scene, SearchPilots pair, Assist a, Assist b, LandmarkFit? direct,
        TurnRule turnA = default, TurnRule turnB = default, Trial mask = Trial.Off, int maskWindows = 1)
    {
        var actual = pair.Run;
        var left = scene.Start(Seat.A);
        var right = scene.Start(Seat.B);
        var x = PairPose.Capture(left);
        var y = PairPose.Capture(right);
        var replay = new Trace(actual.Id, new(0, x, y, PairClock.Sweep(x, y, x, y), null));
        if (actual.Frames[0] != replay.Frames[0]) throw new InvalidDataException("MA-04 search initial pose");
        int[] changes = [0, 0], actions = [0, 0];
        void Check(Seat seat, Assist assist, bool allowed, Guid session)
        {
            int i = (int)seat;
            var log = replay.Log(seat);
            var frame = replay.Frames[^1];
            var self = frame.At(seat);
            var other = frame.At(PairClock.Peer(seat));
            // Reconstruct the mask from committed samples only. The return
            // itself must be delivered before any later marker is removed.
            if (Enabled(mask, seat) && TurnPrefix(log, default).Returned is int back && log.Count - back >= maskWindows)
                allowed = false;
            var marker = allowed ? LandmarkScene.Project(self.Position, self.Attitude, other.Position) : default;
            var sense = new PairSense(self.Local, new(marker.Visible, marker.Azimuth, marker.Elevation, 0), PairSignal.None);
            var q = new PairRequest(replay.Id.Run, seat, session, log.Count, frame.Tick, sense);
            int previous = log.FindLastIndex(d => d.Request.Sense.Other.Visible);
            int age = log.Count - previous;
            int sign = previous < 0 || assist != Assist.LastSide ? 0 : Math.Sign(log[previous].Request.Sense.Other.Azimuth);
            CompanionMemory? memory = assist == Assist.Decay && previous >= 0 && age <= CompanionMemory.Lifetime + 1 ?
                new(log[previous].Request.Sense.Other.Azimuth, age - 1) : null;
            var mode = seat == Seat.A ? turnA : turnB;
            var turn = mode.Mode == TurnMode.Off ? default : TurnPrefix(log, sense.Other);
            // Independently decode the original, unmodified marker at and after release.
            bool raw = mode.Release && mode.StopSearch && turn.Returned is int start &&
                q.Tick >= (start + mode.Windows) * WindowSteps;
            var coefficients = direct;
            // Rebuild the first loss interval from delivered samples, independently
            // of the online last-seen state and the proposed search direction.
            SearchDecoder? decoder = null;
            if (mode.SearchExchange is { } searchFit && assist == Assist.LastSide &&
                previous >= 0 && age <= SearchLimit && !marker.Visible && turn.Returned == null)
            {
                // The search symbol (including zero) is exactly count-representable.
                if (mode.Mix == SearchMix.TQ) decoder = (_, pulses) => Teacher(Differences(pulses));
                else if (mode.Mix == SearchMix.DC) decoder = (signal, _) => searchFit.Continuous(signal);
                else coefficients = direct == null ? searchFit : null;
            }
            if (raw && mode.SwapCoefficients is { } fit)
            {
                int release = (turn.Returned!.Value + mode.Windows) * WindowSteps;
                int due = release + mode.Offset * WindowSteps;
                if (mode.Switch == SwitchAt.Release || mode.Switch == SwitchAt.GapStart && q.Tick >= due ||
                    mode.Switch == SwitchAt.Restore && mode.Recovery != null && q.Tick >= due + mode.Duration * WindowSteps)
                    coefficients = direct == null ? fit : null;
            }
            var proposal = Propose(q, new(log.Count, previous < 0 ? null : previous, sign, memory),
                raw ? Assist.Off : assist, coefficients, searchDecoder: decoder);
            if (mode.Mode != TurnMode.Off)
            {
                proposal = ApplyTurn(proposal, mode, turn);
                if (proposal.Override is { } action && (actions[i] >= pair.Actions[i].Count ||
                    pair.Actions[i][actions[i]++] != action))
                    throw new InvalidDataException($"MA-04 turn mismatch {seat} at {q.Tick}");
            }
            var expected = proposal.Decision;
            if (mode.Zero != Channel.Full && raw && marker.Visible &&
                q.Tick >= (turn.Returned + mode.Windows + mode.Offset) * WindowSteps &&
                (mode.Duration == null || q.Tick < (turn.Returned + mode.Windows + mode.Offset + mode.Duration) * WindowSteps))
            {
                // Rebuild from the delivered marker and committed prefix, independently
                // of the online encoder, window counter and local sign memory.
                double[] values = expected.Signal;
                if (mode.Zero != Channel.Elevation) values[0] = 0;
                if (mode.Zero != Channel.Bearing) values[7] = 0;
                var pulses = Stimulus(values);
                var output = Output.Decode(q, coefficients?.FromCounts(pulses) ?? Teacher(values));
                expected = expected with { Pulses = pulses, Lateral = output.Lateral, Raw = output.Raw, Applied = output.Applied };
            }
            if (raw && mode.Recovery is { } recovery &&
                q.Window >= turn.Returned + mode.Windows + mode.Offset + mode.Duration)
            {
                // Rebuild the five readout features independently using the archived count decoder.
                var features = Differences(expected.Pulses);
                if (recovery is RecoveryMode.Continuous or RecoveryMode.Body) features[0] = expected.Signal[0];
                if (recovery is RecoveryMode.Continuous or RecoveryMode.Bearing)
                    Array.Copy(expected.Signal, 2, features, 2, 3);
                var output = Output.Decode(q, coefficients?.Continuous(features) ?? Teacher(features));
                expected = expected with { Lateral = output.Lateral, Raw = output.Raw, Applied = output.Applied };
            }
            var recorded = actual.Log(seat)[log.Count];
            if (recorded with { Signal = expected.Signal, Pulses = expected.Pulses } != expected ||
                !recorded.Signal.SequenceEqual(expected.Signal) || !recorded.Pulses.SequenceEqual(expected.Pulses) ||
                expected.History != (assist == Assist.Decay ? Recall(log, marker) : null) ||
                proposal.Adjustment is { } change && (changes[i] >= pair.Changes[i].Count ||
                    pair.Changes[i][changes[i]++] != change))
                throw new InvalidDataException($"MA-04 search control differs {seat} at {q.Tick}");
            log.Add(expected);
        }
        while (replay.Frames[^1].End == null)
        {
            if (replay.Frames[^1].Tick % WindowSteps == 0)
            {
                Check(Seat.A, a, scene.SeeA, replay.Id.A);
                Check(Seat.B, b, scene.SeeB, replay.Id.B);
            }
            var next = AdvanceFrame(replay, left, right, null);
            if (next != actual.Frames[next.Tick]) throw new InvalidDataException($"MA-04 search frame {next.Tick}");
            replay.Frames.Add(next);
        }
        if (replay.Frames.Count != actual.Frames.Count || replay.A.Count != actual.A.Count || replay.B.Count != actual.B.Count ||
            actions[0] != pair.Actions[0].Count || actions[1] != pair.Actions[1].Count ||
            changes[0] != pair.Changes[0].Count || changes[1] != pair.Changes[1].Count)
            throw new InvalidDataException("MA-04 search extra records");
    }
}
