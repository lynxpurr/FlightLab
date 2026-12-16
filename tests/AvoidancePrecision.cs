using FlightLab;
using System.Diagnostics;
using System.Text.Json;

static partial class ExplorationBatch
{
    readonly record struct PrecisionKey(string Flight, int Window, decimal OffsetPx, decimal VerticalPx);
    static PrecisionKey KeyOf(BoundWindow w) => new(w.Flight, w.Window, w.OffsetPx, w.VerticalPx);

    sealed record PrecisionPass(string SummaryHash, int Resolution, int EyeFrames, long BoxesTested,
        int MissingEyes, int UnsupportedEyes, BoundWindow[] Windows);

    static Dictionary<PrecisionKey, BoundWindow> PairPrecision(string hash, PrecisionPass pass,
        Dictionary<PrecisionKey, BoundWindow>? previous)
    {
        if (pass.SummaryHash != hash || previous != null && previous.Count != pass.Windows.Length)
            throw new InvalidDataException("AF-04 precision archive or count mismatch");
        var index = new Dictionary<PrecisionKey, BoundWindow>();
        foreach (var row in pass.Windows)
        {
            var key = KeyOf(row);
            if (!index.TryAdd(key, row)) throw new InvalidDataException($"AF-04 duplicate {key}");
            if (previous == null) continue;
            if (!previous.TryGetValue(key, out var coarse) || coarse.Driver != row.Driver ||
                coarse.Conflict != row.Conflict || !Nested(coarse.Shift, row.Shift) ||
                coarse.Above != null && coarse.Above != row.Above)
                throw new InvalidDataException($"AF-04 inconsistent refinement {key} at 1/{pass.Resolution}");
        }
        return index;
    }

    static object[] PrecisionGroups(BoundWindow[] rows, Dictionary<PrecisionKey, BoundWindow> baseline) =>
        rows.GroupBy(r => new { r.Driver, r.Window, r.Conflict }).Select(g =>
        {
            var valid = g.Where(r => r.Shift.HasValue).ToArray();
            var widths = valid.Select(r => r.Shift?.High - r.Shift?.Low).ToArray();
            var uncertain = valid.Where(r => baseline[KeyOf(r)].Above == null).ToArray();
            return new
            {
                g.Key.Driver, g.Key.Window, g.Key.Conflict, Samples = g.Count(),
                MeanWidthPx = widths.Average(), MaxWidthPx = widths.Max(),
                Above = valid.Count(r => r.Above == true), AtOrBelow = valid.Count(r => r.Above == false),
                Undecided = valid.Count(r => r.Above == null), Unavailable = g.Count() - valid.Length,
                FromUndecided = new
                {
                    Above = uncertain.Count(r => r.Above == true),
                    AtOrBelow = uncertain.Count(r => r.Above == false),
                    Still = uncertain.Count(r => r.Above == null)
                }
            };
        }).ToArray();

    static PrecisionPass MeasurePrecision(string hash, VerticalSample[] grid, int resolution,
        EyeBounds[][] measured, out TimeSpan elapsed)
    {
        // Warm up on the same first history. No cache, no projection checks,
        // propagation, serialization or grouping inside the search timer.
        foreach (var frame in grid[0].History.Frames) EstimateEyes(frame.Image, resolution, out _);
        long boxes = 0;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < grid.Length; i++)
        {
            var frames = grid[i].History.Frames;
            for (int j = 0; j < frames.Length; j++)
            {
                measured[i][j] = EstimateEyes(frames[j].Image, resolution, out int count);
                boxes += count;
            }
        }
        elapsed = watch.Elapsed;

        int missing = 0, unsupported = 0;
        void Check(EyeImage? eye, SmallDiscBounds.Range? range)
        {
            if (eye == null) missing++;
            else if (range == null)
            {
                if (SmallDiscBounds.Supports(eye))
                    throw new InvalidDataException($"AF-04 lost a rendered solution at 1/{resolution}");
                unsupported++;
            }
        }
        var windows = new List<BoundWindow>();
        for (int i = 0; i < grid.Length; i++)
        {
            var (history, rows) = grid[i];
            for (int j = 0; j < history.Frames.Length; j++)
            {
                var image = history.Frames[j].Image;
                Check(image.Left, measured[i][j].Left);
                Check(image.Right, measured[i][j].Right);
            }
            windows.AddRange(BoundWindows(rows, history, measured[i]));
        }
        return new(hash, resolution, measured.Sum(s => 2 * s.Length), boxes, missing, unsupported, windows.ToArray());
    }

    static void DiagnosePrecision(string root, string summaryHash, string format,
        Dictionary<AvoidCase, AvoidTrace> traces, Dictionary<AvoidCase, SamplingWindow[]> flights, TimeSpan replay)
    {
        var offsets = PhaseOffsets.Where(x => x < .5m).ToArray();
        var grid = VerticalGrid(offsets, traces, flights).ToArray();
        int controls = grid.Where(s => s.History.VerticalPx == 0).Sum(s => s.Rows.Length);
        if (grid.Length != 2048 || controls != 4352 || grid.Any(s => s.History.Frames.Length != 32 ||
            s.Rows.Length != 17 || !s.Rows.Select(w => w.Window).SequenceEqual(Enumerable.Range(16, 17))))
            throw new InvalidDataException("AF-04 incomplete precision grid");

        var results = new List<object>();
        var times = new List<object>();
        EyeBounds[][]? previous = null;
        Dictionary<PrecisionKey, BoundWindow>? baseline = null, prior = null;
        foreach (int n in new[] { SmallDiscBounds.Resolution, 256, 512 })
        {
            var measured = grid.Select(s => new EyeBounds[s.History.Frames.Length]).ToArray();
            var pass = MeasurePrecision(summaryHash, grid, n, measured, out var elapsed);
            if (previous != null)
                for (int i = 0; i < grid.Length; i++)
                for (int j = 0; j < measured[i].Length; j++)
                    if (!previous[i][j].Contains(measured[i][j]))
                        throw new InvalidDataException($"AF-04 widened eye or stereo interval {i} {j} at 1/{n}");
            previous = measured;
            prior = PairPrecision(summaryHash, pass, prior);
            baseline ??= prior;
            results.Add(new
            {
                pass.Resolution, pass.EyeFrames, pass.BoxesTested, pass.MissingEyes, pass.UnsupportedEyes,
                pass.Windows, Groups = PrecisionGroups(pass.Windows, baseline)
            });
            times.Add(new { Resolution = n, SearchSeconds = elapsed.TotalSeconds });
            Console.WriteLine($"AF-04 1/{n}: {pass.EyeFrames} eyes, {pass.BoxesTested} boxes, {elapsed.TotalSeconds:F3} s");
        }

        var dir = Directory.CreateDirectory(Path.Combine(root, "reports", "flybrain",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-af04-precision-{Guid.NewGuid():N}"));
        void Save(string name, object data)
        {
            string path = Path.Combine(dir.FullName, name + ".json");
            using var stream = File.Open(path, FileMode.CreateNew);
            JsonSerializer.Serialize(stream, data, Json);
            Console.WriteLine($"AF-04 {name}: {path}");
        }
        Save("precision", new
        {
            Format = format, SummaryHash = summaryHash, DriftLimit, OffsetsPx = offsets,
            Controls = controls, ZeroEyeChecks = 2 * 32 * flights.Count, Levels = results
        });
        var search = Stopwatch.StartNew();
        var checks = CheckAmbiguity(grid, previous!, prior!).ToArray();
        search.Stop();
        int reproduced = checks.Count(c => c.Result.Low != null);
        int crosses = checks.Count(c => c.Result.Crosses);
        Save("ambiguity", new
        {
            Format = format, SummaryHash = summaryHash, DriftLimit, Resolution = 512,
            Reproduced = reproduced, Crosses = crosses, Unresolved = checks.Length - crosses, Checks = checks
        });
        Console.WriteLine($"AF-04 stereo: {reproduced}/{checks.Length} reconstructed, {crosses} across threshold");
        Save("elapsed", new
        {
            SummaryHash = summaryHash, Runtime = Environment.Version.ToString(), Threads = 1, Cache = false,
            ReplaySeconds = replay.TotalSeconds, WarmupEyesPerLevel = 64, Levels = times,
            ReconstructionSeconds = search.Elapsed.TotalSeconds
        });
        Console.WriteLine($"PASS AF-04 {format} {controls} controls, {baseline!.Count} paired windows per resolution");
    }
}
