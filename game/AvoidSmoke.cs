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
        Require(flight.Finished && flight.End != null && n == flight.Inputs.Count && n == flight.Decisions.Count &&
            flight.Frames.Count == flight.Tick + 1 && digest == expected, $"Native digest {digest}");
        GD.Print($"PASS AF-04 {(Neural ? "Neural" : "Rule")} {Layout.Name} {heading} {mode} {variant} panel={show} {flight.Tick} steps {n} windows " +
            $"{flight.End} sim={flight.Tick / 120.0:F3}s active={wall.Elapsed.TotalSeconds:F3}s {digest}");
    }

    // Read the actual framebuffer, including the black area outside the
    // cropped image. Sample the centre of each enlarged sensor pixel.
    void VerifyRaster(Image image)
    {
        var size = GetViewport().GetVisibleRect().Size;
        var exposure = Window < 0 ? null : flight.Inputs[Window].Pixels;
        void CheckEye(int origin, EyeImage? crop)
        {
            for (int y = 0; y < VisualSensor.Height; y++)
            for (int x = 0; x < VisualSensor.Width; x++)
            {
                int px = (int)((origin + x * 4 + 2) * image.GetWidth() / size.X);
                int py = (int)((149 + y * 4 + 2) * image.GetHeight() / size.Y);
                var actual = image.GetPixel(px, py);
                int expected = crop?.Pixel(x, y) ?? 0;
                if (actual.R8 != expected || actual.G8 != expected || actual.B8 != expected)
                    throw new InvalidDataException($"AF-04 rendered pixel mismatch at step {Tick}, ({px},{py})");
            }
        }
        CheckEye(36, exposure?.Left);
        CheckEye((int)size.X - 420, exposure?.Right);
        GD.Print($"PASS AF-04 rendered stereo at step {Tick}");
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
        string folder = Path.Combine(root, "captures", $"af04-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        async Task Picture(string tag)
        {
            if (!capture) return;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            Directory.CreateDirectory(folder);
            using var image = GetViewport().GetTexture().GetImage();
            string path = Path.Combine(folder, $"avoid-{(Neural ? "neural" : "teacher")}-{tag}.png");
            Require(image.SavePng(path) == Error.Ok, path);
            GD.Print(path);
            if (show) VerifyRaster(image);
        }
        try
        {
            if (Neural && !capture)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Press(Key.R); // cancel startup
                using var probe = new AvoidLive(root, Layout, heading, mode, source);
                await Until(() => { probe.Pump(false); return probe.Ready; });
                using var child = Process.GetProcessById(probe.WorkerId!.Value);
                probe.Paused = false;
                await Until(() =>
                {
                    probe.Pump(true);
                    return probe.Tick == Exploration.WindowSteps;
                });
                probe.Paused = true;
                await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
                Require(!probe.Pump(true) && probe.Waiting && probe.Tick == 6 && probe.Inputs.Count == 2 &&
                    probe.Decisions.Count == 1, "paused with a pending reply");
                // Fail only this disposable probe, after its own handshake.
                child.Kill(entireProcessTree: true);
                Require(child.WaitForExit(3000), "probe did not exit");
                probe.Paused = false;
                bool failed = false;
                try { await Until(() => { probe.Pump(true); return probe.Tick > 12; }); }
                catch (IOException) { failed = true; }
                Require(failed && probe.Tick <= 12, "no substitute steering after worker loss");
                GD.Print("PASS AF-04 pending pause and worker fault");
            }
            await Until(() => flight.Ready);
            Require(flight.Paused && Window == -1 && flight.Tick == 0 && variant == VisualVariant.Original, "start paused");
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
            using var previous = flight.WorkerId is int id ? Process.GetProcessById(id) : null;
            Press(Key.R);
            Require(previous == null || previous.WaitForExit(3000), "worker survived reset");
            Require(flight.Paused && flight.Tick == 0 && Window == -1 && flight.Inputs.Count == 0, "clear history");
            await Until(() => flight.Ready);
            Press(Key.Space);
            await Until(() => flight.Finished);
            Require(flight.Inputs[0].Request.Session != old.Session, "new session");
            string post = Neural ? "C18AEC67D5E550710C4246D15CCA77001155A5FFE875098A763FCE75A711AE35" :
                "7B577E40C9F4D9BF4CC250376320D17DF6F46CCC62A737217FDAA13B3F264A93";
            VerifyFlight(post);
            Review(0);
            Require(Window == 0 && EyeStatus(null, null) == "等待首帧", "first window");
            Review(6);
            Require(flight.Inputs[Window].Pixels is { Tick: 0, Left: not null, Right: not null }, "delayed first pixels");
            await Picture("first");
            Review(Neural ? 582 : 540);
            Require(flight.Inputs[Window].Pixels is { Left: not null, Right: not null }, "visible pair");
            await Picture("visible");
            Press(Key.C);
            Require(flight.Inputs[Window].Pixels is { Left: null, Right: null } &&
                EyeStatus(null, null) == "目标已离开视野", "no retained disc after loss");
            await Picture("closest");
            if (Neural)
            {
                Require(Tick == 754, "closest step");
                Press(Key.V);
                Press(Key.R);
                await Until(() => flight.Ready);
                Press(Key.Space);
                await Until(() => flight.Finished);
                Require(!show, "panel off");
                VerifyFlight(post);
                await Picture("hidden");
                Press(Key.V);
                if (!capture)
                {
                    async Task Run(int scene, int direction, string digest)
                    {
                        layout = scene;
                        heading = direction;
                        Restart();
                        await Until(() => flight.Ready);
                        Press(Key.Space);
                        await Until(() => flight.Finished);
                        VerifyFlight(digest);
                    }
                    await Run(1, -15, "3EFDC94EF3D3FC7E0F785B925F8CE01036542FEC6943F84AD8442AA2D3A96F6D");
                    await Run(4, 15, "AA3BD4FAD09B7C27767D5B4320A6D66A5F9A5DBEB99323649A2319E2C4DEB891");
                    await Run(4, -15, "3505B9E53EC64F2D65142507BCF1AE5ECFA93187B6327735BE60D5A289D9357F");
                    await Run(3, -15, "07F07BBCB4E0CCF49348A82D1CA55C8A4F2BEAB375F95B415972EA674AED1241");
                    Review(660);
                    var special = flight.Decisions[Window];
                    Require(special.Pulses[7] == 2 && special.Brain?.Counts[7] == 3, "different pulse and count");
                }

                async Task Crossing(VisualVariant expected, string digest)
                {
                    var session = flight.Inputs[0].Request.Session;
                    Press(Key.B);
                    Require(variant == expected && flight.Paused && flight.Tick == 0 && Window == -1 &&
                        review == -1 && flight.Nearest == null && flight.Decisions.Count == 0, "encoding reset");
                    await Until(() => flight.Ready);
                    Press(Key.Space);
                    await Until(() => flight.Finished);
                    Require(session != flight.Inputs[0].Request.Session, "fresh encoding session");
                    VerifyFlight(digest);
                }
                layout = 4;
                heading = 15;
                await Crossing(VisualVariant.Rim, "9960163D8564430C55D9BB445EC9031CA986F6BD31B3EDB3E7DDAAAE39B72B46");
                Review(648);
                var edge = flight.Inputs[Window];
                Require(edge.Delivered?.Left is { Flow: null, EdgeX: -.5 } &&
                    EyeStatus(edge.Pixels?.Left, edge.Delivered.Left).Contains("垂直缺测"), "horizontal rim only");
                await Picture("rim");
                await Crossing(VisualVariant.Wide, "DB1B23A114F7EB492EFF90E2718FEEBE04C5B4327E18AD2A51385355D9A3F079");
                Review(540);
                Require(flight.Inputs[Window].Pixels is { Left: not null, Right: not null }, "wide visible");
                await Picture("wide");
                Press(Key.C);
                Require(Frame.Gap?.Metres is > 42.90 and < 42.91 && flight.End == OpenEnd.Complete, "wide clearance");
                await Picture("wide-closest");
                Press(Key.B);
                Require(variant == VisualVariant.Original && flight.Paused && Window == -1, "return to original");
            }
            else if (!capture)
            {
                Press(Key.M);
                Press(Key.Space);
                await Until(() => flight.Finished);
                VerifyFlight("5F9D73B4104701CDDEEBFF07ED3C53F964691AB2A77311552D0D6C33AB9E5A2E");
                Press(Key.M);
                Press(Key.I);
                Press(Key.Space);
                await Until(() => flight.Finished);
                VerifyFlight("BF2E7163FBD5A1686E6DF7AC972B0F257D26190F91D2363E2F61088656886314");
                Require(EyeStatus(null, null) == "输入已遮蔽", "masked");
                layout = 0;
                mode = ViewMode.Full;
                Restart();
                Press(Key.Space);
                await Until(() => flight.Finished);
                VerifyFlight("56D44A94B13A450CAE00AD8D25ADDE45B59E9542A4A7055AA3BF5091AC50920B");
                Require(EyeStatus(null, null) == "空场，无目标", "empty");
            }
            GD.Print("PASS AF-04 viewer controls and delivery checks");
            GetTree().Quit();
        }
        catch (Exception ex) { if (error == "") Fail(ex); }
    }
}
