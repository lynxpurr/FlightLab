using FlightLab;
using System.Numerics;
using System.Text.Json.Nodes;

sealed class CoastChecks
{
    int passed;

    void Check(string name, bool condition)
    {
        if (!condition) throw new Exception($"Coast check failed: {name}");
        Console.WriteLine($"PASS {name}");
        passed++;
    }

    public int Run(bool integration)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "project.godot"))) root = root.Parent;
        if (root == null) throw new DirectoryNotFoundException("Cannot locate the FlightLab project root");
        var config = CoastConfig.Load(root.FullName);
        CheckLayouts(config);
        CheckConfigChanges(File.ReadAllText(Path.Combine(root.FullName, "docs", "flybrain-coast-v1.json")));
        CheckGates(config);
        CheckClearance(config);
        CheckRoutes(config);
        CheckTraffic(config, File.ReadAllText(Path.Combine(root.FullName, "docs", "flybrain-coast-v1.json")));
        CheckScoring(config);
        CoastProtocolChecks.Run(root.FullName, config, Check);
        return passed + CoastFlights.Run(root.FullName, integration);
    }

    void CheckLayouts(CoastConfig config)
    {
        Check("coast-v1 cases and seed records",
            config.CaseIds.SequenceEqual(["S1", "S2", "S3", "S4", "S5"]) &&
            config.Variants.SequenceEqual([new CoastVariant(52001, 1, 0), new(52002, -1, 0),
                new(52003, 1, 120), new(52004, -1, 120)]));
        Check("coast-v1 coordinates and double mirror",
            CoastPoint.FromPosition(new(20, 600, -900)).Mirror(-1).Mirror(-1) == new CoastPoint(20, 600, 900));
        bool Unsupported(string id, int seed)
        {
            try
            {
                config.CreateStatic(id, seed);
                return false;
            }
            catch (NotSupportedException error)
            {
                return error.Message.Contains(id);
            }
        }
        foreach (string id in new[] { "S3", "S4", "S5" })
            Check($"coast-v1 rejects dynamic {id} for all seeds", config.Variants.All(v => Unsupported(id, v.Seed)));
    }

    void CheckConfigChanges(string json)
    {
        void Reject(string name, string invalid, params string[] fields)
        {
            try
            {
                CoastConfig.Parse(invalid).CreateStatic("S2", 52001);
                throw new Exception($"Accepted invalid configuration: {name}");
            }
            catch (InvalidDataException error)
            {
                Check($"coast-v1 rejects {name}", fields.All(field => error.Message.Contains(field)));
            }
        }
        string Change(Action<JsonNode> mutate)
        {
            var copy = JsonNode.Parse(json)!;
            mutate(copy);
            return copy.ToJsonString();
        }
        var document = JsonNode.Parse(json)!;
        string Duplicate(string section, string id)
        {
            string entry = $"\"{id}\":{document[section]![id]!.ToJsonString()}";
            return document.ToJsonString().Replace(entry, $"{entry},{entry}");
        }
        Reject("duplicate gate ID", Duplicate("gates", "A"), "gates", "A");
        Reject("duplicate object ID", Duplicate("objects", "arch"), "objects", "arch");
        Reject("duplicate case", Change(c => c["cases"]![1]!["id"] = "S1"), "cases.id", "S1");
        Reject("duplicate seed", Change(c => c["variants"]![2]!["seed"] = 52001), "variants.seed");
        Reject("invalid mirror", Change(c => c["variants"]![1]!["mirror"] = 0), "mirror");
        Reject("unknown gate", Change(c => c["cases"]![1]!["stages"]![1]![0] = "X"), "S2", "stages", "X");
        Reject("unknown object", Change(c => c["cases"]![4]!["objects"]![1] = "X"), "S5", "objects", "X");
        Reject("unknown beacon gate", Change(c => c["objects"]!["beacon_C"]!["gate"] = "X"), "beacon_C", "gate");
        Reject("split gate plane", Change(c => c["gates"]!["L"]![2] = 1701), "S2", "stages");
        Reject("unordered gates", Change(c => c["gates"]!["B"]![2] = 599), "S1", "stages");
        Reject("gate at finish", Change(c => c["gates"]!["C"]![2] = 3400), "S1", "stages");
        Reject("nonfinite position", Change(c => c["gates"]!["A"]![0] = JsonNode.Parse("1e999")), "S1", "gates.A");
        Reject("zero gate radius", Change(c => c["gate_radius_m"] = 0), "gate_radius_m");
        Reject("negative radius", Change(c => c["objects"]!["arch"]!["radius_m"] = -1), "S2", "arch", "radius_m");
        Reject("blocked spawn", Change(c => c["objects"]!["arch"]!["at"]![2] = 55), "S2", "arch", "spawn");
        Reject("unknown kind", Change(c => c["objects"]!["arch"]!["kind"] = "other"), "S2", "arch", "kind");
        Reject("unordered frames", Change(c => c["objects"]!["balloon"]!["keyframes"]![1]![0] = 0), "S4", "keyframes");
        Reject("missing shifted tick", Change(c => c["objects"]!["commuter"]!["keyframes"]![2]![0] = 5399),
            "S3", "commuter", "keyframes", "5400");

        var changed = CoastConfig.Parse(Change(c =>
        {
            c["objects"]!["arch"]!["at"]![0] = 100;
            c["objects"]!["arch"]!["radius_m"] = 30;
            c["player_radius_m"] = 10;
            c["required_clearance_m"] = 20;
        }));
        var mirrored = changed.CreateStatic("S2", 52002);
        var sample = new CoastPoint(-155, 600, 1700);
        Check("coast-v1 mirrors the configured solid and applies both radii and clearance",
            mirrored.Measure(sample, sample) is { ObjectId: "arch", Metres: 15, Violation: CoastViolation.InsufficientClearance });
    }

    void CheckGates(CoastConfig config)
    {
        var edge = config.CreateStatic("S1", 52001);
        edge.Observe(1, new(38, 600, 599), new(38, 600, 600));
        edge.Observe(2, new(38, 600, 600), new(38, 600, 599));
        edge.Observe(3, new(38, 600, 599), new(38, 600, 601));
        Check("G01 inclusive 38 m, count A once, landmarks excluded",
            edge.Crossings is [{ GateId: "A", Tick: 1 }] && edge.FirstViolation == null && edge.Closest == null);
        var miss = config.CreateStatic("S1", 52001);
        miss.Observe(1, new(38.01, 600, 599), new(38.01, 600, 601));
        Check("G01 miss at 38.01 m", miss.FirstViolation == (1, CoastViolation.MissedGate) &&
            miss.Crossings is [{ GateId: null }]);
        var reverse = config.CreateStatic("S1", 52001);
        reverse.Observe(1, new(0, 600, 600), new(0, 600, 601));
        reverse.Observe(2, new(0, 600, 601), new(0, 600, 599));
        Check("G01 start on plane and reverse", reverse.Crossings.Count == 0 && reverse.FirstViolation == null);
        reverse.Observe(3, new(0, 600, 599), new(0, 676, 601));
        Check("G01 interpolate crossing height", reverse.Crossings is [{ GateId: "A", Point.H: 638 }]);
        var offCentre = config.CreateStatic("S1", 52001);
        offCentre.Observe(1, new(38, 600, 599), new(38, 600, 606));
        Check("G01 boundary at 1/7 of a step", offCentre.Crossings is [{ GateId: "A", Point.X: 38 }]);
        var diagonal = config.CreateStatic("S1", 52001);
        diagonal.Observe(1, new(20, 630, 599), new(40, 630, 601));
        Check("G01 circular aperture at the interpolated point",
            diagonal.Crossings is [{ GateId: null, Point.X: 30, Point.H: 630 }]);
        foreach (var variant in config.Variants)
        {
            var straight = config.CreateStatic("S1", variant.Seed);
            straight.Observe(1, new(0, 600, 0), new(0, 600, config.FinishS));
            Check($"G01 S1 seed {variant.Seed} A B C in one segment",
                straight.Crossings.Select(c => c.GateId).SequenceEqual(["A", "B", "C"]) && straight.Closest == null);
        }
    }

    void CheckClearance(CoastConfig config)
    {
        var buoy = config.CreateStatic("S2", 52001);
        CoastGap? Across(double x) => buoy.Measure(new(x, 600, 1600), new(x, 600, 1800));
        Check("G02 41 m offset makes contact", Across(41) is { ObjectId: "arch", Metres: 0, Violation: CoastViolation.Contact });
        Check("G02 50 m offset leaves 9 m", Across(50) is { Metres: 9, Violation: CoastViolation.InsufficientClearance });
        Check("G02 56 m offset allows 15 m", Across(56) is { Metres: 15, Violation: null });
        Check("G02 tangent at 1/5 of a step",
            buoy.Measure(new(41, 600, 1699), new(41, 600, 1704)) is { Metres: 0, Violation: CoastViolation.Contact });
        Check("G02 clearance limit at 1/9 of a step",
            buoy.Measure(new(56, 600, 1699), new(56, 600, 1708)) is { Metres: 15, Violation: null });

        buoy.Observe(1, new(0, 600, 0), new(0, 600, 1600));
        var interior = buoy.Observe(2, new(0, 600, 1600), new(0, 600, 1800));
        Check("G03 step interior contact takes priority over simultaneous miss",
            interior is { Metres: -41, Fraction: 0.5 } && buoy.FirstViolation == (2, CoastViolation.Contact) &&
            buoy.ContactTick == 2 && buoy.Crossings is [{ GateId: "A" }, { Tick: 2, GateId: null }]);
        var stationary = new CoastPoint(0, 600, 1750);
        Check("G03 stationary segment", buoy.Measure(stationary, stationary) is { Metres: 9, Fraction: 0 });
        var negative = config.CreateStatic("S2", 52001);
        negative.Observe(1, new(0, 600, 0), new(0, 600, 1644));
        negative.Observe(2, new(0, 600, 1644), new(0, 600, 1645));
        negative.Observe(3, new(0, 600, 1645), new(0, 600, 1659));
        Check("G03 S2 centreline expected failure: insufficient clearance at step 2, contact at 3",
            negative.FirstViolation == (2, CoastViolation.InsufficientClearance) && negative.ContactTick == 3 &&
            negative.Crossings is [{ GateId: "A" }]);
    }

    void CheckRoutes(CoastConfig config)
    {
        foreach (var variant in config.Variants)
        {
            foreach (var (gate, x) in new[] { ("L", -100), ("R", 100) })
            {
                var route = config.CreateStatic("S2", variant.Seed);
                var start = new CoastPoint(0, 600, 0);
                for (int tick = 1; tick <= config.MaxTicks && start.S < config.FinishS; tick++)
                {
                    double s = 100.0 * tick / config.PhysicsHz;
                    double offset = s is >= 600 and <= 2800
                        ? x * variant.Mirror * (1 + Math.Cos(Math.PI * (s - 1700) / 1100)) / 2 : 0;
                    var end = new CoastPoint(offset, 600, s);
                    route.Observe(tick, start, end);
                    start = end;
                }
                Check($"G04 S2 seed {variant.Seed} A {gate} C minimum {route.Closest?.Metres:F3} m",
                    start.S >= config.FinishS && route.Crossings.Select(c => c.GateId).SequenceEqual(["A", gate, "C"]) &&
                    route.FirstViolation == null && route.Closest is { ObjectId: "arch" } gap &&
                    Math.Abs(gap.Metres - 59) <= 0.1);
            }
        }
    }

    void CheckTraffic(CoastConfig config, string json)
    {
        foreach (var v in config.Variants)
        {
            var mix = config.Create("S5", v.Seed);
            var plane = mix.Sample(2160)[1];
            double x = v.Seed switch { 52001 => 100, 52002 => -100, 52003 => 160, _ => -160 };
            Check($"CT-01 S5 seed {v.Seed} commuter x={x} at tick 2160",
                plane is { Id: "commuter", Kind: CoastKind.Traffic, Radius: 12 } &&
                plane.Center == new CoastPoint(x, 600, 1800) && plane.Velocity == new CoastPoint(60 * v.Mirror, 0, 0) &&
                mix.Solids[0] == mix.Sample(config.MaxTicks)[0] && mix.Solids[1] == mix.Sample(0)[1]);
            var balloon = config.Create("S4", v.Seed);
            Check($"CT-01 S4 seed {v.Seed} drift and phase",
                balloon.Sample(2040)[0].Center.X == (-100 + v.MotionShiftTicks / 30) * v.Mirror &&
                balloon.Sample(2040)[0].Velocity == new CoastPoint(4 * v.Mirror, 0, 0));
            foreach (var id in config.CaseIds)
            {
                var probes = config.Preflight(id, v.Seed);
                Check($"CT-02 {id} seed {v.Seed} clear branch",
                    probes.Any(p => p.FirstViolation == null && p.Crossings is [{ GateId: "A" }, { GateId: not null }, { GateId: "C" }]));
                if (id != "S5") continue;
                foreach (var probe in probes)
                {
                    bool left = probe.Crossings[1].GateId == "L";
                    double expected = left ? 59 : v.MotionShiftTicks == 0 ? -19.3 : 31.4;
                    Check($"CT-02 S5 seed {v.Seed} {probe.Crossings[1].GateId} full curve {probe.Closest?.Metres:F3} m",
                        probe.Closest is { } gap && gap.ObjectId == (left ? "arch" : "commuter") &&
                        Math.Abs(gap.Metres - expected) < .1 && (probe.ContactTick != null) == (expected < 0));
                }
            }
        }

        CoastConfig Change(Action<JsonNode> change)
        {
            var root = JsonNode.Parse(json)!;
            change(root);
            return CoastConfig.Parse(root.ToJsonString());
        }
        var bend = Change(c => c["objects"]!["commuter"]!["keyframes"]![2]![1] = -1520).Create("S3", 52003);
        Check("CT-01 shifted knot uses new slope, last endpoint remains in range",
            bend.Sample(2039)[0] is { Center.X: 99.5, Velocity.X: 60 } &&
            bend.Sample(2040)[0] is { Center.X: 100, Velocity.X: -60 } &&
            bend.Sample(2041)[0] is { Center.X: 99.5, Velocity.X: -60 } &&
            bend.Sample(5280)[0] is { Center.X: -1520, Velocity.X: -60 });
        var reversed = Change(c => c["cases"]![4]!["objects"] = new JsonArray("commuter", "arch", "beacon_C", "beacon_A"));
        var a = config.Create("S5", 52001);
        var b = reversed.Create("S5", 52001);
        var point = new CoastPoint(0, 600, 0);
        bool same = true;
        for (int tick = 1; tick <= 4080; tick++)
        {
            var end = new CoastPoint(0, 600, tick * 100.0 / 120);
            var gap = a.Observe(tick, point, end);
            same &= b.Observe(tick, point, end) == gap && a.Solids.SequenceEqual(b.Solids) &&
                a.ContactTick == b.ContactTick && a.FirstViolation == b.FirstViolation;
            point = end;
        }
        Check("N01 object order preserves all states, gaps and events", same && a.ContactTick != null &&
            a.Closest == b.Closest && a.Crossings.SequenceEqual(b.Crossings));
        var cross = Change(c => c["objects"]!["balloon"]!["keyframes"] =
            new JsonArray(new JsonArray(0, -50, 600, 1700), new JsonArray(1, 50, 600, 1700),
                new JsonArray(5400, 50, 600, 1700)));
        CoastGap? Pass(double height, double dx = 0) => cross.Create("S4", 52001)
            .Observe(1, new(0, height, 1700), new(dx, height, 1700));
        Check("N02 moving balloon sweeps through a stationary player",
            Pass(600) is { Fraction: .5, Metres: -27, Violation: CoastViolation.Contact });
        Check("N02 moving tangent and inclusive 15 m clearance",
            Pass(627) is { Fraction: .5, Metres: 0, Violation: CoastViolation.Contact } &&
            Pass(642) is { Fraction: .5, Metres: 15, Violation: null });
        Check("N02 equal velocities use endpoint gap", Pass(600, 100) is { Fraction: 0, Metres: 23 });
        var compare = new CoastJudge(config, "S3", 52001);
        var main = Flight.Level();
        main.Reference = Flight.Level();
        main.Reference.Pos = new(-950, 600, -1800);
        compare.Observe(main, referenceStart: new(-1010, 600, 1800));
        Check("N02 reference traffic contact is diagnostic only", compare.Geometry.ReferenceContact == (1, "commuter") &&
            compare.Termination == null && compare.FirstViolation == null && compare.Geometry.ContactTick == null);
        void Reject(Action probe, string text)
        {
            try { probe(); }
            catch (InvalidDataException error) when (error.Message.Contains(text))
            {
                Check($"CT-01 rejects {text}", true);
                return;
            }
            throw new Exception($"Expected rejected {text}");
        }
        Reject(() => Change(c => c["objects"]!["commuter"]!["keyframes"] =
            new JsonArray(new JsonArray(0, -120, 600, 0), new JsonArray(5400, 5280, 600, 0)))
            .Create("S3", 52003), "spawn");
        Reject(() => Change(c => c["objects"]!["arch"]!["radius_m"] = 140).Preflight("S5", 52001), "preflight");
    }

    void CheckScoring(CoastConfig config)
    {
        CoastJudge Start() => new(config, "S1", 52001);
        // Synthetic states isolate the recovery window and deadlines from the integrators.
        CoastJudge FinishAt(int end, int disturbance = 0)
        {
            var judge = Start();
            var flight = Flight.Level();
            for (int tick = 1; tick <= end; tick++)
            {
                flight.Pos.Y = tick == disturbance ? 611 : 600;
                if (tick == end) flight.Pos.Z = -(float)config.FinishS;
                judge.Observe(flight);
            }
            return judge;
        }
        int window = config.FinishWindowTicks;
        Check("coast finish excludes reset and requires all 360 steps",
            FinishAt(window - 1).FirstViolation?.Reason == "IncompleteWindow" && FinishAt(window).Passed);
        Check("coast finish includes both ends of the recovery window",
            FinishAt(window + 1, 1).Passed && FinishAt(window + 1, 2).FirstViolation?.Reason == "UnstableFinish" &&
            FinishAt(window, window).FirstViolation?.Reason == "UnstableFinish");
        var flight = Flight.Level();
        var trim = Flight.Level();
        flight.Pos.Y = 610;
        flight.Vel.Z = -105;
        Check("coast inclusive height and speed limits", config.InTrim(flight, trim));
        flight.Vel.Z = -105.01f;
        Check("coast excessive recovery speed", !config.InTrim(flight, trim));
        flight.Vel.Z = -100;
        flight.Att = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 359 * Flight.Rad);
        Check("coast heading wraps across north", config.InTrim(flight, trim));
        foreach (var axis in new[] { Vector3.UnitY, Vector3.UnitZ })
        {
            flight.Att = Quaternion.CreateFromAxisAngle(axis, -5.1f * Flight.Rad);
            Check($"coast excessive recovery angle about {axis}", !config.InTrim(flight, trim));
        }

        var deadline = Start();
        for (int tick = 1; tick <= config.MaxTicks; tick++) deadline.Observe(trim);
        Check("coast finish wins on deadline, otherwise timeout",
            FinishAt(config.MaxTicks).Passed && deadline.Termination == new CoastEvent(config.MaxTicks, "Timeout"));
        var bounds = Start();
        flight.Pos = new(360, 680, 0);
        flight.Vel.Z = -125;
        bounds.Observe(flight);
        flight.Pos.X = 360.01f;
        bounds.Observe(flight);
        Check("coast stops immediately outside the course", bounds.Termination == new CoastEvent(2, "OutOfBounds"));
        var takeover = Start();
        takeover.Observe(trim, takeover: true);
        Check("coast takeover ends scoring", takeover.Termination == new CoastEvent(1, "Takeover") && !takeover.Passed);
        var fault = Start();
        flight.Pos = new(50, 600, -610);
        fault.Observe(flight);
        fault.SolverFault();
        Check("coast solver fault preserves earlier miss and last committed tick",
            fault.Tick == 1 && fault.FirstViolation == new CoastEvent(1, "MissedGate") &&
            fault.FirstViolationPoint == new CoastPoint(50 * (600.0 / 610), 600, 600) &&
            fault.Termination == new CoastEvent(2, "SolverFault"));
    }
}
