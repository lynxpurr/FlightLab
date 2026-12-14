using System.Security.Cryptography;
using System.Text.Json;

namespace FlightLab;

internal static class CoastModel
{
    internal const string SuiteHash = "78E19F153BC79CCA6413D82B45CBA8E1ADAD279577CA2AD4FFA06ABE60E01A36";
    internal const string PlanHash = "9C227BC1432F23489BC7A9B7F04D669B0F9431E735EDE272E1CB88B24958301C";
    const string RegistrationHash = "9AF3AC90ACBC7721A6B18E882E4CD7D11F44A5B5D23C18D81CCDE40A9DBC5598";
    sealed record Registration(string Candidate, string PlanHash, string Commitment, string TeacherHash, string ModelHash,
        int TrainWindows, int ValidationWindows, double Penalty, double ValidationYawMse);

    public static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static (CoastReadout Readout, bool Registered) Load(string root, string folder, string? commitment = null)
    {
        string planFile = Path.Combine(root, "docs", "flybrain-coast-train-v1.json");
        if (Hash(planFile) != PlanHash || Hash(Path.Combine(root, "docs", "flybrain-coast-v1.json")) != SuiteHash)
            throw new InvalidDataException("Changed Coast-B0 plan or suite");
        var plan = JsonElement.Parse(File.ReadAllBytes(planFile));
        string registration = Path.Combine(root, "docs", "flybrain-coast-model-v1.json");
        if (Hash(registration) != RegistrationHash) throw new InvalidDataException("Changed Coast-B0 registration");
        var pin = JsonSerializer.Deserialize<Registration>(File.ReadAllText(registration), LevelLog.Json)!;
        string file = Path.Combine(folder, "model.json");
        string sha = Hash(file);
        var model = JsonElement.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { AllowDuplicateProperties = false });
        string Field(string name) => model.GetProperty(name).GetString()!;
        commitment ??= Field("commitment");
        if (commitment.Length != 64 || !commitment.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Expected SHA-256 commitment");
        bool registered = commitment == pin.Commitment;
        if (File.ReadAllText(Path.Combine(folder, "frozen.sha256")).Trim().ToUpperInvariant() != sha || Field("version") != pin.Candidate ||
            Field("plan") != PlanHash || Field("commitment") != commitment || model.GetProperty("phase_seed").GetInt32() != plan.GetProperty("PhaseSeed").GetInt32() ||
            !plan.GetProperty("Ridge").Deserialize<double[]>()!.Contains(model.GetProperty("winner").GetProperty("penalty").GetDouble()) ||
            registered && (sha != pin.ModelHash || Field("teacher") != pin.TeacherHash || pin.PlanHash != PlanHash))
            throw new InvalidDataException("Unfrozen or mismatched coastal candidate");
        foreach (string name in new[] { "coast_model.py", "coast_worker.py", "train_coast.py", "b1.py", "coast.py" })
            if (model.GetProperty("sources").GetProperty(name).GetString() != Hash(Path.Combine(root, "flybrain", name)))
                throw new InvalidDataException("Coast source drift: " + name);
        return (new(sha, model.GetProperty("weights").Deserialize<double[]>()!), registered);
    }
}
