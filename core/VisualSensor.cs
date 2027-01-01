using System.Numerics;

namespace FlightLab;

// AF-03. Each eye contains exactly one channel. Store only the non-black
// bounding rectangle, derived from pixel values after rasterization.
internal sealed record EyeImage(int X, int Y, int Width, int Height, byte[] Gray)
{
    public int Pixel(int x, int y) => (uint)(x - X) < Width && (uint)(y - Y) < Height
        ? Gray[(y - Y) * Width + x - X] : 0;
}

internal sealed record Exposure(int Tick, EyeImage? Left, EyeImage? Right);
internal readonly record struct PixelShift(int X, int Y);
internal sealed record EyeReading(double X, double Y, double Area, PixelShift? Flow, double? AreaChange)
{
    // Omit the extension entirely in v1 records. Paired horizontal edges
    // do not supply a vertical component and can give a half-pixel mean.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? EdgeX { get; init; }
}
internal sealed record VisualReading(int Tick, EyeReading? Left, EyeReading? Right);

internal static class VisualSensor
{
    public const int Width = 96, Height = 64, Focal = 48, BaselineM = 2;
    public const int Period = Exploration.WindowSteps, Delay = Period;
    public const int Search = 5, HalfPatch = 3;

    // One luminous disc facing the image plane, with a one-pixel soft edge.
    // The world-to-camera transform is confined to the renderer.
    public static Exposure Capture(int tick, Vector3 position, Quaternion attitude,
        Vector3? centre, float radius, bool masked)
    {
        if (tick < 0 || tick % Period != 0) throw new ArgumentOutOfRangeException(nameof(tick));
        if (masked || centre == null) return new(tick, null, null);
        var p = Vector3.Transform(centre.Value - position, Quaternion.Conjugate(attitude));
        if (-p.Z < 1) return new(tick, null, null);
        double scale = Focal / (double)-p.Z;
        EyeImage? Eye(double x) => Render(Width * .5 + (p.X - x) * scale, Height * .5 - p.Y * scale,
            radius * scale);
        return new(tick, Eye(-BaselineM * .5), Eye(BaselineM * .5));
    }

    // The offline sampling audit reuses the exact soft edge and crop.
    internal static byte DiscPixel(double u, double v, double radius)
    {
        double intensity = Math.Clamp(radius + .5 - Math.Sqrt(u * u + v * v), 0, 1);
        return (byte)Math.Round(intensity * 255);
    }

    internal static EyeImage? Render(double cx, double cy, double radius)
    {
        int x0 = Math.Max(0, (int)Math.Floor(cx - radius - 1));
        int y0 = Math.Max(0, (int)Math.Floor(cy - radius - 1));
        int x1 = Math.Min(Width, (int)Math.Ceiling(cx + radius + 1));
        int y1 = Math.Min(Height, (int)Math.Ceiling(cy + radius + 1));
        if (x1 <= x0 || y1 <= y0) return null;
        Span<byte> raster = stackalloc byte[Width * Height];
        int left = Width, top = Height, right = -1, bottom = -1;
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            double u = x + .5 - cx, v = y + .5 - cy;
            byte value = DiscPixel(u, v, radius);
            raster[y * Width + x] = value;
            if (value == 0) continue;
            left = Math.Min(x, left);
            top = Math.Min(y, top);
            right = Math.Max(x, right);
            bottom = Math.Max(y, bottom);
        }
        if (right == -1) return null;
        int w = right - left + 1, h = bottom - top + 1;
        byte[] pixels = new byte[w * h];
        for (int y = top; y <= bottom; y++)
            raster.Slice(y * Width + left, w).CopyTo(pixels.AsSpan((y - top) * w));
        return new(left, top, w, h, pixels);
    }

    // Image-only interface. No object pose, identifier, distance or movement.
    public static VisualReading Read(Exposure current, Exposure? previous, bool rim = false)
    {
        if (previous != null && previous.Tick + Period != current.Tick)
            throw new InvalidDataException("Nonconsecutive AF-03 exposures");
        return new(current.Tick, Observe(current.Left, previous?.Left, rim), Observe(current.Right, previous?.Right, rim));
    }

    static EyeReading? Observe(EyeImage? frame, EyeImage? prior, bool rim)
    {
        if (frame == null) return null;
        static (double X, double Y, double Area) Moments(EyeImage img)
        {
            int sum = 0;
            double u = 0, v = 0;
            for (int i = 0; i < img.Gray.Length; i++)
            {
                int level = img.Gray[i];
                sum += level;
                u += level * (i % img.Width + img.X + .5);
                v += level * (i / img.Width + img.Y + .5);
            }
            if (sum == 0) throw new InvalidDataException("Empty AF-03 image crop");
            return (u / sum, v / sum, sum / 255.0);
        }
        var at = Moments(frame);
        if (prior == null) return new(at.X, at.Y, at.Area, null, null);
        var before = Moments(prior);
        var center = Match(prior, frame, (int)before.X, (int)before.Y);
        var reading = new EyeReading(at.X, at.Y, at.Area, center.Shift, at.Area - before.Area);
        if (!rim || center.Status != MatchStatus.Flat || prior.Width < 2) return reading;
        var left = Match(prior, frame, prior.X, (int)before.Y);
        var right = Match(prior, frame, prior.X + prior.Width - 1, (int)before.Y);
        return reading with { EdgeX = (left.Shift?.X + right.Shift?.X) / 2.0 };
    }

    // Sparse integer optical flow. Reject a flat template, out-of-field
    // search or ambiguous minimum rather than inventing a zero displacement.
    internal enum MatchStatus { Measured, Outside, Flat, ExcessCost, Ambiguous }
    internal static (PixelShift? Shift, MatchStatus Status) Match(EyeImage from, EyeImage to, int x, int y)
    {
        const int margin = HalfPatch + Search;
        if (x < margin || y < margin || x >= Width - margin || y >= Height - margin)
            return (null, MatchStatus.Outside);
        int best = int.MaxValue, energy = 0, min = 255, max = 0;
        PixelShift? shift = null;
        for (int dy = -Search; dy <= Search; dy++)
        for (int dx = -Search; dx <= Search; dx++)
        {
            int cost = 0;
            for (int v = y - HalfPatch; v <= y + HalfPatch; v++)
            for (int u = x - HalfPatch; u <= x + HalfPatch; u++)
            {
                int src = from.Pixel(u, v);
                if (dx == 0 && dy == 0)
                {
                    energy += src;
                    min = Math.Min(min, src);
                    max = Math.Max(max, src);
                }
                cost += Math.Abs(src - to.Pixel(u + dx, v + dy));
            }
            if (cost == best) shift = null;
            if (cost >= best) continue;
            best = cost;
            shift = new(dx, dy);
        }
        if (max == min) return (null, MatchStatus.Flat);
        if (best * 2 >= energy) return (null, MatchStatus.ExcessCost);
        return shift == null ? (null, MatchStatus.Ambiguous) : (shift, MatchStatus.Measured);
    }
}

// One full decision window of sensor latency. No repeated frames while
// awaiting a neural response. Each flight owns its own unprimed camera.
internal sealed class DelayedVision(bool rim = false)
{
    Exposure? last;
    VisualReading? ready;
    public Exposure? DeliveredImage { get; private set; }

    public VisualReading? Push(Exposure next)
    {
        if (next.Tick != (last?.Tick + VisualSensor.Period ?? 0))
            throw new InvalidDataException("Invalid AF-03 camera clock");
        DeliveredImage = last;
        var delivered = ready;
        ready = VisualSensor.Read(next, last, rim);
        last = next;
        return delivered;
    }
}
