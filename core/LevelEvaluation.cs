namespace FlightLab;

public readonly record struct LevelAxes(double HeightM, double AirspeedMps, double HeadingDeg, double BankDeg)
{
    internal LevelAxes Map(Func<double, double> op) =>
        new(op(HeightM), op(AirspeedMps), op(HeadingDeg), op(BankDeg));
    internal LevelAxes Zip(LevelAxes v, Func<double, double, double> op) =>
        new(op(HeightM, v.HeightM), op(AirspeedMps, v.AirspeedMps), op(HeadingDeg, v.HeadingDeg), op(BankDeg, v.BankDeg));
    internal bool Finite => double.IsFinite(HeightM) && double.IsFinite(AirspeedMps) &&
        double.IsFinite(HeadingDeg) && double.IsFinite(BankDeg);
    internal string? Excess(LevelAxes limit) => HeightM > limit.HeightM ? "height" :
        AirspeedMps > limit.AirspeedMps ? "speed" : HeadingDeg > limit.HeadingDeg ? "heading" :
        BankDeg > limit.BankDeg ? "bank" : null;
}

public sealed record LevelResult(int Steps, int Windows, int Scored, int? FailedAt, string? Failure,
    LevelAxes Peak, LevelAxes? Rmse, int? SettledAt, double[] Variation, double[] Saturation)
{
    public bool Passed => Failure == null;
}

// Shared by the live runner and record-only verification. State zero is never scored.
public sealed class LevelEvaluation(LevelSuite suite)
{
    int steps, windows, scored;
    int? failedAt, settledAt;
    string? failure;
    LevelAxes peak, squares;
    readonly double[] variation = new double[4], saturated = new double[4];
    float[]? previous;
    Controls held;

    public void Fail(int tick, string cause)
    {
        failedAt ??= tick;
        failure ??= cause;
    }

    public bool Decide(int k, Controls input)
    {
        if (k != steps || k != windows * suite.ControlTicks || k >= suite.Duration)
        {
            Fail(k, "window-sequence");
            return false;
        }
        float[] axes = [input.Pitch, input.Roll, input.Yaw, input.Thrust];
        if (input.Brake || axes.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1))
        {
            Fail(k, "invalid-action");
            return false;
        }
        for (int i = 0; i < axes.Length; i++)
        {
            if (previous != null) variation[i] += Math.Abs((double)axes[i] - previous[i]);
            if (Math.Abs(axes[i]) == 1) saturated[i]++;
        }
        held = input;
        previous = axes;
        windows++;
        return true;
    }

    public void Commit(int tick, LevelAxes errors, Controls actual, string? interruption = null)
    {
        if (tick != steps + 1 || tick > suite.Duration || tick > windows * suite.ControlTicks)
        {
            Fail(steps + 1, "missing-or-out-of-order");
            return;
        }
        steps++;
        if (interruption != null) Fail(tick, interruption);
        if (actual != held) Fail(tick, "input-replaced");
        if (!errors.Finite) { Fail(tick, "nonfinite"); return; }
        var magnitude = errors.Map(Math.Abs);
        peak = peak.Zip(magnitude, Math.Max);
        if (magnitude.Excess(suite.FullLimit) is string axis) Fail(tick, "full-" + axis);
        if (magnitude.Excess(suite.FinalLimit) == null) settledAt ??= tick;
        else settledAt = null;
        if (tick > suite.ScoreAfter)
        {
            squares = squares.Zip(errors, (sum, e) => sum + e * e);
            scored++;
        }
    }

    public LevelResult Finish()
    {
        LevelAxes? rmse = null;
        if (steps != suite.Duration || scored != suite.Duration - suite.ScoreAfter)
            Fail(Math.Min(steps + 1, suite.Duration), "incomplete");
        else
        {
            rmse = squares.Map(sum => Math.Sqrt(sum / scored));
            if (rmse.Value.Excess(suite.FinalLimit) is string axis) Fail(steps, "rmse-" + axis);
        }
        return new(steps, windows, scored, failedAt, failure, peak, rmse, rmse.HasValue ? settledAt : null,
            [.. variation], saturated.Select(n => windows > 0 ? n / windows : 0).ToArray());
    }
}

public sealed record LevelTally(int Passed, int Total, int TrimPassed, Dictionary<string, int> ByCase, bool MeetsTarget)
{
    public static LevelTally Count(LevelSuite suite, IEnumerable<(string Id, int Seed, bool Passed)> results)
    {
        var entries = new Dictionary<(string, int), bool>();
        foreach (var row in results)
            if (!entries.TryAdd((row.Id, row.Seed), row.Passed))
                throw new InvalidDataException("Duplicate level episode");
        var counts = new Dictionary<string, int>();
        int trim = 0;
        foreach (var c in suite.Cases)
        {
            int passed = 0;
            foreach (int seed in suite.Seeds)
            {
                if (!entries.Remove((c.Id, seed), out bool ok))
                    throw new InvalidDataException($"Missing level episode {c.Id}/{seed}");
                if (ok) passed++;
            }
            if (suite.Diagnostic(c.Id)) trim += passed;
            else counts.Add(c.Id, passed);
        }
        if (entries.Count != 0) throw new InvalidDataException("Unknown level episode");
        int total = counts.Values.Sum();
        return new(total, counts.Count * suite.Seeds.Count, trim, counts,
            total >= suite.MinTotal && counts.Values.All(n => n >= suite.MinPerCase));
    }
}
