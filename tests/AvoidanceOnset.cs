using FlightLab;
using static FlightLab.LandmarkControl;

static partial class ExplorationBatch
{
    enum OnsetProbe { Reference, Direction, Motion }

    sealed record OnsetRow(int Decision, int FirstStep, int LastStep, int[] Pulses,
        LandmarkBrain.Response Response, double AssistYaw, Controls Recorded, Controls Neural, Controls Direct);

    sealed record OnsetResult(string Flight, OnsetProbe Probe, int Windows, int ChangedInputs,
        int ChangedCommands, int ChangedWithoutInput, int DirectDifferences,
        int? FirstInput, int? FirstChangedStep, int? FirstTurnStep, int? LastChangedStep);

    // The caller resets the network for each complete pass. Use only the archived
    // self-sense and correction, including after a command would change the path.
    static OnsetResult OnsetPass(AvoidTrace trace, OnsetProbe probe, LandmarkFit fit,
        Func<int, int[], LandmarkBrain.Response> step, Action<OnsetRow> save)
    {
        int? firstInput = null, firstChanged = null, firstTurn = null, lastChanged = null;
        int inputs = 0, commands = 0, delayed = 0, differences = 0;
        foreach (var d in trace.Inputs)
        {
            int n = d.Request.Window, tick = d.Request.Tick;
            var original = d.Brain ?? throw new InvalidDataException("AF-04 onset needs neural records");
            var pulses = d.Pulses.ToArray();
            if (probe == OnsetProbe.Direction) Array.Clear(pulses, 0, 2);
            if (probe == OnsetProbe.Motion) Array.Clear(pulses, 2, 2);
            bool changed = !pulses.SequenceEqual(d.Pulses);
            if (changed)
            {
                inputs++;
                firstInput ??= tick;
            }
            var response = step(n, pulses);
            double correction = trace.Headings?[n].Correction ?? 0;
            Controls Read(int[] counts)
            {
                var lateral = fit.FromCounts(counts);
                return Combine(d.Request.Sense, lateral with { Yaw = lateral.Yaw + correction }).Applied;
            }
            var neural = Read(response.Counts);
            var direct = Read(pulses);
            // Until the first altered stimulus all internal evidence must match,
            // including the no-op case in which the selected pair is always zero.
            if (firstInput == null && (Encode(response with { Session = original.Session }) != Encode(original)
                || neural != d.Applied))
                throw new InvalidDataException($"AF-04 onset reference mismatch {trace.Run.Name} at {tick}");
            if (direct != neural) differences++;
            if (neural.Roll != 0 || neural.Yaw != 0) firstTurn ??= tick + 1;
            int last = Math.Min(tick + Exploration.WindowSteps, trace.Run.Steps);
            if (neural != d.Applied)
            {
                commands++;
                if (!changed) delayed++;
                firstChanged ??= tick + 1;
                lastChanged = last;
            }
            save(new(tick, tick + 1, last, pulses, response, correction, d.Applied, neural, direct));
        }
        return new(trace.Run.Name, probe, trace.Inputs.Count, inputs, commands, delayed, differences,
            firstInput, firstChanged, firstTurn, lastChanged);
    }

    static void DiagnoseOnset(string root, AvoidIndex batch, LandmarkCandidate model,
        Dictionary<AvoidCase, AvoidTrace> flights)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-onset-{Guid.NewGuid():N}"));
        Console.WriteLine($"AF-04 onset diagnostics: {folder.FullName}");
        var dataFile = Path.Combine(folder.FullName, "windows.jsonl");
        var results = new List<OnsetResult>();
        using var worker = new LandmarkBrain(root);
        if (worker.Profile != model.Network) throw new InvalidDataException("AF-04 onset network identity");
        using (var writer = new StreamWriter(File.Open(dataFile, FileMode.CreateNew)) { NewLine = "\n" })
        {
            foreach (var c in RoutePlan().Where(c => c.Driver == Pilot.Neural && c.View == ViewMode.Full))
            {
                var trace = flights[c];
                foreach (var probe in Enum.GetValues<OnsetProbe>())
                {
                    string session = Guid.NewGuid().ToString("N");
                    worker.Reset(session);
                    var result = OnsetPass(trace, probe, model.CountReadout,
                        (n, pulses) => worker.Step(session, n, pulses),
                        row => writer.WriteLine(Encode(new { Flight = trace.Run.Name, Probe = probe, Row = row })));
                    results.Add(result);
                    Console.WriteLine(Encode(result));
                }
            }
        }
        worker.Close();
        int windows = results.Sum(x => x.Windows);
        var file = Path.Combine(folder.FullName, "onset.json");
        File.WriteAllText(file, Encode(new
        {
            Format = "FLY-003/af-04-onset-v3", batch.PlanHash, batch.PairsHash, batch.RoutesHash,
            FrozenCandidate, model.Network, WindowsHash = Hash(dataFile), NeuralWindows = windows,
            Method = "Fixed Full history and logged yaw correction, reset per pass, no integration",
            Flights = flights.Values.Select(t => t.Run), Results = results
        }));
        Console.WriteLine($"PASS AF-04 onset: {flights.Count} histories, {windows} neural windows, {file}");
    }
}
