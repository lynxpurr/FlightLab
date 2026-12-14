using Godot;
using V = Godot.Vector3;

namespace FlightLab;

public partial class TwinViewer : Node3D
{
    readonly Camera3D camera = new() { Near = .15f, Far = 24000, Fov = 50 };
    readonly Node3D a = new(), b = new();
    readonly List<PairFrame> frames = new(TwinScene.Steps + 1);
    readonly List<TwinLive.Decision[]> decisions = new();
    readonly TwinPanel panel = new();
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
        bool capture = args.Contains("--twin-capture");
        automatic = capture || args.Contains("--twin-smoke");
        string? model = System.Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_AF02");
        source = model == "--teacher" ? null : model ?? "";
        var models = new Models();
        models.SkyLight(this, coast: true);
        var shore = models.Shore();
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
        flight = new TwinLive(root, source);
        error = "";
        phase = 0;
        frames.Clear();
        frames.Add(flight.Frame);
        decisions.Clear();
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
            if ((flight.Frame.Tick - 1) % Exploration.WindowSteps == 0) decisions.Add(flight.Latest!);
        }
        catch (Exception ex) { Fail(ex); }
    }

    void Command(Key key)
    {
        if (key == Key.Escape) { GetTree().Quit(); return; }
        if (error != "") return;
        switch (key)
        {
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
        if (e is InputEventKey { Pressed: true, Echo: false } key)
            Command(key.Keycode);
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
        var f = flight.Frame;
        V left = Vec(f.A.Position), right = Vec(f.B.Position);
        float span = left.DistanceTo(right);
        magnification = view == 0 && enlarge ? 4 : 1;
        Place(a, f.A, magnification);
        Place(b, f.B, magnification);
        if (view == 0)
        {
            V center = (left + right) * .5f;
            var size = GetViewport().GetVisibleRect().Size;
            // Ease in only part of the way, so the approach remains visible.
            float width = Mathf.Lerp(2 * TwinScene.Offset, span, .55f);
            float radius = width * 1.69f / Math.Min(2.4f, size.X / size.Y) * zoom;
            camera.Position = center + new V(0, .25f, .968f) * radius;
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
            var direction = forward.Normalized().Lerp(peer, .65f).Normalized();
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
