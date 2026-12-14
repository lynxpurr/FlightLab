using FlightLab;
using static FlightLab.Exploration;

static partial class EncounterBatch
{
    sealed record DirectStats(int Equal, int Total, int DifferentCounts, int Windows);
    static DirectStats DirectComparison(Dictionary<Trial, History> runs)
    {
        var neural = runs.Values.Where(r => r.Case.Driver == Driver.Neural).ToArray();
        int equal = neural.Count(r => r.Frames.SequenceEqual(runs[r.Case with { Driver = Driver.Direct }].Frames));
        var windows = neural.SelectMany(r => r.Pilot).ToArray();
        return new(equal, neural.Length, windows.Count(w => !w.Pulses!.SequenceEqual(w.Brain!.Counts)), windows.Length);
    }

    static void Report(string root, Results result, Dictionary<Trial, History> runs, DirectStats direct, string hash)
    {
        var rows = result.Comparisons.Select(row =>
        {
            var scene = new EncounterScene(row.Heading, false);
            var trial = new Trial(row.Heading, row.Driver, Mode.Live);
            object Trace(Mode mode, Mode reference, Change change)
            {
                History Get(Mode m) => runs[trial with { Mode = m }];
                static float[] Reading(Command c)
                {
                    var marker = c.Marker!.Value.Spire;
                    return [marker.Azimuth, marker.Visible ? 1 : 0, c.Pulses![0] - c.Pulses[1], c.Applied.Yaw];
                }
                return new { Change = change, Test = Get(mode).Pilot.Select(Reading),
                    Reference = Get(reference).Pilot.Select(Reading) };
            }
            return new
            {
                row.Heading, row.Driver, scene.Pilot, row.FromPilot, row.FromNpc,
                Views = new[] { Trace(Mode.NpcPulse, Mode.Live, row.FromNpc.Peer),
                    Trace(Mode.PilotPulse, Mode.PilotControl, row.FromPilot.Return),
                    Trace(Mode.Live, Mode.Masked, row.Presence) }
            };
        });
        var payload = ExplorationBatch.Encode(new { Rows = rows, Direct = direct, Hash = hash, WindowSteps, PulseWindow });
        var page = File.ReadAllText(Path.Combine(root, "tests", "EncounterPage.html"));
        string dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma02-report-{Guid.NewGuid():N}")).FullName;
        string file = Path.Combine(dir, "index.html");
        File.WriteAllText(file, page.Replace("__MA02__", payload));
        Console.WriteLine($"MA-02 report: {file}");
    }
}
