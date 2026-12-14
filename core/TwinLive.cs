namespace FlightLab;

// Only the viewer thread touches the clock. Workers see separate, immutable
// requests and have no way to advance a plane, including while paused.
internal sealed class TwinLive : IDisposable
{
    internal sealed record Decision(PairRequest Request, int[] Pulses, LandmarkBrain.Response? Brain, Controls Applied);
    readonly PairClock clock;
    readonly CancellationTokenSource stop = new();
    readonly LandmarkBrain?[] workers = new LandmarkBrain?[2];
    readonly Task loading;
    LandmarkFit? readout;
    Task<Decision[]>? pending;
    Task? closing;
    bool disposed;
    public PairFrame Frame => clock.Frame;
    public bool Paused { get => clock.Paused; set => clock.Paused = value; }
    public bool Neural { get; }
    public int Steps { get; }
    public bool Ready { get; private set; }
    public bool Finished => closing?.IsCompletedSuccessfully == true;
    public Decision[]? Latest { get; private set; }

    public TwinLive(string root, string? source, bool free = false)
    {
        Steps = free ? Exploration.ShortSteps : TwinScene.Steps;
        clock = new PairClock(root, Steps, scene: new TwinScene(true, true, false)) { Paused = true };
        Neural = source != null;
        if (source == null)
        {
            loading = Task.CompletedTask;
            return;
        }
        var sessions = new[] { clock.Session(Seat.A), clock.Session(Seat.B) };
        loading = Task.Run(async () =>
        {
            var model = LandmarkCandidate.LoadFrozen(source);
            readout = model.CountReadout;
            void Start(int index)
            {
                stop.Token.ThrowIfCancellationRequested();
                var brain = workers[index] = new LandmarkBrain(root, twin: true, stop: stop.Token);
                if (brain.Profile != model.Network) throw new InvalidDataException("MA-03 network identity mismatch");
                brain.Reset(sessions[index].ToString("N"));
            }
            await Task.WhenAll(Task.Run(() => Start(0)), Task.Run(() => Start(1))).ConfigureAwait(false);
            if (workers[0]!.Worker.Id == workers[1]!.Worker.Id)
                throw new InvalidDataException("MA-03 needs two independent interpreters");
        });
    }

    async Task<Decision> Decide(PairRequest request)
    {
        var sense = request.Sense;
        var signal = LandmarkControl.Encode(sense.Own, EncounterScene.View(sense));
        var pulses = LandmarkControl.Stimulus(signal);
        LandmarkBrain.Response? reply = null;
        if (Neural)
            reply = await workers[(int)request.Seat]!.StepAsync(request.Session.ToString("N"),
                request.Window, pulses).ConfigureAwait(false);
        var steering = Neural ? readout!.FromCounts(reply!.Counts) : LandmarkControl.Teacher(signal);
        var (_, applied) = LandmarkControl.Combine(sense.Own, steering);
        return new(request, pulses, reply, applied);
    }

    Task<Decision[]> RequestPair()
    {
        var a = clock.Request(Seat.A) ?? throw new InvalidOperationException("Missing request A");
        var b = clock.Request(Seat.B) ?? throw new InvalidOperationException("Missing request B");
        return Task.WhenAll(Decide(a), Decide(b));
    }

    // Poll even during a pause to surface load, pipe and shutdown errors.
    // A completed reply stays buffered until the next requested physics step.
    public bool Pump(bool step)
    {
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
        if (pending is { IsFaulted: true }) pending.GetAwaiter().GetResult();
        if (Paused) return false;
        if (clock.Tick % Exploration.WindowSteps == 0)
        {
            pending ??= RequestPair();
            if (!step || !pending.IsCompleted) return false;
            var pair = pending.GetAwaiter().GetResult();
            foreach (var d in pair)
                if (!clock.Reply(d.Request.Seat, d.Request, new(d.Applied, PairSignal.None)))
                    throw new InvalidDataException(clock.Failure ?? "MA-03 rejected reply");
            Latest = pair;
            pending = null;
        }
        if (!step) return false;
        if (!clock.TryStep()) throw new InvalidDataException(clock.Failure ?? "MA-03 clock stalled");
        if (clock.End != null)
        {
            bool completed = clock.End == OpenEnd.Complete && clock.Tick == Steps;
            bool earlyStop = Steps == Exploration.ShortSteps && clock.End is OpenEnd.Contact or OpenEnd.Boundary;
            if (!completed && !earlyStop)
                throw new InvalidDataException($"Unexpected MA-03 end: {clock.End}");
            closing = Task.WhenAll(workers.OfType<LandmarkBrain>().Select(w => Task.Run(w.Close)));
        }
        // Give both workers the interval before the next step, even at 1x.
        else if (clock.Tick % Exploration.WindowSteps == 0) pending = RequestPair();
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        clock.Dispose();
        // Cancellation terminates both process trees even if the Python
        // handshake has not completed. Join outstanding I/O before disposal.
        try { stop.Cancel(); }
        finally
        {
            try { (closing ?? (Task?)pending ?? loading).GetAwaiter().GetResult(); }
            catch (Exception) when (stop.IsCancellationRequested) { /* Interrupted exchange. */ }
            stop.Dispose();
            try { workers[0]?.Dispose(); }
            finally { workers[1]?.Dispose(); }
        }
    }
}
