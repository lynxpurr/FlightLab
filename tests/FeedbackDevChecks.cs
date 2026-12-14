using FlightLab;

static partial class FeedbackDev
{
    // Mutate the trace directly so the semantic checks are exercised even without file hashes.
    public static void Checks(string root, Dynamics physics, LevelSuite suite, Action<string,bool> check)
    {
        var plan = Load(Path.Combine(root, "docs", FileName));
        const LevelGroup pilot = LevelGroup.R;
        void Test(string name, bool ok) => check($"{physics.Mode} feedback development {name}", ok);
        Trace Fly(Sample c, bool pause = true) => new Session(physics, suite, c, pilot).Fly(pause);
        Sample Find(string name) => plan.Cases.Single(x => x.Id == name);
        var trim = Fly(Find("trim"));
        Result Read(Sample c, Trace trace) => Replay(suite, plan, c, physics.Mode, pilot, trace, trim);
        void Reject(string name, Sample c, Trace trace)
        {
            try { Read(c, trace); }
            catch (InvalidDataException) { Test("reject " + name, true); return; }
            Test("reject " + name, false);
        }
        Test("trim", Read(Find("trim"), trim).MeetsDiagnostic && trim.Events.Length == 0);
        var slow = Load(Path.Combine(root, "docs", WindFile));
        Test("wind revision only changes the period", slow.RecoveryTicks == plan.RecoveryTicks &&
            slow.Cases.Length == 3 && slow.Cases[0] == Find("trim") &&
            slow.Cases.Skip(1).All(c => c == (Find(c.Id) with { PeriodTicks = 2880 })));
        foreach (var (name, step, visible) in new[] { ("up-left", 1080, 1080), ("fast-right", 1201, 1206) })
        {
            var c = Find(name);
            var trace = Fly(c);
            var normal = Fly(c, pause: false);
            var r = Read(c, trace);
            var e = trace.Events.Single();
            Test(name + " before, after and first observation", r.EventTick == step && r.VisibleTick == visible &&
                e.Before == trim.States[step] && e.Before != e.After && r.MeetsDiagnostic);
            Test(name + " pause leaves entire trajectory unchanged", trace.States.SequenceEqual(normal.States) &&
                trace.Windows.SequenceEqual(normal.Windows) && Json(trace.Events) == Json(normal.Events));
            Reject("missing event", c, trace with { Events = [] });
            Reject("duplicate event", c, trace with { Events = [e, e] });
            Reject("one step late", c, trace with { Events = [e with { Tick = step + 1 }] });
            Reject("one window late", c, trace with { Events = [e with { VisibleTick = visible + 6 }] });
            Reject("wrong first observation", c, trace with { Events = [e with { Observation = new double[12] }] });
            Reject("fake pre-event state", c, trace with { Events = [e with { Before = e.After }] });
            Reject("missing last state", c, trace with { States = trace.States[..^1] });
            Reject("missing window", c, trace with { Windows = trace.Windows[..^1] });
            var states = trace.States.ToArray();
            states[step] = e.Before;
            Reject("no applied jump", c, trace with { States = states, Events = [e with { After = e.Before }] });
            var windows = trace.Windows.ToArray();
            windows[visible / 6] = trim.Windows[visible / 6];
            Reject("stale observation", c, trace with { Windows = windows });
        }

        foreach (string name in new[] { "wind-positive", "target-left" })
        {
            var c = Find(name);
            var trace = Fly(c);
            var r = Read(c, trace);
            Test(name + " no jump or recovery", trace.Events.Length == 0 && r.RecoveryTicks == null &&
                r.TrackingRmse != null && trace.States[c.Tick] == trim.States[c.Tick]);
            var states = trace.States.ToArray();
            states[c.Tick + 1] = trim.States[c.Tick + 1];
            Reject(name + " shifted reference or wind", c, trace with { States = states });
            int first = c.Tick / suite.ControlTicks + 1;
            var w = Parse<Command>(trace.Windows[first]);
            Test(name + " visible in correct window", w.Tick == first * suite.ControlTicks &&
                w.Observation[c.WindMps == 0 ? 2 : 1] < 0 && trace.Windows[first - 1] == trim.Windows[first - 1]);
            if (c.Kind == "wind")
            {
                var revised = slow.Cases.Single(x => x.Id == name);
                var run = Fly(revised);
                var next = Replay(suite, slow, revised, physics.Mode, pilot, run, trim);
                Test("both wind versions keep their outcomes", !r.MeetsDiagnostic && next.MeetsDiagnostic);
                Reject("wrong period", c, run);
            }
        }
    }
}
