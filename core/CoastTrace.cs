using System.Text.Json;

namespace FlightLab;

internal sealed record CoastScore(string Gates, CoastEvent? FirstViolation, string? FirstObject, CoastEvent Termination,
    CoastGap? Closest, int? ClosestTick, int? ContactTick, int? RecoveryTicks, bool Passed);

internal sealed class CoastTrace(string policy, LevelSuite level, CoastJudge judge)
{
    int lastUnstable;
    public string State(Flight f) =>
        LevelLog.State(judge.Tick, f, policy, level.Errors(level.Observe(f)));

    public string World()
    {
        if (judge.StableTicks == 0) lastUnstable = judge.Tick;
        var scene = judge.Geometry;
        return JsonSerializer.Serialize(new
        {
            Case = judge.CaseId, judge.Seed, judge.Tick, scene.Solids, scene.Crossings, judge.Nearest, scene.Closest,
            scene.ClosestTick, scene.ContactTick, judge.StableTicks, judge.FirstViolation,
            judge.FirstViolationObjectId, judge.FirstViolationPoint, judge.Termination
        }, LevelLog.Json);
    }

    public CoastScore Finish()
    {
        var scene = judge.Geometry;
        int? recovery = judge.StableTicks == judge.Config.FinishWindowTicks && scene.Crossings.Count == scene.StageCount
            ? Math.Max(0, lastUnstable + 1 - scene.Crossings[^1].Tick) : null;
        return new(string.Join(" ", scene.Crossings.Select(c => c.GateId ?? "miss")),
            judge.FirstViolation, judge.FirstViolationObjectId, judge.Termination ?? throw new InvalidDataException("Missing finish"),
            scene.Closest, scene.ClosestTick, scene.ContactTick, recovery, judge.Passed);
    }
}
