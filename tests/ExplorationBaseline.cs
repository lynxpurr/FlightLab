using FlightLab;
using System.Security.Cryptography;
using System.Text.Json;
using static FlightLab.Exploration;

static class ExplorationBaseline
{
    const string Plan = "931DEA3230A81621E999AA8F83AA6454562081CC3AD726E29F788F1C9FE39F78";
    const int Budget = 14400;
    enum Kind { Zero, Random, Local }
    sealed record Case(int Heading, uint Seed, int Sign, Kind Pilot);
    sealed record Decision(int Window, int Tick, float Bank, Controls Command);
    sealed record Endpoint(OpenState State, bool Touch, bool Fault);
    sealed record Recording(Case Trial, List<Endpoint> Frames, List<Decision> Decisions);
    sealed record Entry(Case Trial, string File, string SHA256, int Steps, OpenEnd End);

    // No scene, pose, partner record or score is accessible to the controller.
    sealed class Controller(Kind pilot, uint seed, int sign)
    {
        uint state = seed;
        int direction, next;

        int Draw()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 1) == 1 ? sign : -sign;
        }

        public Controls Decide(int window, float bank)
        {
            if (window != next || !float.IsFinite(bank)) throw new InvalidDataException("AF-05 invalid input");
            next++;
            int phase = window % 100;
            if (pilot == Kind.Zero || window < 100 || phase >= 40) return default;
            if (phase == 0)
                direction = pilot == Kind.Random ? Draw() : bank == 0 ? sign : -Math.Sign(bank);
            return new(0, direction * (phase < 20 ? .125f : -.125f), direction * .25f, 0, false);
        }
    }

    static IEnumerable<Case> Cases()
    {
        foreach (int heading in new[] { -15, 15 })
        foreach (uint seed in new uint[] { 65001, 65002 })
        foreach (int sign in new[] { -1, 1 })
        foreach (var pilot in Enum.GetValues<Kind>())
            yield return new(heading, seed, sign, pilot);
    }

    static Controller Create(Case trial) => new(trial.Pilot, trial.Pilot == Kind.Random ? trial.Seed : 0, trial.Sign);

    static Endpoint Capture(int tick, Flight f, OpenEnd? end) =>
        new(OpenState.Snapshot(tick, f, end), f.Ground || f.Landed || f.Contacts > 0, f.End);

    static Recording Fly(string root, Case trial)
    {
        using var flight = new Exploration(root, trial.Heading, Budget);
        var pilot = Create(trial);
        var result = new Recording(trial, [Capture(0, flight.Plane, null)], []);
        while (flight.End == null)
        {
            if (flight.Tick % WindowSteps == 0)
            {
                var request = flight.Request() ?? throw new InvalidDataException("AF-05 observation");
                var action = pilot.Decide(request.Window, request.Sense.Bank);
                if (!flight.Reply(request, action)) throw new InvalidDataException("AF-05 reply");
                result.Decisions.Add(new(request.Window, request.Tick, request.Sense.Bank, action));
            }
            if (!flight.TryStep()) throw new InvalidDataException("AF-05 stalled");
            result.Frames.Add(Capture(flight.Tick, flight.Plane, flight.End));
        }
        return result;
    }

    // Drive a fresh aircraft without borrowing any commands or observations from the live run.
    static void Replay(Recording run)
    {
        var f = Start(run.Trial.Heading);
        var pilot = Create(run.Trial);
        int steps = run.Frames.Count-1;
        if (steps <= 0 || steps > Budget || run.Frames[0] != Capture(0, f, null) ||
            run.Decisions.Count != (steps+WindowSteps-1)/WindowSteps)
            throw new InvalidDataException("AF-05 recording length or start");
        Controls held = default;
        for (int t = 0; t < steps; t++)
        {
            if (t % WindowSteps == 0)
            {
                int w = t/WindowSteps;
                held = pilot.Decide(w, f.Bank);
                if (run.Decisions[w] != new Decision(w, t, f.Bank, held))
                    throw new InvalidDataException($"AF-05 decision at {t}");
            }
            f.Advance(held);
            LevelBaseline.CheckState(f, 0, held);
            var end = Termination(f, t+1, Budget);
            if ((end != null) != (t+1 == steps) || run.Frames[t+1] != Capture(t+1, f, end))
                throw new InvalidDataException($"AF-05 endpoint at {t+1}");
        }
    }

    public static void Run(string root, string? verify)
    {
        if (ExplorationBatch.Hash(Path.Combine(root, "docs", "flybrain-exploration-baseline-plan.md")) != Plan)
            throw new InvalidDataException("AF-05 changed registration");
        string dir = verify ?? Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af05-baseline-{Guid.NewGuid():N}");
        if (verify == null) Directory.CreateDirectory(dir);
        var entries = new List<Entry>();
        string Publish(string name, object data)
        {
            var path = Path.Combine(dir, name);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(data, ExplorationBatch.Json);
            if (verify == null)
            {
                using var output = File.Open(path, FileMode.CreateNew);
                output.Write(bytes);
            }
            else if (!File.ReadAllBytes(path).SequenceEqual(bytes))
                throw new InvalidDataException($"AF-05 changed record {name}");
            return Convert.ToHexString(SHA256.HashData(bytes));
        }

        foreach (var trial in Cases())
        {
            var run = Fly(root, trial);
            Replay(run);
            string file = $"run-{entries.Count:D2}.json";
            var last = run.Frames[^1].State;
            entries.Add(new(trial, file, Publish(file, run), last.Tick, last.End!.Value));
        }
        if (entries.Count != 24 || entries.Select(e => e.Trial).Distinct().Count() != 24)
            throw new InvalidDataException("AF-05 incomplete plan");
        Publish("summary.json", new
        {
            Format = "FLY-003/af-05-baseline-v1", Plan, Engine = Solver.Native, Hz = 120, WindowSteps,
            BudgetSteps = Budget, HalfWidth, Grid = new { Origin = new[] { -HalfWidth, -HalfWidth },
                CellMeters = 160, Mask = Enumerable.Repeat(new string('1', 125), 125) },
            Flights = entries.Count, Steps = entries.Sum(e => e.Steps), Entries = entries
        });
        if (!Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet()
                .SetEquals(entries.Select(e => e.File).Append("summary.json")))
            throw new InvalidDataException("AF-05 inventory");
        Console.WriteLine($"PASS AF-05 {entries.Count} flights with replay, {entries.Sum(e => e.Steps)} steps: {dir}");
    }

    public static int Checks()
    {
        int count = 0;
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException($"AF-05 failed: {name}");
            count++;
        }

        foreach (var kind in Enum.GetValues<Kind>())
        {
            var a = new Controller(kind, 65001, 1);
            var b = new Controller(kind, 65001, -1);
            var again = new Controller(kind, 65001, 1);
            for (int w = 0; w < 300; w++)
            {
                float bank = w == 200 ? .2f : w == 100 ? 0 : -.1f;
                var c = a.Decide(w, bank);
                var opposite = b.Decide(w, -bank);
                if (c != again.Decide(w, bank) || c != (opposite with { Roll = -opposite.Roll, Yaw = -opposite.Yaw }))
                    throw new InvalidDataException("AF-05 reset or reflection");
                bool active = kind != Kind.Zero && w >= 100 && w % 100 < 40;
                if (!active && c != default || active && (Math.Abs(c.Yaw) != .25f ||
                    c.Roll != (w % 100 < 20 ? .5f : -.5f) * c.Yaw || c.Pitch != 0 || c.Thrust != 0 || c.Brake))
                    throw new InvalidDataException("AF-05 turn budget");
                if (kind == Kind.Local && active && c.Yaw != (w < 200 ? .25f : -.25f))
                    throw new InvalidDataException("AF-05 latched direction");
            }
            bool rejected = false;
            try { a.Decide(301, 0); }
            catch (InvalidDataException) { rejected = true; }
            Check($"{kind} ordered windows", rejected);
        }
        Check("registered groups", Cases().Distinct().Count() == 24);
        Console.WriteLine($"PASS AF-05 {count} protocol checks");
        return count;
    }
}
