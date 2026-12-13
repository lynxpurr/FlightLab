using Godot;

namespace FlightLab;

public partial class Field
{
    ExperimentRunner? experiment;
    bool brainHistory, fullBrain;
    readonly System.Diagnostics.Stopwatch brainClock = new();

    void StartBrain(string injection = "")
    {
        experiment?.Dispose();
        experiment = null;
        hud.BrainStage = null;
        string root = ProjectSettings.GlobalizePath("res://");
        try
        {
            physics.Select(Solver.Native);
            var level = LevelSuite.Load(root);
            var scenario = level.Cases.Single(c => c.Id == "high");
            experiment = new ExperimentRunner(root, physics, level, scenario, level.Seeds[0], fullBrain ? "full-600" : "feedback",
                injection: injection);
            LoadFlight(experiment.Plane, bound: true);
            if (fullBrain) hud.BrainSuite = level;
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

    bool HandleBrainKey(Key key)
    {
        switch (key)
        {
            case Key.R: StartBrain(); return true;
            case Key.F:
                if (replay < 0) ReleaseBrain();
                return true;
            case Key.S or Key.W or Key.D or Key.A or Key.E or Key.Q or Key.Shift or Key.Ctrl or Key.Space:
                if (!help && replay < 0 && !paused) ReleaseBrain();
                return true;
            case Key.Escape when replay < 0 && experiment?.Result != null:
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
            if (fullBrain && run.Tick % 6 == 1 && run.Latest is { } stats)
                hud.BrainWindows.Add((stats, brainClock.Elapsed.TotalSeconds));
        }
        if (run.Result == null) return;
        paused = true;
        if (run.Error != null)
        {
            GD.Print(run.Error);
            hud.SolverMessage = "外部进程故障    R  重试    F  手动接管";
        }
        else hud.SolverMessage = (fullBrain ? run.Result.Passed ? "诊断通过" : "诊断未通过" : "模拟回合结束") +
            "    P  回放    R  重试    F  手动接管";
    }

    // Exercise the real input, physics and replay paths while the worker is waiting.
    async void BrainSmoke()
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
                await Until(() => real.Tick == 120);
                Require(hud.BrainSuite != null && hud.BrainWindows.Count == 20 && history.Count == 121 &&
                    hud.BrainWindows.Any(x => x.Sample.Counts.Sum() > 0) &&
                    history.Any(x => x.Plane.Input != default), "full CPU responses and committed aircraft controls");
                _PhysicsProcess(Flight.StepTime);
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
