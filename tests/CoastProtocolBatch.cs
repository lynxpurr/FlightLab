using FlightLab;
using System.Security.Cryptography;
using System.Text.Json;

// The manifest fixes the complete Z/R plan. Replay reads states and messages, never a policy.
static partial class CoastProtocolBatch
{
    const string Format = "FLY-002/coast-v1/protocol-2/ZR-1";
    const string SuiteHash = "78E19F153BC79CCA6413D82B45CBA8E1ADAD279577CA2AD4FFA06ABE60E01A36";
    static readonly JsonSerializerOptions Json = LevelLog.Json;
    sealed record Id(Solver Solver, string Policy, string Case, int Seed)
    {
        public string Folder => $"{Solver}-{Policy}-{Case}-{Seed}";
    }
    sealed record Result(string Gates, CoastEvent? FirstViolation, string? FirstObject, CoastEvent Termination,
        CoastGap? Closest, int? ClosestTick, int? ContactTick, int? RecoveryTicks, bool Passed);
    sealed record Episode(Id Id, string Session, Result Score, string StateHash, string WorldHash, string WireHash);
    sealed record Batch(string Format, bool Chrono, Guid Build, string WorkerHash, List<Episode> Episodes);

    static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static IEnumerable<Id> Plan(CoastConfig config, bool chrono) =>
        from solver in (chrono ? new[] { Solver.Native, Solver.Chrono } : [Solver.Native])
        from policy in new[] { "Z", "R" }
        from name in config.CaseIds
        from variant in config.Variants
        select new Id(solver, policy, name, variant.Seed);

    sealed class Trace(Id id, LevelSuite level, CoastJudge judge)
    {
        int lastUnstable;
        public string State(Flight f) =>
            LevelLog.State(judge.Tick, f, id.Policy, level.Errors(level.Observe(f)));

        public string World()
        {
            if (judge.StableTicks == 0) lastUnstable = judge.Tick;
            var scene = judge.Geometry;
            return JsonSerializer.Serialize(new
            {
                id.Case, id.Seed, judge.Tick, scene.Solids, scene.Crossings, judge.Nearest, scene.Closest,
                scene.ClosestTick, scene.ContactTick, judge.StableTicks, judge.FirstViolation,
                judge.FirstViolationObjectId, judge.FirstViolationPoint, judge.Termination
            }, Json);
        }

        public Result Finish()
        {
            var scene = judge.Geometry;
            int? recovery = judge.StableTicks == judge.Config.FinishWindowTicks && scene.Crossings.Count == scene.StageCount
                ? Math.Max(0, lastUnstable + 1 - scene.Crossings[^1].Tick) : null;
            return new(string.Join(" ", scene.Crossings.Select(c => c.GateId ?? "miss")),
                judge.FirstViolation, judge.FirstViolationObjectId, judge.Termination ?? throw new InvalidDataException("Missing finish"),
                scene.Closest, scene.ClosestTick, scene.ContactTick, recovery, judge.Passed);
        }
    }

    internal static CoastObservation Visible(string arm, CoastObservation input) => arm == "M"
        ? input with { Scene = input.Scene with { Near = [new double[8], new double[8]] } } : input;

    static Episode Capture(string root, string dir, Id id, LevelSuite level, CoastConfig config, Dynamics physics,
        CoastReadout? readout = null, string? model = null, CoastCounterfactual? local = null, string? rewire = null)
    {
        Directory.CreateDirectory(dir);
        string session = Guid.NewGuid().ToString("N");
        var protocol = local == null ? new CoastProtocol(readout == null ? id.Policy : "Coast-B0", session, readout) : null;
        var judge = new CoastJudge(config, id.Case, id.Seed);
        var trace = new Trace(id, level, judge);
        string csv = Path.Combine(dir, "state.csv"), world = Path.Combine(dir, "world.jsonl"), wire = Path.Combine(dir, "wire.jsonl");
        using (var states = new StreamWriter(csv))
        using (var frames = new StreamWriter(world))
        using (var messages = new StreamWriter(wire))
        using (var worker = local == null ? new CoastWorker(root, messages, model, rewire) : null)
        {
            protocol?.Start(worker!.Exchange);
            var flight = new CoastSession(level, judge, physics, (obs, tick) => local != null
                ? local.Decide(obs, tick, session, messages.WriteLine)
                : protocol!.Decide(Visible(id.Policy, obs), tick, worker!.Exchange));
            states.WriteLine(LevelLog.Header);
            void Record()
            {
                states.WriteLine(trace.State(flight.Plane));
                frames.WriteLine(trace.World());
            }
            Record();
            while (judge.Termination == null)
            {
                if (flight.TryStep()) Record();
                else flight.Pending!.GetAwaiter().GetResult();
            }
            flight.Retire();
            protocol?.Close(worker!.Close);
        }
        return new(id, session, trace.Finish(), Hash(csv), Hash(world), Hash(wire));
    }

    static void Replay(string dir, Episode row, CoastConfig config, LevelSuite level, CoastReadout? readout = null,
        CoastCounterfactual? local = null)
    {
        var id = row.Id;
        var judge = new CoastJudge(config, id.Case, id.Seed);
        var trace = new Trace(id, level, judge);
        var flight = Flight.Level();
        var protocol = local == null ? new CoastProtocol(readout == null ? id.Policy : "Coast-B0", row.Session, readout) : null;
        string csv = Path.Combine(dir, "state.csv"), world = Path.Combine(dir, "world.jsonl"), wire = Path.Combine(dir, "wire.jsonl");
        if (Hash(csv) != row.StateHash || Hash(world) != row.WorldHash || Hash(wire) != row.WireHash)
            throw new InvalidDataException($"Changed evidence for {id.Folder}");
        using var states = File.OpenText(csv);
        using var frames = File.OpenText(world);
        using var messages = File.OpenText(wire);
        InvalidDataException Error(string field) => new($"{id.Folder} tick {judge.Tick}: invalid {field}");
        string Exchange(string expected)
        {
            var exchange = JsonSerializer.Deserialize<BrainExchange>(messages.ReadLine() ?? throw Error("missing exchange"), Json);
            if (exchange == null || exchange.Request != expected || !double.IsFinite(exchange.ElapsedMs) || exchange.ElapsedMs < 0)
                throw Error("request");
            return exchange.Reply;
        }
        protocol?.Start(Exchange);
        if (states.ReadLine() != LevelLog.Header || states.ReadLine() != trace.State(flight) || frames.ReadLine() != trace.World())
            throw Error("reset state");
        Controls held = default;
        while (judge.Termination == null)
        {
            if (judge.Tick % config.ControlTicks == 0)
            {
                var obs = CoastObservation.Capture(level, flight, judge);
                held = local == null ? protocol!.Decide(Visible(id.Policy, obs), judge.Tick, Exchange)
                    : local.Decide(obs, judge.Tick, row.Session, expected =>
                    {
                        if (messages.ReadLine() != expected) throw Error("counterfactual decision");
                    });
            }
            string state = states.ReadLine() ?? throw Error("missing state");
            LevelLog.Restore(state, flight);
            LevelBaseline.CheckState(flight, 0, held);
            judge.Observe(flight);
            if (state != trace.State(flight) || frames.ReadLine() != trace.World()) throw Error("state or world");
        }
        protocol?.Close(Exchange);
        if (!states.EndOfStream || !frames.EndOfStream || !messages.EndOfStream || trace.Finish() != row.Score)
            throw Error("terminal frame or score");
    }

    public static void Run(string root, bool chrono)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "reports", "coast-protocol",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")).FullName;
        Console.WriteLine($"Coast protocol records: {dir}");
        string file = Path.Combine(dir, "suite.json");
        File.Copy(Path.Combine(root, "docs", "flybrain-coast-v1.json"), file);
        if (Hash(file) != SuiteHash) throw new InvalidDataException("Changed coast-v1 suite");
        var config = CoastConfig.Parse(File.ReadAllText(file));
        var level = LevelSuite.Load(root);
        var batch = new Batch(Format, chrono, typeof(CoastProtocol).Module.ModuleVersionId,
            Hash(Path.Combine(root, "flybrain", "coast.py")), []);
        using var physics = new Dynamics(root);
        foreach (var id in Plan(config, chrono))
        {
            if (physics.Mode != id.Solver) physics.Select(id.Solver);
            var result = Capture(root, Path.Combine(dir, id.Folder), id, level, config, physics);
            batch.Episodes.Add(result);
            Console.WriteLine($"{id.Folder} {result.Score.Gates} {result.Score.FirstViolation?.Reason ?? "pass"}");
        }
        File.WriteAllText(Path.Combine(dir, "summary.json"),
            JsonSerializer.Serialize(batch, new JsonSerializerOptions(Json) { WriteIndented = true }));
        Verify(root, dir);
    }

    public static void Verify(string root, string dir)
    {
        var batch = JsonSerializer.Deserialize<Batch>(File.ReadAllText(Path.Combine(dir, "summary.json")), Json);
        string file = Path.Combine(dir, "suite.json");
        if (batch?.Format != Format || Hash(file) != SuiteHash || batch.Build == Guid.Empty ||
            batch.WorkerHash.Length != 64 || !batch.WorkerHash.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid coast batch");
        var config = CoastConfig.Parse(File.ReadAllText(file));
        var level = LevelSuite.Load(root);
        var plan = Plan(config, batch.Chrono).ToArray();
        if (!batch.Episodes.Select(e => e.Id).SequenceEqual(plan) ||
            batch.Episodes.Select(e => e.Session).Distinct().Count() != plan.Length ||
            !Directory.GetDirectories(dir).Select(Path.GetFileName).ToHashSet().SetEquals(plan.Select(id => id.Folder)))
            throw new InvalidDataException("Incomplete coast matrix or reused session");
        foreach (var row in batch.Episodes) Replay(Path.Combine(dir, row.Id.Folder), row, config, level);
        Console.WriteLine($"Verified {plan.Length} coast episodes from states, worlds and protocol exchanges.");
        bool ok = true;
        foreach (var group in batch.Episodes.GroupBy(e => (e.Id.Solver, e.Id.Policy)))
        {
            int passes = group.Count(e => e.Score.Passed);
            int contacts = group.Count(e => e.Score.ContactTick != null);
            var cases = group.GroupBy(e => e.Id.Case).Select(g => g.Count(e => e.Score.Passed)).ToArray();
            Console.WriteLine($"{group.Key} {passes}/20 (S1-S5: {string.Join(", ", cases)}), contacts {contacts}/20");
            if (group.Key.Policy == "R" && (passes < 17 || cases.Min() < 3 || contacts != 0)) ok = false;
        }
        if (!ok) throw new InvalidDataException("Coast rule below acceptance thresholds");
    }
}
