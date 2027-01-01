using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlightLab;

public sealed record BrainTimeouts(int LoadMs = 300000, int ResetMs = 60000, int StepMs = 60000);
public sealed record BrainExchange(string Request, string Reply, double ElapsedMs);

// Validate the same bytes on the live pipe and during offline verification.
public sealed partial record BrainProtocol(string Model, string Mapping, int Strength = 0)
{
    public const int MaxLine = 65536;
    static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };
    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static BrainProtocol For(string script, string policy) =>
        new(Hash(File.ReadAllBytes(script)), MappingFor(policy));
    public static string MappingFor(string policy) => Hash(Encoding.UTF8.GetBytes("mock-v1/" + policy));

    public string Hello => Strength > 0
        ? JsonSerializer.Serialize(new { v = 1, type = "hello", backend = "full", window_us = 50000, strength_hz = Strength })
        : JsonSerializer.Serialize(new { v = 1, type = "hello", backend = "mock", window_us = 50000 });
    public string Reset(string episode, int seed) =>
        JsonSerializer.Serialize(new { v = 1, type = "reset", episode, seed, ratio = 1, model = Model, mapping = Mapping });
    public static string Step(string episode, int seq, int tick, double[] obs) =>
        JsonSerializer.Serialize(new { v = 1, type = "step", episode, seq, tick, obs });
    public static string Close => JsonSerializer.Serialize(new { v = 1, type = "close" });

    internal static JsonElement Read(string line, string type)
    {
        if (Encoding.UTF8.GetByteCount(line) >= MaxLine || line.Contains('\n'))
            throw new InvalidDataException("Protocol line length or framing");
        JsonElement msg = JsonElement.Parse(line, Options);
        if (msg.GetProperty("v").GetInt32() != 1) throw new InvalidDataException("Protocol version");
        var kind = msg.GetProperty("type").GetString();
        if (kind == "error")
            throw new InvalidDataException($"Worker {msg.GetProperty("code")}: {msg.GetProperty("reason")}");
        if (kind != type) throw new InvalidDataException($"Expected {type}");
        return msg;
    }

    public void Ready(string line)
    {
        var msg = Read(line, "ready");
        if (msg.GetProperty("backend").GetString() != (Strength > 0 ? "full" : "mock") ||
            (Strength > 0 && (msg.GetProperty("strength_hz").GetInt32() != Strength ||
             msg.GetProperty("target").GetString() != "sparse-cpu" || msg.GetProperty("dt_us").GetInt32() != 100)) ||
            msg.GetProperty("model").GetString() != Model ||
            msg.GetProperty("mapping").GetString() != Mapping || !msg.GetProperty("persistent").GetBoolean() ||
            msg.GetProperty("window_us").GetInt32() != 50000)
            throw new InvalidDataException("Worker identity or capabilities");
    }

    public static void ResetOk(string line, string episode)
    {
        if (Read(line, "reset_ok").GetProperty("episode").GetString() != episode)
            throw new InvalidDataException("Reset episode");
    }
    public static void Closed(string line) => Read(line, "closed");

    public static double[] Action(string line, string episode, int seq, int tick)
    {
        var msg = Read(line, "action");
        if (msg.GetProperty("episode").GetString() != episode || msg.GetProperty("seq").GetInt32() != seq ||
            msg.GetProperty("tick").GetInt32() != tick)
            throw new InvalidDataException("Action episode, sequence or tick");
        var values = msg.GetProperty("u");
        if (values.GetArrayLength() != 4) throw new InvalidDataException("Expected four axes");
        var axes = values.EnumerateArray().Select(x => x.GetDouble()).ToArray();
        if (axes.Any(x => !double.IsFinite(x) || Math.Abs(x) > 1))
            throw new InvalidDataException("Action out of range");
        return axes;
    }
}

// Single owner, single outstanding exchange. Blocking pipe I/O stays on a worker thread.
// Cancellation breaks a blocked Windows pipe read by terminating only this child.
internal sealed class FlyBrainClient : IDisposable
{
    static readonly UTF8Encoding Strict = new(false, true);
    readonly Process worker;
    readonly Stream input, output;
    readonly byte[] buffer = new byte[BrainProtocol.MaxLine];
    readonly CancellationTokenRegistration cancel;
    readonly BrainTimeouts limits;
    readonly Action<BrainExchange>? record;
    readonly Task errors;
    readonly BrainProtocol protocol;
    readonly B1Profile? candidate;
    string diagnostic = "";
    string episode = "";
    int sequence;

    public FlyBrainClient(string project, string policy, string injection, BrainTimeouts limits,
        Action<BrainExchange>? record, CancellationToken token, B1Profile? candidate = null)
    {
        this.limits = limits;
        this.record = record;
        if ((policy == "b1") != (candidate != null)) throw new ArgumentException("Expected a B1 profile");
        this.candidate = candidate;
        int strength = policy switch
        {
            "zero" or "feedback" => 0, "full-300" => 300, "full-600" => 600, "full-900" => 900, "b1" => 160,
            _ => throw new ArgumentException("Unknown brain policy")
        };
        bool full = strength > 0;
        if (full && injection != "") throw new ArgumentException("Fault injection is mock only");
        string script = Path.Combine(project, "flybrain", candidate?.Rewired == true ? "w_worker.py" :
            candidate != null ? "b1.py" : full ? "full.py" : "mock.py");
        protocol = candidate?.Protocol ?? (full ? BrainProtocol.Active(strength).Protocol : BrainProtocol.For(script, policy));
        string python = full ? Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_PYTHON")
            : Environment.GetEnvironmentVariable("FLIGHTLAB_MOCK_PYTHON") ?? "python";
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = project,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-I", "-B", "-u", script, policy, candidate?.Folder ?? injection }
        };
        if (full) info.Environment["OPENBLAS_NUM_THREADS"] = "1";
        token.ThrowIfCancellationRequested();
        worker = Process.Start(info) ?? throw new IOException("Cannot launch FlyBrain worker");
        cancel = token.Register(Kill);
        input = worker.StandardInput.BaseStream;
        output = new BufferedStream(worker.StandardOutput.BaseStream);
        errors = DrainErrors();
        try { protocol.Ready(Exchange(protocol.Hello, limits.LoadMs, "hello").Reply); }
        catch { Dispose(); throw; }
    }

    public BrainReadout? Latest { get; private set; }
    public int ProcessId => worker.Id;

    async Task DrainErrors()
    {
        char[] tail = new char[1024];
        int n;
        while ((n = await worker.StandardError.ReadAsync(tail).ConfigureAwait(false)) > 0)
            diagnostic = new string(tail, 0, n);
    }

    BrainExchange Exchange(string request, int ms, string stage, bool closing = false)
    {
        byte[] bytes = Strict.GetBytes(request + "\n");
        if (bytes.Length > buffer.Length) throw new InvalidDataException("Request too long");
        using var deadline = new CancellationTokenSource(ms);
        using var stop = deadline.Token.Register(Kill);
        long start = Stopwatch.GetTimestamp();
        try
        {
            input.Write(bytes);
            input.Flush();
            for (int i = 0; i < buffer.Length; i++)
            {
                int value = output.ReadByte();
                if (value < 0) throw new EndOfStreamException("Worker exited or truncated reply");
                if (value != '\n') { buffer[i] = (byte)value; continue; }
                string line = Strict.GetString(buffer, 0, i);
                if (closing)
                {
                    input.Close();
                    worker.WaitForExit();
                    if (worker.ExitCode != 0 || output.ReadByte() != -1) throw new IOException("Invalid worker exit");
                }
                deadline.Token.ThrowIfCancellationRequested();
                var exchange = new BrainExchange(request, line, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                record?.Invoke(exchange);
                return exchange;
            }
            throw new InvalidDataException("Reply exceeds 64 KiB");
        }
        catch (Exception ex) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException($"{stage} timeout after {ms} ms", ex);
        }
        catch (IOException ex) { throw new IOException($"{stage}: {ex.Message} {diagnostic}", ex); }
    }

    public void Reset(string next, int seed)
    {
        if (string.IsNullOrWhiteSpace(next) || next == episode) throw new ArgumentException("Fresh episode required");
        BrainProtocol.ResetOk(Exchange(protocol.Reset(next, seed), limits.ResetMs, "reset").Reply, next);
        episode = next;
        sequence = 0;
        Latest = null;
    }

    public LevelWindow Decide(LevelObservation observation, int seq, int tick)
    {
        if (episode == "" || seq != sequence || tick != 6 * seq) throw new InvalidOperationException("Worker clock");
        var obs = observation.Values();
        var row = Exchange(BrainProtocol.Step(episode, seq, tick, obs), limits.StepMs, $"step {seq}");
        var u = BrainProtocol.Action(row.Reply, episode, seq, tick);
        var raw = u;
        if (candidate != null) Latest = candidate.Verify(row.Reply, seq, u, out raw);
        else if (protocol.Strength > 0) Latest = protocol.Readout(row.Reply, seq, obs, u);
        sequence++;
        return new(seq, tick, obs, raw, new((float)u[0], (float)u[1], (float)u[2], (float)u[3], false), row.ElapsedMs, Latest == null ? 0 : 500);
    }

    public void Close() => BrainProtocol.Closed(Exchange(BrainProtocol.Close, 2000, "close", true).Reply);
    void Kill()
    {
        try { if (!worker.HasExited) worker.Kill(); }
        catch (InvalidOperationException) { }
    }
    public void Dispose()
    {
        cancel.Dispose();
        Kill();
        worker.WaitForExit(2000);
        input.Dispose();
        output.Dispose();
        errors.GetAwaiter().GetResult();
        worker.Dispose();
    }
}
