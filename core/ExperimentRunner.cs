namespace FlightLab;

public enum ExperimentStage { Loading, Ready, Waiting, Applying, Closing, Complete, Fault, Interrupted }

// Only the caller's simulation thread may advance physics or commit an action.
// The worker receives an immutable observation and cannot mutate the aircraft.
public sealed class ExperimentRunner : IDisposable
{
    readonly Dynamics physics;
    readonly LevelSuite suite;
    readonly LevelCase scenario;
    readonly LevelEvaluation? judge;
    int dispatchedGain = 1;
    readonly CancellationTokenSource lifetime = new();
    FlyBrainClient? client;
    Task<LevelWindow?> pending;
    Controls held;
    bool retired;
    public Flight Plane { get; private set; }
    public string Episode { get; } = Guid.NewGuid().ToString("N");
    public int Tick { get; private set; }
    public bool Paused { get; set; }
    public ExperimentStage Stage { get; private set; } = ExperimentStage.Loading;
    public LevelResult? Result { get; private set; }
    public string? Error { get; private set; }
    public Task Pending => pending;
    public Task Cleanup { get; private set; } = Task.CompletedTask;
    public int? ProcessId { get; private set; }
    public BrainReadout? Latest { get; private set; }
    public LevelWindow? LatestDecision { get; private set; }
    public int RequestedGain { get; private set; } = 1;
    public int AppliedGain { get; private set; } = 1;
    public bool Finished => retired;
    public string? StopReason { get; private set; }
    public event Action<LevelWindow>? Decision;

    public void SelectGain(int gain)
    {
        if (judge != null || retired || Stage == ExperimentStage.Closing)
            throw new InvalidOperationException("Gain adjustment requires a live free flight");
        if (!BrainTrial.Gains.Contains(gain)) throw new ArgumentOutOfRangeException(nameof(gain));
        RequestedGain = gain;
    }

    public ExperimentRunner(string root, Dynamics physics, LevelSuite suite, LevelCase scenario, int seed,
        string policy = "zero", Action<BrainExchange>? record = null, BrainTimeouts? limits = null, string injection = "")
        : this(root, physics, suite, scenario, seed, policy, record, limits, injection, null) { }

    public ExperimentRunner(string root, Dynamics physics, LevelSuite suite, BrainTrial trial, int gain)
        : this(root, physics, suite, trial.Initial, BrainTrial.Seed, "full-600", null, null, "", gain) { }

    private ExperimentRunner(string root, Dynamics physics, LevelSuite suite, LevelCase scenario, int seed,
        string policy, Action<BrainExchange>? record, BrainTimeouts? limits, string injection, int? freeGain)
    {
        this.physics = physics;
        this.suite = suite;
        this.scenario = scenario;
        if (freeGain is int gain)
        {
            if (physics.Mode != Solver.Native) throw new ArgumentException("Free flight requires Native");
            SelectGain(gain);
            Plane = suite.InitialState(scenario);
        }
        else
        {
            if (!suite.Seeds.Contains(seed)) throw new ArgumentOutOfRangeException(nameof(seed));
            judge = new(suite);
            Plane = suite.Start(scenario);
        }
        physics.Bind(Plane);
        LevelBaseline.CheckState(Plane, 0, default);
        pending = Task.Run<LevelWindow?>(() =>
        {
            var profile = policy == "b1" ? new B1Profile(Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_B1")
                ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_B1 to a frozen B1 folder")) : null;
            client = new(root, policy, injection, limits ?? new(), record, lifetime.Token, profile);
            ProcessId = client.ProcessId;
            client.Reset(Episode, seed);
            return (LevelWindow?)null;
        });
    }

    // Returns true only when one physics step has been committed. Poll from Godot,
    // or await Pending between calls in a headless run.
    public bool TryStep()
    {
        if (Paused || retired || !pending.IsCompleted) return false;
        var before = Plane.Copy();
        try
        {
            if (Stage == ExperimentStage.Loading)
            {
                pending.GetAwaiter().GetResult();
                Stage = ExperimentStage.Ready;
            }
            if (Stage == ExperimentStage.Closing)
            {
                pending.GetAwaiter().GetResult();
                End(ExperimentStage.Complete);
                return false;
            }
            if (Stage == ExperimentStage.Ready)
            {
                // A gain change while waiting cannot alter a pending or held action.
                dispatchedGain = RequestedGain;
                int k = Tick;
                var observation = suite.Observe(Plane);
                Stage = ExperimentStage.Waiting;
                pending = Task.Run<LevelWindow?>(() => client!.Decide(observation, k / suite.ControlTicks, k));
                return false;
            }
            if (Stage == ExperimentStage.Waiting)
            {
                var w = pending.GetAwaiter().GetResult()!;
                if (w.Tick != Tick || w.Seq * suite.ControlTicks != Tick)
                    throw new InvalidDataException("Invalid control clock");
                if (judge == null)
                {
                    if (w.BrainSteps != 500 || client!.Latest == null) throw new InvalidDataException("Missing CPU response");
                    w = w with { Applied = BrainTrial.Apply(w.Raw, dispatchedGain) };
                }
                else if (!judge.Decide(Tick, w.Applied)) throw new InvalidDataException("Invalid control action");
                AppliedGain = dispatchedGain;
                LatestDecision = w;
                Latest = client!.Latest;
                held = w.Applied;
                Decision?.Invoke(w);
                Stage = ExperimentStage.Applying;
            }
            if (Plane.Auto.Active || Plane.Suspended.Active) throw new InvalidDataException("Unexpected autopilot");
            float wind = scenario.WindAt(Tick);
            Plane.Wind = new(wind, 0, 0);
            physics.Step(Plane, held);
            LevelBaseline.CheckState(Plane, wind, held);
            if (Plane.Reference is { } reference && reference.Input != held)
                throw new InvalidDataException("Reference input mismatch");
            var stop = LevelBaseline.Interruption(Plane);
            Tick++;
            StopReason = stop;
            judge?.Commit(Tick, suite.Errors(suite.Observe(Plane)), Plane.Input, stop);
            if (stop != null || Tick == suite.Duration)
            {
                Stage = ExperimentStage.Closing;
                pending = Task.Run<LevelWindow?>(() => { client!.Close(); return (LevelWindow?)null; });
            }
            else if (Tick % suite.ControlTicks == 0) Stage = ExperimentStage.Ready;
            return true;
        }
        catch (Exception error)
        {
            Plane = before;
            Error = $"{Stage} at tick {Tick}: {error.Message}";
            judge?.Fail(Tick, "worker-or-solver-fault");
            End(ExperimentStage.Fault);
            return false;
        }
    }

    void End(ExperimentStage stage)
    {
        retired = true;
        Stage = stage;
        Result = judge?.Finish();
        lifetime.Cancel();
        Cleanup = pending.ContinueWith(task =>
        {
            _ = task.Exception; // Observe a cancelled exchange without applying its reply.
            client?.Dispose();
            lifetime.Dispose();
        }, TaskScheduler.Default);
    }

    public void Dispose()
    {
        if (retired) return;
        judge?.Fail(Tick, "manual-or-cancelled");
        End(ExperimentStage.Interrupted);
    }
}
