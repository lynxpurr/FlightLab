using FlightLab;

// Offline, image-only inverse of the soft disc edge for tiny isolated crops.
// These are outer bounds: surviving boxes can still contain impossible points.
static class SmallDiscBounds
{
    public const int Resolution = 128;
    public readonly record struct Range(double Low, double High)
    {
        public double Midpoint => (Low + High) * .5;
        public bool Contains(Range other) => Low <= other.Low && other.High <= High;
        public bool Contains(double x) => Low - 1e-10 <= x && x <= High + 1e-10;
    }

    // For an unsaturated pixel the unknown radius plus .5 equals distance
    // to the pixel centre plus its unrounded intensity. Black and white
    // constrain only one side of this sum.
    readonly record struct Sample(double X, double Y, double Low, double High);

    public static bool Supports(EyeImage eye) =>
        eye.Width is >= 1 and <= 3 && eye.Height is >= 1 and <= 3 &&
        eye.X > 0 && eye.Y > 0 && eye.X + eye.Width < VisualSensor.Width &&
        eye.Y + eye.Height < VisualSensor.Height && eye.Gray.Length == eye.Width * eye.Height;

    public static Range? Estimate(EyeImage? eye) => Estimate(eye, Resolution, out _);

    public static Range? Estimate(EyeImage? eye, int resolution, out int tested)
    {
        if (resolution is not (Resolution or 256 or 512))
            throw new ArgumentOutOfRangeException(nameof(resolution));
        tested = 0;
        if (eye == null || !Supports(eye)) return null;
        // Include one ring of black pixels. Visit lit samples first so
        // incompatible boxes usually fail before the full ring is tested.
        Span<Sample> samples = stackalloc Sample[(eye.Width + 2) * (eye.Height + 2)];
        int lit = 0, dark = samples.Length;
        for (int y = -1; y <= eye.Height; y++)
        for (int x = -1; x <= eye.Width; x++)
        {
            int level = eye.Pixel(eye.X + x, eye.Y + y);
            samples[level == 0 ? --dark : lit++] = new(x + .5, y + .5,
                level == 0 ? double.NegativeInfinity : (level - .5) / 255,
                level == 255 ? double.PositiveInfinity : (level + .5) / 255);
        }
        if (lit == 0) return null;
        // The nearest sensor pixel to a visible interior disc's centre
        // must be lit. Its cell is contained in the crop.
        double low = eye.Width, high = 0;
        Search(samples, 0, 0, eye.Width, eye.Height, 1.0 / resolution, ref tested, ref low, ref high);
        return low > high ? null : new(eye.X + low, eye.X + high);
    }

    static void Search(ReadOnlySpan<Sample> samples, double x, double y, double width, double height,
        double stop, ref int tested, ref double low, ref double high)
    {
        if (x >= low && x + width <= high) return;
        tested++; // Count boxes actually tested against pixels, excluding horizontal skips.
        double hx = width * .5, hy = height * .5;
        double min = .5, max = double.PositiveInfinity;
        foreach (var p in samples)
        {
            double u = Math.Abs(x + hx - p.X), v = Math.Abs(y + hy - p.Y);
            if (p.Low != double.NegativeInfinity)
            {
                double dx = Math.Max(0, u - hx), dy = Math.Max(0, v - hy);
                min = Math.Max(min, p.Low + Math.Sqrt(dx * dx + dy * dy));
            }
            if (p.High != double.PositiveInfinity)
                max = Math.Min(max, p.High + Math.Sqrt((u + hx) * (u + hx) + (v + hy) * (v + hy)));
            if (min > max + 1e-10) return;
        }
        if (Math.Max(width, height) <= stop)
        {
            low = Math.Min(low, x);
            high = Math.Max(high, x + width);
            return;
        }
        Search(samples, x, y, hx, hy, stop, ref tested, ref low, ref high);
        Search(samples, x + hx, y, hx, hy, stop, ref tested, ref low, ref high);
        Search(samples, x, y + hy, hx, hy, stop, ref tested, ref low, ref high);
        Search(samples, x + hx, y + hy, hx, hy, stop, ref tested, ref low, ref high);
    }
}
