using System.Numerics;
using System.Text.Json;
using FlightLab;
using static ExplorationBatch;
using static FlightLab.PairClock;
using static FlightLab.Seat;

static partial class PairBatch
{
    public static int Checks(string root)
    {
        int passed = 0;
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException($"MA-01 failed: {name}");
            Console.WriteLine($"PASS MA-01 {name}");
            passed++;
        }
        static PairRequest Ask(PairClock c, Seat seat) =>
            c.Request(seat) ?? throw new InvalidOperationException("Expected a new MA-01 request");
        static void Ready(PairClock c, Seat seat)
        {
            if (!c.Reply(seat, Ask(c, seat), default)) throw new InvalidOperationException(c.Failure);
        }

        var pose = PairPose.Capture(Flight.Level());
        PairSense At(float x, float y, float z) =>
            Observe(pose, pose with { Position = pose.Position + new Vector3(x, y, z) }, PairSignal.Invite);
        var masked = new PairSense(pose.Local, default, PairSignal.None);
        Check("one visible slot, range and masked messages", At(0, 0, -850).Other.Visible &&
            At(90, 0, 0).Other.Azimuth > 0 && At(-90, 0, 0).Other.Azimuth < 0 &&
            At(0, 0, -851) == masked && At(0, 0, 90) == masked && At(0, 65, -100) == masked);

        using (var c = new PairClock(root, 8, signals: true))
        {
            var a = Ask(c, A);
            var first = c.Frame;
            var u = new Controls(0, 0, .15f, 0, false);
            Check("one outstanding request and no first-mover step", c.Request(A) == null &&
                c.Reply(A, a, new(u, PairSignal.Invite)) && !c.TryStep() && c.Frame == first);
            c.Paused = true;
            Check("pause blocks new requests", c.Request(B) == null && !c.TryStep());
            c.Paused = false;
            var b = Ask(c, B);
            Check("same frame and no early signal", a.Tick == b.Tick && a.Window == b.Window && a.Run == b.Run &&
                a.Session != b.Session && b.Sense.Received == PairSignal.None && b.Sense.Own == first.B.Local);
            c.Reviewing = true;
            Check("review caches last reply", c.Reply(B, b, default) && !c.TryStep() && c.Frame == first);
            c.Reviewing = false;
            c.Timeout(b);
            Check("six held steps and separate inputs", Enumerable.Range(1, 6).All(k =>
                c.TryStep() && c.Tick == k && c.Frame.A.Applied == u && c.Frame.B.Applied == default) && !c.TryStep());
            var next = Ask(c, B);
            Check("signal delivered once at next visible window", next.Sense.Received == PairSignal.Invite &&
                next.Tick == 6 && next.Window == 1 && Ask(c, A).Sense.Received == PairSignal.None);
            Check("stale response ends both", !c.Reply(B, b, default) && c.End == OpenEnd.Fault &&
                !c.Reply(B, next, default) && c.Tick == 6);
        }

        void Invalid(string label, Func<PairRequest, PairRequest> mutate, PairAction action = default)
        {
            using var c = new PairClock(root, Steps);
            var req = Ask(c, A);
            Ready(c, B);
            Check(label, !c.Reply(A, mutate(req), action) && c.End == OpenEnd.Fault &&
                !c.TryStep() && !c.Reply(A, req, default) && c.Tick == 0);
        }
        using (var old = new PairClock(root, Steps))
        {
            var request = Ask(old, A);
            old.Interrupt(OpenEnd.Exit);
            Invalid("reply from a previous run", _ => request);
        }
        Invalid("wrong run", q => q with { Run = Guid.NewGuid() });
        Invalid("wrong session", q => q with { Session = Guid.NewGuid() });
        Invalid("wrong seat", q => q with { Seat = B });
        Invalid("skipped window", q => q with { Window = 1 });
        Invalid("wrong tick", q => q with { Tick = 6 });
        Invalid("altered senses", q => q with { Sense = default });
        Invalid("nonfinite command", q => q, new(new(float.NaN, 0, 0, 0, false), default));
        Invalid("out of range", q => q, new(new(0, 0, 0, -1.1f, false), default));
        Invalid("brake", q => q, new(new(0, 0, 0, 0, true), default));
        Invalid("disabled signal", q => q, new(default, PairSignal.Leave));
        using (var c = new PairClock(root, Steps, signals: true))
        {
            Check("unknown signal", !c.Reply(A, Ask(c, A), new(default, (PairSignal)4)) && c.End == OpenEnd.Fault);
        }
        using (var c = new PairClock(root, Steps))
        {
            Check("unknown reply channel", !c.Reply((Seat)2, Ask(c, A), default) && c.End == OpenEnd.Fault);
        }
        using (var c = new PairClock(root, Steps))
        {
            var first = Ask(c, A);
            c.Reply(A, first, default);
            Ready(c, B);
            c.TryStep();
            c.Reviewing = true;
            var before = c.Frame;
            bool frozen = !c.TryStep() && c.Frame == before;
            c.Reviewing = false;
            for (int i = 1; i < 6; i++) c.TryStep();
            var next = Ask(c, A);
            c.Timeout(first);
            Check("mid-window freeze and late timeout", frozen && c.Tick == 6 &&
                c.End == null && c.Reply(A, next, default));
        }
        using (var c = new PairClock(root, Steps))
        {
            var a = Ask(c, A);
            var b = Ask(c, B);
            Check("swapped replies", !c.Reply(A, b, default) && !c.Reply(B, a, default) && c.End == OpenEnd.Fault);
        }
        using (var c = new PairClock(root, Steps))
        {
            var a = Ask(c, A);
            Check("duplicate reply", c.Reply(A, a, default) && !c.Reply(A, a, default) && c.End == OpenEnd.Fault);
        }
        using (var c = new PairClock(root, Steps))
        {
            Ready(c, A);
            Ready(c, B);
            for (int i = 0; i < 6; i++) c.TryStep();
            Ready(c, A);
            var missing = Ask(c, B);
            bool blocked = !c.TryStep();
            c.Timeout(missing);
            Check("missing reply cannot reuse prior controls", blocked && c.Tick == 6 && !c.TryStep() &&
                !c.Reply(B, missing, default) && c.End == OpenEnd.Fault);
        }
        foreach (var reason in new[] { OpenEnd.Exit, OpenEnd.Takeover })
        {
            using var c = new PairClock(root, Steps);
            Ready(c, B);
            var a = Ask(c, A);
            c.Paused = true;
            c.Interrupt(reason);
            c.Paused = false;
            Check($"paused {reason}", c.End == reason && !c.Reply(A, a, default) && !c.TryStep() && c.Request(B) == null);
        }

        foreach (bool reverse in new[] { false, true })
        foreach (int failAt in new[] { 1, 4, 7 })
        {
            int solves = 0;
            using var c = new PairClock(root, Steps, reverse, integrate: (seat, solver, plane, axes) =>
            {
                solver.Step(plane, axes);
                if (++solves != 2 * failAt) return;
                if (reverse) plane.Pos.Y = float.NaN;
                else throw new IOException("injected second solver failure");
            });
            while (c.End == null)
            {
                var before = c.Frame;
                if (c.Tick % 6 == 0) { Ready(c, A); Ready(c, B); }
                if (c.TryStep()) continue;
                Check($"second solver rollback step {failAt} reverse {reverse}", c.Frame == before &&
                    c.Tick == failAt - 1 && c.Windows == (failAt + 4) / 6 && c.End == OpenEnd.Fault &&
                    c.Failure != null && !c.TryStep() && c.Request(A) == null && solves == 2 * failAt);
                break;
            }
            if (c.End != OpenEnd.Fault) throw new InvalidDataException("Unobserved MA-01 failure");
        }
        using (var c = new PairClock(root, Steps, integrate: (seat, solver, plane, axes) =>
        {
            solver.Step(plane, axes);
            plane.Pos.X = -plane.Pos.X;
        }))
        {
            Ready(c, A);
            Ready(c, B);
            Check("swept contact between separated endpoints", c.TryStep() && c.End == OpenEnd.Contact &&
                c.Frame.Gap.Fraction == .5 && c.Frame.Gap.Metres == -2 * Radius && c.Tick == 1 && !c.TryStep());
        }
        int samples = 0;
        var script = StartPlane(B, false);
        using (var c = new PairClock(root, 8, track: new(B, tick =>
        {
            if (tick != samples++) throw new InvalidOperationException("MA-01 script sampled twice");
            if (tick != 0) script.Advance(default);
            return PairPose.Capture(script);
        })))
        {
            Ready(c, A);
            for (int i = 0; i < 6; i++) c.TryStep();
            bool wait = !c.TryStep() && samples == 7 && c.Request(B) == null;
            Ready(c, A);
            Check("script once per tick, final partial window", wait && c.TryStep() && c.TryStep() &&
                samples == 9 && c.Tick == 8 && c.Windows == 2 && c.End == OpenEnd.Complete);
        }
        var initial = PairPose.Capture(StartPlane(B, false));
        using (var c = new PairClock(root, Steps, track: new(B, _ => initial)))
        {
            Ready(c, A);
            var first = c.Frame;
            Check("stale script tick rolls back both", !c.TryStep() && c.End == OpenEnd.Fault && c.Frame == first);
        }

        CheckRecords(root, Check);
        return passed;
    }

    static void CheckRecords(string root, Action<string, bool> check)
    {
        string batch = Directory.CreateTempSubdirectory("flightlab-ma01-").FullName;
        try
        {
            var fresh = Execute(root, batch);
            var replay = Execute(null, batch);
            check("replay all orders, seat swap and scripted controls", fresh.Runs.Length == 15 &&
                Encode(fresh) == Encode(replay) && fresh.Runs[0].World == fresh.Runs[4].World);
            check("per-role perturbation and feedback timing", replay.Effects.Length == 2 &&
                replay.Effects.All(e => e.PeerSense == 126 && e.PeerAction == 127 && e.ReturnAction > e.PeerAction &&
                e.ReturnPosition >= e.ReturnAction && e.FinalOffsetM > 0));
            string summary = Path.Combine(batch, "summary.json");
            var first = fresh.Runs[0];
            void Reject(string label, Receipt replacement, string error)
            {
                File.WriteAllText(summary, Encode(fresh with { Runs = [replacement, .. fresh.Runs[1..]] }));
                try { Execute(null, batch); }
                catch (InvalidDataException ex) when (ex.Message.Contains(error))
                {
                    check(label, true);
                    return;
                }
                throw new InvalidDataException($"MA-01 accepted {label}");
            }
            Reject("duplicate session", first with { Id = first.Id with { B = first.Id.A } }, "identities");
            string other = Path.Combine(batch, "parallel", "B.jsonl");
            var saved = File.ReadAllBytes(other);
            File.Delete(other);
            Reject("missing seat log", first, "Missing");
            File.WriteAllBytes(other, saved);
            string file = Path.Combine(batch, "parallel", "A.jsonl");
            string[] original = File.ReadAllLines(file);
            void Change(string label, string[] edited)
            {
                File.WriteAllLines(file, edited);
                Reject(label, first with { A = Hash(file) }, "replay mismatch");
            }
            var decision = JsonSerializer.Deserialize<Decision>(original[0], Json)!;
            var request = decision.Request;
            var forged = request with { Sense = request.Sense with { Received = PairSignal.Invite } };
            Change("early signal after rehash", [Encode(decision with { Request = forged }), .. original[1..]]);
            Change("duplicated window after rehash", [original[0], .. original]);
            Change("missing window after rehash", original[1..]);
            Change("changed yaw authority after rehash", [Encode(decision with { YawSource = "diagnostic" }), .. original[1..]]);
            File.WriteAllLines(file, original);
            string world = Path.Combine(batch, "parallel", "world.jsonl");
            var frames = File.ReadAllLines(world);
            var frame = JsonSerializer.Deserialize<PairFrame>(frames[1], Json)!;
            frames[1] = Encode(frame with { B = frame.B with { Position = frame.B.Position + Vector3.UnitX } });
            File.WriteAllLines(world, frames);
            Reject("altered B trajectory after rehash", first with { World = Hash(world) }, "replay mismatch");
            frames[1] = Encode(frame with { Gap = frame.Gap with { Metres = 999 } });
            File.WriteAllLines(world, frames);
            Reject("altered closest approach after rehash", first with { World = Hash(world) }, "replay mismatch");
            frames[1] = Encode(new { frame.Tick, frame.A, frame.Gap, frame.End });
            File.WriteAllLines(world, frames);
            Reject("partial joint commit after rehash", first with { World = Hash(world) }, "replay mismatch");
        }
        finally { Directory.Delete(batch, true); }
    }
}
