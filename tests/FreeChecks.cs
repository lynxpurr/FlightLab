using FlightLab;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

// This is a control-path check, not a scored level-v1 batch.
static class FreeChecks
{
    static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    static void Guardrails()
    {
        var raw = new double[] { -.092, .092, .008, 0 };
        Require(BrainTrial.Apply(raw, 16) == new Controls(-1, 1, .128f, 0, false), "Limit gain");
        Require(BrainTrial.Apply(raw, 0) == default, "Mute output");
        try { BrainTrial.Apply(raw, 9); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("Accepted unsupported gain");
    }

    public static void Run(string root)
    {
        Guardrails();
        var suite = LevelSuite.Load(root);
        var (profile, _) = BrainProtocol.Active(600);
        string dir = Path.Combine(root, "reports", "flybrain", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-free-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        using var solver = new Dynamics(root);
        var rows = new List<object>();
        void Save(string status)
        {
            File.WriteAllText(Path.Combine(dir, "summary.json"), JsonSerializer.Serialize(new
            {
                Format = "free-1", Status = status, Scored = false, BrainTrial.Seed, profile.Model, profile.Mapping,
                StrengthHz = 600, Engine = "Native", BrainTrial.Gains, Cases = BrainTrial.Presets.Select(x => x.Initial),
                Rows = rows
            }, LevelLog.Json));
        }
        Save("running");
        try
        {
            foreach (var trial in BrainTrial.Presets)
            {
                string? initialHash = null;
                foreach (int gain in BrainTrial.Gains)
                {
                    string id = $"{trial.Initial.Id}-{gain}x";
                    using var log = File.CreateText(Path.Combine(dir, id + ".jsonl"));
                    using var run = new ExperimentRunner(root, solver, suite, trial, gain);
                    var zero = new ZeroFlight(run.Plane);
                    int[] active = new int[4];
                    double[] peak = new double[4];
                    int clipped = 0, spikes = 0, nonzero = 0, windows = 0;
                    float maxDistance = 0;
                    try
                    {
                        while (!run.Finished)
                        {
                            int before = run.Tick;
                            MockBatch.Advance(run);
                            if (run.Tick == before) continue;
                            zero.Commit(run.Tick);
                            var w = run.LatestDecision!;
                            var b = run.Latest!;
                            Require(run.AppliedGain == gain && w.BrainSteps == 500 && w.Seq == before / 6 &&
                                run.Plane.Input == w.Applied && w.Tick == w.Seq * 6 && !zero.Ended,
                                "Wrong action, clock or comparison");
                            float separation = Vector3.Distance(run.Plane.Pos, zero.Position);
                            maxDistance = Math.Max(maxDistance, separation);
                            if (gain == 0) Require(separation == 0 && run.Plane.Input == default, "Mute differs from Z");
                            if (before % 6 == 0)
                            {
                                initialHash ??= b.Digest;
                                if (before == 0) Require(initialHash == b.Digest, "Gain leaked into the first stimulus");
                                double[] actual = [w.Applied.Pitch, w.Applied.Roll, w.Applied.Yaw, w.Applied.Thrust];
                                for (int i = 0; i < 4; i++)
                                {
                                    double scaled = w.Raw[i] * gain;
                                    Require(actual[i] == (float)Math.Clamp(scaled, -1, 1), "Wrong applied axis");
                                    if (actual[i] != 0) active[i]++;
                                    peak[i] = Math.Max(peak[i], Math.Abs(actual[i]));
                                    if (Math.Abs(scaled) > 1) clipped++;
                                }
                                if (w.Applied != default) nonzero++;
                                spikes += b.Spikes;
                                windows++;
                            }
                            if (run.Tick % 6 == 0 || run.Stage == ExperimentStage.Closing)
                            {
                                var pos = run.Plane.Pos;
                                log.WriteLine(JsonSerializer.Serialize(new
                                {
                                    Window = w, Brain = b, Gain = gain, EndTick = run.Tick,
                                    Position = new[] { pos.X, pos.Y, pos.Z },
                                    Zero = new[] { zero.Position.X, zero.Position.Y, zero.Position.Z },
                                    Next = suite.Observe(run.Plane).Values()
                                }, LevelLog.Json));
                            }
                        }
                        Require(run.Stage == ExperimentStage.Complete && run.Result == null && spikes > 0 &&
                            windows == (run.Tick + 5) / 6 && (run.Tick == suite.Duration || run.StopReason != null) &&
                            (gain == 0 || nonzero > 0 && maxDistance > 0),
                            run.Error ?? "Incomplete or ineffective exploratory run");
                        Require(BrainProtocol.Active(600).Protocol == profile, "Build changed during free check");
                        rows.Add(new
                        {
                            Id = id, run.Episode, run.Tick, run.StopReason, Windows = windows, Spikes = spikes,
                            Nonzero = nonzero, Active = active, Peak = peak, ClippedAxes = clipped,
                            HeightM = run.Plane.Pos.Y, ZeroHeightM = zero.Position.Y, MaxDistanceM = maxDistance
                        });
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"PASS {id} {windows} windows, axes [{string.Join(',', active)}], max distance {maxDistance:F1} m, height {run.Plane.Pos.Y:F1} m, stop {run.StopReason ?? "time"}"));
                    }
                    finally
                    {
                        run.Dispose();
                        run.Cleanup.GetAwaiter().GetResult();
                    }
                    log.Flush();
                    Save("running");
                }
            }
            Save("complete");
        }
        catch
        {
            Save("incomplete");
            throw;
        }
    }
}
