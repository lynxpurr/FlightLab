using FlightLab;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

// Rebuild errors from position, velocity and orientation. Recorded scores are never input to the judge.
static class LevelLog
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    internal const string Header = "tick,x,y,z,vx,vy,vz,qx,qy,qz,qw,wx,wy,wz,wind_x,wind_y,wind_z,throttle,power," +
        "pitch,roll,yaw,thrust,brake,gear,hook,auto,group,ground,landed,travel_x,travel_y,travel_z,fault,height_error_m,speed_error_mps,heading_error_deg,bank_error_deg";

    internal static string State(int tick, Flight f, string group, LevelAxes e) => string.Create(CultureInfo.InvariantCulture,
        $"{tick},{f.Pos.X},{f.Pos.Y},{f.Pos.Z},{f.Vel.X},{f.Vel.Y},{f.Vel.Z},{f.Att.X},{f.Att.Y},{f.Att.Z},{f.Att.W}," +
        $"{f.Omega.X},{f.Omega.Y},{f.Omega.Z},{f.Wind.X},{f.Wind.Y},{f.Wind.Z},{f.Throttle},{f.Power}," +
        $"{f.Input.Pitch},{f.Input.Roll},{f.Input.Yaw},{f.Input.Thrust},{f.Input.Brake},{f.Gear},{f.Hook},{f.Auto.Active}," +
        $"{group},{f.Ground},{f.Landed},{f.Travel.X},{f.Travel.Y},{f.Travel.Z},{f.Failure != ""},{e.HeightM},{e.AirspeedMps},{e.HeadingDeg},{e.BankDeg}");

    public static LevelResult Record(string dir, LevelSuite suite, Dynamics physics, LevelCase c, LevelGroup group,
        List<LevelAxes> trace, List<double> latency)
    {
        Directory.CreateDirectory(dir);
        using var state = new StreamWriter(Path.Combine(dir, "state.csv"));
        using var windows = new StreamWriter(Path.Combine(dir, "windows.jsonl"));
        state.WriteLine(Header);
        return LevelBaseline.Fly(physics, suite, c, group, (k, f, e) =>
        {
            state.WriteLine(State(k, f, group.ToString(), e));
            if (k % (suite.PhysicsHz / 2) == 0) trace.Add(e);
        }, w =>
        {
            latency.Add(w.DecisionMs);
            windows.WriteLine(JsonSerializer.Serialize(w, Json));
        });
    }

    internal static void Restore(string row, Flight f)
    {
        var fields = row.Split(',');
        if (fields.Length != 38) throw new InvalidDataException("Bad level CSV field count");
        float Read(int i) => float.Parse(fields[i], CultureInfo.InvariantCulture);
        f.Pos = new(Read(1), Read(2), Read(3));
        f.Vel = new(Read(4), Read(5), Read(6));
        f.Att = new(Read(7), Read(8), Read(9), Read(10));
        f.Omega = new(Read(11), Read(12), Read(13));
        f.Wind = new(Read(14), Read(15), Read(16));
        f.Throttle = Read(17);
        f.Power = Read(18);
        f.Input = new(Read(19), Read(20), Read(21), Read(22), bool.Parse(fields[23]));
        f.Ground = bool.Parse(fields[28]);
        f.Landed = bool.Parse(fields[29]);
        f.Travel = new(Read(30), Read(31), Read(32));
        f.Failure = bool.Parse(fields[33]) ? "recorded" : "";
    }

    public static LevelResult Replay(string dir, LevelSuite suite, LevelCase c, LevelGroup group) =>
        Replay(dir, suite, c, group.ToString(), null);

    internal static LevelResult Replay(string dir, LevelSuite suite, LevelCase c, string group,
        Action<LevelWindow>? verify, int brainSteps = 0, bool independentCase = false)
    {
        using var state = File.OpenText(Path.Combine(dir, "state.csv"));
        using var windows = File.OpenText(Path.Combine(dir, "windows.jsonl"));
        var f = independentCase ? suite.InitialState(c) : suite.Start(c);
        var score = new LevelEvaluation(suite);
        Controls input = default;
        if (state.ReadLine() != Header || state.ReadLine() != State(0, f, group, suite.Errors(suite.Observe(f))))
            throw new InvalidDataException("Invalid level initial frame");
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                var w = JsonSerializer.Deserialize<LevelWindow>(windows.ReadLine() ?? "", Json);
                if (w == null || w.Seq != k / suite.ControlTicks || w.Tick != k || w.BrainSteps != brainSteps ||
                    !double.IsFinite(w.DecisionMs) || w.DecisionMs < 0 ||
                    !w.Observation.SequenceEqual(suite.Observe(f).Values()) || w.Raw.Length != 4 || !w.Raw.All(double.IsFinite))
                    throw new InvalidDataException($"Invalid level window at {k}");
                verify?.Invoke(w);
                var clipped = w.Raw.Select(x => (float)Math.Clamp(x, -1, 1));
                input = w.Applied;
                if (!clipped.SequenceEqual([input.Pitch, input.Roll, input.Yaw, input.Thrust]) ||
                    (group == nameof(LevelGroup.Z) && w.Raw.Any(x => x != 0)) || !score.Decide(k, input))
                    throw new InvalidDataException($"Invalid level action at {k}");
            }
            var row = state.ReadLine() ?? throw new InvalidDataException($"Missing level frame {k + 1}");
            Restore(row, f);
            LevelBaseline.CheckState(f, c.WindAt(k), input);
            var e = suite.Errors(suite.Observe(f));
            if (row != State(k + 1, f, group, e)) throw new InvalidDataException($"Invalid level frame {k + 1}");
            string? stop = LevelBaseline.Interruption(f);
            score.Commit(k + 1, e, f.Input, stop);
            if (stop != null) break;
        }
        if (state.ReadLine() != null || windows.ReadLine() != null)
            throw new InvalidDataException("Unexpected trailing level records");
        return score.Finish();
    }
}
