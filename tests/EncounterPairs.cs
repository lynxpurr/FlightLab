using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;
using static FlightLab.PairClock;
using static ExplorationBatch;

static partial class EncounterBatch
{
    sealed record Change(int? Sense, int? Pulses, int? Spikes, int? Counts, int? Action, int? Position,
        float MaxDistanceM, float EndDistanceM);
    sealed record Feedback(Change Peer, Change Return);
    sealed record Comparison(int Heading, Driver Driver, Change Presence, Feedback FromPilot,
        Feedback FromNpc, Change? AgainstDirect);

    static Change Difference(History a, History b, Seat seat)
    {
        var x = a.Log(seat);
        var y = b.Log(seat);
        if (x.Count != Steps / WindowSteps || y.Count != x.Count)
            throw new InvalidDataException("MA-02 comparison needs two controlled streams");
        int? First(Func<Command, Command, bool> changed)
        {
            for (int i = 0; i < x.Count; i++)
                if (changed(x[i], y[i])) return i * WindowSteps;
            return null;
        }
        int? sense = First((l, r) => l.Request.Sense != r.Request.Sense);
        int? pulses = First((l, r) => l.Pulses != null && !l.Pulses.SequenceEqual(r.Pulses!));
        int? spikes = First((l, r) => l.Brain != null && r.Brain != null && l.Brain.Digest != r.Brain.Digest);
        int? counts = First((l, r) => l.Brain != null && r.Brain != null && !l.Brain.Counts.SequenceEqual(r.Brain.Counts));
        int? action = null, position = null;
        float max = 0, end = 0;
        for (int k = 0; k <= Steps; k++)
        {
            var left = a.Frames[k].At(seat);
            var right = b.Frames[k].At(seat);
            if (left.Applied != right.Applied) action ??= k;
            if (left.Position != right.Position) position ??= k;
            end = Vector3.Distance(left.Position, right.Position);
            max = Math.Max(max, end);
        }
        static bool Before(int? effect, int? cause, int lag = 0) =>
            effect != null && (cause == null || effect < cause + lag);
        bool focal = seat == a.Case.Scene().Pilot;
        int? cause = !focal || a.Case.Driver == Driver.Teacher ? sense :
            a.Case.Driver == Driver.Neural ? counts : pulses;
        if (Before(position, action) || a.Case.Driver == b.Case.Driver &&
            (Before(pulses, sense) || Before(spikes, pulses) || Before(counts, spikes) || Before(action, cause, 1)))
            throw new InvalidDataException("MA-02 difference precedes its input");
        return new(sense, pulses, spikes, counts, action, position, max, end);
    }

    static Comparison[] Compare(Dictionary<Trial, History> runs, Baseline? baseline)
    {
        var rows = new List<Comparison>();
        foreach (var live in runs.Values.Where(r => r.Case.Mode == Mode.Live))
        {
            var trial = live.Case;
            History Get(Mode mode) => runs[trial with { Mode = mode }];
            var scene = trial.Scene();
            var hidden = Get(Mode.Masked);
            var recorded = Get(Mode.Replay);
            if (hidden.Pilot.Any(c => c.Request.Sense.Other != default) ||
                !live.Frames.SequenceEqual(recorded.Frames) || recorded.Npc.Count != 0)
                throw new InvalidDataException("MA-02 masking or unperturbed replay mismatch");
            if (baseline != null && !hidden.Frames.Skip(1).Select(f => f.At(scene.Pilot).Position)
                .SequenceEqual(baseline.Empty[(trial.Heading, trial.Driver == Driver.Neural)].Take(Steps)))
                throw new InvalidDataException("MA-02 masked pilot drifted from AF-02 empty flight");
            // Remove only transport identifiers. Preserve every stimulus, response and axis.
            static string Normalized(Command c) => Encode(c with
            {
                Request = c.Request with { Run = default, Session = default },
                Brain = c.Brain == null ? null : c.Brain with { Session = "" }
            });
            if (!live.Pilot.Select(Normalized).SequenceEqual(recorded.Pilot.Select(Normalized)))
                throw new InvalidDataException("MA-02 live and scripted companion exposed different inputs");

            Feedback ComparePulse(Seat actor, Mode active, Mode control)
            {
                var changed = Get(active);
                var script = Get(control);
                var other = Peer(actor);
                int pulse = PulseWindow * WindowSteps + 1;
                if (!script.Frames.Select(f => f.At(other)).SequenceEqual(live.Frames.Select(f => f.At(other))) ||
                    !changed.Frames.Take(pulse).SequenceEqual(live.Frames.Take(pulse)) ||
                    changed.Frames[pulse].At(actor).Applied.Yaw == live.Frames[pulse].At(actor).Applied.Yaw ||
                    changed.Frames[pulse].At(actor) != script.Frames[pulse].At(actor))
                    throw new InvalidDataException("MA-02 unmatched perturbation or script");
                var peer = Difference(changed, live, other);
                var back = Difference(changed, script, actor);
                if (peer.Sense <= pulse || back.Sense != null && (peer.Position == null || back.Sense < peer.Position))
                    throw new InvalidDataException("MA-02 feedback arrived before the companion moved");
                return new(peer, back);
            }

            var direct = trial.Driver == Driver.Neural
                ? Difference(live, runs[trial with { Driver = Driver.Direct }], scene.Pilot) : null;
            rows.Add(new(trial.Heading, trial.Driver, Difference(live, hidden, scene.Pilot),
                ComparePulse(scene.Pilot, Mode.PilotPulse, Mode.PilotControl),
                ComparePulse(scene.Npc, Mode.NpcPulse, Mode.NpcControl), direct));
        }
        return rows.ToArray();
    }
}
