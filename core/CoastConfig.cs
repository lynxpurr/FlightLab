using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

public sealed record CoastVariant(int Seed, int Mirror, int MotionShiftTicks);

public sealed class CoastConfig
{
    sealed record Scene(string Id, string[][] Stages, string[] Objects);
    sealed record Item(string Kind, double[]? At = null, string? Gate = null,
        double? RadiusM = null, double[][]? Keyframes = null);
    sealed record FinalErrors(double HeightM, double AirspeedMps, double BankDeg, double HeadingDeg);
    sealed record Suite(string Spec, [property: JsonPropertyName("suite")] string Name,
        int Protocol, int PhysicsHz, int ControlHz,
        string Initial, string[] Frame, int MaxTicks, double PlayerRadiusM, double RequiredClearanceM,
        double GateRadiusM, [property: JsonPropertyName("finish_s_m")] double FinishS,
        int FinishWindowTicks, double[] HeightRangeM,
        double[] AirspeedRangeMps, [property: JsonPropertyName("max_abs_x_m")] double MaxAbsX,
        FinalErrors MaxFinalAbsError, CoastVariant[] Variants, Dictionary<string, double[]> Gates,
        Dictionary<string, Item> Objects, Scene[] Cases, int MinPassTotal, int MinPassPerCase,
        int MaxContactEpisodes);

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    readonly Suite data;
    public IEnumerable<string> CaseIds => data.Cases.Select(scene => scene.Id);
    public IReadOnlyList<CoastVariant> Variants { get; }
    public int PhysicsHz => data.PhysicsHz;
    public int ControlTicks => data.PhysicsHz / data.ControlHz;
    public int MaxTicks => data.MaxTicks;
    public double FinishS => data.FinishS;
    public int FinishWindowTicks => data.FinishWindowTicks;
    public double MaxAbsX => data.MaxAbsX;
    public double RequiredClearance => data.RequiredClearanceM;
    public double PlayerRadius => data.PlayerRadiusM;

    internal bool InBounds(Flight flight) =>
        Math.Abs(flight.Pos.X) <= data.MaxAbsX &&
        flight.Pos.Y >= data.HeightRangeM[0] && flight.Pos.Y <= data.HeightRangeM[1] &&
        flight.Speed >= data.AirspeedRangeMps[0] && flight.Speed <= data.AirspeedRangeMps[1];

    internal bool InTrim(Flight flight, Flight level)
    {
        var limits = data.MaxFinalAbsError;
        // Both atan2 angles are on the shortest arc relative to level flight along -Z.
        double heading = Math.Atan2(flight.Nose.X, -flight.Nose.Z);
        return Math.Abs(flight.Pos.Y - level.Pos.Y) <= limits.HeightM &&
            Math.Abs(flight.Speed - level.Speed) <= limits.AirspeedMps &&
            Math.Abs(flight.Bank) * 180 / Math.PI <= limits.BankDeg &&
            Math.Abs(heading) * 180 / Math.PI <= limits.HeadingDeg;
    }

    CoastConfig(Suite data)
    {
        this.data = data;
        Validate();
        Variants = Array.AsReadOnly(data.Variants);
    }

    public static CoastConfig Load(string projectRoot) =>
        Parse(File.ReadAllText(Path.Combine(projectRoot, "docs", "flybrain-coast-v1.json")));

    internal static CoastConfig Parse(string json)
    {
        try
        {
            var suite = JsonSerializer.Deserialize<Suite>(json, Options);
            return new CoastConfig(suite ?? throw new InvalidDataException("Expected a coast-v1 configuration"));
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"coast-v1 {error.Path}: {error.Message}", error);
        }
    }

    static void Require(bool valid, string field, string reason)
    {
        if (!valid) throw new InvalidDataException($"coast-v1 {field}: {reason}");
    }

    static void Positive(double value, string field) =>
        Require(double.IsFinite(value) && value > 0, field, "expected a positive finite number");

    static void Range(double[] values, string field) =>
        Require(values.Length == 2 && values.All(double.IsFinite) && values[0] < values[1],
            field, "expected [minimum, maximum]");

    void Validate()
    {
        Require(data.Spec == "FLY-002" && data.Name == "coast-v1" && data.Protocol == 2,
            "spec/suite/protocol", "expected FLY-002 coast-v1 protocol 2");
        Require(data.Initial == "Flight.Level" && data.Frame.SequenceEqual(["x_right_m", "height_m", "s_forward_m"]),
            "initial/frame", "expected Flight.Level and [x, h, s]");
        Require(data.PhysicsHz == 120 && data.ControlHz == 20, "physics_hz/control_hz", "expected 120/20 Hz");
        Require(data.FinishWindowTicks > 0 && data.FinishWindowTicks <= data.MaxTicks,
            "finish_window_ticks", "must be within max_ticks");
        Positive(data.FinishS, "finish_s_m");
        Positive(data.PlayerRadiusM, "player_radius_m");
        Positive(data.GateRadiusM, "gate_radius_m");
        Positive(data.RequiredClearanceM, "required_clearance_m");
        Positive(data.MaxAbsX, "max_abs_x_m");
        Range(data.HeightRangeM, "height_range_m");
        Range(data.AirspeedRangeMps, "airspeed_range_mps");
        Positive(data.MaxFinalAbsError.HeightM, "max_final_abs_error.height_m");
        Positive(data.MaxFinalAbsError.AirspeedMps, "max_final_abs_error.airspeed_mps");
        Positive(data.MaxFinalAbsError.BankDeg, "max_final_abs_error.bank_deg");
        Positive(data.MaxFinalAbsError.HeadingDeg, "max_final_abs_error.heading_deg");

        var seeds = new HashSet<int>();
        Require(data.Variants.Length > 0, "variants", "missing variants");
        foreach (var variant in data.Variants)
        {
            if (variant == null) throw new InvalidDataException("coast-v1 variants: null variant");
            Require(seeds.Add(variant.Seed), "variants.seed", $"duplicate seed {variant.Seed}");
            Require(variant.Mirror is 1 or -1, $"variants[{variant.Seed}].mirror", "expected 1 or -1");
            Require(variant.MotionShiftTicks >= 0, $"variants[{variant.Seed}].motion_shift_ticks", "negative shift");
        }
        var ids = new HashSet<string>();
        Require(data.Cases.Length > 0, "cases", "missing cases");
        foreach (var scene in data.Cases)
        {
            if (scene == null) throw new InvalidDataException("coast-v1 cases: null case");
            Require(!string.IsNullOrWhiteSpace(scene.Id) && ids.Add(scene.Id), "cases.id", $"empty or duplicate ID {scene.Id}");
            ValidateScene(scene);
        }
        foreach (var (id, point) in data.Gates)
        {
            Require(!string.IsNullOrWhiteSpace(id) && !data.Objects.ContainsKey(id), $"gates.{id}", "empty or duplicate ID");
            CheckPoint(point, $"gates.{id}");
        }
        long lastTick = (long)data.MaxTicks + data.Variants.Max(v => v.MotionShiftTicks);
        foreach (var (id, item) in data.Objects)
        {
            var cases = data.Cases.Where(c => c.Objects.Contains(id)).Select(c => c.Id);
            string field = $"objects.{id} ({string.Join(", ", cases)})";
            if (string.IsNullOrWhiteSpace(id) || item == null) throw new InvalidDataException($"Invalid {field}");
            ValidateObject(item, field, lastTick);
        }
    }

    static void CheckPoint(double[]? point, string field) =>
        Require(point is { Length: 3 } && point.All(double.IsFinite), field, "expected three finite coordinates");

    void ValidateScene(Scene scene)
    {
        string field = $"cases.{scene.Id}";
        Require(scene.Stages.Length > 0, field + ".stages", "missing stages");
        double previous = 0;
        for (int i = 0; i < scene.Stages.Length; i++)
        {
            var stage = scene.Stages[i];
            string path = $"{field}.stages[{i}]";
            if (stage == null || stage.Length is < 1 or > 2 || stage.Distinct().Count() != stage.Length)
                throw new InvalidDataException($"{path}: expected one or two distinct gates");
            foreach (var id in stage)
            {
                if (string.IsNullOrWhiteSpace(id) || !data.Gates.TryGetValue(id, out var point))
                    throw new InvalidDataException($"{path}: unknown gate {id}");
                CheckPoint(point, $"{path} gates.{id}");
                Require(point[2] == data.Gates[stage[0]][2], path, "candidate gates must share a plane");
            }
            double plane = data.Gates[stage[0]][2];
            Require(previous < plane && plane < data.FinishS, path, "gate planes must increase before finish_s_m");
            previous = plane;
        }
        var seen = new HashSet<string>();
        foreach (var id in scene.Objects)
            Require(!string.IsNullOrWhiteSpace(id) && data.Objects.ContainsKey(id) && seen.Add(id),
                field + ".objects", $"unknown or duplicate object {id}");
    }

    void ValidateObject(Item item, string field, long lastTick)
    {
        if (item.Kind == "landmark")
        {
            CheckPoint(item.At, field + ".at");
            Require(item.Gate != null && data.Gates.ContainsKey(item.Gate), field + ".gate", $"unknown gate {item.Gate}");
            return;
        }
        Require(item.Kind is "solid_sphere" or "traffic" or "drifter", field + ".kind", $"unknown kind {item.Kind}");
        Positive(item.RadiusM ?? 0, field + ".radius_m");
        if (item.Kind == "solid_sphere")
        {
            CheckPoint(item.At, field + ".at");
            return;
        }
        if (item.Keyframes is not { Length: >= 2 } frames)
            throw new InvalidDataException($"{field}.keyframes: expected at least two frames");
        double previous = -1;
        for (int i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            Require(frame is { Length: 4 } && frame.All(double.IsFinite) && double.IsInteger(frame[0]) &&
                frame[0] > previous, $"{field}.keyframes[{i}]", "expected increasing ticks and finite [tick, x, h, s]");
            previous = frame[0];
        }
        Require(frames[0][0] == 0 && previous >= lastTick, field + ".keyframes", $"must cover ticks 0 to {lastTick}");
    }

    public CoastGeometry CreateStatic(string caseId, int seed)
    {
        var geometry = Create(caseId, seed);
        if (geometry.HasMotion)
            throw new NotSupportedException($"{caseId}: dynamic objects require the time-dependent course");
        return geometry;
    }

    // Geometry-only witnesses at trim speed, never used as flight inputs. Keep sampling
    // after contact so a failed branch reports the full overlap for regression checks.
    internal IReadOnlyList<CoastGeometry> Preflight(string caseId, int seed)
    {
        var probes = new List<CoastGeometry>();
        var level = Flight.Level();
        var start = CoastPoint.FromPosition(level.Pos);
        var route = Create(caseId, seed);
        int alternatives = route.Stages.Max(stage => stage.Count);
        for (int side = 0; side < alternatives; side++)
        {
            if (side > 0) route = Create(caseId, seed);
            var targets = route.Stages.Select(stage => stage[Math.Min(side, stage.Count - 1)].Center)
                .Append(start with { S = FinishS }).ToArray();
            var from = start;
            var previous = start;
            int stage = 0;
            for (int tick = 1; tick <= MaxTicks && previous.S < FinishS; tick++)
            {
                double s = (double)level.Speed * tick / PhysicsHz;
                while (stage < targets.Length - 1 && s > targets[stage].S) from = targets[stage++];
                var to = targets[stage];
                double t = Math.Min(1, (s - from.S) / (to.S - from.S));
                var point = from.Lerp(to, (1 - Math.Cos(Math.PI * t)) / 2) with { S = s };
                route.Observe(tick, previous, point);
                previous = point;
            }
            if (previous.S >= FinishS) probes.Add(route);
        }
        if (!probes.Any(p => p.FirstViolation == null && p.Crossings.Count == p.StageCount))
            throw new InvalidDataException($"{caseId} seed {seed}: no clear coast-v1 preflight curve");
        return probes;
    }

    public CoastGeometry Create(string caseId, int seed)
    {
        var scene = data.Cases.SingleOrDefault(c => c.Id == caseId)
            ?? throw new ArgumentException($"Unknown coast-v1 case {caseId}", nameof(caseId));
        var variant = data.Variants.SingleOrDefault(v => v.Seed == seed)
            ?? throw new ArgumentException($"Unknown coast-v1 seed {seed}", nameof(seed));
        CoastPoint Transform(double[] p) => new CoastPoint(p[0], p[1], p[2]).Mirror(variant.Mirror);
        var stages = scene.Stages.Select(stage => stage.Select(id =>
            new CoastGate(id, Transform(data.Gates[id]))).OrderBy(g => g.Center.X).ToArray()).ToArray();
        var tracks = new List<CoastTrack>();
        var beacons = new List<CoastPoint>();
        // Equal distances use ordinal ID as the tie breaker, regardless of input order.
        foreach (var id in scene.Objects.Order(StringComparer.Ordinal))
        {
            var item = data.Objects[id];
            if (item.Kind == "landmark")
            {
                beacons.Add(Transform(item.At!));
                continue;
            }
            if (item.Kind == "solid_sphere")
                tracks.Add(new(new(id, Transform(item.At!), item.RadiusM!.Value)));
            else
            {
                var kind = item.Kind == "traffic" ? CoastKind.Traffic : CoastKind.Drifter;
                var frames = item.Keyframes!.Select(f =>
                    (f[0] - variant.MotionShiftTicks, new CoastPoint(f[1], f[2], f[3]).Mirror(variant.Mirror))).ToArray();
                tracks.Add(new(new(id, default, item.RadiusM!.Value, kind), frames, PhysicsHz));
            }
        }
        var geometry = new CoastGeometry(stages, tracks.ToArray(), beacons.ToArray(),
            data.GateRadiusM, data.PlayerRadiusM, data.RequiredClearanceM, MaxTicks);
        var spawn = CoastPoint.FromPosition(Flight.Level().Pos);
        if (geometry.Measure(spawn, spawn) is { Violation: not null } obstruction)
            throw new InvalidDataException($"{caseId} seed {seed}: insufficient spawn clearance at objects.{obstruction.ObjectId}");
        return geometry;
    }
}
