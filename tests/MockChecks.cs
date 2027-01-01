using FlightLab;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

static class MockChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidDataException(name);
        Console.WriteLine($"PASS {name}");
    }
    static void Join(ExperimentRunner run)
    {
        run.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        if (run.ProcessId is not int pid) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited) throw new IOException("Mock worker still alive");
        }
        catch (ArgumentException) { } // no process with this ID
    }
    public static void Run(string root, string batch)
    {
        var suite = LevelSuite.Load(root);
        using var solver = new Dynamics(root);
        var trim = suite.Cases.Single(c => c.Id == "trim");
        int seed = suite.Seeds[0];
        foreach (string fault in new[] { "order", "duplicate", "tick", "stale", "bounds", "shape", "nan", "version",
            "duplicate-key", "utf8", "truncated", "long", "error", "exit", "hang", "load-timeout", "reset-timeout",
            "capability", "close-timeout" })
        {
            var limits = new BrainTimeouts(fault == "load-timeout" ? 350 : 5000, fault == "reset-timeout" ? 250 : 5000,
                fault == "hang" ? 250 : 5000);
            using var run = new ExperimentRunner(root, solver, suite, trim, seed, limits: limits, injection: fault);
            int stop = fault switch { "load-timeout" or "reset-timeout" or "capability" => 0, "close-timeout" => 3600, _ => 6 };
            while (run.Result == null && run.Tick <= stop) MockBatch.Advance(run);
            Join(run);
            bool timeout = fault.EndsWith("timeout") || fault == "hang";
            Check(run.Stage == ExperimentStage.Fault && run.Tick == stop && run.Result is { Passed: false } r &&
                r.FailedAt == stop && r.Windows == stop / 6 && run.Error != null && run.Error.Contains("timeout") == timeout,
                $"{fault} stopped at {stop}, no replay or orphan ({run.Error})");
        }

        using (var run = new ExperimentRunner(root, solver, suite, trim, seed, injection: "delay"))
        {
            while (run.Result == null && run.Tick < 6) MockBatch.Advance(run);
            run.TryStep();
            run.Paused = true;
            var waiting = run.Pending;
            waiting.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(!run.TryStep() && run.Pending == waiting && run.Tick == 6, "paused, one outstanding reply");
            run.Paused = false;
            Check(run.TryStep() && run.Tick == 7 && run.Stage == ExperimentStage.Applying, "resume consumes once");
            run.Dispose();
            Join(run);
        }

        using (var old = new ExperimentRunner(root, solver, suite, trim, seed, injection: "hang"))
        {
            while (old.Result == null && old.Tick < 6) MockBatch.Advance(old);
            old.TryStep();
            old.Dispose();
            using var fresh = new ExperimentRunner(root, solver, suite, trim, seed, injection: "stderr");
            while (fresh.Result == null && fresh.Tick < 12) MockBatch.Advance(fresh);
            Join(old);
            Check(!old.TryStep() && old.Tick == 6 && old.Result is { Passed: false } && old.Episode != fresh.Episode &&
                fresh.Tick == 12 && fresh.Plane.Input == default, "cancelled wait, new session and stderr drain");
            fresh.Dispose();
            Join(fresh);
        }

        using (var worker = new FlyBrainClient(root, "zero", "", new(), null, CancellationToken.None))
        {
            var obs = suite.Observe(suite.Start(trim));
            worker.Reset("one", seed);
            worker.Decide(obs, 0, 0);
            worker.Reset("two", seed);
            Check(worker.Decide(obs, 0, 0).Applied == default, "worker reset clears sequence");
            worker.Close();
        }
        Corruption(batch);
    }

    static void Corruption(string batch)
    {
        var temp = Directory.CreateTempSubdirectory("flightlab-mock-");
        string FileAt(string name) => Path.Combine(temp.FullName, name);
        void MustReject(string name)
        {
            try { MockBatch.Verify(temp.FullName); }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                Console.WriteLine($"PASS rejected {name}: {ex.Message}"); return;
            }
            throw new InvalidDataException("Accepted " + name);
        }
        try
        {
            const string key = "Native-trim-zero/wire.jsonl";
            foreach (string source in Directory.GetFiles(batch, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(batch, source).Replace('\\','/');
                Directory.CreateDirectory(Path.GetDirectoryName(FileAt(name))!);
                if (name != key) File.Copy(source, FileAt(name));
            }
            MustReject("missing wire log");
            var lines = File.ReadAllLines(Path.Combine(batch, key));
            lines[3] = lines[2];
            File.WriteAllLines(FileAt(key), lines);
            var manifest = JsonNode.Parse(File.ReadAllText(FileAt("manifest.json")))!;
            manifest["Files"]![key] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FileAt(key))));
            File.WriteAllText(FileAt("manifest.json"), manifest.ToJsonString());
            MustReject("rehashed duplicate exchange");
        }
        finally
        {
            if (temp.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
                temp.Name.StartsWith("flightlab-mock-", StringComparison.Ordinal))
                temp.Delete(recursive: true);
        }
    }
}
