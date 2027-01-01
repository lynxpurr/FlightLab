using FlightLab;
using System.Diagnostics;
using System.Text.Json;

// Independent implementation of B1's stimulus quantizer. Create one per episode.
// Only the fractional residue persists between windows. No neural clock or log reader.
sealed class PulseEncoder
{
    static readonly int[] Indices = [0, 1, 2, 3, 5, 6, 7, 8, 10];
    readonly double[] center, scales, phase;

    public PulseEncoder(double[] center, double[] scales, double[] initial)
    {
        if (center.Length != 9 || !center.All(double.IsFinite) ||
            scales.Length != 9 || !scales.All(x => double.IsFinite(x) && x > 0) ||
            initial.Length != 9 || !initial.All(x => x is >= 0 and < 1))
            throw new InvalidDataException("Invalid encoder normalization or initial phase");
        this.center = [.. center];
        this.scales = [.. scales];
        phase = [.. initial];
    }

    public static PulseEncoder From(JsonElement mapping, double[] initial)
    {
        if (!mapping.GetProperty("indices").Deserialize<int[]>()!.SequenceEqual(Indices) ||
            mapping.GetProperty("cap_hz").GetInt32() != 160 || mapping.GetProperty("window_us").GetInt32() != 50000)
            throw new InvalidDataException("Wrong B1 encoder");
        return new(mapping.GetProperty("center").Deserialize<double[]>()!,
            mapping.GetProperty("scales").Deserialize<double[]>()!, initial);
    }

    public int[] Step(double[] observation)
    {
        if (observation.Length != 12 || !observation.All(double.IsFinite) ||
            observation[10] is < 0 or > 1 || observation[11] is < 0 or > 1)
            throw new InvalidDataException("Invalid encoder observation");
        var counts = new int[18];
        for (int i = 0; i < Indices.Length; i++)
        {
            double ratio = (observation[Indices[i]] - center[i]) / scales[i];
            double signed = 8 * Math.Clamp(ratio, -1, 1) + phase[i];
            int whole = (int)Math.Floor(signed);
            phase[i] = signed - whole;
            counts[2*i] = Math.Max(whole, 0);
            counts[2*i+1] = Math.Max(-whole, 0);
        }
        return counts;
    }
}

// Pass only counts to the very same readout used to verify the frozen B1 actions.
sealed class EncodedDirect(PulseEncoder encoder, B1Profile profile)
{
    int next;
    public (LevelWindow Window, int[] Counts) Decide(double[] observation, int seq, int tick)
    {
        if (seq != next || tick != 6 * seq) throw new InvalidDataException("Direct control clock");
        long start = Stopwatch.GetTimestamp();
        int[] counts = encoder.Step(observation);
        double[] raw = profile.Decode(counts);
        var applied = CountFilter.Clip(raw);
        next++;
        return (new(seq, tick, [.. observation], raw, applied, Stopwatch.GetElapsedTime(start).TotalMilliseconds, 0), counts);
    }
}
