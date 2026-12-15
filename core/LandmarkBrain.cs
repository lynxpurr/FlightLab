using System.Diagnostics;
using System.Text.Json;

// This worker receives no layout, teacher actions, aircraft state or fitted readout.
sealed class LandmarkBrain : IDisposable
{
    internal sealed record Identity(string Format, string Model, string Sites)
    {
        public void Check()
        {
            if (Format != "af02-pulses-v1" || Model.Length != 64 || !Model.All(char.IsAsciiHexDigit) ||
                Sites != "3a4dfccf505124d3ed3b6f5bba21ad08dc22354bc0cdf8b3ff5ce7b49e503019")
                throw new InvalidDataException("Wrong AF-02 network or sites");
        }
    }
    internal sealed record Response(string Session, int Window, int Tick, int[] Counts, int Spikes, string Digest)
    {
        public void Check(string session, int window)
        {
            if (Session != session || Window != window || Tick != (window + 1) * 500 ||
                Counts.Length != 18 || Counts.Any(n => n is < 0 or > 23) || Spikes < Counts.Sum() ||
                Digest.Length != 64 || !Digest.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid AF-02 response");
        }
    }

    readonly Process worker;
    readonly CancellationTokenRegistration cancellation;
    // On Windows the venv executable may launch the real interpreter as a
    // child. Use its handle for accounting and keep the launcher for shutdown.
    readonly Process? interpreter;
    internal Process Worker => interpreter ?? worker;
    internal bool HasLauncher => interpreter != null;
    internal bool Exited => worker.HasExited && Worker.HasExited;
    readonly Task<string> errors;
    internal string ErrorOutput => errors.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
    public Identity Profile { get; }

    public LandmarkBrain(string root, bool twin = false, bool stallTest = false, CancellationToken stop = default)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_PYTHON"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-I", "-B", "-u", twin ? Path.Combine(root, "tests", "twin_worker.py")
                : Path.Combine(root, "flybrain", "landmarks.py") }
        };
        if (stallTest) start.ArgumentList.Add("--stall");
        start.Environment["OPENBLAS_NUM_THREADS"] = "1";
        worker = Process.Start(start) ?? throw new IOException("Cannot start AF-02 brain");
        errors = worker.StandardError.ReadToEndAsync();
        try
        {
            // Closing the viewer must also unblock a pipe during the initial handshake.
            cancellation = stop.Register(() =>
            {
                try { if (!worker.HasExited) worker.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // Exited between the check and Kill.
            });
            if (twin)
            {
                if (!int.TryParse(Read(60), out int pid) || pid <= 0)
                    throw new InvalidDataException("Invalid MA-03 interpreter handshake");
                if (pid != worker.Id)
                {
                    interpreter = Process.GetProcessById(pid);
                    _ = interpreter.SafeHandle;
                }
            }
            Profile = JsonSerializer.Deserialize<Identity>(Read(180), LevelLog.Json)
                ?? throw new InvalidDataException("Missing AF-02 network identity");
            Profile.Check();
        }
        catch { Dispose(); throw; }
    }

    string Read(int seconds) => ReadAsync(seconds).GetAwaiter().GetResult();

    async Task<string> ReadAsync(int seconds)
    {
        string? line = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        if (line == null) throw new EndOfStreamException("AF-02 worker stopped: " +
            await errors.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false));
        if (line.Length > 65536) throw new InvalidDataException("Oversized AF-02 reply");
        return line;
    }

    public void Reset(string session)
    {
        worker.StandardInput.WriteLine(JsonSerializer.Serialize(new { Reset = session }));
        if (Read(15) != JsonSerializer.Serialize(new { Session = session })) throw new InvalidDataException("AF-02 reset");
    }

    public Response Step(string session, int window, int[] pulses) =>
        StepAsync(session, window, pulses).GetAwaiter().GetResult();

    public async Task<Response> StepAsync(string session, int window, int[] pulses)
    {
        worker.StandardInput.WriteLine(JsonSerializer.Serialize(new { Session = session, Window = window, Pulses = pulses }));
        var result = JsonSerializer.Deserialize<Response>(await ReadAsync(15).ConfigureAwait(false), LevelLog.Json)
            ?? throw new InvalidDataException("Missing AF-02 reply");
        result.Check(session, window);
        return result;
    }

    public void Close()
    {
        worker.StandardInput.WriteLine("{\"Close\":true}");
        worker.StandardInput.Close();
        if (Read(10) != "{\"Closed\":true}" || !worker.WaitForExit(10000) || worker.ExitCode != 0 ||
            worker.StandardOutput.ReadLine() != null)
            throw new IOException("Unclean AF-02 shutdown");
    }

    internal void Stop()
    {
        if (!worker.HasExited) worker.Kill(entireProcessTree: true);
        if (!worker.WaitForExit(3000) || (interpreter != null && !interpreter.WaitForExit(3000)))
            throw new IOException("AF-02 worker did not stop");
    }

    public void Dispose()
    {
        cancellation.Dispose();
        try { Stop(); }
        finally { interpreter?.Dispose(); worker.Dispose(); }
    }
}
