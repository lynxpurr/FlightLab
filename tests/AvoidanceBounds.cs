using FlightLab;
using System.Text.Json;
using Bounds = SmallDiscBounds.Range;

static partial class ExplorationBatch
{
    sealed record BoundWindow(string Flight, Pilot Driver, bool Conflict, int Window, decimal OffsetPx,
        decimal VerticalPx, Bounds? Shift, double? MidpointBiasPx, decimal? MomentBiasPx)
    {
        // Null with a range means the interval straddles a decision boundary.
        // Null without one means at least one eye could not be bounded.
        public bool? Above => Shift is Bounds range ? AboveLimit(range) : null;
    }

    static bool? AboveLimit(Bounds range)
    {
        double limit = (double)DriftLimit;
        if (range.Low > limit || range.High < -limit) return true;
        if (range.Low >= -limit && range.High <= limit) return false;
        return null;
    }

    static IEnumerable<BoundWindow> BoundWindows(VerticalWindow[] rows, PhaseHistory history)
    {
        var centres = new List<Bounds>();
        for (int i = 0; i < history.Frames.Length; i++)
        {
            var frame = history.Frames[i];
            // Only pixels enter the estimator. Check the result against
            // the continuous projection afterwards, never trim to it.
            if (centres.Count == i && SmallDiscBounds.Estimate(frame.Image.Left) is Bounds l &&
                SmallDiscBounds.Estimate(frame.Image.Right) is Bounds r)
            {
                var centre = new Bounds((l.Low + r.Low) / 2, (l.High + r.High) / 2);
                if (!centre.Contains((double)frame.CentreX))
                    throw new InvalidDataException($"AF-04 projected centre outside bounds at {frame.Image.Tick}");
                centres.Add(centre);
            }
            if (i < 15) continue;
            var row = rows[i - 15];
            Bounds? shift = null;
            if (centres.Count == i + 1)
            {
                var first = centres.Take(8);
                var last = centres.TakeLast(8);
                var interval = new Bounds(last.Average(x => x.Low) - first.Average(x => x.High),
                    last.Average(x => x.High) - first.Average(x => x.Low));
                if (!interval.Contains((double)row.ProjectedPx))
                    throw new InvalidDataException($"AF-04 projected shift outside bounds {row.Flight} {row.Window}");
                shift = interval;
            }
            yield return new(row.Flight, row.Driver, row.Conflict, row.Window, row.OffsetPx, row.VerticalPx,
                shift, shift?.Midpoint - (double)row.ProjectedPx, row.MomentBiasPx);
        }
    }

    static object[] BoundGroups(IEnumerable<BoundWindow> rows) =>
        rows.GroupBy(r => new { r.Driver, r.Window, r.Conflict, r.VerticalPx }).Select(g =>
        {
            var valid = g.Where(r => r.Shift != null).ToArray();
            return new
            {
                g.Key.Driver, g.Key.Window, g.Key.Conflict, g.Key.VerticalPx, Samples = g.Count(),
                Unavailable = g.Count() - valid.Length,
                Above = valid.Count(r => r.Above == true), AtOrBelow = valid.Count(r => r.Above == false),
                Undecided = valid.Count(r => r.Above == null),
                MaxWidthPx = valid.Max(r => r.Shift?.High - r.Shift?.Low),
                WorstMidpointBiasPx = valid.Max(r => (double?)Math.Abs(r.MidpointBiasPx!.Value)),
                WorstMomentBiasPx = valid.Max(r => Magnitude(r.MomentBiasPx)),
                Worse = valid.Count(r => Math.Abs(r.MidpointBiasPx!.Value) > (double)Magnitude(r.MomentBiasPx)!.Value),
                MinPx = valid.Min(r => (double?)Math.Abs(r.Shift!.Value.Midpoint)),
                MaxPx = valid.Max(r => (double?)Math.Abs(r.Shift!.Value.Midpoint))
            };
        }).ToArray();

    static void WriteBounds(string folder, string format, string summaryHash, List<BoundWindow> rows)
    {
        var path = Path.Combine(folder, "bounds.json");
        using (var stream = File.Open(path, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new
            {
                Format = format, SummaryHash = summaryHash, DriftLimit, SmallDiscBounds.Resolution,
                Windows = rows, GridGroups = BoundGroups(rows)
            }, Json);
        Console.WriteLine($"AF-04 bounds: {path}");
    }
}
