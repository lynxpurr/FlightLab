using FlightLab;
using System.Text.Json;
using static ExplorationBatch;

static partial class TwinBatch
{
    public static int Checks(string root)
    {
        int count = 0;
        void Check(string name, bool value)
        {
            if (!value) throw new InvalidDataException($"MA-03 failed: {name}");
            Console.WriteLine($"PASS MA-03 {name}");
            count++;
        }
        void Reject(string name, string reason, Action fn)
        {
            try { fn(); }
            catch (InvalidDataException error) when (error.Message.Contains(reason))
            {
                Check(name, true);
                return;
            }
            throw new InvalidDataException($"MA-03 accepted {name}");
        }

        var both = Scene(Trial.Both);
        var a = PairPose.Capture(both.Start(Seat.A));
        var b = PairPose.Capture(both.Start(Seat.B));
        var left = both.Observe(Seat.A, a, b);
        var right = both.Observe(Seat.B, b, a);
        Check("independent AF-02 bearings without range", left.Other.Visible && right.Other.Visible &&
            left.Other.Range == 0 && right.Other.Range == 0 && left.Other.Azimuth > 0 && right.Other.Azimuth < 0);
        Check("one-way masking changes only one view", Scene(Trial.AOnly).Observe(Seat.A, a, b) == left &&
            Scene(Trial.AOnly).Observe(Seat.B, b, a).Other == default &&
            Scene(Trial.BOnly).Observe(Seat.A, a, b).Other == default &&
            Scene(Trial.BOnly).Observe(Seat.B, b, a) == right);
        Check("switch geometry separately from process assignment", Scene(Trial.Binding) == both &&
            Scene(Trial.Order) == both && PairPose.Capture(Scene(Trial.Swap).Start(Seat.B)) == a);
        Check("nearest ranks and unrounded budgets", Quantiles([50, 1, 9, 8, 51]) == new Latency(9, 51, 51, 51, 3, 1));
        Reject("nonfinite timing", "wait", () => Quantiles([double.NaN]));
        using (var clock = new PairClock(root, PairSteps, scene: both))
        {
            var q = clock.Request(Seat.A)!.Value;
            var p = new Pending(new(q.Session, 0, 0, q.Sense.Own), default, [], [], null);
            Reject("missing worker counts", "Missing MA-03", () => Ask(p, null, true).GetAwaiter().GetResult());
            var response = new LandmarkBrain.Response(clock.Session(Seat.B).ToString("N"), 0, 500, new int[18], 0, new string('a', 64));
            var stale = new Sample(p.Request, default, [], [], response, default, default, default);
            Reject("other worker's session", "Invalid AF-02", () =>
                Ask(p with { Saved = Encode(stale) }, null, true).GetAwaiter().GetResult());
        }

        string temp = Directory.CreateTempSubdirectory("flightlab-ma03-").FullName;
        try
        {
            string dir = Path.Combine(temp, "batch");
            var fresh = Execute(root, dir, null, false);
            Check("six teacher worlds and independent replay", fresh.Runs.Length == 6 &&
                Encode(fresh) == Encode(Execute(root, dir, null, true)));
            Check("logged both feedback directions", fresh.Effects.FeedbackA.Action > 0 &&
                fresh.Effects.FeedbackB.Action > 0 && fresh.Effects.NeuralWindows == 0);
            using (var viewer = new TwinLive(root, null))
            {
                Check("viewer waits on first frame", !viewer.Pump(true) && viewer.Ready && viewer.Frame.Tick == 0);
                var reference = File.ReadAllLines(Path.Combine(dir, "Both", "world.jsonl"));
                var shown = new List<string> { Encode(viewer.Frame) };
                viewer.Paused = false;
                for (int i = 0; i < PairSteps; i++)
                {
                    if (!viewer.Pump(true)) throw new InvalidDataException("Teacher viewer stalled");
                    shown.Add(Encode(viewer.Frame));
                    if (i != Exploration.WindowSteps - 1) continue;
                    viewer.Paused = true;
                    var firstWindow = viewer.Latest;
                    Check("viewer buffers the next pair while paused", !viewer.Pump(true) &&
                        viewer.Frame.Tick == Exploration.WindowSteps && viewer.Latest == firstWindow);
                    viewer.Paused = false;
                }
                Check("viewer reproduces the teacher Both flight", viewer.Finished && reference.SequenceEqual(shown));
            }
            using (var free = new TwinLive(root, null, free: true))
            {
                var reference = File.ReadAllLines(Path.Combine(dir, "Both", "world.jsonl"));
                var observed = TwinObservation.Start(free.Frame);
                free.Paused = false;
                bool same = true;
                for (int k = 1; k <= 60 * 120; k++)
                {
                    if (!free.Pump(true)) throw new InvalidDataException("Free viewer stalled");
                    if (k <= PairSteps)
                        same &= Encode(free.Frame with { End = k == PairSteps ? OpenEnd.Complete : null }) == reference[k];
                    observed = observed.Next(free.Frame, free.Latest!);
                }
                Check("free viewer preserves the short Both flight and continues it", same &&
                    free.Frame.Tick == 7200 && free.Finished && !free.Pump(true) && free.Frame.End == OpenEnd.Complete);
                Check("free viewer records the swept minimum and loss of sight",
                    Math.Abs(observed.Minimum - 16.80591) < .001 && Math.Abs(observed.Seconds - 4.76449) < .001 &&
                    observed.A.LostTick == 570 && observed.B.LostTick == 552 && !observed.A.Visible && !observed.B.Visible &&
                    observed.A.Returns == 0 && observed.B.Returns == 0 && !TwinObservation.Approaching(free.Frame));
                var request = free.Latest![0].Request with { Sense = left };
                var seen = observed.A.Observe(request).Observe(request);
                Check("observer counts a new sighting once", seen.Returns == 1 && seen.LostTick == observed.A.LostTick);
            }
            void Replay() => Execute(root, dir, null, true);
            string summary = Path.Combine(dir, "summary.json");
            string metrics = Path.Combine(dir, "resources.json");
            var resources = JsonSerializer.Deserialize<Resources>(File.ReadAllText(metrics), Json)!;
            void EditResource(Resources value)
            {
                File.WriteAllText(metrics, Encode(value));
                File.WriteAllText(summary, Encode(fresh with { ResourceHash = Hash(metrics) }));
            }
            EditResource(resources with { Alive = 1 });
            Reject("residual process after rehash", "worker evidence", Replay);
            var original = resources.Trials[Trial.Blind];
            resources.Trials[Trial.Blind] = original with { Speed = original.Speed * 2 };
            EditResource(resources);
            Reject("forged speed after rehash", "measurements", Replay);
            resources.Trials[Trial.Blind] = original;
            EditResource(resources);
            var first = fresh.Runs[0];
            void Replace(Receipt r) => File.WriteAllText(summary, Encode(fresh with { Runs = [r, .. fresh.Runs[1..]] }));
            Replace(first with { Id = first.Id with { B = first.Id.A } });
            Reject("shared session", "identity", Replay);
            string file = Path.Combine(dir, "Blind", "A.jsonl");
            var lines = File.ReadAllLines(file);
            var cmd = JsonSerializer.Deserialize<Sample>(lines[0], Json)!;
            File.WriteAllLines(file, new[] { Encode(cmd with { View = EncounterScene.View(left) }) }.Concat(lines.Skip(1)));
            Replace(first with { A = Hash(file) });
            Reject("hidden marker forged after rehash", "replay mismatch", Replay);
            File.WriteAllLines(file, lines.Skip(1));
            Replace(first with { A = Hash(file) });
            Reject("dropped window after rehash", "replay mismatch", Replay);
            File.WriteAllLines(file, lines);
            Replace(first);
            string timeline = Path.Combine(dir, "Blind", "world.jsonl");
            var frames = File.ReadAllLines(timeline);
            var frame = JsonSerializer.Deserialize<Frame>(frames[1], Json)!;
            frames[1] = Encode(frame with { B = null });
            File.WriteAllLines(timeline, frames);
            Replace(first with { World = Hash(timeline) });
            Reject("half-frame after rehash", "replay mismatch", Replay);
        }
        finally { Directory.Delete(temp, true); }
        return count;
    }
}
