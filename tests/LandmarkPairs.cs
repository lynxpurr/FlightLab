using System.Numerics;
using System.Text;
using static FlightLab.Exploration;
using FlightLab;

static partial class ExplorationBatch
{
    static void CompareCounts(List<Trace> traces)
    {
        int windows = 0, unequal = 0, matched = 0, total = 0;
        foreach (var a in traces.Where(t => t.Run.Case.Driver == Pilot.Neural))
        {
            var trial = a.Run.Case;
            var b = traces.Single(t => t.Run.Case == (trial with { Driver = Pilot.Direct }));
            total++;
            windows += a.Decisions.Count;
            unequal += a.Decisions.Count(s => !s.Pulses.SequenceEqual(s.Brain!.Counts));
            var common = a.Decisions.Zip(b.Decisions).TakeWhile(p => p.First.Pulses.SequenceEqual(p.Second.Pulses));
            var first = common.FirstOrDefault(p => !p.First.Pulses.SequenceEqual(p.First.Brain!.Counts)).First;
            bool same = a.Decisions.Select(s => s.Applied).SequenceEqual(b.Decisions.Select(s => s.Applied)) &&
                a.Positions.SequenceEqual(b.Positions);
            if (same) matched++;
            if (!same && first == null) throw new InvalidDataException("AF-02 diverged before the first count difference");
            if (first == null) continue;
            int channel = Enumerable.Range(0, 18).First(i => first.Pulses[i] != first.Brain!.Counts[i]);
            float distance = a.Positions.Zip(b.Positions, Vector3.Distance).Max();
            Console.WriteLine($"{trial.Name()}: first unequal count at tick {first.Request.Tick}, " +
                $"channel {channel} (zero-based) {first.Pulses[channel]} -> {first.Brain!.Counts[channel]}, " +
                $"maximum common-time separation {distance:F3} m");
        }
        Console.WriteLine($"AF-02 direct comparison: {matched}/{total} identical actions and positions, " +
            $"{unequal}/{windows} neural windows differ from their own input counts");
    }

    static void LandmarkReport(string root, List<Trace> traces, string? fingerprint)
    {
        var flights = traces.Select(t =>
        {
            var c = t.Run.Case;
            var origin = Start(c.Heading);
            float[] Project(Vector3 p) => [Vector3.Dot(p, origin.Nose), Vector3.Dot(p, origin.Right)];
            var view = LandmarkScene.Create(c.Heading, c.Layout, false);
            return new
            {
                c.Heading, c.Layout, c.Driver, t.Run.End,
                Spire = view.Spire is { } a ? Project(a) : null,
                Arch = view.Arch is { } b ? Project(b) : null,
                Path = t.Positions.Prepend(origin.Pos).Select(Project),
                Controls = t.Decisions.Select(s => new[] { s.Applied.Roll, s.Applied.Yaw }),
                Visible = t.Decisions.FirstOrDefault(s => s.View != default)?.Request.Tick,
                CountTick = t.Decisions.FirstOrDefault(s => s.Brain != null &&
                    !s.Pulses.SequenceEqual(s.Brain.Counts))?.Request.Tick
            };
        });
        string template = File.ReadAllText(Path.Combine(root, "tests", "LandmarkPage.html"));
        string dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af02-report-{Guid.NewGuid():N}")).FullName;
        string output = Path.Combine(dir, "index.html");
        File.WriteAllText(output, template.Replace("/*REPORT_DATA*/", Encode(new { Flights = flights, Fingerprint = fingerprint })));
        Console.WriteLine($"AF-02 report: {output}");
    }

    // Tick k is the snapshot used for a decision. Its first possible effect is step k+1.
    static string Pairs(List<Trace> traces)
    {
        var csv = new StringBuilder("heading,driver,reference,comparison,visible_tick,sense_tick,stimulus_tick," +
            "spikes_tick,counts_tick,control_step,position_step,common_steps,reference_end,comparison_end," +
            "reference_cross_m,comparison_cross_m\n");

        foreach (var baseline in traces.Where(t => t.Run.Case.Layout == Arrangement.Both))
        {
            var c = baseline.Run.Case;
            foreach (var layout in Enum.GetValues<Arrangement>().Where(x => x != Arrangement.Both))
                Pair(baseline, traces.Single(t => t.Run.Case == (c with { Layout = layout })), layout.ToString());
        }
        foreach (var neural in traces.Where(t => t.Run.Case.Driver == Pilot.Neural))
        {
            var c = neural.Run.Case;
            Pair(neural, traces.Single(t => t.Run.Case == (c with { Driver = Pilot.Direct })), "Direct");
        }
        return csv.ToString();

        void Pair(Trace a, Trace b, string name)
        {
            var trial = a.Run.Case;
            int common = Math.Min(a.Run.Steps, b.Run.Steps);
            int? First(Func<Sample, Sample, bool> changed)
            {
                for (int i = 0; i < Math.Min(a.Decisions.Count, b.Decisions.Count); i++)
                    if (changed(a.Decisions[i], b.Decisions[i])) return i * WindowSteps;
                return null;
            }
            int? visible = First((x, y) => x.View != default || y.View != default);
            int? sense = First((x, y) => x.View != y.View || x.Request.Sense != y.Request.Sense);
            int? stimulus = First((x, y) => !x.Pulses.SequenceEqual(y.Pulses));
            int? spikes = First((x, y) => x.Brain != null && y.Brain != null && x.Brain.Digest != y.Brain.Digest);
            int? counts = First((x, y) => x.Brain != null && y.Brain != null && !x.Brain.Counts.SequenceEqual(y.Brain.Counts));
            int? control = First((x, y) => x.Applied != y.Applied) + 1;
            int? position = null;
            for (int k = 0; k < common; k++)
                if (a.Positions[k] != b.Positions[k]) { position = k + 1; break; }

            static bool Early(int? effect, int? cause, int delay = 0) =>
                effect != null && (cause == null || effect < cause + delay);
            int? input = trial.Driver switch
            {
                Pilot.Neural or Pilot.Fixed => counts,
                Pilot.Pulse or Pilot.Direct => stimulus,
                Pilot.Zero or Pilot.Random => null,
                _ => sense
            };
            if (name != "Direct" && (Early(sense, visible) || Early(stimulus, sense) || Early(spikes, stimulus)
                || Early(counts, spikes) || Early(control, input, 1) || Early(position, control)))
                throw new InvalidDataException("AF-02 change precedes its input");
            var right = Start(trial.Heading).Right;
            float Cross(Trace trace) => Vector3.Dot(trace.Positions[common - 1], right);
            csv.Append(FormattableString.Invariant($"{trial.Heading},{trial.Driver},{trial.Layout},{name},{visible},{sense},{stimulus},{spikes},{counts},{control},{position},{common},{a.Run.End},{b.Run.End},{Cross(a)},{Cross(b)}\n"));
        }
    }
}
