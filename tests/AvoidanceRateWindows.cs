using FlightLab;
using System.Text.Json;

static partial class ExplorationBatch
{
    sealed record RateWindowSeries(string Flight, int Resolution, RateChoice[] Readings, RateChoice IfWaiting);

    static void RequireCommonCrops(AvoidTrace wait, AvoidTrace other, int count)
    {
        if (wait.Inputs.Count <= count || other.Inputs.Count <= count)
            throw new InvalidDataException("AF-04 short wait history");
        for (int i = 0; i < count; i++)
        {
            int tick = (i + 1) * Exploration.WindowSteps;
            if (wait.Inputs[i + 1].Request.Tick != tick || other.Inputs[i + 1].Request.Tick != tick ||
                wait.Inputs[i].Captured.Tick != tick - VisualSensor.Delay ||
                !SameExposure(wait.Inputs[i].Captured, other.Inputs[i].Captured))
                throw new InvalidDataException($"AF-04 different crops before delivery {tick} {other.Run.Name}");
        }
    }

    static RateWindowSeries RateWindows(string name, int resolution, IEnumerable<Exposure> exposures)
    {
        var history = new RateHistory(resolution);
        var policy = new RateDecision(RateRule.Quarter, true);
        var readings = new List<RateChoice>();
        int n = 0;
        foreach (var image in exposures.Take(32))
        {
            var shift = history.Add(++n * Exploration.WindowSteps, image);
            if (n < 23) continue;
            // The continuing Wait trajectory is an observer control. Only
            // the first decisive reading can become the policy's choice.
            readings.Add(new(n, shift, shift?.Compare(n, RateRule.Quarter) ?? RateState.Unavailable));
            policy.Decide(n, shift);
        }
        if (n != 32 || policy.Choice == null) throw new InvalidDataException("AF-04 incomplete wait interval");
        return new(name, resolution, readings.ToArray(), policy.Choice);
    }

    static void DiagnoseRateWindows(string root, string summaryHash, Dictionary<AvoidCase, AvoidTrace> traces)
    {
        var rows = new List<RateWindowSeries>();
        foreach (var c in BearingPlan(rate: true).Where(c => c.View == ViewMode.Full && c.Bearing == BearingMode.Wait))
        {
            var wait = traces[c];
            var rate = traces[c with { Bearing = BearingMode.Rate }];
            RequireCommonCrops(wait, rate, 23);
            RequireCommonCrops(wait, traces[c with { Bearing = BearingMode.Wait23 }], 23);
            RequireCommonCrops(wait, traces[c with { Bearing = BearingMode.Drift }], 32);
            foreach (int precision in new[] { 128, 256, 512 })
            {
                var row = RateWindows(wait.Run.Name, precision, wait.Inputs.Select(d => d.Captured));
                if (precision == 256 && row.Readings[0] != rate.Bearings![23].Rate)
                    throw new InvalidDataException($"AF-04 registered Rate mismatch {rate.Run.Name}");
                rows.Add(row);
            }
        }
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-rate-windows-{Guid.NewGuid():N}"));
        var path = Path.Combine(dir.FullName, "rate-windows.json");
        using (var stream = File.Open(path, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new { Format = RateProtocol, SummaryHash = summaryHash,
                LimitPxPerSecond = .25m, Rows = rows }, Json);
        Console.WriteLine($"AF-04 rate windows: {path}");
        Console.WriteLine($"PASS AF-04 {rows.Count} waiting histories, {rows.Sum(r => r.Readings.Length)} readings");
    }
}
