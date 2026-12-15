using FlightLab;
using System.Numerics;
using static FlightLab.Exploration;

static partial class ExplorationBatch
{
    public static int Checks(string root)
    {
        int count = 0;
        void Check(string test, bool ok)
        {
            if (!ok) throw new InvalidDataException($"AF-01 failed: {test}");
            count++;
            Console.WriteLine($"PASS AF-01 {test}");
        }

        using var flight = new Exploration(root, 15);
        var turn = new Controls(0, .125f, .25f, 0, false);
        var request = flight.Request()!.Value;
        Check("one pending observation, no speculative steps", flight.Request() == null && !flight.TryStep() &&
            !flight.Reply(request with { Session = Guid.NewGuid() }, turn) &&
            !flight.Reply(request with { Tick = 6 }, turn) && !flight.Reply(request with { Window = 1 }, turn));
        flight.Paused = true;
        Check("pause holds a single response", flight.Reply(request, turn) && !flight.Reply(request, default) &&
            !flight.TryStep() && flight.Tick == 0 && flight.Windows == 0);
        flight.Paused = false;
        flight.Reviewing = true;
        Check("review freezes the committed aircraft", !flight.TryStep() && flight.Request() == null &&
            flight.Plane.Input == default && flight.Tick == 0);
        flight.Reviewing = false;
        Check("six physical steps then wait for new action",
            Enumerable.Range(1, 6).All(k => flight.TryStep() && flight.Tick == k && flight.Plane.Input == turn) &&
            !flight.TryStep() && flight.Windows == 1);
        var next = flight.Request()!.Value;
        Check("stale response rejected, release at step seven", !flight.Reply(request, turn) &&
            flight.Reply(next, default) && flight.TryStep() && flight.Plane.Input == default && flight.Tick == 7);
        using var invalid = new Exploration(root, 15);
        try { invalid.Reply(invalid.Request()!.Value, turn with { Roll = float.NaN }); }
        catch (InvalidDataException) { }
        Check("invalid action stops before first step", invalid.End == OpenEnd.Fault && !invalid.TryStep() && invalid.Tick == 0);

        foreach (var reason in new[] { OpenEnd.Takeover, OpenEnd.Fault, OpenEnd.Exit })
        {
            using var stopped = new Exploration(root, -15);
            var pending = stopped.Request()!.Value;
            if (reason == OpenEnd.Takeover) stopped.Reply(pending, turn);
            stopped.Interrupt(reason);
            stopped.Interrupt(OpenEnd.Exit);
            Check($"{reason} cancels pending work and retains first event", stopped.End == reason &&
                !stopped.Reply(pending, turn) && !stopped.TryStep() && stopped.Request() == null &&
                stopped.Tick == 0 && stopped.Plane.Input == default);
        }

        using var contact = new Exploration(root, -15, horizon: 1);
        contact.Plane.Pos.Y = Flight.Wheel + .001f;
        contact.Plane.Vel.Y = -3;
        contact.Reply(contact.Request()!.Value, default);
        Check("contact precedes time limit", contact.TryStep() && contact.End == OpenEnd.Contact &&
            contact.Tick == 1 && !contact.TryStep());

        var left = Start(-15);
        var right = Start(15);
        var a = Schedule(-1).Actions;
        var b = Schedule(1).Actions;
        bool mirror = true;
        for (int k = 0; k < ShortSteps; k++)
        {
            left.Advance(a[k / WindowSteps]);
            right.Advance(b[k / WindowSteps]);
            mirror &= left.Pos == new Vector3(-right.Pos.X, right.Pos.Y, right.Pos.Z);
        }
        Check("mirrored trajectory and recorded turn edges", mirror &&
            b[99] == default && b[100] == turn && b[139] == (turn with { Roll = -.125f }) &&
            b[140] == default && b[399] == default && b[400] == a[100] && b[440] == default);

        string dir = Directory.CreateTempSubdirectory("flightlab-af01-").FullName;
        try
        {
            var batch = WriteBatch(root, dir);
            Verify(dir);
            Check("eight complete recordings replayed", batch.Runs.Length == 8);
            void Reject(string label, Batch changed, string expected)
            {
                File.WriteAllText(Path.Combine(dir, "summary.json"), Encode(changed));
                try { Verify(dir); }
                catch (InvalidDataException e) when (e.Message.Contains(expected))
                {
                    Check(label, true);
                    return;
                }
                throw new InvalidDataException($"AF-01 accepted {label}");
            }
            var first = batch.Runs[0];
            Batch Replace(Run run) => Manifest([run, .. batch.Runs[1..]]);
            Reject("missing repeat", Manifest(batch.Runs[..^1]), "plan");
            Reject("duplicate session", Replace(first with { Session = batch.Runs[1].Session }), "sessions");
            Reject("interruption reported as completion", Replace(first with { End = OpenEnd.Fault }), "Incomplete");
            Reject("missing segment", Replace(first with { Parts = first.Parts[..1] }), "Incomplete");
            Reject("wrong session", Replace(first with { Session = Guid.NewGuid() }), "invalid segment");

            string file = Path.Combine(dir, first.Trial.Folder(), Part(0));
            string[] lines = File.ReadAllLines(file);
            void Rewrite(string name, string[] edited, string error)
            {
                File.WriteAllLines(file, edited);
                // Recompute the local digest so the rejection must come from deterministic replay.
                Reject(name, Replace(first with { Parts = [Hash(file), first.Parts[1]] }), error);
            }
            Rewrite("missing step", [.. lines[..2], .. lines[3..]], "invalid state");
            Rewrite("duplicate window", [.. lines[..8], lines[1], .. lines[8..]], "invalid window");
            Rewrite("changed control source", [lines[0], lines[1].Replace("zero", "recorded"), .. lines[2..]], "invalid window");
            var state = System.Text.Json.JsonSerializer.Deserialize<OpenState>(lines[2], Json)!;
            string moved = Encode(state with { Position = state.Position + Vector3.UnitX });
            Rewrite("altered position", [.. lines[..2], moved, .. lines[3..]], "invalid state");
            Rewrite("extra trailing step", [.. lines, lines[^1]], "Extra");
            File.WriteAllLines(file, lines);
            string second = Path.Combine(dir, first.Trial.Folder(), Part(1));
            string[] secondLines = File.ReadAllLines(second);
            secondLines[0] = secondLines[0].Replace(first.Parts[0], new string('0', 64));
            File.WriteAllLines(second, secondLines);
            Reject("broken segment chain", Replace(first with { Parts = [Hash(file), Hash(second)] }), "invalid segment");

            string openDir = Directory.CreateDirectory(Path.Combine(dir, "observe")).FullName;
            var open = WriteObservation(root, openDir, f =>
            {
                if (f.Tick > 15000) throw new InvalidDataException("Missed AF-01 boundary");
            });
            VerifyObservation(openDir);
            Check("continuous flight reaches boundary across four segments",
                open.Steps > ShortSteps && open.Parts.Length == 4 && open.End == OpenEnd.Boundary);
            string stopDir = Directory.CreateDirectory(Path.Combine(dir, "early")).FullName;
            var exit = WriteObservation(root, stopDir, f =>
            {
                if (f.Tick == SegmentSteps + 1) f.Interrupt(OpenEnd.Exit);
            });
            VerifyObservation(stopDir);
            Check("operator exit on first step of new segment", exit.End == OpenEnd.Exit &&
                exit.Steps == SegmentSteps + 1 && exit.Windows == SegmentSteps / WindowSteps + 1);
        }
        finally { Directory.Delete(dir, true); }
        return count;
    }
}
