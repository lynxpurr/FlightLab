using FlightLab;
using static ExplorationBatch;
using static FlightLab.Seat;

static partial class CompanionBatch
{
    // No data or subprocess is required for these protocol checks. The fixture
    // can drive only local direct controls; it never supplies neural counts.
    static Baseline Fixture() => new(new([.4, 0, -.3, 0, .1], [.48, 0, 0, .05, 0]),
        [], new(), new("synthetic", "", ""), new());

    static void CheckDual(string root, Action<string, bool> check, Action<string, string, Action> reject)
    {
        static IEnumerable<(bool, bool)> Views(bool seen, int windows) => Enumerable.Repeat((seen, seen), windows);
        var gap = Views(true, 1).Concat(Views(false, 20));
        var positive = gap.Concat(Views(true, 20));
        check("mutual return needs twenty windows in both phases",
            ObserveMeeting(positive, OpenEnd.Complete) == new Meeting(0, 6, 126, true) &&
            ObserveMeeting(gap.Concat(Views(true, 19)), OpenEnd.Complete).Reunited == null &&
            ObserveMeeting(Views(true, 1).Concat(Views(false, 19)).Concat(Views(true, 20)), OpenEnd.Complete).Separated == null);
        check("one-sided returns and termination are separate outcomes",
            !ObserveMeeting(positive, OpenEnd.Contact).CompletedReunion &&
            ObserveMeeting(gap.Concat(Enumerable.Repeat((true, false), 24)), OpenEnd.Complete).Reunited == null &&
            ObserveMeeting(Views(false, 30).Concat(Views(true, 25)), OpenEnd.Complete).Separated == null);
        var plan = DualPlan(Layout.Development, "dual");
        check("all driver, mask, role and mirror pairs are distinct", plan.Cases.Distinct().Count() == 24);
        var extra = StudyProtocol("layouts");
        check("four disjoint development starts with mirrors and full controls",
            extra.Cases.Distinct().Count() == 96 && !extra.Cases.Intersect(plan.Cases).Any() &&
            extra.Layouts.GroupBy(l => (l.Offset, l.Stagger, l.Heading)).Count() == 4 &&
            extra.Layouts.Chunk(2).All(pair => pair.Length == 2 && pair[0] with
                { Mirror = true, Name = pair[0].Name + "Mirror" } == pair[1]));
        var dir = Directory.CreateTempSubdirectory("flightlab-dual-");
        try
        {
            var visibility = VisibilityPlan();
            var masks = VisibilityCases(visibility.Layouts[0]).Where(c => c.Driver == Driver.Direct).ToArray();
            check("post-hoc visibility matrix keeps memory off and controls each seat",
                visibility.Cases.Distinct().Count() == 16 && masks.All(c => c.Memory == Trial.Off) &&
                masks.Select(c => (c.Sees(A), c.Sees(B))).SequenceEqual(
                    new[] { (false, false), (true, false), (false, true), (true, true) }));
            var views = visibility with { Cases = masks.Select(c => c.Name()).ToArray() };
            var input = new StudyRun(dir.FullName, views, Fixture(), null, null, null);
            var recorded = masks.Select(c => ClosedLoop(root, input, c)).ToArray();
            var receipt = new Index("visibility", "", input.Entries.ToArray(), "");
            var replay = new StudyRun(dir.FullName, views, Fixture(), receipt, null, null);
            check("visibility changes only the selected local sensor and reproduces through termination",
                masks.Select((c, i) =>
                {
                    var trace = ClosedLoop(root, replay, c).Run;
                    var masked = recorded[0].Run;
                    return trace.Frames.SequenceEqual(recorded[i].Run.Frames) &&
                        trace.A.Any(d => d.Request.Sense.Other.Visible) == c.Sees(A) &&
                        trace.B.Any(d => d.Request.Sense.Other.Visible) == c.Sees(B) &&
                        trace.Frames.Zip(masked.Frames).All(p =>
                            (c.Sees(A) || p.First.A == p.Second.A) && (c.Sees(B) || p.First.B == p.Second.B));
                }).All(ok => ok));
            var layout = Layout.Development[1];
            var cases = DualCases(layout).Where(c => c.Driver == Driver.Direct).ToArray();
            var local = plan with { Cases = cases.Select(c => c.Name()).ToArray() };
            var study = new StudyRun(dir.FullName, local, Fixture(), null, null, null);
            var runs = cases.Select(c => ClosedLoop(root, study, c)).ToArray();
            check("masked inputs never create a history", runs[4].Run.Frames.SequenceEqual(runs[5].Run.Frames) &&
                runs[5].Run.A.Concat(runs[5].Run.B).All(d => d.History == null && d.Request.Sense.Other == default));
            check("independent slots with both pilots active", runs[1].Run.A.Any(d => d.History?.Age == 20) &&
                runs[1].Run.B.All(d => d.History == null) && runs[2].Run.B.Any(d => d.History?.Age == 20) &&
                runs[2].Run.A.All(d => d.History == null));
            var index = new Index("dual", "", study.Entries.ToArray(), "");
            var verify = new StudyRun(dir.FullName, local, Fixture(), index, null, null);
            check("independent physics for every direct dual condition", cases.Select((c, i) =>
                ClosedLoop(root, verify, c).Run.Frames.SequenceEqual(runs[i].Run.Frames)).All(same => same));
            var id = index.Runs[0].Id;
            index.Runs[0] = index.Runs[0] with { Id = id with { B = id.A } };
            reject("shared dual session", "session", () => ClosedLoop(root,
                new StudyRun(dir.FullName, local, Fixture(), index, null, null), cases[0]));
        }
        finally { dir.Delete(recursive: true); }
    }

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
