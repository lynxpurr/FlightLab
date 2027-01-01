using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;
using static FlightLab.LandmarkControl;

static partial class ExplorationBatch
{
    public static int LandmarkChecks(string root)
    {
        int count = 0;
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException($"AF-02 failed: {name}");
            Console.WriteLine($"PASS AF-02 {name}");
            count++;
        }
        static bool Reject(Action check)
        {
            try { check(); return false; }
            catch (InvalidDataException) { return true; }
        }

        var f = Flight.Level();
        var local = OpenSense.Capture(f);
        Bearing At(float x, float y, float z) => new LandmarkScene(f.Pos + new Vector3(x, y, z), null).See(f).Spire;
        Check("range, field edges and rear mask", At(0, 0, -850).Visible && At(0, 0, -851) == default &&
            At(175, 0, -100) == default && At(0, 58, -100) == default && At(0, 0, 1) == default);
        Check("local bearing and elevation", At(40, 15, -100).Azimuth > 0 &&
            At(-40, -15, -100).Elevation < 0 && At(40, 0, -100).Azimuth == -At(-40, 0, -100).Azimuth);
        var home = Start(15);
        var scene = LandmarkScene.Create(15, Arrangement.Both, false);
        var swap = LandmarkScene.Create(15, Arrangement.Swapped, false);
        var hidden = LandmarkControl.Encode(local, scene.See(home));
        Check("hidden geometry cannot change signals", scene.See(home) == default && swap.See(home) == default &&
            hidden.SequenceEqual(LandmarkControl.Encode(local, default)) && Stimulus(hidden).All(n => n == 0));
        home.Pos += home.Nose * 650;
        var visible = scene.See(home);
        var other = swap.See(home);
        Check("swapped identities at fixed sites", visible.Spire.Visible && visible.Arch.Visible &&
            visible.Spire == other.Arch && visible.Arch == other.Spire && visible.Spire.Azimuth > 0);
        var delta = new Vector3(512, 0, -256);
        home.Pos += delta;
        var moved = new LandmarkScene(scene.Spire + delta, scene.Arch + delta);
        Check("observer coordinates unavailable to controller",
            Stimulus(LandmarkControl.Encode(local, visible)).SequenceEqual(Stimulus(LandmarkControl.Encode(local, moved.See(home)))));
        double[] x = [.25, -.125, 0, 0, 0, 1, 0, 0, 0];
        var p = Stimulus(x);
        Check("opponent quantization and count bounds", p[0] == 2 && p[3] == 1 && p[10] == 8 &&
            Differences(p).SequenceEqual(x) && Reject(() => Differences(new int[17])) &&
            Reject(() => Stimulus([double.NaN, .. x[1..]])));
        var impulse = Combine(local, new(2, -2));
        var steady = Combine(local, default);
        Check("separate assistance, raw steering and clamped axes", impulse.Raw.Roll == 2 && impulse.Raw.Yaw == -2 &&
            impulse.Applied == (steady.Applied with { Roll = 1, Yaw = -1 }) &&
            Combine(local with { Height = 420, Airspeed = 87 }, new(2, -2)).Applied.Roll == 1);
        var response = new LandmarkBrain.Response("session", 0, 500, p, p.Sum(), new string('0', 64));
        response.Check("session", 0);
        Check("refuse stale, shifted, and impossible neural reports", Reject(() => response.Check("other", 0)) &&
            Reject(() => response.Check("session", 1)) && Reject(() => (response with { Tick = 499 }).Check("session", 0)) &&
            Reject(() => (response with { Spikes = 0 }).Check("session", 0)));
        var training = Cases(true).Where(t => t.Demo).ToArray();
        Check("demonstration layouts separated from evaluation",
            training.Length == 8 && training.All(t => t.Driver == Pilot.Rule &&
                LandmarkScene.Create(t.Heading, t.Layout, true) != LandmarkScene.Create(t.Heading, t.Layout, false)));
        var examples = new LandmarkFit.Examples();
        examples.Add(x, new(0, .3f, -.2f, 0, false));
        var model = examples.Freeze();
        var steering = model.FromCounts(p);
        Check("readout restricted to signed count differences", steering.Roll > 0 && steering.Yaw < 0 &&
            model.FromCounts(new int[18]) == default && model.FromCounts([.. p[..10], .. new int[8]]) == steering);

        string dir = Directory.CreateTempSubdirectory("flightlab-af02-").FullName;
        try
        {
            Trace Fly(Arrangement layout, Pilot pilot)
            {
                var trial = new Condition(false, 15, layout, pilot);
                var run = FlightTrace(root, dir, trial, null, null, null);
                return FlightTrace(root, dir, trial, run.Run, null, null);
            }
            var both = Fly(Arrangement.Both, Pilot.Rule);
            var swapped = Fly(Arrangement.Swapped, Pilot.Rule);
            var empty = Fly(Arrangement.Empty, Pilot.Rule);
            var random = Fly(Arrangement.Both, Pilot.Random);
            var blind = Fly(Arrangement.Empty, Pilot.Random);
            int first = both.Decisions.FindIndex(s => s.View != default);
            Check("no steering difference before visibility", first > 0 &&
                both.Decisions.Take(first).Select(s => s.Applied).SequenceEqual(empty.Decisions.Take(first).Select(s => s.Applied)) &&
                both.Positions.Take(first * WindowSteps).SequenceEqual(swapped.Positions.Take(first * WindowSteps)) &&
                both.Decisions[first].Applied.Yaw * swapped.Decisions[first].Applied.Yaw < 0);
            Check("open-loop control unaffected by landmarks", random.Positions.SequenceEqual(blind.Positions) &&
                random.Decisions.Zip(blind.Decisions).All(q => q.First.Applied == q.Second.Applied));
            string file = Path.Combine(dir, both.Run.Case.Name() + ".jsonl");
            var lines = File.ReadAllLines(file);
            lines[1] = lines[1].Replace("\"Window\":0", "\"Window\":1");
            File.WriteAllLines(file, lines);
            var updated = both.Run with { Hash = Hash(file) };
            Check("rehashing cannot repair a changed window", Reject(() =>
                FlightTrace(root, dir, updated.Case, updated, null, null)));
        }
        finally { Directory.Delete(dir, true); }
        return count;
    }
}
