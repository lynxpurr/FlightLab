using FlightLab;
using System.Numerics;
using System.Text.Json;
using static ExplorationBatch;

static partial class EncounterBatch
{
    public static int Checks(string root)
    {
        int passed = 0;
        void Check(string test, bool ok)
        {
            if (!ok) throw new InvalidDataException($"MA-02 failed: {test}");
            Console.WriteLine($"PASS MA-02 {test}");
            passed++;
        }
        void Reject(string name, string expected, Action run)
        {
            try { run(); }
            catch (InvalidDataException ex) when (ex.Message.Contains(expected))
            {
                Check(name, true);
                return;
            }
            throw new InvalidDataException($"MA-02 accepted {name}");
        }
        var scene = new EncounterScene(15, false);
        var a = PairPose.Capture(scene.Start(scene.Pilot));
        var b = PairPose.Capture(scene.Start(scene.Npc));
        var sense = scene.Observe(scene.Pilot, a, b);
        var marker = EncounterScene.View(sense);
        Check("original spire projection and no range", marker == new LandmarkScene(b.Position, null).See(scene.Start(scene.Pilot))
            && marker.Spire.Visible && marker.Arch == default && sense.Other.Range == 0 &&
            scene.Observe(scene.Npc, b, a).Other.Range > 0);
        var side = b with { Position = a.Position + scene.Start(scene.Pilot).Right * 80 };
        Check("side outside AF-02 but inside MA-01", PairClock.Observe(a, side, default).Other.Visible &&
            scene.Observe(scene.Pilot, a, side).Other == default);
        var masked = scene with { Masked = true };
        Check("hidden state and script labels cannot reach observation",
            masked.Observe(scene.Pilot, a, b) == scene.Observe(scene.Pilot, a, side) &&
            sense == scene.Observe(scene.Pilot, a, b with { Velocity = Vector3.One, Applied = new(1, 1, 1, 1, true) }));
        Reject("range leakage", "sensory", () => EncounterScene.View(sense with { Other = sense.Other with { Range = 10 } }));
        Reject("unexpected message", "sensory", () => EncounterScene.View(sense with { Received = PairSignal.Invite }));
        var neural = new Trial(15, Driver.Neural, Mode.Live);
        var req = new PairRequest(Guid.NewGuid(), scene.Pilot, Guid.NewGuid(), 0, 0, sense);
        Reject("no neural fallback", "Missing MA-02 window", () => Decide(neural, req, null, null, null));
        var stale = new LandmarkBrain.Response(Guid.NewGuid().ToString("N"), 0, 500, new int[18], 0, new string('0', 64));
        var wrong = new Command(req, marker, null, null, stale, default, "Neural", "Neural", default);
        Reject("stale neural session", "Invalid AF-02 response", () => Decide(neural, req, null, null, Encode(wrong)));

        string dir = Directory.CreateTempSubdirectory("flightlab-ma02-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "candidate.json"), "{}");
            Reject("modified AF-02 readout", "frozen", () => BaselineForPair(root, dir, null));
            File.Delete(Path.Combine(dir, "candidate.json"));
            string batch = Path.Combine(dir, "records");
            var fresh = Execute(root, batch, null, false);
            Check("mirrored teacher, unperturbed replay and paired interventions",
                fresh.Runs.Length == 14 && Encode(Execute(root, batch, null, true)) == Encode(fresh) &&
                fresh.Comparisons.All(r => r.Presence.Action == 1 && r.FromPilot.Peer.Action > PulseWindow * 6 + 1));
            Check("no new decisions for scripted aircraft", fresh.Runs.All(r =>
                r.PilotWindows == (r.Case.Script() == r.Case.Scene().Pilot ? 0 : Steps / Exploration.WindowSteps) &&
                r.NpcWindows == (r.Case.Script() == r.Case.Scene().Npc ? 0 : Steps / Exploration.WindowSteps)));
            Reject("recompute needs private model", "needs AF-02", () => Execute(root, batch, null, true, true));
            var first = fresh.Runs[0];
            string manifest = Path.Combine(batch, "summary.json");
            void Replace(Receipt receipt) => File.WriteAllText(manifest, Encode(fresh with { Runs = [receipt, .. fresh.Runs[1..]] }));
            Replace(first with { Id = first.Id with { A = first.Id.B } });
            Reject("duplicate seat session", "identity", () => Execute(root, batch, null, true));
            string log = Path.Combine(batch, first.Case.Name() + ".jsonl");
            var lines = File.ReadAllLines(log);
            var cmd = JsonSerializer.Deserialize<Command>(lines[1], Json)!;
            void Rewrite(string name, string[] altered)
            {
                File.WriteAllLines(log, altered);
                Replace(first with { Hash = Hash(log) });
                Reject(name, "replay mismatch", () => Execute(root, batch, null, true));
            }
            Rewrite("changed marker after rehash", [lines[0], Encode(cmd with { Marker = marker }), .. lines[2..]]);
            Rewrite("forged authority after rehash", [lines[0], Encode(cmd with { RollSource = "Neural" }), .. lines[2..]]);
            Rewrite("absent NPC after rehash", [lines[0], lines[1], .. lines[3..]]);
            Rewrite("swapped control windows after rehash", [lines[0], lines[2], lines[1], .. lines[3..]]);
        }
        finally { Directory.Delete(dir, true); }
        return passed;
    }
}
