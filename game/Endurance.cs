using Godot;
using System.Diagnostics;
using System.Text.Json;
using File = System.IO.File;

namespace FlightLab;

// Normal rendered game loop. One dispatch per committed six steps, no time scaling or catch-up.
public partial class Field
{
    int enduranceSeconds;
    Solver enduranceEngine;
    const int Warmup = 5 * 120;
    long measureStart, measureEnd, takeoverAt;
    int framesAtStart, framesAtEnd;
    bool requestTakeover;
    readonly List<double> responseTimes = new();

    void MeasureBrain(ExperimentRunner run, bool advanced)
    {
        if (requestTakeover && run.Stage == ExperimentStage.Waiting && !run.Pending.IsCompleted)
        {
            requestTakeover = false;
            takeoverAt = Stopwatch.GetTimestamp();
            _Input(new InputEventKey { PhysicalKeycode = Key.F, Keycode = Key.F, Pressed = true });
            return;
        }
        if (!advanced) return;
        if (run.Tick == Warmup)
        {
            measureStart = Stopwatch.GetTimestamp();
            framesAtStart = (int)Engine.GetFramesDrawn();
        }
        if (run.Tick == run.Duration)
        {
            measureEnd = Stopwatch.GetTimestamp();
            framesAtEnd = (int)Engine.GetFramesDrawn();
        }
    }

    async void Endurance(bool chrono, bool shortRun)
    {
        string root = ProjectSettings.GlobalizePath("res://");
        string dir = Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-endurance-{Guid.NewGuid():N}");
        var wall = Stopwatch.StartNew();
        double deadline = 90;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }
        async Task Frame()
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(wall.Elapsed.TotalSeconds < deadline && !fault && !help && replay < 0 &&
                !paused && !fast && !slow && Engine.TimeScale == 1, "Interrupted endurance run");
        }
        try
        {
            Check(DisplayServer.GetName() != "headless" && Engine.PhysicsTicksPerSecond == 120, "Rendered 120 Hz required");
            enduranceEngine = chrono ? Solver.Chrono : Solver.Native;
            enduranceSeconds = Warmup / 120 + (shortRun ? 6 : 600);
            fullBrain = trainedBrain = true;
            trainedPreset = 1;
            int takeovers = shortRun ? 2 : 20;
            Directory.CreateDirectory(dir);
            GD.Print(dir);
            string At(string name) => Path.Combine(dir, name);
            var profile = new B1Profile(System.Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_B1")!);
            var samples = new List<double>();
            void Mark(string status, int steps)
            {
                File.WriteAllText(At("manifest.tmp"), JsonSerializer.Serialize(new
                {
                    Version = "endurance-1", Engine = enduranceEngine.ToString(), Short = shortRun,
                    profile.Protocol.Model, profile.Protocol.Mapping, Warmup, Steps = steps, Takeovers = samples.Count,
                    Status = status, Hardware = System.Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
                    Renderer = RenderingServer.GetVideoAdapterName(), Scenario = "mixed1 repeated wind", Seed = 41001
                }));
                File.Move(At("manifest.tmp"), At("manifest.json"), true);
            }
            Mark("running", 0);
            StartBrain();
            var run = experiment ?? throw new InvalidOperationException("Missing B1 session");
            using var windows = File.CreateText(At("windows.jsonl"));
            int seq = 0;
            run.Decision += w =>
            {
                if (w.Seq != seq++ || w.Tick != w.Seq * 6 || w.BrainSteps != 500 || run.Latest == null ||
                    !double.IsFinite(run.ResponseMs) || run.ResponseMs < w.DecisionMs)
                    throw new InvalidDataException("Endurance control clock");
                if (w.Tick >= Warmup) responseTimes.Add(run.ResponseMs);
                windows.WriteLine(JsonSerializer.Serialize(new { Window = w, run.ResponseMs, Brain = run.Latest }));
                if (seq % 600 == 0)
                {
                    windows.Flush();
                    Mark("running", run.Tick);
                    GD.Print($"Endurance {run.Tick / 120}s · {seq} windows");
                }
            };
            deadline = 60 + enduranceSeconds * 2;
            while (!run.Finished)
            {
                await Frame();
                Check(experiment == run && run.Error == null, run.Error ?? "Unplanned takeover");
            }
            await run.Cleanup;
            Check(run.Stage == ExperimentStage.Complete && run.Tick == run.Duration && run.StopReason == null &&
                seq == run.Tick / 6 && responseTimes.Count == (run.Tick - Warmup) / 6 &&
                measureStart > 0 && measureEnd > measureStart && framesAtEnd > framesAtStart, "Incomplete rendered run");
            windows.Flush();
            double elapsed = Stopwatch.GetElapsedTime(measureStart, measureEnd).TotalSeconds;
            double ratio = (run.Tick - Warmup) / 120.0 / elapsed;
            for (int i = 0; i < takeovers; i++)
            {
                deadline = wall.Elapsed.TotalSeconds + 60;
                requestTakeover = true;
                StartBrain();
                var trial = experiment ?? throw new InvalidOperationException("Missing handoff session");
                while (requestTakeover)
                {
                    await Frame();
                    Check(!trial.Finished || trial.Stage == ExperimentStage.Interrupted, trial.Error ?? "No pending request");
                }
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                double delay = Stopwatch.GetElapsedTime(takeoverAt).TotalMilliseconds;
                Check(experiment == null && hud.BrainStage == null && !live.Auto.Active, "Manual HUD missing");
                int k = trial.Tick;
                await trial.Cleanup;
                Check(trial.Stage == ExperimentStage.Interrupted && !trial.TryStep() && trial.Tick == k &&
                    live.Input == default && !live.Auto.Active, "Stale action after takeover");
                samples.Add(delay);
                Mark("handoffs", run.Tick);
            }
            static double P(List<double> a, double q) => a.Order().ElementAt((int)Math.Ceiling(q * a.Count) - 1);
            double p95 = P(responseTimes, .95), p99 = P(responseTimes, .99), handoff = P(samples, .95);
            bool pass = !shortRun && ratio >= .98 && p95 <= 40 && p99 <= 50 && handoff <= 100;
            var summary = new
            {
                Engine = enduranceEngine.ToString(), Short = shortRun, Steps = run.Tick - Warmup, Windows = responseTimes.Count,
                RenderedFrames = framesAtEnd - framesAtStart, Seconds = elapsed, Ratio = ratio,
                P95Ms = p95, P99Ms = p99, TakeoverP95Ms = handoff, TakeoverMs = samples, Passed = pass
            };
            File.WriteAllText(At("summary.json"), JsonSerializer.Serialize(summary));
            Mark("complete", run.Tick);
            GD.Print(JsonSerializer.Serialize(summary));
            GetTree().Quit();
        }
        catch (Exception error)
        {
            experiment?.Dispose();
            GD.PushError(error.ToString());
            if (Directory.Exists(dir)) File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString());
            GetTree().Quit(3);
        }
    }
}
