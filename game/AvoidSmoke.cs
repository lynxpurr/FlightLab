using Godot;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlightLab;

public partial class AvoidViewer
{
    static void Require(bool ok, string test)
    {
        if (!ok) throw new InvalidDataException("AF-04 viewer: " + test);
    }

    // Hash the original Native JSONL ordering with LF. Normalize only the two
    // representations of the random session. Check the panel's exposure and
    // the window used for each displayed step separately from the log digest.
    void VerifyFlight(string expected)
    {
        var json = new JsonSerializerOptions(LevelLog.Json) { IncludeFields = true };
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append<T>(T row) => hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row, json) + "\n"));
        int n = 0;
        foreach (var frame in flight.Frames)
        {
            Append(frame);
            var at = frame.Aircraft.Tick;
            if (frame.Aircraft.End == null && at % Exploration.WindowSteps == 0)
            {
                var d = flight.Decisions[n];
                var input = flight.Inputs[n];
                var prior = n == 0 ? null : flight.Decisions[n - 1].Captured;
                Require(d.Request.Tick == at && d.Request.Window == n && d.Request.Session == flight.Inputs[0].Request.Session &&
                    ReferenceEquals(input.Pixels, prior) && input.Delivered == d.Delivered &&
                    input.Delivered?.Tick == prior?.Tick, $"wrong delivery at {at}");
                Append(d with { Request = d.Request with { Session = Guid.Empty }, Brain = d.Brain == null ? null : d.Brain with { Session = "" } });
                n++;
            }
            Require(flight.WindowAt(at) == n - 1, $"wrong window at {at}");
        }
        var digest = Convert.ToHexString(hash.GetHashAndReset());
        Require(flight.End != null && n == flight.Inputs.Count && n == flight.Decisions.Count &&
            flight.Frames.Count == flight.Tick + 1 && digest == expected, $"Native digest {digest}");
        GD.Print($"PASS AF-04 {Layout.Name} {heading} {mode} panel={show} {flight.Tick} steps {n} windows " +
            $"{flight.End} sim={flight.Tick / 120.0:F3}s active={wall.Elapsed.TotalSeconds:F3}s {digest}");
    }

    async void CheckViewer(bool capture)
    {
        var limit = Stopwatch.StartNew();
        async Task Until(Func<bool> condition)
        {
            while (!condition())
            {
                if (error != "" || limit.Elapsed.TotalSeconds > 240) throw new TimeoutException("AF-04 viewer at " + flight.Tick);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        void Press(Key key) => _Input(new InputEventKey { Keycode = key, Pressed = true });
        async Task Picture(string tag)
        {
            if (!capture) return;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            string folder = Path.Combine(root, "captures");
            Directory.CreateDirectory(folder);
            using var image = GetViewport().GetTexture().GetImage();
            string path = Path.Combine(folder, $"avoid-teacher-{tag}.png");
            Require(image.SavePng(path) == Error.Ok, path);
            GD.Print(path);
        }
        try
        {
            Require(flight.Paused && Window == -1 && flight.Tick == 0, "start paused");
            await Picture("ready");
            Press(Key.Space);
            await Until(() => flight.Tick >= 12);
            Press(Key.Space);
            var old = flight.Inputs[0].Request;
            int frozen = flight.Tick;
            Press(Key.Left);
            await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            Require(Tick == frozen - 1 && flight.Tick == frozen, "pause and review");
            Press(Key.Right);
            Press(Key.Space);
            Require(flight.Paused && review < 0 && flight.Tick == frozen, "return paused");
            Press(Key.R);
            Require(flight.Paused && flight.Tick == 0 && Window == -1 && flight.Inputs.Count == 0, "clear history");
            Press(Key.Space);
            await Until(() => flight.End != null);
            Require(flight.Inputs[0].Request.Session != old.Session, "new session");
            VerifyFlight("7B577E40C9F4D9BF4CC250376320D17DF6F46CCC62A737217FDAA13B3F264A93");
            Review(0);
            Require(Window == 0 && EyeStatus(null, null) == "等待首帧", "first window");
            Review(6);
            Require(flight.Inputs[Window].Pixels is { Tick: 0, Left: not null, Right: not null }, "delayed first pixels");
            Review(540);
            await Picture("visible");
            Press(Key.C);
            Require(flight.Inputs[Window].Pixels is { Left: null, Right: null } &&
                EyeStatus(null, null) == "目标已离开视野", "no retained disc after loss");
            await Picture("closest");
            if (!capture)
            {
                Press(Key.M);
                Press(Key.Space);
                await Until(() => flight.End != null);
                VerifyFlight("5F9D73B4104701CDDEEBFF07ED3C53F964691AB2A77311552D0D6C33AB9E5A2E");
                Press(Key.M);
                Press(Key.I);
                Press(Key.Space);
                await Until(() => flight.End != null);
                VerifyFlight("BF2E7163FBD5A1686E6DF7AC972B0F257D26190F91D2363E2F61088656886314");
                Require(EyeStatus(null, null) == "输入已遮蔽", "masked");
                layout = 0;
                mode = ViewMode.Full;
                Restart();
                Press(Key.Space);
                await Until(() => flight.End != null);
                VerifyFlight("56D44A94B13A450CAE00AD8D25ADDE45B59E9542A4A7055AA3BF5091AC50920B");
                Require(EyeStatus(null, null) == "空场，无目标", "empty");
            }
            GD.Print("PASS AF-04 viewer controls and delivery checks");
            GetTree().Quit();
        }
        catch (Exception ex) { if (error == "") Fail(ex); }
    }
}
