using FlightLab;
using System.Numerics;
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

    // Observer coordinates are for plotting only. The two eye panels show
    // the previously captured pixels actually delivered at this decision.
    static object AvoidPlot(AvoidCase c, AvoidTrace trace, AvoidTrace? original)
    {
        var origin = Start(c.Heading);
        float[] Point(Vector3 p) => [Vector3.Dot(p - origin.Pos, origin.Nose), Vector3.Dot(p - origin.Pos, origin.Right)];
        // Compare at exactly the last common physics step, including partial
        // terminal windows. A completed run can be longer than its baseline.
        var pair = original == null ? null : CompareAvoid(trace, original);
        float Offset(AvoidTrace run, int step) =>
            Math.Abs(Vector3.Dot(run.World[step].Aircraft.Position - origin.Pos, origin.Right));
        var comparison = pair == null ? null : new
        {
            pair.FirstPulse, pair.FirstAction, pair.LastCommonStep,
            CurrentM = Offset(trace, pair.LastCommonStep),
            OriginalM = Offset(original!, pair.LastCommonStep)
        };
        var path = trace.World.Where(f => f.Aircraft.Tick % WindowSteps == 0 ||
            f.Aircraft.Tick == trace.Run.ClosestStep || f.Aircraft.Tick == pair?.LastCommonStep || f.Aircraft.End != null).Select(f =>
                new { T = f.Aircraft.Tick, P = Point(f.Aircraft.Position), O = f.Centre == null ? null : Point(f.Centre.Value) });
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
                X = d.Signal[0], Y = d.Signal[1], d.Applied.Roll, d.Applied.Yaw,
                Delta = d.Brain == null ? null : Enumerable.Range(0, d.Pulses.Length)
                    .Where(i => d.Brain.Counts[i] != d.Pulses[i])
                    .Select(i => new[] { i, d.Pulses[i], d.Brain.Counts[i] }).ToArray()
            };
        });
        return new { Layout = c.Layout.Name, c.Layout.Radius, c.Heading, c.Variant, c.Driver, c.View, trace.Run,
            Comparison = comparison, Visible = VisibleRange(frames), Path = path.ToArray(), Inputs = inputs.ToArray() };
    }

    static void AvoidReport(string root, AvoidIndex batch, List<object> flights)
    {
        var template = File.ReadAllText(Path.Combine(root, "tests", "AvoidancePage.html"));
        var data = Encode(new { batch.Format, batch.PlanHash, batch.Neural, batch.Scores, Flights = flights });
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-report-{Guid.NewGuid():N}"));
        string file = Path.Combine(dir.FullName, "index.html");
        File.WriteAllText(file, template.Replace("__AF04__", data));
        Console.WriteLine($"AF-04 report: {file}");
    }
}
