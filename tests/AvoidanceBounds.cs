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

    readonly record struct EyeBounds(Bounds? Left, Bounds? Right)
    {
        public Bounds? Centre => Left is Bounds l && Right is Bounds r
            ? new((l.Low + r.Low) / 2, (l.High + r.High) / 2) : null;

        public bool Contains(EyeBounds finer) =>
            Nested(Left, finer.Left) && Nested(Right, finer.Right) && Nested(Centre, finer.Centre);
    }

    static bool Nested(Bounds? outer, Bounds? inner) =>
        outer is Bounds a ? inner is Bounds b && a.Contains(b) : inner == null;

    static EyeBounds EstimateEyes(Exposure image, int resolution, out int tested)
    {
        var left = SmallDiscBounds.Estimate(image.Left, resolution, out int l);
        var right = SmallDiscBounds.Estimate(image.Right, resolution, out int r);
        tested = l + r;
        return new(left, right);
    }

    static IEnumerable<BoundWindow> BoundWindows(VerticalWindow[] rows, PhaseHistory history,
        EyeBounds[]? measured = null)
    {
        var centres = new List<Bounds>();
        for (int i = 0; i < history.Frames.Length; i++)
        {
            var frame = history.Frames[i];
            // Only pixels enter the estimator. Check the result against
            // the continuous projection afterwards, never trim to it.
            var eyes = measured?[i] ?? EstimateEyes(frame.Image, SmallDiscBounds.Resolution, out _);
            if (eyes.Left?.Contains(frame.LeftX) == false || eyes.Right?.Contains(frame.RightX) == false)
                throw new InvalidDataException($"AF-04 projected eye outside bounds at {frame.Image.Tick}");
            if (centres.Count == i && eyes.Centre is Bounds centre)
            {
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
