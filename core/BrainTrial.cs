namespace FlightLab;

// Exploratory flights are unscored. Their initial states and seed are disjoint from level-v1.
public sealed class BrainTrial
{
    public const int Seed = 75280;
    public const int DefaultGain = 8;
    public static IReadOnlyList<int> Gains { get; } = Array.AsReadOnly(new[] { 0, 1, 4, 8, 16 });
    public static IReadOnlyList<BrainTrial> Presets { get; } = Array.AsReadOnly(new BrainTrial[]
    {
        new("右倾慢速", new("free-right", 32, -8, 16, 12)),
        new("左倾快速", new("free-left", -32, 8, -16, -12)),
        new("仅偏高", new("free-high", 32))
    });

    public string Name { get; }
    public LevelCase Initial { get; }

    private BrainTrial(string name, LevelCase initial) => (Name, Initial) = (name, initial);

    public static Controls Apply(double[] raw, int gain)
    {
        if (!Gains.Contains(gain) || raw.Length != 4 || raw.Any(u => !double.IsFinite(u) || Math.Abs(u) > 1))
            throw new InvalidDataException("Invalid gain or unscaled action");
        float Scale(double x) => (float)Math.Clamp(x * gain, -1, 1);
        return new(Scale(raw[0]), Scale(raw[1]), Scale(raw[2]), Scale(raw[3]), false);
    }
}

// A passive Native comparison. This aircraft never feeds the policy or changes its timing.
public sealed class ZeroFlight
{
    readonly Flight plane;
    public int Tick { get; private set; }
    public System.Numerics.Vector3 Position => plane.Pos;
    public bool Ended { get; private set; }

    public ZeroFlight(Flight start)
    {
        LevelBaseline.CheckState(start, 0, default);
        if (start.Engine != Solver.Native || start.Time != 0 || start.End)
            throw new InvalidOperationException("Expected a fresh Native flight");
        plane = start.Copy();
    }

    public void Commit(int tick, float windX = 0, FeedbackEvent? shock = null)
    {
        if (tick != Tick + 1) throw new InvalidOperationException("Zero flight out of sync");
        Tick = tick;
        if (Ended) return;
        plane.Wind = new(windX, 0, 0);
        plane.Advance(default);
        if (shock != null && tick == shock.Tick) shock.Apply(plane);
        LevelBaseline.CheckState(plane, windX, default);
        Ended = LevelBaseline.Interruption(plane) != null;
    }
}
