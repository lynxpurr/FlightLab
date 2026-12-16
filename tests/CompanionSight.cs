using FlightLab;
using System.Numerics;
using System.Text.Json;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    // Observer-only classification of the AF-02 marker. Check against both
    // recorded raw bits on every complete window. Do not consult the cache.
    enum Sight { Masked, Distant, Behind, Azimuth, Elevation, Visible }
    sealed record LineOfSight(Sight Status, float? AzimuthDegrees);
    sealed record Interval(int Start, int Windows, Sight A, Sight B);
    sealed record ClosestAngle(int Tick, float A, float B, float DistanceM);
    sealed record SightRow(string Name, OpenEnd End, int Steps, string Outcome, Meeting Meeting,
        int SeenA, int SeenB, int Mutual, int RecallA, int RecallB, int? ExamineFrom,
        ClosestAngle? SmallestMaximumAngle, List<Interval> Intervals);

    static LineOfSight InspectMarker(PairPose self, PairPose other, bool enabled)
    {
        if (!enabled) return new(Sight.Masked, null);
        var delta = other.Position - self.Position;
        if (delta.LengthSquared() > 850 * 850) return new(Sight.Distant, null);
        var v = Vector3.Transform(delta, Quaternion.Conjugate(self.Attitude));
        float az = MathF.Abs(MathF.Atan2(v.X, -v.Z));
        float elevation = MathF.Abs(MathF.Atan2(v.Y, MathF.Sqrt(v.X * v.X + v.Z * v.Z)));
        var status = v.Z >= 0 ? Sight.Behind : az > 60 * Flight.Rad ? Sight.Azimuth :
            elevation > 30 * Flight.Rad ? Sight.Elevation : Sight.Visible;
        return new(status, elevation <= 30 * Flight.Rad ? az / Flight.Rad : null);
    }

    static SightRow InspectSight(Episode episode, Meeting meeting) =>
        InspectSight(episode.Run, meeting, episode.Case.Sees(Seat.A), episode.Case.Sees(Seat.B), episode.Case.Name());

    static SightRow InspectSight(Trace run, Meeting meeting, bool seeA, bool seeB, string name)
    {
        var last = run.Frames[^1];
        int? start = meeting.FirstMutual == null ? 0 : meeting.Separated;
        ClosestAngle? closest = null;
        var intervals = new List<Interval>();
        int seenA = 0, seenB = 0, mutual = 0, recallA = 0, recallB = 0;
        for (int i = 0; i < last.Tick / WindowSteps; i++)
        {
            var frame = run.Frames[i * WindowSteps];
            var a = InspectMarker(frame.A, frame.B, seeA);
            var b = InspectMarker(frame.B, frame.A, seeB);
            bool rawA = run.A[i].Request.Sense.Other.Visible, rawB = run.B[i].Request.Sense.Other.Visible;
            if ((a.Status == Sight.Visible) != rawA || (b.Status == Sight.Visible) != rawB)
                throw new InvalidDataException($"MA-04 marker mismatch {name} tick {frame.Tick}");
            if (rawA) seenA++;
            if (rawB) seenB++;
            if (rawA && rawB) mutual++;
            if (run.A[i].History?.Age > 0) recallA++;
            if (run.B[i].History?.Age > 0) recallB++;
            if (intervals.Count > 0 && intervals[^1].A == a.Status && intervals[^1].B == b.Status)
                intervals[^1] = intervals[^1] with { Windows = intervals[^1].Windows + 1 };
            else intervals.Add(new(frame.Tick, 1, a.Status, b.Status));

            // A descriptive angle on the recorded track, not a wider-FOV flight.
            if (frame.Tick >= start && a.AzimuthDegrees is float x && b.AzimuthDegrees is float y &&
                (closest == null || Math.Max(x, y) < Math.Max(closest.A, closest.B)))
                closest = new(frame.Tick, x, y, Vector3.Distance(frame.A.Position, frame.B.Position));
        }
        string outcome = last.End != OpenEnd.Complete ? last.End.ToString()! :
            !seeA && !seeB ? "Masked" : meeting.FirstMutual == null ? "NeverMutual" :
            meeting.Separated == null ? "NeverSeparated" : meeting.CompletedReunion ? "Reunited" : "NoReunion";
        return new(name, last.End!.Value, last.Tick, outcome, meeting,
            seenA, seenB, mutual, recallA, recallB, start, closest, intervals);
    }

    public static void SightReport(string root, string target, string source)
    {
        string dir = Path.GetFullPath(target);
        var index = ReadIndex(dir);
        if (index.Stage is not ("dual" or "layouts" or "holdout"))
            throw new InvalidDataException("Expected a dual, layouts or holdout archive");
        var model = BaselineForPair(root, Path.GetFullPath(source), null);
        var rows = new List<SightRow>();
        StudyPass(root, index.Stage, dir, model, index, false, sight: rows);
        if (rows.Count != index.Runs.Length) throw new InvalidDataException("Incomplete MA-04 sight report");
        string folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-ma04-sight-{Guid.NewGuid():N}")).FullName;
        string file = Path.Combine(folder, "sight.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Format = "FLY-004/ma-04-sight-v1", index.Stage, index.PlanHash, index.ResultsHash,
            WindowSteps, Rows = rows
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        foreach (var group in rows.GroupBy(r => r.Outcome))
            Console.WriteLine($"MA-04 {group.Key}: {group.Count()} flights");
        Console.WriteLine($"PASS MA-04 sight: {file}");
    }
}
