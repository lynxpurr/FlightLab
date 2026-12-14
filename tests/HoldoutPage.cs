using System.Text.Json;

static partial class FlightStudy
{
    public static void HoldoutReport(string root, string inputs, string proof, string fit, string batch)
    {
        string fingerprint = Hash(Path.Combine(batch, "manifest.json"));
        Holdout(root, ["verify", inputs, proof, fit, batch]);
        var manifest = Read(batch, "manifest.json").Deserialize<HoldoutManifest>(LevelLog.Json)!;
        Guard(Hash(Path.Combine(batch, "manifest.json")) == fingerprint, "Holdout changed during verification");
        string dir = Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-holdout-report-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        foreach (var file in new[] { "summary.json", "episodes.csv", "pairs.csv", HoldoutFile })
        {
            File.Copy(Path.Combine(batch, file), Path.Combine(dir, file));
            Guard(Hash(Path.Combine(dir, file)) == manifest.Files[file], "Changed report file " + file);
        }
        var view = new { Results = Read(dir, "summary.json"), Plan = Read(dir, HoldoutFile), Fingerprint = fingerprint };
        string template = File.ReadAllText(Path.Combine(root, "tests", "HoldoutPage.html"));
        string output = Path.Combine(dir, "index.html");
        File.WriteAllText(output, template.Replace("/*REPORT_DATA*/", JsonSerializer.Serialize(view)));
        Console.WriteLine(output);
    }
}
