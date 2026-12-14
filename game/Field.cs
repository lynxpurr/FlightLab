using Godot;
using V = Godot.Vector3;
using static System.MathF;

namespace FlightLab;
public partial class Field : Node3D
{
    readonly Node3D jet = new(), carrier = new();
    Node3D gear = null!, hook = null!;
    readonly Camera3D camera = new() { Fov = 52, Near = .13f, Far = 17000 };
    readonly Instruments hud = new();
    Dynamics physics = null!;
    bool fault;
    readonly AudioStreamPlayer engine = new();
    bool muted;
    Flight live = new(Lesson.Runway);
    WindConfig? windConfig;
    int windIndex = -1;
    IReadOnlyList<WindProfile>? trafficProfiles;
    int trafficIndex;
    Node3D? commuter;
    enum Approach { Wind, Crossing, Multi }
    Approach CurrentApproach => live.Weather?.Traffic is not { } t ? Approach.Wind :
        t.Group == null ? Approach.Crossing : Approach.Multi;
    IReadOnlyList<WindProfile>? multiProfiles;
    int multiIndex;
    readonly List<Node3D> turning = new();
    Node3D? socks;
    readonly List<Node3D> sleeves = new();
    string windReport = "";
    CoastConfig? coastConfig;
    CoastJudge? coast;
    Node3D? coastWorld;
    readonly Dictionary<string, Node3D> moving = new();
    Node3D airfield = null!;
    Node3D? shore;
    int variant;
    Trials? suite;
    int intermission;
    bool fast;
    string report = "";
    readonly record struct Frame(Flight Plane, CoastJudge? Course);
    readonly List<Frame> history = new();
    readonly List<Frame[]> clips = new();
    Frame Snapshot() => new(live.Copy(), coast?.Copy());
    int replay = -1, view, tick;
    bool paused, pausedBeforeReplay, slow, help, capturing;
    bool CanConfigure => !live.End && !live.WindFinished && coast?.Termination == null && replay < 0 && !paused && !help;
    Flight Current => replay < 0 ? live : history[replay].Plane;
    CoastJudge? CurrentCourse => replay < 0 ? coast : history[replay].Course;
    bool FullHistory => coast != null || live.Weather != null || brainHistory;
    int ReplayHz => FullHistory ? 120 : 60;
    static V Vec(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    static bool Pressed(Key key) => Input.IsPhysicalKeyPressed(key) || Input.IsKeyPressed(key);
    static float Pair(Key a, Key b) => (Pressed(a) ? 1 : 0) - (Pressed(b) ? 1 : 0);

    public override void _Ready()
    {
        physics = new Dynamics(ProjectSettings.GlobalizePath("res://"));
        hud.SwitchEngine = SwitchEngine;
        AddChild(engine); AddChild(jet); AddChild(carrier); AddChild(camera); AddChild(hud);
        var models = new Models();
        airfield = models.World(this, carrier);
        (gear, hook) = models.Plane(jet);
        hud.SelectBrainGain = SelectBrainGain;
        hud.Selected = Reset;
        hud.SelectWind = () => StartWind();
        hud.SelectTraffic = () => StartWind(Approach.Crossing);
        hud.SelectMulti = () => StartWind(Approach.Multi);
        hud.SelectCourse = StartCoast;
        hud.NextSeed = NextSeed;
        hud.CourseAction = CourseAction;
        hud.Toggle = Toggle;
        hud.RunTests = StartTrials;
        hud.Review = Review;
        capturing = OS.GetCmdlineUserArgs().Contains("--capture");
        Reset(Lesson.Runway);
        var args = OS.GetCmdlineUserArgs();
        bool coastMatrix = args.Contains("--coast-game-check", StringComparer.OrdinalIgnoreCase);
        bool coastCapture = args.Contains("--coast-capture");
        if (args.Contains("--coast-game") || args.Contains("--coast-smoke", StringComparer.OrdinalIgnoreCase) || coastMatrix || coastCapture)
        {
            LaunchCoast(!args.Contains("--coast-game"), coastMatrix, coastCapture);
            return;
        }
        if (args.Contains("--chrono")) SwitchEngine(Solver.Chrono);
        if (args.Contains("--compare")) SwitchEngine(Solver.Compare);
        if (args.Contains("--ai") && !fault) Toggle();
        if (args.Contains("--endurance"))
        {
            Endurance(args.Contains("chrono", StringComparer.OrdinalIgnoreCase), args.Contains("--short"));
            return;
        }
        smoothBrain = args.Contains("--b2") || args.Contains("--b2-smoke") || args.Contains("--b2-capture");
        freeBrain = args.Contains("--free") || args.Contains("--free-smoke") || args.Contains("--free-capture");
        trainedBrain = !freeBrain && (smoothBrain || args.Contains("--b1") || args.Contains("--b1-smoke") || args.Contains("--b1-capture"));
        fullBrain = freeBrain || trainedBrain || args.Contains("--full") || args.Contains("--full-smoke") || args.Contains("--full-capture");
        if (args.Contains("--b2-capture") || args.Contains("--b1-capture") || args.Contains("--free-capture") || args.Contains("--full-capture")) { BrainSmoke(true); return; }
        if (args.Contains("--b2-smoke") || args.Contains("--b1-smoke") || args.Contains("--mock-smoke") || args.Contains("--full-smoke") || args.Contains("--free-smoke"))
        {
            BrainSmoke();
            return;
        }
        if (args.Contains("--mock") || fullBrain) StartBrain();
        if (!capturing && !args.Contains("--smoke")) StartSound();
        if (fault && (capturing || args.Contains("--smoke"))) GetTree().Quit(1);
        else if (capturing) Capture();
        else if (OS.GetCmdlineUserArgs().Contains("--smoke")) Smoke();
    }
    public override void _ExitTree()
    {
        CollectCoastPilots(exit: true);
        experiment?.Dispose();
        physics?.Dispose();
    }
    void BridgeError(Exception error)
    {
        GD.PushError(error.ToString());
        physics.Dispose();
        paused = fault = true;
        suite = null; intermission = 0;
        hud.SolverMessage = "Chrono 连接失败 · F3 重试 / F2 原生";
    }
    void SwitchEngine(Solver mode)
    {
        if (coastRun != null) return;
        if (help || replay >= 0 || suite != null || (!fault && physics.Mode == mode)) return;
        try
        {
            physics.Select(mode);
            physics.Bind(live);
            fault = false;
            hud.SolverMessage = "";
            if (history.Count > 0) history[^1] = Snapshot();
            GetWindow().Title = $"FlightLab | {mode}";
        }
        catch (Exception ex) { BridgeError(ex); }
    }
    void StartSound()
    {
        // One seamless second of low rumble, turbine harmonics and filtered air noise.
        const int rate = 24000;
        var bytes = new byte[2 * rate];
        var rng = new Random(311);
        float noise = 0;
        for (int i = 0; i < rate; i++)
        {
            float phase = Tau * i / rate;
            noise = .91f * noise + .09f * (2 * rng.NextSingle() - 1);
            float signal = .15f * Sin(64 * phase) + .045f * Sin(152 * phase) + .018f * Sin(789 * phase) + noise;
            short pcm = (short)(Math.Clamp(signal, -1, 1) * 28000);
            bytes[i * 2] = (byte)pcm; bytes[i * 2 + 1] = (byte)(pcm >> 8);
        }
        engine.Stream = new AudioStreamWav
        {
            Data = bytes,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = rate,
            LoopMode = AudioStreamWav.LoopModeEnum.Forward,
            LoopEnd = rate
        };
        engine.VolumeDb = -40;
        engine.Play();
    }
    void Reset(Lesson mode)
    {
        if (fault) return;
        suite = null;
        clips.Clear();
        LoadFlight(new Flight(mode));
    }
    void StartCoast(string caseId)
    {
        if (fault) return;
        CoastJudge judge;
        try
        {
            coastConfig ??= CoastConfig.Load(ProjectSettings.GlobalizePath("res://"));
            int seed = coastConfig.Variants[variant].Seed;
            coastConfig.Preflight(caseId, seed);
            judge = new CoastJudge(coastConfig, caseId, seed);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            GD.PushError(error.Message);
            hud.SolverMessage = "海岸配置读取失败，请检查 coast-v1";
            return;
        }
        suite = null;
        clips.Clear();
        if (coastDemo) StartCoastPilot(judge);
        else LoadFlight(Flight.Level(), course: judge);
    }
    void StartWind(Approach mode = Approach.Wind)
    {
        if (fault) return;
        var root = ProjectSettings.GlobalizePath("res://");
        try
        {
            windConfig ??= WindConfig.Load(root);
            if (windIndex < 0) windIndex = windConfig.PreviewIndex;
            if (mode != Approach.Wind) trafficProfiles ??= ApproachTraffic.Load(root, windConfig);
            if (mode == Approach.Multi) multiProfiles ??= MultiTraffic.Load(root, trafficProfiles!);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushError(error.Message);
            hud.SolverMessage = "进近配置读取失败，请检查 " +
                (windConfig == null ? WindConfig.FileName : trafficProfiles == null ? ApproachTraffic.FileName : MultiTraffic.FileName);
            return;
        }
        suite = null;
        clips.Clear();
        var profile = mode switch
        {
            Approach.Multi => multiProfiles![multiIndex],
            Approach.Crossing => trafficProfiles![trafficIndex],
            _ => windConfig.Profiles[windIndex]
        };
        LoadFlight(profile.Start());
    }
    string SaveWindReport()
    {
        if (windReport == "")
            windReport = WindReport.Save(ProjectSettings.GlobalizePath("res://reports"),
                [history.Select(frame => frame.Plane).ToArray()]);
        return windReport;
    }
    void OpenReport()
    {
        string path = report;
        if (live.Weather != null)
        {
            if (replay >= 0 || !live.WindFinished) return;
            try
            {
                path = SaveWindReport();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                GD.PushError(e.Message);
                hud.SolverMessage = "风况报告写入失败，请检查 reports 目录";
                return;
            }
        }
        if (path != "") OS.ShellOpen(new Uri(path).AbsoluteUri);
    }
    void NextSeed()
    {
        if (help || replay >= 0 || fault || capturing) return;
        if (live.Weather != null)
        {
            if (CurrentApproach == Approach.Multi) multiIndex = (multiIndex + 1) % multiProfiles!.Count;
            else if (CurrentApproach == Approach.Crossing) trafficIndex = (trafficIndex + 1) % trafficProfiles!.Count;
            else windIndex = (windIndex + 1) % windConfig!.Profiles.Count;
            StartWind(CurrentApproach);
            return;
        }
        if (coast == null) return;
        variant = (variant + 1) % coast.Config.Variants.Count;
        StartCoast(coast.CaseId);
    }
    void CourseAction()
    {
        if (!FullHistory || help || replay >= 0 || fault || capturing || coastFault) return;
        if (live.WindFinished) StartWind(CurrentApproach);
        else if (coast?.Termination != null) StartCoast(coast.CaseId);
        else paused = !paused;
    }
    void NextTrial()
    {
        try { LoadFlight(suite!.Next(physics), true); }
        catch (Exception ex) { BridgeError(ex); }
    }
    void LoadFlight(Flight fresh, bool bound = false, CoastJudge? course = null)
    {
        StopCoastPilot("Reset");
        coastFault = false;
        coastStatus = coastLabel = "";
        brainHistory = false;
        hud.BrainHistory = false;
        hud.ClearBrain();
        zeroFlight = null;
        brainClock.Reset();
        live = fresh;
        windReport = "";
        if (socks == null && live.Weather != null)
        {
            socks = new Models().WindSocks(sleeves);
            airfield.AddChild(socks);
        }
        if (socks != null) socks.Visible = live.Weather != null;
        if (commuter == null && live.Weather?.Traffic != null)
        {
            commuter = new Models().Commuter();
            airfield.AddChild(commuter);
        }
        if (commuter != null) commuter.Visible = live.Weather?.Traffic != null;
        int count = live.Weather?.Profile.Traffic?.Turns?.Count ?? 0;
        while (turning.Count < count)
        {
            var node = new Models().Commuter(true);
            turning.Add(node);
            airfield.AddChild(node);
        }
        for (int i = 0; i < turning.Count; i++) turning[i].Visible = i < count;
        coast = course;
        airfield.Visible = carrier.Visible = coast == null;
        if (shore == null && coast != null)
        {
            shore = new Models().Shore();
            AddChild(shore);
        }
        if (shore != null) shore.Visible = coast != null;
        if (coastWorld != null)
        {
            coastWorld.Visible = false;
            coastWorld.QueueFree();
        }
        moving.Clear();
        coastWorld = coast == null ? null : new Models().Coast(coast, moving);
        if (coastWorld != null) AddChild(coastWorld);
        hud.SolverMessage = "";
        replay = -1; tick = sample = 0;
        paused = FullHistory; help = false; view = live.Mode == Lesson.Cobra ? 1 : 0;
        fast = suite != null && live.Mode != Lesson.Cobra;
        slow = live.Mode == Lesson.Cobra && suite == null;
        intermission = 0;
        try { if (!bound) physics.Bind(live); }
        catch (Exception ex)
        {
            coast?.SolverFault(binding: true);
            BridgeError(ex);
        }
        history.Clear(); history.Add(Snapshot());
    }
    void StartTrials()
    {
        if (help || capturing || fault || coastRun != null) return;
        if (suite is { Finished: false })
        {
            TakeControl(); return;
        }
        suite = new Trials();
        clips.Clear();
        report = "";
        NextTrial();
    }
    void TakeControl()
    {
        if (coastDemo && coast != null && (coastRun != null || replay >= 0)) ReleaseCoastPilot();
        if (experiment != null)
        {
            experiment.Dispose();
            experiment = null;
            hud.BrainStage = null;
            hud.SolverMessage = "";
        }
        clips.Clear();
        suite = null; intermission = 0; fast = false; slow = false;
        if (live.Auto.Active) live.Suspended = live.Auto;
        live.Auto = default;
    }
    void Review(int index)
    {
        if (suite?.Finished != true || index < 0 || index >= clips.Count || capturing) return;
        history.Clear();
        history.AddRange(clips[index]);
        replay = 0; tick = 0; paused = help = slow = false;
        fast = history[0].Plane.Mode == Lesson.Runway;
        view = history[0].Plane.Mode == Lesson.Cobra ? 1 : 0;
    }
    void Toggle()
    {
        if (help || replay >= 0 || capturing || fault || coast != null) return;
        if (live.WindFinished) { StartWind(CurrentApproach); return; }
        if (live.End || suite?.Finished == true)
        {
            Reset(live.Mode);
            live.Auto = Pilot.Engage(live);
        }
        else if (live.Auto.Phase != Leg.Off || suite != null) TakeControl();
        else live.Auto = Pilot.Engage(live);
    }
    void CompleteTrial()
    {
        if (suite == null) return;
        clips.Add(history.ToArray());
        if (!suite.Finished) { intermission = 150; return; }
        try
        {
            report = suite.Save(ProjectSettings.GlobalizePath("res://reports"));
            GD.Print(report);
        }
        catch (Exception e)
        {
            GD.PushError(e.Message);
            report = "";
        }
    }
    void ReviewClosest()
    {
        if (live.Weather?.Traffic is not { } traffic || !live.WindFinished) return;
        int index = traffic.Closest.Tick - history[0].Plane.Weather!.Tick;
        if (index < 0) { hud.SolverMessage = "最近交会已超出回放范围"; return; }
        if (replay < 0) pausedBeforeReplay = paused;
        replay = index; paused = true; help = false;
    }
    public override void _Input(InputEvent ev)
    {
        if (capturing || ev is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (fault && key.PhysicalKeycode is not (Key.F2 or Key.F3 or Key.F4)) return;
        if (experiment != null && HandleBrainKey(key.PhysicalKeycode)) return;
        if (CoastKey(key.PhysicalKeycode)) return;
        switch (key.PhysicalKeycode)
        {
            case Key.F2: SwitchEngine(Solver.Native); break;
            case Key.F3: SwitchEngine(Solver.Chrono); break;
            case Key.F4: SwitchEngine(Solver.Compare); break;
            case Key.Key1: Reset(Lesson.Runway); break;
            case Key.Key2: Reset(Lesson.Approach); break;
            case Key.Key3: Reset(Lesson.Deck); break;
            case Key.Key4: Reset(Lesson.Cobra); break;
            case Key.Key5: StartCoast("S1"); break;
            case Key.Key6: StartCoast("S2"); break;
            case Key.Key7: StartCoast("S3"); break;
            case Key.Key8: StartCoast("S4"); break;
            case Key.Key9: StartCoast("S5"); break;
            case Key.Key0: StartWind(); break;
            case Key.J: StartWind(Approach.Crossing); break;
            case Key.U: StartWind(Approach.Multi); break;
            case Key.N: NextSeed(); break;
            case Key.R:
                if (live.Weather != null) StartWind(CurrentApproach);
                else if (coast != null) StartCoast(coast.CaseId);
                else Reset(live.Mode);
                break;
            case Key.C: view = (view + 1) % 3; break;
            case Key.M: muted = !muted; break;
            case Key.F: Toggle(); break;
            case Key.F6: StartTrials(); break;
            case Key.O: OpenReport(); break;
            case Key.G: if (CanConfigure && !live.Ground) { TakeControl(); live.Gear = !live.Gear; } break;
            case Key.H: if (CanConfigure && !live.HookFault && !live.Captured) { TakeControl(); live.Hook = !live.Hook; } break;
            case Key.Tab: help = !help; break;
            case Key.Escape:
                if (help) help = false;
                else if (coastFault && replay < 0) break;
                else if (replay >= 0 || (coast?.Termination == null && !live.WindFinished)) paused = !paused;
                break;
            case Key.T: fast = false; slow = !slow; break;
            case Key.V: slow = false; fast = !fast; break;
            case Key.K: ReviewClosest(); break;
            case Key.P:
                if (coast?.Tick == 0 || live.Weather?.Tick == 0) break;
                if (replay < 0) pausedBeforeReplay = paused;
                replay = replay < 0 ? Math.Max(0, history.Count - 10 * ReplayHz - 1) : -1;
                if (replay < 0 && suite?.Finished == true) { view = 1; fast = slow = false; }
                paused = replay < 0 && FullHistory && pausedBeforeReplay;
                help = false; break;
            case Key.Left:
            case Key.Right:
                if (coast?.Tick == 0 || live.Weather?.Tick == 0) break;
                if (replay < 0)
                {
                    pausedBeforeReplay = paused;
                    replay = history.Count - 1;
                }
                replay = Math.Clamp(replay + (key.PhysicalKeycode == Key.Left ? -1 : 1) * (key.ShiftPressed ? ReplayHz : 1), 0, history.Count - 1);
                paused = true; break;
            case Key.Enter:
                if (replay >= 0)
                {
                    live = Current.Copy();
                    coast = CurrentCourse?.Copy();
                    windReport = "";
                    if (!live.WindFinished) TakeControl();
                    history.RemoveRange(replay + 1, history.Count - replay - 1);
                    replay = -1; paused = false;
                    try
                    {
                        physics.Select(live.Engine);
                        physics.Bind(live, true);
                    }
                    catch (Exception ex) { BridgeError(ex); }
                }
                else CourseAction();
                break;
        }
    }
    void StepFlight(Controls controls)
    {
        CoastPoint? referenceStart = live.Reference is { End: false } other ? CoastPoint.FromPosition(other.Pos) : null;
        physics.Step(live, controls);
        coast?.Observe(live, referenceStart: referenceStart);
    }
    public override void _PhysicsProcess(double delta)
    {
        if (capturing || paused || help || fault) return;
        if (replay >= 0)
        {
            if (++tick % (120 / ReplayHz * (slow ? 4 : 1)) == 0)
                replay = Math.Min(history.Count - 1, replay + (fast ? 4 : 1));
            if (replay == history.Count - 1) paused = true;
            return;
        }
        if (intermission > 0)
        {
            if (--intermission == 0 && suite != null) NextTrial();
            return;
        }
        if (coastFault) return;
        if (experiment?.Stage == ExperimentStage.Closing) { PollBrain(); return; }
        if (live.End || live.WindFinished || coast?.Termination != null || suite?.Finished == true) return;
        var controls = new Controls(Pair(Key.S, Key.W), Pair(Key.D, Key.A),
            Pair(Key.E, Key.Q), Pair(Key.Shift, Key.Ctrl), Pressed(Key.Space));
        if (coastRun != null)
        {
            if (controls == default) { PollCoastPilot(); return; }
            ReleaseCoastPilot();
        }
        if (experiment != null)
        {
            if (controls == default) { PollBrain(); return; }
            ReleaseBrain();
        }
        if (live.Auto.Phase != Leg.Off && controls != default) TakeControl();
        if (live.Auto.Done) return;
        // Skip whole ticks in slow motion to keep the integrator step fixed.
        if (slow && ++tick % 4 != 0) return;
        for (int i = 0; i < (fast ? 4 : 1); i++)
        {
            try { StepFlight(controls); }
            catch (Exception ex)
            {
                live = history[^1].Plane.Copy();
                coast?.SolverFault();
                BridgeError(ex); return;
            }
            if (FullHistory || ++sample % 2 == 0 || live.End || live.Auto.Done)
            {
                history.Add(Snapshot());
                if (history.Count > 18000) history.RemoveRange(0, 600);
            }
            if (suite?.Observe(live) == true) CompleteTrial();
            if (live.End || live.WindFinished || coast?.Termination != null || live.Auto.Done) break;
        }
    }
    int sample;
    public override void _Process(double delta)
    {
        if (coastDemo) UpdateCoastPilot();
        var f = Current;
        if (fullBrain && experiment != null)
        {
            if (paused || help || replay >= 0 || experiment.Finished) brainClock.Stop();
            else if (experiment.Stage != ExperimentStage.Loading) brainClock.Start();
        }
        if (f.Weather != null)
            foreach (var sleeve in sleeves) sleeve.Rotation = new(0, 0, Atan2(f.Wind.X, 2.5f));
        if (f.Weather is { Traffic: { } traffic, Profile.Traffic: { } path })
        {
            commuter!.Position = new((float)traffic.X, (float)path.HeightM, (float)path.ZM);
            commuter.Rotation = new(0, -Sign((float)path.SpeedXMps) * PI / 2, 0);
            commuter.Scale = V.One * (float)(path.TrafficRadiusM / 12);
            if (traffic.Group is { } group)
                for (int i = 1; i < group.Aircraft.Count; i++)
                {
                    var node = turning[i - 1];
                    var p = group.Aircraft[i].Pose;
                    node.Position = new((float)p.X, (float)p.Height, (float)p.Z);
                    node.Rotation = new(0, Atan2(-(float)p.Vx, -(float)p.Vz), -(float)p.Bank);
                    node.Scale = commuter.Scale;
                }
        }
        if (CurrentCourse is { } course)
        {
            foreach (var body in course.Geometry.Solids)
            {
                if (!moving.TryGetValue(body.Id, out var node)) continue;
                node.Position = new((float)body.Center.X, (float)body.Center.H, -(float)body.Center.S);
                if (body.Kind == CoastKind.Traffic)
                    node.Rotation = new(0, Atan2(-(float)body.Velocity.X, (float)body.Velocity.S), 0);
            }
        }
        if (engine.Stream != null)
        {
            engine.VolumeDb = muted || help || paused || f.End || f.Auto.Done || f.WindFinished || CurrentCourse?.Termination != null
                ? -80 : -27 + 10 * f.Power + Min(f.Speed / 18, 6);
            engine.PitchScale = .78f + .65f * f.Power + Min(.35f, f.Speed * .002f);
        }
        jet.Position = Vec(f.Pos);
        jet.Quaternion = new(f.Att.X, f.Att.Y, f.Att.Z, f.Att.W);
        gear.Visible = f.Gear; hook.Visible = f.Hook;
        for (int i = 0; i < 3; i++)
            gear.GetChild<Node3D>(i).Position = V.Up * (f.Engine == Solver.Native ? 0 : Vec(f.Travel)[i]);
        carrier.Position = Vec(f.Ship.Center);
        carrier.Rotation = new(f.Ship.Pitch, 0, 0);
        var dir = Vec(f.Nose); dir.Y = 0;
        if ((f.Mode == Lesson.Cobra && f.Auto.Phase != Leg.Off) || dir.Length() < .01f) dir = V.Forward;
        dir = dir.Normalized();
        var up = V.Up;
        var center = jet.Position;
        hud.PassView = 0;
        jet.Visible = view != 2;
        if (view == 1)
        {
            camera.Position = center + dir.Cross(up) * 30 + up * 1.3f;
            camera.LookAt(center);
        }
        else if (view == 2)
        {
            camera.Position = center + Vec(f.Up) * 1.4f;
            camera.LookAt(camera.Position + Vec(f.Nose), Vec(f.Up));
        }
        else if (CurrentCourse is { Termination.Reason: nameof(CoastViolation.Contact) } stopped)
        {
            var obstacle = stopped.Geometry.Solids.Single(o => o.Id == stopped.Nearest?.ObjectId);
            if (obstacle.Kind == CoastKind.Solid)
            {
                camera.Position = center + new V(20, 198, 255);
                camera.LookAt(center + V.Forward * 42);
            }
            else
            {
                var other = new V((float)obstacle.Center.X, (float)obstacle.Center.H, -(float)obstacle.Center.S);
                var midpoint = (center + other) / 2;
                camera.Position = midpoint + new V(-36, 32, 63);
                camera.LookAt(midpoint);
            }
        }
        else
        {
            var climb = f.Mode == Lesson.Cobra ? 0 : Math.Clamp(f.Vel.Y / Max(1, f.Speed), -.24f, .45f);
            float pullback = f.Weather == null ? 0 : Max(0, climb) * 25;
            camera.Position = center - dir * (25 + pullback) + up * Max(1, 7 - climb * 23);
            var target = center + dir * 12 + up * (.7f + climb * 12 - pullback * .32f);
            if (f.Weather?.Traffic != null && (f.Auto.Active || f.WindFinished || replay >= 0))
            {
                // Widen the chase shot for the pass, using only the selected frame.
                var other = commuter!.Position;
                float distance = center.DistanceTo(other);
                var midpoint = (center + other) / 2;
                if (f.Weather.Traffic.Group is { } group)
                {
                    var box = new Aabb(center, V.Zero).Expand(other);
                    for (int i = 1; i < group.Aircraft.Count; i++) box = box.Expand(turning[i - 1].Position);
                    midpoint = box.GetCenter();
                    distance = box.Size.Length();
                }
                float blend = 1 - Mathf.SmoothStep(120, 320, distance);
                hud.PassView = blend;
                var eye = midpoint + new V(-1.05f, 1.36f, 1.32f) * Max(45, distance);
                camera.Position = camera.Position.Lerp(eye, blend);
                target = target.Lerp(midpoint - up * (.055f * distance), blend);
            }
            camera.LookAt(target);
        }
        hud.Display(f, camera, view, paused, slow, help, replay, history.Count, fast, suite, report != "", CurrentCourse);
    }

    async void Smoke()
    {
        void Send(Key k, bool down = true)
        {
            Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Pressed = down });
            Input.FlushBufferedEvents();
        }
        void Tap(Key k) { Send(k); Send(k, false); }
        void Click(float x, float y)
        {
            _Process(0);
            hud._Input(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new(x, y) });
        }
        void Require(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            GD.Print("PASS ", name);
        }
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (physics.Mode == Solver.Compare)
            {
                for (int i = 0; i < 120; i++) _PhysicsProcess(Flight.StepTime);
                Require(live.Contacts == 3 && live.Travel.Y > .03f && live.Reference?.Pos.Y == Flight.Wheel, "Chrono suspension and native baseline");
                Tap(Key.F2);
                Require(live.Engine == Solver.Native && live.Reference == null, "switch to native");
                Tap(Key.F3);
                Require(live.Engine == Solver.Chrono && !fault, "switch to Chrono");
                for (int i = 0; i < 120; i++) _PhysicsProcess(Flight.StepTime);
                var previous = live.Pos;
                Tap(Key.F4);
                Require(live.Reference?.Pos == previous && live.Pos == previous, "shared state on live switch");
                Tap(Key.R);
            }
            Send(Key.Shift);
            for (int i = 0; i < 30; i++) _PhysicsProcess(Flight.StepTime);
            Send(Key.Shift, false);
            Require(live.Throttle > .08f, "throttle input");
            Tap(Key.Key2);
            Require(live.Mode == Lesson.Approach, "lesson selection");
            Tap(Key.G); Require(!live.Gear, "gear switch"); Tap(Key.G);
            Tap(Key.Escape); float t = live.Time;
            _PhysicsProcess(Flight.StepTime);
            Require(paused && live.Time == t, "pause");
            Tap(Key.Escape);
            for (int i = 0; i < 360; i++) _PhysicsProcess(Flight.StepTime);
            Tap(Key.P); Require(replay == 0 && Current.Time < live.Time, "replay");
            Tap(Key.Right); Tap(Key.Enter);
            Require(replay < 0 && live.Time < .1f && history.Count == 2, "resume from frame");
            Tap(Key.Key3); Tap(Key.H); Require(!live.Hook, "deck hook");
            Tap(Key.Key4); Require(slow && view == 1, "slow side view");
            Tap(Key.R); Require(live.Time == 0 && history.Count == 1, "reset");
            Tap(Key.Key1); Tap(Key.F); Tap(Key.V);
            for (int i = 0; i < 1200; i++) _PhysicsProcess(Flight.StepTime);
            Require(fast && live.Auto.Phase == Leg.TurnOut && live.Takeoff, "automated turn at 4x");
            Tap(Key.P); Tap(Key.Enter);
            Require(!live.Auto.Active && !fast && live.Time < 31, "manual takeover from AI replay");
            if (physics.Mode == Solver.Compare)
            {
                var pos = live.Pos;
                _PhysicsProcess(Flight.StepTime);
                Require(!fault && (live.Pos - pos).Length() is > .4f and < 1 && live.Reference?.Input == live.Input, "restore worker after replay");
            }
            Tap(Key.Key2); Tap(Key.F);
            Send(Key.A); _PhysicsProcess(Flight.StepTime); Send(Key.A, false);
            Require(!live.Auto.Active && live.RollRate < 0, "pilot override");
            Tap(Key.F6); Tap(Key.Escape); _PhysicsProcess(Flight.StepTime);
            Require(suite != null && live.Time == 0, "pause test plan");
            if (physics.Mode == Solver.Compare)
            {
                Tap(Key.F2);
                Require(physics.Mode == Solver.Compare, "trial mode lock");
            }
            Tap(Key.Escape); Tap(Key.F6);
            Require(suite == null && !live.Auto.Active, "cancel test plan");
            Tap(Key.F6);
            for (int i = 0; i < 12000 && suite?.Finished == false; i++) _PhysicsProcess(Flight.StepTime);
            Require(suite?.Passed == Trial.Plan.Length && System.IO.File.Exists(report), "trial series with report");
            Review(0);
            Require(replay == 0 && history[^1].Plane.Landed && history[^1].Plane.Time > 170 && clips.Count == 5, "full circuit replay");
            Tap(Key.P); Review(3);
            Require(Current.HookFault && history[^1].Plane.GoAround, "inspect fault case");
            Tap(Key.Enter);
            Require(!live.Auto.Active && suite == null && live.HookFault && !fast, "branch from test clip");
            Tap(Key.Key5);
            _PhysicsProcess(Flight.StepTime);
            Require(paused && coast is { CaseId: "S1", Tick: 0, Seed: 52001 } && !live.Auto.Active &&
                coast.Geometry.NextGates is [{ Id: "A" }] && coastWorld != null, "S1 paused preview");
            Require(!airfield.Visible && shore!.Visible && !carrier.Visible, "coast terrain replaces airfield");
            Tap(Key.Enter); Tap(Key.V);
            for (int i = 0; i < 1100; i++) _PhysicsProcess(Flight.StepTime);
            Require(coast is { Passed: true, StableTicks: 360 } && coast.Geometry.Crossings.Count == 3 &&
                history.Count == coast.Tick + 1, "S1 stable finish and committed history at 4x");
            Tap(Key.Key6); Tap(Key.N);
            Require(paused && coast is { CaseId: "S2", Seed: 52002, Tick: 0 } &&
                coast.Geometry.Stages[1] is [{ Id: "R" }, { Id: "L" }], "S2 mirrored physical gate order");
            float width = GetViewport().GetVisibleRect().Size.X;
            Click(width - 90, 128);
            Require(coast?.Seed == 52003 && paused, "coast seed button");
            Click(width / 2 - 43, 50);
            Require(coast?.CaseId == "S1", "coast lesson button");
            Click(width / 2 + 43, 50);
            Click(width - 240, 128);
            Require(coast?.CaseId == "S2" && !paused, "S2 start button");
            for (int i = 0; i < 900; i++) _PhysicsProcess(Flight.StepTime);
            Tap(Key.Escape);
            _PhysicsProcess(Flight.StepTime);
            Require(coast is { Tick: 900 } && coast.Geometry.NextGates.Count == 2 &&
                history[0].Course?.Geometry.Crossings.Count == 0, "S2 pause and isolated route snapshots");
            Tap(Key.Left);
            Require(CurrentCourse?.Tick == 899 && coast?.Tick == 900, "S2 step back one physics tick");
            Tap(Key.P);
            _PhysicsProcess(Flight.StepTime);
            Require(replay < 0 && paused && coast?.Tick == 900, "S2 exit replay preserves pause");
            Tap(Key.Escape);
            for (int i = 0; i < 1200; i++) _PhysicsProcess(Flight.StepTime);
            var contact = coast!.Termination;
            var first = coast.FirstViolation;
            Require(contact?.Reason == "Contact" && first?.Reason == "InsufficientClearance" &&
                first.Tick < contact.Tick && coast.FirstViolationPoint is { S: > 1644 and < 1645 } &&
                coast.Tick == contact.Tick, "S2 first violation point survives contact");
            Tap(Key.G); Tap(Key.H);
            Require(live.Gear == history[^1].Plane.Gear && live.Hook == history[^1].Plane.Hook,
                "S2 contact freezes aircraft configuration");
            Tap(Key.P);
            Require(CurrentCourse?.FirstViolationPoint == null && CurrentCourse?.Tick == coast.Tick - 1200,
                "S2 rewind hides future violation");
            Tap(Key.Enter);
            for (int i = 0; i < 1300; i++) _PhysicsProcess(Flight.StepTime);
            Require(!fault && coast?.FirstViolation == first && coast?.Termination == contact &&
                history.Count == contact!.Tick + 1, "S2 resumed branch reproduces events");
            Tap(Key.R);
            Require(paused && coast is { Seed: 52003, Tick: 0, FirstViolationPoint: null } &&
                history.Count == 1, "coast retry preserves seed and resets events");
            // Three rudder pulses through the same input path as manual flight.
            void FlyUntil(int targetTick, Key? rudder = null)
            {
                if (rudder.HasValue) Send(rudder.Value);
                for (int i = coast!.Tick; i < targetTick && coast.Termination == null; i++)
                    _PhysicsProcess(Flight.StepTime);
                if (rudder.HasValue) Send(rudder.Value, false);
            }
            Tap(Key.Enter);
            const int pulse = 43;
            int hz = coast!.Config.PhysicsHz;
            FlyUntil(5 * hz);
            FlyUntil(5 * hz + pulse, Key.Q);
            FlyUntil(15 * hz);
            FlyUntil(15 * hz + 2 * pulse, Key.E);
            FlyUntil(25 * hz);
            FlyUntil(25 * hz + pulse, Key.Q);
            FlyUntil(coast.Config.MaxTicks);
            Require(coast!.Passed && coast.Geometry.Crossings.Select(c => c.GateId).SequenceEqual(["A", "L", "C"]) &&
                coast.Geometry.Closest?.Metres >= coast.Config.RequiredClearance,
                $"S2 rudder inputs A L C (min {coast.Geometry.Closest?.Metres:F1} m, end {coast.Termination?.Reason})");
            Tap(Key.Key7);
            _Process(0);
            Require(paused && coast is { CaseId: "S3", Seed: 52003 } && moving.Count == 1 &&
                moving["commuter"].Position == new V(-920, 600, -1800), "S3 shifted traffic preview");
            Tap(Key.N);
            Tap(Key.Enter);
            FlyUntil(2160);
            Tap(Key.Escape);
            _PhysicsProcess(Flight.StepTime); _Process(0);
            Require(coast is { Tick: 2160, Seed: 52004 } && moving["commuter"].Position.X == -160 &&
                (moving["commuter"].Basis * V.Forward).X < -.99f, "S3 mirrored heading and frozen traffic");
            Tap(Key.P);
            _Process(0);
            Require(CurrentCourse?.Tick == 960 && moving["commuter"].Position.X == 440 &&
                coast!.Geometry.Solids[0].Center.X == -160, "S3 rewind positions the model from its snapshot");
            Tap(Key.Enter);
            FlyUntil(2160);
            _Process(0);
            Require(coast!.Tick == 2160 && moving["commuter"].Position.X == -160,
                "S3 replay branch reaches the same crossing tick");
            Tap(Key.N); Tap(Key.Key8);
            _Process(0);
            Require(coast is { CaseId: "S4", Seed: 52001 } && moving.Count == 1 &&
                moving["balloon"].Position == new V(-168, 600, -1700), "S4 replaces commuter with balloon");
            void TurnIntoTraffic(Key outward, Key inward)
            {
                Tap(Key.Enter);
                FlyUntil(5 * hz);
                FlyUntil(5 * hz + pulse, outward);
                FlyUntil(15 * hz);
                FlyUntil(15 * hz + 2 * pulse, inward);
                FlyUntil(20 * hz);
            }
            TurnIntoTraffic(Key.Q, Key.E);
            Require(coast is { FirstViolationObjectId: "balloon", Termination.Reason: "Contact" } &&
                coast.Geometry.Closest?.ObjectId == "balloon", "S4 drifting balloon contact");
            Click(width / 2 + 301, 50);
            Require(coast is { CaseId: "S5", Tick: 0 } && moving.Count == 1 && coast.Geometry.Solids.Count == 2,
                "S5 mixed course button");
            TurnIntoTraffic(Key.E, Key.Q);
            Require(coast is { FirstViolationObjectId: "commuter", Termination.Reason: "Contact" } &&
                coast.Geometry.Crossings is [{ GateId: "A" }, { GateId: "R" }], "S5 traffic contact after side gate");
            var stopped = coast!.Copy();
            foreach (int steps in new[] { 4, 2 * hz })
            {
                for (int i = 0; i < steps; i++) Tap(Key.Left);
                Tap(Key.Enter);
                FlyUntil(20 * hz);
                Require(coast!.Termination == stopped.Termination && coast.FirstViolation == stopped.FirstViolation &&
                    coast.FirstViolationPoint == stopped.FirstViolationPoint &&
                    coast.Geometry.Solids.SequenceEqual(stopped.Geometry.Solids) &&
                    coast.Geometry.Crossings.SequenceEqual(stopped.Geometry.Crossings) &&
                    coast.Geometry.ClosestTick == stopped.Geometry.ClosestTick && coast.Nearest == stopped.Nearest,
                    $"S5 rewind {steps} steps restores traffic, gates, events and exact clearance");
            }
            Tap(Key.R); _Process(0);
            Require(coast is { Tick: 0, FirstViolation: null } && moving["commuter"].Position.X == -980,
                "S5 retry rewinds the traffic clock");
            Tap(Key.F6);
            Require(coast == null && coastWorld == null && moving.Count == 0 && airfield.Visible && !shore!.Visible && carrier.Visible &&
                suite != null && Trial.Plan.Length == 5,
                "F6 returns to five standard trials");
            Click(width / 2 + 387, 50);
            _PhysicsProcess(Flight.StepTime); _Process(0);
            Require(suite == null && paused && live.Weather is { Tick: 0, Profile.Seed: 53003 } &&
                live.Auto.Active && live.Wind.X == -12 && socks!.Visible, "wind preview with fixed initial state");
            Click(width - 240, 128);
            void ApproachUntil(int step)
            {
                for (int i = live.Weather!.Tick; i < step && !live.WindFinished; i++)
                    _PhysicsProcess(Flight.StepTime);
            }
            ApproachUntil(1380);
            Tap(Key.Escape);
            _PhysicsProcess(Flight.StepTime); _Process(0);
            Require(paused && live.Weather!.Tick == 1380 && live.Wind.X == -3 && sleeves[0].Rotation.Z < 0 &&
                history.Count == 1381, "pause mid-gust freezes profile and windsock");
            Tap(Key.Left);
            Require(Current.Weather?.Tick == 1379 && Current.Wind.X < -3 && live.Weather!.Tick == 1380,
                "wind rewind shows the historical sample");
            Tap(Key.P); Tap(Key.Escape);
            ApproachUntil(1440);
            _Process(0);
            Require(live.Wind.X == 6 && sleeves[0].Rotation.Z > 0 &&
                (live.Reference == null || live.Reference.Wind == live.Wind), "wind reversal reaches main and reference");
            Tap(Key.V);
            ApproachUntil(7000);
            var landing = live.Weather!;
            Require(live.Landed && landing.Touch != null && landing.Escape == null && history.Count == landing.Tick + 1,
                "variable wind landing at 4x keeps every committed step");
            string savedWind = SaveWindReport();
            Require(File.Exists(savedWind) && SaveWindReport() == savedWind &&
                File.ReadLines(Path.Combine(Path.GetDirectoryName(savedWind)!, "telemetry.csv")).Count() == history.Count + 1,
                "wind report saves every frame and reopens the same file");
            Tap(Key.P);
            Require(Current.Weather?.Tick == landing.Tick - 1200 && Current.Weather.Touch == null,
                "wind rewind hides future touchdown");
            Tap(Key.Enter);
            Require(!live.Auto.Active && live.Weather!.Touch == null && history.Count == live.Weather.Tick + 1 && windReport == "",
                "wind takeover discards the old outcome");
            Tap(Key.F);
            ApproachUntil(7000);
            Require(live.Landed && live.Weather == landing, "wind re-engagement reproduces touchdown");
            Tap(Key.R);
            Require(paused && live.Weather is { Tick: 0, Profile.Seed: 53003, Touch: null } && live.Wind.X == -12,
                "wind retry resets events and clock");
            Click(width - 90, 128);
            Tap(Key.Enter);
            ApproachUntil(1800);
            Require(live.Weather is { Profile.Seed: 53004, Escape: not null, Touch: null } &&
                live.Auto.Phase == Leg.Escape && !live.Landed, "strong reversal triggers the existing escape rule");
            Tap(Key.P); Tap(Key.Enter);
            Require(live.Weather is { Tick: 600, Escape: null } && live.Wind.X == -12, "rewind clears future escape");
            Tap(Key.F);
            ApproachUntil(7000);
            Require(live.WindFinished && live.GoAround && live.Weather!.Touch == null && live.Vel.Y > 0 &&
                live.ApproachHeight > 45, "wind branch completes climb without touchdown");
            Tap(Key.N);
            Require(paused && live.Weather is { Profile.Seed: 53001, Tick: 0 } && live.Wind == System.Numerics.Vector3.Zero,
                "wind seed wraps to calm");
            Tap(Key.Key0);
            Tap(Key.N);
            Require(live.Weather?.Profile.Seed == 53002 && live.Wind.X == 4, "fixed wind preview");
            Click(width - 90, 179);
            _Process(0);
            Require(paused && live.Weather is { Profile.Seed: 54001, Traffic.X: -720, Tick: 0 } &&
                commuter!.Visible && commuter.Position == new V(-720, 14, 1095) &&
                (commuter.Basis * V.Forward).X > .99f, "crossing preview and commuter direction");
            Tap(Key.Enter);
            ApproachUntil(1440);
            Tap(Key.Escape); _PhysicsProcess(Flight.StepTime); _Process(0);
            Require(live.Weather!.Tick == 1440 && commuter!.Position.X == 0 && live.Weather.Traffic!.FirstAlert == null,
                "paused commuter at scheduled crossing");
            Tap(Key.Escape); Tap(Key.V);
            ApproachUntil(7000);
            Require(live.Landed && live.Weather!.Traffic is { FirstLoss: null, FirstAlert: null } &&
                live.Weather.Escape == null, "early crossing landing in accelerated playback");
            Tap(Key.N);
            Require(paused && live.Weather is { Profile.Seed: 54002, Tick: 0, Traffic.X: -855 },
                "switch to later crossing");
            Tap(Key.Enter);
            ApproachUntil(1147);
            Require(live.Weather is { Traffic.Conflict: true, Traffic.FirstAlert.Tick: 1147, Escape: null },
                "traffic alert precedes automatic decision");
            Tap(Key.Left); _Process(0);
            Require(Current.Weather!.Traffic!.FirstAlert == null && commuter!.Position.X == -282 &&
                live.Weather!.Tick == 1147, "historical commuter and alert follow rewind");
            Tap(Key.Enter);
            ApproachUntil(1149);
            Require(live.Weather is { Traffic.Conflict: true, Escape: null } && !live.Auto.Active,
                "manual branch warns without automatic climb");
            Tap(Key.F);
            ApproachUntil(1150);
            Require(live.Weather!.Escape is { Tick: 1150, TrafficId: "commuter" }, "re-engage during conflict");
            Tap(Key.R);
            Require(paused && live.Weather is { Profile.Seed: 54002, Tick: 0, Escape: null, Traffic.FirstAlert: null },
                "retry clears traffic decision and closest pass");
            Tap(Key.Enter); Tap(Key.V);
            ApproachUntil(7000);
            var cleared = live.Weather!;
            Require(live.WindFinished && live.GoAround && cleared.Escape is { Tick: 1148, TrafficId: "commuter" } &&
                cleared.Traffic is { FirstLoss: null, Closest.Gap.Metres: > 15 } && cleared.Touch == null &&
                cleared.Tick > cleared.Traffic.Closest.Tick, "automatic climb observes full closest pass");
            Require(File.Exists(SaveWindReport()) && windReport.Contains(ApproachTraffic.SuiteId),
                "traffic report is independent of wind samples");
            Tap(Key.K); _Process(0);
            Require(paused && Current.Weather!.Tick == cleared.Traffic!.Closest.Tick &&
                commuter!.Position.X == (float)Current.Weather.Traffic!.X, "jump directly to closest crossing");
            Tap(Key.Left); Tap(Key.Enter); Tap(Key.F);
            ApproachUntil(7000);
            Require(live.WindFinished && live.GoAround && live.Weather == cleared && windReport == "",
                "branch before closest pass restores escape, separation and traffic clock");
            Tap(Key.N);
            Require(live.Weather is { Profile.Seed: 54001, Tick: 0 }, "traffic samples wrap separately");
            Click(width - 90, 179);
            Require(live.Weather is { Profile.Seed: 53002, Traffic: null } && !commuter!.Visible,
                "wind panel returns to prior wind seed without traffic");
            Tap(Key.J);
            Require(live.Weather?.Profile.Seed == 54001 && commuter!.Visible, "direct traffic shortcut");
            Click(width - 90, 220); _Process(0);
            Require(paused && live.Weather is { Profile.Seed: 55001, Tick: 0, Traffic.Group.Aircraft.Count: 2 } &&
                commuter!.Visible && turning.Count == 1 && turning[0].Visible, "multi preview and separate turn aircraft");
            Tap(Key.Enter); Tap(Key.V); ApproachUntil(7000);
            Require(live.Landed && live.Weather is { Avoid: null, Escape: null, Traffic.FirstAlert: null },
                "staggered traffic permits an unchanged landing");
            Tap(Key.N); Tap(Key.Enter);
            for (int i = 0; i < 1500 && live.Weather!.Avoid == null; i++) _PhysicsProcess(Flight.StepTime);
            Tap(Key.Escape); _Process(0);
            var turn = live.Weather!;
            var movingPlane = turning[0].Position;
            _PhysicsProcess(Flight.StepTime); _Process(0);
            Require(paused && turn is { Profile.Seed: 55002, Escape.TrafficId: "A", Avoid.TrafficId: "B", Avoid.TargetX: > 0 } &&
                live.Weather == turn && turning[0].Position == movingPlane && turning[0].Rotation.Z < 0,
                "pause preserves turn, bank and both conflict decisions");
            Tap(Key.Left); _Process(0);
            Require(Current.Weather!.Avoid == null && Current.Weather.Traffic!.Group!.Aircraft.All(m => m.State.Conflict) &&
                turning[0].Position != movingPlane && live.Weather == turn, "rewind to simultaneous alerts before steering");
            Tap(Key.Enter); Tap(Key.F); _PhysicsProcess(Flight.StepTime);
            Require(live.Weather == turn, "re-engage from the second alert and reproduce avoidance");
            Tap(Key.V); ApproachUntil(7000);
            var passedGroup = live.Weather!;
            Require(live.GoAround && live.WindFinished && passedGroup.Traffic!.FirstLoss == null &&
                history.Count == passedGroup.Tick + 1, "multi-aircraft climb keeps all accelerated frames");
            Require(File.Exists(Path.Combine(Path.GetDirectoryName(SaveWindReport())!, "aircraft.csv")) &&
                windReport.Contains(MultiTraffic.SuiteId), "multi-aircraft report and individual tracks");
            Tap(Key.K); _Process(0);
            var frame = Current.Weather!;
            var pose = frame.Traffic!.Group!.Aircraft[1].Pose;
            Require(paused && frame.Tick == passedGroup.Traffic!.Closest.Tick &&
                turning[0].Position == new V((float)pose.X, (float)pose.Height, (float)pose.Z) &&
                commuter!.Position.X == (float)frame.Traffic.X, "closest replay positions both traffic aircraft");
            Tap(Key.Left); Tap(Key.Enter); Tap(Key.F); ApproachUntil(7000);
            Require(live.Weather == passedGroup && windReport == "", "post-turn branch preserves per-aircraft minima");
            Tap(Key.R);
            Require(paused && live.Weather is { Profile.Seed: 55002, Tick: 0, Avoid: null, Escape: null,
                Traffic.FirstAlert: null }, "retry clears all multi-aircraft events");
            Tap(Key.N); Tap(Key.Enter); ApproachUntil(7000); _Process(0);
            Require(live.GoAround && live.Weather is { Profile.Seed: 55003, Avoid.TargetX: < 0, Traffic.FirstLoss: null } &&
                turning[0].Rotation.Z > 0, "opposite turn and left avoidance");
            Click(width - 90, 220);
            Require(live.Weather?.Profile.Seed == 54001 && !turning[0].Visible && commuter!.Visible,
                "switch back to independent single crossing");
            Tap(Key.U); Tap(Key.N);
            Require(live.Weather?.Profile.Seed == 55001 && turning[0].Visible, "multi shortcut and sample wrap");
            Tap(Key.Key5);
            Require(coast != null && live.Weather == null && live.Wind == System.Numerics.Vector3.Zero && !socks!.Visible &&
                !commuter!.Visible && !turning[0].Visible,
                "coast remains wind-free");
            Tap(Key.Key0); Tap(Key.F6);
            Require(suite != null && live.Weather == null && live.Wind == System.Numerics.Vector3.Zero && !socks!.Visible &&
                Trial.Plan.Length == 5, "wind practice leaves F6 unchanged");
            GetTree().Quit();
        }
        catch (Exception ex) { GD.PushError(ex.Message); GetTree().Quit(1); }
    }
    async void Capture()
    {
        try { await CaptureScenes(); }
        catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
    }
    async System.Threading.Tasks.Task CaptureScenes()
    {
        string folder = ProjectSettings.GlobalizePath("res://captures");
        System.IO.Directory.CreateDirectory(folder);
        async System.Threading.Tasks.Task Save(string name)
        {
            for (int i = 0; i < 6; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var image = GetViewport().GetTexture().GetImage();
            if (physics.Mode == Solver.Native) name = name.Replace("Native-", "");
            if (image.SavePng($"{folder}/{name}.png") != Error.Ok) throw new System.IO.IOException(name);
        }
        foreach (var lesson in Enum.GetValues<Lesson>())
        {
            Reset(lesson);
            int count = lesson switch { Lesson.Cobra => 355, Lesson.Deck => 1720, Lesson.Approach => 1240, _ => 0 };
            for (int i = 0; i < count; i++) physics.Step(live, default);
            await Save($"{physics.Mode}-{lesson}");
        }
        suite = new Trials();
        while (!suite.Finished)
        {
            LoadFlight(suite.Next(physics), true);
            int step = 0;
            do
            {
                physics.Step(live, default);
                if (++step == 4200 && live.Mode == Lesson.Runway) await Save($"{physics.Mode}-AI-Circuit");
                if (step == 1680 && live.Mode == Lesson.Deck && !live.HookFault) await Save($"{physics.Mode}-AI-Deck");
            } while (!suite.Observe(live));
        }
        CompleteTrial();
        await Save($"{physics.Mode}-AI-Results");
        StartCoast("S1");
        await Save($"{physics.Mode}-Coast-Preview");
        paused = false;
        while (coast!.Termination == null) StepFlight(default);
        await Save($"{physics.Mode}-Coast-Finish");
        StartCoast("S2");
        paused = false;
        while (coast!.Termination == null)
        {
            StepFlight(default);
            if (coast.Tick == 1440) await Save($"{physics.Mode}-Coast-Gates");
        }
        await Save($"{physics.Mode}-Coast-Contact");
        foreach (string id in new[] { "S3", "S4", "S5" })
        {
            StartCoast(id);
            paused = false;
            while (coast!.Tick < (id == "S5" ? 1650 : 1670)) StepFlight(default);
            await Save($"{physics.Mode}-Coast-{id}");
        }
        StartCoast("S5");
        paused = false;
        while (coast!.Termination == null)
        {
            float yaw = coast.Tick switch { >= 600 and < 643 => 1, >= 1800 and < 1886 => -1, _ => 0 };
            StepFlight(new(0, 0, yaw, 0, false));
            if (coast.Tick == 2080) await Save($"{physics.Mode}-Coast-Crossing");
        }
        await Save($"{physics.Mode}-Coast-TrafficContact");
        StartWind();
        await Save($"{physics.Mode}-Wind-Preview");
        paused = false;
        while (!live.WindFinished)
        {
            StepFlight(default);
            if (live.Weather!.Tick == 1380) await Save($"{physics.Mode}-Wind-Reversal");
            if (live.Weather.Tick == 1860) await Save($"{physics.Mode}-Wind-Final");
        }
        await Save($"{physics.Mode}-Wind-Landed");
        windIndex = (windIndex + 1) % windConfig!.Profiles.Count;
        StartWind();
        paused = false;
        while (!live.WindFinished)
        {
            StepFlight(default);
            if (live.Weather!.Tick == 1800) await Save($"{physics.Mode}-Wind-Escape");
        }
        await Save($"{physics.Mode}-Wind-Climb");
        trafficIndex = 0;
        do
        {
            StartWind(Approach.Crossing);
            if (live.Weather?.Traffic == null) throw new InvalidOperationException("Traffic preview unavailable");
            if (trafficIndex == 0) await Save($"{physics.Mode}-Traffic-Preview");
            paused = false;
            while (!live.WindFinished)
            {
                StepFlight(default);
                history.Add(Snapshot());
                var w = live.Weather!;
                if (w.Escape?.Tick == w.Tick) await Save($"{physics.Mode}-Traffic-Decision");
                if (w.Tick == w.Profile.Traffic!.CrossingTick)
                    await Save($"{physics.Mode}-Traffic-{w.Profile.Seed}");
                if (w.Tick > 7200) throw new InvalidOperationException("Traffic capture timed out");
            }
            await Save($"{physics.Mode}-Traffic-{(live.Landed ? "Landed" : "Climb")}");
            ReviewClosest();
            await Save($"{physics.Mode}-Traffic-Closest-{live.Weather!.Profile.Seed}");
        } while (++trafficIndex < trafficProfiles!.Count);
        multiIndex = 0;
        do
        {
            StartWind(Approach.Multi);
            if (live.Weather?.Traffic?.Group == null) throw new InvalidOperationException("Missing turn tracks");
            if (multiIndex == 0) await Save($"{physics.Mode}-Multi-Preview");
            paused = false;
            while (!live.WindFinished)
            {
                StepFlight(default);
                history.Add(Snapshot());
                var w = live.Weather!;
                if (w.Tick == w.Avoid?.Tick) await Save($"{physics.Mode}-Multi-Turn-{w.Profile.Seed}");
                if (w.Tick == 1680) await Save($"{physics.Mode}-Multi-Pass-{w.Profile.Seed}");
                if (w.Tick > 7200) throw new InvalidOperationException("Multi-aircraft capture timed out");
            }
            ReviewClosest();
            await Save($"{physics.Mode}-Multi-Closest-{live.Weather!.Profile.Seed}");
        } while (++multiIndex < multiProfiles!.Count);
        GetTree().Quit();
    }
}
