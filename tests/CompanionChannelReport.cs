using FlightLab;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class CompanionBatch
{
    sealed record ChannelDifference(int? Delivered, int? Signal, int? Pulse, int? Readout, int? Raw,
        int? AppliedSample, int? FirstApplied, int ChangedWindows);
    sealed record ChannelPair(Channel Left, Channel Right, ChannelDifference A, ChannelDifference B,
        int CommonFrames, int? FirstFrame);
    sealed record ChannelRun(string Key, Channel Arm, TerminalGeometry Terminal, ChannelPair AgainstFull);
    sealed record ChannelBlock(string Reference, PilotType Pilot, Trial Seats, int DelayWindows,
        ChannelRun[] Runs, ChannelPair BearingVsAngles, ChannelPair AnglesVsWithdrawal);

    static ChannelPair ChannelDelta(string key, Channel left, Trace x, Channel right, Trace y)
    {
        ChannelDifference SeatDelta(Seat seat)
        {
            int? marker = null, signal = null, pulse = null, readout = null, raw = null, applied = null;
            int changed = 0;
            foreach (var (a, b) in x.Log(seat).Zip(y.Log(seat)))
            {
                int t = a.Request.Tick;
                if (a.Request.Sense.Other != b.Request.Sense.Other) marker ??= t;
                if (!a.Signal.SequenceEqual(b.Signal)) signal ??= t;
                if (!a.Pulses.SequenceEqual(b.Pulses)) pulse ??= t;
                if (a.Lateral != b.Lateral) readout ??= t;
                if (a.Raw != b.Raw) raw ??= t;
                if (a.Applied != b.Applied) { applied ??= t; changed++; }
            }
            return new(marker, signal, pulse, readout, raw, applied, applied + 1, changed);
        }
        var a = SeatDelta(Seat.A);
        var b = SeatDelta(Seat.B);
        int common = Math.Min(x.Frames.Count, y.Frames.Count);
        int? first = null;
        for (int i = 0; i < common; i++)
            if (x.Frames[i] != y.Frames[i]) { first = i; break; }
        if (first != new[] { a.FirstApplied, b.FirstApplied }.Min() || first == null && x.Frames.Count != y.Frames.Count)
            throw new InvalidDataException($"MA-04 inconsistent first frame {key} {left}/{right} at {first}");
        bool invariant = (left, right) is (Channel.Full, Channel.Elevation) or
            (Channel.Bearing, Channel.Angles) or (Channel.Angles, Channel.Withdrawn);
        if (invariant && (first != null || a.Readout != null || b.Readout != null))
            throw new InvalidDataException($"MA-04 unexpected channel response {key} {left}/{right}: {a} {b} frame {first}");
        return new(left, right, a, b, common, first);
    }

    sealed class ChannelJournal : IDisposable
    {
        const string Journal = "samples.jsonl.gz";
        readonly string folder;
        readonly bool verify;
        readonly FileStream file;
        public int Count { get; private set; }

        public ChannelJournal(string root, string name, string? previous)
        {
            folder = ReportDirectory(root, name, previous);
            verify = previous != null;
            var path = Path.Combine(folder, Journal);
            file = verify ? File.OpenRead(path) : File.Open(path, FileMode.CreateNew);
        }

        public void Dispose() => file.Dispose();

        // One gzip member per completed flight bounds memory on both generation
        // and byte verification. The original projection is observer-only.
        public int Record(string key, SearchCase basis, Trace run, bool recovery = false, string? expectedHash = null)
        {
            var scene = basis.Scene();
            object[] Samples(Seat seat) => run.Log(seat).Select(d =>
            {
                var frame = run.Frames[d.Request.Tick];
                var raw = scene.Observe(seat, frame.At(seat), frame.At(PairClock.Peer(seat)));
                return new
                {
                    d.Request.Tick, Original = raw.Other, Delivered = d.Request.Sense.Other, d.Request.Sense.Own,
                    d.Signal, d.Pulses, d.Lateral, d.Raw, d.Applied
                };
            }).ToArray();
            static float Heading(PairFrame f)
            {
                float diff = Math.Abs(TwinObservation.Heading(f.A) - TwinObservation.Heading(f.B));
                return Math.Min(diff, 360 - diff);
            }
            var row = new
            {
                Key = key, A = Samples(Seat.A), B = Samples(Seat.B),
                Distance = run.Frames.Select(f => Vector3.Distance(f.A.Position, f.B.Position)),
                Heading = run.Frames.Select(Heading)
            };
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            {
                if (expectedHash != null &&
                    Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(row, Json))) != expectedHash)
                    throw new InvalidDataException($"MA-04 recovery reference drift {key}");
                if (recovery)
                {
                    // Observer-only coordinates and headings for independent geometry reconstruction.
                    var geometry = run.Frames.Select(f => new float[]
                    {
                        f.A.Position.X, f.A.Position.Y, f.A.Position.Z, TwinObservation.Heading(f.A),
                        f.B.Position.X, f.B.Position.Y, f.B.Position.Z, TwinObservation.Heading(f.B)
                    });
                    JsonSerializer.Serialize(gzip, new { Sample = row, Geometry = geometry }, Json);
                }
                else JsonSerializer.Serialize(gzip, row, Json);
                gzip.WriteByte(10);
            }
            var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            if (verify)
            {
                var expected = new byte[bytes.Length];
                file.ReadExactly(expected);
                if (!bytes.SequenceEqual(expected)) throw new InvalidDataException($"MA-04 changed channel samples {key}");
            }
            else file.Write(bytes);
            Count++;
            return bytes.Length;
        }

        public string Finish(Dictionary<string, object> files)
        {
            if (verify && file.ReadByte() != -1) throw new InvalidDataException("MA-04 trailing channel samples");
            return WriteReports(folder, verify, files, Journal);
        }
    }

    static Trace FlyChannel(string root, SearchCase basis, LandmarkFit fit, Trial seats, int delay, Channel arm,
        int? duration = null)
    {
        var scene = basis.Scene();
        var direct = basis.Pilot == PilotType.Direct ? fit : null;
        TurnRule Rule(Seat seat) => new(TurnMode.Opposite, SelectedWindows, true, true,
            Enabled(seats, seat) ? arm : Channel.Full, delay - SelectedWindows, duration);
        var a = Rule(Seat.A);
        var b = Rule(Seat.B);
        var pair = FlySearch(root, scene, basis.For(Seat.A), basis.For(Seat.B), direct, basis.Layout.Mirror, a, b);
        VerifySearch(scene, pair, basis.For(Seat.A), basis.For(Seat.B), direct, a, b);
        return pair.Run;
    }

    sealed class ChannelReport(string root, string? verify) : IDisposable
    {
        readonly ChannelJournal journal = new(root, "turns-channels", verify);
        readonly List<ChannelBlock> blocks = [];
        public void Dispose() => journal.Dispose();
        public void Record(string key, SearchCase basis, Trace run) => journal.Record(key, basis, run);

        public void Compare(string root, LandmarkFit fit, LateControl control, SearchPilots full,
            SearchPilots withdrawn, LateTrial trial)
        {
            var basis = control.Basis;
            var p = trial.Probe;
            var seats = p.Contrast.Mask;
            int delay = p.DelayWindows;
            string key = p.Contrast.Key;
            Record(key, basis, withdrawn.Run);
            var runs = new List<ChannelRun>();
            Trace Fly(Channel arm)
            {
                var run = FlyChannel(root, basis, fit, seats, delay, arm);
                string name = $"{key}-{arm}";
                if (TurnPrefix(run.A, default).Returned * WindowSteps != control.A.Returned ||
                    TurnPrefix(run.B, default).Returned * WindowSteps != control.B.Returned)
                    throw new InvalidDataException($"MA-04 changed return prefix {name}");
                var delta = ChannelDelta(name, Channel.Full, full.Run, arm, run);
                Record(name, basis, run);
                runs.Add(new(name, arm, Terminal(name, run, trial.Full.From), delta));
                return run;
            }
            var bearing = Fly(Channel.Bearing);
            Fly(Channel.Elevation);
            var angles = Fly(Channel.Angles);
            blocks.Add(new(control.Key, basis.Pilot, seats, delay, runs.ToArray(),
                ChannelDelta(key, Channel.Bearing, bearing, Channel.Angles, angles),
                ChannelDelta(key, Channel.Angles, angles, Channel.Withdrawn, withdrawn.Run)));
            if (blocks.Count % 36 == 0) Console.WriteLine($"MA-04 channels {journal.Count} flights, {blocks.Count} matched blocks");
        }

        public void Finish(List<LateControl> controls, List<LateTrial> trials, int[] offsets)
        {
            int count = journal.Count;
            var runs = blocks.SelectMany(b => b.Runs.Select(r => new { b.Pilot, b.DelayWindows, b.Seats, r.Arm,
                r.Terminal, r.AgainstFull })).ToArray();
            if (count != 1036 || controls.Count != 28 || trials.Count != 252 || runs.Length != 756)
                throw new InvalidDataException("MA-04 incomplete channel matrix");
            var ends = controls.Select(c => c.Flight.End).Concat(trials.Select(t => t.Withdrawn.End))
                .Concat(runs.Select(r => r.Terminal.End)).CountBy(x => x).ToDictionary();
            int steps = controls.Sum(c => c.Flight.Steps) + trials.Sum(t => t.Withdrawn.EndTick) +
                runs.Sum(r => r.Terminal.EndTick);
            var groups = runs.GroupBy(r => new { r.Pilot, r.DelayWindows, r.Seats, r.Arm }).Select(g => new
            {
                g.Key, Flights = g.Count(), Terminal = g.Count(r => r.Terminal.MeetsLimit),
                Signal = g.Count(r => r.AgainstFull.A.Signal != null || r.AgainstFull.B.Signal != null),
                Pulse = g.Count(r => r.AgainstFull.A.Pulse != null || r.AgainstFull.B.Pulse != null),
                Changed = g.Count(r => r.AgainstFull.FirstFrame != null)
            }).ToArray();
            string folder = journal.Finish(new()
            {
                ["controls.json"] = controls, ["trials.json"] = trials, ["channels.json"] = blocks,
                ["summary.json"] = new
                {
                    Format = "FLY-004/ma-04-turns-channels-v1", FrozenCandidate, FrozenPlan,
                    Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows, TogetherSteps,
                    Offsets = offsets, Controls = controls.Count, Withdrawn = trials.Count, Channels = runs.Length,
                    Flights = count, Steps = steps, Ends = ends, Groups = groups
                }
            });
            Console.WriteLine($"PASS MA-04 channels {count} flights with replay, {steps} steps: {folder}");
        }
    }
}
