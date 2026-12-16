using FlightLab;
using System.Text.Json;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    const string AvoidProtocol = "FLY-003/af-04-dev-v1";
    sealed record AvoidIndex(string Format, bool Neural, string PlanHash, string PairsHash, AvoidRun[] Runs)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public VariantScore[]? Scores { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? RoutesHash { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public BearingScore? Bearing { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public TimingScore? Timing { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public RateScore? Rate { get; init; }
    }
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
        bool record = mode is "neural" or "check" or "regression" or "holdout" or "route" or "bearing" or "timing" or "rate";
        var replay = mode == "precision" ? System.Diagnostics.Stopwatch.StartNew() : null;
        bool bearingDiagnostic = mode is "prefix" or "sampling" or "vertical" or "precision" or "rates";
        if (source == null && (mode is "rate-windows" or "adaptive" || bearingDiagnostic || record && mode != "check" ||
            mode is "recompute" or "history" or "crossing" or "optics" or "onset"))
            throw new InvalidDataException("Missing AF-02 source");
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
            string format = mode switch
            {
                "regression" => RegressionProtocol,
                "holdout" => HoldoutProtocol,
                "route" => RouteProtocol,
                "bearing" => BearingProtocol,
                "timing" => TimingProtocol,
                "rate" => RateProtocol,
                _ => AvoidProtocol
            };
            AvoidPass(root, dir, model, null, neural, format);
        }
        var saved = JsonSerializer.Deserialize<AvoidIndex>(File.ReadAllText(Path.Combine(dir, "summary.json")), Json)
            ?? throw new InvalidDataException("Missing AF-04 manifest");
        if (saved.Format != AvoidProtocol && mode is "optics" or "crossing" or "history")
            throw new InvalidDataException("Use the original AF-04 archive for v1 diagnostics");
        if (mode == "onset" && saved.Format != RouteProtocol)
            throw new InvalidDataException("Use the AF-04 v3 archive for onset diagnostics");
        if (mode == "rate-windows" && saved.Format != RateProtocol)
            throw new InvalidDataException("Use an AF-04 v6 archive for rate window diagnostics");
        if (bearingDiagnostic && saved.Format is not (BearingProtocol or TimingProtocol))
            throw new InvalidDataException("Use an AF-04 v4 or v5 archive for bearing diagnostics");
        if (mode == "adaptive" && saved.Format is not (BearingProtocol or TimingProtocol or RateProtocol))
            throw new InvalidDataException("Use AF-04 G, T or Q archives for adaptive diagnostics");
        var plots = mode == "report" ? new List<object>() : null;
        var probes = mode == "history" ? new List<AvoidTrace>() : null;
        var crossing = mode is "crossing" or "optics" ? new Dictionary<AvoidCase, AvoidTrace>() : null;
        var diagnostic = bearingDiagnostic || mode is "onset" or "rate-windows" or "adaptive" ? new Dictionary<AvoidCase, AvoidTrace>() : null;
        var routeScores = AvoidPass(root, dir, model, saved, mode == "recompute", saved.Format, plots, probes, crossing, diagnostic);
        if (mode == "adaptive") DiagnoseAdaptive(root, Hash(Path.Combine(dir, "summary.json")), saved.Format, diagnostic!);
        else if (mode == "rate-windows") DiagnoseRateWindows(root, Hash(Path.Combine(dir, "summary.json")), diagnostic!);
        else if (mode == "prefix") DiagnosePrefixes(diagnostic!, saved.Format == TimingProtocol);
        else if (mode is "sampling" or "vertical" or "precision" or "rates")
            DiagnoseSampling(root, Hash(Path.Combine(dir, "summary.json")), saved, diagnostic!,
                mode, replay?.Elapsed ?? TimeSpan.Zero);
        else if (diagnostic != null) DiagnoseOnset(root, saved, model!, diagnostic);
        if (mode == "optics") DiagnoseOptics(root, saved, crossing!);
        else if (crossing != null) DiagnoseCrossing(root, saved, model!, crossing);
        if (plots != null) AvoidReport(root, saved, plots, routeScores);
        if (probes != null) ProbeHistory(root, saved, model!, probes);
    }

    static RouteScore[]? AvoidPass(string root, string dir, LandmarkCandidate? model, AvoidIndex? saved, bool compute, string format,
        List<object>? plots = null, List<AvoidTrace>? probes = null,
        Dictionary<AvoidCase, AvoidTrace>? crossing = null, Dictionary<AvoidCase, AvoidTrace>? diagnostic = null)
    {
        bool neural = model != null;
        bool variants = format != AvoidProtocol;
        bool rate = format == RateProtocol;
        bool timing = rate || format == TimingProtocol;
        bool bearing = timing || format == BearingProtocol;
        bool route = bearing || format == RouteProtocol;
        var (registration, expected) = format switch
        {
            RateProtocol => ("flybrain-rate-v6-plan.md", RatePlanHash),
            TimingProtocol => ("flybrain-timing-v5-plan.md", TimingPlanHash),
            BearingProtocol => ("flybrain-bearing-v4-plan.md", BearingPlanHash),
            RouteProtocol => ("flybrain-route-v3-plan.md", RoutePlanHash),
            _ => ("flybrain-avoidance-v2-plan.md", VariantPlanHash)
        };
        if (variants && (!neural || Hash(Path.Combine(root, "docs", registration)) != expected))
            throw new InvalidDataException("AF-04 requires frozen registration and AF-02 source");
        var cases = bearing ? BearingPlan(timing, rate) : route ? RoutePlan() : variants ? VariantPlan(format) : AvoidPlan(neural);
        int horizon = route ? RouteSteps : AvoidLayout.Steps;
        string routesFile = Path.Combine(dir, "routes.json");
        string summary = Path.Combine(dir, "summary.json");
        string pairsFile = Path.Combine(dir, "pairs.json");
        string planFile = Path.Combine(dir, "plan.json");
        var plan = Encode(new
        {
            Format = format, Solver = Solver.Native, Hz = 120, WindowSteps, Steps = horizon,
            AircraftRadius = PairClock.Radius, Assist = rate ? "height-speed-v1; Return, Wait, Drift, Wait23, Early, Rate: compass yaw" :
                timing ? "height-speed-v1; Return, Wait, Drift, Wait23, Early: compass yaw" :
                bearing ? "height-speed-v1; Return, Wait, Drift: compass yaw" :
                route ? "height-speed-v1; Return only: compass yaw" : "height-speed-v1",
            Encoding = rate ? $"Original/Wide/Return/Wait/Drift/Wait23/Early/Rate; registration {RatePlanHash}" :
                timing ? $"Original/Wide/Return/Wait/Drift/Wait23/Early; registration {TimingPlanHash}" :
                bearing ? $"Original/Wide/Return/Wait/Drift; registration {BearingPlanHash}" :
                route ? $"Original/Wide/Return; registration {RoutePlanHash}" : variants
                ? $"Original/Rim/Wide; gain >= {MinimumGain}/8, no new failures; registration {VariantPlanHash}"
                : "disc-repulsion-v1",
            Camera = new { VisualSensor.Width, VisualSensor.Height, VisualSensor.Focal, VisualSensor.BaselineM,
                VisualSensor.Period, VisualSensor.Delay, VisualSensor.Search, VisualSensor.HalfPatch },
            Seed = 63002, Network = model?.Network, Candidate = neural ? FrozenCandidate : null,
            SourcePlan = neural ? FrozenPlan : null, Cases = cases
        });
        if (saved == null) File.WriteAllText(planFile, plan);
        else if (saved.Format != format || saved.Neural != neural || File.ReadAllText(planFile) != plan ||
            Hash(planFile) != saved.PlanHash || Hash(pairsFile) != saved.PairsHash ||
            !saved.Runs.Select(r => r.Name).SequenceEqual(cases.Select(c => c.Name())) ||
            !Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet().SetEquals(
                cases.Select(c => c.Name() + ".jsonl").Concat(["summary.json", "plan.json", "pairs.json"])
                    .Concat(route ? ["routes.json"] : Array.Empty<string>())))
            throw new InvalidDataException("AF-04 plan, source or inventory mismatch");
        var references = route ? cases.Select(c => (c.Layout, c.Heading)).Distinct()
            .ToDictionary(k => k, k => RouteReference(k.Layout, k.Heading)) : null;
        var measurements = new Dictionary<AvoidCase, (OpenEnd End, RouteResult Result)>();
        var returnCosts = new List<CommonCost>();
        var earlyCosts = new List<CommonCost>();
        var directions = new List<TimingDirection>();
        var rateDirections = new List<RateDirection>();
        var rateCosts = new List<CommonCost>();
        using var worker = compute ? new LandmarkBrain(root) : null;
        if (worker != null && worker.Profile != model!.Network) throw new InvalidDataException("AF-04 network identity");
        var runs = new List<AvoidRun>();
        var pairs = new List<AvoidPair>();
        var sessions = new HashSet<Guid> { Guid.Empty };
        var block = new Dictionary<AvoidCase, AvoidTrace>();
        foreach (var c in cases)
        {
            if (c.Variant == VisualVariant.Original && c.View == ViewMode.Blind &&
                c.Driver == (variants ? Pilot.Direct : Pilot.Zero)) block.Clear();
            var trace = AvoidFlight(root, dir, c, saved?.Runs[runs.Count], model, worker, horizon);
            if (!sessions.Add(trace.Run.Session)) throw new InvalidDataException("AF-04 repeated session");
            runs.Add(trace.Run);
            block.Add(c, trace);
            var control = c.Variant == VisualVariant.Original ? null : block[c.Baseline()];
            if (references != null)
                measurements.Add(c, (trace.Run.End, MeasureRoute(c, trace, references[(c.Layout, c.Heading)], control)));
            ReturnContrast? alternate = null, drift = null, early = null;
            if (c.Layout.Name == "Crossing" && c.Driver is Pilot.Neural or Pilot.Direct)
                crossing?.Add(c, trace);
            if (c.View == ViewMode.Full && (bearing ? c.Assisted : c.Driver == Pilot.Neural))
                diagnostic?.Add(c, trace);
            if (trace.Run.CountDifferences > 0) probes?.Add(trace);
            if (c.View != ViewMode.Blind)
            {
                var blind = CompareAvoid(trace, block[c with { View = ViewMode.Blind }]);
                if ((c.Layout.Radius == 0 || c.Driver is Pilot.Zero or Pilot.Random) && !blind.SameWorld)
                    throw new InvalidDataException("AF-04 changed an open-loop control");
                pairs.Add(blind);
                if (c.View == ViewMode.Full) pairs.Add(CompareAvoid(trace, block[c with { View = ViewMode.Image }]));
            }
            if (control != null)
            {
                var baseline = CompareAvoid(trace, control);
                if ((c.View == ViewMode.Blind || (c.Variant == VisualVariant.Rim || UsesDrift(c.Bearing)) && c.View == ViewMode.Image) &&
                    (!baseline.SameWorld || baseline.FirstPulse != null || baseline.FirstAction != null))
                    throw new InvalidDataException("AF-04 inactive variant changed the control");
                pairs.Add(baseline);
                if (UsesDrift(c.Bearing))
                {
                    int decision = DecisionTick(c.Bearing);
                    if (baseline.FirstAction <= decision || baseline.FirstPulse < decision)
                        throw new InvalidDataException("AF-04 changed response before bearing decision");
                    ReturnContrast Contrast(BearingMode mode)
                    {
                        var other = block[c with { Bearing = mode }];
                        var pair = CompareAvoid(trace, other);
                        pairs.Add(pair);
                        int common = pair.LastCommonStep;
                        return new(pair, new(other.Run.Name, common, Cost(trace, RouteSeries(trace), common),
                            Cost(other, RouteSeries(other), common)));
                    }
                    alternate = Contrast(BearingMode.Off);
                    if (c.Bearing == BearingMode.Drift) returnCosts.Add(alternate.Cost);
                    else if (c.Bearing == BearingMode.Rate)
                    {
                        drift = Contrast(BearingMode.Drift);
                        early = Contrast(BearingMode.Early);
                        rateCosts.AddRange([alternate.Cost, drift.Cost, early.Cost]);
                        if (c.Driver == Pilot.Neural && c.View == ViewMode.Full)
                            rateDirections.Add(RateTrialRow(c, block, measurements));
                    }
                    else
                    {
                        earlyCosts.Add(alternate.Cost);
                        drift = Contrast(BearingMode.Drift);
                        earlyCosts.Add(drift.Cost);
                        if (c.Driver == Pilot.Neural && c.View == ViewMode.Full)
                            directions.Add(TimingRow(c, block, measurements));
                    }
                }
            }
            if (c.Driver == Pilot.Neural) pairs.Add(CompareAvoid(trace, block[c with { Driver = Pilot.Direct }]));
            plots?.Add(AvoidPlot(c, trace, control, route ? measurements[c].Result : null, alternate, drift, early));
        }
        worker?.Close();
        string results = Encode(pairs);
        if (saved == null) File.WriteAllText(pairsFile, results);
        VariantScore[]? scores = null;
        if (format == HoldoutProtocol)
        {
            var ends = cases.Zip(runs).ToDictionary(p => p.First, p => p.Second.End);
            scores = [ScoreVariant(VisualVariant.Rim, ends), ScoreVariant(VisualVariant.Wide, ends)];
        }
        RouteScore[]? routeScores = null;
        BearingScore? bearingScore = null;
        TimingScore? timingScore = null;
        RateScore? rateScore = null;
        if (route)
        {
            if (rate) rateScore = ScoreRate(rateDirections);
            else if (timing) timingScore = ScoreTiming(directions);
            else if (bearing) bearingScore = ScoreBearing(measurements);
            else routeScores = [ScoreRoute(true, measurements), ScoreRoute(false, measurements)];
            var metrics = rate
                ? Encode(new { Scores = rateScore, Runs = cases.Select(c => measurements[c].Result),
                    Directions = rateDirections, DriftVsReturn = returnCosts, EarlyContrasts = earlyCosts,
                    RateContrasts = rateCosts })
                : timing
                ? Encode(new { Scores = timingScore, Runs = cases.Select(c => measurements[c].Result),
                    Directions = directions, DriftVsReturn = returnCosts, EarlyContrasts = earlyCosts })
                : bearing
                ? Encode(new { Scores = bearingScore, Runs = cases.Select(c => measurements[c].Result), DriftVsReturn = returnCosts })
                : Encode(new { Scores = routeScores, Runs = cases.Select(c => measurements[c].Result) });
            if (saved == null) File.WriteAllText(routesFile, metrics);
            else if (File.ReadAllText(routesFile) != metrics) throw new InvalidDataException("AF-04 changed route metrics");
        }
        var index = Encode(new AvoidIndex(format, neural, Hash(planFile), Hash(pairsFile), runs.ToArray())
            { Scores = scores, RoutesHash = route ? Hash(routesFile) : null, Bearing = bearingScore, Timing = timingScore, Rate = rateScore });
        if (saved == null) File.WriteAllText(summary, index);
        else if (File.ReadAllText(summary) != index || File.ReadAllText(pairsFile) != results)
            throw new InvalidDataException("AF-04 changed summary or comparisons");
        if (scores != null && compute && saved != null)
            foreach (var score in scores) Console.WriteLine(Encode(score));
        if (routeScores != null && compute && saved != null)
            foreach (var score in routeScores) Console.WriteLine(Encode(score));
        if (bearingScore != null && compute && saved != null) Console.WriteLine(Encode(bearingScore));
        if (timingScore != null && compute && saved != null) Console.WriteLine(Encode(timingScore));
        if (rateScore != null && compute && saved != null) Console.WriteLine(Encode(rateScore));
        string method = saved == null ? "recorded" : compute ? "recomputed" : "offline";
        int windows = runs.Where(r => r.Name.Contains("-Neural-")).Sum(r => r.Windows);
        Console.WriteLine($"PASS AF-04 {method}: {runs.Count} flights, {runs.Sum(r => r.Steps)} steps, " +
            $"{windows} neural windows, {runs.Count(r => r.End == OpenEnd.Contact)} contacts");
        return routeScores;
    }
}
