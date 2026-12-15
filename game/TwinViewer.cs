using Godot;
using V = Godot.Vector3;

namespace FlightLab;

public partial class TwinViewer : Node3D
{
    readonly Camera3D camera = new() { Near = .15f, Far = 24000, Fov = 50 };
    readonly Node3D a = new(), b = new();
    readonly List<PairFrame> frames = new(TwinScene.Steps + 1);
    readonly List<TwinLive.Decision[]> decisions = new();
    readonly List<TwinObservation> observations = new();
    readonly ViewerPanel panel = new();
    int review = -1;
    PairFrame Displayed => review < 0 ? flight.Frame : frames[review];
    bool free;
    TwinLive flight = null!;
    string root = "", error = "";
    string? source;
    int view, period = 4, phase;
    float zoom = 1, magnification = 1;
    bool enlarge = true, automatic;

    public override void _Ready()
    {
        GetWindow().Title = "FlightLab   /   FlyBrain     MA-03   ·   双机共飞";
        root = ProjectSettings.GlobalizePath("res://");
        var args = OS.GetCmdlineUserArgs();
        free = args.Contains("--twin-free");
        if (free)
        {
            period = 1;
            GetWindow().Title = "FlightLab   /   FlyBrain     MA-03   ·   60 秒自由共飞";
            panel.Seek = fraction => Review((int)Math.Round(fraction * flight.Steps));
        }
        bool capture = args.Contains("--twin-capture");
        automatic = capture || args.Contains("--twin-smoke");
        string? model = System.Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_AF02");
        source = model == "--teacher" ? null : model ?? "";
        var models = new Models();
        models.SkyLight(this, coast: true, panoramic: free);
        var shore = models.Shore(panoramic: free);
        shore.Position = new(-560, 0, 0);
        AddChild(shore);
        AddChild(a);
        AddChild(b);
        var first = models.Plane(a, "16f1e5", "135476");
        var second = models.Plane(b, "ffb939", "b94119");
        first.gear.Visible = first.hook.Visible = second.gear.Visible = second.hook.Visible = false;
        AddChild(camera);
        AddChild(panel);
        panel.DrawPanel = DrawPanel;
        panel.Pressed = Command;
        Restart();
        if (automatic) CheckViewer(capture);
    }

    void Restart()
    {
        flight?.Dispose();
        flight = new TwinLive(root, source, free);
        error = "";
        phase = 0;
        frames.Clear();
        frames.Add(flight.Frame);
        decisions.Clear();
        review = -1;
        observations.Clear();
        observations.Add(TwinObservation.Start(flight.Frame));
        SetView(0);
    }

    void Fail(Exception ex)
    {
        error = ex.GetBaseException().Message.Split('\n')[0];
        GD.PrintErr(ex);
        flight.Dispose();
        if (automatic) GetTree().Quit(1);
    }

    public override void _ExitTree()
    {
        flight?.Dispose();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (error != "") return;
        try
        {
            // Hold one due step while waiting. Never catch up by skipping
            // a physics step or letting one pilot run ahead of its peer.
            bool due = flight.Ready && !flight.Paused && flight.Frame.End == null && ++phase >= period;
            if (!flight.Pump(due)) return;
            phase = 0;
            frames.Add(flight.Frame);
            if (free) observations.Add(observations[^1].Next(flight.Frame, flight.Latest!));
            if ((flight.Frame.Tick - 1) % Exploration.WindowSteps == 0) decisions.Add(flight.Latest!);
        }
        catch (Exception ex) { Fail(ex); }
    }

    void Review(int tick)
    {
        if (!free || error != "" || !flight.Ready || flight.Frame.Tick == 0) return;
        flight.Paused = true;
        review = Math.Clamp(tick, 0, flight.Frame.Tick);
    }

    void Command(Key key)
    {
        if (key == Key.Escape) { GetTree().Quit(); return; }
        if (error != "") return;
        switch (key)
        {
            case Key.Left or Key.Right when free:
                Review(Displayed.Tick + (key == Key.Left ? -1 : 1));
                break;
            case Key.C when free:
                Review(observations[^1].NearestTick);
                SetView(0);
                break;
            case Key.Space when review >= 0:
                review = -1;
                flight.Paused = false;
                break;
            case Key.Space when flight.Finished:
            case Key.R when flight.Ready:
                Restart();
                flight.Paused = false;
                break;
            case Key.Space when flight.Ready && flight.Frame.End == null:
                flight.Paused = !flight.Paused;
                break;
            case Key.T: period = period == 1 ? 4 : period / 2; phase = 0; break;
            case Key.Key1: SetView(0); break;
            case Key.Key2: SetView(1); break;
            case Key.Key3: SetView(2); break;
            case Key.Key4: SetView(3); break;
            case Key.M: enlarge = !enlarge; break;
        }
    }

    public override void _Input(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true } key &&
            (!key.Echo || key.Keycode is Key.Left or Key.Right)) Command(key.Keycode);
        if (e is InputEventMouseButton { Pressed: true } wheel &&
            wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            int sign = wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1;
            if (view == 3) camera.Position -= camera.Basis.Z * sign * 12;
            else zoom = Math.Clamp(zoom * (sign > 0 ? .9f : 1.11f), view == 0 ? .88f : .76f, 2.6f);
        }
        if (e is InputEventMouseMotion drag && drag.ButtonMask.HasFlag(MouseButtonMask.Right))
        {
            SetView(3);
            var r = camera.Rotation;
            camera.Rotation = new(Math.Clamp(r.X - drag.Relative.Y * .003f, -1.54f, 1.54f),
                r.Y - drag.Relative.X * .003f, 0);
        }
    }

    void SetView(int next)
    {
        view = next;
        zoom = 1;
    }

    static V Vec(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    static void Place(Node3D plane, PairPose pose, float scale)
    {
        var q = pose.Attitude;
        plane.Transform = new Transform3D(new Basis(new Quaternion(q.X, q.Y, q.Z, q.W)).Scaled(V.One * scale),
            Vec(pose.Position));
    }

    public override void _Process(double delta)
    {
        var f = Displayed;
        V left = Vec(f.A.Position), right = Vec(f.B.Position);
        float span = left.DistanceTo(right);
        // The free flight goes from a close pass to kilometre-scale separation.
        // Ease into an overhead view at close range and reduce the visual scale.
        float width = free ? Mathf.Sqrt(span * span + 88 * 88) : Mathf.Lerp(2 * TwinScene.Offset, span, .55f);
        magnification = view != 0 || !enlarge ? 1 : free ? Math.Max(1, width / 180) : 4;
        camera.Near = free && view == 0 ? Math.Max(.15f, width * .02f) : .15f;
        camera.Far = free ? 48000 : 24000;
        Place(a, f.A, magnification);
        Place(b, f.B, magnification);
        if (view == 0)
        {
            V center = (left + right) * .5f;
            var size = GetViewport().GetVisibleRect().Size;
            float fit = 1.69f / Math.Min(2.4f, size.X / size.Y);
            float close = free ? 1 - Mathf.SmoothStep(35, 540, span) : 0;
            float radius = width * Math.Max(fit, close * 1.1f) * zoom;
            float up = .25f + .69f * close;
            camera.Position = center + new V(0, up, Mathf.Sqrt(1 - up * up)) * radius;
            camera.LookAt(center, V.Up);
        }
        else if (view is 1 or 2)
        {
            var plane = view == 1 ? a : b;
            // Keep the horizon level as the aircraft banks. Bias the chase
            // direction toward the other plane so both remain in the shot.
            var peer = (view == 1 ? right - left : left - right).Normalized();
            var forward = -plane.Basis.Z;
            forward.Y = 0;
            float bias = free ? .65f * Mathf.SmoothStep(0, .7f, forward.Dot(peer) + .25f) : .65f;
            var direction = forward.Normalized().Lerp(peer, bias).Normalized();
            camera.Position = plane.Position + (V.Up * 5 - direction * 24) * zoom;
            camera.LookAt(plane.Position + V.Up * 1.7f * zoom, V.Up);
        }
        else
        {
            static int Held(Key key) => Input.IsPhysicalKeyPressed(key) ? 1 : 0;
            var move = new V(Held(Key.D) - Held(Key.A), 0, Held(Key.S) - Held(Key.W));
            move = camera.Basis * move + V.Up * (Held(Key.E) - Held(Key.Q));
            camera.Position += move.Normalized() * (float)delta * (Input.IsKeyPressed(Key.Shift) ? 250 : 46);
        }
        panel.QueueRedraw();
    }
}
