namespace FlightLab;

// Only TryStep owns the two clocks. The asynchronous side sees a detached observation.
internal sealed class CoastSession
{
    readonly LevelSuite level;
    readonly Dynamics physics;
    readonly Func<CoastObservation, int, Controls> decide;
    readonly Flight plane;
    Task<Controls>? pending;
    Controls held;
    bool stopped;
    public CoastStepClock? Clock { get; init; }
    public Flight Plane => plane;
    public CoastJudge Judge { get; }
    public Task? Pending => pending;
    public int AppliedWindows { get; private set; }
    public bool Paused { get; set; }
    public bool Replaying { get; set; }

    public CoastSession(LevelSuite level, CoastJudge judge, Dynamics physics,
        Func<CoastObservation, int, Controls> decide)
    {
        if (judge.Tick != 0 || judge.Termination != null || physics.Mode == Solver.Compare ||
            level.ControlTicks != judge.Config.ControlTicks)
            throw new InvalidOperationException("Expected a new independent coast run");
        this.level = level;
        Judge = judge;
        this.physics = physics;
        this.decide = decide;
        plane = Flight.Level();
        try { physics.Bind(plane); }
        catch { Judge.SolverFault(binding: true); throw; }
    }

    bool Frozen => stopped || Paused || Replaying || Judge.Termination != null;

    void Dispatch(int k)
    {
        var observation = CoastObservation.Capture(level, plane, Judge);
        Clock?.Dispatch(k);
        pending = Task.Run(() =>
        {
            var action = decide(observation, k);
            Clock?.Available();
            return action;
        });
    }

    // Called by the game thread only after saving the committed frame.
    // The initial request still belongs to TryStep, never to the preview.
    public bool DispatchAfterCommit()
    {
        int k = Judge.Tick;
        if (Frozen || pending != null || k == 0 || k % Judge.Config.ControlTicks != 0) return false;
        Dispatch(k);
        return true;
    }

    public bool TryStep()
    {
        if (Frozen) return false;
        int k = Judge.Tick;
        if (k % Judge.Config.ControlTicks == 0)
        {
            if (pending == null)
            {
                Dispatch(k);
                return false;
            }
            if (!pending.IsCompleted) return false;
            held = pending.GetAwaiter().GetResult();
            pending = null;
            AppliedWindows++;
            Clock?.Apply(k);
        }
        try
        {
            physics.Step(plane, held);
            LevelBaseline.CheckState(plane, 0, held);
        }
        catch { Judge.SolverFault(); throw; }
        Judge.Observe(plane);
        return true;
    }

    public void Retire() => stopped = true;
}
