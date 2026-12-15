using FlightLab;
using static ExplorationBatch;

static partial class CompanionBatch
{
    // Sample the whole block on one clock. A contact may cut one flight short
    // between samples, so keep its terminal tick on the longer controls too.
    static void PlotGroup(StudyRun study, Dictionary<Condition, Episode> runs)
    {
        if (study.Tracks == null) return;
        var ticks = new HashSet<int>();
        foreach (var episode in runs.Values)
        {
            var frames = episode.Run.Frames;
            ticks.Add(frames[^1].Tick);
            ticks.Add(frames.MinBy(f => f.Gap.Metres)!.Tick);
        }
        foreach (var (condition, episode) in runs)
            study.Tracks.Add(condition.Name(), episode.Run.Frames.Where(f => f.Tick % 30 == 0 || ticks.Contains(f.Tick))
                .Select(f => new[] { f.Tick, f.A.Position.X, -f.A.Position.Z, f.B.Position.X, -f.B.Position.Z })
                .ToArray());
    }

    public static void Report(string root, string source, string[] directories)
    {
        var model = BaselineForPair(root, Path.GetFullPath(source), null);
        var stages = new Dictionary<string, object>();
        foreach (string path in directories)
        {
            string dir = Path.GetFullPath(path);
            var index = ReadIndex(dir);
            if (stages.ContainsKey(index.Stage)) throw new InvalidDataException("Duplicate MA-04 report stage");
            var tracks = new Dictionary<string, object>();
            var study = StudyPass(root, index.Stage, dir, model, index, false, tracks);
            stages.Add(index.Stage, new
            {
                study.Layouts, study.Results, Tracks = tracks, Summary = Hash(Path.Combine(dir, "summary.json")),
                index.PlanHash, Cases = index.Runs.Length, Windows = index.Runs.Sum(r => r.NeuralWindows)
            });
        }
        var template = File.ReadAllText(Path.Combine(root, "tests", "CompanionPage.html"));
        var report = template.Replace("__MA04__", Encode(stages));
        string folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma04-report-{Guid.NewGuid():N}")).FullName;
        string file = Path.Combine(folder, "index.html");
        File.WriteAllText(file, report);
        Console.WriteLine($"MA-04 report: {file}");
    }
}
