using FlightLab;
using System.Security.Cryptography;
using System.Text;

static partial class FeedbackDev
{
    sealed record Manifest(string Format, string Task, string Engines, Dictionary<string,string> Files);
    const string Format = "feedback-dev-1";
    public const string Usage = "FlyBrain.cmd feedback-dev jump|track|wind-v2 native|chrono|both OR feedback-dev verify <batch>";
    static string Config(string task) => task switch
    {
        "jump" or "track" => FileName,
        "wind-v2" => WindFile,
        _ => throw new ArgumentException(Usage)
    };
    static Solver[] Engines(string mode) => mode switch
    {
        "native" => [Solver.Native],
        "chrono" => [Solver.Chrono],
        "both" => [Solver.Native, Solver.Chrono],
        _ => throw new ArgumentException(Usage)
    };

    public static void Run(string root, string[] args)
    {
        if (args is ["verify", var batch])
        {
            var manifest = Parse<Manifest>(File.ReadAllText(Path.Combine(batch, "manifest.json")));
            Require(manifest.Format == Format, "Unknown feedback batch");
            Process(batch, manifest.Task, manifest.Engines, null, manifest);
            return;
        }
        if (args is not [_, "native" or "chrono" or "both"]) throw new ArgumentException(Usage);
        string config = Config(args[0]);
        string dir = Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-feedback-dev-{args[0]}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        foreach (var file in new[] { LevelSuite.FileName, config })
            File.Copy(Path.Combine(root, "docs", file), Path.Combine(dir, file));
        using var physics = new Dynamics(root);
        Process(dir, args[0], args[1], physics, null);
    }

    // Only a fully checked batch gets a manifest. Verification never writes to the batch.
    static void Process(string dir, string task, string mode, Dynamics? physics, Manifest? manifest)
    {
        var files = new Dictionary<string,string>();
        string PathOf(string name) => Path.Combine(dir, name);
        string Record(string name)
        {
            using var stream = File.OpenRead(PathOf(name));
            string digest = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (manifest != null)
                Require(manifest.Files.TryGetValue(name, out string? expected) && digest == expected, "Changed " + name);
            files.Add(name, digest);
            return PathOf(name);
        }

        var plan = Load(Record(Config(task)));
        var suite = LevelSuite.Parse(File.ReadAllBytes(Record(LevelSuite.FileName)));
        var rows = new List<Result>();
        foreach (var engine in Engines(mode))
        {
            physics?.Select(engine);
            foreach (var pilot in new[] { LevelGroup.Z, LevelGroup.R })
            {
                Trace? trim = null;
                foreach (var c in plan.Cases.Where(c => c.Tick == 0 || (task == "jump" ? c.Jump : c.PeriodTicks > 0)))
                {
                    string prefix = $"{engine}-{pilot}-{c.Id}/";
                    if (physics != null)
                    {
                        var run = new Session(physics, suite, c, pilot).Fly(pause: true);
                        Directory.CreateDirectory(PathOf(prefix));
                        File.WriteAllLines(PathOf(prefix + "state.csv"), run.States.Prepend(Header));
                        File.WriteAllLines(PathOf(prefix + "windows.jsonl"), run.Windows);
                        File.WriteAllText(PathOf(prefix + "events.json"), Json(run.Events));
                    }
                    string[] states = File.ReadAllLines(Record(prefix + "state.csv"));
                    Require(states.FirstOrDefault() == Header, "Bad state header");
                    var trace = new Trace(states[1..], File.ReadAllLines(Record(prefix + "windows.jsonl")),
                        Parse<JumpRecord[]>(File.ReadAllText(Record(prefix + "events.json"))));
                    rows.Add(Replay(suite, plan, c, engine, pilot, trace, trim));
                    if (c.Tick == 0) trim = trace;
                }
            }
        }
        string summary = Json(rows);
        string csv = Csv(rows);
        if (physics != null)
        {
            File.WriteAllText(PathOf("summary.json"), summary);
            File.WriteAllText(PathOf("episodes.csv"), csv);
        }
        Require(File.ReadAllText(Record("summary.json")) == summary && File.ReadAllText(Record("episodes.csv")) == csv,
            "Feedback results differ from replay");
        if (manifest != null)
            Require(files.Count == manifest.Files.Count, "Unexpected manifest entries");
        else
            File.WriteAllText(PathOf("manifest.json"), Json(new Manifest(Format, task, mode, files)));

        foreach (var g in rows.GroupBy(r => (r.Engine, r.Pilot, r.Kind)))
            Console.WriteLine($"{g.Key} {g.Count(r => r.MeetsDiagnostic)}/{g.Count()}");
        Console.WriteLine($"Verified {rows.Count} episodes, {rows.Sum(r => r.Level.Steps)} steps, {files.Count} files.");
    }

    internal static string Csv(List<Result> rows)
    {
        var text = new StringBuilder("engine,pilot,case,kind,event_tick,visible_tick,recovery_ticks,meets_diagnostic," +
            "tracking_height_m,tracking_speed_mps,tracking_heading_deg,tracking_bank_deg,variation," +
            "sat_pitch,sat_roll,sat_yaw,sat_thrust,level_failure\n");
        foreach (var r in rows)
        {
            var e = r.TrackingRmse;
            var sat = r.Level.Saturation;
            text.Append(FormattableString.Invariant(
                $"{r.Engine},{r.Pilot},{r.Case},{r.Kind},{r.EventTick},{r.VisibleTick},{r.RecoveryTicks},{r.MeetsDiagnostic},{e?.HeightM},{e?.AirspeedMps},{e?.HeadingDeg},{e?.BankDeg},{r.Level.Variation.Sum()},{sat[0]},{sat[1]},{sat[2]},{sat[3]},{r.Level.Failure}\n"));
        }
        return text.ToString();
    }
}
