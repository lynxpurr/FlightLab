using FlightLab;
using System.Numerics;
using System.Text.Json;
using static FlightLab.VisualSensor;

static partial class ExplorationBatch
{
    // Observer-only diagnostic. Never send a pose, reference displacement
    // or match selected by its error to the pilot.
    sealed record Patch(int X, int Y, MatchStatus Status, PixelShift? Shift);
    sealed record OpticalProbe(double ReferenceX, bool TouchesBorder, Patch Center, Patch Left, Patch Right,
        double? PairedX);
    sealed record OpticalWindow(int Sample, int Delivery, OpticalProbe? Left, OpticalProbe? Right,
        double Offset, double Bearing, int SignedPulses, string BearingStatus);

    static double ProjectX(AvoidFrame frame, int sign)
    {
        var pose = frame.Aircraft;
        var v = Vector3.Transform(frame.Centre!.Value - pose.Position, Quaternion.Conjugate(pose.Attitude));
        if (-v.Z < 1) throw new InvalidDataException("AF-04 invalid projection");
        return Focal * (v.X - sign * BaselineM * .5) / -v.Z;
    }

    static OpticalProbe ProbePatches(EyeImage from, EyeImage to, EyeReading prior, EyeReading current, double reference)
    {
        static bool Border(EyeImage image) => image.X == 0 || image.Y == 0 ||
            image.X + image.Width == Width || image.Y + image.Height == Height;
        Patch At(int x)
        {
            int y = (int)prior.Y;
            var match = Match(from, to, x, y);
            return new(x, y, match.Status, match.Shift);
        }
        var center = At((int)prior.X);
        if (center.Shift != current.Flow) throw new InvalidDataException("AF-04 center mismatch");
        var left = At(from.X);
        var right = At(from.X + from.Width - 1);
        // Both sides of a growing disc are needed to cancel expansion.
        double? paired = left.X == right.X ? null : (left.Shift?.X + right.Shift?.X) / 2.0;
        return new(reference, Border(from) || Border(to), center, left, right, paired);
    }

    static object SummarizeMatches(OpticalProbe[] eyes, Func<OpticalProbe, double?> estimate)
    {
        var measured = eyes.Where(e => estimate(e).HasValue).ToArray();
        var errors = measured.Select(e => Math.Abs(estimate(e)!.Value - e.ReferenceX)).ToArray();
        return new
        {
            Total = eyes.Length, Measured = measured.Length, Missing = eyes.Length - measured.Length,
            MeanAbsoluteError = errors.Length == 0 ? (double?)null : errors.Average(),
            OverOnePixel = errors.Count(e => e > 1),
            WrongSign = measured.Count(e => estimate(e) * e.ReferenceX < 0)
        };
    }

    static object PatchSummary(OpticalProbe[] eyes)
    {
        var common = eyes.Where(e => e.PairedX != null && e.Center.Shift != null).ToArray();
        var recovered = eyes.Where(e => e.Center.Shift == null).ToArray();
        return new
        {
            Center = SummarizeMatches(eyes, e => e.Center.Shift?.X),
            Pair = SummarizeMatches(eyes, e => e.PairedX),
            CommonCenter = SummarizeMatches(common, e => e.Center.Shift?.X),
            CommonPair = SummarizeMatches(common, e => e.PairedX),
            PairWhenCenterMissing = SummarizeMatches(recovered, e => e.PairedX),
            CenterStatus = eyes.GroupBy(e => e.Center.Status).ToDictionary(g => g.Key, g => g.Count()),
            EdgeStatus = eyes.SelectMany(e => new[] { e.Left, e.Right }).GroupBy(p => p.Status)
                .ToDictionary(g => g.Key, g => g.Count())
        };
    }

    static void DiagnoseOptics(string root, AvoidIndex batch, Dictionary<AvoidCase, AvoidTrace> flights)
    {
        var rows = new List<object>();
        foreach (var (trial, trace) in flights)
        {
            if (trial is not { Driver: Pilot.Neural, View: ViewMode.Full }) continue;
            var windows = new List<OpticalWindow>();
            for (int i = 1; i < trace.Inputs.Count; i++)
            {
                var d = trace.Inputs[i];
                var image = trace.Inputs[i - 1].Captured;
                var left = d.Delivered?.Left;
                var right = d.Delivered?.Right;
                if (left == null || right == null) throw new InvalidDataException("Expected binocular crossing archive");
                double offset = (left.X + right.X - Width) / 2;
                int signed = d.Pulses[0] - d.Pulses[1];
                string status = signed != 0 ? "Encoded" : d.Signal[0] != 0 ? "RoundedToZero" :
                    Math.Abs(offset) >= 20 ? "OutsideTaper" : "Deadband";
                OpticalProbe? Probe(int sign)
                {
                    if (i < 2) return null;
                    var prior = trace.Inputs[i - 2].Captured;
                    var before = trace.Inputs[i - 1].Delivered!;
                    var dx = ProjectX(trace.World[image.Tick], sign) - ProjectX(trace.World[prior.Tick], sign);
                    return sign < 0 ? ProbePatches(prior.Left!, image.Left!, before.Left!, left, dx)
                        : ProbePatches(prior.Right!, image.Right!, before.Right!, right, dx);
                }
                windows.Add(new(image.Tick, d.Request.Tick, Probe(-1), Probe(1), offset, d.Signal[0], signed, status));
            }
            var eyes = windows.Skip(1).SelectMany(w => new[] { w.Left!, w.Right! }).ToArray();
            var summary = new
            {
                trace.Run.Name, trace.Run.Hash, Bearing = windows.GroupBy(w => w.BearingStatus)
                    .ToDictionary(g => g.Key, g => g.Count()),
                Interior = PatchSummary(eyes.Where(e => !e.TouchesBorder).ToArray()),
                Border = PatchSummary(eyes.Where(e => e.TouchesBorder).ToArray())
            };
            Console.WriteLine(Encode(summary));
            rows.Add(new { Summary = summary, Windows = windows });
        }
        if (rows.Count != 2) throw new InvalidDataException("Missing crossing direction");
        string folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-optics-{Guid.NewGuid():N}")).FullName;
        var file = Path.Combine(folder, "optics.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Format = "FLY-003/af-04-optics-v1", batch.PlanHash, batch.PairsHash,
            Reference = "Projected horizontal center displacement, pixels per sample", Rows = rows
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        Console.WriteLine($"PASS AF-04 optics: {file}");
    }
}
