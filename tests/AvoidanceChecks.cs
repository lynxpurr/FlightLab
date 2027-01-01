using FlightLab;
using System.Numerics;
using System.Text.Json;

static partial class ExplorationBatch
{
    public static int AvoidanceChecks(string root)
    {
        int passed = 0;
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException($"AF-04 failed: {name}");
            Console.WriteLine($"PASS AF-04 {name}");
            passed++;
        }
        var own = OpenSense.Capture(Flight.Level());
        var right = new VisualReading(0, new(52, 32, 8, new(2, 0), 1), null);
        var left = right with { Left = null, Right = new(44, 32, 8, new(-2, 0), 1) };
        var a = VisualAvoidance.Encode(own, right, true);
        var b = VisualAvoidance.Encode(own, left, true);
        var noMotion = VisualAvoidance.Encode(own, left, false);
        Check("reflected image changes signs, not strength", a[0] < 0 && a[1] < 0 && a[0] == -b[0] &&
            a[1] == -b[1] && a.Skip(2).SequenceEqual(b.Skip(2)));
        Check("single-frame control excludes motion and expansion", noMotion[0] == b[0] &&
            noMotion[1] == 0 && noMotion[6] == 0 && noMotion[8] == 0 && b[6] == 1 && b[8] > 0);
        Check("occluded sensor and empty sky have identical stimuli",
            VisualAvoidance.Encode(own, null, true).SequenceEqual(VisualAvoidance.Encode(own, new(6, null, null), true)));
        var disc = VisualSensor.Capture(0, Vector3.Zero, Quaternion.Identity, new(0, 0, -48), 9, false);
        var moved = VisualSensor.Capture(6, Vector3.Zero, Quaternion.Identity, new(3, 0, -48), 9, false);
        var probe = ProbePatches(disc.Left!, moved.Left!, VisualSensor.Read(disc, null).Left!,
            VisualSensor.Read(moved, disc).Left!, 3);
        Check("paired textured edges recover translation when the center is flat",
            probe is { PairedX: 3, Center.Status: VisualSensor.MatchStatus.Flat, TouchesBorder: false });
        var rimReading = VisualSensor.Read(moved, disc, true);
        var rimInput = VisualAvoidance.Encode(own, rimReading, true, VisualVariant.Rim);
        Check("Rim recovers horizontal motion without inventing vertical flow",
            rimReading.Left is { EdgeX: 3, Flow: null } && rimReading.Right is { EdgeX: 3, Flow: null } &&
            rimInput[1] == -1 && rimInput[6] == 1 && VisualAvoidance.Encode(own, rimReading, false, VisualVariant.Rim)[1] == 0);
        var clipped = VisualSensor.Capture(0, Vector3.Zero, Quaternion.Identity, new(-39, 0, -48), 9, false);
        Check("Rim requires both search regions and a prior",
            VisualSensor.Read(clipped with { Tick = 6 }, clipped, true).Left is { EdgeX: null, Flow: null } &&
            VisualSensor.Read(moved, null, true).Left?.EdgeX == null);
        var offAxis = right with { Left = right.Left! with { X = 72 } };
        var wide = VisualAvoidance.Encode(own, offAxis, true, VisualVariant.Wide);
        var narrow = VisualAvoidance.Encode(own, offAxis, true);
        Check("Wide changes only the directional taper", narrow[0] == 0 && wide[0] == -.5 &&
            narrow.Skip(1).SequenceEqual(wide.Skip(1)) &&
            VisualAvoidance.Encode(own, null, true, VisualVariant.Wide).SequenceEqual(VisualAvoidance.Encode(own, null, true)));
        var held = VariantPlan(HoldoutProtocol);
        var layouts = CrossingHoldout();
        Check("disjoint v2 geometries, controls, mirrors and pilots",
            held.Select(c => c.Name()).Distinct().Count() == 288 && VariantPlan(RegressionProtocol).Length == 180 &&
            layouts.Select(l => l with { Name = "" }).Distinct().Count() == 8 &&
            layouts.All(l => !AvoidLayout.All.Any(old => old == l with { Name = old.Name })));
        var ends = held.ToDictionary(c => c, c => c.Variant == VisualVariant.Wide && c.Layout.Name is "X01" or "X02"
            ? OpenEnd.Complete : OpenEnd.Contact);
        Check("two mirrored gains meet the registered floor",
            ScoreVariant(VisualVariant.Wide, ends) is { MeetsTarget: true, Gained: 2, Neither: 6 });
        var primary = new AvoidCase(layouts[0], -15, Pilot.Neural, ViewMode.Full) { Variant = VisualVariant.Wide };
        ends[primary] = OpenEnd.Contact;
        Check("one-way gain cannot pass", !ScoreVariant(VisualVariant.Wide, ends).MeetsTarget);
        ends[primary] = OpenEnd.Complete;
        ends[primary with { Layout = layouts[2], Variant = VisualVariant.Original }] = OpenEnd.Complete;
        Check("new contact vetoes gains even if the other direction failed",
            ScoreVariant(VisualVariant.Wide, ends) is { Gained: 2, AddedFailures: 1, MeetsTarget: false });
        ends.Remove(primary);
        try
        {
            ScoreVariant(VisualVariant.Wide, ends);
            throw new InvalidDataException("accepted incomplete score");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("missing or invalid primary"))
        {
            Check("reject missing mirrored result", true);
        }
        var crossing = new VisualObstacle("test", new(-12, 0, 0), new(2880, 0, 0), 1);
        Check("scripted traffic sweep detects between-step contact",
            crossing.Gap(Vector3.Zero, Vector3.Zero, 1) is { Fraction: .5, Metres: -7, Violation: CoastViolation.Contact });
        Check("full paired matrix is unique", AvoidPlan(true).Select(c => c.Name()).Distinct().Count() == 180 &&
            AvoidPlan(false).Length == 90);
        var dot = new EyeImage(44, 31, 1, 1, [128]);
        var bright = dot with { Gray = [255] };
        var edge = bright with { X = 0 };
        Check("preview uses the strongest uncut delivered stereo image before loss",
            VisibleRange([(0, null), (6, new(0, dot, dot)), (12, new(6, bright, dot)),
                (18, new(12, edge, edge)), (24, new(18, null, null))]) == new VisibleFrames(6, 18, 12));
        Check("preview handles empty, occluded and single-eye recordings",
            VisibleRange([(0, null), (6, new(0, null, null))]) == null &&
            VisibleRange([(0, null), (6, new(0, null, edge))]) == new VisibleFrames(6, 6, 6));
        foreach (int heading in new[] { 15, -15 })
        {
            var post = new AvoidCase(AvoidLayout.All.Single(l => l.Name == "Post"), heading, Pilot.Rule, ViewMode.Full);
            using var viewer = new AvoidLive(root, post.Layout, heading, post.View);
            Check("paused viewer never primes the delay line", !viewer.Pump(true) && viewer.Inputs.Count == 0);
            viewer.Paused = false;
            while (viewer.End == null)
            {
                if (!viewer.Pump(true)) throw new InvalidDataException("AF-04 teacher stalled");
                if (viewer.Tick != 6) continue;
                viewer.Paused = true;
                Check("hold first delivery without resampling", !viewer.Pump(true) && viewer.Tick == 6 &&
                    viewer.Inputs.Count == 2 && viewer.Inputs[0].Pixels == null &&
                    viewer.Inputs[1].Pixels is { Tick: 0, Left: not null, Right: not null } &&
                    viewer.Inputs[1].Delivered?.Left?.Flow == null);
                viewer.Paused = false;
            }
            Check($"full delayed observation sequence {heading}", viewer.End == OpenEnd.Complete &&
                viewer.Inputs.Count == 240 && viewer.WindowAt(1440) == 239 &&
                viewer.Inputs.Skip(1).Select((d, i) => ReferenceEquals(d.Pixels, viewer.Inputs[i].Captured) &&
                    d.Delivered == VisualSensor.Read(d.Pixels!, i == 0 ? null : viewer.Inputs[i - 1].Captured))
                    .All(ok => ok));
        }
        var temp = Directory.CreateTempSubdirectory("af04-test-");
        try
        {
            // Exercise the live and report paths without requiring the private AF-02 worker.
            var baseline = new AvoidCase(AvoidLayout.All.Single(l => l.Name == "Crossing"), 15, Pilot.Rule, ViewMode.Full);
            var reference = AvoidFlight(root, temp.FullName, baseline, null, null, null);
            foreach (var variant in new[] { VisualVariant.Rim, VisualVariant.Wide })
            {
                var scene = baseline with { Variant = variant };
                var record = AvoidFlight(root, temp.FullName, scene, null, null, null);
                var trace = AvoidFlight(root, temp.FullName, scene, record.Run, null, null);
                using var live = new AvoidLive(root, scene.Layout, scene.Heading, scene.View, variant: variant);
                live.Paused = false;
                while (live.End == null)
                    if (!live.Pump(true)) throw new InvalidDataException("AF-04 encoding stalled");
                Check($"{variant} live teacher matches replay", live.Frames.SequenceEqual(trace.World) &&
                    live.Inputs.Count == trace.Inputs.Count && live.Inputs.Zip(trace.Inputs).All(p =>
                        p.First.Delivered == p.Second.Delivered && p.First.Pulses.SequenceEqual(p.Second.Pulses)));

                var plot = JsonSerializer.SerializeToElement(AvoidPlot(scene, trace, reference), Json);
                var comparison = plot.GetProperty("Comparison");
                int common = comparison.GetProperty("LastCommonStep").GetInt32();
                var path = plot.GetProperty("Path");
                var stats = plot.GetProperty("Route");
                var last = trace.World[^1].Aircraft;
                var start = Exploration.Start(scene.Heading);
                Check($"{variant} route includes each physics tick and projects velocity directly",
                    path.GetArrayLength() == last.Tick + 1 &&
                    path.EnumerateArray().Select((p, i) => p.GetProperty("T").GetInt32() == i).All(ok => ok) &&
                    path[0].GetProperty("P")[1].GetDouble() == 0 && path[0].GetProperty("VelocityMps").GetDouble() == 0 &&
                    Math.Abs(path[last.Tick].GetProperty("VelocityMps").GetDouble() - Vector3.Dot(last.Velocity, start.Right)) < .0001);
                Check($"{variant} no fixed endpoint on contact", (stats.GetProperty("LastSecondM").ValueKind == JsonValueKind.Null)
                    == (trace.Run.End == OpenEnd.Contact));
                Check($"{variant} comparison samples the common step", common == Math.Min(trace.Run.Steps, reference.Run.Steps)
                    && plot.GetProperty("Path").EnumerateArray().Any(p => p.GetProperty("T").GetInt32() == common));
                if (variant == VisualVariant.Rim)
                    Check("report retains horizontal-only recovery", plot.GetProperty("Inputs").EnumerateArray().Any(d =>
                        d.GetProperty("EdgeL").ValueKind == JsonValueKind.Number && d.GetProperty("U").ValueKind == JsonValueKind.Null));
                else
                {
                    Check("wide report aligns with a partial baseline window", common % 6 != 0 && common < trace.Run.Steps &&
                        comparison.GetProperty("CurrentM").GetSingle() > comparison.GetProperty("OriginalM").GetSingle() &&
                        comparison.GetProperty("FirstAction").GetInt32() == 7);
                    var mirror = AvoidFlight(root, temp.FullName, scene with { Heading = -15 }, null, null, null);
                    var course = RouteSeries(trace);
                    var reflected = RouteSeries(mirror);
                    Check("mirrored routes reverse both signs at the common tick and after closest approach",
                        trace.Run.ClosestStep < last.Tick && mirror.Run.Steps == last.Tick &&
                        new[] { common, trace.Run.ClosestStep!.Value, last.Tick }.All(i =>
                            course[i].OffsetM > 0 && course[i].VelocityMps > 0 &&
                            Math.Abs(course[i].OffsetM + reflected[i].OffsetM) < .01 &&
                            Math.Abs(course[i].VelocityMps + reflected[i].VelocityMps) < .01));
                    Check("peak and final second use every step through the fixed endpoint",
                        stats.GetProperty("PeakM").GetDouble() == course.Max(p => Math.Abs(p.OffsetM)) &&
                        stats.GetProperty("LastSecondM").GetDouble() == Math.Abs(course[^1].OffsetM) - Math.Abs(course[^121].OffsetM));
                }
            }
            var sky = new AvoidCase(AvoidLayout.All.Single(l => l.Name == "Empty"), 15, Pilot.Zero, ViewMode.Full);
            var empty = AvoidFlight(root, temp.FullName, sky, null, null, null);
            var emptyPlot = JsonSerializer.SerializeToElement(AvoidPlot(sky, empty, null), Json);
            Check("empty flight has a route but no encounter, image or reference", empty.Run.ClosestStep == null &&
                emptyPlot.GetProperty("Path").GetArrayLength() == 1441 &&
                emptyPlot.GetProperty("Visible").ValueKind == JsonValueKind.Null &&
                emptyPlot.GetProperty("Comparison").ValueKind == JsonValueKind.Null);
            var early = sky with { Layout = new("early", 0, 15, 0, 0, 8), View = ViewMode.Blind };
            var contact = AvoidFlight(root, temp.FullName, early, null, null, null);
            var shortPlot = JsonSerializer.SerializeToElement(AvoidPlot(early, contact, null), Json);
            Check("blind contact before first delivery ends both curves", contact.Run is { End: OpenEnd.Contact, Steps: < 6 } &&
                shortPlot.GetProperty("Path").GetArrayLength() == contact.Run.Steps + 1 &&
                shortPlot.GetProperty("Route").GetProperty("Outward").ValueKind == JsonValueKind.Null &&
                shortPlot.GetProperty("Visible").ValueKind == JsonValueKind.Null);
            var trial = new AvoidCase(new("fixture", 5, 152, 0, 0, 11), 15, Pilot.Zero, ViewMode.Full);
            var first = AvoidFlight(root, temp.FullName, trial, null, null, null);
            var replay = AvoidFlight(root, temp.FullName, trial, first.Run, null, null);
            Check("independent replay includes partial last window and contact", replay.World.SequenceEqual(first.World)
                && first.Run.End == OpenEnd.Contact && first.Run.Steps % 6 != 0 &&
                first.Run.Windows == (first.Run.Steps + 5) / 6);
            var blind = AvoidFlight(root, temp.FullName, trial with { View = ViewMode.Blind }, null, null, null);
            Check("delayed exposure changes pulses without changing the zero pilot",
                CompareAvoid(first, blind) is { FirstPulse: 6, FirstAction: null, SameWorld: true } &&
                first.Inputs[0].Delivered == null && blind.Run.Seen == 0 && first.Run.Seen > 0);
            var timing = CrossingWindows(first);
            OnsetChecks(first, Check);
            Check("diagnostic starts with no exposure and clips the final action to contact",
                timing[0] is { Sample: null, Delivery: 0, Left.Status: "Waiting" } &&
                timing[1] is { Sample: 0, Delivery: 6, FirstStep: 7, Right.Status: "NoPrior" } &&
                timing[^1].LastStep == first.Run.Steps && timing[^1].LastStep < timing[^1].Delivery + 6 &&
                CrossingWindows(blind).Skip(1).All(w => w.Left.Status == "Black" && w.Offset == null));
            var file = Path.Combine(temp.FullName, trial.Name() + ".jsonl");
            var original = File.ReadAllLines(file);
            void Reject(string label, string[] rows)
            {
                File.WriteAllLines(file, rows);
                try { AvoidFlight(root, temp.FullName, trial, first.Run with { Hash = Hash(file) }, null, null); }
                catch (InvalidDataException e) when (e.Message.Contains("replay mismatch"))
                {
                    Check(label, true);
                    return;
                }
                throw new InvalidDataException("Accepted " + label);
            }
            var fake = original.ToArray();
            var sample = first.Inputs[0];
            sample.Captured.Left!.Gray[0] ^= 1;
            fake[1] = Encode(sample);
            Reject("rehashed modified pixel", fake);
            Reject("rehashed missing decision", original.Where((_, i) => i != 1).ToArray());
            Reject("rehashed duplicate time step", original.Take(3).Concat(original.Skip(2)).ToArray());
            RouteChecks(root, temp.FullName, Check);
            BearingChecks(root, temp.FullName, Check);
            TimingChecks(root, temp.FullName, Check);
            RateChecks(Check);
            AdaptiveChecks(root, Check);
            RateTrialChecks(root, temp.FullName, Check);
            SamplingChecks(root, temp.FullName, Check);
        }
        finally { temp.Delete(recursive: true); }
        return passed;
    }
}
