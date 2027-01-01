using FlightLab;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

enum CoastInput { Trim, Clear, Opposite }

sealed record CoastRunId(Solver Solver, string CaseId, int Seed, int Attempt, CoastInput Input = CoastInput.Trim)
{
    public string Folder => $"{Solver}-{CaseId}-{Seed}-{Attempt}" + (Input == CoastInput.Trim ? "" : $"-{Input}");
}

sealed record CoastResult(CoastRunId Run, string Gates, CoastEvent? FirstViolation, CoastEvent Termination,
    int StableTicks, CoastGap? Closest, bool Passed, int? ClosestTick = null, string? FirstViolationObjectId = null);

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
        return new(run, gates, judge.FirstViolation, end, judge.StableTicks, judge.Geometry.Closest, judge.Passed,
            judge.Geometry.ClosestTick, judge.FirstViolationObjectId);
    }

    // A yaw-only flight fixture. Infer where traffic will cross from its current
    // relative position and velocity. No keyframe, case ID, seed or sample curve.
    static Controls Steer(Flight plane, CoastGeometry geometry, CoastInput input)
    {
        var gates = geometry.NextGates;
        double heading = Math.Atan2(plane.Nose.X, -plane.Nose.Z);
        double target = 0;
        if (gates.Count > 0)
        {
            var here = CoastPoint.FromPosition(plane.Pos);
            double Margin(CoastGate gate)
            {
                double margin = double.PositiveInfinity;
                foreach (var body in geometry.Solids)
                {
                    var d = body.Center - here;
                    double closing = -plane.Vel.Z - body.Velocity.S;
                    if (d.Dot(d) > 1500 * 1500 || closing <= 0 || d.S < 0) continue;
                    double x = body.Center.X + body.Velocity.X * d.S / closing;
                    margin = Math.Min(margin, Math.Abs(gate.Center.X - x) - body.Radius);
                }
                return margin;
            }
            int choice = 0;
            if (gates.Count == 2)
            {
                if (Margin(gates[1]) > Margin(gates[0])) choice = 1;
                if (input == CoastInput.Opposite) choice = 1 - choice;
            }
            var remaining = gates[choice].Center - here;
            target = Math.Atan2(remaining.X, Math.Max(180, remaining.S - 90));
        }
        return new(0, 0, (float)Math.Clamp(6 * (target - heading), -1, 1), 0, false);
    }

    public static CoastResult Fly(string batch, CoastConfig config, string hash, CoastRunId run, Dynamics physics)
    {
        if (physics.Mode != run.Solver || physics.Mode == Solver.Compare)
            throw new InvalidOperationException("Coastal trials require an independent solver");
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
        Controls controls = default;
        while (judge.Termination == null)
        {
            try
            {
                if (binding) physics.Bind(flight);
                else
                {
                    if (run.Input != CoastInput.Trim && judge.Tick % config.ControlTicks == 0)
                        controls = Steer(flight, judge.Geometry, run.Input);
                    physics.Step(flight, controls);
                }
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
            if ((tick == 0 && state != trim) || state.Guided || state.Wind != Vector3.Zero ||
                state.Gear || state.Hook || state.Throttle != trim.Throttle)
                throw new InvalidDataException($"{location}: unexpected aircraft configuration");
            if ((run.Input == CoastInput.Trim && state.Input != default) ||
                state.Input with { Yaw = 0 } != default || Math.Abs(state.Input.Yaw) > 1 ||
                (tick > 0 && (tick - 1) % config.ControlTicks != 0 && flight.Input != state.Input))
                throw new InvalidDataException($"{location}: invalid controls or hold interval");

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
