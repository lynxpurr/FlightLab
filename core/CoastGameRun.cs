using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

internal sealed record CoastGameEntry(string Folder, string SummaryHash);
internal sealed record CoastGameSet(Solver Solver, CoastGameEntry[] Entries)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AfterCommit { get; init; }

    public void Check(int count)
    {
        if (Solver is not (Solver.Native or Solver.Chrono) || Entries.Length != count ||
            Entries.Any(e => Path.GetFileName(e.Folder) != e.Folder || !e.Folder.Contains("-coast-game-")) ||
            Entries.Select(e => e.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count() != count)
            throw new InvalidDataException("Incomplete or duplicate Godot set");
    }
}

internal sealed record CoastGameRecord(string Format, string Session, string SuiteHash, string Policy,
    string? ModelHash, Solver Solver, string Case, int Seed, string End, int Tick, int Windows, int? BranchTick,
    CoastScore? Score, string StateHash, string WorldHash, string WireHash)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AfterCommit { get; init; }

    public const string Version = "FLY-002/coast-game-v1";
    public void CheckComplete()
    {
        if (Format != Version || End != "Complete" || Score == null || SuiteHash != CoastModel.SuiteHash ||
            Solver is not (Solver.Native or Solver.Chrono) || BranchTick != null || Tick <= 0 ||
            Tick != Score.Termination.Tick || Windows != (Tick + 5) / 6)
            throw new InvalidDataException("Incomplete coast game recording");
    }
}

// All solver access and frame commits stay on the Godot thread. One private worker
// handles a handshake, a sequence of decisions, then either close or cancellation.
internal sealed class CoastGameRun
{
    public string Folder { get; }
    public string Policy { get; }
    public CoastSession Session { get; }
    public int ProcessId { get; }
    public Task Ready { get; }
    public Task<CoastGameRecord>? Closing { get; private set; }
    public bool Registered { get; }
    public bool AfterCommit { get; init; }
    readonly string id = Guid.NewGuid().ToString("N");
    readonly string? fingerprint;
    readonly Solver solver;
    readonly CoastProtocol protocol;
    readonly CoastWorker worker;
    readonly CoastTrace trace;
    readonly StreamWriter states, worlds, wire;

    string FileName(string name) => Path.Combine(Folder, name);

    public CoastGameRun(string root, Dynamics physics, CoastJudge judge, string? model,
        Action<int, Controls>? afterDecision = null, CoastStepClock? clock = null)
    {
        if (CoastModel.Hash(Path.Combine(root, "docs", "flybrain-coast-v1.json")) != CoastModel.SuiteHash)
            throw new InvalidDataException("Changed coast-v1 suite");
        CoastReadout? readout = null;
        if (model != null)
        {
            (readout, Registered) = CoastModel.Load(root, model);
            fingerprint = readout.Fingerprint;
        }
        solver = physics.Mode;
        Policy = readout == null ? "R" : "Coast-B0";
        var level = LevelSuite.Load(root);
        trace = new(Policy, level, judge);
        protocol = new(Policy, id, readout);
        Folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-coast-game-{id}")).FullName;
        try
        {
            states = new(FileName("state.csv"));
            worlds = new(FileName("world.jsonl"));
            wire = new(FileName("wire.jsonl"));
            worker = new(root, wire, model);
            ProcessId = worker.ProcessId;
            Session = new CoastSession(level, judge, physics, (obs, tick) =>
            {
                var result = protocol.Decide(obs, tick, worker.Exchange);
                afterDecision?.Invoke(tick, result);
                return result;
            }) { Clock = clock };
            states.WriteLine(LevelLog.Header);
            Record();
            Ready = Task.Run(() => protocol.Start(worker.Exchange));
        }
        catch
        {
            worker?.Dispose();
            states?.Dispose();
            worlds?.Dispose();
            wire?.Dispose();
            throw;
        }
    }

    void Record()
    {
        states.WriteLine(trace.State(Session.Plane));
        worlds.WriteLine(trace.World());
    }

    public bool TryStep()
    {
        if (Closing != null || !Ready.IsCompleted) return false;
        Ready.GetAwaiter().GetResult();
        if (!Session.TryStep()) return false;
        Record();
        if (Session.Judge.Termination != null) End("Complete");
        return true;
    }

    // Retire before releasing ownership of the plane. Pending work only sees a
    // detached observation, and cannot touch a replacement pilot or a replay branch.
    public Task<CoastGameRecord> End(string reason, int? branchTick = null)
    {
        if (Closing != null) return Closing;
        Session.Retire();
        int tick = Session.Judge.Tick, windows = Session.AppliedWindows;
        string code = Session.Judge.CaseId;
        int seed = Session.Judge.Seed;
        var pending = Session.Pending ?? Ready;
        var score = reason == "Complete" ? trace.Finish() : null;
        Closing = Task.Run(async () =>
        {
            try
            {
                if (score == null)
                {
                    worker.Stop();
                    try { await pending.ConfigureAwait(false); }
                    catch (Exception) when (pending.IsFaulted || pending.IsCanceled) { /* cancelled exchange */ }
                }
                else
                {
                    try { protocol.Close(worker.Close); }
                    catch (Exception) { reason = "CloseFault"; score = null; }
                }
            }
            finally
            {
                using (states)
                using (worlds)
                using (wire)
                    worker.Dispose();
            }
            var result = new CoastGameRecord(CoastGameRecord.Version, id, CoastModel.SuiteHash, Policy, fingerprint,
                solver, code, seed, reason, tick, windows, branchTick, score,
                CoastModel.Hash(FileName("state.csv")), CoastModel.Hash(FileName("world.jsonl")),
                CoastModel.Hash(FileName("wire.jsonl")))
                { AfterCommit = AfterCommit };
            File.WriteAllText(FileName("summary.json"), JsonSerializer.Serialize(result, LevelLog.Json));
            return result;
        });
        return Closing;
    }
}
