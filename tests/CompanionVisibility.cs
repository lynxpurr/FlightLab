using FlightLab;
using static FlightLab.PairClock;

static partial class CompanionBatch
{
    // Post-hoc diagnosis of the Shallow contact. Keep the original layouts
    // batch intact and repeat its two memory-off references in each block.
    static IEnumerable<Condition> VisibilityCases(Layout layout) =>
        from driver in Enum.GetValues<Driver>()
        from mode in new[] { Mode.Blind, Mode.ASees, Mode.BSees, Mode.Dual }
        select new Condition(layout, driver, mode, null, Trial.Off);

    static StudyPlan VisibilityPlan()
    {
        var starts = ExtraLayouts().Where(l => l.Name is "Shallow" or "ShallowMirror").ToArray();
        return new("FLY-004/ma-04-visibility-v1", starts, starts.SelectMany(VisibilityCases).Select(c => c.Name()).ToArray(),
            "Shallow post-hoc; memory off; neither, A, B, both observe; compare on the common prefix through first termination");
    }

    static void Visibility(string root, StudyRun study)
    {
        foreach (var layout in study.Layouts)
        {
            var runs = new Dictionary<Condition, Episode>();
            foreach (var c in VisibilityCases(layout))
            {
                var episode = ClosedLoop(root, study, c);
                runs.Add(c, episode);
                study.Inspect?.Invoke(episode);
                study.Results.Add(Outcome(episode));
                foreach (var seat in Enum.GetValues<Seat>())
                {
                    if (episode.Run.Log(seat).Any(d => d.History != null ||
                        !c.Sees(seat) && d.Request.Sense.Other != default))
                        throw new InvalidDataException("MA-04 visibility intervention leaked");
                    if (c.Driver == Driver.Neural)
                        study.Results.Add(Contrast(episode, runs[c with { Driver = Driver.Direct }], seat));
                    if (c.Mode != Mode.Blind)
                    {
                        var blind = runs[c with { Mode = Mode.Blind }];
                        if (!c.Sees(seat) && episode.Run.Frames.Zip(blind.Run.Frames)
                            .Any(p => p.First.At(seat) != p.Second.At(seat)))
                            throw new InvalidDataException("MA-04 masked pilot changed");
                        study.Results.Add(Contrast(episode, blind, seat));
                    }
                    if (c.Mode == Mode.Dual)
                    {
                        study.Results.Add(Contrast(episode, runs[c with { Mode = Mode.ASees }], seat));
                        study.Results.Add(Contrast(episode, runs[c with { Mode = Mode.BSees }], seat));
                    }
                }
            }
            PlotGroup(study, runs);
        }
    }
}
