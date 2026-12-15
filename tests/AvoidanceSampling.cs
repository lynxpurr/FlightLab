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

    sealed record SamplingWindow(string Flight, string Layout, int Heading, Pilot Driver, bool Conflict, int Window,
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
            return new SamplingWindow(c.Name(), c.Layout.Name, c.Heading, c.Driver, Conflict(c.Layout), n, tick - VisualSensor.Delay,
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

    static void DiagnoseSampling(string root, string summaryHash, AvoidIndex batch,
        Dictionary<AvoidCase, AvoidTrace> traces, string mode, TimeSpan replay)
    {
        bool timing = batch.Format == TimingProtocol;
        var flights = BearingPlan(timing).Where(c => c.View == ViewMode.Full && c.Bearing == BearingMode.Drift)
            .ToDictionary(c => c, c => ObservationTimes(c, traces[c],
                timing ? traces[c with { Bearing = BearingMode.Early }] : null));
        if (mode == "rates")
        {
            DiagnoseRates(root, summaryHash, batch.Format, traces, flights);
            return;
        }
        if (mode == "precision")
        {
            DiagnosePrecision(root, summaryHash, batch.Format, traces, flights, replay);
            return;
        }
        if (mode == "vertical")
        {
            DiagnoseVertical(root, summaryHash, batch.Format, traces, flights);
            return;
        }
        var windows = flights.Values.SelectMany(rows => rows).ToArray();
        int zeroEyeChecks = 0;
        var phases = new List<PhaseWindow>();
        var spots = new List<SpotWindow>();
        // Complete the byte check on every flight before perturbing any image.
        foreach (decimal offset in PhaseOffsets)
        foreach (var (c, rows) in flights)
        {
            var history = SamplePhase(c, traces[c], offset);
            if (offset == 0) zeroEyeChecks += 2 * history.Frames.Length;
            phases.AddRange(PhaseWindows(rows, history));
            // Omit the duplicate half-pixel endpoint from the symmetry study.
            if (offset < .5m) spots.AddRange(SpotWindows(rows, history));
        }
        var report = new
        {
            batch.Format, batch.PlanHash, batch.PairsHash, batch.RoutesHash, DriftLimit,
            SummaryHash = summaryHash, Windows = windows, Groups = SummarizeTimes(windows),
            ZeroEyeChecks = zeroEyeChecks, PhaseOffsets, Phases = phases, PhaseGroups = SummarizePhases(phases),
            GridGroups = SummarizePhases(phases, pool: true)
        };
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-sampling-{Guid.NewGuid():N}"));
        var path = Path.Combine(dir.FullName, "sampling.json");
        using (var stream = File.Open(path, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, report, Json);
        var spotPath = Path.Combine(dir.FullName, "symmetry.json");
        using (var stream = File.Open(spotPath, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new
            {
                batch.Format, SummaryHash = summaryHash, DriftLimit, Windows = spots,
                OriginalGroups = SpotGroups(spots.Where(r => r.OffsetPx == 0)), GridGroups = SpotGroups(spots)
            }, Json);
        Console.WriteLine($"AF-04 symmetry: {spotPath}");
        Console.WriteLine($"AF-04 sampling: {path}");
        Console.WriteLine($"PASS AF-04 {batch.Format} {windows.Length} Drift windows, " +
            $"{zeroEyeChecks} zero-offset eyes, {phases.Count} phase windows, {spots.Count} symmetry windows");
    }
}
