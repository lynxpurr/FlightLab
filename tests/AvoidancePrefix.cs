using FlightLab;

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

    static void DiagnosePrefixes(Dictionary<AvoidCase, AvoidTrace> traces)
    {
        var rows = new List<(bool Conflict, decimal[] Changes)>();
        foreach (var (c, trace) in traces.Where(p => p.Key.Bearing == BearingMode.Drift))
        {
            var preview = PreviewBearing(c, trace)!;
            var centres = new List<decimal>();
            var changes = new List<decimal>();
            for (int n = 1; n <= 32; n++)
            {
                var image = trace.Inputs[n - 1].Captured;
                var input = trace.Inputs[n];
                int tick = n * Exploration.WindowSteps;
                if (image.Tick != tick - VisualSensor.Delay || input.Request.Tick != tick ||
                    input.Delivered?.Tick != image.Tick || image.Left == null || image.Right == null)
                    throw new InvalidDataException($"AF-04 stereo or delivery mismatch {c.Name()} {n}");
                centres.Add((PixelCentre(image.Left) + PixelCentre(image.Right)) / 2);
                if (n < 16) continue;
                decimal change = Math.Abs(centres.Take(8).Sum() - centres.Skip(n - 8).Sum()) / 8;
                if (preview[n - 16].Tick != tick || Math.Abs(preview[n - 16].ChangePx - change) > 1e-10m)
                    throw new InvalidDataException($"AF-04 preview mismatch {c.Name()} {n}");
                changes.Add(change);
            }
            var gate = trace.Bearings!;
            if (preview.Length != 17 || gate.Take(32).Any(b => !b.Waiting || !b.Suppressed || b.ChangePx != null) ||
                gate[32].Waiting || gate[32].ChangePx != preview[^1].ChangePx ||
                gate[32].Suppressed != (changes[^1] > DriftLimit))
                throw new InvalidDataException($"AF-04 v4 decision mismatch {c.Name()}");
            if (c.Driver != Pilot.Neural) continue;
            rows.Add((Conflict(c.Layout), changes.ToArray()));
            Console.WriteLine($"{c.Name()} observer 22={changes[6]:F6} 23={changes[7]:F6} " +
                $"decision 32={changes[^1]:F6} suppressed={gate[32].Suppressed}");
        }
        Console.WriteLine("window exposure delivery conflict>0.35 clear<=0.35 (post hoc, 8 directions each)");
        for (int i = 0; i < 17; i++)
        {
            int tick = (i + 16) * Exploration.WindowSteps;
            int missed = rows.Count(r => r.Conflict && r.Changes[i] > DriftLimit);
            int extra = rows.Count(r => !r.Conflict && r.Changes[i] <= DriftLimit);
            Console.WriteLine($"{i + 16} {tick - VisualSensor.Delay} {tick} {missed} {extra}");
        }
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
        Console.WriteLine($"PASS AF-04 v4 {traces.Keys.Count(c => c.Bearing == BearingMode.Drift) * 17} grayscale checks");
    }
}
