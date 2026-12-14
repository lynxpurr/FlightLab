using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;

static partial class TwinBatch
{
    static void Report(string root, Dictionary<Trial, Trace> runs, Results result, Resources profile, string digest)
    {
        object Curve(Seat seat, Trial test, Trial control, Difference effect)
        {
            var a = runs[test];
            var b = runs[control];
            float[] distance = Enumerable.Range(0, PairSteps + 1).Select(i =>
                Vector3.Distance(a.At(seat, i).Position, b.At(seat, i).Position)).ToArray();
            float[] yaw = a.Log(seat).Zip(b.Log(seat), (x, y) => x.Applied.Yaw - y.Applied.Yaw).ToArray();
            return new { Effect = effect, Distance = distance, Yaw = yaw };
        }
        var e = result.Effects;
        var feedback = new[] { Curve(Seat.A, Trial.Both, Trial.AOnly, e.FeedbackA),
            Curve(Seat.B, Trial.Both, Trial.BOnly, e.FeedbackB) };
        var presence = new[] { Curve(Seat.A, Trial.AOnly, Trial.Blind, e.PresenceA),
            Curve(Seat.B, Trial.BOnly, Trial.Blind, e.PresenceB) };
        var stats = profile.Trials.Select(p => new { Trial = p.Key, p.Value.Speed, p.Value.Seconds,
            p.Value.World.Latency, p.Value.World.CpuSeconds, p.Value.World.PeakBytes, p.Value.World.LogBytes });
        var contract = ExplorationBatch.Encode(new { result.Neural, Feedback = feedback, Presence = presence,
            PairSteps, WindowSteps, Stats = stats, profile.Alive, Hash = digest,
            DirectMatches = result.Neural && runs[Trial.Both].Frames.SequenceEqual(runs[Trial.Direct].Frames) });
        var page = File.ReadAllText(Path.Combine(root, "tests", "TwinPage.html"));
        string dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma03-report-{Guid.NewGuid():N}")).FullName;
        string path = Path.Combine(dir, "index.html");
        File.WriteAllText(path, page.Replace("__MA03__", contract));
        Console.WriteLine($"MA-03 report: {path}");
    }
}
