using FlightLab;
using System.Diagnostics;
using System.Text.Json;

static partial class ExplorationBatch
{
    sealed record WaitReplay(RateSpan?[] Shifts, int? FirstUncertain, WaitFailure? Failure, int? FailedAt,
        RateChoice Choice, bool Masked, long InitialBytes, long DeliveryBytes, long[] Elapsed);
    sealed record WaitComparison(string Flight, Pilot Driver, bool Conflict, decimal OffsetPx, decimal VerticalPx,
        WaitReplay Adaptive, WaitReplay EqualTime);

    // Observer only. Re-render each side separately, stopping at its own decision.
    // No phase metadata or future frame enters AdaptiveWait.
    static WaitReplay ReplayWait(AvoidCase c, AvoidTrace trace, decimal dx, decimal dy, WaitPolicy policy)
    {
        var session = Guid.NewGuid();
        var shifts = new List<RateSpan?>(10);
        var elapsed = new List<long>(32);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var gate = new AdaptiveWait(session, ViewMode.Full, policy);
        long initial = GC.GetAllocatedBytesForCurrentThread() - start, allocated = 0;
        for (int n = 1; n <= 32 && gate.Waiting; n++)
        {
            var request = trace.Inputs[n].Request;
            if (request.Session != trace.Run.Session || request.Window != n)
                throw new InvalidDataException("AF-04 adaptive source identity");
            int exposure = request.Tick - VisualSensor.Delay;
            var image = RasterizePhase(trace.World[exposure], c.Layout.Radius, Math.Sign(c.Heading) * dx, dy).Image;
            if (dx == 0 && dy == 0)
            {
                var original = trace.Inputs[n - 1].Captured;
                if (!SameExposure(image, original)) throw new InvalidDataException("AF-04 adaptive origin");
                image = original;
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            long stamp = Stopwatch.GetTimestamp();
            var span = gate.Deliver(session, n, request.Tick, image);
            long ticks = Stopwatch.GetTimestamp() - stamp;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            elapsed.Add(ticks);
            if (n >= 23) shifts.Add(span);
        }
        return new(shifts.ToArray(), gate.FirstUncertain, gate.Failure, gate.FailedAt,
            gate.Choice ?? throw new InvalidDataException("AF-04 adaptive deadline"),
            gate.Suppressed, initial, allocated, elapsed.ToArray());
    }

    static void DiagnoseAdaptive(string root, string summaryHash, string format, Dictionary<AvoidCase, AvoidTrace> traces)
    {
        var offsets = PhaseOffsets.Where(x => x < .5m).ToArray();
        var mode = format == RateProtocol ? BearingMode.Wait : BearingMode.Drift;
        var cases = BearingPlan(format == TimingProtocol, format == RateProtocol)
            .Where(c => c.View == ViewMode.Full && c.Bearing == mode).ToArray();
        foreach (var policy in Enum.GetValues<WaitPolicy>())
            ReplayWait(cases[0], traces[cases[0]], 0, 0, policy);
        var rows = new List<WaitComparison>();
        foreach (var c in cases)
        foreach (decimal dy in offsets)
        foreach (decimal dx in offsets)
        {
            var test = ReplayWait(c, traces[c], dx, dy, WaitPolicy.Adaptive);
            var control = ReplayWait(c, traces[c], dx, dy, WaitPolicy.EqualTime);
            if (test.Choice != control.Choice || !test.Shifts.SequenceEqual(control.Shifts) ||
                test.Masked != test.Choice.Suppressed || control.Masked ||
                test.FirstUncertain != control.FirstUncertain || test.Failure != control.Failure ||
                test.FailedAt != control.FailedAt)
                throw new InvalidDataException($"AF-04 adaptive pair {c.Name()} {dx} {dy}");
            // AvoidPass has already checked each stratum against its zero-lateral reference.
            rows.Add(new(c.Name(), c.Driver, Conflict(c.Layout), dx, dy, test, control));
        }
        if (rows.Count != 2048) throw new InvalidDataException("AF-04 adaptive grid");
        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-adaptive-{Guid.NewGuid():N}"));
        string path = Path.Combine(dir.FullName, "adaptive.json");
        using (var stream = File.Open(path, FileMode.CreateNew))
            JsonSerializer.Serialize(stream, new { Format = format, SummaryHash = summaryHash,
                Resolution = 256, Frequency = Stopwatch.Frequency, Rows = rows }, Json);
        Console.WriteLine($"PASS AF-04 adaptive {rows.Count} paired histories: {path}");
    }
}
