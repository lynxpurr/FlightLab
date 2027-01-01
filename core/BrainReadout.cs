using System.Text.Json;

namespace FlightLab;

public sealed record BrainReadout(int Spikes, int Active, int Touched, int[] Counts, double[] Rates, string Digest);

public sealed partial record BrainProtocol
{
    public static (BrainProtocol Protocol, string Folder) Active(int strength)
    {
        string home = Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_HOME")
            ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_HOME and run FlyBrain.cmd prepare");
        var current = JsonElement.Parse(File.ReadAllBytes(Path.Combine(home, "active.json")), Options);
        string build = current.GetProperty("build").GetString() ?? "";
        if (build.Length != 22 || build.Any(c => !char.IsAsciiDigit(c) && c != '-'))
            throw new InvalidDataException("Invalid build ID");
        string folder = Path.Combine(home, build);
        string Check(string name)
        {
            string digest = Hash(File.ReadAllBytes(Path.Combine(folder, name + ".json")));
            if (current.GetProperty(name).GetString() != digest) throw new InvalidDataException("Stale " + name);
            return digest;
        }
        return (new(Check("model"), Check("mapping"), strength), folder);
    }

    // Independent check of the locked A1 transform. Only the worker computes actual control.
    public BrainReadout Readout(string line, int seq, double[] obs, double[] axes)
    {
        var msg = Read(line, "action");
        int spikes = msg.GetProperty("spike_count").GetInt32();
        int active = msg.GetProperty("active").GetInt32();
        int touched = msg.GetProperty("touched").GetInt32();
        string hash = msg.GetProperty("spikes_sha256").GetString() ?? "";
        int[] counts = msg.GetProperty("counts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        double[] rates = msg.GetProperty("rates").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        if (msg.GetProperty("steps").GetInt32() != 500 || msg.GetProperty("brain_tick").GetInt32() != (seq + 1) * 500 ||
            Strength is not (300 or 600 or 900) || rates.Length != 8 || counts.Length != 8 ||
            counts.Any(x => x is < 0 or > 23) || counts.Sum() > spikes || counts.Count(x => x > 0) > active ||
            active < 0 || active > touched || touched > 138639 || spikes < active || spikes > 500 * active ||
            hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException("Invalid neural statistics or clock");
        double[] drive = [obs[0] / 40 - obs[3] / 5 - obs[4] - obs[6], obs[2] / .4 - obs[5] / .35 + obs[8],
            obs[2] / .4 + obs[7], obs[1] / 10 - 2 * (obs[10] - .128)];
        for (int i = 0; i < 8; i++)
        {
            double expected = 20 + Strength * Math.Clamp(i % 2 == 0 ? drive[i / 2] : -drive[i / 2], 0, 1);
            if (!double.IsFinite(rates[i]) || Math.Abs(rates[i] - expected) > 1e-9)
                throw new InvalidDataException("Invalid encoded stimulus");
            if (i % 2 == 0 && axes[i / 2] != .0002 * (20 * (counts[i] - counts[i + 1])))
                throw new InvalidDataException("Action differs from spike readout");
        }
        return new(spikes, active, touched, counts, rates, hash);
    }
}
