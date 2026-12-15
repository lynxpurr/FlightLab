using FlightLab;
using System.Text.Json;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    const string AvoidProtocol = "FLY-003/af-04-dev-v1";
    sealed record AvoidIndex(string Format, bool Neural, string PlanHash, string PairsHash, AvoidRun[] Runs);
    sealed record AvoidPair(string Test, string Control, int LastCommonStep, int? FirstPulse, int? FirstAction,
        int? FirstPosition, double? MinimumChangeM, bool SameWorld);

    static AvoidCase[] AvoidPlan(bool neural)
    {
        Pilot[] pilots = [Pilot.Zero, Pilot.Random, Pilot.Rule, Pilot.Continuous, Pilot.Direct, Pilot.Neural];
        return (from layout in AvoidLayout.All from h in new[] { 15, -15 }
                from driver in pilots.Take(neural ? 6 : 3) from view in Enum.GetValues<ViewMode>()
                select new AvoidCase(layout, h, driver, view)).ToArray();
    }

    static AvoidPair CompareAvoid(AvoidTrace x, AvoidTrace y)
    {
        var windows = x.Inputs.Zip(y.Inputs);
        var frames = x.World.Zip(y.World);
        int? First(Func<AvoidDecision, AvoidDecision, bool> differs) =>
            windows.Where(z => differs(z.First, z.Second)).Select(z => (int?)z.First.Request.Tick).FirstOrDefault();
        int? action = First((a, b) => a.Applied != b.Applied) + 1;
        int? position = frames.Where(z => z.First.Aircraft.Position != z.Second.Aircraft.Position)
            .Select(z => (int?)z.First.Aircraft.Tick).FirstOrDefault();
        if (position != null && !(action <= position)) throw new InvalidDataException("AF-04 position preceded action");
        return new(x.Run.Name, y.Run.Name, Math.Min(x.Run.Steps, y.Run.Steps),
            First((a, b) => !a.Pulses.SequenceEqual(b.Pulses)), action, position, x.Run.MinimumM - y.Run.MinimumM,
            x.World.SequenceEqual(y.World));
    }

    public static void Avoidance(string root, string mode, string? folder = null, string? source = null)
    {
        bool record = mode is "neural" or "check";
        if (mode is "neural" or "recompute" or "history" or "crossing" or "optics" && source == null) throw new InvalidDataException("Missing AF-02 source");
        var dir = Path.GetFullPath(folder ?? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-{Guid.NewGuid():N}"));
        bool neural = source != null;
        if (record)
        {
            var rel = Path.GetRelativePath(root, dir);
            if (Directory.Exists(dir) || neural && !Path.IsPathRooted(rel) &&
                !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Choose a new directory, outside the checkout for AF-04 neural data");
        }
        var model = source == null ? null : LandmarkCandidate.LoadFrozen(Path.GetFullPath(source));
        if (record)
        {
            Directory.CreateDirectory(dir);
            Console.WriteLine($"AF-04 records: {dir}");
            AvoidPass(root, dir, model, null, neural);
        }
        var saved = JsonSerializer.Deserialize<AvoidIndex>(File.ReadAllText(Path.Combine(dir, "summary.json")), Json)
            ?? throw new InvalidDataException("Missing AF-04 manifest");
        var plots = mode == "report" ? new List<object>() : null;
        var probes = mode == "history" ? new List<AvoidTrace>() : null;
        var crossing = mode is "crossing" or "optics" ? new Dictionary<AvoidCase, AvoidTrace>() : null;
        AvoidPass(root, dir, model, saved, mode == "recompute", plots, probes, crossing);
        if (mode == "optics") DiagnoseOptics(root, saved, crossing!);
        else if (crossing != null) DiagnoseCrossing(root, saved, model!, crossing);
        if (plots != null) AvoidReport(root, saved, plots);
        if (probes != null) ProbeHistory(root, saved, model!, probes);
    }

    static void AvoidPass(string root, string dir, LandmarkCandidate? model, AvoidIndex? saved, bool compute,
        List<object>? plots = null, List<AvoidTrace>? probes = null,
        Dictionary<AvoidCase, AvoidTrace>? crossing = null)
    {
        bool neural = model != null;
        var cases = AvoidPlan(neural);
        string summary = Path.Combine(dir, "summary.json");
        string pairsFile = Path.Combine(dir, "pairs.json");
        string planFile = Path.Combine(dir, "plan.json");
        var plan = Encode(new
        {
            Format = AvoidProtocol, Solver = Solver.Native, Hz = 120, WindowSteps, Steps = AvoidLayout.Steps,
            AircraftRadius = PairClock.Radius, Assist = "height-speed-v1", Encoding = "disc-repulsion-v1",
            Camera = new { VisualSensor.Width, VisualSensor.Height, VisualSensor.Focal, VisualSensor.BaselineM,
                VisualSensor.Period, VisualSensor.Delay, VisualSensor.Search, VisualSensor.HalfPatch },
            Seed = 63002, Network = model?.Network, Candidate = neural ? FrozenCandidate : null,
            SourcePlan = neural ? FrozenPlan : null, Cases = cases
        });
        if (saved == null) File.WriteAllText(planFile, plan);
        else if (saved.Format != AvoidProtocol || saved.Neural != neural || File.ReadAllText(planFile) != plan ||
            Hash(planFile) != saved.PlanHash || Hash(pairsFile) != saved.PairsHash ||
            !saved.Runs.Select(r => r.Name).SequenceEqual(cases.Select(c => c.Name())) ||
            !Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(
                cases.Select(c => c.Name() + ".jsonl").Concat(["summary.json", "plan.json", "pairs.json"])))
            throw new InvalidDataException("AF-04 plan, source or inventory mismatch");
        using var worker = compute ? new LandmarkBrain(root) : null;
        if (worker != null && worker.Profile != model!.Network) throw new InvalidDataException("AF-04 network identity");
        var runs = new List<AvoidRun>();
        var pairs = new List<AvoidPair>();
        var sessions = new HashSet<Guid> { Guid.Empty };
        var block = new Dictionary<AvoidCase, AvoidTrace>();
        foreach (var c in cases)
        {
            if (c is { Driver: Pilot.Zero, View: ViewMode.Blind }) block.Clear();
            var trace = AvoidFlight(root, dir, c, saved?.Runs[runs.Count], model, worker);
            if (!sessions.Add(trace.Run.Session)) throw new InvalidDataException("AF-04 repeated session");
            runs.Add(trace.Run);
            block.Add(c, trace);
            plots?.Add(AvoidPlot(c, trace));
            if (c.Layout.Name == "Crossing" && c.Driver is Pilot.Neural or Pilot.Direct)
                crossing?.Add(c, trace);
            if (trace.Run.CountDifferences > 0) probes?.Add(trace);
            if (c.View != ViewMode.Blind)
            {
                var blind = CompareAvoid(trace, block[c with { View = ViewMode.Blind }]);
                if ((c.Layout.Radius == 0 || c.Driver is Pilot.Zero or Pilot.Random) && !blind.SameWorld)
                    throw new InvalidDataException("AF-04 changed an open-loop control");
                pairs.Add(blind);
                if (c.View == ViewMode.Full) pairs.Add(CompareAvoid(trace, block[c with { View = ViewMode.Image }]));
            }
            if (c.Driver == Pilot.Neural) pairs.Add(CompareAvoid(trace, block[c with { Driver = Pilot.Direct }]));
        }
        worker?.Close();
        string results = Encode(pairs);
        if (saved == null) File.WriteAllText(pairsFile, results);
        var index = Encode(new AvoidIndex(AvoidProtocol, neural, Hash(planFile), Hash(pairsFile), runs.ToArray()));
        if (saved == null) File.WriteAllText(summary, index);
        else if (File.ReadAllText(summary) != index || File.ReadAllText(pairsFile) != results)
            throw new InvalidDataException("AF-04 changed summary or comparisons");
        string method = saved == null ? "recorded" : compute ? "recomputed" : "offline";
        int windows = runs.Where(r => r.Name.Contains("-Neural-")).Sum(r => r.Windows);
        Console.WriteLine($"PASS AF-04 {method}: {runs.Count} flights, {runs.Sum(r => r.Steps)} steps, " +
            $"{windows} neural windows, {runs.Count(r => r.End == OpenEnd.Contact)} contacts");
    }
}
