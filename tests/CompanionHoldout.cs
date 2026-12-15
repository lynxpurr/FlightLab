using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    const int RequiredGain = 2, TogetherSteps = 600;
    const int NearM = 60, FarM = 250, HeadingDegrees = 15;

    static StudyPlan HoldoutPlan()
    {
        var starts = (from d in new[] { 275, 465 }
                      from s in new[] { -85, 30 }
                      from h in new[] { 38, 53 }
                      select (d, s, h)).Select((p, i) => new Layout($"H{i + 1:00}", p.d, p.s, p.h, false));
        var layouts = starts.SelectMany(l => new[] { l, l with { Name = l.Name + "Mirror", Mirror = true } }).ToArray();
        if (layouts.Any(x => Layout.Development.Concat(ExtraLayouts()).Any(y =>
                (x.Offset, x.Stagger, x.Heading) == (y.Offset, y.Stagger, y.Heading))))
            throw new InvalidDataException("MA-04 holdout overlaps development");
        var plan = DualPlan(layouts, "holdout");
        return plan with { Control = plan.Control +
            $"; Neural Dual Both minus Off, both orientations, gain >= {RequiredGain}/8, no new contact/boundary" +
            $"; secondary {NearM}..{FarM} m, heading <= {HeadingDegrees} deg, {TogetherSteps} intervals and complete" };
    }

    sealed record Duration(int LongestSteps, bool Sustained);
    static Duration Together(IEnumerable<PairFrame> frames, OpenEnd end)
    {
        int prior = -2, length = 0, longest = 0;
        foreach (var f in frames)
        {
            float distance = Vector3.Distance(f.A.Position, f.B.Position);
            float angle = Math.Abs(TwinObservation.Heading(f.A) - TwinObservation.Heading(f.B));
            if (distance is < NearM or > FarM || Math.Min(angle, 360 - angle) > HeadingDegrees) continue;
            length = prior + 1 == f.Tick ? length + 1 : 0;
            longest = Math.Max(longest, length);
            prior = f.Tick;
        }
        return new(longest, end == OpenEnd.Complete && longest >= TogetherSteps);
    }

    sealed record Orientation(string Name, bool Off, bool Both, bool NewFailure);
    sealed record Block(string Name, bool Off, bool Both, bool NewFailure);
    sealed record Score(Block[] Blocks, int Gained, int Lost, int Shared, int Neither, int AddedFailures, bool MeetsTarget);

    static Score PairedScore(List<Orientation> rows)
    {
        if (rows.Count != 16 || !rows.Select(r => r.Name).SequenceEqual(HoldoutPlan().Layouts.Select(l => l.Name)))
            throw new InvalidDataException("MA-04 incomplete holdout block");
        var blocks = rows.Chunk(2).Select(p => new Block(p[0].Name, p.All(r => r.Off),
            p.All(r => r.Both), p.Any(r => r.NewFailure))).ToArray();
        int gained = blocks.Count(b => b.Both && !b.Off), lost = blocks.Count(b => b.Off && !b.Both);
        int n = rows.Count(r => r.NewFailure);
        return new(blocks, gained, lost, blocks.Count(b => b.Off && b.Both),
            blocks.Count(b => !b.Off && !b.Both), n, gained - lost >= RequiredGain && n == 0);
    }
}
