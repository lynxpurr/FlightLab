using FlightLab;
using System.Numerics;
using static ExplorationBatch;

static partial class CompanionBatch
{
    static void CheckStageBoundaries(Action<string, bool> check, Action<string, string, Action> reject)
    {
        Sample both = new(true, true), a = new(true, false), b = new(false, true), cache = new(false, false, true, true);
        static Events Run(Sample[] rows, OpenEnd end = OpenEnd.Complete, int tail = 0) =>
            Timeline(rows, rows.Length * 6 + tail, end);
        var gap = Enumerable.Repeat(cache, 20).ToArray();
        var seen = Enumerable.Repeat(both, 20).ToArray();
        Sample[] positive = [both, .. gap, .. seen];
        check("independent onset, last sample, confirmation and zero-delay return",
            Run(positive) is { FirstMutual: (0, 0, 6), Separation: (6, 120, 126), After: { A: 126, B: 126,
                DelayMutual: 0, RemainingWindows: 20 }, Reunion: (126, 240, 246), ReunionDelay: 120, Scored: true,
                A: { FirstRecall: 6, Lost: 6, Returned: 126, Recall: [{ Windows: 20 }] } });
        check("asynchronous or one-sided discovery is not mutual",
            Run([a, b]) is { Discovery: "Asynchronous", After: null } && Run([b]).Discovery == "BOnly" &&
            Run([default]).Discovery == "Neither" && Run([a, b, both]).FirstMutual?.Start == 12);
        check("19-window absence, reset on a single bit, and no invented tail",
            Run([both, .. gap[..19], a, .. gap[..19]], OpenEnd.Boundary, 5).Separation == null &&
            Run([both, .. gap[..19], a, .. gap]).Separation == new Milestone(126, 240, 246) &&
            Run(positive[..^1], OpenEnd.Contact, 5) is { Reunion: null, Progress: "ShortMutual",
                After: { RemainingWindows: 19, RemainingSteps: 119, LongestMutualWindows: 19 } });
        check("transient and asynchronous returns and a second loss",
            Run([both, .. gap, a, b]) is { Progress: "AsynchronousReturn", After: { DelayA: 0, DelayB: 6, Mutual: null } } &&
            Run([both, .. gap, a, both, b, .. seen]) is { After: { Mutual: 132, LongestMutualWindows: 20 },
                Reunion: { Start: 144 }, A.Visible.Length: 3 } &&
            Run([both, .. gap, default]) is { After: { DelayA: null, DelayB: null, RemainingWindows: 1 } });
        check("contact retains confirmed events but vetoes score", Run(positive, OpenEnd.Contact, 4) is
            { Progress: "StoppedAfterReunion", Reunion.Confirmed: 246, Scored: false });
        reject("technical stop cannot score", "technical", () => Run(positive, OpenEnd.Fault));
        reject("partial window presented as complete", "inconsistent", () => Timeline(positive, 245, OpenEnd.Contact));
        reject("cache cannot claim visibility", "inconsistent", () => Run([both with { RecallA = true }]));

        var pose = PairPose.Capture(Flight.Level());
        PairPose At(float angle, float offset) => pose with { Position = pose.Position + Vector3.UnitX * offset,
            Attitude = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle * Flight.Rad) };
        List<PairFrame> Frames(float x, float y, float d) => Enumerable.Range(0, 847)
            .Select(i => new PairFrame(i, At(x, 0), At(y, d), default, null)).ToList();
        var frames = Frames(179, -179, 250);
        check("heading wrap and inclusive 600 intervals after confirmation",
            Maintain(frames, 246, OpenEnd.Complete) == new Maintenance(246, 846, 246, 600, true) &&
            Maintain(frames, 0, OpenEnd.Complete).LongestSteps == 846 &&
            !Maintain(frames, 247, OpenEnd.Complete).Sustained && !Maintain(frames, 246, OpenEnd.Contact).Sustained);
        // Assert equality on the measured headings. A nominal 0/15 pair
        // round-trips through float quaternions as slightly over 15 degrees.
        var limit = Frames(90, 105, 60)[0];
        check("measured heading equality", Math.Abs(TwinObservation.Heading(limit.A) -
            TwinObservation.Heading(limit.B)) == HeadingDegrees);
        check("distance and angle limits agree with registered score",
            new[] { (90f, 105f, 60f, true), (-1f, 1f, 250f, true), (0f, 15.01f, 60f, false),
                (0f, 0f, 59.99f, false), (0f, 0f, 250.01f, false) }.All(p =>
            {
                var path = Frames(p.Item1, p.Item2, p.Item3);
                return Maintain(path, 0, OpenEnd.Complete).Sustained == p.Item4 &&
                    Together(path, OpenEnd.Complete).Sustained == p.Item4;
            }));
        var track = new Trace(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), frames[0]);
        track.Frames.AddRange(frames.Skip(1));
        track.Frames[^1] = track.Frames[^1] with { End = OpenEnd.Complete };
        check("post-reunion audit separates frames and intervals",
            InspectPost("fixture", track, 246, Maintain(track.Frames, 246, OpenEnd.Complete)) is
                { Frames: 601, InBand: 601, Aligned: 601, Joint: 601, LongestSteps: 600 });
        check("terminal test needs 601 endpoints and the observed suffix",
            Terminal("fixture", track, 246) is { TerminalSteps: 600, MeetsLimit: true } &&
            Terminal("fixture", track, 247) is { TerminalSteps: 599, MeetsLimit: false } &&
            Terminal("fixture", track, 847) is { Spans: null, MeetsLimit: false });
        track.Frames[^1] = track.Frames[^1] with { End = OpenEnd.Contact };
        check("contact vetoes an otherwise complete terminal interval",
            Terminal("fixture", track, 246) is { TerminalSteps: 600, MeetsLimit: false });
        frames[400] = frames[400] with { B = At(-179, 251) };
        check("one bad endpoint breaks both adjacent intervals", Maintain(frames, 0, OpenEnd.Complete) is
            { LongestStart: 401, LongestSteps: 445, Confirmed: null });
    }

    static void CheckStageEvidence(string root, string dir, StudyPlan plan, Index index, Episode[] runs,
        Action<string, bool> check, Action<string, string, Action> reject)
    {
        check("masked control and mirror pairing in stage report", Assess(runs[5]) is
            { Outcome: "Masked", Events.After: null, AfterReunion: null } &&
            PairName(Layout.Development[1]) == "Original" && PairName(HoldoutPlan().Layouts[1]) == "H01");
        var run = runs[0];
        var file = Path.Combine(dir, run.Case.Name() + ".jsonl");
        var rows = File.ReadAllLines(file);
        void Tamper(string name, IEnumerable<string> changed)
        {
            File.WriteAllLines(file, changed);
            var saved = index with { Runs = [index.Runs[0] with { Hash = Hash(file) }, .. index.Runs[1..]] };
            reject($"rehashed {name}", "replay mismatch", () => ClosedLoop(root,
                new StudyRun(dir, plan, Fixture(), saved, null, null), run.Case));
        }
        Tamper("missing control window", rows.Take(1).Concat(rows.Skip(8 + 1)));
        Tamper("duplicate decision", rows.Take(2).Concat(rows.Skip(1)));
        Tamper("reordered windows", [rows[0], .. rows[9..17], .. rows[1..9], .. rows[17..]]);
        Tamper("swapped seat", [rows[0], rows[2], rows[1], .. rows[3..]]);
        var a = run.Run.A[0];
        var q = a.Request;
        var other = q.Sense.Other with { Visible = !q.Sense.Other.Visible };
        var forged = a with { Request = q with { Sense = q.Sense with { Other = other } } };
        Tamper("invented raw marker", [rows[0], Encode(forged), .. rows[2..]]);
        Tamper("truncated final frame", rows.SkipLast(1));
        File.WriteAllText(Path.Combine(dir, "summary.json"), Encode(index));
        reject("wrong batch for stages", "Expected MA-04", () => StageIndex(dir, "holdout"));
        string output = Path.Combine(dir, "results.json");
        File.WriteAllText(output, Encode(new { Steps = 1 }));
        reject("rehashed false result", "results differ", () =>
            CheckResults(output, index with { ResultsHash = Hash(output) }, Encode(Outcome(run))));
        string report = Path.Combine(dir, "report");
        Directory.CreateDirectory(report);
        File.WriteAllText(Path.Combine(report, "flights.json"), "[]");
        reject("forged stage table", "report differs", () =>
            ReportFiles(root, "stages", report, new() { ["flights.json"] = new[] { Assess(run) } }));
    }
}
