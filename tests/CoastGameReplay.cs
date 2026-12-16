using FlightLab;
using System.Text.Json;

static partial class CoastProtocolBatch
{
    public static void VerifyGameSet(string root, string path, string model, string? reference)
    {
        var batch = JsonSerializer.Deserialize<CoastGameSet>(File.ReadAllText(path), Json)!;
        var config = CoastConfig.Load(root);
        var plan = (from code in config.CaseIds from v in config.Variants select (code, v.Seed)).ToArray();
        batch.Check(plan.Length);
        int passed = 0, contacts = 0, steps = 0, windows = 0;
        var sessions = new HashSet<string>();
        foreach (var (entry, expected) in batch.Entries.Zip(plan))
        {
            string dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, entry.Folder);
            if (Hash(Path.Combine(dir, "summary.json")) != entry.SummaryHash) throw new InvalidDataException("Changed game record");
            var row = VerifyGame(root, dir, model, reference);
            if (row.AfterCommit != batch.AfterCommit || row.Solver != batch.Solver ||
                (row.Case, row.Seed) != expected || !sessions.Add(row.Session))
                throw new InvalidDataException("Mismatched schedule, solver, case or session");
            steps += row.Tick;
            windows += row.Windows;
            if (row.Score!.Passed) passed++;
            if (row.Score.ContactTick != null) contacts++;
        }
        Console.WriteLine($"Verified {batch.Solver} Godot set (after commit={batch.AfterCommit}): {passed}/20 passed, {contacts} contacts, {steps} steps, {windows} windows");
    }

    public static CoastGameRecord VerifyGame(string root, string dir, string? model, string? reference)
    {
        var saved = JsonSerializer.Deserialize<CoastGameRecord>(File.ReadAllText(Path.Combine(dir, "summary.json")), Json)!;
        saved.CheckComplete();
        if (Hash(Path.Combine(root, "docs", "flybrain-coast-v1.json")) != SuiteHash)
            throw new InvalidDataException("Changed coastal suite");
        var readout = model == null ? null : CoastModel.Load(root, model).Readout;
        if (saved.Policy != (readout == null ? "R" : "Coast-B0") || saved.ModelHash != readout?.Fingerprint)
            throw new InvalidDataException("Expected the matching coast game candidate");
        var config = CoastConfig.Load(root);
        config.Preflight(saved.Case, saved.Seed);
        var id = new Id(saved.Solver, saved.Policy, saved.Case, saved.Seed);
        Replay(dir, new(id, saved.Session, saved.Score!, saved.StateHash, saved.WorldHash, saved.WireHash),
            config, LevelSuite.Load(root), readout);
        Console.WriteLine($"Verified game {id.Folder}: {saved.Tick} steps, {saved.Windows} windows, " +
            $"{saved.Score!.Gates}, passed={saved.Score.Passed}");
        if (reference == null) return saved;

        // Match the public-layout row of the original CT-04 evaluation, never the held-out layouts.
        string file = Path.Combine(reference, "summary.json");
        if (Hash(file) != ReadControlPlan(root).OriginalEvaluation)
            throw new InvalidDataException("Expected the registered CT-04 evaluation");
        var batch = JsonSerializer.Deserialize<ClosedBatch>(File.ReadAllText(file), Json)!;
        var row = batch.Episodes.Single(e => e.Id == id);
        string original = Path.Combine(reference, row.Id.Folder, "wire.jsonl");
        if (batch.ModelHash != saved.ModelHash || row.Score != saved.Score || row.StateHash != saved.StateHash ||
            row.WorldHash != saved.WorldHash || Hash(original) != row.WireHash)
            throw new InvalidDataException("State, world or score differs from CT-04");
        static IEnumerable<(string, string)> Messages(string path, string session)
        {
            foreach (string line in File.ReadLines(path))
            {
                var msg = JsonSerializer.Deserialize<BrainExchange>(line, Json)!;
                yield return (msg.Request.Replace(session, "SESSION"), msg.Reply.Replace(session, "SESSION"));
            }
        }
        if (!Messages(original, row.Session).SequenceEqual(Messages(Path.Combine(dir, "wire.jsonl"), saved.Session)))
            throw new InvalidDataException("Protocol or neural response differs from CT-04");
        Console.WriteLine("CT-04 match: state, world, score and protocol including neural replies.");
        return saved;
    }
}
