using FlightLab;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static partial class CoastProtocolBatch
{
    const string ControlsHash = "06F61371AEE211037C850A81BE1D6C1CC3288AB7BA5DC21C8E09D9397144222E";
    const string FirstCommitment = "930B91A10ABCD48DFD517379EFB4BCAC16E05D17C740DC59EC808B5D4BD18D37";
    const string FirstFit = "CA0563A67DC645D678051B6AC518A0708F4A0A619CCB276695A7845C5D1CB544";
    sealed record ControlsPlan(string Format, string ParentPlan, string RewireSha256, string OriginalEvaluation,
        string[] RegressionArms, string[] FreshArms, int[] RewireSeeds, double MinimumChange, int ShiftWindows, Reserve Fresh);
    sealed record ControlBatch(string Format, string Plan, string Fit, string Parent, string Commitment,
        string Suite, Guid Build, Episode[] Episodes);
    sealed record Interventions(string Model, CoastReadout Parent, double[] Weights, double[] Scales, double[] Phase,
        double[] Direct, CoastReadout[] Rewired, string Fit, string Digest, string Commitment, int Shift)
    {
        public (CoastReadout? Readout, CoastCounterfactual? Local, string? Rewire) For(Id id, string batch)
        {
            switch (id.Policy)
            {
                case "R": return (null, null, null);
                case "Coast-B0" or "M": return (Parent, null, null);
                case "W1" or "W2" or "W3":
                    return (Rewired[id.Policy[1] - '1'], null, Path.Combine(Fit, id.Policy));
                case "P" or "D" or "S" or "T":
                    var counts = id.Policy == "T" ? CountSource(batch, id with { Policy = "Coast-B0" }) : null;
                    return (null, new(id.Policy, id.Policy == "D" ? Direct : Weights, Scales, Phase, Shift, counts), null);
                default: throw new InvalidDataException("Unregistered coast control");
            }
        }
    }

    static int[][] CountSource(string dir, Id baseline)
    {
        var rows = new List<int[]>();
        foreach (string line in File.ReadLines(Path.Combine(dir, baseline.Folder, "wire.jsonl")))
        {
            var response = JsonElement.Parse(JsonSerializer.Deserialize<BrainExchange>(line, Json)!.Reply);
            if (response.GetProperty("type").GetString() != "action") continue;
            if (response.GetProperty("seq").GetInt32() != rows.Count) throw new InvalidDataException("T source clock");
            rows.Add(response.GetProperty("neural").GetProperty("counts").Deserialize<int[]>(Json)!);
        }
        return rows.ToArray();
    }

    static ControlsPlan ReadControlPlan(string root)
    {
        string path = Path.Combine(root, "docs", "flybrain-coast-controls-v1.json");
        if (Hash(path) != ControlsHash) throw new InvalidDataException("Changed CT-05 controls plan");
        var rules = JsonSerializer.Deserialize<ControlsPlan>(File.ReadAllText(path), Json)!;
        if (rules.ParentPlan != PlanHash || Hash(Path.Combine(root, "flybrain", "rewire.py")) != rules.RewireSha256)
            throw new InvalidDataException("Parent or rewire algorithm changed");
        return rules;
    }

    static Interventions ReadControls(string root, string original, string work, TrainingPlan plan, ControlsPlan rules)
    {
        string candidate = Path.Combine(original, "candidate"), fit = Path.Combine(work, "fit");
        string commitment = Commitment(Path.Combine(work, "reserve", "commitment.txt"));
        string old = Hash(Path.Combine(original, "reserve", "private.json"));
        var (parent, registered) = CoastModel.Load(root, candidate, old);
        string path = Path.Combine(fit, "controls.json");
        string digest = Hash(path);
        var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
        var data = JsonElement.Parse(File.ReadAllBytes(path), options);
        var model = JsonElement.Parse(File.ReadAllBytes(Path.Combine(candidate, "model.json")), options);
        string Field(string name) => data.GetProperty(name).GetString()!;
        if (commitment == FirstCommitment && (!registered || digest != FirstFit) ||
            Commitment(Path.Combine(fit, "frozen.sha256")) != digest || Field("version") != rules.Format ||
            Field("plan") != ControlsHash || Field("parent") != parent.Fingerprint || Field("commitment") != commitment ||
            Field("teacher") != model.GetProperty("teacher").GetString() || old == commitment ||
            registered && Hash(Path.Combine(original, "evaluation", "summary.json")) != rules.OriginalEvaluation)
            throw new InvalidDataException("Control fit, commitment or parent mismatch");
        foreach (var name in new[] { "coast_fit_controls.py", "coast_reserve.py", "rewire.py", "train_coast.py", "coast_model.py" })
            if (data.GetProperty("sources").GetProperty(name).GetString() != Hash(Path.Combine(root, "flybrain", name)))
                throw new InvalidDataException("CT-05 source drift: " + name);
        double[] Coefficients(JsonElement row)
        {
            if (row.GetProperty("train").GetInt32() != model.GetProperty("train").GetProperty("windows").GetInt32() ||
                row.GetProperty("validation").GetInt32() != model.GetProperty("validation").GetProperty("windows").GetInt32() ||
                !row.GetProperty("trials").EnumerateArray().Select(t => t.GetProperty("penalty").GetDouble()).SequenceEqual(plan.Ridge))
                throw new InvalidDataException("Unmatched fit budget");
            var winner = row.GetProperty("trials").EnumerateArray().MinBy(t => t.GetProperty("mse").GetDouble());
            if (!JsonElement.DeepEquals(winner, row.GetProperty("winner"))) throw new InvalidDataException("Control selection");
            return row.GetProperty("weights").Deserialize<double[]>(Json)!;
        }
        var rows = data.GetProperty("rewired");
        if (rows.GetArrayLength() != rules.RewireSeeds.Length) throw new InvalidDataException("Missing graph");
        var w = new CoastReadout[rows.GetArrayLength()];
        for (int i = 0; i < w.Length; i++)
        {
            string arm = $"W{i+1}";
            var audit = rows[i].GetProperty("audit");
            if (rows[i].GetProperty("arm").GetString() != arm || audit.GetProperty("seed").GetInt32() != rules.RewireSeeds[i] ||
                audit.GetProperty("changed").GetDouble() < rules.MinimumChange || audit.GetProperty("loops_or_duplicates").GetInt32() != 0 ||
                audit.GetProperty("nodes").GetInt32() != 138639 || audit.GetProperty("edges").GetInt32() != 15091983 ||
                Hash(Path.Combine(fit, arm, "targets.npy")) != rows[i].GetProperty("target_file").GetString())
                throw new InvalidDataException("Coast graph or cache changed: " + arm);
            string sha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(digest + "/" + arm)));
            w[i] = new(sha, Coefficients(rows[i]), rewired: true);
        }
        return new(candidate, parent, model.GetProperty("weights").Deserialize<double[]>(Json)!,
            model.GetProperty("mapping").GetProperty("scales").Deserialize<double[]>(Json)!,
            data.GetProperty("phase").Deserialize<double[]>(Json)!, Coefficients(data.GetProperty("direct")),
            w, fit, digest, commitment, rules.ShiftWindows);
    }

    static Course[] ControlCourses(string root, string original, string work, TrainingPlan plan, ControlsPlan rules,
        Interventions fit, bool fresh)
    {
        if (!fresh)
        {
            string privateFile = Path.Combine(original, "reserve", "private.json");
            Evaluate(root, fit.Model, privateFile, Path.Combine(original, "evaluation"), true);
            var originalLayouts = JsonSerializer.Deserialize<SealedLayouts>(File.ReadAllText(privateFile), Json)!;
            return (from c in EvaluationPlan(root, plan, originalLayouts)
                    where c.Id.Policy == plan.Candidate
                    from arm in rules.RegressionArms
                    select c with { Id = c.Id with { Policy = arm } }).ToArray();
        }
        string reserved = Path.Combine(work, "reserve", "private.json");
        if (Hash(reserved) != fit.Commitment) throw new InvalidDataException("CT-05 reservation drift");
        var layouts = JsonSerializer.Deserialize<SealedLayouts>(File.ReadAllText(reserved), Json)!;
        CheckReserve(plan with { Blind = rules.Fresh }, layouts);
        return (from arm in rules.FreshArms
                from solver in new[] { Solver.Native, Solver.Chrono }
                from course in Courses(root, "fresh", layouts.Layouts, plan.BlindCases, solver, arm)
                select course).ToArray();
    }

    public static void ControlDiagnostic(string root, string original, string work, bool recompute)
    {
        string digests = string.Join(":", Hash(Path.Combine(original, "evaluation", "summary.json")),
            Hash(Path.Combine(work, "regression", "summary.json")), Hash(Path.Combine(work, "fresh", "summary.json")),
            Hash(Path.Combine(work, "fit", "controls.json")));
        ControlCommand(root, original, work, "verify", "regression", 1);
        ControlCommand(root, original, work, "verify", "fresh", 1);
        RunPython(root, recompute ? "coast_control_recompute.py" : "coast_control_report.py", original, work, digests);
    }

    public static void ControlCommand(string root, string original, string work, string action, string suite, int jobs)
    {
        if (jobs is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(jobs));
        var plan = ReadPlan(root);
        var rules = ReadControlPlan(root);
        if (action == "fit")
        {
            Teacher(root, Path.Combine(original, "reserve", "commitment.txt"), Path.Combine(original, "teacher"), true);
            RunPython(root, "coast_fit_controls.py", original, Path.Combine(work, "fit"),
                Commitment(Path.Combine(work, "reserve", "commitment.txt")));
            return;
        }
        var fit = ReadControls(root, original, work, plan, rules);
        string dir = Path.Combine(work, suite);
        string manifest = Path.Combine(dir, "summary.json");
        var level = LevelSuite.Load(root);
        var courses = ControlCourses(root, original, work, plan, rules, fit, suite == "fresh");
        if (action == "run")
        {
            if (Directory.Exists(dir)) throw new IOException("Use a fresh controls batch directory");
            Directory.CreateDirectory(dir);
            var results = new Episode[courses.Length];
            // Finish both source runs before starting a matched T playback.
            foreach (bool shifted in new[] { false, true })
            {
                var groups = Enumerable.Range(0, courses.Length).Where(i => (courses[i].Id.Policy == "T") == shifted)
                    .GroupBy(i => (courses[i].Id.Policy, courses[i].Id.Solver));
                Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = jobs }, group =>
                {
                    using var physics = new Dynamics(root);
                    physics.Select(group.Key.Solver);
                    foreach (int i in group)
                    {
                        var c = courses[i];
                        var (readout, local, graph) = fit.For(c.Id, dir);
                        var e = Capture(root, Path.Combine(dir, c.Id.Folder), c.Id, level, c.Config, physics,
                            readout, readout == null ? null : fit.Model, local, graph);
                        results[i] = e;
                        Console.WriteLine($"{suite} {c.Id.Folder} {e.Score.Gates} {e.Score.FirstViolation?.Reason ?? "pass"}");
                    }
                });
            }
            var batch = new ControlBatch(rules.Format, ControlsHash, fit.Digest, fit.Parent.Fingerprint, fit.Commitment,
                suite, typeof(CoastCounterfactual).Module.ModuleVersionId, results);
            File.WriteAllText(manifest, JsonSerializer.Serialize(batch, new JsonSerializerOptions(Json) { WriteIndented = true }));
        }

        var saved = JsonSerializer.Deserialize<ControlBatch>(File.ReadAllText(manifest), Json)!;
        if (saved.Format != rules.Format || saved.Plan != ControlsHash || saved.Parent != fit.Parent.Fingerprint ||
            saved.Fit != fit.Digest || saved.Commitment != fit.Commitment || saved.Suite != suite || saved.Build == Guid.Empty ||
            !saved.Episodes.Select(e => e.Id).SequenceEqual(courses.Select(c => c.Id)) ||
            saved.Episodes.Select(e => e.Session).Distinct().Count() != courses.Length ||
            !Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(courses.Select(c => c.Id.Folder)))
            throw new InvalidDataException("Changed or incomplete CT-05 matrix");
        foreach (var (row, course) in saved.Episodes.Zip(courses))
        {
            var (readout, local, _) = fit.For(row.Id, dir);
            Replay(Path.Combine(dir, row.Id.Folder), row, course.Config, level, readout, local);
        }
        Console.WriteLine($"Verified {courses.Length} CT-05 episodes. SHA-256 {Hash(manifest)}");
        foreach (var group in saved.Episodes.Zip(courses).GroupBy(p => (p.Second.Split, p.First.Id.Solver, p.First.Id.Policy)))
        {
            int passed = group.Count(p => p.First.Score.Passed);
            int contacts = group.Count(p => p.First.Score.ContactTick != null);
            var perCase = plan.BlindCases.Select(name => group.Count(p => p.First.Id.Case == name && p.First.Score.Passed)).ToArray();
            bool meets = passed >= plan.MinPass && contacts <= plan.MaxContact && perCase.Min() >= plan.MinPerCase;
            Console.WriteLine($"{group.Key} {passed}/{group.Count()} (S1-S5: {string.Join(", ", perCase)}), contacts {contacts}, meets={meets}");
        }
    }
}
