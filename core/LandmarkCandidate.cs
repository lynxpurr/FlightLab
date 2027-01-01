using System.Security.Cryptography;
using System.Text.Json;

// Shared by the archived AF-02 runs, the pair experiments and the live viewer.
internal sealed record LandmarkCandidate(LandmarkBrain.Identity Network, int Windows, double Penalty,
    LandmarkFit CountReadout, LandmarkFit ContinuousReadout)
{
    public const string FrozenCandidate = "6048CE74FCF806D25F2F8E9356478652D714CB9F2CBE37CEA9561920C3AA8DD8";
    public const string FrozenPlan = "098BE802FC4484059D110C78AE5A26ADE1E8E584000EEAD101C4761221D32974";

    public static LandmarkCandidate LoadFrozen(string dir)
    {
        var bytes = File.ReadAllBytes(Path.Combine(dir, "candidate.json"));
        if (Convert.ToHexString(SHA256.HashData(bytes)) != FrozenCandidate ||
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, "plan.json")))) != FrozenPlan)
            throw new InvalidDataException("Expected the frozen AF-02 candidate and plan");
        var model = JsonSerializer.Deserialize<LandmarkCandidate>(bytes, LevelLog.Json)
            ?? throw new InvalidDataException("Missing AF-02 readout");
        model.Network.Check();
        return model;
    }
}
