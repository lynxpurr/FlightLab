using Godot;
using System.Diagnostics;
using System.Text.Json;

namespace FlightLab;

public partial class Field
{
    async void CoastSmoke(bool matrix, bool capture)
    {
        SetPhysicsProcess(false);
        void Require(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException(test);
            GD.Print("PASS ", test);
        }
        void KeyDown(Key key) => _Input(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true });
        void Step() => _PhysicsProcess(Flight.StepTime);
        async Task Until(Func<bool> ready, bool step = false)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (timer.Elapsed.TotalSeconds > 60 || fault)
                    throw new TimeoutException($"Coast smoke at tick {coast?.Tick}, phase {coastStatus}");
                if (step)
                {
                    for (int i = 0; i < 24 && !ready(); i++)
                    {
                        Step();
                        if (coastRun?.Session.Pending is { IsCompleted: false }) break;
                    }
                }
                if (!ready()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        void CheckFrame()
        {
            _Process(0);
            var frame = CurrentCourse!;
            bool aligned = jet.Position == Vec(Current.Pos) && frame.Tick == replay;
            foreach (var body in frame.Geometry.Solids)
            {
                if (body.Kind == CoastKind.Solid) continue;
                aligned &= moving.TryGetValue(body.Id, out var node) &&
                    node.Position == new Vector3((float)body.Center.X, (float)body.Center.H, -(float)body.Center.S);
            }
            Require(aligned && moving.Count > 0, "coastal aircraft and traffic share the selected frame");
        }
        async Task CheckEnd(CoastGameRun run, string end)
        {
            await Until(() => run.Closing?.IsCompleted == true);
            var record = await run.Closing!;
            bool exited;
            try { using var p = Process.GetProcessById(run.ProcessId); exited = p.HasExited; }
            catch (ArgumentException) { exited = true; }
            Require(exited && record.End == end && (end == "Complete") == (record.Score != null),
                "coast worker exited, recorded " + end);
            UpdateCoastPilot();
        }
        using var release = new ManualResetEventSlim();
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (matrix)
            {
                var entries = new List<CoastGameEntry>();
                string path = ProjectSettings.GlobalizePath("res://reports/flybrain/");
                foreach (string code in coastConfig!.CaseIds)
                for (int index = 0; index < coastConfig.Variants.Count; index++)
                {
                    if (entries.Count != 0)
                    {
                        variant = index;
                        StartCoast(code);
                    }
                    var test = coastRun ?? throw new InvalidOperationException("Coastal pilot unavailable");
                    Require(paused && coast!.CaseId == code && coast.Seed == coastConfig.Variants[index].Seed,
                        "isolated public layout " + code + " / " + index);
                    KeyDown(Key.Enter);
                    await Until(() => coast!.Termination != null || coastRun == null, true);
                    await CheckEnd(test, "Complete");
                    Require(history.Count == coast!.Tick + 1 && test.Session.AppliedWindows == (coast.Tick + 5) / 6,
                        "every state and decision committed");
                    entries.Add(new(Path.GetFileName(test.Folder), CoastModel.Hash(Path.Combine(test.Folder, "summary.json"))));
                }
                string file = Path.Combine(path, $"coast-set-{coastSolver}-{Guid.NewGuid():N}.json");
                File.WriteAllText(file, JsonSerializer.Serialize(new CoastGameSet(coastSolver, entries.ToArray())
                    { AfterCommit = coastAfterCommit }, LevelLog.Json));
                GD.Print("Coast game set: ", file);
                GetTree().Quit();
                return;
            }
            var first = coastRun ?? throw new InvalidOperationException("Coastal pilot unavailable");
            await Until(() => first.Ready.IsCompleted);
            await first.Ready;
            if (capture)
            {
                KeyDown(Key.Enter);
                await Until(() => coast!.Tick == 1800, true);
                _Process(0);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                string folder = ProjectSettings.GlobalizePath("res://captures");
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, $"{Path.GetFileName(first.Folder)}.png");
                using var image = GetViewport().GetTexture().GetImage();
                Require(image.SavePng(file) == Error.Ok, file);
                StopCoastPilot("Capture");
                await CheckEnd(first, "Capture");
                GetTree().Quit();
                return;
            }
            Step();
            Require(paused && coast!.Tick == 0 && first.Session.Pending == null && physics.Mode == coastSolver,
                "preview holds at reset");
            KeyDown(Key.F4);
            KeyDown(Key.F6);
            Require(physics.Mode == coastSolver && suite == null && coastRun == first, "no solver or trial hot switch");
            KeyDown(Key.Enter);
            Step();
            KeyDown(Key.Escape);
            await Until(() => first.Session.Pending?.IsCompleted == true);
            for (int i = 0; i < 12; i++) Step();
            Require(coast!.Tick == 0 && first.Session.AppliedWindows == 0 && history.Count == 1,
                "pause holds one ready response without advancing");
            KeyDown(Key.Escape);
            for (int i = 0; i < 6; i++) Step();
            Require(coast.Tick == 6 && first.Session.AppliedWindows == 1 && history.Count == 7,
                "resume applies once for six steps");
            Require((first.Session.Pending != null) == coastAfterCommit, "dispatch matches selected schedule");
            await Until(() => coast.Tick == 2100, true);
            var beforeReview = first.Session.Pending;
            KeyDown(Key.Escape);
            KeyDown(Key.P);
            for (int i = 0; i < 12; i++) Step();
            CheckFrame();
            Require(coast.Tick == 2100 && first.Session.AppliedWindows == 350 && replay == 912 &&
                first.Session.Pending == beforeReview && (beforeReview != null) == coastAfterCommit,
                "replay advances only history");
            KeyDown(Key.P);
            Require(paused && replay == -1 && coast.Tick == 2100, "leaving review restores pause");
            KeyDown(Key.Escape);
            await Until(() => coast.Termination != null, true);
            await CheckEnd(first, "Complete");
            Require(coast.Passed && history.Count == coast.Tick + 1 && first.Session.Pending == null,
                "complete S5 with every frame and no pending request");
            GD.Print("Coast completed: ", first.Folder);

            int blocked = -1;
            coastDecisionProbe = (k, command) =>
            {
                if (command.Yaw == 0) return;
                Interlocked.Exchange(ref blocked, k);
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            };
            KeyDown(Key.R);
            var delayed = coastRun!;
            KeyDown(Key.Enter);
            await Until(() => Volatile.Read(ref blocked) >= 0, true);
            KeyDown(Key.F);
            Step();
            release.Set();
            await CheckEnd(delayed, "Takeover");
            for (int i = 0; i < 8; i++) Step();
            Require(coastRun == null && coast.Tick == blocked + 9 && delayed.Session.AppliedWindows == blocked / 6 &&
                live.Input == default && !delayed.Session.TryStep(), "late response discarded after takeover");

            coastDecisionProbe = null;
            KeyDown(Key.N);
            var branch = coastRun!;
            Require(paused && coast!.Seed != first.Session.Judge.Seed, "fresh seed and worker");
            KeyDown(Key.Enter);
            await Until(() => coast.Tick == 66, true);
            KeyDown(Key.Left);
            CheckFrame();
            var origin = Current.Pos;
            KeyDown(Key.Enter);
            Require(coastRun == null && live.Pos == origin && coast.Tick == 65 && history.Count == 66 && live.Input == default,
                "branch trims the future and clears pending inputs");
            Step();
            await CheckEnd(branch, "Branch");
            Require(branch.Closing!.Result.BranchTick == 65 && coast.Tick == 66 && live.Input == default,
                "manual branch advances from restored solver state");

            coastDecisionProbe = (k, _) => { if (k == 6) throw new TimeoutException("injected decision timeout"); };
            KeyDown(Key.R);
            var failed = coastRun!;
            KeyDown(Key.Enter);
            await Until(() => coastRun == null, true);
            await CheckEnd(failed, "Fault");
            KeyDown(Key.Escape);
            KeyDown(Key.Enter);
            Step();
            Require(paused && coast.Tick == 6 && history.Count == 7 && live.Pos == history[^1].Plane.Pos,
                "fault restores the last committed frame");
            KeyDown(Key.F);
            Step();
            Require(coast.Tick == 7 && live.Input == default, "manual recovery after coast fault");

            coastDecisionProbe = null;
            KeyDown(Key.R);
            var reset = coastRun!;
            KeyDown(Key.Key7);
            await CheckEnd(reset, "Reset");
            var old = coastRun!;
            Require(coast.CaseId == "S3" && paused && old.Session.Pending == null, "new scenario starts isolated");
            KeyDown(Key.Enter);
            KeyDown(Key.Q);
            await CheckEnd(old, "Takeover");
            Require(coastRun == null && !paused, "flight key takes priority during startup");
            KeyDown(Key.Key1);
            Require(coast == null && live.Mode == Lesson.Runway && !paused, "return to normal lesson");
            KeyDown(Key.Key9);
            var exiting = coastRun!;
            CollectCoastPilots(exit: true);
            await CheckEnd(exiting, "Exit");
            Require(retiredCoast.Count == 0, "no coastal workers left");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            release.Set();
            GD.PrintErr(e);
            GetTree().Quit(1);
        }
    }
}
