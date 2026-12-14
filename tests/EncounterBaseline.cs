using FlightLab;
using System.Numerics;
using System.Text.Json;

// Use the archived AF-02 plan and readout exactly as evaluated. No demonstrations,
// training, file writes or replacement of the network are allowed here.
static partial class ExplorationBatch
{
    internal const string FrozenCandidate = "6048CE74FCF806D25F2F8E9356478652D714CB9F2CBE37CEA9561920C3AA8DD8";
    internal const string FrozenPlan = "098BE802FC4484059D110C78AE5A26ADE1E8E584000EEAD101C4761221D32974";
    internal sealed record Solo(string Name, Guid Session, string Hash);
    internal sealed record SoloTrace(Sample[] Decisions, Vector3[] Positions);
    internal sealed record Baseline(LandmarkFit Readout, Solo[] Sources,
        Dictionary<(int Heading, bool Neural), Vector3[]> Empty, LandmarkBrain.Identity Network,
        Dictionary<(int Heading, Arrangement Layout), SoloTrace> Neural);

    internal static Baseline BaselineForPair(string root, string dir, LandmarkBrain? worker)
    {
        string file = Path.Combine(dir, "candidate.json");
        if (Hash(file) != FrozenCandidate || Hash(Path.Combine(dir, "plan.json")) != FrozenPlan)
            throw new InvalidDataException("MA-02 requires the frozen AF-02 candidate and plan");
        var candidate = JsonSerializer.Deserialize<Candidate>(File.ReadAllText(file), Json)!;
        candidate.Network.Check();
        if (worker != null && worker.Profile != candidate.Network)
            throw new InvalidDataException("MA-02 network identity mismatch");
        var saved = JsonSerializer.Deserialize<Results>(File.ReadAllText(Path.Combine(dir, "summary.json")), Json)!;
        var plan = Cases(true);
        if (saved.Format != LandmarkVersion || !saved.Neural || saved.CandidateHash != FrozenCandidate ||
            saved.PlanHash != FrozenPlan || !saved.Runs.Select(r => r.Case).SequenceEqual(plan) ||
            saved.Runs.Any(r => r.Session == Guid.Empty) || saved.Runs.Select(r => r.Session).Distinct().Count() != plan.Length)
            throw new InvalidDataException("MA-02 AF-02 source mismatch");
        var sources = new List<Solo>();
        var empty = new Dictionary<(int, bool), Vector3[]>();
        var references = new Dictionary<(int, Arrangement), SoloTrace>();
        foreach (var row in saved.Runs.Where(r => !r.Case.Demo && r.Case.Driver is Pilot.Neural or Pilot.Direct &&
            r.Case.Layout is Arrangement.Empty or Arrangement.SpireOnly))
        {
            var trial = row.Case;
            var trace = FlightTrace(root, dir, trial, row, candidate, worker);
            if (row.End != OpenEnd.Complete || row.Steps != LandmarkSteps)
                throw new InvalidDataException("Incomplete AF-02 reference");
            sources.Add(new(trial.Name(), row.Session, row.Hash));
            if (trial.Driver == Pilot.Neural)
                references.Add((trial.Heading, trial.Layout), new(trace.Decisions.ToArray(), trace.Positions.ToArray()));
            if (trial.Layout == Arrangement.Empty)
                empty.Add((trial.Heading, trial.Driver == Pilot.Neural), trace.Positions.ToArray());
        }
        Console.WriteLine($"AF-02 references: {sources.Count} solo flights, " +
            (worker == null ? "saved counts" : "1600 neural windows recomputed"));
        return new(candidate.CountReadout, sources.ToArray(), empty, candidate.Network, references);
    }
}
