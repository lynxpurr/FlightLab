using Godot;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlightLab;

public partial class TwinViewer
{
    static void Require(bool ok, string test)
    {
        if (!ok) throw new InvalidDataException("Twin viewer: " + test);
        GD.Print("PASS ", test);
    }

    void VerifyBoth()
    {
        // MA-03 v2 Both. World JSONL uses LF here. Neural evidence is [Pulses,
        // Brain] JSONL for all A then all B, with only the new session ID blanked.
        var json = new JsonSerializerOptions(LevelLog.Json) { IncludeFields = true };
        static string Digest(IEnumerable<string> rows) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", rows) + "\n")));
        string world = Digest(frames.Select(f => JsonSerializer.Serialize(f, json)));
        string signals = Digest(from i in new[] { 0, 1 } from pair in decisions
            let d = pair[i]
            select JsonSerializer.Serialize(new object?[] { d.Pulses, d.Brain == null ? null : d.Brain with { Session = "" } }, json));
        Require(frames.Count == TwinScene.Steps + 1 && decisions.Count * Exploration.WindowSteps == TwinScene.Steps &&
            flight.Frame.End == OpenEnd.Complete && flight.Finished, "420 steps, 70 paired windows and clean shutdown");
        Require(world == (flight.Neural ? "9EA3364F9F7E0B37CDFF3779DE1ED54040E9489DED857DB03E966656B71C8ECB" :
            "A39ADAD1678871631FAB51EE867F6EC9FF08DC5BE7EC0A18716A88A36ECB50B2"), $"MA-03 Both frames {world}");
        Require(signals == (flight.Neural ? "DF9A333231679C42F3783339DB3AA6929BE302A920E1F83570565A4C776548CE" :
            "826E4C22C8C1B4B10E9AFC322A84A8C5C75279858C44982A2735F0363B710A95"), $"MA-03 Both signals {signals}");
    }

    async void CheckViewer(bool capture)
    {
        var timer = Stopwatch.StartNew();
        async Task Until(Func<bool> condition)
        {
            while (!condition())
            {
                if (error != "" || timer.Elapsed.TotalSeconds > 90) throw new TimeoutException("Viewer at " + flight.Frame.Tick);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        void Press(Key key) => _Input(new InputEventKey { Keycode = key, Pressed = true });
        async Task Picture(string tag)
        {
            if (!capture) return;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            string directory = Path.Combine(root, "captures");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"twin-{(flight.Neural ? "live" : "teacher")}-{tag}.png");
            using var image = GetViewport().GetTexture().GetImage();
            Require(image.SavePng(path) == Error.Ok, path);
        }
        try
        {
            if (!capture && flight.Neural)
            {
                // Exercise disposal during startup, before receiving the first frame.
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Restart();
            }
            await Until(() => flight.Ready);
            Require(flight.Paused && flight.Frame.Tick == 0 && period == 4, "start paused at quarter speed");
            await Picture("ready");
            Press(Key.Space);
            await Until(() => flight.Frame.Tick >= 6);
            Press(Key.Space);
            var frozen = flight.Frame;
            var old = flight.Latest![0].Request;
            Press(Key.T);
            Require(period == 2, "half speed");
            Press(Key.T);
            Press(Key.Key4);
            var before = camera.Position;
            _Input(new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true });
            await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            Require(period == 1 && view == 3 && camera.Position != before && frozen == flight.Frame &&
                decisions.Count == (frozen.Tick + Exploration.WindowSteps - 1) / Exploration.WindowSteps, "free camera moves while both aircraft and control windows stay frozen");
            Press(Key.R);
            await Until(() => flight.Frame.Tick >= 1);
            Require(flight.Latest![0].Request.Run != old.Run && flight.Latest[0].Request.Session != old.Session &&
                flight.Latest[0].Request.Session != flight.Latest[1].Request.Session, "restart with independent fresh sessions");
            await Until(() => flight.Frame.Tick >= 256);
            Press(Key.Space);
            frozen = flight.Frame;
            for (int i = 0; i < 4; i++)
            {
                Press(Key.Key1 + i);
                if (i == 3)
                    _Input(new InputEventMouseMotion { ButtonMask = MouseButtonMask.Right, Relative = new(90, -25) });
                _Process(0);
                Require(view == i && frozen == flight.Frame && a.Position == Vec(frozen.A.Position) &&
                    b.Position == Vec(frozen.B.Position) && camera.Position.IsFinite(), $"camera {i + 1} aligned to shared frame");
                await Picture(new[] { "pair", "A", "B", "free" }[i]);
            }
            Press(Key.Key1);
            Press(Key.M);
            _Process(0);
            Require(magnification == 1, "native aircraft size");
            Press(Key.M);
            Press(Key.Space);
            await Until(() => flight.Finished);
            VerifyBoth();
            await Picture("finish");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            if (error == "") Fail(ex);
        }
    }
}
