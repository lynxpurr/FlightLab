using System.Diagnostics;
using System.Text;

namespace FlightLab;

internal sealed record CoastLocked(string Directory, string FitFile, string Arm);

// One stdio worker per episode. No layout, scenario or trial ID in argv.
sealed class CoastWorker : IDisposable
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    readonly Process worker;
    readonly Stream input, output;
    readonly Task<string> diagnostic;
    readonly byte[] buffer = new byte[BrainProtocol.MaxLine];
    readonly TextWriter log;
    int busy;
    internal int ProcessId => worker.Id;

    public CoastWorker(string root, TextWriter log, string? model = null, string? rewire = null,
        CoastLocked? locked = null)
    {
        if (locked != null && (model == null || rewire != null))
            throw new ArgumentException("Expected only CT-10 model assets");
        this.log = log;
        var python = model == null ? Environment.GetEnvironmentVariable("FLIGHTLAB_MOCK_PYTHON") ?? "python" :
            Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON") ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_PYTHON");
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain",
                model == null ? "coast.py" : locked != null ? "coast_locked.py" :
                rewire == null ? "coast_worker.py" : "coast_rewired.py") }
        };
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("FLIGHTLAB_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(key);
        if (model != null)
        {
            start.ArgumentList.Add(Path.GetFullPath(model));
            if (rewire != null) start.ArgumentList.Add(Path.GetFullPath(rewire));
            if (locked != null)
            {
                start.ArgumentList.Add(Path.GetFullPath(locked.Directory));
                start.ArgumentList.Add(Path.GetFullPath(locked.FitFile));
                start.ArgumentList.Add(locked.Arm);
            }
            start.Environment["OPENBLAS_NUM_THREADS"] = "1";
            foreach (string key in new[] { "FLIGHTLAB_BRAIN_DATA", "FLIGHTLAB_BRAIN_HOME" })
                start.Environment[key] = Environment.GetEnvironmentVariable(key) ?? throw new InvalidOperationException("Set " + key);
        }
        worker = Process.Start(start) ?? throw new IOException("Cannot start coast worker");
        input = worker.StandardInput.BaseStream;
        output = new BufferedStream(worker.StandardOutput.BaseStream);
        diagnostic = worker.StandardError.ReadToEndAsync();
    }

    public string Exchange(string request) => Transfer(request, false);
    public string Close(string request) => Transfer(request, true);

    string Transfer(string request, bool close)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Concurrent coast requests");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var cancel = timeout.Token.Register(Stop);
        long start = Stopwatch.GetTimestamp();
        try
        {
            var bytes = Utf8.GetBytes(request + "\n");
            if (bytes.Length > buffer.Length) throw new InvalidDataException("Oversized request");
            input.Write(bytes);
            input.Flush();
            for (int i = 0; i < buffer.Length; i++)
            {
                int value = output.ReadByte();
                if (value < 0) throw new EndOfStreamException("Coast worker stopped: " + diagnostic.GetAwaiter().GetResult());
                if (value != '\n') { buffer[i] = (byte)value; continue; }
                int length = i > 0 && buffer[i - 1] == '\r' ? i - 1 : i;
                string reply = Utf8.GetString(buffer, 0, length);
                if (close)
                {
                    input.Close();
                    worker.WaitForExit();
                    if (worker.ExitCode != 0 || output.ReadByte() != -1)
                        throw new InvalidDataException("Unexpected coast worker exit or extra output");
                }
                timeout.Token.ThrowIfCancellationRequested();
                var row = new BrainExchange(request, reply, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                log.WriteLine(System.Text.Json.JsonSerializer.Serialize(row));
                return reply;
            }
            throw new InvalidDataException("Oversized coast reply");
        }
        catch (Exception ex) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException("Coast worker timeout", ex);
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    internal void Stop()
    {
        try { if (!worker.HasExited) worker.Kill(); }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        Stop();
        worker.WaitForExit(2000);
        input.Dispose();
        output.Dispose();
        worker.Dispose();
    }
}
