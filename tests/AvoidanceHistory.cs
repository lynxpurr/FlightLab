using System.Text.Json;

static partial class ExplorationBatch
{
    // Post-hoc fixed-input diagnostic. Keep the test window and clock
    // constant, replacing older stimulation by silence after each reset.
    static void ProbeHistory(string root, AvoidIndex batch, LandmarkCandidate model, List<AvoidTrace> flights)
    {
        var rows = new List<object>();
        using var worker = new LandmarkBrain(root);
        if (worker.Profile != model.Network) throw new InvalidDataException("AF-04 history network identity");
        int[] blank = new int[18];
        int windows = 0;
        foreach (var flight in flights)
        foreach (var input in flight.Inputs.Where(d => !d.Pulses.SequenceEqual(d.Brain!.Counts)))
        {
            int n = input.Request.Window;
            var original = input.Brain!;
            foreach (int keep in new[] { 0, 1, 2, 5, 10, 20, 50, n }.Where(t => t <= n).Distinct())
            {
                LandmarkBrain.Response Replay()
                {
                    string session = Guid.NewGuid().ToString("N");
                    worker.Reset(session);
                    LandmarkBrain.Response? response = null;
                    for (int k = 0; k <= n; k++)
                    {
                        var pulses = k < n - keep ? blank : flight.Inputs[k].Pulses;
                        response = worker.Step(session, k, pulses);
                        response.Check(session, k);
                        windows++;
                    }
                    return response! with { Session = "" };
                }
                var first = Replay();
                var repeat = Replay();
                if (Encode(first) != Encode(repeat) || keep == n && Encode(first) != Encode(original with { Session = "" }))
                    throw new InvalidDataException("AF-04 history repeat or reference mismatch");
                rows.Add(new { flight.Run.Name, Window = n, Keep = keep, input.Pulses, first.Counts,
                    first.Spikes, first.Digest, Lateral = model.CountReadout.FromCounts(first.Counts) });
                Console.WriteLine($"AF-04 {flight.Run.Name} window {n} keep {keep}: " +
                    $"counts match pulses {first.Counts.SequenceEqual(input.Pulses)}, match recorded {first.Counts.SequenceEqual(original.Counts)}");
            }
        }
        worker.Close();
        var folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-history-{Guid.NewGuid():N}"));
        var file = Path.Combine(folder.FullName, "history.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Format = "FLY-003/af-04-history-v1", batch.PlanHash, batch.PairsHash, FrozenCandidate, model.Network,
            Selection = "all mismatched count windows", Padding = "silent prefix", Repeats = 2, Windows = windows, Rows = rows
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        Console.WriteLine($"PASS AF-04 history: {windows} neural windows, {file}");
    }
}
