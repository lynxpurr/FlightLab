using FlightLab;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    sealed record StageRow(string Batch, string Layout, bool Mirror, Driver Driver, Mode View, Trial Memory,
        string Name, string LogHash, int NeuralWindows, string? RepeatOf, Assessment Flight);

    static string PairName(Layout layout) => !layout.Mirror ? layout.Name :
        layout.Name == "Mirror" ? "Original" : layout.Name[..^"Mirror".Length];

    static object StageCounts(IEnumerable<StageRow> rows)
    {
        var group = rows.ToArray();
        var flights = group.Select(x => x.Flight).ToArray();
        var eligible = flights.Select(f => f.Events.After).OfType<AfterLoss>().ToArray();
        return new
        {
            Flights = group.Length, Repeats = group.Count(r => r.RepeatOf != null),
            Steps = flights.Sum(f => f.Steps), CompleteWindows = flights.Sum(f => f.Windows),
            TailSteps = flights.Sum(f => f.TailSteps), NeuralWindows = group.Sum(r => r.NeuralWindows),
            Outcomes = flights.CountBy(f => f.Outcome).ToDictionary(), Progress = flights.CountBy(f => f.Events.Progress).ToDictionary(),
            Separated = eligible.Length, RemainingWindows = eligible.Sum(a => a.RemainingWindows),
            ReturnA = eligible.Count(a => a.A != null), ReturnB = eligible.Count(a => a.B != null),
            MutualReturns = eligible.Count(a => a.Mutual != null), Reunions = flights.Count(f => f.Events.Scored),
            Sustained = flights.Count(f => f.Together.Sustained), PostSamples = flights.Count(f => f.AfterReunion != null),
            PostSustained = flights.Any(f => f.AfterReunion != null) ? flights.Count(f => f.AfterReunion?.Sustained == true) : (int?)null
        };
    }

    static Score OriginalScore(List<StageRow> rows)
    {
        var primary = rows.Where(r => r is { Batch: "holdout", Driver: Driver.Neural, View: Mode.Dual,
            Memory: Trial.Off or Trial.Both }).GroupBy(r => (r.Layout, r.Mirror));
        return PairedScore(primary.Select(pair =>
        {
            var off = pair.Single(r => r.Memory == Trial.Off).Flight;
            var both = pair.Single(r => r.Memory == Trial.Both).Flight;
            return new Orientation(pair.Key.Layout + (pair.Key.Mirror ? "Mirror" : ""),
                off.Events.Scored, both.Events.Scored, both.End != OpenEnd.Complete && both.End != off.End);
        }).ToList());
    }

    static string ReportDirectory(string root, string name, string? verify)
    {
        string folder = verify ?? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma04-{name}-{Guid.NewGuid():N}");
        if (verify == null) Directory.CreateDirectory(folder);
        return folder;
    }

    static string ReportFiles(string root, string name, string? verify, Dictionary<string, object> files) =>
        WriteReports(ReportDirectory(root, name, verify), verify != null, files);

    static string WriteReports(string folder, bool verify, Dictionary<string, object> files, params string[] extra)
    {
        if (verify && !Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).ToHashSet()
            .SetEquals(files.Keys.Concat(extra)))
            throw new InvalidDataException("MA-04 report inventory mismatch");
        var format = new JsonSerializerOptions(Json) { WriteIndented = true, NewLine = "\n" };
        foreach (var (file, value) in files)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, format);
            string path = Path.Combine(folder, file);
            if (!verify)
            {
                using var writer = File.Open(path, FileMode.CreateNew);
                writer.Write(bytes);
            }
            else if (!File.ReadAllBytes(path).SequenceEqual(bytes))
                throw new InvalidDataException($"MA-04 report differs {file}");
        }
        return folder;
    }

    static Index StageIndex(string dir, string stage)
    {
        var index = ReadIndex(dir);
        if (index.Stage != stage) throw new InvalidDataException($"Expected MA-04 {stage} archive");
        if (File.ReadAllText(Path.Combine(dir, "summary.json")) != Encode(index))
            throw new InvalidDataException("MA-04 noncanonical summary");
        return index;
    }

    public static void Stages(string root, string source, string[] directories, string? verify)
    {
        string[] stages = ["dual", "layouts", "holdout", "visibility"];
        var model = BaselineForPair(root, Path.GetFullPath(source), null);
        var rows = new List<StageRow>();
        var sources = new List<object>();
        foreach (var (stage, directory) in stages.Zip(directories))
        {
            string dir = Path.GetFullPath(directory);
            var index = StageIndex(dir, stage);
            string summary = Path.Combine(dir, "summary.json");
            sources.Add(new { stage, SummaryHash = Hash(summary), index.PlanHash, index.ResultsHash });
            int n = 0;
            StudyPass(root, stage, dir, model, index, false, inspect: episode =>
            {
                var c = episode.Case;
                var entry = index.Runs[n++];
                if (entry.Name != c.Name()) throw new InvalidDataException("MA-04 wrong stage row");
                var flight = Assess(episode);
                string? repeat = null;
                if (stage == "visibility" && c.Mode is Mode.Dual or Mode.Blind)
                {
                    var original = rows.Single(r => r.Batch == "layouts" && r.Name == entry.Name);
                    if (Encode(original.Flight) != Encode(flight))
                        throw new InvalidDataException($"MA-04 Shallow repeat differs {entry.Name}");
                    repeat = $"layouts/{entry.Name}";
                }
                rows.Add(new(stage, PairName(c.Layout), c.Layout.Mirror, c.Driver, c.Mode, c.Memory,
                    entry.Name, entry.Hash, entry.NeuralWindows, repeat, flight));
            });
            if (n != index.Runs.Length) throw new InvalidDataException("MA-04 incomplete stage table");
        }
        var pairs = rows.GroupBy(r => new { r.Batch, r.Layout, r.Driver, r.View, r.Memory }).Select(group =>
        {
            var original = group.Single(r => !r.Mirror);
            var mirror = group.Single(r => r.Mirror);
            return new { group.Key, Original = original.Name, Mirror = mirror.Name,
                OriginalOutcome = original.Flight.Outcome, MirrorOutcome = mirror.Flight.Outcome,
                Reunited = original.Flight.Events.Scored && mirror.Flight.Events.Scored };
        }).ToArray();
        var primary = StageCounts(rows.Where(r => r.Batch != "visibility"));
        var supplement = StageCounts(rows.Where(r => r.Batch == "visibility"));
        var score = OriginalScore(rows);
        var batches = rows.GroupBy(r => r.Batch).Select(g => new { Batch = g.Key, Counts = StageCounts(g) });
        var folder = ReportFiles(root, "stages", verify, new()
        {
            ["flights.json"] = rows, ["pairs.json"] = pairs,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-stages-v1", FrozenCandidate, FrozenPlan, Hz = 120, WindowSteps,
                Sources = sources, Batches = batches, Primary = primary, Supplement = supplement, Holdout = score
            }
        });
        Console.WriteLine($"MA-04 primary {Encode(primary)}");
        Console.WriteLine($"MA-04 supplement {Encode(supplement)}");
        Console.WriteLine($"MA-04 holdout Off {score.Lost + score.Shared}/8 Both {score.Gained + score.Shared}/8");
        Console.WriteLine($"PASS MA-04 stages {(verify == null ? "generated" : "verified")}: {folder}");
    }
}
