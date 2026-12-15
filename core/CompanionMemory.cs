namespace FlightLab;

// MA-04 development encoder. Only the last raw, local bearing survives loss
// of sight. Age counts committed control windows, never polls or wall time.
internal readonly record struct CompanionMemory(float Azimuth, int Age)
{
    public const int Lifetime = 20;

    public static CompanionMemory? Observe(bool enabled, CompanionMemory? previous, Neighbour local)
    {
        if (!enabled) return null;
        if (local.Visible) return new(local.Azimuth, 0);
        return previous is { Age: < Lifetime } last ? last with { Age = last.Age + 1 } : null;
    }

    public static double[] Encode(PairSense local, CompanionMemory? history)
    {
        var signal = LandmarkControl.Encode(local.Own, EncounterScene.View(local));
        if (history is not { } memory) return signal;
        if (memory.Age is < 0 or > Lifetime || !float.IsFinite(memory.Azimuth) ||
            Math.Abs(memory.Azimuth) > 60 * Flight.Rad || (memory.Age == 0) != local.Other.Visible ||
            local.Other.Visible && memory.Azimuth != local.Other.Azimuth)
            throw new InvalidDataException("Invalid MA-04 bearing history");
        // First unseen window keeps the full angle. Decay in radians before
        // AF-02 clipping. Visibility and elevation still describe raw input.
        if (!local.Other.Visible)
        {
            double weight = (Lifetime + 1 - memory.Age) / (double)Lifetime;
            signal[0] = Math.Clamp(memory.Azimuth * weight, -1, 1);
        }
        return signal;
    }
}
