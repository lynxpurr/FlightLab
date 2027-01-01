using FlightLab;

// Pixel-only development probe. For two equal rows, approximate the vertical
// centre by their midline. The difference of two unsaturated intensities
// cancels the unknown disc radius. No camera pose or depth is available here.
static class SymmetricSpot
{
    internal static double? Estimate(EyeImage? eye)
    {
        if (eye == null || eye.Height != 2 || eye.Width < 1 ||
            eye.X <= 0 || eye.Y <= 0 || eye.X + eye.Width >= VisualSensor.Width ||
            eye.Y + eye.Height >= VisualSensor.Height || eye.Gray.Length != 2 * eye.Width)
            return null;
        var row = eye.Gray.AsSpan(0, eye.Width);
        if (!row.SequenceEqual(eye.Gray.AsSpan(eye.Width)) || row.Contains((byte)255) ||
            row[0] == 0 || row[^1] == 0) return null;
        if (eye.Width == 1) return eye.X + .5; // Only a column centre, no subpixel estimate.
        double q = (row[^1] - row[0]) / 255.0;
        double span = eye.Width - 1;
        // Hyperbola with foci at the two outer pixel centres, y = 0.5.
        return eye.X + eye.Width * .5 + q * .5 * Math.Sqrt(1 + 1 / (span * span - q * q));
    }
}

static partial class ExplorationBatch
{
    sealed record SpotWindow(string Flight, Pilot Driver, bool Conflict, int Window, decimal OffsetPx,
        int SingleColumnEyes, int UnsupportedEyes, decimal? FirstBiasPx, decimal? RecentBiasPx,
        decimal? SignedPx, decimal? BiasPx, decimal? MomentBiasPx)
    {
        public bool? Above => SignedPx is decimal value ? Math.Abs(value) > DriftLimit : null;
    }

    // Keep single-column moments explicitly marked. A missing, saturated,
    // border-touching or asymmetric image cannot establish this comparison.
    static IEnumerable<SpotWindow> SpotWindows(SamplingWindow[] windows, PhaseHistory history)
    {
        var centres = new List<decimal>();
        var errors = new List<decimal>();
        var moments = new List<decimal>();
        int singles = 0, unsupported = 0;
        decimal? Read(EyeImage? eye)
        {
            var x = SymmetricSpot.Estimate(eye);
            if (x == null) unsupported++;
            else if (eye!.Width == 1) singles++;
            return (decimal?)x;
        }

        for (int i = 0; i < history.Frames.Length; i++)
        {
            var frame = history.Frames[i];
            var image = frame.Image;
            var estimate = (Read(image.Left) + Read(image.Right)) / 2;
            if (estimate is decimal x && unsupported == 0)
            {
                centres.Add(x);
                errors.Add(x - frame.CentreX);
                moments.Add((PixelCentre(image.Left!) + PixelCentre(image.Right!)) / 2);
            }
            if (i < 15) continue;
            var w = windows[i - 15];
            decimal? shift = unsupported == 0 ? WindowShift(centres) : null;
            yield return new(w.Flight, w.Driver, w.Conflict, w.Window, history.OffsetPx, singles, unsupported,
                unsupported == 0 ? errors.Take(8).Average() : null,
                unsupported == 0 ? errors.TakeLast(8).Average() : null,
                shift, shift - w.Projected.SignedPx,
                unsupported == 0 ? WindowShift(moments) - w.Projected.SignedPx : null);
        }
    }

    static decimal? Magnitude(decimal? value) => value is decimal x ? Math.Abs(x) : null;

    static object[] SpotGroups(IEnumerable<SpotWindow> rows) =>
        rows.GroupBy(r => new { r.Driver, r.Window, r.Conflict }).Select(group =>
        {
            var valid = group.Where(r => r.SignedPx.HasValue).ToArray();
            return new
            {
                group.Key.Driver, group.Key.Window, group.Key.Conflict, Samples = group.Count(),
                SingleColumnHistories = group.Count(r => r.SingleColumnEyes > 0),
                Unavailable = group.Count() - valid.Length,
                MinPx = valid.Min(r => Magnitude(r.SignedPx)),
                MaxPx = valid.Max(r => Magnitude(r.SignedPx)),
                WorstBiasPx = valid.Max(r => Magnitude(r.BiasPx)),
                WorstMomentBiasPx = valid.Max(r => Magnitude(r.MomentBiasPx)),
                Worse = valid.Count(r => Magnitude(r.BiasPx) > Magnitude(r.MomentBiasPx)),
                ConflictBlocked = valid.Count(r => r.Conflict && r.Above == true),
                ClearOpened = valid.Count(r => !r.Conflict && r.Above == false)
            };
        }).ToArray();
}
