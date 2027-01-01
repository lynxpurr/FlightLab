using FlightLab;
using System.Text.Json;
using System.Text.Json.Nodes;

static class FullChecks
{
    // A real reset must discard neural state, delayed spikes and the stimulus random stream.
    public static void Run(string root)
    {
        var suite = LevelSuite.Load(root);
        var obs = suite.Observe(suite.Start(suite.Cases.Single(c => c.Id == "high")));
        var protocol = BrainProtocol.Active(600).Protocol;
        string reply = "";
        using var worker = new FlyBrainClient(root, "full-600", "", new(), x => reply = x.Reply, CancellationToken.None);
        string[] Sample(string episode, int seed)
        {
            worker.Reset(episode, seed);
            var samples = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                var window = worker.Decide(obs, i, 6 * i);
                if (window.BrainSteps != 500 || worker.Latest == null) throw new InvalidDataException("No CPU data");
                samples.Add(JsonSerializer.Serialize(worker.Latest));
            }
            return samples.ToArray();
        }
        var one = Sample("one", suite.Seeds[0]);
        var other = Sample("two", suite.Seeds[1]);
        var repeat = Sample("three", suite.Seeds[0]);
        if (!one.SequenceEqual(repeat) || one.SequenceEqual(other)) throw new InvalidDataException("CPU episode isolation");
        var axes = BrainProtocol.Action(reply, "three", 19, 114);
        void Reject(string name, Action<JsonNode> change)
        {
            var altered = JsonNode.Parse(reply)!;
            change(altered);
            try
            {
                protocol.Readout(altered.ToJsonString(), 19, obs.Values(), axes);
            }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException($"Accepted incorrect {name}");
        }
        Reject("time", x => x["brain_tick"] = 9999);
        Reject("counts", x => x["counts"]![0] = 23 - x["counts"]![0]!.GetValue<int>());
        Reject("rates", x => x["rates"]![0] = 10);
        Reject("activity", x => x["active"] = -1);
        Reject("digest", x => x["spikes_sha256"] = "bad");
        worker.Close();
        Console.WriteLine("PASS CPU reset, replay, seed separation and invalid neural telemetry checks");
    }
}
