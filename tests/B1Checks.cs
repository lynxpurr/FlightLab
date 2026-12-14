using FlightLab;
using System.Text.Json;
using System.Text.Json.Nodes;

// These checks use saved evidence only. They do not need a Python environment or launch a solver.
static class B1Checks
{
    static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidDataException(label);
        Console.WriteLine("PASS " + label);
    }

    static void Reject(Action test, string label)
    {
        try { test(); }
        catch (InvalidDataException) { Console.WriteLine("PASS rejected " + label); return; }
        throw new InvalidDataException("Accepted " + label);
    }

    public static void Run(string dir)
    {
        TrainedBatch.Verify(dir);
        var profile = new B1Profile(dir);
        var zero = new int[18];
        Require(profile.Decode(zero).All(x => x == 0), "silence preserves zero bias");
        Require(profile.Decode(Enumerable.Repeat(3, 18).ToArray()).All(x => x == 0), "balanced counts cancel");
        Reject(() => profile.Decode(new int[17]), "missing count");
        Reject(() => profile.Decode(Enumerable.Repeat(24, 18).ToArray()), "out of window count");
        for (int pair = 0; pair < 9; pair++)
        {
            int[] input = new int[18];
            input[2 * pair] = 1;
            var pos = profile.Decode(input);
            input[2 * pair] = 0;
            input[2 * pair + 1] = 1;
            var neg = profile.Decode(input);
            bool vertical = pair is 0 or 1 or 3 or 5 or 8;
            Require(pos.SequenceEqual(neg.Select(v => -v)) && pos.Any(v => v != 0) &&
                (vertical ? pos[1] == 0 && pos[2] == 0 : pos[0] == 0 && pos[3] == 0), $"pair {pair} sign and axes");
        }

        var packet = File.ReadLines(Path.Combine(dir, "wire.jsonl"))
            .Select(line => JsonNode.Parse(JsonSerializer.Deserialize<BrainExchange>(line, LevelLog.Json)!.Reply)!)
            .First(p => p["type"]!.GetValue<string>() == "action" && p["u"]!.Deserialize<double[]>()!.Any(v => v != 0));
        int seq = packet["seq"]!.GetValue<int>();
        double[] u = packet["u"]!.Deserialize<double[]>()!;
        void Check(JsonNode msg) => profile.Verify(msg.ToJsonString(), seq, u, out _);
        Check(packet);
        var tampered = packet.DeepClone();
        tampered["raw"]![0] = tampered["raw"]![0]!.GetValue<double>() + .01;
        Reject(() => Check(tampered), "injected action");
        tampered = packet.DeepClone();
        tampered["counts"] = JsonSerializer.SerializeToNode(zero);
        Reject(() => Check(tampered), "nonzero output with muted counts");
        tampered = packet.DeepClone();
        tampered["brain_tick"] = seq * 500;
        Reject(() => Check(tampered), "stale neural tick");
        tampered = packet.DeepClone();
        tampered["rates"]![0] = 20;
        tampered["rates"]![1] = 20;
        Reject(() => Check(tampered), "opposite simultaneous stimuli");

        var suite = LevelSuite.Parse(File.ReadAllBytes(Path.Combine(dir, "suite.json")));
        var c = suite.Cases.Single(x => x.Id == "mixed1");
        var plane = suite.Start(c);
        var reference = new ZeroFlight(plane);
        for (int k = 0; k < suite.Duration; k++)
        {
            plane.Wind = new(c.WindAt(k), 0, 0);
            plane.Advance(default);
            reference.Commit(k + 1, c.WindAt(k));
            if (reference.Position != plane.Pos) throw new InvalidDataException("Z wind mismatch at " + k);
        }
        Require(reference.Tick == suite.Duration, "Z reference shares both wind changes");
    }
}
