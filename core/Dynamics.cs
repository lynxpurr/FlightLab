using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using V = System.Numerics.Vector3;

namespace FlightLab;

public enum Solver { Native, Chrono, Compare }

// One process per game session, never per frame. Snapshots contain only state,
// so reviewing a clip cannot advance the solver or share a live native handle.
public sealed class Dynamics(string project) : IDisposable
{
    ChronoPipe? pipe;
    Flight? bound;
    public Solver Mode { get; private set; }
    public void Select(Solver mode)
    {
        if (mode != Solver.Native) pipe ??= new ChronoPipe(project);
        else Dispose();
        Mode = mode;
    }
    public void Bind(Flight f, bool restore = false)
    {
        if (restore && f.Engine != Mode) throw new InvalidOperationException("Snapshot mode mismatch");
        f.Engine = Mode;
        if (Mode == Solver.Native) { f.Travel = V.Zero; f.WheelSink = 0; }
        if (!restore)
        {
            f.ChronoState = default;
            f.Reference = null;
            if (Mode == Solver.Compare)
            {
                f.Reference = f.Copy();
                f.Reference.Engine = Solver.Native;
                f.Reference.Auto = default;
                f.Reference.Weather = null; // The main aircraft owns the shared wind clock.
            }
        }
        pipe?.Reset(f);
        bound = f;
    }

    public void Step(Flight f, Controls input, float dt = Flight.StepTime)
    {
        if (f.End) return;
        if (f.Engine != Mode || !ReferenceEquals(f, bound)) throw new InvalidOperationException("Bind flight before stepping");
        f.PrepareWind(dt);
        bool guided = f.Auto.Active;
        if (guided) input = f.Auto.Guide(f, dt);
        var start = f.Pos;
        V? referenceStart = null;
        if (f.Reference is { End: false } other)
        {
            referenceStart = other.Pos;
            other.Gear = f.Gear;
            other.Hook = f.Hook;
            other.Wind = f.Wind;
            other.Integrate(input, dt, guided, null);
        }
        f.Integrate(input, dt, guided, pipe);
        f.FinishStep(start, referenceStart, guided, dt);
    }
    public void Dispose() { pipe?.Dispose(); pipe = null; bound = null; Mode = Solver.Native; }
}

internal sealed class ChronoPipe : IDisposable
{
    readonly Process worker;
    readonly Stream input, output;
    readonly Timer watchdog;
    readonly double[] reply = new double[24];
    string? error;
    int steps;
    public ChronoPipe(string project)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectChrono", "pychrono-10");
        string exe = Path.Combine(root, "python.exe");
        string script = Path.Combine(project, "chrono_scene", "bridge.py");
        if (!File.Exists(exe) || !File.Exists(script)) throw new FileNotFoundException("Missing PyChrono runtime or bridge.py");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = project
        };
        start.ArgumentList.Add("-I"); start.ArgumentList.Add(script);
        start.Environment["PATH"] = Path.Combine(root, "Library", "bin") + ";" + start.Environment["PATH"];
        worker = Process.Start(start) ?? throw new IOException("PyChrono could not start");
        worker.ErrorDataReceived += (_, e) => { if (e.Data != null) error = e.Data; };
        worker.BeginErrorReadLine();
        input = worker.StandardInput.BaseStream;
        output = worker.StandardOutput.BaseStream;
        watchdog = new Timer(_ => Stop(), null, 15000, Timeout.Infinite);
        try
        {
            Span<byte> hello = stackalloc byte[8];
            output.ReadExactly(hello);
            if (!hello.SequenceEqual("FLCH0003"u8)) throw new IOException("Chrono bridge version mismatch");
            ReadOnlySpan<double> geometry = [Flight.MainX, Flight.MainZ, Flight.NoseZ, Flight.Wheel, Flight.StripZ, Flight.StripWidth, Flight.StripLength, Flight.DeckWidth, Flight.DeckLength];
            input.Write(MemoryMarshal.AsBytes(geometry));
            input.Flush();
            watchdog.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch (Exception ex) { Dispose(); throw new IOException(error ?? "PyChrono handshake failed", ex); }
    }

    void Exchange(ReadOnlySpan<double> data)
    {
        watchdog.Change(3000, Timeout.Infinite);
        try
        {
            input.Write(MemoryMarshal.AsBytes(data));
            input.Flush();
            output.ReadExactly(MemoryMarshal.AsBytes(reply.AsSpan()));
            foreach (var value in reply) if (!double.IsFinite(value)) throw new InvalidDataException("Nonfinite Chrono state");
            if (reply[17] != steps) throw new InvalidDataException("Chrono tick mismatch");
        }
        catch (IOException ex) { throw new IOException(error ?? "Chrono connection lost", ex); }
        finally { watchdog.Change(Timeout.Infinite, Timeout.Infinite); }
    }

    public void Reset(Flight f)
    {
        var p = f.Pos; var v = f.Vel; var q = f.Att; var w = f.Omega;
        steps = 0;
        if (f.ChronoState.IsEmpty)
        {
            Exchange([-1, p.X, p.Y, p.Z, v.X, v.Y, v.Z, q.X, q.Y, q.Z, q.W, w.X, w.Y, w.Z, f.Time, 0]);
            return;
        }
        Span<double> reset = stackalloc double[22];
        reset[0] = -1;
        f.ChronoState.Span[..13].CopyTo(reset[1..14]);
        reset[14] = f.Time;
        reset[15] = 1;
        f.ChronoState.Span[18..].CopyTo(reset[16..]);
        Exchange(reset);
    }
    public void Advance(Flight f, float dt, V acceleration, V localRate, Surface deck, bool brake)
    {
        var d = deck.Center; var u = deck.Velocity;
        int flags = (f.Gear ? 1 : 0) | (brake ? 2 : 0) | (f.Captured ? 4 : 0);
        steps++;
        Exchange([flags,dt,acceleration.X,acceleration.Y,acceleration.Z,localRate.X,localRate.Y,localRate.Z,
                  d.X,d.Y,d.Z,u.X,u.Y,u.Z,deck.Pitch,deck.Rate]);
        V Vec(int i) => new((float)reply[i], (float)reply[i + 1], (float)reply[i + 2]);
        f.ChronoState = reply[..];
        f.Pos = Vec(0); f.Vel = Vec(3);
        f.Att = Quaternion.Normalize(new Quaternion(Vec(6), (float)reply[9]));
        f.Omega = Vec(10); f.Travel = Vec(13); f.WheelSink = (float)reply[16];
    }
    void Stop() { try { if (!worker.HasExited) worker.Kill(); } catch (InvalidOperationException) { } }
    public void Dispose()
    {
        watchdog.Dispose();
        input.Dispose();
        if (!worker.WaitForExit(750)) Stop();
        output.Dispose(); worker.Dispose();
    }
}
