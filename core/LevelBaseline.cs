using System.Diagnostics;
using System.Numerics;

namespace FlightLab;

public enum LevelGroup { Z, R }

public sealed record LevelWindow(int Seq, int Tick, double[] Observation, double[] Raw, Controls Applied,
    double DecisionMs, int BrainSteps);

// In-process controls only. The decision function receives an observation, never a mutable aircraft.
public static class LevelBaseline
{
    static readonly double TrimThrottle = Flight.Level().Throttle;

    public static LevelWindow Decide(LevelGroup group, LevelObservation o, int seq, int tick)
    {
        var start = Stopwatch.GetTimestamp();
        double[] raw = group switch
        {
            LevelGroup.Z => [0, 0, 0, 0],
            LevelGroup.R => Feedback(o),
            _ => throw new ArgumentOutOfRangeException(nameof(group))
        };
        static float Limit(double axis) => (float)Math.Clamp(axis, -1, 1);
        Controls input = new(Limit(raw[0]), Limit(raw[1]), Limit(raw[2]), Limit(raw[3]), false);
        return new(seq, tick, o.Values(), raw, input, Stopwatch.GetElapsedTime(start).TotalMilliseconds, 0);
    }

    static double[] Feedback(LevelObservation o)
    {
        // Outer loops command vertical speed and bank. Thrust moves a lever, so close the loop on its position.
        double climb = Math.Clamp(.25 * o.HeightErrorM, -7, 7);
        double bank = Math.Clamp(o.HeadingErrorRad, -.35, .35);
        double lever = Math.Clamp(TrimThrottle + .035 * o.SpeedErrorMps + .009 * climb, 0, 1);
        return [.045 * (climb - o.VerticalMps) - .06 * o.OmegaX,
            2.2 * (bank - o.BankRad) + .1 * o.OmegaZ,
            1.1 * o.HeadingErrorRad + .4 * o.OmegaY,
            5 * (lever - o.Throttle)];
    }

    public static void CheckState(Flight f, float windX, Controls applied)
    {
        if (f.Auto.Active || f.Suspended.Active || f.Weather != null || f.Mode != Lesson.Runway ||
            f.Gear || f.Hook || f.Input != applied || f.Wind != new Vector3(windX, 0, 0))
            throw new InvalidDataException("Unexpected level control source, action, wind or configuration");
        if (!float.IsFinite(f.Pos.LengthSquared()) || !float.IsFinite(f.Vel.LengthSquared()) ||
            !float.IsFinite(f.Omega.LengthSquared()) || !float.IsFinite(f.Travel.LengthSquared()) || !float.IsFinite(f.Att.LengthSquared()) ||
            Math.Abs(f.Att.LengthSquared() - 1) > .0001f || !(f.Throttle is >= 0 and <= 1) || !(f.Power is >= 0 and <= 1))
            throw new InvalidDataException("Invalid level aircraft state");
    }

    public static string? Interruption(Flight f) => f.Ground || f.Landed || f.Contacts > 0 ? "ground" :
        f.Failure != "" ? "flight-failure" : null;

    public static LevelResult Fly(Dynamics physics, LevelSuite suite, LevelCase c, LevelGroup group,
        Action<int, Flight, LevelAxes>? frame = null, Action<LevelWindow>? window = null)
    {
        if (physics.Mode == Solver.Compare) throw new ArgumentException("Independent solvers required");
        var f = suite.Start(c);
        physics.Bind(f);
        var score = new LevelEvaluation(suite);
        Controls input = default;
        CheckState(f, 0, input);
        frame?.Invoke(0, f, suite.Errors(suite.Observe(f)));
        for (int k = 0; k < suite.Duration; k++)
        {
            if (k % suite.ControlTicks == 0)
            {
                var w = Decide(group, suite.Observe(f), k / suite.ControlTicks, k);
                input = w.Applied;
                if (!score.Decide(k, input)) break;
                window?.Invoke(w);
            }
            float x = c.WindAt(k);
            f.Wind = new(x, 0, 0);
            physics.Step(f, input);
            CheckState(f, x, input);
            var errors = suite.Errors(suite.Observe(f));
            var stop = Interruption(f);
            score.Commit(k + 1, errors, f.Input, stop);
            frame?.Invoke(k + 1, f, errors);
            if (stop != null) break;
        }
        return score.Finish();
    }
}
