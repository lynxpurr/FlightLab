using FlightLab;

static partial class ExplorationBatch
{
    const string RegressionProtocol = "FLY-003/af-04-regression-v2";
    const string HoldoutProtocol = "FLY-003/af-04-holdout-v2";
    const int MinimumGain = 2;
    const string VariantPlanHash = "EDC9B71698F7169E31400BB56541A049333AF58919CC1FEC30CC0DB3255741A1";

    static AvoidLayout[] CrossingHoldout()
    {
        var geometries = from f in new[] { 540, 720 } from v in new[] { 30, 40 }
                         from d in new[] { -6, 6 } select (f, v, d);
        return geometries.Select((p, i) =>
            new AvoidLayout($"X{i + 1:00}", p.d - p.f * p.v / 100f, p.f, p.v, 0, 8)).ToArray();
    }

    static AvoidCase[] VariantPlan(string protocol)
    {
        var layouts = protocol switch
        {
            RegressionProtocol => AvoidLayout.All,
            HoldoutProtocol => CrossingHoldout(),
            _ => throw new InvalidDataException("Unknown AF-04 variant plan")
        };
        return (from layout in layouts from h in new[] { 15, -15 }
                from variant in Enum.GetValues<VisualVariant>()
                from driver in new[] { Pilot.Direct, Pilot.Neural }
                from view in Enum.GetValues<ViewMode>()
                select new AvoidCase(layout, h, driver, view) { Variant = variant }).ToArray();
    }

    sealed record VariantBlock(string Layout, bool Original, bool Candidate, int NewFailures);
    sealed record VariantScore(VisualVariant Variant, VariantBlock[] Blocks, int Gained, int Lost,
        int Shared, int Neither, int AddedFailures, bool MeetsTarget);

    static VariantScore ScoreVariant(VisualVariant variant, IReadOnlyDictionary<AvoidCase, OpenEnd> ends)
    {
        var blocks = new List<VariantBlock>();
        foreach (var layout in CrossingHoldout())
        {
            bool original = true, candidate = true;
            int added = 0;
            foreach (int heading in new[] { 15, -15 })
            {
                var c = new AvoidCase(layout, heading, Pilot.Neural, ViewMode.Full);
                OpenEnd End(AvoidCase key) => ends.TryGetValue(key, out var result) &&
                    result is OpenEnd.Complete or OpenEnd.Contact or OpenEnd.Boundary ? result :
                    throw new InvalidDataException("AF-04 missing or invalid primary result");
                var baseline = End(c);
                var test = End(c with { Variant = variant });
                original &= baseline == OpenEnd.Complete;
                candidate &= test == OpenEnd.Complete;
                if (test != OpenEnd.Complete && test != baseline) added++;
            }
            blocks.Add(new(layout.Name, original, candidate, added));
        }
        int gained = blocks.Count(b => !b.Original && b.Candidate);
        int lost = blocks.Count(b => b.Original && !b.Candidate);
        int failures = blocks.Sum(b => b.NewFailures);
        return new(variant, blocks.ToArray(), gained, lost, blocks.Count(b => b.Original && b.Candidate),
            blocks.Count(b => !b.Original && !b.Candidate), failures, gained - lost >= MinimumGain && failures == 0);
    }
}
