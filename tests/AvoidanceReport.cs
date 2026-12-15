using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    // Observer coordinates are for plotting only. The two eye panels show
    // the previously captured pixels actually delivered at this decision.
    static object AvoidPlot(AvoidCase c, AvoidTrace trace)
    {
        var origin = Start(c.Heading);
        float[] Point(Vector3 p) => [Vector3.Dot(p - origin.Pos, origin.Nose), Vector3.Dot(p - origin.Pos, origin.Right)];
        var path = trace.World.Where(f => f.Aircraft.Tick % WindowSteps == 0 ||
            f.Aircraft.Tick == trace.Run.ClosestStep || f.Aircraft.End != null).Select(f =>
                new { T = f.Aircraft.Tick, P = Point(f.Aircraft.Position), O = f.Centre == null ? null : Point(f.Centre.Value) });
        static int[]? Flow(EyeReading? reading) => reading?.Flow is PixelShift shift ? [shift.X, shift.Y] : null;
        var inputs = trace.Inputs.Select((d, n) =>
        {
            var image = n == 0 ? null : trace.Inputs[n - 1].Captured;
            return new
            {
                T = image?.Tick, L = image?.Left, R = image?.Right, U = Flow(d.Delivered?.Left), V = Flow(d.Delivered?.Right),
                X = d.Signal[0], Y = d.Signal[1], d.Applied.Roll, d.Applied.Yaw,
                Delta = d.Brain == null ? null : Enumerable.Range(0, d.Pulses.Length)
                    .Where(i => d.Brain.Counts[i] != d.Pulses[i])
                    .Select(i => new[] { i, d.Pulses[i], d.Brain.Counts[i] }).ToArray()
            };
        });
        return new { Layout = c.Layout.Name, c.Layout.Radius, c.Heading, c.Driver, c.View, trace.Run,
            Path = path.ToArray(), Inputs = inputs.ToArray() };
    }

    static void AvoidReport(string root, AvoidIndex batch, List<object> flights)
    {
        var template = File.ReadAllText(Path.Combine(root, "tests", "AvoidancePage.html"));
        var data = Encode(new { batch.PlanHash, batch.Neural, Flights = flights });
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-report-{Guid.NewGuid():N}"));
        string file = Path.Combine(dir.FullName, "index.html");
        File.WriteAllText(file, template.Replace("__AF04__", data));
        Console.WriteLine($"AF-04 report: {file}");
    }
}
