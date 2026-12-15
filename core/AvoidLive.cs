namespace FlightLab;

// Own the Native clock and its observation history. Reading a frame or
// changing the camera never calls Capture, Request, Reply or TryStep.
internal sealed class AvoidLive : IDisposable
{
    readonly Exploration clock;
    readonly DelayedVision camera = new();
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

    public AvoidLive(string root, AvoidLayout layout, int heading, ViewMode mode)
    {
        clock = new Exploration(root, heading, AvoidLayout.Steps) { Paused = true };
        obstacle = layout.Place(heading);
        this.mode = mode;
        frames.Add(new(OpenState.Snapshot(0, clock.Plane, null), obstacle?.At(0), null));
    }

    public int WindowAt(int tick) => Math.Min(tick / Exploration.WindowSteps, inputs.Count - 1);

    void Request()
    {
        var request = clock.Request() ?? throw new InvalidOperationException("Missing AF-04 request");
        var input = AvoidInput.Capture(request, clock.Plane, obstacle, mode, camera);
        inputs.Add(input);
        var decision = input.Decide(LandmarkControl.Teacher(input.Signal), null);
        if (!clock.Reply(request, decision.Applied)) throw new InvalidDataException("AF-04 rejected reply");
        decisions.Add(decision);
    }

    public bool Pump(bool step)
    {
        if (Paused || End != null) return false;
        if (inputs.Count == 0) Request();
        if (!step) return false;
        var before = clock.Plane.Pos;
        if (!clock.TryStep()) throw new InvalidDataException("AF-04 clock stalled");
        if (clock.End == OpenEnd.Fault) throw new InvalidDataException("AF-04 physics fault");
        var gap = obstacle?.Gap(before, clock.Plane.Pos, Tick);
        var end = gap?.Violation == CoastViolation.Contact ? OpenEnd.Contact : clock.End;
        frames.Add(new(OpenState.Snapshot(Tick, clock.Plane, end), obstacle?.At(Tick), gap));
        if (gap != null && (Nearest == null || gap.Value.Metres < frames[Nearest.Value].Gap!.Value.Metres))
            Nearest = Tick;
        if (end == null && Tick % Exploration.WindowSteps == 0) Request();
        return true;
    }

    public void Dispose() => clock.Dispose();
}
