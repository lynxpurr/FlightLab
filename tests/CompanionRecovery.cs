using FlightLab;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ExplorationBatch;
using static FlightLab.Exploration;

static partial class CompanionBatch
{
    const int GapWindows = 20;
    // SHA-256 of the 84 upper-case, hex line digests in the original gaps order.
    const string RecoveryReferences = "E553DB15A14E6AACE787B0BDCAF336C943C9266A064F455FB204F40D39348BB1";
    sealed record RecoverySource(string Format, string FrozenCandidate, string FrozenPlan,
        Solver Engine, int Hz, int WindowSteps, int ShortSteps, int SelectedWindows, int TogetherSteps,
        int[] Delays, string GapHash, Dictionary<string, string> References, int Flights, JsonElement Ends,
        int Rows, JsonElement[] Pairs, JsonElement[] Groups);
    sealed record RecoveryEntry(string Key, int Bytes, OpenEnd End, int Steps);
    sealed record RecoveryScore(string Key, int RestoreA, int RestoreB, int? FirstStart, int? FirstConfirmed,
        bool Pass, int Endpoints, int Near, int Far, int Angle, int? PeakTick, double? Margin);
    sealed record RecoveryChange(int? A, int? B, int? FirstFrame);
    sealed record RecoveryPair(string Layout, PilotType Pilot, int Delay, RecoveryMode Mode,
        RecoveryScore Full, RecoveryScore Gap, RecoveryChange AgainstFull,
        RecoveryChange FullVsOriginal, RecoveryChange GapVsOriginal, string Status,
        double? DeltaMargin, double? VersusOriginal);

    static RecoveryScore RecoveryOutcome(string key, Trace run, int delay)
    {
        int Restore(Seat seat) => TurnPrefix(run.Log(seat), default).Returned is int r
            ? (r + delay + GapWindows) * WindowSteps : throw new InvalidDataException($"MA-04 missing return {key}");
        int a = Restore(Seat.A), b = Restore(Seat.B);
        int from = Math.Max(a, b) - GapWindows * WindowSteps;
        var end = run.Frames[^1].End!.Value;
        var first = Maintain(run.Frames, from, end);
        var terminal = Terminal(key, run, from);
        int count = 0, near = 0, far = 0, angle = 0, tick = 0;
        float peak = -1;
        foreach (var f in run.Frames.Skip(ShortSteps - TogetherSteps))
        {
            count++;
            float d = Vector3.Distance(f.A.Position, f.B.Position);
            if (d > peak) (peak, tick) = (d, f.Tick);
            if (d < NearM) near++;
            if (d > FarM) far++;
            float h = Math.Abs(TwinObservation.Heading(f.A) - TwinObservation.Heading(f.B));
            if (Math.Min(h, 360 - h) > HeadingDegrees) angle++;
        }
        bool complete = count == TogetherSteps + 1;
        if (terminal.MeetsLimit != (complete && end == OpenEnd.Complete && near + far + angle == 0))
            throw new InvalidDataException($"MA-04 recovery terminal disagreement {key}");
        return new(key, a, b, first.Start, first.Confirmed, terminal.MeetsLimit, count, near, far, angle,
            complete ? tick : null, complete ? (double)FarM - peak : null);
    }

    static RecoveryChange RecoveryDifference(string key, Trace original, Trace changed, int earliest)
    {
        if (ReferenceEquals(original, changed)) return new(null, null, null);
        var diff = ChannelDelta(key, Channel.Full, original, Channel.Full, changed);
        if (diff.FirstFrame <= earliest)
            throw new InvalidDataException($"MA-04 changed physics prefix {key}");
        foreach (var seat in new[] { Seat.A, Seat.B })
        foreach (var (a, b) in original.Log(seat).Zip(changed.Log(seat)))
        {
            if (a.Request.Tick >= earliest) break;
            if (a.Request.Sense != b.Request.Sense || a.History != b.History || !a.Signal.SequenceEqual(b.Signal) ||
                !a.Pulses.SequenceEqual(b.Pulses) || a.Lateral != b.Lateral || a.Raw != b.Raw || a.Applied != b.Applied)
                throw new InvalidDataException($"MA-04 changed sample prefix {key}");
        }
        return new(diff.A.AppliedSample, diff.B.AppliedSample, diff.FirstFrame);
    }

    static Trace FlyRecovery(string root, SearchCase c, LandmarkFit fit, int delay, bool gap,
        RecoveryMode mode, bool swap, SwitchAt at = SwitchAt.Restore)
    {
        var scene = c.Scene();
        var direct = c.Pilot == PilotType.Direct ? fit : null;
        var rule = new TurnRule(TurnMode.Opposite, SelectedWindows, true, true,
            gap ? Channel.Bearing : Channel.Full, delay - SelectedWindows, GapWindows,
            at == SwitchAt.Restore ? mode : null, swap ? fit : null, at);
        var pair = FlySearch(root, scene, c.For(Seat.A), c.For(Seat.B), direct, c.Layout.Mirror, rule, rule);
        VerifySearch(scene, pair, c.For(Seat.A), c.For(Seat.B), direct, rule, rule);
        return pair.Run;
    }

    static IEnumerable<RecoveryMode> RecoveryModes(SearchCase c) =>
        Enum.GetValues<RecoveryMode>().OrderBy(m => m != Original(c));

    static RecoveryMode Original(SearchCase c) =>
        c.Pilot == PilotType.Teacher ? RecoveryMode.Continuous : RecoveryMode.Both;

    static string RecoveryStatus(RecoveryScore full, RecoveryScore gap) =>
        full.Pass ? gap.Pass ? "Kept" : "Lost" : gap.Pass ? "Gained" : "Neither";

    public static void Recovery(string root, string source, string audit, string? verify)
    {
        var fit = BaselineForPair(root, Path.GetFullPath(source), null).Readout;
        var old = JsonSerializer.Deserialize<RecoverySource>(File.ReadAllBytes(audit), Json);
        if (old == null || old.Format != "FLY-004/ma-04-recovery-audit-v1" ||
            old.Engine != Solver.Native || old.Hz != 120 || old.WindowSteps != WindowSteps ||
            old.ShortSteps != ShortSteps || old.SelectedWindows != SelectedWindows || old.TogetherSteps != TogetherSteps ||
            !old.Delays.SequenceEqual(new[] { 190, 390 }) || old.Flights != 84 || old.Rows != 112 ||
            old.Pairs.Length != 56 || old.Groups.Length != 4 ||
            old.FrozenCandidate != FrozenCandidate || old.FrozenPlan != FrozenPlan || old.References.Count != 84 ||
            Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(old.References.Values)))) != RecoveryReferences)
            throw new InvalidDataException("MA-04 expected the 84 original recovery references");

        using var journal = new ChannelJournal(root, "turns-recovery", verify);
        var entries = new List<RecoveryEntry>();
        var comparisons = new List<RecoveryPair>();
        var originals = new Dictionary<string, Trace>();
        int[] delays = [190, 390];
        var cases = MainTurns().ToArray();
        static string Reference(SearchCase c, int delay, bool gap) =>
            ReleaseKey(c, Trial.Both, Trial.Both) + (gap ? $"-Mask-Both-{delay}-Bearing-Gap-{GapWindows}" : "");

        // Neither the journal nor the paired outcome is an input to FlySearch.
        (string Key, Trace Run) Fly(SearchCase c, int delay, bool gap, RecoveryMode mode)
        {
            string key = Reference(c, delay, gap);
            bool original = mode == Original(c);
            if (!original) key += $"-Recovery-{delay}-{mode}";
            var run = FlyRecovery(root, c, fit, delay, gap, mode, swap: false);
            int size = journal.Record(key, c, run, true, original ? old.References[key] : null);
            var last = run.Frames[^1];
            entries.Add(new(key, size, last.End!.Value, last.Tick));
            if (original) originals.Add(key, run);
            return (key, run);
        }

        // Finish the entire gate before starting any non-original condition.
        foreach (var c in cases)
        {
            Fly(c, delays[0], false, Original(c));
            foreach (int delay in delays) Fly(c, delay, true, Original(c));
        }
        if (journal.Count != 84 || !originals.Keys.SequenceEqual(old.References.Keys))
            throw new InvalidDataException("MA-04 recovery references incomplete");
        Console.WriteLine("PASS MA-04 recovery: 84 original journals matched");

        foreach (var c in cases)
        foreach (int delay in delays)
        {
            string x = Reference(c, delay, false), y = Reference(c, delay, true);
            double? baseline = null;
            foreach (var mode in RecoveryModes(c))
            {
                bool same = mode == Original(c);
                var (fullKey, full) = same ? (x, originals[x]) : Fly(c, delay, false, mode);
                var (gapKey, gap) = same ? (y, originals[y]) : Fly(c, delay, true, mode);
                var a = RecoveryOutcome(fullKey, full, delay);
                var b = RecoveryOutcome(gapKey, gap, delay);
                if (a.RestoreA != b.RestoreA || a.RestoreB != b.RestoreB)
                    throw new InvalidDataException($"MA-04 recovery clock drift {gapKey}");
                int restore = Math.Min(a.RestoreA, a.RestoreB);
                double? change = b.Margin - a.Margin;
                if (same) baseline = change;
                string status = RecoveryStatus(a, b);
                comparisons.Add(new(c.Layout.Name, c.Pilot, delay, mode, a, b,
                    RecoveryDifference(gapKey, full, gap, restore - GapWindows * WindowSteps),
                    RecoveryDifference(fullKey, originals[x], full, restore),
                    RecoveryDifference(gapKey, originals[y], gap, restore),
                    status, change, change - baseline));
            }
            if (comparisons.Count % 56 == 0)
                Console.WriteLine($"MA-04 recovery {journal.Count} flights, {comparisons.Count} pairs");
        }

        if (journal.Count != 420 || entries.Select(e => e.Key).Distinct().Count() != 420 || comparisons.Count != 224)
            throw new InvalidDataException("MA-04 incomplete recovery matrix");
        var groups = comparisons.GroupBy(p => new { p.Pilot, p.Delay, p.Mode }).Select(g => new
        {
            g.Key.Pilot, g.Key.Delay, g.Key.Mode, Kept = g.Count(p => p.Status == "Kept"),
            Lost = g.Count(p => p.Status == "Lost"), Gained = g.Count(p => p.Status == "Gained"),
            Neither = g.Count(p => p.Status == "Neither"), MissingMargin = g.Count(p => p.DeltaMargin == null)
        }).ToArray();
        int steps = entries.Sum(e => e.Steps);
        string path = journal.Finish(new()
        {
            ["pairs.json"] = comparisons,
            ["summary.json"] = new
            {
                Format = "FLY-004/ma-04-turns-recovery-v1", FrozenCandidate, FrozenPlan, RecoveryReferences,
                Engine = Solver.Native, Hz = 120, WindowSteps, ShortSteps, SelectedWindows, TogetherSteps,
                GapWindows, Delays = delays, References = originals.Count, Flights = entries.Count,
                Steps = steps, Ends = entries.CountBy(e => e.End).ToDictionary(), Entries = entries, Groups = groups,
                Pairs = comparisons.Count, Rows = comparisons.Count * 2
            }
        });
        Console.WriteLine($"PASS MA-04 recovery {entries.Count} flights with replay, {steps} steps: {path}");
    }
}
