using FlightLab;
using System.Text.Json;

static partial class ExplorationBatch
{
    // Counts are cumulative through delivery. The first four categories
    // partition the eye frames. The remaining image properties may overlap.
    struct EyeSupport
    {
        public int Direct, ColumnCentre, Fallback, Missing;
        public int SingleColumn, OneRow, UnequalRows, Taller, Saturated, Border, Clipped;

        public (decimal Moment, decimal WithFallback)? Read(EyeImage? eye)
        {
            if (eye == null)
            {
                Missing++;
                return null;
            }
            decimal moment = PixelCentre(eye);
            if (eye.Width == 1) SingleColumn++;
            if (eye.Height == 1) OneRow++;
            else if (eye.Height > 2) Taller++;
            else if (!eye.Gray.AsSpan(0, eye.Width).SequenceEqual(eye.Gray.AsSpan(eye.Width))) UnequalRows++;
            if (eye.Gray.Contains((byte)255)) Saturated++;
            if (eye.X == 0 || eye.Y == 0 || eye.X + eye.Width == VisualSensor.Width ||
                eye.Y + eye.Height == VisualSensor.Height) Border++;
            if (SymmetricSpot.Estimate(eye) is not double x)
            {
                Fallback++;
                return (moment, moment);
            }
            if (eye.Width == 1) ColumnCentre++;
            else Direct++;
            return (moment, (decimal)x);
        }
    }

    sealed record VerticalWindow(string Flight, Pilot Driver, bool Conflict, int Window, decimal OffsetPx,
        decimal VerticalPx, EyeSupport Eyes, decimal ProjectedPx, decimal? MomentPx, decimal? WithFallbackPx)
    {
        // Original 0.40 probe allows a marked column centre, never a
        // substitution for asymmetry or a missing eye.
        public decimal? SymmetryPx => Eyes.Fallback == 0 ? WithFallbackPx : null;
        public decimal? MomentBiasPx => MomentPx - ProjectedPx;
        public decimal? BiasPx => WithFallbackPx - ProjectedPx;
    }

    static IEnumerable<VerticalWindow> VerticalWindows(SamplingWindow[] windows, PhaseHistory history)
    {
        var eyes = new EyeSupport();
        var moments = new List<decimal>();
        var mixed = new List<decimal>();
        for (int i = 0; i < history.Frames.Length; i++)
        {
            var frame = history.Frames[i];
            if (frame.Image.Tick != i * VisualSensor.Period)
                throw new InvalidDataException("AF-04 vertical exposure clock");
            var left = eyes.Read(frame.Image.Left);
            var right = eyes.Read(frame.Image.Right);
            eyes.Clipped += frame.ClippedEyes;
            if (eyes.Missing == 0 && left is { } l && right is { } r)
            {
                moments.Add((l.Moment + r.Moment) / 2);
                mixed.Add((l.WithFallback + r.WithFallback) / 2);
            }
            if (i < 15) continue;
            var w = windows[i - 15];
            if (w.ExposureStep != frame.Image.Tick || w.DeliveryStep != frame.Image.Tick + VisualSensor.Delay)
                throw new InvalidDataException("AF-04 vertical delivery clock");
            yield return new(w.Flight, w.Driver, w.Conflict, w.Window, history.OffsetPx, history.VerticalPx,
                eyes, w.Projected.SignedPx, eyes.Missing == 0 ? WindowShift(moments) : null,
                eyes.Missing == 0 ? WindowShift(mixed) : null);
        }
    }

    static object[] VerticalGroups(IEnumerable<VerticalWindow> rows) =>
        rows.GroupBy(r => new { r.Driver, r.Window, r.Conflict, r.VerticalPx }).Select(g => new
        {
            g.Key.Driver, g.Key.Window, g.Key.Conflict, g.Key.VerticalPx, Samples = g.Count(),
            DirectOnly = g.Count(r => r.SymmetryPx != null && r.Eyes.ColumnCentre == 0),
            WithColumn = g.Count(r => r.SymmetryPx != null && r.Eyes.ColumnCentre > 0),
            WithFallback = g.Count(r => r.WithFallbackPx != null && r.Eyes.Fallback > 0),
            Unavailable = g.Count(r => r.WithFallbackPx == null),
            WorstSymmetryBiasPx = g.Max(r => Magnitude(r.SymmetryPx - r.ProjectedPx)),
            WorstMomentBiasPx = g.Max(r => Magnitude(r.MomentBiasPx)),
            WorstBiasPx = g.Max(r => Magnitude(r.BiasPx)),
            Worse = g.Count(r => Magnitude(r.BiasPx) > Magnitude(r.MomentBiasPx)),
            MinPx = g.Min(r => Magnitude(r.WithFallbackPx)), MaxPx = g.Max(r => Magnitude(r.WithFallbackPx)),
            ConflictBlocked = g.Count(r => r.Conflict && Magnitude(r.WithFallbackPx) > DriftLimit),
            ClearOpened = g.Count(r => !r.Conflict && Magnitude(r.WithFallbackPx) <= DriftLimit)
        }).ToArray();

    sealed record VerticalSample(PhaseHistory History, VerticalWindow[] Rows);

    static IEnumerable<VerticalSample> VerticalGrid(decimal[] offsets, Dictionary<AvoidCase, AvoidTrace> traces,
        Dictionary<AvoidCase, SamplingWindow[]> flights)
    {
        // Both grids are half-open. Run the entire horizontal control first.
        foreach (decimal dy in offsets)
        foreach (decimal dx in offsets)
        foreach (var (c, times) in flights)
        {
            var history = SamplePhase(c, traces[c], dx, dy);
            var rows = VerticalWindows(times, history).ToArray();
            if (dy == 0)
            {
                var phases = PhaseWindows(times, history);
                var spots = SpotWindows(times, history);
                if (!rows.Select(r => r.MomentPx).SequenceEqual(phases.Select(r => r.Synthetic?.SignedPx)) ||
                    !rows.Select(r => r.SymmetryPx).SequenceEqual(spots.Select(r => r.SignedPx)))
                    throw new InvalidDataException($"AF-04 vertical control mismatch {c.Name()} {dx}");
            }
            yield return new(history, rows);
        }
    }

    static void DiagnoseVertical(string root, string summaryHash, string format,
        Dictionary<AvoidCase, AvoidTrace> traces, Dictionary<AvoidCase, SamplingWindow[]> flights)
    {
        var offsets = PhaseOffsets.Where(x => x < .5m).ToArray();
        var windows = new List<VerticalWindow>();
        var bounds = new List<BoundWindow>();
        int controls = 0;
        foreach (var (history, rows) in VerticalGrid(offsets, traces, flights))
        {
            if (history.VerticalPx == 0) controls += rows.Length;
            windows.AddRange(rows);
            bounds.AddRange(BoundWindows(rows, history));
        }
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-vertical-{Guid.NewGuid():N}"));
        var path = Path.Combine(dir.FullName, "vertical.json");
        using (var stream = File.Open(path, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new
            {
                Format = format, SummaryHash = summaryHash, DriftLimit, OffsetsPx = offsets, Controls = controls,
                Windows = windows, OriginalXGroups = VerticalGroups(windows.Where(r => r.OffsetPx == 0)),
                GridGroups = VerticalGroups(windows)
            }, Json);
        WriteBounds(dir.FullName, format, summaryHash, bounds);
        Console.WriteLine($"AF-04 vertical: {path}");
        Console.WriteLine($"PASS AF-04 {format} {controls} zero-vertical controls, {windows.Count} vertical windows");
    }
}
