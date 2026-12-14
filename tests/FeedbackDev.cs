using FlightLab;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

// Shared feedback flight clock. The policy sees the current observation only.
static partial class FeedbackDev
{
    const string FileName = "flybrain-feedback-dev-v1.json";
    const string PlanHash = "F66B6645235CB39653C256C770DFE314E7C813EA6ADAC87C7E94117ABAAEC77D";
    const string WindFile = "flybrain-feedback-dev-wind-v2.json";
    const string WindHash = "38D1E615719D3DFE39F91AB5FCEDA253F071CEAA7F5FDB1A587E8DC0CD36BB97";
    internal const string Header = LevelLog.Header + ",target_heading_deg";
    static string Json<T>(T value) => JsonSerializer.Serialize(value, LevelLog.Json);
    static T Parse<T>(string text) => JsonSerializer.Deserialize<T>(text, LevelLog.Json)
        ?? throw new InvalidDataException("Empty feedback record");
    static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    internal sealed record Plan(string Version, int RecoveryTicks, Sample[] Cases);
    static Plan Load(string file)
    {
        byte[] data = File.ReadAllBytes(file);
        string expected = Path.GetFileName(file) switch
        {
            FileName => PlanHash,
            WindFile => WindHash,
            _ => throw new InvalidDataException("Unknown development plan")
        };
        Require(Convert.ToHexString(SHA256.HashData(data)) == expected, "Unexpected development plan");
        return JsonSerializer.Deserialize<Plan>(data, LevelLog.Json)!;
    }

    internal sealed record Sample(string Id, int Tick, float HeightM = 0, float SpeedMps = 0, float HeadingDeg = 0,
        float BankDeg = 0, float WindMps = 0, int PeriodTicks = 0)
    {
        public bool Jump => Tick > 0 && PeriodTicks == 0;
        public string Kind => Tick == 0 ? "trim" : !Jump ? (WindMps == 0 ? "target" : "wind") :
            (HeightM != 0 && HeadingDeg != 0 || SpeedMps != 0 && BankDeg != 0) ? "pair" : "single";

        public FeedbackEvent Event => new(Id, Tick, new LevelCase(Id, HeightM, SpeedMps, HeadingDeg, BankDeg));
        double Wave(int tick) => PeriodTicks == 0 || tick <= Tick ? 0 :
            Math.Sin(2 * Math.PI * (tick - Tick) / PeriodTicks);
        public double Target(int tick) => tick <= Tick || HeadingDeg == 0 || Jump ? 0 : HeadingDeg * Wave(tick);
        public Vector3 Wind(int tick) => tick <= Tick || WindMps == 0 ? default : new(0, 0, (float)(WindMps * Wave(tick)));

        public LevelObservation Observe(LevelSuite suite, Flight f, int tick)
        {
            var o = suite.Observe(f);
            double target = Target(tick);
            return target == 0 ? o : o with {
                HeadingErrorRad = LevelSuite.Wrap(o.HeadingErrorRad + target * Math.PI / 180)
            };
        }

        public string Frame(LevelSuite suite, Flight f, string group, int tick) =>
            LevelLog.State(tick, f, group, suite.Errors(Observe(suite, f, tick))) + "," +
            Target(tick).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal sealed record JumpRecord(int Tick, string Before, string After, int? VisibleTick, double[]? Observation);
    internal delegate double[] Policy(LevelObservation observation);
    static Policy Baseline(LevelGroup group) => o => LevelBaseline.Decide(group, o, 0, 0).Raw;
    sealed record Command(int Seq, int Tick, double[] Observation, double[] Raw, Controls Applied)
    {
        public static Command Decide(Policy pilot, LevelObservation observation, int seq, int tick)
        {
            var raw = pilot(observation);
            return new(seq, tick, observation.Values(), raw, CountFilter.Clip(raw));
        }
    }
    internal sealed record Trace(string[] States, string[] Windows, JumpRecord[] Events);

    static void Check(Flight f, Sample c, int tick, Controls action)
    {
        Require(f.Wind == c.Wind(tick), $"Wrong wind at {tick}");
        // The v1 guard only accepts X wind. Verify the full vector first, then check
        // the remaining invariants on a snapshot without changing the live observation.
        if (f.Wind.Z != 0)
        {
            f = f.Copy();
            f.Wind = default;
        }
        LevelBaseline.CheckState(f, 0, action);
    }

    internal sealed class Session
    {
        readonly Dynamics physics;
        readonly LevelSuite suite;
        readonly Sample sample;
        readonly Policy pilot;
        readonly string group;
        readonly Flight f;
        readonly List<string> states = [], windows = [];
        readonly List<JumpRecord> events = [];
        int tick;
        Controls held;

        public Session(Dynamics physics, LevelSuite suite, Sample sample, LevelGroup pilot)
            : this(physics, suite, sample, pilot.ToString(), Baseline(pilot)) { }

        public Session(Dynamics physics, LevelSuite suite, Sample sample, string group, Policy pilot)
        {
            if (physics.Mode == Solver.Compare) throw new ArgumentException("Independent solver required");
            this.group = group;
            (this.physics, this.suite, this.sample, this.pilot) = (physics, suite, sample, pilot);
            f = suite.Start(suite.Cases.Single(x => x.Id == "trim"));
            physics.Bind(f);
            Check(f, sample, 0, held);
            states.Add(Frame());
        }
        string Frame() => sample.Frame(suite, f, group, tick);

        void Advance(bool paused)
        {
            if (paused) return;
            if (tick % suite.ControlTicks == 0)
            {
                var w = Command.Decide(pilot, sample.Observe(suite, f, tick), windows.Count, tick);
                held = w.Applied;
                windows.Add(Json(w));
                if (events.Count == 1 && events[0].VisibleTick == null)
                    events[0] = events[0] with { VisibleTick = tick, Observation = w.Observation };
            }
            f.Wind = sample.Wind(tick + 1);
            physics.Step(f, held);
            ++tick;
            Check(f, sample, tick, held);
            if (sample.Jump && tick == sample.Tick)
            {
                string before = Frame();
                sample.Event.Apply(f);
                physics.Bind(f);
                Check(f, sample, tick, held);
                events.Add(new(tick, before, Frame(), null, null));
            }
            states.Add(Frame());
        }

        public Trace Fly(bool pause)
        {
            while (tick < suite.Duration && LevelBaseline.Interruption(f) == null)
            {
                if (pause && (tick == sample.Tick - 1 || tick == sample.Tick || tick == sample.Tick + 1))
                {
                    var before = (tick, f.Time, Frame(), states.Count, windows.Count, events.Count, held);
                    Advance(true);
                    Advance(true);
                    Require(before == (tick, f.Time, Frame(), states.Count, windows.Count, events.Count, held),
                        "A paused step advanced the simulation");
                }
                Advance(false);
            }
            return new([.. states], [.. windows], [.. events]);
        }
    }
}
