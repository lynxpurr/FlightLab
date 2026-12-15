using Godot;
using System.Diagnostics;
using V = Godot.Vector3;

namespace FlightLab;

public partial class AvoidViewer : Node3D
{
    readonly Camera3D camera = new() { Near = .2f, Far = 24000, Fov = 50 };
    readonly Node3D plane = new();
    readonly MeshInstance3D target = new();
    readonly ViewerPanel panel = new();
    readonly Stopwatch wall = new();
    AvoidLive flight = null!;
    string root = "", error = "";
    string? source;
    bool Neural => source != null;
    int layout = 1, heading = 15, review = -1, period = 1, phase;
    ViewMode mode = ViewMode.Full;
    VisualVariant variant = VisualVariant.Original;
    bool show = true, automatic;
    AvoidLayout Layout => AvoidLayout.All[layout];
    int Tick => review < 0 ? flight.Tick : review;
    AvoidFrame Frame => flight.Frames[Tick];
    int Window => flight.WindowAt(Tick);

    public override void _Ready()
    {
        GetWindow().Title = "FlightLab   /   FlyBrain     AF-04   ·   双眼视觉";
        root = ProjectSettings.GlobalizePath("res://");
        var args = OS.GetCmdlineUserArgs();
        bool capture = args.Contains("--avoid-capture");
        automatic = capture || args.Contains("--avoid-smoke");
        var model = System.Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_AF02");
        source = model == "--teacher" ? null : model ?? "";
        var models = new Models();
        models.SkyLight(this, coast: true);
        AddChild(models.Shore());
        AddChild(plane);
        var body = models.Plane(plane, "16f1e5", "135476");
        body.gear.Visible = body.hook.Visible = false;
        target.Mesh = new SphereMesh { Radius = 1, Height = 2 };
        target.MaterialOverride = new StandardMaterial3D { AlbedoColor = new("ff7722") };
        AddChild(target);
        AddChild(camera);
        AddChild(panel);
        panel.DrawPanel = DrawPanel;
        panel.Pressed = Command;
        panel.Seek = fraction => Review((int)Math.Round(fraction * AvoidLayout.Steps));
        Restart();
        if (automatic) CheckViewer(capture);
    }

    void Restart()
    {
        flight?.Dispose();
        flight = new AvoidLive(root, Layout, heading, mode, source, variant);
        wall.Reset();
        error = "";
        review = -1;
        phase = 0;
    }

    void Fail(Exception ex)
    {
        wall.Stop();
        error = ex.GetBaseException().Message.Split('\n')[0];
        GD.PrintErr(ex);
        flight.Dispose();
        if (automatic) GetTree().Quit(1);
    }

    public override void _ExitTree() => flight?.Dispose();

    public override void _PhysicsProcess(double delta)
    {
        if (error != "") return;
        try
        {
            bool due = flight.Ready && !flight.Paused && flight.End == null && ++phase >= period;
            if (flight.Pump(due)) phase = 0;
            if (flight.End != null) wall.Stop();
        }
        catch (Exception ex) { Fail(ex); }
    }

    void Review(int tick)
    {
        if (error != "" || flight.Tick == 0) return;
        flight.Paused = true;
        wall.Stop();
        review = Math.Clamp(tick, 0, flight.Tick);
    }

    void Command(Key key)
    {
        if (key == Key.Escape) { GetTree().Quit(); return; }
        if (key == Key.R) { Restart(); return; }
        if (error != "") return;
        switch (key)
        {
            case Key.Space when flight.Ready && (flight.End == null || flight.Finished || review >= 0):
                if (review >= 0) { review = -1; break; }
                if (flight.End != null) { Restart(); break; }
                flight.Paused = !flight.Paused;
                if (flight.Paused) wall.Stop(); else wall.Start();
                break;
            case Key.Left: Review(Tick - 1); break;
            case Key.Right: Review(Tick + 1); break;
            case Key.C when flight.Nearest is int t: Review(t); break;
            case Key.V: show = !show; break;
            case Key.T: period = period == 1 ? 4 : period / 2; phase = 0; break;
            case Key.L: layout = (layout + 1) % AvoidLayout.All.Length; Restart(); break;
            case Key.M: heading = -heading; Restart(); break;
            case Key.B:
                variant = variant switch
                {
                    VisualVariant.Original => VisualVariant.Rim,
                    VisualVariant.Rim => VisualVariant.Wide,
                    _ => VisualVariant.Original
                };
                Restart();
                break;
            case Key.I: mode = (ViewMode)(((int)mode + 1) % 3); Restart(); break;
        }
    }

    public override void _Input(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true } key &&
            (!key.Echo || key.Keycode is Key.Left or Key.Right)) Command(key.Keycode);
    }

    static V Vec(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    public override void _Process(double delta)
    {
        var f = Frame;
        var q = f.Aircraft.Attitude;
        plane.Transform = new Transform3D(new Basis(new Quaternion(q.X, q.Y, q.Z, q.W)), Vec(f.Aircraft.Position));
        target.Visible = f.Centre != null;
        if (f.Centre is {} p)
        {
            target.Position = Vec(p);
            target.Scale = V.One * Layout.Radius;
        }
        var forward = -plane.Basis.Z;
        forward.Y = 0;
        camera.Position = plane.Position + V.Up * 6 - forward.Normalized() * 29;
        camera.LookAt(plane.Position + V.Up * 1.8f, V.Up);
        panel.QueueRedraw();
    }
}
