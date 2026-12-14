using FlightLab;
using System.Text.Json;

// Local controls have no neural process. Each instance owns one episode's phase and cursor.
sealed class CoastCounterfactual
{
    readonly string arm;
    readonly double[] weights, scales, phase;
    readonly int[][]? source;
    readonly int shift;
    int sequence;

    public CoastCounterfactual(string arm, double[] weights, double[] scales, double[] phase, int shift, int[][]? source = null)
    {
        if (arm is not ("P" or "D" or "S" or "T") || weights.Length != 9 || !weights.All(double.IsFinite) ||
            scales.Length != 9 || scales.Any(v => !double.IsFinite(v) || v <= 0) ||
            phase.Length != 9 || phase.Any(v => !(v >= 0 && v < 1)) || shift <= 0 ||
            ((arm == "T") != (source != null)) || source != null && (source.Length == 0 ||
                source.Any(row => row.Length != 18 || row.Any(n => n is < 0 or > 23))))
            throw new InvalidDataException("Invalid coastal counterfactual inputs");
        this.arm = arm;
        this.weights = weights.ToArray();
        this.scales = scales.ToArray();
        this.phase = phase.ToArray();
        this.shift = shift;
        this.source = source;
    }

    // Independent scalar implementation of the registered Coast-B0 sensory channels.
    internal static double[] Sensory(double[] values)
    {
        if (values.Length != 38 || !values.All(double.IsFinite)) throw new InvalidDataException("Invalid coast observation");
        var v = new double[9];
        v[0] = values[2];
        v[1] = values[7];
        if (values[12] == 0) return v;
        double Bearing(int slot) => Math.Atan2(values[slot+1], Math.Max(160, values[slot+3] - 80));
        if (values[17] == 0) { v[2] = Bearing(12); return v; }
        v[3] = Bearing(12);
        v[4] = Bearing(17);
        double mid = (values[13] + values[18]) / 2;
        double band = (values[18] - values[13]) * .1;
        double speed = 100 - values[1];
        for (int slot = 22; slot < 38; slot += 8)
        {
            double ds = values[slot+3], dvs = values[slot+6];
            if (values[slot] == 0 || ds < 0 || dvs >= 0) continue;
            double vx = values[slot+4] - speed * Math.Sin(values[2]);
            double x = values[slot+1];
            if (Math.Abs(vx) > .25 * speed) x += vx * ds / -dvs;
            if (x < mid - band) { v[5] = v[3]; v[6] = v[4]; }
            if (x > mid + band) { v[7] = v[3]; v[8] = v[4]; }
        }
        return v;
    }

    public Controls Decide(CoastObservation input, int tick, string session, Action<string> record)
    {
        if (tick != 6 * sequence) throw new InvalidDataException("Counterfactual clock");
        int? from = arm == "T" ? (sequence + shift) % source!.Length : null;
        var counts = from.HasValue ? source![from.Value] : new int[18];
        var values = input.Flatten();
        double[]? signals = null;
        if (arm is "P" or "D")
        {
            signals = Sensory(values);
            for (int i = 0; i < 9; i++)
            {
                signals[i] = Math.Clamp(signals[i] / scales[i], -1, 1);
                if (arm != "P") continue;
                double signed = signals[i] * 8 + phase[i];
                int whole = (int)Math.Floor(signed);
                phase[i] = signed - whole;
                counts[2*i] = Math.Max(whole, 0);
                counts[2*i+1] = Math.Max(-whole, 0);
            }
        }
        double yaw = 0;
        for (int i = 0; i < 9; i++)
        {
            double term = arm == "D" ? signals![i] : (counts[2*i] - counts[2*i+1]) / 8.0;
            yaw += term * weights[i];
        }
        if (!double.IsFinite(yaw)) throw new InvalidDataException("Counterfactual readout");
        double applied = Math.Clamp(yaw, -1, 1);
        record(JsonSerializer.Serialize(new { arm, session, sequence, tick, values, from,
            counts = arm == "D" ? null : counts, signals, yaw, applied }));
        sequence++;
        return new(0, 0, (float)applied, 0, false);
    }
}
