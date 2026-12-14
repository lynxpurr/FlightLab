using FlightLab;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    const string Format = "FLY-003/af-01-v1";
    const int SegmentSteps = 30 * 120;
    const int WindowCount = ShortSteps / WindowSteps;
    internal static readonly JsonSerializerOptions Json = new(LevelLog.Json) { IncludeFields = true };
    internal static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    sealed record Trial(int Heading, string Source, int Repeat, string TableHash)
    {
        public string Folder() => $"{(Heading < 0 ? "left" : "right")}-{Source}-{Repeat}";
    }

    sealed record Run(Trial Trial, Guid Session, int Steps, int Windows, OpenEnd End, string[] Parts);
    sealed record Batch(string Format, Solver Solver, int Seed, int Hz, int WindowSteps, int HalfWidthM,
        string? Model, string? Assist, Run[] Runs);
    static Batch Manifest(Run[] runs) => new(Format, Solver.Native, 63001, 120, WindowSteps, HalfWidth, null, null, runs);

    sealed record State(int Tick, Vector3 Position, Vector3 Velocity, Quaternion Attitude,
        Vector3 BodyRate, float Throttle, float Power, Controls Applied, OpenEnd? End);
    static State Snapshot(int tick, Flight f, OpenEnd? end) =>
        new(tick, f.Pos, f.Vel, f.Att, f.Omega, f.Throttle, f.Power, f.Input, end);
    sealed record Header(Guid Session, string? PreviousHash, State Start);
    sealed record Decision(OpenRequest Request, string Source, Controls Raw);

    // Freeze the expanded CSV (UTF-8, LF) before the first run. No feedback enters this table.
    static (Controls[] Actions, string Hash) Schedule(int sign)
    {
        string expected = sign switch
        {
             0 => "A5E2432E38A00B5080CDB8176D63E9EEC07BDF6E9A0C667E9CB1D6E3936D38C3",
            -1 => "3337C15F67DA170F7087F91F736D4247668C9D349223E20FE6D1C1944D145CEC",
             1 => "746C13F93C73565F4D3DC269D0CDDDF6015DA1935B6C0FDCA3F6292D1E544A4D",
             _ => throw new ArgumentOutOfRangeException(nameof(sign))
        };
        var csv = new StringBuilder("seq,pitch,roll,yaw,thrust\n");
        var actions = new Controls[WindowCount];
        for (int n = 0; n < actions.Length; n++)
        {
            int yaw = n switch { >= 100 and < 140 => sign, >= 400 and < 440 => -sign, _ => 0 };
            int roll = n % 100 < 20 ? yaw : -yaw;
            var u = actions[n] = new(0, roll / 8f, yaw / 4f, 0, false);
            csv.Append(FormattableString.Invariant($"{n},{u.Pitch},{u.Roll},{u.Yaw},{u.Thrust}\n"));
        }
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(csv.ToString()))) != expected)
            throw new InvalidDataException("Changed AF-01 control schedule");
        return (actions, expected);
    }

    static IEnumerable<(Trial Trial, Controls[] Actions)> Plan()
    {
        foreach (int heading in new[] { -15, 15 })
        foreach (string source in new[] { "zero", "recorded" })
        {
            var table = Schedule(source == "zero" ? 0 : Math.Sign(heading));
            for (int repeat = 1; repeat <= 2; repeat++)
                yield return (new Trial(heading, source, repeat, table.Hash), table.Actions);
        }
    }

    static string Part(int index) => $"part-{index:D3}.jsonl";

    static Run Capture(string root, string batch, Trial trial, Controls[] actions, Action<Exploration>? observe = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(batch, trial.Folder())).FullName;
        using var flight = new Exploration(root, trial.Heading, observe == null ? ShortSteps : null);
        var zero = trial.Source == "zero" ? new ZeroFlight(flight.Plane) : null;
        var parts = new List<string>();
        while (flight.End == null)
        {
            string file = Path.Combine(dir, Part(parts.Count));
            using (var output = new StreamWriter(file))
            {
                output.WriteLine(Encode(new Header(flight.Session, parts.LastOrDefault(),
                    Snapshot(flight.Tick, flight.Plane, null))));
                for (int k = 0; k < SegmentSteps && flight.End == null; k++)
                {
                    if (flight.Tick % WindowSteps == 0)
                    {
                        var request = flight.Request() ?? throw new InvalidOperationException("Missing AF-01 observation");
                        var action = actions[request.Window % actions.Length];
                        if (!flight.Reply(request, action)) throw new InvalidOperationException("Unexpected AF-01 reply");
                        output.WriteLine(Encode(new Decision(request, trial.Source, action)));
                    }
                    if (!flight.TryStep()) throw new InvalidOperationException("AF-01 clock stalled");
                    if (zero != null)
                    {
                        zero.Commit(flight.Tick);
                        if (zero.Position != flight.Plane.Pos) throw new InvalidDataException($"Zero mismatch at {flight.Tick}");
                    }
                    if (flight.End == null) observe?.Invoke(flight);
                    output.WriteLine(Encode(Snapshot(flight.Tick, flight.Plane, flight.End)));
                }
            }
            parts.Add(Hash(file));
        }
        return new(trial, flight.Session, flight.Tick, flight.Windows, flight.End.Value, parts.ToArray());
    }

    public static void Record(string root)
    {
        string batch = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af01-{Guid.NewGuid():N}")).FullName;
        Console.WriteLine($"AF-01 records: {batch}");
        WriteBatch(root, batch);
        Verify(batch);
    }

    static Batch WriteBatch(string root, string batch)
    {
        var plan = Plan().ToArray();
        var result = Manifest(plan.Select(p => Capture(root, batch, p.Trial, p.Actions)).ToArray());
        File.WriteAllText(Path.Combine(batch, "summary.json"), Encode(result));
        return result;
    }

    public static void Verify(string batch)
    {
        var rows = JsonSerializer.Deserialize<Batch>(File.ReadAllText(Path.Combine(batch, "summary.json")), Json)
            ?? throw new InvalidDataException("Empty AF-01 summary");
        var plan = Plan().ToArray();
        if (rows != Manifest(rows.Runs) || rows.Runs.Any(r => r is null) ||
            !rows.Runs.Select(r => r.Trial).SequenceEqual(plan.Select(p => p.Trial))
            || rows.Runs.Any(r => r.Session == Guid.Empty) || rows.Runs.Select(r => r.Session).Distinct().Count() != plan.Length
            || !Directory.EnumerateDirectories(batch).Select(Path.GetFileName).ToHashSet().SetEquals(plan.Select(p => p.Trial.Folder())))
            throw new InvalidDataException("Incorrect AF-01 plan, sessions or recordings");

        var repeats = new Dictionary<(int, string), string>();
        foreach (var (row, item) in rows.Runs.Zip(plan))
        {
            string digest = Replay(Path.Combine(batch, item.Trial.Folder()), row, item.Actions);
            var key = (item.Trial.Heading, item.Trial.Source);
            if (!repeats.TryAdd(key, digest) && repeats[key] != digest)
                throw new InvalidDataException($"Non-repeatable AF-01 trajectory: {key}");
            Console.WriteLine($"Verified {item.Trial.Folder()}: {row.Steps} steps, {row.Windows} windows, {row.End}");
        }
        Console.WriteLine($"Verified AF-01 Native: {plan.Length} runs, {repeats.Count} repeated conditions, no model");
    }

    // Replay with Flight.Advance on a fresh aircraft, independently of the live request/commit loop.
    // No recorded action, coordinate, event or local checksum is trusted as a simulation input.
    static string Replay(string dir, Run row, Controls[] actions, bool observation = false)
    {
        bool validEnd = observation ? row.End is OpenEnd.Boundary or OpenEnd.Exit :
            row.Steps == ShortSteps && row.End == OpenEnd.Complete;
        if (!validEnd || row.Steps <= 0 || row.Windows != 1 + (row.Steps - 1) / WindowSteps ||
            row.Parts.Length != 1 + (row.Steps - 1) / SegmentSteps ||
            !Directory.EnumerateFiles(dir).Select(Path.GetFileName).ToHashSet().SetEquals(Enumerable.Range(0, row.Parts.Length).Select(Part)))
            throw new InvalidDataException($"Incomplete AF-01 recording: {row.Trial.Folder()}");

        using var trajectory = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var plane = Start(row.Trial.Heading);
        int tick = 0;
        Controls held = default;
        string? previous = null;
        for (int i = 0; i < row.Parts.Length; i++)
        {
            string file = Path.Combine(dir, Part(i));
            if (Hash(file) != row.Parts[i]) throw new InvalidDataException($"Changed AF-01 part {i}");
            using var input = File.OpenText(file);
            void Expect(string kind, string expected)
            {
                if (input.ReadLine() != expected)
                    throw new InvalidDataException($"{row.Trial.Folder()} tick {tick}: invalid {kind}");
            }
            Expect("segment", Encode(new Header(row.Session, previous, Snapshot(tick, plane, null))));
            for (int k = 0; k < SegmentSteps && tick < row.Steps; k++)
            {
                if (tick % WindowSteps == 0)
                {
                    var request = new OpenRequest(row.Session, tick / WindowSteps, tick, OpenSense.Capture(plane));
                    held = actions[request.Window % actions.Length];
                    Expect("window", Encode(new Decision(request, row.Trial.Source, held)));
                }
                plane.Advance(held);
                LevelBaseline.CheckState(plane, 0, held);
                tick++;
                var end = Termination(plane, tick, observation ? null : ShortSteps);
                // Exit is an operator event. It cannot override a physical terminal event.
                if (observation && tick == row.Steps && row.End == OpenEnd.Exit) end ??= OpenEnd.Exit;
                if (end != (tick == row.Steps ? row.End : null))
                    throw new InvalidDataException($"Unexpected AF-01 event {end} at {tick}");
                string state = Encode(Snapshot(tick, plane, end));
                Expect("state", state);
                trajectory.AppendData(Encoding.UTF8.GetBytes(state));
            }
            if (!input.EndOfStream) throw new InvalidDataException("Extra AF-01 record");
            previous = row.Parts[i];
        }
        return Convert.ToHexString(trajectory.GetHashAndReset());
    }
}
