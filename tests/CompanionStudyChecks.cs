using FlightLab;
using static ExplorationBatch;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    // No data or subprocess is required for these protocol checks. The fixture
    // can drive only local direct controls; it never supplies neural counts.
    static Baseline Fixture() => new(new([.4, 0, -.3, 0, .1], [.48, 0, 0, .05, 0]),
        [], new(), new("synthetic", "", ""), new());

    static void CheckRoles(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        var dir = Directory.CreateTempSubdirectory("flightlab-roles-");
        try
        {
            var layout = Layout.Original;
            var test = RoleCases(layout, B).Where(c => c.Driver == Driver.Direct).ToArray();
            var plan = RolePlan() with { Cases = test.Select(c => c.Name()).ToArray() };
            StudyRun Start(Index? saved) => new(dir.FullName, plan, Fixture(), saved, null, null);
            var live = Start(null);
            var baseline = ClosedLoop(root, live, test[0]);
            var on = ClosedLoop(root, live, test[1]);
            reject("wrong companion reference", "pre-recorded", () => ClosedLoop(root, live, test[2], on));
            var offTrack = ClosedLoop(root, live, test[2], baseline);
            var onTrack = ClosedLoop(root, live, test[3], baseline);
            check("unmodified replay matches both live aircraft", baseline.Run.Frames.SequenceEqual(offTrack.Run.Frames) &&
                offTrack.Run.A.Count == 0 && offTrack.Run.B.Count == 1200);
            check("memory changes only controlled track against a frozen peer",
                onTrack.Run.Frames.Zip(baseline.Run.Frames).All(p => p.First.A == p.Second.A) &&
                onTrack.Run.Frames[^1].B.Position != baseline.Run.Frames[^1].B.Position &&
                onTrack.Run.B.Any(d => d.History is { Age: > 0 }));
            var index = new Index("roles", "", live.Entries.ToArray(), "");
            var verify = Start(index);
            var source = ClosedLoop(root, verify, test[0]);
            ClosedLoop(root, verify, test[1]);
            ClosedLoop(root, verify, test[2], source);
            var replay = ClosedLoop(root, verify, test[3], source);
            check("independent replay reconstructs the scripted peer and pilot",
                replay.Run.Frames.SequenceEqual(onTrack.Run.Frames));
            string file = Path.Combine(dir.FullName, test[0].Name() + ".jsonl");
            var rows = File.ReadAllLines(file);
            rows[2] = rows[1];
            File.WriteAllLines(file, rows);
            index.Runs[0] = index.Runs[0] with { Hash = Hash(file) };
            reject("rehashed wrong seat in live study", "replay mismatch", () => ClosedLoop(root, Start(index), test[0]));
            var id = baseline.Run.Id;
            var q = baseline.Run.B[0].Request;
            File.WriteAllText(file, Encode(new LandmarkBrain.Response(id.A.ToString("N"), 0, 500, new int[18],
                0, new string('a', 64))) + "\n");
            using var log = new Evidence(dir.FullName, test[0].Name(), index.Runs[0] with { Hash = Hash(file) });
            reject("cross-seat archived neural reply", "Invalid AF-02", () => log.Reply(q, null));
        }
        finally { dir.Delete(recursive: true); }
    }
}
