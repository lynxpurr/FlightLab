using FlightLab;
using System.Security.Cryptography;
using System.Text.Json;

static partial class CoastProtocolBatch
{
    const string SignalHash = "4B7EF584343A762B0FF258017AD0BE6F4BC5FA2BB3586745B6DE6CFEAB219FA9";
    sealed record SignalPlan(Reserve Fresh, string[] Engines, string[] Cases, string[] Policies, int Variants,
        int Episodes, Dictionary<string, string> Dependencies, string Teacher, string Evaluation,
        string Graphs, string DirectFit, string Format, string Parent, Dictionary<string, int> LockedSeeds,
        int PhaseSeed, int Steps, Dictionary<string, int[]> Splits, string Diagnostic, string[] Comparisons,
        string[] Measures, double[] Ridge, string Selection, string Draw, string[] Primary, string Reference,
        int MinPass, int MinPerCase, int MaxContact, string Pairing, string Failure);

    static SignalPlan ReadSignalPlan(string root)
    {
        var path = Path.Combine(root, "docs", "flybrain-coast-signals-v1.json");
        if (Hash(path) != SignalHash) throw new InvalidDataException("Changed CT-09 registration");
        var spec = JsonSerializer.Deserialize<SignalPlan>(File.ReadAllText(path), Json)!;
        foreach (var (file, digest) in spec.Dependencies)
            if (Hash(Path.Combine(root, file)) != digest) throw new InvalidDataException("CT-09 dependency " + file);
        var training = ReadPlan(root);
        var controls = ReadControlPlan(root);
        if (spec.PhaseSeed != training.PhaseSeed || spec.Steps != training.NeuralSteps ||
            !spec.Ridge.SequenceEqual(training.Ridge) || spec.MinPass != training.MinPass ||
            spec.MinPerCase != training.MinPerCase || spec.MaxContact != training.MaxContact ||
            !spec.Engines.SequenceEqual(training.Engines) || !spec.Cases.SequenceEqual(training.BlindCases) ||
            spec.Policies.Distinct().Count() != 11 || spec.Variants != 4 || spec.Episodes != 440 ||
            spec.Evaluation != controls.OriginalEvaluation)
            throw new InvalidDataException("CT-10 matrix");
        foreach (var old in new[] { training.Blind, controls.Fresh })
            if (!Separate(spec.Fresh, old)) throw new InvalidDataException("Overlapping reservations");
        return spec;
    }

    static bool Separate(Reserve a, Reserve b) =>
        !a.A.Intersect(b.A).Any() && !a.B.Intersect(b.B).Any() && !a.C.Intersect(b.C).Any() &&
        !a.Offset.Intersect(b.Offset).Any() && Math.Abs(a.Seed - b.Seed) >= 4 &&
        a.Shift.All(x => b.Shift.All(y => x[1] < y[0] || y[1] < x[0]));

    static SealedLayouts SignalDraw(Reserve fresh)
    {
        static int[] Pick(int[] values)
        {
            var copy = values.ToArray();
            RandomNumberGenerator.Shuffle(copy.AsSpan());
            return copy[..2];
        }
        var a = Pick(fresh.A);
        var b = Pick(fresh.B);
        var c = Pick(fresh.C);
        var offset = Pick(fresh.Offset);
        var layouts = fresh.Shift.Select((bounds, i) => new Layout(a[i], b[i], c[i], offset[i],
            RandomNumberGenerator.GetInt32(bounds[0], bounds[1] + 1), fresh.Seed + 2*i)).ToArray();
        return new(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), layouts);
    }

    static void CheckSignalGeometry(string root, SignalPlan spec, SealedLayouts draw)
    {
        var training = ReadPlan(root) with { Blind = spec.Fresh };
        CheckReserve(training, draw);
        if (Courses(root, "fresh", draw.Layouts, spec.Cases, Solver.Native, "R").Count() != 20)
            throw new InvalidDataException("Missing CT-10 preflight");
    }

    public static void ReserveSignals(string root, string folder)
    {
        var spec = ReadSignalPlan(root);
        var path = Path.GetFullPath(folder);
        var relative = Path.GetRelativePath(root, path);
        if (Directory.Exists(path) || (!Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new IOException("Use a new external CT-10 directory");
        Directory.CreateDirectory(path);
        var file = Path.Combine(path, "private.json");
        using (var output = File.Open(file, FileMode.CreateNew))
            JsonSerializer.Serialize(output, SignalDraw(spec.Fresh), Json);
        var digest = Hash(file);
        try
        {
            CheckSignalGeometry(root, spec, JsonSerializer.Deserialize<SealedLayouts>(File.ReadAllText(file), Json)!);
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException("CT-10 preflight failed, retain reservation and stop");
        }
        if (Hash(file) != digest) throw new IOException("Changed CT-10 reservation");
        using (var output = File.Open(Path.Combine(path, "commitment.txt"), FileMode.CreateNew))
            output.Write(System.Text.Encoding.ASCII.GetBytes(digest));
        Console.WriteLine("CT-10 preflight 20/20, commitment " + digest);
    }

    static void SignalWorker(string root, string script, params string[] arguments)
    {
        var python = Environment.GetEnvironmentVariable("FLIGHTLAB_BRAIN_PYTHON")
            ?? throw new InvalidOperationException("Set FLIGHTLAB_BRAIN_PYTHON");
        var start = new System.Diagnostics.ProcessStartInfo(python)
        {
            UseShellExecute = false, WorkingDirectory = root,
            ArgumentList = { "-I", "-B", "-u", Path.Combine(root, "flybrain", script) }
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        start.Environment["OPENBLAS_NUM_THREADS"] = "1";
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Cannot start " + script);
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidDataException(script + " failed");
    }

    public static void CollectSignals(string root, string original, string graphs, string commitment, string output, int jobs)
    {
        var spec = ReadSignalPlan(root);
        if (jobs is < 1 or > 8 || Directory.Exists(output)) throw new ArgumentException("Expected new output and 1..8 jobs");
        string seal = Commitment(commitment);
        if (Hash(Path.Combine(graphs, "summary.json")) != spec.Graphs ||
            Hash(Path.Combine(original, "teacher", "teacher.json")) != spec.Teacher ||
            Hash(Path.Combine(original, "evaluation", "summary.json")) != spec.Evaluation)
            throw new InvalidDataException("CT-09 requires registered CT-04 and CT-08 records");
        Teacher(root, Path.Combine(original, "reserve", "commitment.txt"), Path.Combine(original, "teacher"), true);
        Evaluate(root, Path.Combine(original, "candidate"), Path.Combine(original, "reserve", "private.json"),
            Path.Combine(original, "evaluation"), true);
        SignalWorker(root, "coast_signals.py", original, graphs, seal, output, jobs.ToString());
    }

    public static void FitSignals(string root, string action, string original, string direct, string commitment,
        string collection, string fit, string? report)
    {
        var spec = ReadSignalPlan(root);
        if (Hash(direct) != spec.DirectFit || Hash(Path.Combine(original, "teacher", "teacher.json")) != spec.Teacher)
            throw new InvalidDataException("Changed CT-09 fitting inputs");
        var seal = Commitment(commitment);
        if (report == null)
            SignalWorker(root, "coast_signal_fit.py", action, original, direct, seal, collection, fit);
        else
            SignalWorker(root, "coast_signal_report.py", action, original, direct, seal, collection, fit, report);
    }

    public static void CheckSignalPartitions(string root, Action<string, bool> check)
    {
        var spec = ReadSignalPlan(root);
        var f = spec.Fresh;
        check("CT-10 rejected overlapping coordinates, shifts and mirrored seeds",
            !Separate(f, f with { Offset = [1] }) &&
            !Separate(f, ReadPlan(root).Blind with { Shift = [[1, f.Shift[0][0]]] }) &&
            !Separate(f, ReadControlPlan(root).Fresh with { Seed = f.Seed - 3 }));
        // Fixed extremes exercise geometry without drawing a reservation.
        Layout Sample(int i) => new(f.A[i], f.B[i], f.C[i], f.Offset[i], f.Shift[i][i], f.Seed + i*2);
        var valid = new SealedLayouts(new string('0', 64), [Sample(0), Sample(1)]);
        CheckSignalGeometry(root, spec, valid);
        check("CT-10 synthetic preflight and matrix", spec.Engines.Length * spec.Cases.Length *
            spec.Policies.Length * spec.Variants == spec.Episodes);
        bool Rejected(Layout wrong)
        {
            try { CheckSignalGeometry(root, spec, valid with { Layouts = [Sample(0), wrong] }); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        check("CT-10 invalid draw rejected", Rejected(Sample(1) with { A = f.A[0] }) &&
            Rejected(Sample(1) with { Shift = f.Shift[1][1] + 1 }) && Rejected(Sample(1) with { Seed = f.Seed }));
    }
}
