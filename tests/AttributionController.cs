using FlightLab;
using System.Diagnostics;
using System.Text.Json;

static partial class FlightStudy
{
    // Separate research pipe. Protocol v1 and the game have no knowledge of this experiment.
    sealed record Response(int Seq, int Tick, int[] Counts, int Spikes, string Hash);
    sealed record Signal(int Seq, int[] Input, Response? Output);
    sealed record Candidate(string Tag, string Model, string? Targets, double[][] Weights);
    sealed record Arm(string Tag, string Readout, Solver Engine)
    {
        public string Key => $"{Tag}-{Readout}-{Engine}";
        public int BrainSteps => Tag == "direct" ? 0 : 500;
    }

    static Process Python(string root, string script, bool pipe, params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Missing research Python"))
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = pipe, RedirectStandardOutput = pipe,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain", script) }
        };
        info.Environment["OPENBLAS_NUM_THREADS"] = "1";
        foreach (var a in args) info.ArgumentList.Add(a);
        return Process.Start(info) ?? throw new IOException("Failed to start " + script);
    }

    sealed class LockedCounts : IDisposable
    {
        readonly Process child;
        public LockedCounts(string root, string fit, Candidate model)
        {
            child = Python(root, "attribution_worker.py", true, "serve", fit, model.Tag);
            try
            {
                var hello = JsonSerializer.Deserialize<string[]>(Receive(300000), LevelLog.Json)!;
                if (!hello.SequenceEqual(["locked-counts-v1", model.Model, model.Targets]))
                    throw new InvalidDataException("Wrong locked graph or candidate");
            }
            catch { Dispose(); throw; }
        }

        string Receive(int timeout = 60000)
        {
            var line = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(timeout))
                .GetAwaiter().GetResult();
            if (line == null || line.Length > 1024) throw new IOException("Invalid count reply");
            return line;
        }

        string Exchange(string line)
        {
            child.StandardInput.WriteLine(line);
            child.StandardInput.Flush();
            return Receive();
        }

        public void Reset()
        {
            if (Exchange("\"reset\"") != "\"ready\"") throw new InvalidDataException("Locked reset");
        }

        public Response Step(int seq, int[] pulses) =>
            JsonSerializer.Deserialize<Response>(Exchange(Json(new object[] { seq, pulses })), LevelLog.Json)
                ?? throw new InvalidDataException("Missing response");

        public void Close()
        {
            if (Exchange("\"close\"") != "\"closed\"" || !child.WaitForExit(30000) || child.ExitCode != 0 ||
                child.StandardOutput.ReadLine() != null) throw new IOException("Locked worker exit");
        }

        public void Dispose()
        {
            if (!child.HasExited) child.Kill();
            child.Dispose();
        }
    }

    static int[] ReadCounts(Arm arm, Signal signal, int seq, int[] expected)
    {
        if (signal.Seq != seq || !signal.Input.SequenceEqual(expected))
            throw new InvalidDataException("Attribution input or sequence mismatch");
        if (arm.BrainSteps == 0)
        {
            if (signal.Output != null) throw new InvalidDataException("Unexpected direct network");
            return expected;
        }
        var b = signal.Output ?? throw new InvalidDataException("Missing locked response");
        if (b.Seq != seq || b.Tick != (seq+1)*500 || b.Counts.Length != 18 ||
            b.Counts.Any(x => x is < 0 or > 23) || b.Spikes < b.Counts.Sum() || b.Spikes > 138639*500 ||
            b.Hash.Length != 64 || !b.Hash.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException("Invalid locked response");
        return b.Counts;
    }

    static double[] Decode(Arm arm, Candidate model, B1Profile parent, int[] counts)
    {
        if (arm.Tag != model.Tag) throw new InvalidDataException("Attribution tag mismatch");
        if (arm.Readout == "frozen-B1") return parent.Decode(counts);
        if (arm.Readout != "refit") throw new InvalidDataException("Unknown readout");
        var raw = new double[4];
        for (int i = 0; i < 9; i++)
            for (int axis = 0; axis < 4; axis++)
                raw[axis] += (counts[2*i] - counts[2*i+1]) / 8.0 * model.Weights[i][axis];
        return raw;
    }

    static void FlyArm(string dir, Arm arm, LevelCase c, Dynamics physics, LevelSuite suite,
        B1Profile parent, Candidate model, PulseEncoder encoder, LockedCounts? worker)
    {
        Directory.CreateDirectory(dir);
        using var state = File.CreateText(Path.Combine(dir, "state.csv"));
        using var windows = File.CreateText(Path.Combine(dir, "windows.jsonl"));
        using var signals = File.CreateText(Path.Combine(dir, "signals.jsonl"));
        var plane = suite.Start(c);
        physics.Bind(plane);
        Controls held = default;
        LevelBaseline.CheckState(plane, 0, held);
        worker?.Reset();
        string Frame(int tick) => LevelLog.State(tick, plane, arm.Key, suite.Errors(suite.Observe(plane)));
        state.WriteLine(LevelLog.Header);
        state.WriteLine(Frame(0));
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                int seq = k / suite.ControlTicks;
                var obs = suite.Observe(plane).Values();
                long start = Stopwatch.GetTimestamp();
                var input = encoder.Step(obs);
                var signal = new Signal(seq, input, worker?.Step(seq, input));
                var raw = Decode(arm, model, parent, ReadCounts(arm, signal, seq, input));
                held = CountFilter.Clip(raw);
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                windows.WriteLine(Json(new LevelWindow(seq, k, obs, raw, held, ms, arm.BrainSteps)));
                signals.WriteLine(Json(signal));
            }
            float wind = c.WindAt(k);
            plane.Wind = new(wind, 0, 0);
            physics.Step(plane, held);
            LevelBaseline.CheckState(plane, wind, held);
            state.WriteLine(Frame(k + 1));
            if (LevelBaseline.Interruption(plane) != null) break;
        }
    }
}
