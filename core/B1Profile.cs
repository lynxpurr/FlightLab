using System.Security.Cryptography;
using System.Text.Json;

namespace FlightLab;

// A B1 profile is opt-in by path. It never replaces the active A1 build.
public sealed class B1Profile
{
    public string Folder { get; }
    public BrainProtocol Protocol { get; }
    readonly double[][] weights;
    public static readonly string[] Files = ["frozen.json", "weights.json", "model.json", "mapping.json"];

    internal bool Rewired { get; }

    public B1Profile(string folder, bool rewired = false)
    {
        Rewired = rewired;
        Folder = Path.GetFullPath(folder);
        JsonElement Read(string name) => JsonElement.Parse(File.ReadAllBytes(Path.Combine(Folder, name)),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var frozen = Read("frozen.json");
        var model = Read("model.json");
        string Check(string name)
        {
            string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Folder, name + ".json"))));
            if (frozen.GetProperty(name + ".json").GetString() != hash ||
                name != "model" && model.GetProperty(name).GetString() != hash)
                throw new InvalidDataException("Invalid B1 artifact " + name);
            return hash;
        }
        Protocol = new(Check("model"), Check("mapping"), 160);
        Check("weights");
        weights = Read("weights.json").Deserialize<double[][]>() ?? throw new InvalidDataException("Missing weights");
        if (model.GetProperty("version").GetString() != (rewired ? "W" : "B1") || weights.Length != 9 ||
            weights.Any(r => r == null || r.Length != 4 || !r.All(double.IsFinite)) ||
            (!rewired && !model.GetProperty("at08").GetBoolean()) || Read("mapping.json").GetProperty("pairs").GetArrayLength() != 18)
            throw new InvalidDataException("Malformed B1 profile");
    }

    // An independent check of the 18 count inputs. No aircraft state, seed or label is passed.
    public double[] Decode(int[] counts)
    {
        if (counts.Length != 18 || counts.Any(n => n is < 0 or > 23))
            throw new InvalidDataException("B1 output count bounds");
        double[] result = new double[4];
        for (int i = 0; i < 9; i++)
            for (int j = 0; j < 4; j++)
                result[j] += (counts[2*i] - counts[2*i+1]) / 8.0 * weights[i][j];
        return result;
    }

    public BrainReadout Verify(string line, int seq, double[] clipped, out double[] raw)
    {
        var msg = BrainProtocol.Read(line, "action");
        int[] counts = msg.GetProperty("counts").Deserialize<int[]>()!;
        double[] rates = msg.GetProperty("rates").Deserialize<double[]>()!;
        raw = msg.GetProperty("raw").Deserialize<double[]>()!;
        int active = msg.GetProperty("active").GetInt32(), touched = msg.GetProperty("touched").GetInt32();
        int spikes = msg.GetProperty("spike_count").GetInt32();
        string hash = msg.GetProperty("spikes_sha256").GetString() ?? "";
        if (msg.GetProperty("steps").GetInt32() != 500 || msg.GetProperty("brain_tick").GetInt32() != (seq+1)*500 ||
            hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower) || raw.Length != 4 || !raw.All(double.IsFinite) ||
            rates.Length != 18 || rates.Any(x => !double.IsFinite(x) || x < 0 || x > 160 || x % 20 != 0) ||
            Enumerable.Range(0,9).Any(i => rates[2*i] * rates[2*i+1] != 0) ||
            counts.Count(x => x > 0) > active || active > touched || touched > 138639 ||
            spikes < active || spikes > 500*active || counts.Sum() > spikes)
            throw new InvalidDataException("Invalid B1 clock, stimulus or neural evidence");
        var expected = Decode(counts);
        for (int i = 0; i < 4; i++)
            if (Math.Abs(expected[i] - raw[i]) > 1e-10 || Math.Clamp(raw[i], -1, 1) != clipped[i])
                throw new InvalidDataException("B1 action does not match downstream counts");
        return new(spikes, active, touched, counts, rates, hash);
    }
}
