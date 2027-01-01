using FlightLab;
using System.Text.Json;
using static FlightLab.LandmarkControl;
using static FlightLab.VisualSensor;

static partial class ExplorationBatch
{
    sealed record EyeEvidence(bool Edge, string Status, EyeReading? Reading);
    sealed record CrossingWindow(int? Sample, int Delivery, int FirstStep, int LastStep,
        EyeEvidence Left, EyeEvidence Right, double? Offset, double[] Signal, int[] Pulses, int[]? Counts,
        Controls Applied);

    // Index the *delivered* exposure. A crop touching the border is an
    // observable event, not proof that the flow search ran out of bounds.
    static CrossingWindow[] CrossingWindows(AvoidTrace trace)
    {
        return trace.Inputs.Select((d, i) =>
        {
            var current = i == 0 ? null : trace.Inputs[i - 1].Captured;
            var previous = i < 2 ? null : trace.Inputs[i - 2].Captured;
            EyeEvidence Eye(EyeImage? image, EyeImage? prior, EyeReading? reading, EyeReading? before)
            {
                if ((image == null) != (reading == null)) throw new InvalidDataException("AF-04 missing eye");
                if (image == null) return new(false, i == 0 ? "Waiting" : "Black", null);
                bool edge = image.X == 0 || image.Y == 0 || image.X + image.Width == Width ||
                    image.Y + image.Height == Height;
                if (prior == null) return new(edge, "NoPrior", reading);
                var match = Match(prior, image, (int)before!.X, (int)before.Y);
                if (match.Shift != reading!.Flow) throw new InvalidDataException("AF-04 reconstructed shift");
                return new(edge, match.Status.ToString(), reading);
            }
            var prior = i == 0 ? null : trace.Inputs[i - 1].Delivered;
            var left = Eye(current?.Left, previous?.Left, d.Delivered?.Left, prior?.Left);
            var right = Eye(current?.Right, previous?.Right, d.Delivered?.Right, prior?.Right);
            var offset = new[] { left.Reading?.X, right.Reading?.X }.Average() - Width / 2.0;
            var t = d.Request.Tick;
            return new CrossingWindow(current?.Tick, t, t + 1, Math.Min(trace.Run.Steps, t + Exploration.WindowSteps),
                left, right, offset, d.Signal, d.Pulses, d.Brain?.Counts, d.Applied);
        }).ToArray();
    }

    // Fixed recorded sensing, including body feedback. Reset for each pass.
    // Change one signed pair only. Never feed the resulting axes to a plane.
    static object CrossingProbe(AvoidTrace trace, LandmarkBrain worker, LandmarkFit fit, int? remove)
    {
        var session = Guid.NewGuid().ToString("N");
        worker.Reset(session);
        var rows = new List<object>();
        int changedInputs = 0, changedActions = 0;
        int? first = null;
        foreach (var d in trace.Inputs)
        {
            var pulses = d.Pulses.ToArray();
            if (remove is int channel) Array.Clear(pulses, 2 * channel, 2);
            if (!pulses.SequenceEqual(d.Pulses)) changedInputs++;
            var response = worker.Step(session, d.Request.Window, pulses);
            var lateral = fit.FromCounts(response.Counts);
            var (_, applied) = Combine(d.Request.Sense, lateral);
            if (remove == null && (Encode(response with { Session = d.Brain!.Session }) != Encode(d.Brain) ||
                applied != d.Applied)) throw new InvalidDataException("AF-04 crossing reference mismatch");
            if (applied != d.Applied)
            {
                changedActions++;
                first ??= d.Request.Tick + 1;
            }
            rows.Add(new { d.Request.Tick, Pulses = pulses, response.Counts, response.Spikes, response.Digest, Applied = applied });
        }
        Console.WriteLine($"  {trace.Run.Name} remove={remove?.ToString() ?? "none"} " +
            $"changed stimuli={changedInputs} commands={changedActions} first step={first?.ToString() ?? "-"}");
        return new { RemovedSignal = remove, ChangedInputs = changedInputs, ChangedCommands = changedActions,
            FirstChangedStep = first, Rows = rows };
    }

    static void DiagnoseCrossing(string root, AvoidIndex batch, LandmarkCandidate model,
        Dictionary<AvoidCase, AvoidTrace> flights)
    {
        var directions = new List<object>();
        using var worker = new LandmarkBrain(root);
        if (worker.Profile != model.Network) throw new InvalidDataException("AF-04 crossing network identity");
        int?[] factors = [null, 0, 1, 6, 8];
        int windows = 0;
        var layout = AvoidLayout.All.Single(l => l.Name == "Crossing");
        foreach (var heading in new[] { 15, -15 })
        {
            AvoidTrace FlightFor(ViewMode view, Pilot driver = Pilot.Neural) => flights[new(layout, heading, driver, view)];
            var full = FlightFor(ViewMode.Full);
            var image = FlightFor(ViewMode.Image);
            var blind = FlightFor(ViewMode.Blind);
            var comparison = CompareAvoid(full, image);
            var controls = Enum.GetValues<ViewMode>().Select(view =>
            {
                var neural = FlightFor(view);
                var direct = FlightFor(view, Pilot.Direct);
                return new { Neural = neural.Run, Direct = direct.Run, Pair = CompareAvoid(neural, direct),
                    Timeline = CrossingWindows(neural) };
            }).ToArray();
            var timeline = controls.Single(c => c.Neural == full.Run).Timeline;
            int? First(Func<CrossingWindow, bool> predicate) => timeline.FirstOrDefault(predicate)?.Delivery;
            int? Last(Func<CrossingWindow, bool> predicate) => timeline.LastOrDefault(predicate)?.Delivery;
            var firstMatch = First(w => w.Left.Reading?.Flow != null || w.Right.Reading?.Flow != null);
            var events = new
            {
                FirstEdge = First(w => w.Left.Edge || w.Right.Edge),
                FirstLossAfterMatch = First(w => w.Delivery > firstMatch &&
                    w.Left.Reading?.Flow == null && w.Right.Reading?.Flow == null),
                FirstBearingPulse = First(w => w.Pulses[0] + w.Pulses[1] > 0),
                LastBearingPulse = Last(w => w.Pulses[0] + w.Pulses[1] > 0),
                LastBearingSignal = Last(w => w.Signal[0] != 0),
                FirstMotion = First(w => w.Signal[1] != 0),
                MotionWindows = timeline.Count(w => w.Signal[1] != 0),
                MeasuredBoth = timeline.Count(w => w.Left.Reading?.Flow != null && w.Right.Reading?.Flow != null),
                comparison.FirstPulse, comparison.FirstAction, comparison.FirstPosition
            };
            // This command is a regression on the frozen v1 failures only.
            if (comparison.FirstAction != 637 || full.Run.Steps != 711 || image.Run.Steps != 711 ||
                blind.Run.Steps != 705 || controls.Any(c => c.Neural.End != OpenEnd.Contact || !c.Pair.SameWorld))
                throw new InvalidDataException("AF-04 crossing reference failure changed");
            Console.WriteLine($"AF-04 {full.Run.Name} {Encode(events)}");
            var probes = factors.Select(index => CrossingProbe(full, worker, model.CountReadout, index)).ToArray();
            windows += factors.Length * full.Run.Windows;
            directions.Add(new { Heading = heading, Events = events, Controls = controls, FullVsImage = comparison,
                FullVsBlind = CompareAvoid(full, blind), FixedFullHistory = probes });
        }
        worker.Close();
        var folder = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-crossing-{Guid.NewGuid():N}"));
        var file = Path.Combine(folder.FullName, "crossing.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Format = "FLY-003/af-04-crossing-v1", batch.PlanHash, batch.PairsHash, FrozenCandidate, model.Network,
            Probe = "Fixed Full history, reset, zero one signed pulse pair, no integration",
            NeuralWindows = windows, Directions = directions
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        Console.WriteLine($"PASS AF-04 crossing: {windows} neural windows, {file}");
    }
}
