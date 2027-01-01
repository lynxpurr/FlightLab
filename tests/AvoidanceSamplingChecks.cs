using FlightLab;

static partial class ExplorationBatch
{
    static void SamplingChecks(string root, string dir, Action<string, bool> check)
    {
        // Already-seen geometry. Only the shared waiting interval matters.
        var c = new AvoidCase(TimingLayouts().Single(l => l.Name == "T03"), 15, Pilot.Rule, ViewMode.Full)
            { Variant = VisualVariant.Wide, Assisted = true, Bearing = BearingMode.Drift };
        AvoidTrace Fly(AvoidCase trial) => AvoidFlight(root, dir, trial, null, null, null, RouteSteps);
        var trace = Fly(c);
        var early = Fly(c with { Bearing = BearingMode.Early });
        var times = ObservationTimes(c, trace, early);
        var mirror = c with { Heading = -15 };
        var reflected = Fly(mirror);
        var opposite = ObservationTimes(mirror, reflected, null);
        check("sampling keeps exposure, delivery, interval and actual gates separate",
            times.Length == 17 && times[0] is { Window: 16, IntervalSeconds: .4m } &&
            times[7] is { ExposureStep: 132, DeliveryStep: 138, DeliverySeconds: 1.15m, IntervalSeconds: .75m } &&
            times[^1] is { ExposureStep: 186, DeliveryStep: 192, DeliverySeconds: 1.6m, IntervalSeconds: 1.2m } &&
            times.All(t => t.DriftSuppressed == (t.Window == 32 ? trace.Bearings![32].Suppressed : (bool?)null) &&
                t.EarlySuppressed == (t.Window == 23 ? early.Bearings![23].Suppressed : (bool?)null)) &&
            opposite.All(t => t.EarlySuppressed == null));
        check("signed drift, rate, bias and mirror on a shared history",
            times[7].Projected.SignedPx < 0 && times[7].Delivered.SignedPx < 0 &&
            times.Zip(opposite).All(p => Math.Abs(p.First.Delivered.SignedPx + p.Second.Delivered.SignedPx) < 1e-9m &&
                Math.Abs(p.First.Projected.SignedPx + p.Second.Projected.SignedPx) < .00001m) &&
            times.All(t => t.Delivered.SignedPxPerSecond == t.Delivered.SignedPx / t.IntervalSeconds &&
                t.BiasPx == t.Delivered.SignedPx - t.Projected.SignedPx));
        check("sampling uses strict absolute pixel threshold, never rate",
            new DriftReading(-.35m, -1) is { MarginPx: 0, Above: false } &&
            new DriftReading(.35001m, .3m).Above && new DriftReading(-.35001m, -.3m).Above);

        var later = early.Inputs.ToList();
        later[23] = later[23] with { Captured = new(138, null, null) };
        check("unused Early exposure at the decision cannot affect any Drift reading",
            ObservationTimes(c, trace, early with { Inputs = later }).SequenceEqual(times));

        bool Reject(AvoidTrace changed, AvoidCase trial)
        {
            try { ObservationTimes(trial, changed, null); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        var inputs = trace.Inputs.ToList();
        inputs[22] = inputs[22] with { Captured = inputs[22].Captured with { Tick = 138 } };
        var world = trace.World.ToList();
        world[132] = world[138];
        check("sampling rejects swapped ticks and single-frame input",
            Reject(trace with { Inputs = inputs }, c) && Reject(trace with { World = world }, c) &&
            Reject(trace, c with { View = ViewMode.Image }));

        var zero = SamplePhase(c, trace, 0);
        check("zero phase reproduces every eye and both window means",
            zero.Frames.Length == 32 && PhaseWindows(times, zero).Zip(times).All(p =>
                p.First.Synthetic == p.Second.Delivered && p.First.Flipped == false &&
                Math.Abs((p.First.RecentBiasPx - p.First.FirstBiasPx - p.Second.BiasPx)!.Value) < 1e-10m));

        // An extra black row preserves the centre but changes the recorded crop.
        var altered = trace.Inputs.ToList();
        var original = altered[22].Captured;
        var eye = original.Right!;
        var padded = eye with { Height = eye.Height + 1, Gray = [..eye.Gray, ..new byte[eye.Width]] };
        altered[22] = altered[22] with { Captured = original with { Right = padded } };
        bool rejected = false;
        try { SamplePhase(c, trace with { Inputs = altered }, 0); }
        catch (InvalidDataException) { rejected = true; }
        check("zero phase rejects a changed crop with unchanged centre",
            rejected && PixelCentre(eye) == PixelCentre(padded));

        static bool Reflected(EyeImage a, EyeImage b) =>
            a.X + b.X + a.Width == VisualSensor.Width && a.Width == b.Width && a.Height == b.Height && a.Y == b.Y &&
            a.Gray.Select((level, i) => level == b.Pixel(b.X + b.Width - 1 - i % a.Width, b.Y + i / a.Width)).All(v => v);
        VerticalChecks(c, trace, times, reflected, opposite, Reflected, check);
        foreach (var layout in TimingLayouts().Where(l => l.Name is "T07" or "T08"))
        {
            var trial = c with { Layout = layout };
            var flight = Fly(trial);
            var prefix = SamplePhase(trial, flight, 0);
            var rows = VerticalWindows(ObservationTimes(trial, flight, null), prefix).ToArray();
            var prior = BoundWindows(rows, prefix).ToArray();
            bool consistent = prior[^1] is { Shift: not null, Above: null };
            EyeBounds[]? previous = null;
            foreach (int n in new[] { 128, 256, 512 })
            {
                var eyes = prefix.Frames.Select(f => EstimateEyes(f.Image, n, out _)).ToArray();
                var current = BoundWindows(rows, prefix, eyes).ToArray();
                consistent &= (previous == null || previous.Zip(eyes).All(p => p.First.Contains(p.Second))) &&
                    (n != 128 || current.SequenceEqual(prior)) &&
                    prior.Zip(current).All(p => p.Second.Shift != null && Nested(p.First.Shift, p.Second.Shift));
                prior = current;
                previous = eyes;
            }
            check($"{layout.Name} nested eye, stereo and drift intervals on the same delivered crops", consistent);
            var images = prefix.Frames.Select(f => f.Image).ToArray();
            var fits = Reconstruct(images, previous!);
            check($"{layout.Name} identical complete stereo histories admit both threshold outcomes",
                fits is { Crosses: true, Low: { } lo, High: { } hi } &&
                lo.Y == hi.Y && lo.HalfDisparityPerRadius == hi.HalfDisparityPerRadius &&
                lo.Reproduces(images) && hi.Reproduces(images) && lo.ShiftPx < hi.ShiftPx &&
                prior[^1].Shift is { } shift && shift.Contains(lo.ShiftPx) && shift.Contains(hi.ShiftPx));
            var shorter = Reconstruct(images[..23], previous![..23]);
            check($"{layout.Name} no crossing from two reconstructions below the threshold",
                shorter is { Crosses: false, Low.Above: false, High.Above: false });
            var cropped = images[12].Left!;
            images[12] = images[12] with { Left = cropped with { X = cropped.X + 1 } };
            bool different = !fits.Low!.Reproduces(images);
            var changed = cropped.Gray.ToArray();
            changed[0] ^= 1;
            images[12] = images[12] with { Left = cropped with { Gray = changed } };
            check($"{layout.Name} replay checks intervening crops and bytes outside both means",
                different && !fits.High!.Reproduces(images));
            images[12] = images[12] with { Right = null };
            bool gapRejected = false;
            try { Reconstruct(images, previous!); }
            catch (InvalidDataException) { gapRejected = true; }
            check($"{layout.Name} reject a missing intervening eye even with a cached bound", gapRejected);
        }
        var shifted = SamplePhase(c, trace, .375m);
        var reversed = SamplePhase(mirror, reflected, .375m);
        check("opposite subpixel offsets exchange the reflected left and right crops",
            shifted.Frames.Zip(reversed.Frames).All(p => Reflected(p.First.Image.Left!, p.Second.Image.Right!) &&
                Reflected(p.First.Image.Right!, p.Second.Image.Left!)) &&
            shifted.Frames.Zip(zero.Frames).All(p => p.First.CentreX - p.Second.CentreX == .375m) &&
            shifted.Frames.Zip(zero.Frames).Any(p => !SameExposure(p.First.Image, p.Second.Image)));
        var series = PhaseWindows(times, shifted).ToArray();
        var reverseSeries = PhaseWindows(opposite, reversed).ToArray();
        check("phase reflection preserves magnitude and threshold flips",
            series.Zip(reverseSeries).All(p => p.First.Flipped == p.Second.Flipped &&
                p.First.CameraOffsetPx == -p.Second.CameraOffsetPx &&
                Math.Abs(p.First.Synthetic!.SignedPx + p.Second.Synthetic!.SignedPx) < 1e-10m));

        PhaseWindow[] Gap(int i, bool left)
        {
            var changed = shifted.Frames.ToArray();
            var image = shifted.Frames[i].Image;
            changed[i] = changed[i] with { Image = left ? image with { Left = null } : image with { Right = null } };
            return PhaseWindows(times, shifted with { Frames = changed }).ToArray();
        }
        var gap = Gap(23, true);
        check("future loss leaves earlier readings intact and no gap can be filled with zero",
            gap.Take(8).SequenceEqual(series.Take(8)) &&
            gap.Skip(8).All(r => r is { MissingEyes: 1, Synthetic: null, BiasPx: null, Flipped: null }) &&
            Gap(11, false).All(r => r.Synthetic == null));

        var all = PhaseOffsets.SelectMany(offset => PhaseWindows(times, SamplePhase(c, trace, offset))).ToArray();
        var pooled = System.Text.Json.JsonSerializer.SerializeToElement(SummarizePhases(all, pool: true), Json);
        var missing = System.Text.Json.JsonSerializer.SerializeToElement(SummarizePhases(gap), Json);
        check("phase groups count the periodic endpoint once and exclude unavailable readings",
            all.Length == 9 * 17 && pooled.GetArrayLength() == 17 &&
            pooled[7].GetProperty("Samples").GetInt32() == 8 && pooled[7].GetProperty("Directions").GetInt32() == 1 &&
            pooled[7].GetProperty("Flips").GetInt32() == 2 &&
            missing[8].GetProperty("Unavailable").GetInt32() == 1 &&
            missing[8].GetProperty("ClearOpened").GetInt32() == 0 &&
            missing[8].GetProperty("MinPx").ValueKind == System.Text.Json.JsonValueKind.Null);

        var pose = trace.World[0].Aircraft with
            { Position = System.Numerics.Vector3.Zero, Attitude = System.Numerics.Quaternion.Identity };
        PhaseFrame Edge(decimal offset) => RasterizePhase(new(pose, new(-47.5f, -.5f, -48), null), .75f, offset);
        check("distinguish edge contact, clipped light and a missing eye",
            VisualSensor.Render(.9, 4.5, .75)!.X == 0 && !DiscClipped(.9, 4.5, .75) &&
            DiscClipped(3.5, 63.9, .75) && DiscClipped(95.9, 3.5, .75) &&
            Edge(0) is { ClippedEyes: 1, Image.Right: not null, Image.Left: not null } &&
            Edge(-.5m) is { ClippedEyes: 0, Image.Right: null, Image.Left: not null });

        Exposure Ambiguous(float x) => VisualSensor.Capture(0, pose.Position, pose.Attitude,
            new(x, -.5f, -48), .25f, false);
        var small = Ambiguous(.375f);
        check("a quarter-pixel centre difference can be invisible to both eyes",
            small is { Left.Width: 1, Right.Width: 1 } && SameExposure(small, Ambiguous(.625f)));
        var single = new EyeImage(31, 28, 1, 2, [50, 50]);
        var pair = new EyeImage(30, 28, 2, 2, [40, 120, 40, 120]);
        var reflectedPair = pair with { X = 64, Gray = [120, 40, 120, 40] };
        check("two-row estimate uses only the intensity difference and reflects horizontally",
            SymmetricSpot.Estimate(pair) is double x && x > 31 && x < 31.5 &&
            SymmetricSpot.Estimate(pair with { Gray = [100, 180, 100, 180] }) == x &&
            Math.Abs(SymmetricSpot.Estimate(reflectedPair)!.Value + x - 96) < 1e-10 &&
            SymmetricSpot.Estimate(single) == 31.5);
        check("saturation, asymmetry, missing images and border contact have no symmetric estimate",
            SymmetricSpot.Estimate(null) == null && SymmetricSpot.Estimate(pair with { X = 0 }) == null &&
            SymmetricSpot.Estimate(pair with { Gray = [255, 10, 255, 10] }) == null &&
            SymmetricSpot.Estimate(pair with { Gray = [40, 120, 41, 120] }) == null);
        var spot = SpotWindows(times, zero).ToArray();
        var modified = zero.Frames.ToArray();
        modified[23] = modified[23] with { Image = modified[23].Image with { Right = null } };
        var interrupted = SpotWindows(times, zero with { Frames = modified }).ToArray();
        check("pixel probe retains the baseline and excludes later missing inputs",
            spot.Zip(times).All(p => p.First.MomentBiasPx == p.Second.BiasPx) &&
            spot[7] is { Above: false, SingleColumnEyes: 0, UnsupportedEyes: 0 } &&
            interrupted.Take(8).SequenceEqual(spot.Take(8)) &&
            interrupted.Skip(8).All(r => r is { UnsupportedEyes: 1, SignedPx: null, Above: null }));
        modified[23] = modified[23] with { Image = modified[23].Image with { Right = single } };
        check("single-column fallback remains visible in the prefix count",
            SpotWindows(times, zero with { Frames = modified }).Last() is
                { SingleColumnEyes: 1, UnsupportedEyes: 0, SignedPx: not null });
    }
}
