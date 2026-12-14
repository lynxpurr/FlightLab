namespace FlightLab;

internal sealed record CoastSample(int[] Counts, int[] Rates, double[] Raw, int SpikeCount, int Active,
    int Touched, int Steps, int BrainTick, string SpikesSha256);

// An independent, observation-free check of the Python readout, also used by replay.
internal sealed class CoastReadout
{
    public string Fingerprint { get; }
    readonly double[] weights;

    public CoastReadout(string fingerprint, double[] coefficients, bool rewired = false)
    {
        if (fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit) || coefficients.Length != 9 ||
            !coefficients.All(double.IsFinite) || !rewired && coefficients.All(x => x == 0))
            throw new InvalidDataException("Invalid Coast-B0 readout");
        Fingerprint = fingerprint;
        weights = coefficients.ToArray();
    }

    public void Verify(CoastSample sample, double[] axes, int seq)
    {
        if (sample.Counts.Length != 18 || sample.Counts.Any(n => n is < 0 or > 23) ||
            sample.Rates.Length != 18 || sample.Rates.Any(r => r is < 0 or > 160 || r % 20 != 0) ||
            sample.Raw.Length != 4 || !sample.Raw.All(double.IsFinite) || sample.Steps != 500 ||
            sample.BrainTick != (seq + 1) * 500 || sample.SpikesSha256.Length != 64 || !sample.SpikesSha256.All(char.IsAsciiHexDigit) ||
            sample.Active < sample.Counts.Count(n => n > 0) || sample.SpikeCount < sample.Counts.Sum() ||
            sample.Active > sample.SpikeCount || sample.Touched < sample.Active || sample.Touched > 138639)
            throw new InvalidDataException($"Invalid coast neural statistics at {seq}");
        double yaw = 0;
        for (int i = 0; i < 9; i++)
        {
            if (sample.Rates[2*i] != 0 && sample.Rates[2*i+1] != 0)
                throw new InvalidDataException("Conflicting signed stimulus");
            yaw += (sample.Counts[2*i] - sample.Counts[2*i+1]) / 8.0 * weights[i];
        }
        if (!double.IsFinite(yaw) || Math.Abs(sample.Raw[2] - yaw) > 1e-12 ||
            sample.Raw[0] != 0 || sample.Raw[1] != 0 || sample.Raw[3] != 0 ||
            !axes.SequenceEqual(new double[] { 0, 0, Math.Clamp(sample.Raw[2], -1, 1), 0 }))
            throw new InvalidDataException($"Coast count-only readout mismatch at {seq}");
    }
}
