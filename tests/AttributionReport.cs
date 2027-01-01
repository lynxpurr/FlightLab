using System.Text.Json;

static partial class FlightStudy
{
    // Produce a portable local comparison only after verifying the full inputs and replay.
    public static void AttributionReport(string root, string file, string proof, string fit, string run)
    {
        var setup = LoadSetup(root, Path.GetFullPath(file), Path.GetFullPath(proof), Path.GetFullPath(fit));
        ReplayAttribution(setup, run, false);
        CheckAttributionRejections(setup, run);
        var matrix = Read(run, "summary.json");
        var same = setup.Models.Keys.ToDictionary(tag => tag, tag =>
        {
            var model = Read(Path.Combine(fit, tag), "model.json");
            return new { Diagnostics = model.GetProperty("Diagnostics"), Training = model.GetProperty("Training") };
        });
        var data = new { Matrix = matrix, Same = same, Plan = AttributionHash,
            Manifest = Hash(Path.Combine(run, "manifest.json")) };
        string page = File.ReadAllText(Path.Combine(root, "tests", "AttributionPage.html"));
        const string marker = "/*ATTRIBUTION_DATA*/";
        if (page.Split(marker).Length != 2) throw new InvalidDataException("Expected one attribution data marker");
        // Default System.Text.Json escaping protects the embedded script context.
        string dir = Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-attribution-report-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.Copy(Path.Combine(run, "episodes.csv"), Path.Combine(dir, "episodes.csv"));
        File.WriteAllText(Path.Combine(dir, "comparison.json"), Json(data));
        File.WriteAllText(Path.Combine(dir, "index.html"), page.Replace(marker, Json(data)));
        Console.WriteLine(Path.Combine(dir, "index.html"));
    }
}
