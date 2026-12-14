using FlightLab;
using System.Text.Json;

static partial class FlightStudy
{
    // Network workers receive observations (B1) or pulses (locked graphs).
    // The only other per-episode input to the controller is its initial encoder phase.
    sealed record Evidence(Signal Signal, double[]? ParentRaw);

    sealed class HoldoutPilot
    {
        readonly Setup setup;
        readonly B1Controls.Direct direct;
        readonly string name;
        readonly Arm? control;
        readonly PulseEncoder encoder;
        readonly LockedCounts? worker;
        readonly FlyBrainClient? brain;
        readonly string[]? replay;
        public readonly List<string> Signals = [];
        int seq;

        public HoldoutPilot(Setup setup, B1Controls.Direct direct, string name, Solver engine,
            double[] phase, LockedCounts? worker = null, FlyBrainClient? brain = null, string[]? replay = null)
        {
            (this.setup, this.direct, this.name, this.worker, this.brain, this.replay) =
                (setup, direct, name, worker, brain, replay);
            encoder = PulseEncoder.From(setup.Mapping, phase);
            if (name is not ("Z" or "R" or "D" or "B1"))
                control = HoldoutArm(setup, name, engine);
        }

        public double[] Decide(LevelObservation o)
        {
            int k = seq++;
            if (name is "Z" or "R") return LevelBaseline.Decide(Enum.Parse<LevelGroup>(name), o, k, k * 6).Raw;
            if (name == "D") return direct.Decide(o.Values());

            int[] pulses = encoder.Step(o.Values());
            Evidence data;
            if (replay != null)
            {
                Guard(k < replay.Length, "Missing holdout signal");
                data = JsonSerializer.Deserialize<Evidence>(replay[k], LevelLog.Json)!;
            }
            else if (name == "B1")
            {
                var w = brain!.Decide(o, k, k * 6);
                var b = brain.Latest!;
                Guard(b.Rates.SequenceEqual(pulses.Select(n => n * 20d)), "B1 encoder or seed changed");
                data = new(new(k, pulses, new(k, (k + 1) * 500, b.Counts, b.Spikes, b.Digest)), w.Raw);
            }
            else data = new(new(k, pulses, worker?.Step(k, pulses)), null);

            Signals.Add(Json(data));
            if (name == "B1")
            {
                var counts = ReadCounts(new Arm("B1", "frozen-B1", default), data.Signal, k, pulses);
                double[] raw = data.ParentRaw ?? throw new InvalidDataException("Missing B1 output");
                Guard(raw.Length == 4 && raw.Zip(setup.Parent.Decode(counts)).All(
                    p => double.IsFinite(p.First) && Math.Abs(p.First - p.Second) <= 1e-10), "Invalid B1 output");
                return raw;
            }
            Guard(data.ParentRaw == null, "Mixed B1 and control records");
            return Decode(control!, setup.Models[control!.Tag], setup.Parent,
                ReadCounts(control, data.Signal, k, pulses));
        }
    }

    static Arm HoldoutArm(Setup setup, string name, Solver engine) =>
        setup.Schedule.Arms.Single(a => a.Engine == engine && $"{a.Tag}-{a.Readout}" == name);

    // One worker per readout condition. All controls start from their own trim trajectory.
    static List<FeedbackDev.Result> RunCondition(HoldoutContext ctx, string name, bool generate, SemaphoreSlim loaders)
    {
        var setup = ctx.Setup;
        var rows = new List<FeedbackDev.Result>();
        using var physics = generate ? new Dynamics(setup.Root) : null;
        LockedCounts? locked = null;
        FlyBrainClient? brain = null;
        try
        {
            if (generate)
            {
                loaders.Wait();
                try
                {
                    if (name == "B1")
                        brain = new(setup.Root, "b1", "", new(), null, CancellationToken.None, setup.Parent);
                    else if (name.StartsWith("95", StringComparison.Ordinal))
                        locked = new(setup.Root, setup.Fit, setup.Models[HoldoutArm(setup, name, Solver.Native).Tag]);
                }
                finally { loaders.Release(); }
            }
            foreach (var engine in Engines)
            {
                physics?.Select(engine);
                foreach (var block in ctx.Plan.Blocks)
                {
                    FeedbackDev.Trace? trim = null;
                    var plan = new FeedbackDev.Plan(ctx.Plan.Version, ctx.Plan.RecoveryTicks, block.Cases);
                    foreach (var c in block.Cases)
                    {
                        var trial = new Trial(engine, name, block.Seed, c.Id);
                        string dir = Path.Combine(ctx.Dir, trial.Key);
                        if (physics != null)
                        {
                            brain?.Reset(Guid.NewGuid().ToString("N"), block.Seed);
                            locked?.Reset();
                            var live = new HoldoutPilot(setup, ctx.Direct, name, engine, block.Phase, locked, brain);
                            var flight = new FeedbackDev.Session(physics, setup.Suite, c, name, live.Decide);
                            var log = flight.Fly(pause: true);
                            SaveHoldout(dir, trial, log, live.Signals);
                        }
                        var (trace, signals) = ReadHoldout(dir, trial);
                        var verifier = new HoldoutPilot(setup, ctx.Direct, name, engine, block.Phase, replay: signals);
                        var result = FeedbackDev.Replay(setup.Suite, plan, c, engine, name, verifier.Decide, trace, trim);
                        Guard(signals.SequenceEqual(verifier.Signals), "Unconsumed or noncanonical signals");
                        if (c.Tick == 0) trim = trace;
                        rows.Add(result);
                    }
                    if (generate) Console.WriteLine($"Recorded {name} {engine} block {block.Seed}");
                }
            }
            brain?.Close();
            locked?.Close();
        }
        finally
        {
            brain?.Dispose();
            locked?.Dispose();
        }
        return rows;
    }
}
