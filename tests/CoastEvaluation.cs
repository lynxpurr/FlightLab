using FlightLab;
using System.Text.Json;

static partial class CoastProtocolBatch
{
    const string EvaluationFormat = "FLY-002/coast-train-v1/closed-loop-1";
    sealed record ClosedBatch(string Format, string PlanHash, string ModelHash, string Commitment, bool Registered,
        Guid Build, Episode[] Episodes);

    static IEnumerable<Course> EvaluationPlan(string root, TrainingPlan plan, SealedLayouts reserve)
    {
        foreach (string policy in new[] { "R", plan.Candidate })
        foreach (var solver in new[] { Solver.Native, Solver.Chrono })
        foreach (var c in Courses(root, "blind", reserve.Layouts, plan.BlindCases, solver, policy))
            yield return c;

        var official = CoastConfig.Load(root);
        foreach (var solver in new[] { Solver.Native, Solver.Chrono })
        foreach (string name in official.CaseIds)
        foreach (var variant in official.Variants)
            yield return new("regression", new(solver, plan.Candidate, name, variant.Seed), official);
    }

    public static void Diagnostic(string root, string model, string privateFile, string dir, bool recompute)
    {
        string digest = Hash(Path.Combine(dir, "summary.json"));
        Evaluate(root, model, privateFile, dir, true);
        RunPython(root, recompute ? "coast_recompute.py" : "coast_audit.py", model, dir, digest);
    }

    public static void Evaluate(string root, string model, string privateFile, string dir, bool verify)
    {
        var plan = ReadPlan(root);
        string commitment = Hash(privateFile);
        var (readout, registered) = CoastModel.Load(root, model, commitment);
        var reserve = JsonSerializer.Deserialize<SealedLayouts>(File.ReadAllText(privateFile), Json)!;
        if (Hash(privateFile) != commitment) throw new InvalidDataException("Changed holdout file");
        CheckReserve(plan, reserve);
        var level = LevelSuite.Load(root);
        var courses = EvaluationPlan(root, plan, reserve).ToArray();
        string file = Path.Combine(dir, "summary.json");
        string PathOf(Id id) => Path.Combine(dir, id.Folder);
        Console.WriteLine(registered ? "Registered Coast-B0 evaluation" : "Independent replication with a new reservation");
        if (!verify)
        {
            if (Directory.Exists(dir)) throw new IOException("Use a new directory for coastal evaluation");
            Directory.CreateDirectory(dir);
            var results = new Episode[courses.Length];
            // Separate solver instances, no shared mutable scene or neural state.
            Parallel.ForEach(new[] { Solver.Native, Solver.Chrono }, solver =>
            {
                using var physics = new Dynamics(root);
                physics.Select(solver);
                for (int i = 0; i < courses.Length; i++)
                {
                    var c = courses[i];
                    if (c.Id.Solver != solver) continue;
                    bool neural = c.Id.Policy == plan.Candidate;
                    var row = Capture(root, PathOf(c.Id), c.Id, level, c.Config, physics,
                        neural ? readout : null, neural ? model : null);
                    results[i] = row;
                    Console.WriteLine($"{c.Split} {c.Id.Folder} {row.Score.Gates} {row.Score.FirstViolation?.Reason ?? "pass"}");
                }
            });
            var batch = new ClosedBatch(EvaluationFormat, PlanHash, readout.Fingerprint, commitment,
                registered, typeof(CoastReadout).Module.ModuleVersionId, results);
            File.WriteAllText(file, JsonSerializer.Serialize(batch, new JsonSerializerOptions(Json) { WriteIndented = true }));
        }
        var saved = JsonSerializer.Deserialize<ClosedBatch>(File.ReadAllText(file), Json)!;
        if (saved.Format != EvaluationFormat || saved.PlanHash != PlanHash || saved.Registered != registered ||
            saved.ModelHash != readout.Fingerprint || saved.Commitment != commitment || saved.Build == Guid.Empty ||
            !saved.Episodes.Select(e => e.Id).SequenceEqual(courses.Select(c => c.Id)) ||
            saved.Episodes.Select(e => e.Session).Distinct().Count() != courses.Length ||
            !Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(courses.Select(c => c.Id.Folder)))
            throw new InvalidDataException("Incomplete evaluation, duplicate session or candidate drift");
        foreach (var (row, course) in saved.Episodes.Zip(courses))
            Replay(PathOf(row.Id), row, course.Config, level, row.Id.Policy == plan.Candidate ? readout : null);
        Console.WriteLine($"Verified {courses.Length} coast episodes. SHA-256 {Hash(file)}");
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
