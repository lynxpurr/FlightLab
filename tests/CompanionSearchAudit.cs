using FlightLab;
using System.Numerics;

static partial class CompanionBatch
{
    sealed record PostMeeting(string Key, OpenEnd End, int From, int Frames, int InBand, int Aligned, int Joint,
        float? BestHeadingInBand, float? NearestAlignedM, int LongestSteps);
    sealed record FixedComparison(string LastSide, string Fixed, int CommonFrames, int? FirstDifferentSample,
        int? FirstDifferentAction, int? FirstDifferentFrame, bool SameFlight);

    // Inspect all frames starting at confirmation, even when the score
    // will be vetoed by a later contact. A frame is not a flown interval.
    static PostMeeting InspectPost(string key, Trace run, int from, Maintenance maintenance)
    {
        int band = 0, aligned = 0, joint = 0;
        float? bestHeading = null, nearest = null;
        foreach (var frame in run.Frames.Skip(from))
        {
            float distance = Vector3.Distance(frame.A.Position, frame.B.Position);
            float angle = Math.Abs(TwinObservation.Heading(frame.A) - TwinObservation.Heading(frame.B));
            angle = Math.Min(angle, 360 - angle);
            if (distance is >= NearM and <= FarM)
            {
                band++;
                if (bestHeading == null || angle < bestHeading) bestHeading = angle;
                if (angle <= HeadingDegrees) joint++;
            }
            if (angle <= HeadingDegrees)
            {
                aligned++;
                if (nearest == null || distance < nearest) nearest = distance;
            }
        }
        if (maintenance.LongestSteps > 0 && joint <= maintenance.LongestSteps)
            throw new InvalidDataException("MA-04 inconsistent post-reunion intervals");
        return new(key, run.Frames[^1].End!.Value, from, run.Frames.Count - from, band, aligned, joint,
            bestHeading, nearest, maintenance.LongestSteps);
    }

    // Compare the two independently flown controls only after termination.
    // Do not use the more favourable sign to compute any fixed-policy score.
    static FixedComparison CompareFixed(SearchCase last, Trace basis, SearchCase control, Trace test)
    {
        if (last.Assist != Assist.LastSide || last.Switch != Trial.Both ||
            control.Assist is not (Assist.FixedLeft or Assist.FixedRight) || last with { Assist = control.Assist } != control)
            throw new InvalidDataException("Mismatched MA-04 fixed comparison");
        int common = Math.Min(basis.Frames.Count, test.Frames.Count);
        int? sample = null, action = null, frame = null;
        for (int i = 0; i < common; i++)
            if (basis.Frames[i] != test.Frames[i]) { frame = i; break; }
        for (int i = 0; i < Math.Min(basis.A.Count, test.A.Count); i++)
        {
            void Check(Decision a, Decision b)
            {
                if (!a.Signal.SequenceEqual(b.Signal)) sample ??= a.Request.Tick;
                if (a.Applied != b.Applied) action ??= a.Request.Tick + 1;
            }
            Check(basis.A[i], test.A[i]);
            Check(basis.B[i], test.B[i]);
        }
        bool same = basis.Frames.Count == test.Frames.Count && sample == null && action == null && frame == null;
        return new(last.Key, control.Key, common, sample, action, frame, same);
    }
}
