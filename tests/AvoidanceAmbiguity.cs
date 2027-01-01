using FlightLab;
using Bounds = SmallDiscBounds.Range;

static partial class ExplorationBatch
{
    // Image-space hypotheses, with one height and disparity/radius ratio
    // for an entire prefix. Neither pose nor target size is supplied.
    readonly record struct DiscFit(double X, double Radius);
    sealed record StereoFit(double Y, double HalfDisparityPerRadius, DiscFit[] Frames)
    {
        public double ShiftPx => Frames.TakeLast(8).Average(f => f.X) - Frames.Take(8).Average(f => f.X);
        public bool Above => Math.Abs(ShiftPx) > (double)DriftLimit;

        public bool Reproduces(Exposure[] images)
        {
            if (images.Length != Frames.Length || images.Length < 16) return false;
            for (int i = 0; i < Frames.Length; i++)
            {
                var (x, r) = Frames[i];
                double d = HalfDisparityPerRadius * r;
                var rendered = new Exposure(i * VisualSensor.Period,
                    VisualSensor.Render(x + d, Y, r), VisualSensor.Render(x - d, Y, r));
                if (!SameExposure(images[i], rendered)) return false;
            }
            return true;
        }
    }

    // For a fixed cyclopean x, the intensity r + .5 - distance increases
    // with r in both eyes (|s| < 1, eye centre x + s*r). Solve for the
    // radius at each rounding boundary. k = .5 - boundary intensity.
    static double BoundaryRadius(double u, double v, double s, double k)
    {
        double a = 1 - s * s, b = u + k * s;
        return (Math.Sqrt(b * b + a * v * v) - k - u * s) / a;
    }

    static Bounds RadiusBand(Exposure image, double x, double y, double ratio)
    {
        double low = 0, high = double.PositiveInfinity;
        void Include(EyeImage eye, double s)
        {
            for (int j = eye.Y - 1; j <= eye.Y + eye.Height; j++)
            for (int i = eye.X - 1; i <= eye.X + eye.Width; i++)
            {
                int g = eye.Pixel(i, j);
                double u = i + .5 - x, v = j + .5 - y;
                if (g > 0) low = Math.Max(low, BoundaryRadius(u, v, s, .5 - (g - .5) / 255));
                if (g < 255) high = Math.Min(high, BoundaryRadius(u, v, s, .5 - (g + .5) / 255));
            }
        }
        Include(image.Left!, ratio);
        Include(image.Right!, -ratio);
        return new(low, high);
    }

    // Search for an interior point, then approach each end from inside.
    // This is a bounded search for examples, never a proof of infeasibility.
    static (DiscFit Lower, DiscFit Upper)? FitFrame(Exposure image, Bounds centre, double y, double ratio)
    {
        const double margin = 1e-10;
        double Gap(double x)
        {
            var r = RadiusBand(image, x, y, ratio);
            return r.High - r.Low;
        }
        double a = centre.Low, b = centre.High;
        // Each boundary radius changes by at most |dx|/(1-ratio).
        if (Gap(centre.Midpoint) < -(b - a) / (1 - ratio) - margin) return null;
        for (int step = 0; step < 36; step++)
        {
            double l = a + (b - a) / 3, h = b - (b - a) / 3;
            if (Gap(l) < Gap(h)) a = l;
            else b = h;
        }
        double inside = (a + b) / 2;
        if (Gap(inside) <= margin) return null;
        DiscFit Approach(double end)
        {
            double x = inside;
            for (int step = 0; step < 22; step++)
            {
                double mid = (x + end) / 2;
                if (Gap(mid) > margin) x = mid;
                else end = mid;
            }
            return new(x, RadiusBand(image, x, y, ratio).Midpoint);
        }
        return (Approach(centre.Low), Approach(centre.High));
    }

    sealed record Reconstruction(int Trials, StereoFit? Low, StereoFit? High)
    {
        public bool Crosses => Low != null && High != null && Low.Above != High.Above;
    }

    sealed record AmbiguityCheck(PrecisionKey Key, Exposure[] Inputs, Reconstruction Result);

    static IEnumerable<AmbiguityCheck> CheckAmbiguity(VerticalSample[] grid, EyeBounds[][] measured,
        Dictionary<PrecisionKey, BoundWindow> finest)
    {
        for (int i = 0; i < grid.Length; i++)
        foreach (var row in grid[i].Rows)
        {
            var key = new PrecisionKey(row.Flight, row.Window, row.OffsetPx, row.VerticalPx);
            if (finest[key] is not { Shift: Bounds shift, Above: null }) continue;
            var prefix = grid[i].History.Frames.Take(row.Window).Select(f => f.Image).ToArray();
            var result = Reconstruct(prefix, measured[i][..row.Window]);
            if (result.Low is { } lo && result.High is { } hi &&
                (!shift.Contains(lo.ShiftPx) || !shift.Contains(hi.ShiftPx)))
                throw new InvalidDataException($"AF-04 reconstructed shift outside bounds {key}");
            yield return new(key, prefix, result);
        }
    }

    static Reconstruction Reconstruct(Exposure[] images, EyeBounds[] bounds)
    {
        if (images.Length < 16 || bounds.Length != images.Length)
            throw new InvalidDataException("AF-04 incomplete stereo reconstruction input");
        int top = 0, bottom = VisualSensor.Height;
        for (int j = 0; j < images.Length; j++)
        {
            var (tick, left, right) = images[j];
            if (left == null || right == null || tick != j * VisualSensor.Period || bounds[j].Centre == null)
                throw new InvalidDataException($"AF-04 invalid stereo reconstruction frame {j}");
            top = Math.Max(top, Math.Max(left.Y, right.Y));
            bottom = Math.Min(bottom, Math.Min(left.Y + left.Height, right.Y + right.Height));
        }
        int trials = 0;
        Reconstruction result = new(0, null, null);
        for (int eighth = 8 * top; eighth <= 8 * bottom; eighth++)
        foreach (double ratio in new[] { 1.0 / 32, 1.0 / 16, 1.0 / 8, 1.0 / 4, 1.0 / 2 })
        {
            trials++;
            double y = eighth / 8.0;
            var low = new DiscFit[images.Length];
            var high = new DiscFit[images.Length];
            int i = 0;
            for (; i < images.Length; i++)
            {
                var pair = FitFrame(images[i], bounds[i].Centre!.Value, y, ratio);
                if (pair == null) break;
                var (l, r) = pair.Value;
                // Intervening frames must also reproduce their crops.
                low[i] = i < 8 ? r : l;
                high[i] = i >= images.Length - 8 ? r : l;
            }
            if (i < images.Length) continue;
            var first = new StereoFit(y, ratio, low);
            var second = new StereoFit(y, ratio, high);
            if (!first.Reproduces(images) || !second.Reproduces(images))
                throw new InvalidDataException("AF-04 reconstructed stereo crop mismatch");
            result = new(trials, first, second);
            if (result.Crosses) return result;
        }
        return result with { Trials = trials };
    }
}
