using FlightLab;
using static FlightLab.PairClock;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    enum Driver { Direct, Neural }
    enum Mode { Live, Replay, Dual, Blind, ASees, BSees }
    sealed record Condition(Layout Layout, Driver Driver, Mode Mode, Seat? Observer, Trial Memory)
    {
        public string Name() => $"{Layout.Name}-{Driver}-{Mode}-{Observer?.ToString() ?? "Pair"}-{Memory}";
        public bool Pilot(Seat seat) => Observer == null || Observer == seat;
        public bool Neural(Seat seat) => Driver == Driver.Neural && Pilot(seat);
        public bool Sees(Seat seat) => Mode != Mode.Blind && Mode != (seat == Seat.A ? Mode.BSees : Mode.ASees);
        public Seat? Script() => Mode == Mode.Replay ? Peer(Observer!.Value) : null;
    }

    sealed class Episode(Condition condition, Trace trace)
    {
        public readonly Condition Case = condition;
        public readonly Trace Run = trace;
        public readonly List<LandmarkBrain.Response>[] Responses = [[], []];
    }

    // The observer and each controller see the same committed time. A scripted
    // peer supplies poses only; it never receives a request or ages a cache.
    static Episode ClosedLoop(string root, StudyRun study, Condition c, Episode? baseline = null)
    {
        var scene = new Scene(c.Layout, c.Sees(Seat.A), c.Sees(Seat.B));
        var script = c.Script();
        if (script != null && (baseline?.Case != (c with { Mode = Mode.Live, Memory = Trial.Off }) ||
            baseline.Run.Frames[^1].End != OpenEnd.Complete))
            throw new InvalidDataException("MA-04 wrong pre-recorded companion");
        PairTrack? track = script is Seat s ? new(s, k => baseline!.Run.Frames[k].At(s)) : null;
        using var clock = study.Replay ? null : new PairClock(root, ShortSteps, reverse: c.Layout.Mirror,
            scene: scene, track: track);
        return study.Case(c.Name(), clock, c.Neural(Seat.A), c.Neural(Seat.B), (id, evidence) =>
        {
            var a = scene.Start(Seat.A);
            var b = scene.Start(Seat.B);
            var left = PairPose.Capture(a);
            var right = PairPose.Capture(b);
            var initial = new PairFrame(0, left, right, Sweep(left, right, left, right), null);
            if (clock != null && clock.Frame != initial) throw new InvalidDataException("MA-04 initial state");
            var run = new Trace(id, initial);
            var episode = new Episode(c, run);
            evidence.Match(initial);

            Input? Prepare(Seat seat)
            {
                if (seat == script) return null;
                var decisions = run.Log(seat);
                bool enabled = Enabled(c.Memory, seat);
                if (clock != null)
                {
                    var q = clock.Request(seat) ?? throw new InvalidDataException("Missing MA-04 request");
                    var history = CompanionMemory.Observe(enabled, decisions.LastOrDefault()?.History, q.Sense.Other);
                    return Input.Create(q, history);
                }

                var frame = run.Frames[^1];
                var pose = frame.At(seat);
                var marker = !c.Sees(seat) ? default :
                    LandmarkScene.Project(pose.Position, pose.Attitude, frame.At(Peer(seat)).Position);
                var sense = new PairSense(pose.Local, new(marker.Visible, marker.Azimuth, marker.Elevation, 0), PairSignal.None);
                var request = new PairRequest(id.Run, seat, seat == Seat.A ? id.A : id.B,
                    decisions.Count, frame.Tick, sense);
                return Input.Create(request, enabled ? Recall(decisions, marker) : null);
            }

            Task<LandmarkBrain.Response>? Send(Seat seat, Input? input) =>
                c.Neural(seat) ? input!.Send(study.Worker(seat)) : null;

            Decision? Decide(Input? input, Task<LandmarkBrain.Response>? pending)
            {
                if (input == null) return null;
                var q = input.Request;
                var counts = input.Pulses;
                if (c.Neural(q.Seat))
                {
                    var reply = evidence.Reply(q, pending);
                    episode.Responses[(int)q.Seat].Add(reply);
                    counts = reply.Counts;
                }
                var steering = c.Pilot(q.Seat) ? study.Readout.FromCounts(counts) : LandmarkControl.Teacher(input.Signal);
                var output = Output.Decode(q, steering);
                if (clock != null && !clock.Reply(q.Seat, q, new(output.Applied, PairSignal.None)))
                    throw new InvalidDataException(clock.Failure ?? "MA-04 rejected command");
                return new(q, input.History, input.Signal, input.Pulses, steering, output.Raw, output.Applied);
            }

            void Commit(Decision? decision)
            {
                if (decision == null) return;
                run.Log(decision.Request.Seat).Add(decision);
                evidence.Match(decision);
            }

            while (run.Frames[^1].End == null)
            {
                bool opening = run.Frames[^1].Tick % WindowSteps == 0;
                Decision? da = null, db = null;
                if (opening)
                {
                    var qa = Prepare(Seat.A);
                    var qb = Prepare(Seat.B);
                    var ta = Send(Seat.A, qa);
                    var tb = Send(Seat.B, qb);
                    if (ta != null && tb != null) Task.WhenAll(ta, tb).GetAwaiter().GetResult();
                    da = Decide(qa, ta);
                    db = Decide(qb, tb);
                }
                if (clock != null && !clock.TryStep())
                    throw new InvalidDataException(clock.Failure ?? "MA-04 clock stalled");
                if (opening) { Commit(da); Commit(db); }
                var frame = clock?.Frame ?? AdvanceFrame(run, a, b, track);
                run.Frames.Add(frame);
                evidence.Match(frame);
            }
            study.Tracks?.Add(c.Name(), PlotTrack(run));
            return episode;
        });
    }
}
