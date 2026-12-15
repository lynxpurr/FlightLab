using FlightLab;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    // Controlled loss at the second request, for commit and rollback tests.
    sealed class Occlusion : IPairScene
    {
        readonly TwinScene scene = new(true, true, false);
        public Flight Start(Seat seat) => scene.Start(seat);
        public PairSense Observe(Seat seat, PairPose self, PairPose peer) => self.Time == 0
            ? scene.Observe(seat, self, peer) : new(self.Local, default, PairSignal.None);
    }

    public static int Checks(string root)
    {
        int passed = 0;
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException($"MA-04 failed: {name}");
            Console.WriteLine($"PASS MA-04 {name}");
            passed++;
        }
        void Reject(string name, string reason, Action action)
        {
            try { action(); }
            catch (InvalidDataException ex) when (ex.Message.Contains(reason))
            {
                Check(name, true);
                return;
            }
            throw new InvalidDataException($"MA-04 accepted {name}");
        }

        var hidden = new PairSense(OpenSense.Capture(Flight.Level()), default, PairSignal.None);
        var visible = hidden with { Other = new(true, .75f, .2f, 0) };
        var seen = CompanionMemory.Observe(true, null, visible.Other);
        var lost = CompanionMemory.Observe(true, seen, default);
        double[] Signal(CompanionMemory? memory) => CompanionMemory.Encode(hidden, memory);
        var off = Signal(null);
        Check("no invented history and disabled clears", CompanionMemory.Observe(true, null, default) == null &&
            CompanionMemory.Observe(false, null, visible.Other) == null &&
            Signal(CompanionMemory.Observe(false, seen, default)).SequenceEqual(off));
        var mirror = visible.Other with { Azimuth = -.75f };
        var other = CompanionMemory.Observe(true, seen, mirror);
        Check("latest visible bearing replaces old history", other == new CompanionMemory(-.75f, 0) &&
            CompanionMemory.Encode(visible, seen).SequenceEqual(CompanionMemory.Encode(visible, null)));
        var opposite = CompanionMemory.Observe(true, other, default);
        Check("same hidden input, opposite histories, raw mask preserved", Signal(lost)[0] == .75 &&
            Signal(opposite)[0] == -.75 && Signal(lost).Skip(1).SequenceEqual(off.Skip(1)) &&
            Signal(lost)[5] == 0 && Signal(lost)[7] == 0);
        var aged = seen;
        bool decay = true;
        for (int n = 1; n <= 20; n++)
        {
            aged = CompanionMemory.Observe(true, aged, default);
            decay &= aged == new CompanionMemory(.75f, n) && Math.Abs(Signal(aged)[0] - .75 * (21 - n) / 20) < 1e-12;
        }
        Check("linear decay, quantized zero at tail, cleared on window 21", decay &&
            LandmarkControl.Stimulus(Signal(aged)).SequenceEqual(LandmarkControl.Stimulus(off)) &&
            CompanionMemory.Observe(true, aged, default) == null);
        Check("reacquisition replaces memory at once", CompanionMemory.Observe(true, aged, mirror) == other);
        Reject("old bearing labeled visible", "history", () => CompanionMemory.Encode(visible, aged));
        Reject("expired age", "history", () => Signal(new(.5f, 21)));
        Reject("hidden truth", "sensory channel", () =>
            CompanionMemory.Encode(hidden with { Other = new(false, .75f, 0, 0) }, lost));

        static Teachers Prime(PairClock clock)
        {
            var pair = new Teachers(clock, Trial.Both);
            if (!pair.Prepare(A) || !pair.Prepare(B) || !Enumerable.Range(0, 6).All(_ => pair.TryStep()))
                throw new InvalidDataException("MA-04 first window failed");
            return pair;
        }
        using (var clock = new PairClock(root, 20, scene: new Occlusion()))
        {
            var pair = Prime(clock);
            var a = pair.Last(A);
            var b = pair.Last(B);
            Check("waiting or requesting twice cannot age history", pair.Prepare(B) && !pair.Prepare(B) &&
                !pair.TryStep() && pair.Last(B) == b && clock.Tick == 6);
            clock.Paused = true;
            Check("pause blocks requests and advancement", !pair.Prepare(A) && !pair.TryStep() && pair.Last(A) == a);
            clock.Paused = false;
            bool ready = pair.Prepare(A);
            clock.Reviewing = true;
            Check("review holds both tentative updates", ready && !pair.TryStep() && pair.Last(A) == a && pair.Last(B) == b);
            clock.Reviewing = false;
            Check("one joint age increment, separate signed bearings", Enumerable.Range(0, 6).All(_ => pair.TryStep()) &&
                pair.Last(A)!.History is { Age: 1, Azimuth: > 0 } && pair.Last(B)!.History is { Age: 1, Azimuth: < 0 });
            using var next = new PairClock(root, 20, scene: new TwinScene(false, false, false));
            var fresh = Prime(next);
            Check("new sessions clear both seats", next.Run != clock.Run && fresh.Last(A)!.History == null &&
                fresh.Last(B)!.History == null && fresh.Last(A)!.Request.Session != a!.Request.Session);
        }
        using (var clock = new PairClock(root, 20, scene: new Occlusion(), integrate: (seat, solver, plane, axes) =>
        {
            if (seat == B && plane.Time > .045f) throw new InvalidDataException("test second solver");
            solver.Step(plane, axes);
        }))
        {
            var pair = Prime(clock);
            var before = clock.Frame;
            Check("second solver fault rolls back both histories", pair.Prepare(A) && pair.Prepare(B) && !pair.TryStep() &&
                clock.Failure!.Contains("test second solver") && clock.Frame == before &&
                pair.Last(A)!.History?.Age == 0 && pair.Last(B)!.History?.Age == 0);
        }
        using (var clock = new PairClock(root, 20, scene: new Occlusion()))
        {
            var pair = Prime(clock);
            var q = new PairRequest(clock.Run, A, clock.Session(A), 1, 6, new(clock.Frame.A.Local, default, PairSignal.None));
            Check("duplicate reply cannot publish a partial history", pair.Prepare(A) && pair.Prepare(B) &&
                !clock.Reply(A, q, default) && !pair.TryStep() && clock.End == OpenEnd.Fault &&
                clock.Tick == 6 && pair.Last(A)!.History?.Age == 0 && pair.Last(B)!.History?.Age == 0);
        }

        bool Aligned(Trace reference, Trace run, bool swap)
        {
            bool Same(Decision x, Decision y) => Encode(x with
            {
                Request = x.Request with { Run = y.Request.Run, Session = y.Request.Session, Seat = y.Request.Seat }
            }) == Encode(y);
            return run.Frames.Select(f => swap ? f with { A = f.B, B = f.A } : f).SequenceEqual(reference.Frames) &&
                run.A.Count == reference.A.Count && run.B.Count == reference.B.Count &&
                run.A.Zip(swap ? reference.B : reference.A, Same).All(ok => ok) &&
                run.B.Zip(swap ? reference.A : reference.B, Same).All(ok => ok);
        }
        var reference = Fly(root, Trial.Both);
        Check("reverse request, reply and solver order", Aligned(reference, Fly(root, Trial.Both, reverse: true), false));
        Check("seat exchange preserves physical histories", Aligned(reference, Fly(root, Trial.Both, swap: true), true));
        Check("one-sided switch follows the exchanged aircraft",
            Aligned(Fly(root, Trial.AOnly), Fly(root, Trial.BOnly, swap: true), true));
        CheckProbes(Check, Reject);
        CheckRoles(root, Check, Reject);
        CheckDual(root, Check, Reject);
        CheckRecords(root, Check, Reject);
        return passed;
    }

    static void CheckProbes(Action<string, bool> check, Action<string, string, Action> reject)
    {
        var id = new Identity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var original = Rebuild(Trial.Off, id);
        var basis = Rebuild(Trial.Off, id, new Scene(Layout.Original));
        var mirror = Rebuild(Trial.Off, id, new Scene(Layout.Development[1]));
        check("study teacher source equals every original frame", original.Frames.SequenceEqual(basis.Frames));
        check("mirrored starts preserve seats and reflect the marker", basis.A[0].Request.Sense.Other.Azimuth ==
            -mirror.A[0].Request.Sense.Other.Azimuth && mirror.Frames[0].A.Position.X == TwinScene.Offset &&
            mirror.Frames[0].B.Position.Z == -TwinScene.Stagger);
        int n = basis.A.FindIndex(d => !d.Request.Sense.Other.Visible);
        var off = ProbeInput(basis.A, n, Probe.Off, id);
        var keep = ProbeInput(basis.A, n, Probe.Keep, id);
        var permuted = ProbeInput(basis.A, n, Probe.Permute, id);
        check("probe varies the past only", off.Request == keep.Request && permuted.Request == keep.Request &&
            off.History == null && keep.History?.Azimuth == basis.A[n - 1].Request.Sense.Other.Azimuth &&
            permuted.History?.Azimuth == basis.A[n - 2].Request.Sense.Other.Azimuth &&
            keep.Signal.Skip(1).SequenceEqual(off.Signal.Skip(1)) && keep.Signal[0] != permuted.Signal[0]);
        check("probe clears exactly at age eleven", ProbeInput(basis.A, n + 9, Probe.Clear, id).History?.Age == 10 &&
            ProbeInput(basis.A, n + 10, Probe.Clear, id).History == null &&
            ProbeInput(basis.A, n + 10, Probe.Keep, id).History?.Age == 11);
        var fit = new LandmarkFit([1, 0, 0, 0, 0], [-1, 0, 0, 0, 0]);
        var reply = new LandmarkBrain.Response(id.A.ToString("N"), n, (n + 1) * 500, new int[18], 0, new string('0', 64));
        var zero = Diagnose(off, reply, fit);
        var fed = Diagnose(keep, reply, fit);
        check("diagnostic uses actual counts and paired negative controls", fed.Outputs.Direct != fed.Outputs.Neural &&
            fed.Outputs.Neural == zero.Outputs.Neural && fed.Outputs.Random == zero.Outputs.Random &&
            fed.Outputs.Silent == zero.Outputs.Silent);
        reject("spike change ahead of signal", "precedes cause", () => SignalDelta("test", Probe.Off, A,
            [zero with { Brain = reply with { Digest = new string('1', 64) } }], [zero]));
    }

    static void CheckRecords(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var temp = Directory.CreateTempSubdirectory("flightlab-ma04-");
        try
        {
            string dir = Path.Combine(temp.FullName, "batch");
            var original = Execute(root, dir, false);
            var replay = Execute(root, dir, true);
            check("four complete worlds and independent history replay", Encode(original) == Encode(replay) &&
                replay.Runs.Length == 4 && replay.Runs.All(r => r.Steps == 7200 && r.WindowsPerSeat == 1200 &&
                    r.End == OpenEnd.Complete && r.SightA.LostTick == 570 && r.SightB.LostTick == 552 &&
                    r.SightA.Returns == 0 && r.SightB.Returns == 0) && replay.Runs[0].World == BaselineWorld);
            Effect Delta(Trial test, Seat seat) => replay.Effects.Single(e =>
                e.Test == test && e.Control == Trial.Off && e.Seat == seat);
            check("local recall precedes steering and displacement",
                Delta(Trial.AOnly, A) is { FirstRecall: 570, Encoding: 570, Pulses: 570, Action: 571, Position: 572 } &&
                Delta(Trial.BOnly, B) is { FirstRecall: 552, Encoding: 552, Pulses: 552, Action: 553, Position: 555 });
            check("continuous teacher feedback and null effects kept separately",
                Delta(Trial.BOnly, A) is { FirstRecall: null, Sense: 558, Encoding: 558, Pulses: null, Action: 559,
                    UnequalPulseWindows: 0, PeakOffsetM: > 0 and < .001f } &&
                Delta(Trial.AOnly, B) is { Sense: null, Encoding: null, Action: null, Position: null, FinalOffsetM: 0 });

            string summary = Path.Combine(dir, "summary.json");
            void Verify() => Execute(root, dir, true);
            var first = original.Runs[0];
            File.WriteAllText(summary, Encode(original with
                { Runs = [first with { Id = first.Id with { A = first.Id.B } }, ..original.Runs[1..]] }));
            reject("shared session", "identity", Verify);
            string plan = Path.Combine(dir, "plan.json");
            File.WriteAllText(plan, Contract().Replace("\"Lifetime\":20", "\"Lifetime\":21"));
            File.WriteAllText(summary, Encode(original with { PlanHash = Hash(plan) }));
            reject("changed lifetime with updated digest", "plan", Verify);
            File.WriteAllText(plan, Contract());
            File.WriteAllText(summary, Encode(original));

            // Rehash each forgery. The replay must fail on content, not on its checksum.
            var receipt = original.Runs.Single(r => r.Trial == Trial.AOnly);
            string folder = Path.Combine(dir, receipt.Trial.ToString());
            string path = Path.Combine(folder, "A.jsonl");
            var rows = File.ReadAllLines(path);
            int index = 570 / Exploration.WindowSteps;
            var lost = JsonSerializer.Deserialize<Decision>(rows[index], Json)!;
            var rebuilt = Rebuild(receipt.Trial, receipt.Id);
            void Tamper(string name, Decision altered)
            {
                rows[index] = Encode(altered);
                File.WriteAllLines(path, rows);
                var forged = receipt with { A = Hash(path) };
                reject(name, $"replay mismatch AOnly/A line {index + 1}", () => Records(folder, receipt.Trial, rebuilt, forged));
            }
            var q = lost.Request;
            Tamper("forged memory age", lost with { History = lost.History!.Value with { Age = 2 } });
            Tamper("cross-seat log", lost with { Request = q with { Seat = B } });
            Tamper("old session", lost with { Request = q with { Session = first.Id.A } });
            Tamper("wrong window", lost with { Request = q with { Window = q.Window - 1 } });
            Tamper("invented sighting", lost with
                { Request = q with { Sense = q.Sense with { Other = new(true, .5f, 0, 0) } } });
            Tamper("altered applied command", lost with { Applied = default });
            File.WriteAllLines(path, rows.Take(index));
            reject("missing window", "replay mismatch AOnly/A", () =>
                Records(folder, receipt.Trial, rebuilt, receipt with { A = Hash(path) }));
            string world = Path.Combine(folder, "world.jsonl");
            var frames = File.ReadAllLines(world);
            frames[571] = frames[570];
            File.WriteAllLines(world, frames);
            File.WriteAllText(summary, Encode(original with
                { Runs = [first, receipt with { World = Hash(world), A = Hash(path) }, ..original.Runs[2..]] }));
            reject("repeated physics step with updated manifest", "replay mismatch AOnly/world line 572", Verify);
        }
        finally { temp.Delete(recursive: true); }
    }
}
