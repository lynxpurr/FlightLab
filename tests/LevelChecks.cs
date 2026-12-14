using FlightLab;
using System.Numerics;
using System.Text;
using System.Text.Json;

sealed class LevelChecks
{
    int count;
    void Check(string name, bool ok)
    {
        if (!ok) throw new Exception("Level failure: " + name);
        Console.WriteLine("PASS level " + name);
        count++;
    }

    static bool Rejected(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or JsonException) { return true; }
        return false;
    }

    public int Run(bool integration)
    {
        string root = Directory.GetCurrentDirectory();
        var suite = LevelSuite.Load(root);
        Check("frozen clock, limits and seeds", suite.Duration == 3600 && suite.ScoreAfter == 2400 &&
            suite.PhysicsHz == 120 && suite.ControlHz == 20 && suite.ControlTicks == 6 &&
            suite.Target == new LevelAxes(600, 100, 0, 0) && suite.FullLimit == new LevelAxes(80, 20, 45, 35) &&
            suite.FinalLimit == new LevelAxes(5, 2, 3, 3) && suite.Seeds.SequenceEqual([41001, 41002, 41003, 41004]));
        var json = File.ReadAllText(Path.Combine(root, "docs", LevelSuite.FileName));
        foreach (var (from, to) in new (string, string)[] {
            ("41002", "41001"), ("[960, 1440]", "[960, 960]"), ("\"high\"", "\"trim\""),
            ("\"control_hz\": 20", "\"control_hz\": 19"), ("\"min_pass_total\": 28", "\"min_pass_total\": 27"),
            ("\"spec\":", "\"spec\": \"FLY-001\", \"spec\":"), ("\"heading_deg\": 6", "\"wrong\": 6") })
            Check("reject edit " + from, Rejected(() => LevelSuite.Parse(Encoding.UTF8.GetBytes(json.Replace(from, to)))));

        (string Id, int Y, int Speed, int Heading, int Bank, int Wind)[] cases = [
            ("trim",600,100,0,0,0), ("high",620,100,0,0,0), ("low",580,100,0,0,0),
            ("fast",600,105,0,0,0), ("slow",600,95,0,0,0), ("right",600,100,6,8,0),
            ("left",600,100,-6,-8,0), ("mixed1",585,104,-5,0,3), ("mixed2",615,96,5,0,-3)];
        var trim = Flight.Level();
        Check("case order", suite.Cases.Select(c => c.Id).SequenceEqual(cases.Select(c => c.Id)));
        foreach (var expected in cases)
        {
            var c = suite.Cases.Single(c => c.Id == expected.Id);
            var f = suite.Start(c);
            var o = suite.Observe(f);
            Check(c.Id + " initialization, signs and wind intervals", f.Pos == new Vector3(0, expected.Y, 0) &&
                Vector3.Distance(f.Vel, f.Nose * expected.Speed) < 1e-5 && f.Wind == default &&
                f.Gear == false && !f.Hook && !f.Auto.Active && !f.Suspended.Active && f.Airborne &&
                f.Throttle == trim.Throttle && f.Power == trim.Power && f.Mode == Lesson.Runway &&
                Math.Abs(o.PitchRad) < 1e-6 && Math.Abs(o.BankRad / Flight.Rad - expected.Bank) < 1e-5 &&
                Math.Abs(o.HeadingErrorRad / Flight.Rad + expected.Heading) < 1e-5 &&
                o.HeightErrorM == 600 - expected.Y && Math.Abs(o.SpeedErrorMps - (100 - expected.Speed)) < 2e-5 &&
                Enumerable.Range(0, 3600).All(k => c.WindAt(k) == (k is >= 960 and < 1440 ? expected.Wind : 0)));
        }
        PulseChecks();
        FlightStudy.CheckHoldoutFixtures(root, Check);
        Scoring(suite);
        using var physics = new Dynamics(root);
        FlightChecks(suite, physics);
        CheckLog(suite, physics);
        FeedbackDev.Checks(root, physics, suite, Check);
        if (integration)
        {
            physics.Select(Solver.Chrono);
            FlightChecks(suite, physics);
            FeedbackDev.Checks(root, physics, suite, Check);
        }
        return count;
    }

    void PulseChecks()
    {
        double[] center = new double[9], scale = Enumerable.Repeat(1.0, 9).ToArray(), initial = new double[9];
        center[8] = .25;
        initial[0] = .125;
        double[] obs = new double[12];
        obs[10] = .25;
        PulseEncoder Reset() => new(center, scale, initial);
        var encoder = Reset();
        Check("encoder neutral with trim offset", encoder.Step(obs).All(x => x == 0));
        obs[0] = .0625;
        Check("encoder carry between windows", encoder.Step(obs)[0] == 0 && encoder.Step(obs)[0] == 1);
        obs[0] = -.0625;
        Check("encoder signed floor and sign switch", encoder.Step(obs)[1] == 1 && encoder.Step(obs)[1] == 0);
        obs[0] = .0625;
        Check("encoder fresh phase on reset", encoder.Step(obs)[0] == 0 && Reset().Step(obs)[0] == 0 &&
            encoder.Step(obs)[0] == 1 && initial[0] == .125);
        obs[0] = 2;
        obs[1] = -2;
        obs[4] = obs[9] = obs[11] = 1;
        obs[10] = .5;
        Check("encoder saturation, unused fields and lever", encoder.Step(obs)
            .SequenceEqual([8,0,0,8,0,0,0,0,0,0,0,0,0,0,0,0,2,0]));
        Check("encoder rejects invalid observation", Rejected(() => encoder.Step(new double[11])) &&
            Rejected(() => encoder.Step(Enumerable.Repeat(double.NaN, 12).ToArray())));
        Check("encoder rejects bad scale and phase", Rejected(() => new PulseEncoder(center, new double[9], initial)) &&
            Rejected(() => new PulseEncoder(center, scale, scale)));
    }

    void Scoring(LevelSuite suite)
    {
        LevelResult Sample(Func<int, LevelAxes> errors, int skip = -1, int manual = -1, int replace = -1)
        {
            var score = new LevelEvaluation(suite);
            for (int t = 1; t <= 3600; t++)
            {
                if ((t - 1) % 6 == 0 && !score.Decide(t - 1, default)) break;
                if (t != skip) score.Commit(t, errors(t), t == replace ? new(1,0,0,0,false) : default,
                    t == manual ? "manual" : null);
            }
            return score.Finish();
        }
        var tie = Sample(t => t == 2400 ? suite.FullLimit : suite.FinalLimit);
        Check("inclusive limits, exclusive start", tie.Passed && tie.Rmse == suite.FinalLimit &&
            tie.Peak == suite.FullLimit && tie.SettledAt == 2401 && tie.Scored == 1200 && tie.Windows == 600);
        foreach (int t in new[] { 2401, 3600 })
            Check("include " + t, Sample(k => k == t ? new(5.001,2,3,3) : suite.FinalLimit)
                is { FailedAt: 3600, Failure: "rmse-height" });
        Check("one excess frame sticks", Sample(t => t == 1 ? new(0,0,-45.0001,0) : default)
            is { FailedAt: 1, Failure: "full-heading", SettledAt: 2 });
        Check("no false settling", Sample(t => t == 3600 ? new(6,0,0,0) : default) is { Passed: true, SettledAt: null });
        Check("shortest arc and half turn", LevelSuite.Wrap(Math.PI) == -Math.PI && LevelSuite.Wrap(-Math.PI) == -Math.PI &&
            Math.Abs(LevelSuite.Wrap(2 * Math.PI - .01) + .01) < 1e-12 && Math.Abs(LevelSuite.Wrap(-2 * Math.PI + .01) - .01) < 1e-12);
        Check("gap and truncation", Sample(_ => default, skip: 400).FailedAt == 400 &&
            Sample(_ => default, skip: 3600).Failure == "incomplete");
        Check("manual and replaced action", Sample(_ => default, manual: 96).Failure == "manual" &&
            Sample(_ => default, replace: 18).Failure == "input-replaced");
        Check("reject invalid values", Sample(t => t == 2 ? new(0,double.NaN,0,0) : default).Failure == "nonfinite" &&
            new Controls[] { new(1.001f,0,0,0,false), new(0,0,float.NaN,0,false), new(0,0,0,0,true) }
            .All(u => !new LevelEvaluation(suite).Decide(0, u)));
        var action = new LevelEvaluation(suite);
        action.Decide(0, new(1,0,0,0,false));
        for (int i = 1; i <= 6; i++) action.Commit(i, default, new(1,0,0,0,false));
        action.Decide(6, new(-.5f,0,0,0,false));
        var partial = action.Finish();
        Check("per-window variation and saturation", !partial.Passed && partial.Variation[0] == 1.5 && partial.Saturation[0] == .5);
        var plan = (from c in suite.Cases from seed in suite.Seeds select (c.Id, seed)).ToArray();
        LevelTally Tally(Func<string,int,bool> pass) =>
            LevelTally.Count(suite, plan.Select(x => (x.Id, x.seed, pass(x.Id, x.seed))));
        Check("trim excluded", Tally((id, _) => id == "trim") is { Passed: 0, Total: 32, TrimPassed: 4, MeetsTarget: false });
        Check("total and per-case gates", Tally((id,s) => s != 41001 || id is "left" or "right" or "mixed1" or "mixed2")
            is { Passed: 28, MeetsTarget: true } && !Tally((id,s) => id != "fast" || s >= 41003).MeetsTarget &&
            !Tally((_,s) => s != 41001).MeetsTarget);
        var all = plan.Select(x => (x.Id, x.seed, true));
        Check("no missing or repeated episodes", Rejected(() => LevelTally.Count(suite, all.Skip(1))) &&
            Rejected(() => LevelTally.Count(suite, all.Append(all.First()))));
    }

    void CheckLog(LevelSuite suite, Dynamics physics)
    {
        var c = suite.Cases.Single(x => x.Id == "mixed2");
        var folder = Directory.CreateTempSubdirectory("flightlab-level-");
        string state = Path.Combine(folder.FullName, "state.csv");
        string windows = Path.Combine(folder.FullName, "windows.jsonl");
        LevelResult Replay() => LevelLog.Replay(folder.FullName, suite, c, LevelGroup.R);
        try
        {
            var live = LevelLog.Record(folder.FullName, suite, physics, c, LevelGroup.R, [], []);
            var copy = Replay();
            Check("record-only scoring", live.Passed && JsonSerializer.Serialize(live) == JsonSerializer.Serialize(copy));
            var frames = File.ReadAllLines(state);
            File.WriteAllLines(state, frames[..^1]);
            Check("reject lost final frame", Rejected(() => Replay()));
            File.WriteAllLines(state, frames);
            var decisions = File.ReadAllLines(windows);
            File.WriteAllLines(windows, decisions.Skip(1));
            Check("reject shifted window sequence", Rejected(() => Replay()));
            File.WriteAllLines(windows, decisions);
            var first = frames[1].Split(',');
            first[1] = "1";
            frames[1] = string.Join(',', first);
            File.WriteAllLines(state, frames);
            Check("reject substituted initial position", Rejected(() => Replay()));
        }
        finally
        {
            File.Delete(state);
            File.Delete(windows);
            folder.Delete();
        }
    }

    void FlightChecks(LevelSuite suite, Dynamics physics)
    {
        var engine = physics.Mode;
        var trim = suite.Cases[0];
        foreach (int sign in new[] { -1, 1 })
        {
            Flight Pulse(Controls input)
            {
                var f = suite.Start(trim);
                physics.Bind(f);
                for (int n = 0; n < 12; n++) physics.Step(f, input);
                return f;
            }
            var pitch = Pulse(new(sign,0,0,0,false));
            var roll = Pulse(new(0,sign,0,0,false));
            var yaw = Pulse(new(0,0,sign,0,false));
            var thrust = Pulse(new(0,0,0,sign,false));
            Check($"{engine} four single-axis pulses {sign}", pitch.Omega.X * sign > 0 && pitch.Pitch * sign > 0 &&
                roll.Omega.Z * sign < 0 && roll.Bank * sign > 0 && yaw.Omega.Y * sign < 0 && yaw.Nose.X * sign > 0 &&
                (thrust.Throttle - suite.Start(trim).Throttle) * sign > 0);
        }
        foreach (var c in suite.Cases.Where(c => c.Id is "trim" or "mixed1" or "mixed2"))
        {
            int frames = 0, windows = 0;
            float x = c.Id == "trim" ? 0 : c.Id == "mixed1" ? 3 : -3;
            bool ok = true;
            Vector3 previous = default;
            LevelObservation last = default;
            var result = LevelBaseline.Fly(physics, suite, c, LevelGroup.Z, (t, f, _) =>
            {
                ok &= frames++ == t && f.Input == default && !f.Auto.Active &&
                    f.Wind.X == (t is >= 961 and <= 1440 ? x : 0);
                if (t == 961 || t == 1441) ok &= Vector3.Distance(f.Vel, previous) < .2;
                previous = f.Vel;
                last = suite.Observe(f);
            }, w =>
            {
                ok &= w.Seq == windows++ && w.Tick == frames - 1 && w.Tick == w.Seq * 6 &&
                    w.BrainSteps == 0 && w.Observation.SequenceEqual(last.Values()) &&
                    w.Observation.Length == 12 && w.Applied == default;
            });
            Check($"{engine} {c.Id} state, action and wind clocks", ok && frames == 3601 && windows == 600 &&
                result.Scored == 1200 && result.Variation.All(n => n == 0));
        }
        var right = suite.Cases.Single(c => c.Id == "right");
        var run = LevelBaseline.Fly(physics, suite, right, LevelGroup.R);
        LevelBaseline.Fly(physics, suite, trim, LevelGroup.Z);
        var repeat = LevelBaseline.Fly(physics, suite, right, LevelGroup.R);
        Check($"{engine} rule reset and repeat", run.Passed && run.Steps == 3600 && run.Variation[1] > 0 &&
            run.Rmse == repeat.Rmse && run.Peak == repeat.Peak && run.Variation.SequenceEqual(repeat.Variation));
    }
}
