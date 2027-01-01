using FlightLab;
using static FlightLab.LandmarkControl;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    enum Probe { Off, Keep, Clear, Permute }
    static StudyPlan SignalPlan() => new("FLY-004/ma-04-signals-v1", Layout.Development,
        (from layout in Layout.Development from probe in Enum.GetValues<Probe>() select $"{layout.Name}-{probe}").ToArray(),
        "MA-03 teacher observations; clear at age 11; permute last two visible samples; AF-02 random 63002 + window/20");

    sealed record Input(PairRequest Request, CompanionMemory? History, double[] Signal, int[] Pulses)
    {
        public static Input Create(PairRequest q, CompanionMemory? memory)
        {
            var signal = CompanionMemory.Encode(q.Sense, memory);
            return new(q, memory, signal, Stimulus(signal));
        }
        public Task<LandmarkBrain.Response>? Send(LandmarkBrain? worker) =>
            worker?.StepAsync(Request.Session.ToString("N"), Request.Window, Pulses);
    }

    sealed record Output(Steering Lateral, Controls Raw, Controls Applied)
    {
        public static Output Decode(PairRequest request, Steering steering)
        {
            var (raw, applied) = Combine(request.Sense.Own, steering);
            return new(steering, raw, applied);
        }
    }
    sealed record Readouts(Output Rule, Output Silent, Output Random, Output Direct, Output Neural);
    sealed record Diagnostic(Input Input, LandmarkBrain.Response Brain, Readouts Outputs);

    static Input ProbeInput(List<Decision> basis, int n, Probe probe, Identity id)
    {
        var raw = basis[n].Request;
        var q = raw with { Run = id.Run, Session = raw.Seat == Seat.A ? id.A : id.B };
        var marker = q.Sense.Other;
        CompanionMemory? memory = null;
        if (probe != Probe.Off)
        {
            if (marker.Visible) memory = new(marker.Azimuth, 0);
            else
            {
                int limit = probe == Probe.Clear ? 10 : CompanionMemory.Lifetime;
                for (int age = 1; age <= Math.Min(n, limit); age++)
                {
                    int k = n - age;
                    if (!basis[k].Request.Sense.Other.Visible) continue;
                    if (probe == Probe.Permute && k > 0 && basis[k - 1].Request.Sense.Other.Visible) k--;
                    memory = new(basis[k].Request.Sense.Other.Azimuth, age);
                    break;
                }
            }
        }
        var input = Input.Create(q, memory);
        if (!input.Signal.Skip(1).SequenceEqual(basis[n].Signal.Skip(1)))
            throw new InvalidDataException("MA-04 probe changed a non-bearing channel");
        return input;
    }

    static Diagnostic Diagnose(Input input, LandmarkBrain.Response brain, LandmarkFit readout)
    {
        Output Command(Steering steering) => Output.Decode(input.Request, steering);
        return new(input, brain, new(Command(Teacher(input.Signal)), Command(default),
            Command(RandomTurn(input.Request.Window)), Command(readout.FromCounts(input.Pulses)),
            Command(readout.FromCounts(brain.Counts))));
    }

    sealed record Difference(int? FirstTick, int Windows);
    static Difference DifferenceOf<T>(IEnumerable<T> x, IEnumerable<T> y, Func<T, T, bool> differs)
    {
        int? first = null;
        int count = 0, tick = 0;
        foreach (var (a, b) in x.Zip(y))
        {
            if (differs(a, b)) { first ??= tick; count++; }
            tick += WindowSteps;
        }
        return new(first, count);
    }

    static object SignalDelta(string name, Probe control, Seat seat, Diagnostic[] test, Diagnostic[] reference)
    {
        Difference Delta(Func<Diagnostic, Diagnostic, bool> changed) => DifferenceOf(test, reference, changed);
        if (Delta((a, b) => a.Input.Request.Sense != b.Input.Request.Sense ||
            a.Outputs.Random != b.Outputs.Random || a.Outputs.Silent != b.Outputs.Silent).Windows != 0)
            throw new InvalidDataException("MA-04 probe control drift");
        var encoding = Delta((a, b) => !a.Input.Signal.SequenceEqual(b.Input.Signal));
        var pulses = Delta((a, b) => !a.Input.Pulses.SequenceEqual(b.Input.Pulses));
        var spikes = Delta((a, b) => a.Brain.Digest != b.Brain.Digest);
        var counts = Delta((a, b) => !a.Brain.Counts.SequenceEqual(b.Brain.Counts));
        var readout = Delta((a, b) => a.Outputs.Neural.Lateral != b.Outputs.Neural.Lateral);
        var raw = Delta((a, b) => a.Outputs.Neural.Raw != b.Outputs.Neural.Raw);
        var applied = Delta((a, b) => a.Outputs.Neural.Applied != b.Outputs.Neural.Applied);
        Difference[] chain = [encoding, pulses, spikes, counts, readout, raw, applied];
        for (int i = 1; i < chain.Length; i++)
            if (chain[i].FirstTick is int k && !(chain[i - 1].FirstTick <= k))
                throw new InvalidDataException("MA-04 signal precedes cause");
        return new
        {
            Case = name, Control = control, Seat = seat, Encoding = encoding, Pulses = pulses, Spikes = spikes,
            Counts = counts, Readout = readout, Raw = raw, Applied = applied,
            Teacher = Delta((a, b) => a.Outputs.Rule.Applied != b.Outputs.Rule.Applied),
            Direct = Delta((a, b) => a.Outputs.Direct.Applied != b.Outputs.Direct.Applied),
            NeuralVsDirect = test.Count(x => x.Outputs.Neural.Applied != x.Outputs.Direct.Applied),
            CountsVsPulses = test.Count(x => !x.Brain.Counts.SequenceEqual(x.Input.Pulses))
        };
    }

    static void Signals(StudyRun study)
    {
        foreach (var layout in study.Layouts)
        {
            var source = Rebuild(Trial.Off, new(Guid.Empty, Guid.Empty, Guid.Empty), new Scene(layout));
            var probes = new Dictionary<Probe, Diagnostic[][]>();
            foreach (var probe in Enum.GetValues<Probe>())
            {
                string name = $"{layout.Name}-{probe}";
                int windows = ShortSteps / WindowSteps;
                var result = study.Case(name, null, true, true, (id, log) =>
                {
                    var records = new[] { new Diagnostic[windows], new Diagnostic[windows] };
                    for (int n = 0; n < windows; n++)
                    {
                        var a = ProbeInput(source.A, n, probe, id);
                        var b = ProbeInput(source.B, n, probe, id);
                        var left = a.Send(study.Worker(Seat.A));
                        var right = b.Send(study.Worker(Seat.B));
                        void Save(int index, Input input, Task<LandmarkBrain.Response>? request)
                        {
                            log.Match(input);
                            var row = Diagnose(input, log.Reply(input.Request, request), study.Readout);
                            log.Match(row.Outputs);
                            records[index][n] = row;
                        }
                        Save(0, a, left);
                        Save(1, b, right);
                    }
                    return records;
                });
                probes.Add(probe, result);
                var control = probe is Probe.Clear or Probe.Permute ? Probe.Keep : Probe.Off;
                foreach (var seat in Enum.GetValues<Seat>())
                    study.Results.Add(SignalDelta(name, control, seat, result[(int)seat], probes[control][(int)seat]));
            }
        }
    }
}
