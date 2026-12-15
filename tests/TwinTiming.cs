using System.Diagnostics;
using FlightLab;
using static FlightLab.Exploration;

static partial class TwinBatch
{
    sealed record Latency(double P50, double P95, double P99, double Max, int OverCallback, int OverWindow);
    sealed record Usage(double CpuSeconds, long PeakBytes, long LogBytes, double[] WaitMs, Latency Latency);
    sealed record Timing(double Seconds, double Speed, Usage World, Usage A, Usage? B);
    sealed record Resources(int Started, int Launchers, int Alive, int CleanCloses, int ForcedStops, bool PauseTakeover,
        bool StallTimeout, Dictionary<Trial, Timing> Trials);

    static Latency Quantiles(double[] samples)
    {
        var sorted = samples.Order().ToArray();
        if (sorted.Length == 0 || sorted.Any(x => !double.IsFinite(x) || x < 0))
            throw new InvalidDataException("Invalid MA-03 wait");
        double Q(double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
        return new(Q(.5), Q(.95), Q(.99), sorted[^1],
            sorted.Count(x => x > 1000.0 / 120), sorted.Count(x => x > 50));
    }

    // Measure between reset and shutdown. Per-process peaks cover process lifetime.
    // The joint high-water mark is sampled, not the sum of independent peaks.
    sealed class Meter : IDisposable
    {
        readonly Process host = Process.GetCurrentProcess();
        readonly Process? a, b;
        readonly long start;
        readonly double hostCpu, cpuA, cpuB;
        readonly List<double> world = new(), waitsA = new(), waitsB = new();
        long peak;

        static double Cpu(Process? p) => p?.TotalProcessorTime.TotalSeconds ?? 0;
        public Meter(LandmarkBrain? left, LandmarkBrain? right)
        {
            a = left?.Worker;
            b = right?.Worker;
            Memory();
            hostCpu = Cpu(host);
            cpuA = Cpu(a);
            cpuB = Cpu(b);
            start = Stopwatch.GetTimestamp();
        }

        void Memory()
        {
            host.Refresh();
            a?.Refresh();
            b?.Refresh();
            peak = Math.Max(peak, host.WorkingSet64 + (a?.WorkingSet64 ?? 0) + (b?.WorkingSet64 ?? 0));
        }

        public void Add(double elapsed, double left, double? right)
        {
            world.Add(elapsed);
            waitsA.Add(left);
            if (right != null) waitsB.Add(right.Value);
            if (world.Count % 10 == 0) Memory();
        }

        public Timing Finish(long timeline, long logA, long logB)
        {
            double time = Stopwatch.GetElapsedTime(start).TotalSeconds;
            Memory();
            double left = Cpu(a) - cpuA, right = Cpu(b) - cpuB;
            static Usage Row(double cpu, long bytes, long size, List<double> waits) =>
                new(cpu, bytes, size, waits.ToArray(), Quantiles(waits.ToArray()));
            return new(time, world.Count * WindowSteps / 120.0 / time,
                Row(Cpu(host) - hostCpu + left + right, peak, timeline + logA + logB, world),
                Row(left, a?.PeakWorkingSet64 ?? 0, logA, waitsA),
                logB == 0 ? null : Row(right, b?.PeakWorkingSet64 ?? 0, logB, waitsB));
        }
        public void Dispose() => host.Dispose();
    }

    static void ValidateTiming(Timing timing, int windows, long timeline, long logA, long logB, bool neural)
    {
        static bool Valid(Usage u, int n, long bytes, bool process) =>
            u.WaitMs.Length == n && u.Latency == Quantiles(u.WaitMs) && u.LogBytes == bytes &&
            double.IsFinite(u.CpuSeconds) && u.CpuSeconds >= 0 &&
            (process ? u.PeakBytes > 0 : u.PeakBytes == 0 && u.CpuSeconds == 0);
        if (!(timing.Seconds > 0) || !double.IsFinite(timing.Seconds) ||
            timing.Speed != windows * WindowSteps / 120.0 / timing.Seconds ||
            !Valid(timing.World, windows, timeline + logA + logB, true) || !Valid(timing.A, windows, logA, neural) ||
            (logB == 0 ? timing.B != null : timing.B == null || !Valid(timing.B, windows, logB, neural)) ||
            timing.World.CpuSeconds < timing.A.CpuSeconds + (timing.B?.CpuSeconds ?? 0) - 1e-6 ||
            timing.World.WaitMs.Where((ms, i) => ms < timing.A.WaitMs[i] || ms < (timing.B?.WaitMs[i] ?? 0)).Any())
            throw new InvalidDataException("Invalid MA-03 resource measurements");
    }
}
