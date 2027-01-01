using FlightLab;
using System.Text.Json.Nodes;

static partial class FlightStudy
{
    // Mutations only touch a copy. Exercise semantic checks independently of the outer file hashes.
    static void CheckAttributionRejections(Setup setup, string dir)
    {
        static void Reject(string label, Action action)
        {
            try { action(); }
            catch (InvalidDataException)
            {
                Console.WriteLine("PASS rejected " + label);
                return;
            }
            throw new InvalidDataException("Accepted " + label);
        }

        string schedule = File.ReadAllText(Path.Combine(dir, "schedule.json"));
        void Change(string label, Action<JsonNode> edit)
        {
            var node = JsonNode.Parse(schedule)!;
            edit(node);
            Reject(label, () => CheckSchedule(setup.Schedule, node.ToJsonString()));
        }
        CheckSchedule(setup.Schedule, JsonNode.Parse(schedule)!.ToJsonString());
        Change("replaced model", n => n["Identity"]!["Models"]!["direct"] = "other");
        Change("replaced graph", n => n["Identity"]!["Targets"]!["95201"] = setup.Models["95202"].Targets);
        Change("lost directed pair", n => n["Identity"]!["DirectedPairs"]![0]![1] = 0);
        Change("wrong readout", n => n["Arms"]![0]!["Readout"] = "refit");
        var items = Trials(setup.Suite).Select(t => (t.Case.Id, t.Seed, true)).ToList();
        Reject("duplicate trial", () => LevelTally.Count(setup.Suite, items.Append(items[0])));
        Reject("missing trial", () => LevelTally.Count(setup.Suite, items.Skip(1)));

        var arm = setup.Schedule.Arms.First(a => a.Tag == "direct" && a.Readout == "frozen-B1");
        var (c, seed, key) = Trials(setup.Suite).First(t => t.Case.Id == "high");
        string original = Path.Combine(dir, arm.Key, key);
        var temp = Directory.CreateTempSubdirectory("flightlab-attribution-");
        try
        {
            foreach (var name in new[] { "state.csv", "signals.jsonl", "windows.jsonl" })
                File.Copy(Path.Combine(original, name), Path.Combine(temp.FullName, name));
            void Replay() => ScoreTrial(temp.FullName, setup, arm, c, seed, key);
            Replay();
            var signal = Path.Combine(temp.FullName, "signals.jsonl");
            var signals = File.ReadAllLines(signal);
            File.WriteAllLines(signal, signals.Skip(1));
            Reject("missing count window", Replay);
            var head = JsonNode.Parse(signals[0])!;
            head["Input"]![0] = 999;
            File.WriteAllLines(signal, signals.Skip(1).Prepend(head.ToJsonString()));
            Reject("changed pulses", Replay);
            File.WriteAllLines(signal, signals);
            var windows = Path.Combine(temp.FullName, "windows.jsonl");
            var lines = File.ReadAllLines(windows);
            File.WriteAllLines(windows, lines.Skip(1));
            Reject("missing flight window", Replay);
            var first = JsonNode.Parse(lines[0])!;
            first["Raw"]![0] = 999;
            File.WriteAllLines(windows, lines.Skip(1).Prepend(first.ToJsonString()));
            Reject("substituted readout action", Replay);
        }
        finally { temp.Delete(true); }
    }
}
