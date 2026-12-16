using FlightLab;
using System.Security.Cryptography;
using System.Text;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    // Development extension fixed before collection. Keep original and mirror
    // together for reporting, never count them as independent samples.
    static Layout[] ExtraLayouts()
    {
        Layout[] starts =
        [
            new("Near", 240, 40, 50, false),
            new("Far", 395, -60, 42, false),
            new("Staggered", 310, 120, 58, false),
            new("Shallow", 350, -20, 35, false)
        ];
        return starts.SelectMany(s => new[] { s, s with { Name = s.Name + "Mirror", Mirror = true } }).ToArray();
    }

    static IEnumerable<Condition> DualCases(Layout layout)
    {
        foreach (var driver in Enum.GetValues<Driver>())
        {
            foreach (var memory in Plan) yield return new(layout, driver, Mode.Dual, null, memory);
            yield return new(layout, driver, Mode.Blind, null, Trial.Off);
            yield return new(layout, driver, Mode.Blind, null, Trial.Both);
        }
    }

    static StudyPlan DualPlan(Layout[] layouts, string suite) => new($"FLY-004/ma-04-{suite}-v1", layouts,
        layouts.SelectMany(DualCases).Select(c => c.Name()).ToArray(),
        "Both pilots live; four memory switches; masked off/both; 20 full mutual absence then 20 mutual sight windows");

    sealed record Meeting(int? FirstMutual, int? Separated, int? Reunited, bool CompletedReunion);

    // Record the onset, not the confirmation time. Single-seat returns and a
    // partial last window cannot qualify as sustained mutual sight.
    static Meeting ObserveMeeting(IEnumerable<(bool A, bool B)> observations, OpenEnd end)
    {
        int? first = null, lost = null, again = null;
        int absent = 0, present = 0, tick = 0;
        const int required = 20;
        foreach (var (a, b) in observations)
        {
            if (a && b) first ??= tick;
            absent = !a && !b ? absent + 1 : 0;
            present = a && b ? present + 1 : 0;
            int start = tick - (required - 1) * WindowSteps;
            if (first != null && absent == required) lost ??= start;
            if (lost != null && present == required) again ??= start;
            tick += WindowSteps;
        }
        return new(first, lost, again, end == OpenEnd.Complete && again != null);
    }

    static void VerifyTwin(Episode e)
    {
        // Original MA-03 neural free flight. Match all frames and both response
        // streams after blanking only the new session IDs, as in TwinSmoke.
        static string Digest(IEnumerable<string> lines)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var line in lines) hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        var signals = from seat in Enum.GetValues<Seat>()
                      from pair in e.Run.Log(seat).Zip(e.Responses[(int)seat])
                      select Encode(new object[] { pair.First.Pulses, pair.Second with { Session = "" } });
        if (Digest(e.Run.Frames.Select(f => Encode(f))) != "92FD60BFA8F483B025A64EF393452AA790CEFA574D446AE9442655780D3E602B" ||
            Digest(signals) != "3E552D9A3D0C1A1D8C4EAB0683B3EC781B0E08C7BDCE595151EB86F9AA23D2A4")
            throw new InvalidDataException("MA-04 failed to reproduce MA-03 free neural reference");
    }

    static void Dual(string root, StudyRun study, bool holdout = false, List<SightRow>? sight = null)
    {
        var rows = new List<Orientation>();
        foreach (var layout in study.Layouts)
        {
            var runs = new Dictionary<Condition, Episode>();
            var primary = new Dictionary<Trial, (bool Reunited, OpenEnd End)>();
            foreach (var c in DualCases(layout))
            {
                var episode = ClosedLoop(root, study, c);
                runs.Add(c, episode);
                study.Inspect?.Invoke(episode);
                if (layout == Layout.Original && c is { Driver: Driver.Neural, Mode: Mode.Dual, Memory: Trial.Off })
                    VerifyTwin(episode);
                var run = episode.Run;
                var last = run.Frames[^1];
                var views = run.A.Zip(run.B, (a, b) => (a.Request.Sense.Other.Visible, b.Request.Sense.Other.Visible));
                var meeting = ObserveMeeting(views.Take(last.Tick / WindowSteps), last.End!.Value);
                sight?.Add(InspectSight(episode, meeting));
                study.Results.Add(Outcome(episode));
                study.Results.Add(new { Flight = c.Name(), Meeting = meeting });
                if (holdout)
                {
                    if (last.End is not (OpenEnd.Complete or OpenEnd.Contact or OpenEnd.Boundary))
                        throw new InvalidDataException("MA-04 technical termination");
                    study.Results.Add(new { Flight = c.Name(), Together = Together(run.Frames, last.End.Value) });
                    if (c is { Mode: Mode.Dual, Driver: Driver.Neural, Memory: Trial.Off or Trial.Both })
                        primary.Add(c.Memory, (meeting.CompletedReunion, last.End.Value));
                }
                if (c.Mode == Mode.Blind && (run.A.Concat(run.B).Any(d => d.Request.Sense.Other != default || d.History != null) ||
                    !run.Frames.SequenceEqual(runs[c with { Memory = Trial.Off }].Run.Frames)))
                    throw new InvalidDataException("MA-04 masked control changed with memory");
                foreach (var seat in Enum.GetValues<Seat>())
                {
                    if (c.Driver == Driver.Neural)
                        study.Results.Add(Contrast(episode, runs[c with { Driver = Driver.Direct }], seat));
                    if (c.Memory != Trial.Off)
                        study.Results.Add(Contrast(episode, runs[c with { Memory = Trial.Off }], seat));
                    if (c.Mode == Mode.Dual && c.Memory == Trial.Both)
                    {
                        var own = seat == Seat.A ? Trial.AOnly : Trial.BOnly;
                        var peer = seat == Seat.A ? Trial.BOnly : Trial.AOnly;
                        study.Results.Add(Contrast(episode, runs[c with { Memory = own }], seat));
                        study.Results.Add(Contrast(episode, runs[c with { Memory = peer }], seat));
                    }
                }
            }
            PlotGroup(study, runs);
            if (holdout)
            {
                var off = primary[Trial.Off];
                var both = primary[Trial.Both];
                rows.Add(new(layout.Name, off.Reunited, both.Reunited, both.End != OpenEnd.Complete && both.End != off.End));
            }
        }
        if (holdout) study.Results.Add(new { Holdout = PairedScore(rows) });
    }
}
