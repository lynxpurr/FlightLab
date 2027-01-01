using FlightLab;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

static class CoastFlights
{
    sealed record Episode(CoastResult Result, string WorldSha256);
    sealed record Batch(Guid Build, string ConfigSha256, bool IncludeChrono, List<Episode> Episodes, int Version = 1);

    static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static Solver[] Solvers(bool includeChrono) => includeChrono ? [Solver.Native, Solver.Chrono] : [Solver.Native];

    static IEnumerable<CoastRunId> Plan(CoastConfig config, Solver solver, int version)
    {
        foreach (var variant in config.Variants)
        {
            foreach (string id in new[] { "S1", "S2" })
                for (int attempt = 1; attempt <= 2; attempt++)
                    yield return new(solver, id, variant.Seed, attempt);
            if (version == 1) continue; // The original static-only evidence format.
            foreach (string id in new[] { "S2", "S3", "S4", "S5" })
            {
                for (int attempt = 1; attempt <= 2; attempt++)
                    yield return new(solver, id, variant.Seed, attempt, CoastInput.Clear);
                if (id == "S2") continue;
                for (int attempt = 1; attempt <= 2; attempt++)
                    yield return new(solver, id, variant.Seed, attempt, CoastInput.Opposite);
            }
        }
    }

    public static int Run(string project, bool includeChrono)
    {
        string name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}";
        string batch = Directory.CreateDirectory(Path.Combine(project, "reports", "coast-v1", name)).FullName;
        Console.WriteLine($"Coastal trial records: {batch}");
        string suite = Path.Combine(batch, "suite.json");
        File.Copy(Path.Combine(project, "docs", "flybrain-coast-v1.json"), suite);
        var config = CoastConfig.Parse(File.ReadAllText(suite));
        var summary = new Batch(typeof(CoastJudge).Module.ModuleVersionId, Digest(suite), includeChrono, [], 2);
        foreach (var solver in Solvers(includeChrono))
        {
            using var physics = new Dynamics(project);
            physics.Select(solver);
            foreach (var run in Plan(config, solver, summary.Version))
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
        CheckDamagedRecords(batch, config, summary.ConfigSha256, summary.Episodes.First(e => e.Result.Run.CaseId == "S5").Result.Run);
        return passed + 2;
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
        if (run.CaseId == "S5")
        {
            foreach (var field in new[] { "Center", "Velocity" })
            {
                changed = JsonNode.Parse(rows[1])!;
                changed["Entities"]![1]![field]!["X"] = 0;
                Reject([rows[0], changed.ToJsonString()], "events disagree");
            }
            changed = JsonNode.Parse(rows[2])!;
            changed["State"]!["Input"]!["Yaw"] = 1;
            Reject([rows[0], rows[1], changed.ToJsonString()], "hold interval");
        }
        Console.WriteLine($"PASS {run.CaseId} rejects damaged coastal records and inconsistent states");
    }

    static void VerifyOutcome(CoastResult result, CoastConfig config)
    {
        if (result.Run.Input != CoastInput.Trim)
        {
            bool opposite = result.Run.Input == CoastInput.Opposite;
            bool balloon = result.Run.CaseId == "S4";
            bool shifted = config.Variants.Single(v => v.Seed == result.Run.Seed).MotionShiftTicks != 0;
            bool collision = opposite && (balloon || !shifted);
            string gate = balloon != opposite ? "R" : "L";
            bool valid = collision
                ? !result.Passed && result.Gates == (balloon ? "A" : $"A {gate}") &&
                  result.FirstViolation is { Reason: "InsufficientClearance" } initial &&
                  result.Termination.Reason == "Contact" && initial.Tick < result.Termination.Tick &&
                  result.Closest is { Metres: <= 0 } hit && hit.ObjectId == (balloon ? "balloon" : "commuter") &&
                  result.FirstViolationObjectId == hit.ObjectId
                : result.Passed && result.Termination.Reason == "Finish" && result.StableTicks == config.FinishWindowTicks &&
                  result.Closest is { } gap && gap.Metres >= config.RequiredClearance &&
                  (result.Run.CaseId == "S2" ? result.Gates is "A L C" or "A R C" : result.Gates == $"A {gate} C");
            if (!valid) throw new InvalidDataException($"Unexpected traffic outcome: {result}");
            return;
        }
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
        if (summary.Version is not (1 or 2)) throw new InvalidDataException("Unknown coastal evidence version");
        var plan = Solvers(summary.IncludeChrono).SelectMany(solver => Plan(config, solver, summary.Version));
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
                if (summary.Version == 1) replay = replay with { ClosestTick = null, FirstViolationObjectId = null };
                if (replay != episode.Result || Digest(path) != episode.WorldSha256)
                    throw new InvalidDataException($"{run.Folder}: summary or record mismatch");
                VerifyOutcome(replay, config);
            }
            var original = pair[0].Result;
            var repeated = pair[1].Result;
            if (original != repeated with { Run = original.Run })
                throw new InvalidDataException($"Repeat mismatch for {original.Run.Folder}");
            var id = original.Run;
            if (id.Input != CoastInput.Trim)
            {
                Console.WriteLine($"PASS {id.Solver} {id.CaseId} {id.Seed} {id.Input} gates={original.Gates} " +
                    $"min={original.Closest?.Metres:F2}m@{original.ClosestTick} end={original.Termination.Reason}@{original.Termination.Tick} repeated and replayed");
                passed++;
                continue;
            }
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
