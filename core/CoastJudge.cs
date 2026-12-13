namespace FlightLab;

public sealed record CoastEvent(int Tick, string Reason);

// Consume each committed state once. Neither scoring nor replay advances a solver.
public sealed class CoastJudge
{
    readonly CoastConfig config;
    readonly Flight level = Flight.Level();
    CoastPoint previous;
    public CoastGeometry Geometry { get; }
    public CoastGap? Nearest { get; private set; }
    public int Tick { get; private set; }
    public int StableTicks { get; private set; }
    public CoastEvent? FirstViolation { get; private set; }
    public CoastEvent? Termination { get; private set; }
    public bool Passed => Termination != null && FirstViolation == null;

    public CoastJudge(CoastConfig config, string caseId, int seed)
    {
        this.config = config;
        Geometry = config.CreateStatic(caseId, seed);
        previous = CoastPoint.FromPosition(level.Pos);
        Nearest = Geometry.Measure(previous, previous);
    }

    void Stop(int tick, CoastViolation reason)
    {
        Termination = new(tick, reason.ToString());
        FirstViolation ??= Termination;
    }

    // Bind can fail at tick zero. A failed step has no new aircraft state to record.
    public void SolverFault(bool binding = false)
    {
        if (Termination != null) throw new InvalidOperationException("Coastal flight already ended");
        Stop(binding ? 0 : Tick + 1, CoastViolation.SolverFault);
    }

    public void Observe(Flight flight, bool takeover = false)
    {
        if (Termination != null) throw new InvalidOperationException("Coastal flight already ended");
        var position = CoastPoint.FromPosition(flight.Pos);
        bool finished = previous.S < config.FinishS && position.S >= config.FinishS;
        Tick++;
        Nearest = Geometry.Observe(Tick, previous, position);
        previous = position;
        if (Geometry.FirstViolation is { } violation)
            FirstViolation ??= new(violation.Tick, violation.Reason.ToString());

        // A consecutive streak includes the finish step and excludes the reset state.
        StableTicks = config.InTrim(flight, level) ? Math.Min(StableTicks + 1, config.FinishWindowTicks) : 0;
        if (Geometry.ContactTick != null) Stop(Tick, CoastViolation.Contact);
        else if (flight.End) Stop(Tick, CoastViolation.FlightFailure);
        else if (takeover) Stop(Tick, CoastViolation.Takeover);
        else if (!config.InBounds(flight)) Stop(Tick, CoastViolation.OutOfBounds);
        else if (finished)
        {
            if (Geometry.Crossings.Count != Geometry.StageCount)
                FirstViolation ??= new(Tick, nameof(CoastViolation.MissedGate));
            if (Tick < config.FinishWindowTicks)
                FirstViolation ??= new(Tick, nameof(CoastViolation.IncompleteWindow));
            else if (StableTicks < config.FinishWindowTicks)
                FirstViolation ??= new(Tick, nameof(CoastViolation.UnstableFinish));
            Termination = new(Tick, "Finish");
        }
        else if (Tick >= config.MaxTicks) Stop(Tick, CoastViolation.Timeout);
    }
}
