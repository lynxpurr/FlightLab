using FlightLab;
using System.Numerics;

static partial class ExplorationBatch
{
    // Independent observer. Rebuild centres directly from the crops that
    // were exposed one window earlier, without calling VisualSensor.Read.
    static decimal PixelCentre(EyeImage eye)
    {
        int light = 0, moment = 0;
        if (eye.Width <= 0 || eye.Gray.Length != eye.Width * eye.Height)
            throw new InvalidDataException("AF-04 invalid crop");
        for (int i = 0; i < eye.Gray.Length; i++)
        {
            light += eye.Gray[i];
            moment += (i % eye.Width) * eye.Gray[i];
        }
        if (light == 0) throw new InvalidDataException("AF-04 unlit crop");
        return eye.X + .5m + (decimal)moment / light;
    }

    static decimal[] SignedPrefix(AvoidCase c, AvoidTrace trace, int last)
    {
        var preview = PreviewBearing(c, trace);
        if (preview == null || preview.Length != last - 15)
            throw new InvalidDataException($"AF-04 incomplete stereo history {c.Name()}");
        var centres = new List<decimal>();
        var shifts = new List<decimal>();
        for (int n = 1; n <= last; n++)
        {
            var image = trace.Inputs[n - 1].Captured;
            var input = trace.Inputs[n];
            int tick = n * Exploration.WindowSteps;
            if (image.Tick != tick - VisualSensor.Delay || input.Request.Tick != tick ||
                input.Delivered?.Tick != image.Tick || image.Left == null || image.Right == null ||
                trace.World[image.Tick].Aircraft.Tick != image.Tick || trace.Bearings![n].Tick != tick)
                throw new InvalidDataException($"AF-04 stereo or delivery mismatch {c.Name()} {n}");
            centres.Add((PixelCentre(image.Left) + PixelCentre(image.Right)) / 2);
            if (n < 16) continue;
            decimal shift = WindowShift(centres);
            if (preview[n - 16].Tick != tick || Math.Abs(preview[n - 16].ChangePx - Math.Abs(shift)) > 1e-10m)
                throw new InvalidDataException($"AF-04 preview mismatch {c.Name()} {n}");
            shifts.Add(shift);
        }
        var gate = trace.Bearings!;
        if (gate.Take(last).Any(b => !b.Waiting || !b.Suppressed || b.ChangePx != null) ||
            gate[last].Waiting || gate[last].ChangePx != preview[^1].ChangePx ||
            gate[last].Suppressed != (Math.Abs(shifts[^1]) > DriftLimit))
            throw new InvalidDataException($"AF-04 decision mismatch {c.Name()}");
        return shifts.ToArray();
    }

    static decimal WindowShift(List<decimal> centres) =>
        (centres.TakeLast(8).Sum() - centres.Take(8).Sum()) / 8;

    // A matching centre alone could conceal different images. Compare only
    // exposures already delivered by the earlier decision (0 through 132).
    static bool SameExposure(Exposure a, Exposure b)
    {
        static bool SameEye(EyeImage? x, EyeImage? y) => x == null || y == null ? x == y :
            x.X == y.X && x.Y == y.Y && x.Width == y.Width && x.Height == y.Height &&
            x.Gray.AsSpan().SequenceEqual(y.Gray);
        return a.Tick == b.Tick && SameEye(a.Left, b.Left) && SameEye(a.Right, b.Right);
    }

    // Offline observer only. Before rasterization, the left and right
    // projection offsets cancel when averaged. Match the camera pose at
    // exposure, not the later pose at delivery. Never feed this to a pilot.
    static Vector3 CameraTarget(AvoidFrame frame)
    {
        var a = frame.Aircraft;
        var target = frame.Centre ?? throw new InvalidDataException("AF-04 missing projection target");
        var p = Vector3.Transform(target - a.Position, Quaternion.Conjugate(a.Attitude));
        if (-p.Z < 1) throw new InvalidDataException("AF-04 projection behind camera");
        return p;
    }

    static double ProjectedCentre(AvoidFrame frame)
    {
        var p = CameraTarget(frame);
        return VisualSensor.Width * .5 + p.X * (VisualSensor.Focal / (double)-p.Z);
    }

    static double ProjectedShift(AvoidTrace trace, int delivered)
    {
        double Mean(int end) => Enumerable.Range(end - 8, 8)
            .Average(i => ProjectedCentre(trace.World[i * VisualSensor.Period]));
        return Mean(delivered) - Mean(8);
    }

    static double ProjectedChange(AvoidTrace trace, int delivered) => Math.Abs(ProjectedShift(trace, delivered));

    static decimal[] CheckedDrift(AvoidCase c, AvoidTrace trace, AvoidTrace? early)
    {
        var shifts = SignedPrefix(c, trace, 32);
        if (early == null) return shifts;
        var shorter = SignedPrefix(c with { Bearing = BearingMode.Early }, early, 23);
        if (!shorter.SequenceEqual(shifts.Take(8)) ||
            !early.Inputs.Take(23).Zip(trace.Inputs).All(p => SameExposure(p.First.Captured, p.Second.Captured)) ||
            !early.World.Take(139).SequenceEqual(trace.World.Take(139)))
            throw new InvalidDataException($"AF-04 divergent pre-decision history {c.Name()}");
        return shifts;
    }

    static void DiagnosePrefixes(Dictionary<AvoidCase, AvoidTrace> traces, bool timing)
    {
        var rows = new List<(bool Conflict, decimal[] Changes)>();
        int checks = 0;
        foreach (var (c, trace) in traces.Where(p => p.Key.Bearing == BearingMode.Drift))
        {
            var key = c with { Bearing = BearingMode.Early };
            var early = timing ? traces[key] : null;
            var changes = CheckedDrift(c, trace, early).Select(Math.Abs).ToArray();
            checks += changes.Length + (early == null ? 0 : 8);
            if (early != null && c.Driver == Pilot.Neural)
            {
                var pair = CompareAvoid(early, trace);
                Console.WriteLine($"{key.Name()} decision 23={changes[7]:F6} " +
                    $"suppressed={early.Bearings![23].Suppressed} vs Drift " +
                    $"first applied difference={pair.FirstAction?.ToString() ?? "none"}");
            }
            if (c.Driver != Pilot.Neural) continue;
            rows.Add((Conflict(c.Layout), changes));
            Console.WriteLine($"{c.Name()} observer 22={changes[6]:F6} 23={changes[7]:F6} " +
                $"decision 32={changes[^1]:F6} suppressed={trace.Bearings![32].Suppressed}");
            Console.WriteLine($"{c.Name()} observer only, continuous projection " +
                $"23={ProjectedChange(trace, 23):F6} 32={ProjectedChange(trace, 32):F6}");
        }
        Console.WriteLine("Drift window exposure delivery conflict>0.35 clear<=0.35 maxConflict minClear " +
            "(post hoc, 8 directions each)");
        for (int i = 0; i < 17; i++)
        {
            int tick = (i + 16) * Exploration.WindowSteps;
            var conflict = rows.Where(r => r.Conflict).Select(r => r.Changes[i]).ToArray();
            var clear = rows.Where(r => !r.Conflict).Select(r => r.Changes[i]).ToArray();
            Console.WriteLine($"{i + 16} {tick - VisualSensor.Delay} {tick} {conflict.Count(x => x > DriftLimit)} " +
                $"{clear.Count(x => x <= DriftLimit)} {conflict.Max():F6} {clear.Min():F6}");
        }
        if (!timing) DiagnoseG02(traces);
        Console.WriteLine($"PASS AF-04 {(timing ? "v5" : "v4")} {checks} grayscale checks");
    }

    static void DiagnoseG02(Dictionary<AvoidCase, AvoidTrace> traces)
    {
        var key = traces.Keys.Single(c => c.Name() == "G02-R-Neural-Full-Drift");
        var drift = traces[key];
        var immediate = traces[key with { Bearing = BearingMode.Off }];
        int step = drift.Run.ClosestStep!.Value;
        double offset = Math.Abs(RouteSeries(immediate)[step].OffsetM) - Math.Abs(RouteSeries(drift)[step].OffsetM);
        int FirstAction(AvoidTrace t) => t.World.First(f =>
            f.Aircraft.Applied.Roll != 0 || f.Aircraft.Applied.Yaw != 0).Aircraft.Tick;
        Console.WriteLine($"G02-R first lateral steps Return {FirstAction(immediate)}, Drift {FirstAction(drift)}; " +
            $"Return minus Drift absolute offset at {step}: {offset:F5} m, " +
            $"separate minimum gaps: {immediate.Run.MinimumM - drift.Run.MinimumM:F5} m");
    }
}
