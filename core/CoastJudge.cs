namespace FlightLab;

public sealed record CoastEvent(int Tick, string Reason);

// Consume each committed state once. Neither scoring nor replay advances a solver.
public sealed class CoastJudge
{
    public CoastConfig Config { get; }
    public string CaseId { get; }
    public int Seed { get; }
    readonly Flight level = Flight.Level();
    CoastPoint previous;
    public CoastGeometry Geometry { get; private set; }
    public CoastGap? Nearest { get; private set; }
    public int Tick { get; private set; }
    public int StableTicks { get; private set; }
    public CoastEvent? FirstViolation { get; private set; }
    public CoastPoint? FirstViolationPoint { get; private set; }
    public string? FirstViolationObjectId { get; private set; }
    public CoastEvent? Termination { get; private set; }
    public bool Passed => Termination != null && FirstViolation == null;

    public CoastJudge(CoastConfig config, string caseId, int seed)
    {
        Config = config;
        CaseId = caseId;
        Seed = seed;
        Geometry = config.Create(caseId, seed);
        previous = CoastPoint.FromPosition(level.Pos);
        Nearest = Geometry.Measure(previous, previous);
    }

    public CoastJudge Copy()
    {
        var copy = (CoastJudge)MemberwiseClone();
        copy.Geometry = Geometry.Copy();
        return copy;
    }

    void Stop(int tick, CoastViolation reason)
    {
        Termination = new(tick, reason.ToString());
        FirstViolation ??= Termination;
        FirstViolationPoint ??= previous;
    }

    // Bind can fail at tick zero. A failed step has no new aircraft state to record.
    public void SolverFault(bool binding = false)
    {
        if (Termination != null) throw new InvalidOperationException("Coastal flight already ended");
        Stop(binding ? 0 : Tick + 1, CoastViolation.SolverFault);
    }

    public void Observe(Flight flight, bool takeover = false, CoastPoint? referenceStart = null)
    {
        if (Termination != null) throw new InvalidOperationException("Coastal flight already ended");
        var position = CoastPoint.FromPosition(flight.Pos);
        bool finished = previous.S < Config.FinishS && position.S >= Config.FinishS;
        Tick++;
        Nearest = Geometry.Observe(Tick, previous, position, referenceStart is { } start && flight.Reference is { } other
            ? (start, CoastPoint.FromPosition(other.Pos)) : null);
        if (FirstViolation == null && Geometry.FirstViolation is { } violation)
        {
            FirstViolation = new(violation.Tick, violation.Reason.ToString());
            if (violation.Reason != CoastViolation.MissedGate) FirstViolationObjectId = Nearest!.Value.ObjectId;
            FirstViolationPoint = violation.Reason == CoastViolation.MissedGate
                ? Geometry.Crossings.First(c => c.GateId == null).Point
                : previous.Lerp(position, Nearest!.Value.Fraction);
        }
        previous = position;

        // A consecutive streak includes the finish step and excludes the reset state.
        StableTicks = Config.InTrim(flight, level) ? Math.Min(StableTicks + 1, Config.FinishWindowTicks) : 0;
        if (Geometry.ContactTick != null) Stop(Tick, CoastViolation.Contact);
        else if (flight.End) Stop(Tick, CoastViolation.FlightFailure);
        else if (takeover) Stop(Tick, CoastViolation.Takeover);
        else if (!Config.InBounds(flight)) Stop(Tick, CoastViolation.OutOfBounds);
        else if (finished)
        {
            if (Geometry.Crossings.Count != Geometry.StageCount)
                FirstViolation ??= new(Tick, nameof(CoastViolation.MissedGate));
            if (Tick < Config.FinishWindowTicks)
                FirstViolation ??= new(Tick, nameof(CoastViolation.IncompleteWindow));
            else if (StableTicks < Config.FinishWindowTicks)
                FirstViolation ??= new(Tick, nameof(CoastViolation.UnstableFinish));
            if (FirstViolation != null) FirstViolationPoint ??= position;
            Termination = new(Tick, "Finish");
        }
        else if (Tick >= Config.MaxTicks) Stop(Tick, CoastViolation.Timeout);
    }
}
