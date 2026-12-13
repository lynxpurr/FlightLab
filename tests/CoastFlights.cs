using FlightLab;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

static class CoastFlights
{
    sealed record Episode(CoastResult Result, string WorldSha256);
    sealed record Batch(Guid Build, string ConfigSha256, bool IncludeChrono, List<Episode> Episodes);

    static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static Solver[] Solvers(bool includeChrono) => includeChrono ? [Solver.Native, Solver.Chrono] : [Solver.Native];

    static IEnumerable<CoastRunId> Plan(CoastConfig config, Solver solver)
    {
        foreach (var variant in config.Variants)
            foreach (string id in new[] { "S1", "S2" })
                for (int attempt = 1; attempt <= 2; attempt++)
                    yield return new(solver, id, variant.Seed, attempt);
    }

    public static int Run(string project, bool includeChrono)
    {
        string name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}";
        string batch = Directory.CreateDirectory(Path.Combine(project, "reports", "coast-v1", name)).FullName;
        Console.WriteLine($"Coastal trial records: {batch}");
        string suite = Path.Combine(batch, "suite.json");
        File.Copy(Path.Combine(project, "docs", "flybrain-coast-v1.json"), suite);
        var config = CoastConfig.Parse(File.ReadAllText(suite));
        var summary = new Batch(typeof(CoastJudge).Module.ModuleVersionId, Digest(suite), includeChrono, []);
        foreach (var solver in Solvers(includeChrono))
        {
            using var physics = new Dynamics(project);
            physics.Select(solver);
            foreach (var run in Plan(config, solver))
            {
                var result = CoastLog.Fly(batch, config, summary.ConfigSha256, run, physics);
                summary.Episodes.Add(new(result, Digest(Path.Combine(batch, run.Folder, "world.jsonl"))));
            }
        }
        string path = Path.Combine(batch, "summary.json");
        var output = new JsonSerializerOptions(CoastLog.Json) { WriteIndented = true };
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(summary, output));
        File.Move(path + ".tmp", path);
        int passed = Replay(batch);
        CheckDamagedRecords(batch, config, summary.ConfigSha256, summary.Episodes[0].Result.Run);
        return passed + 1;
    }

    static void CheckDamagedRecords(string batch, CoastConfig config, string hash, CoastRunId run)
    {
        string[] rows = File.ReadLines(Path.Combine(batch, run.Folder, "world.jsonl")).Take(3).ToArray();
        void Reject(string[] lines, string expected)
        {
            try
            {
                CoastLog.Replay(lines, config, hash, run);
                throw new Exception("Replay accepted an incomplete record");
            }
            catch (InvalidDataException error) when (error.Message.Contains(expected)) { }
        }
        Reject([rows[0], rows[2]], "step sequence");
        Reject(rows, "missing terminal frame");
        var changed = JsonNode.Parse(rows[1])!;
        changed["StableTicks"] = 0;
        Reject([rows[0], changed.ToJsonString()], "events disagree");
        changed = JsonNode.Parse(rows[1])!;
        changed["State"]!["Pos"]!["X"] = 361;
        Reject([rows[0], changed.ToJsonString()], "events disagree");
        Console.WriteLine("PASS SC-F03 rejects missing steps, truncation, altered scores and altered positions");
    }

    static void VerifyOutcome(CoastResult result, CoastConfig config)
    {
        bool expected = result.Run.CaseId == "S1"
            ? result.Passed && result.Gates == "A B C" && result.Closest == null &&
              result.Termination.Reason == "Finish" && result.StableTicks == config.FinishWindowTicks
            : !result.Passed && result.Gates == "A" && result.Closest is { ObjectId: "arch", Metres: <= 0 } &&
              result.FirstViolation is { Reason: nameof(CoastViolation.InsufficientClearance) } first &&
              result.Termination.Reason == nameof(CoastViolation.Contact) && first.Tick < result.Termination.Tick;
        if (!expected) throw new InvalidDataException($"Unexpected coastal flight outcome: {result}");
    }

    public static int Replay(string batch)
    {
        string suite = Path.Combine(batch, "suite.json");
        var config = CoastConfig.Parse(File.ReadAllText(suite));
        string hash = Digest(suite);
        var summary = JsonSerializer.Deserialize<Batch>(File.ReadAllText(Path.Combine(batch, "summary.json")), CoastLog.Json)
            ?? throw new InvalidDataException("Missing coastal trial summary");
        if (hash != summary.ConfigSha256) throw new InvalidDataException("Coastal configuration hash mismatch");
        var plan = Solvers(summary.IncludeChrono).SelectMany(solver => Plan(config, solver));
        if (!summary.Episodes.Select(e => e.Result.Run).SequenceEqual(plan))
            throw new InvalidDataException("Incomplete coastal trial plan");

        int passed = 0;
        foreach (var pair in summary.Episodes.Chunk(2))
        {
            foreach (var episode in pair)
            {
                var run = episode.Result.Run;
                string path = Path.Combine(batch, run.Folder, "world.jsonl");
                var replay = CoastLog.Replay(File.ReadLines(path), config, hash, run);
                if (replay != episode.Result || Digest(path) != episode.WorldSha256)
                    throw new InvalidDataException($"{run.Folder}: summary or record mismatch");
                VerifyOutcome(replay, config);
            }
            var original = pair[0].Result;
            var repeated = pair[1].Result;
            if (original.Gates != repeated.Gates || original.FirstViolation != repeated.FirstViolation ||
                original.Termination != repeated.Termination)
                throw new InvalidDataException($"Repeat mismatch for {original.Run.Folder}");
            var id = original.Run;
            if (id.Seed == 52001)
            {
                string trial = id.CaseId == "S1" ? "SC-F01" : "SC-F02";
                string first = original.FirstViolation is { } failure ? $"{failure.Reason}@{failure.Tick}" : "none";
                Console.WriteLine($"PASS {trial} {id.Solver} {id.CaseId} gates={original.Gates} first={first} " +
                    $"end={original.Termination.Reason}@{original.Termination.Tick} stable={original.StableTicks}");
                passed++;
            }
            Console.WriteLine($"PASS SC-F03 {id.Solver} {id.CaseId} seed {id.Seed} repeat and offline replay");
            passed++;
        }
        return passed;
    }
}
