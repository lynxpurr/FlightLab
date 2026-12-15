using FlightLab;
using System.Text.Json;

static partial class ExplorationBatch
{
    static void VerticalChecks(AvoidCase c, AvoidTrace trace, SamplingWindow[] times, AvoidTrace mirror,
        SamplingWindow[] opposite, Func<EyeImage, EyeImage, bool> reflected, Action<string, bool> check)
    {
        var original = SamplePhase(c, trace, 0);
        var down = SamplePhase(c, trace, 0, .25m);
        var rows = VerticalWindows(times, down).ToArray();
        check("vertical shift keeps the horizontal projection and rerenders even at zero horizontal offset",
            rows.Length == 17 && down.Frames.Zip(original.Frames).All(p =>
                p.First.CentreX == p.Second.CentreX && p.First.Image.Tick == p.Second.Image.Tick &&
                !SameExposure(p.First.Image, p.Second.Image)) &&
            rows.All(r => r.SymmetryPx == null && r.MomentPx != null && r.WithFallbackPx == r.MomentPx &&
                r.Eyes.Fallback == 2 * r.Window));
        var moved = SamplePhase(c, trace, .125m, -.375m);
        var flipped = SamplePhase(c with { Heading = -15 }, mirror, .125m, -.375m);
        check("mirror negates only horizontal phase and exchanges both eye rasters",
            moved.CameraOffsetPx == -flipped.CameraOffsetPx && moved.VerticalPx == flipped.VerticalPx &&
            moved.Frames.Zip(flipped.Frames).All(p => reflected(p.First.Image.Left!, p.Second.Image.Right!) &&
                reflected(p.First.Image.Right!, p.Second.Image.Left!)) &&
            VerticalWindows(times, moved).Zip(VerticalWindows(opposite, flipped)).All(p =>
                Math.Abs((p.First.WithFallbackPx + p.Second.WithFallbackPx)!.Value) < 1e-10m));

        var zero = VerticalWindows(times, original).ToArray();
        check("zero vertical control recovers the original moment and two-row probe",
            zero.Zip(times).All(p => p.First.MomentPx == p.Second.Delivered.SignedPx) &&
            zero.Zip(SpotWindows(times, original)).All(p => p.First.SymmetryPx == p.Second.SignedPx &&
                p.First.Eyes.Direct + p.First.Eyes.ColumnCentre == 2 * p.First.Window));

        var support = new EyeSupport();
        var pair = new EyeImage(32, 28, 2, 2, [10, 20, 10, 20]);
        support.Read(pair);
        support.Read(new(32, 28, 1, 2, [60, 60]));
        support.Read(new(32, 28, 1, 1, [255]));
        support.Read(pair with { Gray = [10, 20, 10, 21] });
        support.Read(pair with { X = 0 });
        support.Read(new(32, 28, 1, 3, [1, 255, 1]));
        support.Read(null);
        check("fallback reasons may overlap but direct, column, fallback and absent eyes partition inputs",
            support is { Direct: 1, ColumnCentre: 1, Fallback: 4, Missing: 1, Saturated: 2, SingleColumn: 3,
                OneRow: 1, UnequalRows: 1, Taller: 1, Border: 1 });

        VerticalWindow[] Replace(int i, EyeImage? left)
        {
            var frames = original.Frames.ToArray();
            frames[i] = frames[i] with { Image = frames[i].Image with { Left = left } };
            return VerticalWindows(times, original with { Frames = frames }).ToArray();
        }
        var gap = Replace(23, null);
        var asymmetric = Replace(23, pair with { Gray = [10, 20, 10, 21] });
        check("fallback is local to a present eye and future gaps cannot change earlier windows",
            gap.Take(8).SequenceEqual(zero.Take(8)) && asymmetric.Take(8).SequenceEqual(zero.Take(8)) &&
            gap.Skip(8).All(r => r is { SymmetryPx: null, MomentPx: null, WithFallbackPx: null, Eyes.Missing: 1 }) &&
            asymmetric.Skip(8).All(r => r is { SymmetryPx: null, WithFallbackPx: not null, Eyes.Fallback: 1 }) &&
            Replace(11, null).All(r => r.WithFallbackPx == null));
        var summary = JsonSerializer.SerializeToElement(VerticalGroups(gap), Json)[8];
        check("no invented zero, threshold decision or measured error when the whole group is missing",
            summary.GetProperty("Unavailable").GetInt32() == 1 &&
            summary.GetProperty("ClearOpened").GetInt32() == 0 &&
            summary.GetProperty("WorstBiasPx").ValueKind == JsonValueKind.Null);
        bool rejected = false;
        try { VerticalWindows(times, down with { Frames = down.Frames.Skip(1).ToArray() }).ToArray(); }
        catch (InvalidDataException) { rejected = true; }
        check("vertical diagnostics reject a skipped exposure before either mean", rejected);
    }
}
