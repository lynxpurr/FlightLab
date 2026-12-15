using FlightLab;
using System.Text.Json;

static partial class ExplorationBatch
{
    // Observer only. Keep the threshold comparison separate from the actual
    // decision, which exists at just one delivery per flight.
    sealed record DriftReading(decimal SignedPx, decimal SignedPxPerSecond)
    {
        public decimal AbsolutePx => Math.Abs(SignedPx);
        public decimal MarginPx => AbsolutePx - DriftLimit;
        public bool Above => MarginPx > 0;
    }

    sealed record SamplingWindow(string Flight, Pilot Driver, bool Conflict, int Window,
        int ExposureStep, int DeliveryStep, decimal DeliverySeconds, decimal IntervalSeconds,
        DriftReading Delivered, DriftReading Projected, bool? DriftSuppressed, bool? EarlySuppressed)
    {
        public decimal BiasPx => Delivered.SignedPx - Projected.SignedPx;
    }

    static SamplingWindow[] ObservationTimes(AvoidCase c, AvoidTrace trace, AvoidTrace? early)
    {
        var shifts = CheckedDrift(c, trace, early);
        return shifts.Select((shift, i) =>
        {
            int n = i + 16, tick = n * Exploration.WindowSteps;
            decimal interval = (n - 8) * Exploration.WindowSteps / 120m;
            DriftReading Read(decimal px) => new(px, px / interval);
            return new SamplingWindow(c.Name(), c.Driver, Conflict(c.Layout), n, tick - VisualSensor.Delay,
                tick, tick / 120m, interval, Read(shift), Read((decimal)ProjectedShift(trace, n)),
                n == 32 ? trace.Bearings![n].Suppressed : null,
                n == 23 ? early?.Bearings![n].Suppressed : null);
        }).ToArray();
    }

    static object[] SummarizeTimes(IEnumerable<SamplingWindow> rows) =>
        rows.GroupBy(r => new { r.Driver, r.Window, r.Conflict }).Select(group =>
        {
            object Range(IEnumerable<DriftReading> values) => new
            {
                MinPx = values.Min(r => r.AbsolutePx), MaxPx = values.Max(r => r.AbsolutePx),
                MinPxPerSecond = values.Min(r => Math.Abs(r.SignedPxPerSecond)),
                MaxPxPerSecond = values.Max(r => Math.Abs(r.SignedPxPerSecond)),
                ConflictBlocked = values.Count(r => group.Key.Conflict && r.Above),
                ClearOpened = values.Count(r => !group.Key.Conflict && !r.Above)
            };
            return new
            {
                group.Key.Driver, group.Key.Window, group.Key.Conflict, Directions = group.Count(),
                Delivered = Range(group.Select(r => r.Delivered)), Projected = Range(group.Select(r => r.Projected)),
                MinBiasPx = group.Min(r => r.BiasPx), MaxBiasPx = group.Max(r => r.BiasPx)
            };
        }).ToArray();

    static void DiagnoseSampling(string root, AvoidIndex batch, Dictionary<AvoidCase, AvoidTrace> traces)
    {
        bool timing = batch.Format == TimingProtocol;
        var windows = new List<SamplingWindow>();
        foreach (var c in BearingPlan(timing).Where(c => c.View == ViewMode.Full && c.Bearing == BearingMode.Drift))
        {
            var early = timing ? traces[c with { Bearing = BearingMode.Early }] : null;
            windows.AddRange(ObservationTimes(c, traces[c], early));
        }
        var report = new
        {
            batch.Format, batch.PlanHash, batch.PairsHash, batch.RoutesHash, DriftLimit,
            Windows = windows, Groups = SummarizeTimes(windows)
        };
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-sampling-{Guid.NewGuid():N}"));
        var path = Path.Combine(dir.FullName, "sampling.json");
        using (var stream = File.Open(path, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, report, Json);
        Console.WriteLine($"AF-04 sampling: {path}");
        Console.WriteLine($"PASS AF-04 {batch.Format} {windows.Count} Drift windows, {report.Groups.Length} groups");
    }
}
