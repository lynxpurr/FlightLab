using Godot;
using System.Diagnostics;
using System.Text.Json;

namespace FlightLab;

public partial class Field
{
    sealed class CoastTiming
    {
        public readonly record struct Callback(long Begin, long End, int Tick, int Steps, bool Pending, bool InFlight);
        public CoastStepClock Clock { get; } = new();
        public List<Callback> Calls { get; } = new(8192);
        public List<long> Frames { get; } = new(8192);
        public long Start { get; set; }
        public long Finish { get; private set; }
        public void Frame()
        {
            if (Start != 0 && Finish == 0) Frames.Add(Stopwatch.GetTimestamp());
        }

        public void Poll(long begin, int tick, bool pending, CoastSession session)
        {
            long end = Stopwatch.GetTimestamp();
            Calls.Add(new(begin, end, tick, session.Judge.Tick - tick, pending, session.Pending != null));
            if (session.Judge.Termination != null) Finish = end;
        }
    }

    CoastTiming? coastTiming;

    static long ProcessBytes(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.HasExited ? 0 : process.WorkingSet64;
        }
        catch (ArgumentException) { return 0; }
    }

    // Use the real scene callbacks. No manual stepping, frame limiter changes,
    // or writes of timing data during an active episode.
    async void TimeCoast()
    {
        var rows = new List<object>();
        long Now() => Stopwatch.GetTimestamp();
        var root = ProjectSettings.GlobalizePath("res://reports/flybrain");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, $"coast-timing-{coastSolver}-{Guid.NewGuid():N}.json");
        string? failure = null;
        var render = new
        {
            Display = DisplayServer.GetName(), Driver = RenderingServer.GetCurrentRenderingDriverName(),
            Adapter = RenderingServer.GetVideoAdapterName(), Engine = Engine.GetVersionInfo()["string"].AsString(),
            Size = GetWindow().Size.ToString(), VSync = DisplayServer.WindowGetVsyncMode().ToString(),
            Msaa = GetViewport().Msaa3D.ToString(), Hz = Engine.PhysicsTicksPerSecond, Engine.MaxFps,
            Engine.MaxPhysicsStepsPerFrame, Engine.TimeScale
        };
        long launch = 0;
        async Task WaitFor(Func<bool> done)
        {
            while (!done())
            {
                if (fault || coastFault || Stopwatch.GetElapsedTime(launch).TotalSeconds > 180)
                    throw new TimeoutException($"Coast timing interrupted at {coast?.Tick}");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        try
        {
            if (render.Display == "headless" || !GetWindow().Visible || render.Hz != 120 || render.TimeScale != 1)
                throw new InvalidOperationException("CT-07 requires a visible normal-speed game");
            for (int i = 0; i < 5; i++)
            {
                bool takeover = i == 4;
                var probe = coastTiming = new CoastTiming();
                launch = Now();
                StartCoast("S5");
                var run = coastRun ?? throw new InvalidOperationException("Coast timing startup");
                if (!paused || slow || fast || coast!.Seed != 52001 ||
                    run.Policy != "R" && !run.Registered || physics.Mode != coastSolver)
                    throw new InvalidOperationException("Unexpected CT-07 condition");
                await WaitFor(() => run.Ready.IsCompleted);
                await run.Ready;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                long gameBefore = ProcessBytes(System.Environment.ProcessId);
                long workerBefore = ProcessBytes(run.ProcessId);
                probe.Start = Now();
                CourseAction();
                await WaitFor(() =>
                {
                    if (probe.Finish != 0) return true;
                    if (coastRun != run || paused || help || replay >= 0 || fast || slow ||
                        !GetWindow().Visible || GetWindow().Mode == Window.ModeEnum.Minimized ||
                        GetWindow().Size.ToString() != render.Size)
                        throw new InvalidOperationException("CT-07 interrupted or rendering changed");
                    return takeover && coast.Tick >= 12;
                });
                long? key = null, confirmed = null;
                if (takeover)
                {
                    key = Now();
                    _Input(new InputEventKey { Keycode = Key.F, PhysicalKeycode = Key.F, Pressed = true });
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    confirmed = Now();
                    if (coastRun != null || hud.CoastEngaged || hud.CoastStatus != "手动 · 不计分")
                        throw new InvalidOperationException("CT-07 unconfirmed takeover");
                }
                coastTiming = null;
                await WaitFor(() => run.Closing?.IsCompleted == true);
                var record = await run.Closing!;
                long closed = Now();
                CollectCoastPilots();
                if (ProcessBytes(run.ProcessId) != 0 || retiredCoast.Count != 0 ||
                    record.End != (takeover ? "Takeover" : "Complete"))
                    throw new InvalidOperationException("CT-07 incomplete shutdown");
                if (!takeover)
                {
                    record.CheckComplete();
                    if (history.Count != record.Tick + 1 || probe.Clock.Windows.Count != record.Windows)
                        throw new InvalidDataException("CT-07 lost commits");
                }
                rows.Add(new
                {
                    Index = i, Role = takeover ? "Takeover" : i == 0 ? "Warmup" : "Timed",
                    Folder = Path.GetFileName(run.Folder), SummaryHash = CoastModel.Hash(Path.Combine(run.Folder, "summary.json")),
                    record.Session, record.Solver, record.Policy, record.ModelHash, record.Case, record.Seed, record.Tick,
                    Launch = launch, probe.Start, probe.Finish, Closed = closed, Key = key, Confirmed = confirmed,
                    GameBefore = gameBefore, GameAfter = ProcessBytes(System.Environment.ProcessId),
                    WorkerBefore = workerBefore, Retired = retiredCoast.Count, probe.Clock.Windows, probe.Clock.PendingDispatch, probe.Calls, probe.Frames
                });
                GD.Print($"CT-07 {record.Solver} {record.Policy} {i} {record.End} {record.Tick} steps");
            }
        }
        catch (Exception error)
        {
            failure = error.Message;
            GD.PrintErr("CT-07 failed: ", failure);
            StopCoastPilot("Fault");
        }
        try
        {
            using var output = File.Open(path, FileMode.CreateNew);
            string format = coastAfterCommit ? "CT-07/after-commit-v1" : "CT-07/baseline-v1";
            JsonSerializer.Serialize(output, new { Format = format, Render = render,
                Stopwatch.Frequency, Failure = failure, Rows = rows }, LevelLog.Json);
            GD.Print("Coast timing: ", path);
        }
        catch (Exception error)
        {
            failure = error.Message;
            GD.PrintErr("CT-07 log failure: ", failure);
        }
        GetTree().Quit(failure == null ? 0 : 1);
    }
}
