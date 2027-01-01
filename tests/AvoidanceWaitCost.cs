using FlightLab;
using System.Text.Json;

static partial class ExplorationBatch
{
    const string CostProtocol = "FLY-003/af-04-wait-cost-dev";
    const string CostRegistration = "37F791A5FA9E50B2F19A57219702BDAB8CF88BCF18F0D4EA8DECA1CAD090EC9B";
    sealed record WaitCostRow(int Window, AvoidRun Run, int? RecoveredStep, double LossVs23M,
        double? LossVsPreviousM, CommonCost Vs23);
    sealed record WaitCostIndex(string Format, string Registration, string SourceHash, WaitCostRow[] Rows);

    public static void WaitCosts(string root, string source, string frozen, string folder, bool record)
    {
        string dir = Path.GetFullPath(folder);
        bool Inside(string parent)
        {
            var relative = Path.GetRelativePath(parent, dir);
            return !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        if (record && (Directory.Exists(dir) || File.Exists(dir) || Inside(root) || Inside(source) || Inside(frozen)))
            throw new IOException("Use a fresh external directory for fixed waits");
        string manifest = Path.Combine(source, "summary.json");
        var prior = JsonSerializer.Deserialize<AvoidIndex>(File.ReadAllText(manifest), Json);
        if (prior?.Format != RateProtocol || Hash(Path.Combine(root, "docs", "flybrain-wait-cost-plan.md")) != CostRegistration)
            throw new InvalidDataException("AF-04 fixed waits require v6 and the frozen development plan");
        var model = LandmarkCandidate.LoadFrozen(Path.GetFullPath(frozen));
        var traces = new Dictionary<AvoidCase, AvoidTrace>();
        AvoidPass(root, source, model, prior, false, RateProtocol, diagnostic: traces);
        string hash = Hash(manifest);
        var cases = BearingPlan(rate: true).Where(c => c.Bearing == BearingMode.Wait && c.Driver == Pilot.Direct &&
            c.View == ViewMode.Full && Conflict(c.Layout)).ToArray();
        if (cases.Length != 8) throw new InvalidDataException("AF-04 fixed wait directions");
        var references = cases.ToDictionary(c => c, c => RouteReference(c.Layout, c.Heading));
        string file = Path.Combine(dir, "summary.json");
        if (record)
        {
            Directory.CreateDirectory(dir);
            var captured = Pass(null);
            using var stream = File.Open(file, FileMode.CreateNew);
            JsonSerializer.Serialize(stream, captured, Json);
        }
        var saved = JsonSerializer.Deserialize<WaitCostIndex>(File.ReadAllText(file), Json);
        if (saved == null || saved.Format != CostProtocol || saved.Registration != CostRegistration ||
            saved.SourceHash != hash || saved.Rows.Length != 80)
            throw new InvalidDataException("AF-04 fixed wait identity");
        var expected = Enumerable.Range(23, 10).Select(n => $"W{n}").Append("summary.json");
        if (!Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(expected))
            throw new InvalidDataException("AF-04 fixed wait inventory");
        var replay = Pass(saved);
        if (File.ReadAllText(file) != Encode(replay)) throw new InvalidDataException("AF-04 fixed wait metrics");
        Console.WriteLine($"PASS AF-04 fixed waits: {replay.Rows.Length} direct flights, " +
            $"{replay.Rows.Sum(r => r.Run.Steps)} steps, {replay.Rows.Count(r => r.RecoveredStep != null)} recovered");
        Console.WriteLine($"AF-04 wait cost: {file}");

        WaitCostIndex Pass(WaitCostIndex? index)
        {
            var rows = new List<WaitCostRow>();
            var sessions = prior.Runs.Select(r => r.Session).Append(Guid.Empty).ToHashSet();
            for (int n = 23; n <= 32; n++)
            {
                string block = Path.Combine(dir, $"W{n}");
                if (index == null) Directory.CreateDirectory(block);
                else if (!Directory.EnumerateFileSystemEntries(block).Select(Path.GetFileName).ToHashSet()
                    .SetEquals(cases.Select(c => c.Name() + ".jsonl")))
                    throw new InvalidDataException($"AF-04 fixed wait file set W{n}");
                foreach (var c in cases)
                {
                    var wait = traces[c];
                    var baseline = traces[c with { Bearing = BearingMode.Wait23 }];
                    var trace = AvoidFlight(root, block, c, index?.Rows[rows.Count].Run, model, null, RouteSteps, n);
                    if (!sessions.Add(trace.Run.Session)) throw new InvalidDataException("AF-04 reused wait session");
                    RequireCommonCrops(wait, trace, n);
                    var pair = CompareAvoid(trace, wait);
                    if (pair.FirstPulse < n * 6 || pair.FirstAction <= n * 6 ||
                        !trace.World.Take(n * 6 + 1).SequenceEqual(wait.World.Take(n * 6 + 1)) ||
                        trace.Bearings!.Any(s => s.Waiting != (s.Tick < n * 6) || s.Waiting != s.Suppressed))
                        throw new InvalidDataException($"AF-04 fixed wait clock W{n}");
                    var result = MeasureRoute(c, trace, references[c], baseline);
                    if (n is 23 or 32)
                    {
                        var endpoint = n == 23 ? baseline : wait;
                        if (CompareAvoid(trace, endpoint) is not { SameWorld: true, FirstPulse: null, FirstAction: null } ||
                            endpoint.Run.MinimumM != trace.Run.MinimumM ||
                            MeasureRoute(c, endpoint, references[c], null).RecoveredStep != result.RecoveredStep)
                            throw new InvalidDataException($"AF-04 fixed wait endpoint W{n}");
                    }
                    double gap = trace.Run.MinimumM!.Value;
                    rows.Add(new(n, trace.Run, result.RecoveredStep, baseline.Run.MinimumM!.Value - gap,
                        n == 23 ? null : rows[^cases.Length].Run.MinimumM - gap, result.Comparison!));
                }
            }
            return new(CostProtocol, CostRegistration, hash, rows.ToArray());
        }
    }
}
