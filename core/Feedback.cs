using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace FlightLab;

public sealed record FeedbackEvent(string Id, int Tick, LevelCase Delta)
{
    // Apply once after committing the preceding transition. Reinitialize the solver
    // from the new rigid-body state, preserving the clock, actuators and brain state.
    public void Apply(Flight f)
    {
        f.Pos.Y += Delta.DeltaHeightM;
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -Delta.HeadingDeg * Flight.Rad);
        var roll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -Delta.BankDeg * Flight.Rad);
        f.Att = Quaternion.Normalize(yaw * f.Att * roll);
        f.Vel = Vector3.Transform(f.Vel, yaw) + f.Nose * Delta.DeltaAirspeedMps;
    }
}

public sealed record FeedbackPlan(string Version, int[] RewireSeeds, double MinEdgeChange, double FilterAlpha,
    int PulsePlanSeed, int Cases, int FirstTick, int LastTick, int MaxRecoveryTicks, int MinPairedDifference,
    float HeightM, float SpeedMps, float HeadingDeg, float BankDeg)
{
    public const string FileName = "flybrain-feedback-v1.json";
    public static FeedbackPlan Read(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "D72D76C6AE040E77B91992FE46C54E84FC1E7FEB5E1DF4D82A29313807D97588")
            throw new InvalidDataException("Changed feedback-v1 plan");
        return JsonSerializer.Deserialize<FeedbackPlan>(bytes)!;
    }

    public FeedbackEvent[] Schedule()
    {
        var random = new Random(PulsePlanSeed);
        var events = new List<FeedbackEvent>();
        foreach (int sign in new[] { 1, -1 })
        {
            Add(new(sign > 0 ? "up" : "down", sign * HeightM));
            Add(new(sign > 0 ? "fast" : "slow", 0, sign * SpeedMps));
            Add(new(sign > 0 ? "headingR" : "headingL", 0, 0, sign * HeadingDeg));
            Add(new(sign > 0 ? "bankR" : "bankL", 0, 0, 0, sign * BankDeg));
        }
        void Add(LevelCase c) => events.Add(new(c.Id, random.Next(FirstTick / 6, LastTick / 6 + 1) * 6, c));
        if (events.Count != Cases) throw new InvalidDataException("Missing feedback event");
        return events.ToArray();
    }
}

// Causal B2 readout. The filter never receives the aircraft observation or a scenario identifier.
public sealed class CountFilter(double alpha)
{
    readonly double[] previous = new double[4];

    public double[] Update(double[] raw)
    {
        if (raw.Length != 4 || !raw.All(double.IsFinite) || !(alpha > 0 && alpha <= 1))
            throw new InvalidDataException("Invalid readout filter");
        for (int i = 0; i < 4; i++) previous[i] += alpha * (raw[i] - previous[i]);
        return (double[])previous.Clone();
    }

    public static Controls Clip(double[] raw)
    {
        float Axis(int i) => (float)Math.Clamp(raw[i], -1, 1);
        return new(Axis(0), Axis(1), Axis(2), Axis(3), false);
    }
}
