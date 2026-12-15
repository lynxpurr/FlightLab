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

    sealed record RatePhase(decimal OffsetPx, decimal VerticalPx, RateWindowSeries Series);

    // Observer evidence for mirror checks. Keep the exact rendered coordinates
    // separate from the images passed into RateWindows.
    sealed record RateRasterFrame(Exposure Image, double LeftX, double RightX, double Y, double Radius);
    sealed record RateRaster(string Flight, decimal OffsetPx, decimal VerticalPx, RateRasterFrame[] Frames);

    static RateRaster RasterEvidence(AvoidCase c, AvoidTrace wait, PhaseHistory sample)
    {
        var frames = sample.Frames.Select(f =>
        {
            var p = CameraTarget(wait.World[f.Image.Tick]);
            double scale = VisualSensor.Focal / (double)-p.Z;
            double y = VisualSensor.Height * .5 - p.Y * scale + (double)sample.VerticalPx;
            return new RateRasterFrame(f.Image, f.LeftX, f.RightX, y, c.Layout.Radius * scale);
        });
        return new(c.Name(), sample.OffsetPx, sample.VerticalPx, frames.ToArray());
    }

    static IEnumerable<RatePhase> RateGrid(Dictionary<AvoidCase, AvoidTrace> traces,
        Dictionary<(string Flight, int Resolution), RateWindowSeries> controls, List<RateRaster> rasters)
    {
        var offsets = PhaseOffsets.Where(x => x < .5m).ToArray();
        foreach (var c in BearingPlan(rate: true).Where(c => c.View == ViewMode.Full && c.Bearing == BearingMode.Wait))
        foreach (decimal dy in offsets)
        foreach (decimal dx in offsets)
        {
            var sample = SamplePhase(c, traces[c], dx, dy);
            rasters.Add(RasterEvidence(c, traces[c], sample));
            RateWindowSeries? previous = null;
            foreach (int resolution in new[] { 128, 256, 512 })
            {
                var series = RateWindows(c.Name(), resolution, sample.Frames.Select(f => f.Image));
                if (dx == 0 && dy == 0 && !series.Readings.SequenceEqual(controls[(c.Name(), resolution)].Readings))
                    throw new InvalidDataException($"AF-04 grid origin {c.Name()}");
                if (previous != null)
                    foreach (var (a, b) in previous.Readings.Zip(series.Readings))
                        if (a.Shift is RateSpan s ? b.Shift is not RateSpan t || s.Low > t.Low || s.High < t.High
                            : b.Shift != null)
                            throw new InvalidDataException($"AF-04 rate grid refinement {c.Name()} {dx} {dy}");
                yield return new(dx, dy, series);
                previous = series;
            }
        }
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
        var gridPath = Path.Combine(dir.FullName, "rate-grid.json");
        var rasters = new List<RateRaster>();
        var controls = rows.ToDictionary(r => (r.Flight, r.Resolution));
        var grid = RateGrid(traces, controls, rasters).ToArray();
        if (rasters.Count != 2048 || grid.Length != 6144)
            throw new InvalidDataException("AF-04 incomplete rate grid");
        using (var stream = File.Open(gridPath, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new { Format = RateProtocol, SummaryHash = summaryHash,
                LimitPxPerSecond = .25m, Grid = grid }, Json);
        var crops = Path.Combine(dir.FullName, "rate-crops.json");
        using (var stream = File.Open(crops, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new { Format = RateProtocol, SummaryHash = summaryHash,
                GridHash = Hash(gridPath), Rasters = rasters }, Json);
        Console.WriteLine($"AF-04 rate crops: {crops}");
        Console.WriteLine($"AF-04 rate grid: {gridPath}");
        Console.WriteLine($"AF-04 rate windows: {path}");
        Console.WriteLine($"PASS AF-04 {rows.Count} waiting histories, {rows.Sum(r => r.Readings.Length)} readings");
    }
}
