using FlightLab;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

sealed record CoastRunId(Solver Solver, string CaseId, int Seed, int Attempt)
{
    public string Folder => $"{Solver}-{CaseId}-{Seed}-{Attempt}";
}

sealed record CoastResult(CoastRunId Run, string Gates, CoastEvent? FirstViolation, CoastEvent Termination,
    int StableTicks, CoastGap? Closest, bool Passed);

// Capture raw aircraft state so replay can reconstruct the scoring inputs without a physics worker.
static class CoastLog
{
    sealed record Aircraft(Vector3 Pos, Vector3 Vel, Quaternion Att, Vector3 Wind, float Throttle,
        bool Gear, bool Hook, bool Guided, Controls Input, bool Landed, string Failure)
    {
        public static Aircraft Capture(Flight f) => new(f.Pos, f.Vel, f.Att, f.Wind, f.Throttle,
            f.Gear, f.Hook, f.Auto.Active, f.Input, f.Landed, f.Failure);

        public void Restore(Flight f)
        {
            f.Pos = Pos;
            f.Vel = Vel;
            f.Att = Att;
            f.Wind = Wind;
            f.Throttle = Throttle;
            f.Gear = Gear;
            f.Hook = Hook;
            f.Input = Input;
            f.Landed = Landed;
            f.Failure = Failure;
        }
    }

    sealed record Frame(CoastRunId Run, string ConfigSha256, int Tick, Aircraft State,
        IReadOnlyList<CoastSphere> Entities, IReadOnlyList<CoastCrossing> Crossings,
        CoastGap? Nearest, int StableTicks, CoastEvent? FirstViolation, CoastEvent? Termination);

    internal static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true, // System.Numerics vectors and quaternions
        IgnoreReadOnlyProperties = true,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter() }
    };

    static CoastResult Finish(CoastRunId run, CoastJudge judge)
    {
        var end = judge.Termination ?? throw new InvalidDataException($"{run.Folder}: missing terminal frame");
        string gates = string.Join(" ", judge.Geometry.Crossings.Select(c => c.GateId ?? "miss"));
        return new(run, gates, judge.FirstViolation, end, judge.StableTicks, judge.Geometry.Closest, judge.Passed);
    }

    public static CoastResult Fly(string batch, CoastConfig config, string hash, CoastRunId run, Dynamics physics)
    {
        if (physics.Mode != run.Solver || physics.Mode == Solver.Compare)
            throw new InvalidOperationException("Static trials require an independent solver");
        string folder = Directory.CreateDirectory(Path.Combine(batch, run.Folder)).FullName;
        var flight = Flight.Level();
        var judge = new CoastJudge(config, run.CaseId, run.Seed);
        using var output = new StreamWriter(Path.Combine(folder, "world.jsonl"));
        void Record()
        {
            var frame = new Frame(run, hash, judge.Tick, Aircraft.Capture(flight), judge.Geometry.Solids,
                judge.Geometry.Crossings, judge.Nearest, judge.StableTicks, judge.FirstViolation, judge.Termination);
            output.WriteLine(JsonSerializer.Serialize(frame, Json));
        }

        bool binding = true;
        while (judge.Termination == null)
        {
            try
            {
                if (binding) physics.Bind(flight);
                else physics.Step(flight, default);
                if (!float.IsFinite(flight.Pos.LengthSquared()) || !float.IsFinite(flight.Speed) ||
                    !float.IsFinite(flight.Att.LengthSquared()))
                    throw new InvalidDataException("Nonfinite solver state");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
            {
                judge.SolverFault(binding);
                var fault = new { Run = run, judge.Tick, judge.FirstViolation, judge.Termination, error.Message };
                File.WriteAllText(Path.Combine(folder, "fault.json"), JsonSerializer.Serialize(fault, Json));
                throw;
            }
            if (!binding) judge.Observe(flight);
            Record();
            binding = false;
        }
        return Finish(run, judge);
    }

    public static CoastResult Replay(IEnumerable<string> lines, CoastConfig config, string hash, CoastRunId run)
    {
        var judge = new CoastJudge(config, run.CaseId, run.Seed);
        var flight = Flight.Level();
        var trim = Aircraft.Capture(flight);
        int tick = 0;
        foreach (string line in lines)
        {
            string location = $"{run.Folder} tick {tick}";
            var frame = JsonSerializer.Deserialize<Frame>(line, Json) ?? throw new InvalidDataException(location);
            if (frame.Run != run || frame.ConfigSha256 != hash || frame.Tick != tick || judge.Termination != null)
                throw new InvalidDataException($"{location}: inconsistent run or step sequence");
            var state = frame.State;
            if ((tick == 0 && state != trim) || state.Input != default || state.Guided || state.Wind != Vector3.Zero ||
                state.Gear || state.Hook || state.Throttle != trim.Throttle)
                throw new InvalidDataException($"{location}: expected the zero-input trim trial");

            // Recorded decisions are compared only after evaluating the raw state on a fresh course.
            state.Restore(flight);
            if (tick > 0) judge.Observe(flight);
            if (frame.Nearest != judge.Nearest || !frame.Crossings.SequenceEqual(judge.Geometry.Crossings) ||
                !frame.Entities.SequenceEqual(judge.Geometry.Solids) || frame.StableTicks != judge.StableTicks ||
                frame.FirstViolation != judge.FirstViolation || frame.Termination != judge.Termination)
                throw new InvalidDataException($"{location}: recorded events disagree with replay");
            tick++;
        }
        return Finish(run, judge);
    }
}
