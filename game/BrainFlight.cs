using Godot;

namespace FlightLab;

public partial class Field
{
    ExperimentRunner? experiment;
    bool brainHistory, fullBrain, freeBrain, trainedBrain;
    static readonly (string Id, string Label)[] B1Cases =
    [
        ("high", "偏高 20 m"), ("mixed1", "偏低快速 · 侧风"), ("mixed2", "偏高慢速 · 侧风"),
        ("right", "右倾偏航"), ("left", "左倾偏航"), ("low", "偏低 20 m"),
        ("fast", "偏快 5 m/s"), ("slow", "偏慢 5 m/s")
    ];
    int trainedPreset;
    bool smoothBrain;
    static string PulseName(FeedbackEvent shock) => shock.Id switch
    {
        "up" => "高度 +17 m", "down" => "高度 −17 m", "fast" => "加速", "slow" => "减速",
        "headingR" => "航向右偏", "headingL" => "航向左偏", "bankR" => "右倾", "bankL" => "左倾",
        _ => throw new InvalidDataException("Unknown feedback case")
    };
    int freePreset, freeGain = BrainTrial.DefaultGain;
    ZeroFlight? zeroFlight;
    readonly System.Diagnostics.Stopwatch brainClock = new();

    void StartBrain(string injection = "")
    {
        experiment?.Dispose();
        experiment = null;
        hud.BrainStage = null;
        string root = ProjectSettings.GlobalizePath("res://");
        try
        {
            physics.Select(enduranceSeconds > 0 ? enduranceEngine : Solver.Native);
            var level = LevelSuite.Load(root);
            var trial = freeBrain ? BrainTrial.Presets[freePreset] : null;
            var plan = smoothBrain ? FeedbackPlan.Read(System.IO.Path.Combine(root, "docs", FeedbackPlan.FileName)) : null;
            var shock = plan?.Schedule()[trainedPreset];
            experiment = shock != null
                ? new ExperimentRunner(root, physics, level, level.Cases.Single(c => c.Id == "trim"), 97001,
                    "b1", shock: shock, alpha: plan!.FilterAlpha)
                : trial == null
                ? new ExperimentRunner(root, physics, level, level.Cases.Single(c => c.Id == (trainedBrain ? B1Cases[trainedPreset].Id : "high")),
                    level.Seeds[0], trainedBrain ? "b1" : fullBrain ? "full-600" : "feedback", injection: injection, enduranceSeconds: enduranceSeconds)
                : new ExperimentRunner(root, physics, level, trial, freeGain);
            LoadFlight(experiment.Plane, bound: true);
            if (fullBrain)
            {
                zeroFlight = enduranceSeconds > 0 ? null : new(live);
                hud.StartTrace(level, trial, experiment.RequestedGain, live, shock != null ? PulseName(shock) :
                    trainedBrain ? B1Cases[trainedPreset].Label : null, experiment);
            }
            hud.BrainStage = experiment.Stage;
            hud.BrainHistory = brainHistory = true;
        }
        catch (Exception error)
        {
            experiment?.Dispose();
            experiment = null;
            GD.PushError(error.Message);
            Reset(Lesson.Runway);
            paused = true;
            hud.SolverMessage = "实验启动失败    R  返回教学";
        }
    }

    void ReleaseBrain()
    {
        bool restore = experiment?.Stage == ExperimentStage.Fault;
        TakeControl();
        if (restore) physics.Bind(live, true);
        paused = false;
    }

    void SelectBrainGain(int gain)
    {
        if (!freeBrain || replay >= 0 || help || experiment == null || experiment.Finished ||
            experiment.Stage == ExperimentStage.Closing) return;
        experiment.SelectGain(gain);
        hud.RequestedGain = freeGain = gain;
    }

    bool HandleBrainKey(Key key)
    {
        if (trainedBrain && key == Key.N && !help && replay < 0)
        {
            trainedPreset = (trainedPreset + 1) % B1Cases.Length;
            StartBrain();
            return true;
        }
        if (freeBrain && !help && replay < 0)
        {
            if (key == Key.N)
            {
                freePreset = (freePreset + 1) % BrainTrial.Presets.Count;
                StartBrain();
                return true;
            }
            if (key is >= Key.Key0 and <= Key.Key4)
            {
                SelectBrainGain(BrainTrial.Gains[(int)key - (int)Key.Key0]);
                return true;
            }
        }
        switch (key)
        {
            case Key.R: StartBrain(); return true;
            case Key.F:
                if (replay < 0) ReleaseBrain();
                return true;
            case Key.S or Key.W or Key.D or Key.A or Key.E or Key.Q or Key.Shift or Key.Ctrl or Key.Space:
                if (!help && replay < 0 && !paused) ReleaseBrain();
                return true;
            case Key.Escape when replay < 0 && experiment?.Finished == true:
                help = false;
                return true;
            case Key.Enter: return replay < 0;
            case Key.C or Key.M or Key.P or Key.Left or Key.Right or Key.Tab or Key.Escape:
                return false;
            default: return true;
        }
    }

    void PollBrain()
    {
        var run = experiment!;
        bool advanced = run.TryStep();
        if (fullBrain && run.Stage == ExperimentStage.Waiting) brainClock.Start();
        live = run.Plane;
        hud.BrainStage = run.Stage;
        if (advanced)
        {
            history.Add(Snapshot());
            zeroFlight?.Commit(run.Tick, live.Wind.X, run.Shock);
            if (fullBrain) hud.RecordBrain(run, zeroFlight, brainClock.Elapsed.TotalSeconds);
        }
        if (enduranceSeconds > 0)
        {
            MeasureBrain(run, advanced);
            return;
        }
        if (!run.Finished) return;
        paused = true;
        if (run.Error != null)
        {
            GD.Print(run.Error);
            hud.SolverMessage = "外部进程故障    R  重试    F  手动接管";
        }
        else if (freeBrain) hud.SolverMessage = (run.StopReason == null ? "试飞结束" : "试飞中止") +
            "    N  换初态    P  回放    R  重试";
        else hud.SolverMessage = (fullBrain ? run.Result!.Passed ? "诊断通过" : "诊断未通过" : "模拟回合结束") +
            (smoothBrain ? "    N  换扰动" : trainedBrain ? "    N  换初态" : "") + "    P  回放    R  重试    F  手动接管";
    }

    // Exercise the real input, physics and replay paths while the worker is waiting.
    async void BrainSmoke(bool capture = false)
    {
        SetPhysicsProcess(false);
        void Require(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            GD.Print("PASS ", name);
        }
        void KeyDown(Key k) => _Input(new InputEventKey { PhysicalKeycode = k, Keycode = k, Pressed = true });
        async Task Until(Func<bool> ready)
        {
            ulong start = Time.GetTicksMsec();
            while (!ready())
            {
                if (Time.GetTicksMsec() - start > (fullBrain ? 60000UL : 10000UL) || experiment?.Error != null)
                    throw new InvalidOperationException(experiment?.Error ?? "Brain smoke timed out");
                _PhysicsProcess(Flight.StepTime);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (fullBrain)
            {
                StartBrain();
                var real = experiment!;
                if (capture)
                {
                    await Until(() => real.Tick == (real.Shock?.Tick + 720 ?? 960));
                    string folder = ProjectSettings.GlobalizePath("res://captures");
                    System.IO.Directory.CreateDirectory(folder);
                    string path = System.IO.Path.Combine(folder, $"brain-{(smoothBrain ? "b2" : trainedBrain ? "b1" : freeBrain ? "free" : "full")}-{real.Episode}.png");
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    using var image = GetViewport().GetTexture().GetImage();
                    Require(image.SavePng(path) == Error.Ok, path);
                    real.Dispose();
                    await real.Cleanup;
                    GetTree().Quit();
                    return;
                }
                if (smoothBrain)
                {
                    int onset = real.Shock!.Tick;
                    await Until(() => real.Tick == onset);
                    Require(real.Plane.Pos.Y == 617 && zeroFlight?.Position.Y == 617 &&
                        hud.BrainWindows.All(w => w.Actual.All(x => x == 0)), "B2 matched pre-event tape and jump");
                    await Until(() => real.Tick == onset + 960);
                    Require(Math.Abs(real.Plane.Pos.Y - 600) < 5 && zeroFlight?.Position.Y == 617 &&
                        hud.BrainWindows[onset / 6].Actual[0] < 0, "B2 recovers after first observed shock");
                    KeyDown(Key.N);
                    await real.Cleanup;
                    var nextPulse = experiment!;
                    Require(nextPulse.Shock?.Id == "fast" && hud.BrainWindows.Count == 0, "B2 switched pulse");
                    await Until(() => nextPulse.Tick == 6);
                    Require(nextPulse.Plane.Input == default, "B2 readout state cleared");
                    KeyDown(Key.F);
                    await nextPulse.Cleanup;
                    Require(experiment == null && !live.Auto.Active && nextPulse.Tick == 6 && !nextPulse.TryStep(),
                        "B2 manual takeover discards pending reply");
                    GetTree().Quit();
                    return;
                }
                if (freeBrain)
                {
                    await Until(() => real.Tick == 120);
                    Require(real.AppliedGain == 8 && hud.BrainWindows.Count == 20 && zeroFlight?.Tick == 120 &&
                        hud.BrainWindows.Any(x => x.Actual.Any(v => v != 0)), "free response and Z agree on the clock");
                    _PhysicsProcess(Flight.StepTime);
                    KeyDown(Key.Key0);
                    await real.Pending;
                    _PhysicsProcess(Flight.StepTime);
                    Require(real.AppliedGain == 8 && real.RequestedGain == 0, "no rescale of in-flight response");
                    await Until(() => real.Tick == 150);
                    Require(real.AppliedGain == 0 && live.Input == default &&
                        hud.BrainWindows.TakeLast(4).Any(x => x.Raw.Any(v => v != 0)), "zero gain leaves the brain running");
                    KeyDown(Key.Left);
                    KeyDown(Key.Key4);
                    Require(replay == 149 && real.RequestedGain == 0 && zeroFlight?.Tick == 150,
                        "replay cannot change gain or advance Z");
                    KeyDown(Key.P);
                    KeyDown(Key.N);
                    await real.Cleanup;
                    var nextFree = experiment!;
                    Require(nextFree != real && hud.BrainWindows.Count == 0 && zeroFlight?.Tick == 0 &&
                        nextFree.RequestedGain == 0 && live.Pos.Y == 568, "new preset clears histories");
                    await Until(() => nextFree.Tick == 12);
                    Require(live.Pos == zeroFlight!.Position, "muted flight equals Z");
                    hud._Input(new InputEventMouseButton
                    {
                        Pressed = true, ButtonIndex = MouseButton.Left, Position = new Vector2(294, 222)
                    });
                    await Until(() => nextFree.Tick == 24);
                    Require(nextFree.AppliedGain == 16 && hud.BrainWindows[^1].Gain == 16, "clickable live gain switch");
                    KeyDown(Key.F);
                    await nextFree.Cleanup;
                    Require(experiment == null && !nextFree.TryStep(), "manual takeover stops free session");
                    GetTree().Quit();
                    return;
                }
                await Until(() => real.Tick == 120);
                KeyDown(Key.Key4);
                bool locked = false;
                try { real.SelectGain(8); }
                catch (InvalidOperationException) { locked = true; }
                Require(locked && real.RequestedGain == 1 && zeroFlight?.Tick == 120, "gain locked with synchronized Z");
                Require(hud.BrainSuite != null && hud.BrainWindows.Count == 20 && history.Count == 121 &&
                    hud.BrainWindows.All(x => x.Sample.Counts.Length == (trainedBrain ? 18 : 8)) &&
                    hud.BrainWindows.Any(x => x.Sample.Counts.Sum() > 0) &&
                    history.Any(x => x.Plane.Input != default), "full CPU responses and committed aircraft controls");
                if (trainedBrain)
                {
                    var initial = real;
                    KeyDown(Key.N);
                    real = experiment!;
                    await initial.Cleanup;
                    Require(real != initial && real.Plane.Pos.Y == 585 && hud.BrainWindows.Count == 0 &&
                        zeroFlight?.Tick == 0, "B1 fresh mixed flight");
                    await Until(() => real.Tick == 120);
                    Require(hud.BrainWindows[0].Actual.All(v => v != 0), "B1 four axes in mixed flight");
                }
                if (trainedBrain) Require(real.Stage == ExperimentStage.Waiting, "B1 dispatches on the committed boundary");
                else _PhysicsProcess(Flight.StepTime);
                KeyDown(Key.Escape);
                await real.Pending;
                _PhysicsProcess(Flight.StepTime);
                Require(paused && real.Tick == 120 && real.Stage == ExperimentStage.Waiting, "full pause holds reply");
                KeyDown(Key.Left);
                var copy = Current.Copy();
                Require(replay == 119 && hud.BrainWindows.Count == 20, "full replay freezes neural state");
                KeyDown(Key.Enter);
                await real.Cleanup;
                Require(experiment == null && live.Time == copy.Time && !real.TryStep() && !live.Auto.Active,
                    "full manual branch discards pending action");
                GetTree().Quit();
                return;
            }
            StartBrain("delay");
            var first = experiment!;
            await Until(() => first.Tick == 6 && first.Stage == ExperimentStage.Waiting);
            var reply = first.Pending;
            KeyDown(Key.Escape);
            KeyDown(Key.F3); KeyDown(Key.F4); KeyDown(Key.F6); KeyDown(Key.F); // explicit takeover while paused
            Require(physics.Mode == Solver.Native && suite == null && experiment == null && !paused &&
                first.Stage == ExperimentStage.Interrupted && first.Tick == 6, "locked controls and F takeover");
            await first.Cleanup;
            Require(reply.IsCompleted && !first.TryStep(), "retired worker cannot apply a late reply");

            StartBrain("delay");
            var second = experiment!;
            await Until(() => second.Tick == 6 && second.Stage == ExperimentStage.Waiting);
            KeyDown(Key.Escape);
            await Until(() => second.Pending.IsCompleted);
            _PhysicsProcess(Flight.StepTime);
            Require(paused && second.Tick == 6 && history.Count == 7, "paused with cached action");
            KeyDown(Key.Escape);
            _PhysicsProcess(Flight.StepTime);
            Require(second.Tick == 7 && history.Count == 8 && live.Input == history[7].Plane.Input,
                "resume commits once");
            KeyDown(Key.Left);
            var selected = Current.Copy();
            for (int i = 0; i < 30; i++) _PhysicsProcess(Flight.StepTime);
            Require(replay == 6 && second.Tick == 7 && live.Time > selected.Time, "replay freezes live controller");
            KeyDown(Key.Enter);
            Require(experiment == null && live.Time == selected.Time && replay < 0 && history.Count == 7 &&
                !live.Auto.Active && !paused, "manual branch from selected frame");
            await second.Cleanup;

            StartBrain("hang");
            var old = experiment!;
            await Until(() => old.Tick == 6 && old.Stage == ExperimentStage.Waiting);
            KeyDown(Key.R);
            var next = experiment!;
            Require(old.Episode != next.Episode && history.Count == 1 && next.Tick == 0, "reset invalidates waiting episode");
            await old.Cleanup;
            await Until(() => next.Tick == 6);
            _PhysicsProcess(Flight.StepTime);
            await next.Pending;
            Require(next.Stage == ExperimentStage.Waiting && next.Pending.IsCompletedSuccessfully, "pending action cached");
            void Roll(bool down)
            {
                Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.A, Keycode = Key.A, Pressed = down });
                Input.FlushBufferedEvents();
            }
            Roll(true);
            _PhysicsProcess(Flight.StepTime);
            Roll(false);
            Require(experiment == null && next.Tick == 6 && history.Count == 8 && live.Input == new Controls(0, -1, 0, 0, false),
                "manual key overrides cached controls");
            await next.Cleanup;
            StartBrain("stale");
            var failed = experiment!;
            await Until(() => failed.Result != null);
            Require(paused && failed.Stage == ExperimentStage.Fault && failed.Tick == 6 &&
                live.Pos == history[6].Plane.Pos, "worker fault holds last frame");
            KeyDown(Key.F);
            _PhysicsProcess(Flight.StepTime);
            Require(!paused && experiment == null && live.Time > history[6].Plane.Time, "manual recovery after fault");
            await failed.Cleanup;
            KeyDown(Key.Key2);
            Require(live.Mode == Lesson.Approach && !brainHistory && !FullHistory, "normal shortcuts restored");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
