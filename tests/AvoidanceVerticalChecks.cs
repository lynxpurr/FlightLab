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
        CheckBounds(times, moved, opposite, flipped, check);
        bool rejected = false;
        try { VerticalWindows(times, down with { Frames = down.Frames.Skip(1).ToArray() }).ToArray(); }
        catch (InvalidDataException) { rejected = true; }
        check("vertical diagnostics reject a skipped exposure before either mean", rejected);
    }

    static void CheckBounds(SamplingWindow[] times, PhaseHistory history, SamplingWindow[] opposite,
        PhaseHistory reflected, Action<string, bool> check)
    {
        int[] resolutions = [128, 256, 512];
        var single = VisualSensor.Render(38.375, 30.5, .25);
        var same = VisualSensor.Render(38.625, 30.5, .25);
        check("identical single pixels retain both possible centres",
            single != null && SameExposure(new(0, single, single), new(0, same, same)) &&
            resolutions.All(n => SmallDiscBounds.Estimate(single, n, out _) is { } ambiguous &&
                ambiguous.Contains(38.375) && ambiguous.Contains(38.625)));

        // Exercise black neighbours, saturation and unequal rows without
        // assuming any radius, eye separation or projected position at readout.
        int total = 0, saturated = 0, asymmetric = 0;
        foreach (double radius in new[] { .32, .65, .94 })
        for (int i = 0; i < 8; i++)
        for (int j = 0; j < 8; j++)
        {
            double x = 38 + i / 8.0;
            var crop = VisualSensor.Render(x, 30 + j / 8.0, radius)!;
            var prior = SmallDiscBounds.Estimate(crop);
            foreach (int n in resolutions)
            {
                var current = SmallDiscBounds.Estimate(crop, n, out int boxes);
                if (boxes == 0 || !Nested(prior, current) || n == 128 && current != prior ||
                    current?.Contains(x) != true)
                    throw new InvalidDataException($"AF-04 bounds missed {i} {j} {radius} at 1/{n}");
                prior = current;
            }
            if (crop.Gray.Contains((byte)255)) saturated++;
            if (crop.Height == 2 && !crop.Gray.Take(crop.Width).SequenceEqual(crop.Gray.Skip(crop.Width)))
                asymmetric++;
            total++;
        }
        check("default and explicit 128 agree and nested pixel bounds contain centres across the two-dimensional grid",
            total == 192 && saturated > 0 && asymmetric > 0);

        check("insufficient crop support cannot yield invented bounds",
            resolutions.All(n => SmallDiscBounds.Estimate(null, n, out _) == null &&
                SmallDiscBounds.Estimate(new(0, 30, 1, 1, [1]), n, out _) == null &&
                SmallDiscBounds.Estimate(new(30, 30, 1, 1, [0]), n, out _) == null &&
                SmallDiscBounds.Estimate(new(30, 30, 4, 1, [1, 2, 3, 4]), n, out _) == null &&
                SmallDiscBounds.Estimate(new(30, 30, 3, 1, [255, 0, 255]), n, out _) == null));
        bool rejected = false;
        try { SmallDiscBounds.Estimate(single, 0, out _); }
        catch (ArgumentOutOfRangeException) { rejected = true; }
        check("reject unsupported search resolution", rejected);
        check("interval tests distinguish equality, either sign and inconclusive evidence",
            AboveLimit(new(-.35, -.35)) == false && AboveLimit(new(.35, .35)) == false &&
            AboveLimit(new(-.35, .35)) == false && AboveLimit(new(.35, .351)) == null &&
            AboveLimit(new(-.351, -.35)) == null && AboveLimit(new(-.8, .8)) == null &&
            AboveLimit(new(.351, .36)) == true && AboveLimit(new(-.36, -.351)) == true);

        BoundWindow[] Read(SamplingWindow[] w, PhaseHistory h, int n) =>
            BoundWindows(VerticalWindows(w, h).ToArray(), h,
                h.Frames.Select(f => EstimateEyes(f.Image, n, out _)).ToArray()).ToArray();
        var frames = history.Frames.ToArray();
        frames[23] = frames[23] with { Image = frames[23].Image with { Right = null } };
        foreach (int n in resolutions)
        {
            var basis = Read(times, history, n);
            check($"reflection swaps and negates drift endpoints at 1/{n}",
                basis.Zip(Read(opposite, reflected, n)).All(p =>
                    p.First.Shift is { } a && p.Second.Shift is { } b &&
                    a.Low == -b.High && a.High == -b.Low && p.First.Above == p.Second.Above));
            var partial = Read(times, history with { Frames = frames }, n);
            var group = JsonSerializer.SerializeToElement(BoundGroups(partial), Json)[8];
            check($"bounds require a full prefix and separate unavailable from undecided at 1/{n}",
                partial.Take(8).SequenceEqual(basis.Take(8)) &&
                partial.Skip(8).All(r => r.Shift == null && r.Above == null) &&
                group.GetProperty("Unavailable").GetInt32() == 1 &&
                group.GetProperty("Undecided").GetInt32() == 0 &&
                group.GetProperty("WorstMidpointBiasPx").ValueKind == JsonValueKind.Null);
        }
        CheckPrecisionPairs(Read(times, history, 128), check);
        frames[11] = frames[11] with { Image = frames[11].Image with { Left = null } };
        check("even a gap between the two means invalidates the entire later prefix",
            resolutions.All(n => Read(times, history with { Frames = frames }, n).All(r => r.Shift == null)));
    }

    static void CheckPrecisionPairs(BoundWindow[] rows, Action<string, bool> check)
    {
        var pass = new PrecisionPass("A", 128, 64, 0, 0, 0, rows);
        var prior = PairPrecision("A", pass, null);
        bool Reject(PrecisionPass changed)
        {
            try { PairPrecision("A", changed, prior); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        check("precision joins by archive and four keys, independent of row order",
            !Reject(pass with { Windows = rows.Reverse().ToArray() }) &&
            Reject(pass with { SummaryHash = "B" }) && Reject(pass with { Windows = rows[1..] }) &&
            Reject(pass with { Windows = [rows[1], .. rows[1..]] }) &&
            Reject(pass with { Windows = [rows[0] with { VerticalPx = 1 }, .. rows[1..]] }) &&
            Reject(pass with { Windows = [rows[0] with { Shift = new(-1, 1) }, .. rows[1..]] }));

        BoundWindow[] coarse = [rows[0] with { Shift = new(.34, .36) }, rows[1] with { Window = rows[0].Window,
            OffsetPx = 2, Shift = null }];
        var fine = coarse.ToArray();
        fine[0] = fine[0] with { Shift = new(.35, .35) };
        var group = JsonSerializer.SerializeToElement(PrecisionGroups(fine,
            PairPrecision("A", pass with { Windows = coarse }, null)), Json)[0];
        check("precision counts transitions only from available uncertain ranges",
            group.GetProperty("Unavailable").GetInt32() == 1 && group.GetProperty("Undecided").GetInt32() == 0 &&
            group.GetProperty("FromUndecided").GetProperty("AtOrBelow").GetInt32() == 1 &&
            group.GetProperty("MeanWidthPx").GetDouble() == 0);
    }
}
