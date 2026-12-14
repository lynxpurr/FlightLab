using FlightLab;
using System.Diagnostics;
using System.Text.Json;

static partial class FlightStudy
{
    public static void FitW(string root, string candidate)
    {
        string home = Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_HOME")
            ?? throw new InvalidOperationException("Missing research environment");
        var spec = new B1Profile(candidate);
        var suite = LevelSuite.Load(root);
        TrainPlan.Read(Path.Combine(spec.Folder, TrainPlan.FileName), suite);
        var plan = FeedbackPlan.Read(Path.Combine(root, "docs", FeedbackPlan.FileName));
        var dir = Path.GetFullPath(Path.Combine(home, "candidates", $"w-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"));
        if (dir.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Keep research outputs outside the source directory");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Missing research Python"))
        {
            WorkingDirectory = root, UseShellExecute = false,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain", "rewire.py"), spec.Folder, dir }
        };
        start.Environment["OPENBLAS_NUM_THREADS"] = "1";
        using var job = Process.Start(start) ?? throw new IOException("Cannot start W training");
        job.WaitForExit();
        if (job.ExitCode != 0) throw new InvalidDataException("W training incomplete");
        foreach (int seed in plan.RewireSeeds)
        {
            var path = Path.Combine(dir, seed.ToString());
            var w = new B1Profile(path, true);
            var model = Read(path, "model.json");
            if (model.GetProperty("parent").GetString() != spec.Protocol.Model || w.Protocol.Mapping != spec.Protocol.Mapping ||
                model.GetProperty("audit").GetProperty("seed").GetInt32() != seed)
                throw new InvalidDataException("W control identity mismatch");
        }
        Console.WriteLine($"Frozen W {dir}");
    }

    public static void Check(string root, string dir)
    {
        static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException(label);
            Console.WriteLine("PASS " + label);
        }
        static void Reject(Action action, string label)
        {
            try { action(); }
            catch (InvalidDataException) { Console.WriteLine("PASS rejected " + label); return; }
            throw new InvalidDataException("Accepted " + label);
        }

        var plan = FeedbackPlan.Read(Path.Combine(root, "docs", FeedbackPlan.FileName));
        var suite = LevelSuite.Load(root);
        var pulses = plan.Schedule();
        Require(Json(pulses) == Json(plan.Schedule()) && pulses.Select(x => x.Id).Distinct().Count() == plan.Cases &&
            pulses.All(x => x.Tick % 6 == 0 && x.Tick >= plan.FirstTick && x.Tick <= plan.LastTick),
            "deterministic feedback schedule");
        foreach (var shock in pulses)
        {
            var f = suite.Start(suite.Cases.Single(c => c.Id == "trim"));
            shock.Apply(f);
            var obs = suite.Observe(f);
            var expected = suite.Observe(suite.InitialState(shock.Delta));
            Require(obs.Values().Zip(expected.Values()).All(x => Math.Abs(x.First - x.Second) < .0001),
                $"state change {shock.Id} matches its specification");
        }
        var filter = new CountFilter(plan.FilterAlpha);
        var impulse = filter.Update([1, -1, .5, 0]);
        Require(impulse.SequenceEqual([.25, -.25, .125, 0]), "B2 impulse");
        impulse[0] = 2;
        Require(filter.Update([0, 0, 0, 0]).SequenceEqual([.1875, -.1875, .09375, 0]), "B2 causal decay and snapshot");
        Reject(() => filter.Update([double.NaN, 0, 0, 0]), "nonfinite filter input");
        Reject(() => new CountFilter(0).Update([0, 0, 0, 0]), "zero filter coefficient");
        Require(new CountFilter(plan.FilterAlpha).Update([0, 0, 0, 0]).All(x => x == 0), "fresh episode filter");
        Verify(dir);
        var rows = Read(dir, "summary.json").GetProperty("Rows").Deserialize<Row[]>(LevelLog.Json)!;
        foreach (string engine in new[] { "Native", "Chrono" })
        {
            string Locate(string key) => Path.Combine(dir, engine + "-" + key + "-97001");
            var clean = Locate("B1-trim");
            string[] tape = File.ReadLines(Path.Combine(clean, "state.csv")).Skip(1).ToArray();
            foreach (var ev in pulses)
            {
                var disturbed = Locate("B1-" + ev.Id);
                var open = Locate("O-" + ev.Id);
                var recorded = File.ReadLines(Path.Combine(disturbed, "state.csv")).Skip(1).Take(ev.Tick);
                string before = File.ReadAllText(Path.Combine(disturbed, "before.csv"));
                Require(tape.Take(ev.Tick).SequenceEqual(recorded) && before == tape[ev.Tick] &&
                    rows.Single(r => r.Group == "O" && r.Engine == engine && r.Case == ev.Id).Nonzero == 0 &&
                    File.ReadAllText(Path.Combine(open, "before.csv")).Replace(",O,", ",B1,") == before,
                    $"{engine} {ev.Id} no pre-event divergence or schedule leakage");
            }
        }
    }
}
