namespace FlightLab;

// Own the Native clock and its observation history. Reading a frame or
// changing the camera never calls Capture, Request, Reply or TryStep.
internal sealed class AvoidLive : IDisposable
{
    readonly Exploration clock;
    readonly CancellationTokenSource stop = new();
    readonly Task loading = Task.CompletedTask;
    LandmarkBrain? worker;
    LandmarkFit? readout;
    Task<LandmarkBrain.Response>? pending;
    Task? closing;
    bool disposed;
    public bool Ready { get; private set; }
    public bool Waiting => pending != null;
    public bool Finished => closing?.IsCompletedSuccessfully == true;
    internal int? WorkerId => Ready ? worker?.Worker.Id : null;
    readonly DelayedVision camera;
    readonly VisualVariant variant;
    readonly VisualObstacle? obstacle;
    readonly ViewMode mode;
    readonly List<AvoidFrame> frames = new(AvoidLayout.Steps + 1);
    readonly List<AvoidInput> inputs = new();
    readonly List<AvoidDecision> decisions = new();
    public IReadOnlyList<AvoidFrame> Frames => frames;
    public IReadOnlyList<AvoidInput> Inputs => inputs;
    public IReadOnlyList<AvoidDecision> Decisions => decisions;
    public int Tick => clock.Tick;
    public bool Paused { get => clock.Paused; set => clock.Paused = value; }
    public OpenEnd? End => frames[^1].Aircraft.End;
    public int? Nearest { get; private set; }

    public AvoidLive(string root, AvoidLayout layout, int heading, ViewMode mode, string? source = null,
        VisualVariant variant = VisualVariant.Original)
    {
        clock = new Exploration(root, heading, AvoidLayout.Steps) { Paused = true };
        obstacle = layout.Place(heading);
        this.mode = mode;
        this.variant = variant;
        camera = new(variant == VisualVariant.Rim && mode == ViewMode.Full);
        frames.Add(new(OpenState.Snapshot(0, clock.Plane, null), obstacle?.At(0), null));
        Ready = source == null;
        if (source == null) return;
        string session = clock.Session.ToString("N");
        loading = Task.Run(() =>
        {
            var model = LandmarkCandidate.LoadFrozen(source);
            stop.Token.ThrowIfCancellationRequested();
            worker = new LandmarkBrain(root, stop: stop.Token);
            if (worker.Profile != model.Network) throw new InvalidDataException("AF-04 network identity mismatch");
            worker.Reset(session);
            readout = model.CountReadout;
        });
    }

    public int WindowAt(int tick) => Math.Min(tick / Exploration.WindowSteps, inputs.Count - 1);

    void Request()
    {
        var request = clock.Request() ?? throw new InvalidOperationException("Missing AF-04 request");
        var input = AvoidInput.Capture(request, clock.Plane, obstacle, mode, camera, variant);
        inputs.Add(input);
        if (worker == null) Commit(input.Decide(LandmarkControl.Teacher(input.Signal), null));
        else pending = worker.StepAsync(request.Session.ToString("N"), request.Window, input.Pulses);
    }

    void Commit(AvoidDecision decision)
    {
        if (!clock.Reply(decision.Request, decision.Applied)) throw new InvalidDataException("AF-04 rejected reply");
        decisions.Add(decision);
    }

    public bool Pump(bool step)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!Ready)
        {
            if (!loading.IsCompleted) return false;
            loading.GetAwaiter().GetResult();
            Ready = true;
        }
        if (closing != null)
        {
            if (closing.IsCompleted) closing.GetAwaiter().GetResult();
            return false;
        }
        // Surface faults even on pause. A successful response stays buffered
        // until resume. Only the viewer thread can commit or advance physics.
        if (pending is { IsFaulted: true }) pending.GetAwaiter().GetResult();
        if (Paused) return false;
        if (inputs.Count == 0) Request();
        if (pending != null)
        {
            if (!pending.IsCompleted) return false;
            var reply = pending.GetAwaiter().GetResult();
            Commit(inputs[^1].Decide(readout!.FromCounts(reply.Counts), reply));
            pending = null;
        }
        if (!step) return false;
        var before = clock.Plane.Pos;
        if (!clock.TryStep()) throw new InvalidDataException("AF-04 clock stalled");
        if (clock.End == OpenEnd.Fault) throw new InvalidDataException("AF-04 physics fault");
        var gap = obstacle?.Gap(before, clock.Plane.Pos, Tick);
        var end = gap?.Violation == CoastViolation.Contact ? OpenEnd.Contact : clock.End;
        frames.Add(new(OpenState.Snapshot(Tick, clock.Plane, end), obstacle?.At(Tick), gap));
        if (gap != null && (Nearest == null || gap.Value.Metres < frames[Nearest.Value].Gap!.Value.Metres))
            Nearest = Tick;
        if (end != null) closing = worker == null ? Task.CompletedTask : Task.Run(worker.Close);
        else if (Tick % Exploration.WindowSteps == 0) Request();
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        clock.Dispose();
        // Interrupt startup or a blocked pipe before joining its reader.
        try { stop.Cancel(); }
        finally
        {
            try { (closing ?? (Task?)pending ?? loading).GetAwaiter().GetResult(); }
            catch (Exception) when (stop.IsCancellationRequested) { /* Interrupted exchange. */ }
            stop.Dispose();
            worker?.Dispose();
        }
    }
}
