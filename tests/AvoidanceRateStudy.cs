using FlightLab;
using System.Diagnostics;
using System.Text.Json;

static partial class ExplorationBatch
{
    sealed record RateRow(string Flight, Pilot Driver, bool Conflict, decimal OffsetPx, decimal VerticalPx,
        int Resolution, RateRule Rule, bool Extend, RateChoice Decision);

    static void DiagnoseRates(string root, string summaryHash, string format,
        Dictionary<AvoidCase, AvoidTrace> traces, Dictionary<AvoidCase, SamplingWindow[]> flights)
    {
        var offsets = PhaseOffsets.Where(x => x < .5m).ToArray();
        var grid = VerticalGrid(offsets, traces, flights).ToArray();
        if (grid.Length != 2048 || grid.Any(s => s.History.Frames.Length != 32))
            throw new InvalidDataException("AF-04 incomplete rate grid");
        var rows = new List<RateRow>();
        var times = new List<object>();
        foreach (int resolution in new[] { 0, 128, 256, 512 })
        {
            var ticks = new List<long>();
            long boxes = 0;
            if (resolution != 0)
                foreach (var frame in grid[0].History.Frames) EstimateEyes(frame.Image, resolution, out _);
            foreach (var (history, windows) in grid)
            {
                var spans = new RateSpan?[10];
                if (resolution == 0)
                {
                    // The independent crop-moment reading used in the vertical audit.
                    if (windows[23 - 16].MomentPx is decimal x) spans[0] = new(x, x);
                }
                else
                {
                    var readings = new RateHistory(resolution);
                    for (int i = 0; i < 32; i++)
                    {
                        long start = Stopwatch.GetTimestamp();
                        var value = readings.Add((i + 1) * Exploration.WindowSteps, history.Frames[i].Image);
                        long cost = Stopwatch.GetTimestamp() - start;
                        if (i < 23)
                        {
                            ticks.Add(cost);
                            if (i == 22) boxes += readings.Boxes;
                        }
                        if (i >= 22) spans[i - 22] = value;
                    }
                }
                var first = windows[0];
                foreach (var rule in Enum.GetValues<RateRule>())
                foreach (bool extend in new[] { false, true })
                {
                    if (extend && (resolution == 0 || rule == RateRule.Pixels)) continue;
                    var policy = new RateDecision(rule, extend);
                    for (int n = 23; policy.Choice == null && n <= 32; n++)
                        policy.Decide(n, spans[n - 23]);
                    var decision = policy.Choice ?? throw new InvalidDataException("AF-04 rate deadline");
                    rows.Add(new(first.Flight, first.Driver, first.Conflict, history.OffsetPx, history.VerticalPx,
                        resolution, rule, extend, decision));
                }
            }
            if (resolution == 0) continue;
            ticks.Sort();
            double us = 1e6 / Stopwatch.Frequency;
            times.Add(new
            {
                Resolution = resolution, Deliveries = ticks.Count, Boxes = boxes,
                MeanUs = ticks.Average() * us, P95Us = ticks[(int)Math.Ceiling(.95 * ticks.Count) - 1] * us,
                MaxUs = ticks[^1] * us
            });
        }

        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-rates-{Guid.NewGuid():N}"));
        void Save(string name, object data)
        {
            string path = Path.Combine(dir.FullName, name + ".json");
            using var stream = File.Open(path, FileMode.CreateNew);
            JsonSerializer.Serialize(stream, data, Json);
            Console.WriteLine($"AF-04 {name}: {path}");
        }
        Save("rates", new { Format = format, SummaryHash = summaryHash, OffsetsPx = offsets, DriftLimit, Rows = rows });
        Save("elapsed", times);
        Console.WriteLine($"PASS AF-04 {format} {grid.Length} histories, {rows.Count} rate decisions");
    }
}
