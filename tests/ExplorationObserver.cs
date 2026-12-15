using FlightLab;
using System.Diagnostics;
using System.Text.Json;

// The console observer reads committed frames. Its wall clock and review cursor
// never drive the aircraft, issue commands or contribute samples to the short batch.
static partial class ExplorationBatch
{
    const string ObservationFormat = "FLY-003/af-01-observation-v1";
    static Trial ObservationTrial() => new(15, "zero", 1, Schedule(0).Hash);

    public static void Observe(string root, bool fast)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af01-observe-{Guid.NewGuid():N}")).FullName;
        Console.WriteLine($"AF-01 observation: {dir}");
        Console.WriteLine("Native | zero input | no gates, model or time limit");
        var clock = new Stopwatch();
        var history = new OpenState[1200];
        bool keyboard = !fast && !Console.IsInputRedirected;
        if (keyboard) Console.WriteLine("Space: pause/resume | Left/Right: review | Enter: live | Esc: end");
        void Display(OpenState s, int committed)
        {
            var p = s.Position;
            if (committed >= 120 && clock.ElapsedTicks > 0)
                Console.Write($"zero {committed / 120.0 / clock.Elapsed.TotalSeconds:F2}x   ");
            Console.WriteLine($"step {s.Tick,6}   x {p.X,8:F1} m   h {p.Y,6:F1} m   z {p.Z,8:F1} m   speed {s.Velocity.Length(),6:F2} m/s");
        }
        void Watch(Exploration flight)
        {
            int tick = flight.Tick;
            if (!clock.IsRunning) clock.Start();
            var live = Snapshot(tick, flight.Plane, null);
            history[tick % history.Length] = live;
            if (tick == 1 || tick % 120 == 0) Display(live, tick);
            if (fast) return;
            int cursor = tick;
            while (true)
            {
                if (keyboard && Console.KeyAvailable)
                {
                    switch (Console.ReadKey(true).Key)
                    {
                        case ConsoleKey.Escape:
                            flight.Interrupt(OpenEnd.Exit);
                            return;
                        case ConsoleKey.Spacebar:
                            flight.Paused = !flight.Paused;
                            cursor = tick;
                            break;
                        case ConsoleKey.LeftArrow: cursor = Math.Max(Math.Max(1, tick - history.Length + 1), cursor - 1); break;
                        case ConsoleKey.RightArrow: cursor = Math.Min(tick, cursor + 1); break;
                        case ConsoleKey.Enter: cursor = tick; flight.Paused = false; break;
                        default: continue;
                    }
                    flight.Reviewing = cursor != tick;
                    Console.Write(flight.Reviewing ? "Review " : flight.Paused ? "Paused " : "Live ");
                    Display(history[cursor % history.Length], tick);
                }
                if (flight.Paused || flight.Reviewing)
                {
                    clock.Stop();
                    Thread.Sleep(16);
                    continue;
                }
                clock.Start();
                if (clock.Elapsed.TotalSeconds >= tick / 120.0) return;
                Thread.Sleep(1);
            }
        }

        WriteObservation(root, dir, Watch);
        VerifyObservation(dir);
    }

    static Run WriteObservation(string root, string dir, Action<Exploration> watch)
    {
        var row = Capture(root, dir, ObservationTrial(), Schedule(0).Actions, watch);
        var record = Manifest([row]) with { Format = ObservationFormat };
        File.WriteAllText(Path.Combine(dir, "observation.json"), Encode(record));
        return row;
    }

    public static void VerifyObservation(string dir)
    {
        var data = JsonSerializer.Deserialize<Batch>(File.ReadAllText(Path.Combine(dir, "observation.json")), Json);
        if (data?.Runs is not [{ } row] || data != (Manifest(data.Runs) with { Format = ObservationFormat }) ||
            row.Trial != ObservationTrial() || row.Session == Guid.Empty)
            throw new InvalidDataException("Expected one AF-01 zero-input observation");
        Replay(Path.Combine(dir, row.Trial.Folder()), row, Schedule(0).Actions, observation: true);
        Console.WriteLine($"Verified observation: {row.Steps} steps, {row.Windows} windows, {row.Parts.Length} segments, {row.End}");
    }
}
