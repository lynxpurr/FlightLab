using FlightLab;
using System.Numerics;
using System.Text;
using System.Text.Json;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    sealed record VisibleFrames(int First, int Last, int Preview);

    // Use delivery ticks, not capture time or closest approach. Prefer a
    // complete binocular image with a little margin around the bright disc.
    static VisibleFrames? VisibleRange(IEnumerable<(int Tick, Exposure? Image)> frames)
    {
        static bool Interior(EyeImage? p) => p != null && p.X >= 3 && p.Y >= 3 &&
            p.X + p.Width <= VisualSensor.Width - 3 && p.Y + p.Height <= VisualSensor.Height - 3;
        VisibleFrames? range = null;
        (int Eyes, bool Interior, int Light) best = default;
        foreach (var (tick, image) in frames)
        {
            var left = image?.Left;
            var right = image?.Right;
            if (left == null && right == null) continue;
            var rank = (left != null && right != null ? 2 : 1, Interior(left) && Interior(right),
                (left?.Gray.Sum(v => (int)v) ?? 0) + (right?.Gray.Sum(v => (int)v) ?? 0));
            bool better = rank.CompareTo(best) > 0;
            if (better) best = rank;
            range = new(range?.First ?? tick, tick, better || range == null ? tick : range.Preview);
        }
        return range;
    }

    // Derive the horizontal right axis independently for each flight. Keep
    // projected velocity independent of sampling, position and time differences.
    readonly record struct RoutePoint(double OffsetM, double VelocityMps);
    static RoutePoint[] RouteSeries(AvoidTrace trace)
    {
        var start = trace.World[0].Aircraft;
        double vx = start.Velocity.X, vz = start.Velocity.Z;
        double speed = Math.Sqrt(vx * vx + vz * vz);
        if (!(speed > 0)) throw new InvalidDataException("AF-04 missing initial course");
        double Right(Vector3 v) => (vx * v.Z - vz * v.X) / speed;
        return trace.World.Select((frame, tick) =>
        {
            var a = frame.Aircraft;
            if (a.Tick != tick) throw new InvalidDataException("AF-04 discontinuous route");
            return new RoutePoint(Right(a.Position - start.Position), Right(a.Velocity));
        }).ToArray();
    }

    static object RouteSummary(AvoidTrace trace, RoutePoint[] route)
    {
        var last = route[^1];
        bool complete = trace.Run.End == OpenEnd.Complete && trace.Run.Steps >= 120;
        return new
        {
            PeakM = route.Max(p => Math.Abs(p.OffsetM)),
            LastSecondM = complete ? Math.Abs(last.OffsetM) - Math.Abs(route[^121].OffsetM) : (double?)null,
            Outward = complete ? last.OffsetM * last.VelocityMps > 0 : (bool?)null
        };
    }

    sealed record ReturnContrast(AvoidPair Pair, CommonCost Cost);

    // Observer only. Compare the first eight delivered windows with every
    // non-overlapping eight-window suffix, without moving the actual decision.
    sealed record BearingPreview(int Tick, decimal ChangePx);
    static BearingPreview[]? PreviewBearing(AvoidCase c, AvoidTrace trace)
    {
        if (c.Bearing == BearingMode.Rate || !UsesDrift(c.Bearing) || c.View != ViewMode.Full) return null;
        var centres = new List<decimal>();
        var points = new List<BearingPreview>();
        foreach (var d in trace.Inputs.Skip(1))
        {
            if (d.Request.Tick > DecisionTick(c.Bearing) || d.Delivered is not { Left: { } left, Right: { } right }) break;
            centres.Add(((decimal)left.X + (decimal)right.X) / 2);
            if (centres.Count < 16) continue;
            decimal change = Math.Abs(centres.Take(8).Average() - centres.TakeLast(8).Average());
            points.Add(new(d.Request.Tick, change));
        }
        return points.ToArray();
    }

    // Observer coordinates are for plotting only. The two eye panels show
    // the previously captured pixels actually delivered at this decision.
    static object AvoidPlot(AvoidCase c, AvoidTrace trace, AvoidTrace? control, RouteResult? metrics = null,
        ReturnContrast? alternate = null, ReturnContrast? drift = null, ReturnContrast? early = null)
    {
        var origin = Start(c.Heading);
        float[] Point(Vector3 p) => [Vector3.Dot(p - origin.Pos, origin.Nose), Vector3.Dot(p - origin.Pos, origin.Right)];
        // Compare at exactly the last common physics step, including partial
        // terminal windows. A completed run can be longer than its baseline.
        var pair = control == null ? null : CompareAvoid(trace, control);
        float Offset(AvoidTrace run, int step) =>
            Math.Abs(Vector3.Dot(run.World[step].Aircraft.Position - origin.Pos, origin.Right));
        var comparison = pair == null ? null : new
        {
            pair.FirstPulse, pair.FirstAction, pair.LastCommonStep,
            CurrentM = Offset(trace, pair.LastCommonStep),
            OriginalM = c.Assisted ? (float?)null : Offset(control!, pair.LastCommonStep),
            ControlM = Offset(control!, pair.LastCommonStep)
        };
        var route = RouteSeries(trace);
        var path = trace.World.Select((f, i) => new
        {
            T = i, P = new[] { Vector3.Dot(f.Aircraft.Position - origin.Pos, origin.Nose), route[i].OffsetM },
            O = f.Centre == null ? null : Point(f.Centre.Value), route[i].VelocityMps
        });
        static int[]? Flow(EyeReading? reading) => reading?.Flow is PixelShift shift ? [shift.X, shift.Y] : null;
        var frames = trace.Inputs.Select((d, n) =>
            (d.Request.Tick, Image: n == 0 ? null : trace.Inputs[n - 1].Captured)).ToArray();
        var inputs = trace.Inputs.Select((d, n) =>
        {
            var image = frames[n].Image;
            return new
            {
                T = image?.Tick, L = image?.Left, R = image?.Right, U = Flow(d.Delivered?.Left), V = Flow(d.Delivered?.Right),
                EdgeL = d.Delivered?.Left?.EdgeX, EdgeR = d.Delivered?.Right?.EdgeX,
                X = d.Signal[0], Y = d.Signal[1], Direction = d.Pulses[0] - d.Pulses[1],
                Motion = d.Pulses[2] - d.Pulses[3], d.Applied.Roll, d.Applied.Yaw,
                AssistYaw = trace.Headings?[n].Correction,
                Delta = d.Brain == null ? null : Enumerable.Range(0, d.Pulses.Length)
                    .Where(i => d.Brain.Counts[i] != d.Pulses[i])
                    .Select(i => new[] { i, d.Pulses[i], d.Brain.Counts[i] }).ToArray()
            };
        });
        return new { Layout = c.Layout.Name, c.Layout.Radius, c.Heading,
            Variant = c.Label(), Control = control == null ? null : c.Baseline().Label(),
            c.Driver, c.View, trace.Run, trace.Bearings, Preview = PreviewBearing(c, trace), ReturnContrast = alternate,
            DriftContrast = drift, EarlyContrast = early, DecisionTick = trace.Bearings == null ? (int?)null : DecisionTick(c.Bearing),
            Comparison = comparison, Visible = VisibleRange(frames), Route = RouteSummary(trace, route), Metrics = metrics,
            Path = path.ToArray(), Inputs = inputs.ToArray() };
    }

    static void AvoidReport(string root, AvoidIndex batch, List<object> flights, RouteScore[]? routeScores)
    {
        var template = File.ReadAllText(Path.Combine(root, "tests", "AvoidancePage.html"));
        var parts = template.Split("__AF04__");
        if (parts.Length != 2) throw new InvalidDataException("AF-04 report data placeholder");
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-report-{Guid.NewGuid():N}"));
        string file = Path.Combine(dir.FullName, "index.html");
        // Stream the complete 120 Hz archive once rather than materializing
        // multiple copies of a large inline JavaScript object.
        using (var output = File.Open(file, FileMode.CreateNew))
        {
            output.Write(Encoding.UTF8.GetBytes(parts[0]));
            JsonSerializer.Serialize(output, new
            {
                batch.Format, batch.PlanHash, batch.Neural, batch.Scores, batch.Bearing, batch.Timing, batch.Rate,
                RouteScores = routeScores, Flights = flights
            }, Json);
            output.Write(Encoding.UTF8.GetBytes(parts[1]));
        }
        Console.WriteLine($"AF-04 report: {file}");
    }
}
