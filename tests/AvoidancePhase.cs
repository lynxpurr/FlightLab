using FlightLab;

static partial class ExplorationBatch
{
    // One offset in the original direction for both eyes and the whole
    // prefix. Reflect its sign for the mirrored flight's camera coordinates.
    static readonly decimal[] PhaseOffsets = [0, -.125m, .125m, -.25m, .25m, -.375m, .375m, -.5m, .5m];
    sealed record PhaseFrame(Exposure Image, decimal CentreX, int ClippedEyes, double LeftX, double RightX);
    sealed record PhaseHistory(decimal OffsetPx, decimal CameraOffsetPx, PhaseFrame[] Frames, decimal VerticalPx = 0);
    sealed record PhaseWindow(string Flight, Pilot Driver, bool Conflict, int Window,
        decimal OffsetPx, decimal CameraOffsetPx, int ClippedEyes, int MissingEyes,
        decimal? FirstBiasPx, decimal? RecentBiasPx, DriftReading? Synthetic, decimal? BiasPx, bool? Flipped);

    // A visible crop touching the border need not have lost any lit pixels.
    // Test the nearest omitted pixel centre beyond each edge of the sensor.
    static bool DiscClipped(double x, double y, double radius)
    {
        double u = Math.Floor(x) + .5 - x, v = Math.Floor(y) + .5 - y;
        return VisualSensor.DiscPixel(-.5 - x, v, radius) != 0 ||
            VisualSensor.DiscPixel(VisualSensor.Width + .5 - x, v, radius) != 0 ||
            VisualSensor.DiscPixel(u, -.5 - y, radius) != 0 ||
            VisualSensor.DiscPixel(u, VisualSensor.Height + .5 - y, radius) != 0;
    }

    static PhaseFrame RasterizePhase(AvoidFrame frame, float radius, decimal cameraOffset, decimal vertical = 0)
    {
        var p = CameraTarget(frame);
        double scale = VisualSensor.Focal / (double)-p.Z;
        double y = VisualSensor.Height * .5 - p.Y * scale + (double)vertical, r = radius * scale;
        int clipped = 0;
        double Project(double eye) => VisualSensor.Width * .5 + (p.X - eye) * scale + (double)cameraOffset;
        double left = Project(-VisualSensor.BaselineM * .5), right = Project(VisualSensor.BaselineM * .5);
        EyeImage? Eye(double x)
        {
            var crop = VisualSensor.Render(x, y, r);
            if (crop != null && DiscClipped(x, y, r)) clipped++;
            return crop;
        }
        var image = new Exposure(frame.Aircraft.Tick, Eye(left), Eye(right));
        return new(image, (decimal)(VisualSensor.Width * .5 + p.X * scale) + cameraOffset, clipped, left, right);
    }

    static PhaseHistory SamplePhase(AvoidCase c, AvoidTrace trace, decimal offset, decimal vertical = 0)
    {
        decimal cameraOffset = Math.Sign(c.Heading) * offset;
        bool original = offset == 0 && vertical == 0;
        var frames = new PhaseFrame[32];
        for (int i = 0; i < frames.Length; i++)
        {
            int tick = i * VisualSensor.Period;
            var frame = RasterizePhase(trace.World[tick], c.Layout.Radius, cameraOffset, vertical);
            if (frame.Image.Tick != tick || original && !SameExposure(frame.Image, trace.Inputs[i].Captured))
                throw new InvalidDataException($"AF-04 sampling mismatch {c.Name()} exposure {tick}");
            // Use the actual delivered crop downstream once the zero render passes.
            frames[i] = original ? frame with { Image = trace.Inputs[i].Captured } : frame;
        }
        return new(offset, cameraOffset, frames, vertical);
    }

    static IEnumerable<PhaseWindow> PhaseWindows(SamplingWindow[] windows, PhaseHistory history)
    {
        var frames = history.Frames;
        int clipped = 0, missing = 0;
        var centres = new List<decimal>();
        var errors = new List<decimal>();
        for (int i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            clipped += frame.ClippedEyes;
            var image = frame.Image;
            if (image.Left == null) missing++;
            if (image.Right == null) missing++;
            // A gap even between the means invalidates the rest of this history.
            if (image.Left != null && image.Right != null && missing == 0)
            {
                decimal x = (PixelCentre(image.Left) + PixelCentre(image.Right)) / 2;
                centres.Add(x);
                errors.Add(x - frame.CentreX);
            }
            if (i < 15) continue;
            var w = windows[i - 15];
            if (w.ExposureStep != image.Tick) throw new InvalidDataException("AF-04 sampling clock");
            DriftReading? synthetic = null;
            if (missing == 0)
            {
                decimal shift = WindowShift(centres);
                synthetic = new(shift, shift / w.IntervalSeconds);
            }
            if (history.OffsetPx == 0 && history.VerticalPx == 0 && synthetic != w.Delivered)
                throw new InvalidDataException($"AF-04 zero shift mismatch {w.Flight} {w.Window}");
            yield return new(w.Flight, w.Driver, w.Conflict, w.Window, history.OffsetPx, history.CameraOffsetPx,
                clipped, missing, missing == 0 ? errors.Take(8).Average() : null,
                missing == 0 ? errors.TakeLast(8).Average() : null, synthetic,
                synthetic?.SignedPx - w.Projected.SignedPx,
                synthetic == null ? null : synthetic.Above != w.Delivered.Above);
        }
    }

    // Half-pixel endpoints have the same fractional phase. Keep both in
    // the per-offset table, count only [-.5, .5) in the pooled grid.
    static object[] SummarizePhases(IEnumerable<PhaseWindow> rows, bool pool = false) =>
        rows.Where(r => !pool || r.OffsetPx < .5m)
        .GroupBy(r => new { r.Driver, r.Window, r.Conflict, OffsetPx = pool ? (decimal?)null : r.OffsetPx })
        .Select(group => new
        {
            group.Key.Driver, group.Key.Window, group.Key.Conflict, group.Key.OffsetPx,
            Directions = group.Select(r => r.Flight).Distinct().Count(), Samples = group.Count(),
            Unavailable = group.Count(r => r.MissingEyes > 0),
            Clipped = group.Count(r => r.ClippedEyes > 0), Flips = group.Count(r => r.Flipped == true),
            MinPx = group.Min(r => r.Synthetic?.AbsolutePx), MaxPx = group.Max(r => r.Synthetic?.AbsolutePx),
            MinBiasPx = group.Min(r => r.BiasPx), MaxBiasPx = group.Max(r => r.BiasPx),
            ConflictBlocked = group.Count(r => r.Conflict && r.Synthetic?.Above == true),
            ClearOpened = group.Count(r => !r.Conflict && r.Synthetic?.Above == false)
        }).ToArray();
}
