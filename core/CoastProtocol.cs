using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlightLab;

// Only current, player-relative measurements cross the process boundary.
internal sealed record CoastScene(double[][] Gates, double[][] Near);
internal sealed record CoastObservation(double[] Obs, CoastScene Scene)
{
    public double[] Flatten() => [.. Obs, .. Scene.Gates.SelectMany(row => row), .. Scene.Near.SelectMany(row => row)];

    public static CoastObservation Capture(LevelSuite level, Flight plane, CoastJudge judge)
    {
        var geometry = judge.Geometry;
        var here = CoastPoint.FromPosition(plane.Pos);
        var velocity = CoastPoint.FromPosition(plane.Vel);
        var gates = new[] { new double[5], new double[5] };
        int slot = 0;
        foreach (var gate in geometry.NextGates.OrderBy(g => g.Center.X))
        {
            var d = gate.Center - here;
            gates[slot++] = [1, d.X, d.H, d.S, geometry.GateRadius];
        }
        return new(level.Observe(plane).Values(), new(gates,
            Nearby(geometry.Solids, here, velocity, judge.Config.PlayerRadius)));
    }

    internal static double[][] Nearby(IEnumerable<CoastSphere> bodies, CoastPoint here, CoastPoint velocity, double radius)
    {
        var visible = bodies.Select(body => (body, d: body.Center - here))
            .Where(item => item.d.Dot(item.d) <= 1500 * 1500)
            .OrderBy(item => Math.Sqrt(item.d.Dot(item.d)) - item.body.Radius - radius)
            .ThenBy(item => item.body.Id, StringComparer.Ordinal).Take(2);
        var near = new[] { new double[8], new double[8] };
        int slot = 0;
        foreach (var (body, d) in visible)
        {
            var v = body.Velocity - velocity;
            near[slot++] = [1, d.X, d.H, d.S, v.X, v.H, v.S, body.Radius];
        }
        return near;
    }
}

// All policies echo their flattened input for an independent check of the Python decoder.
internal sealed class CoastProtocol
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };
    sealed record Handshake(int V, string Type, string Suite, string Backend, int Width, int WindowUs,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Model = null);
    sealed record ResetReply(int V, string Type, string Episode);
    sealed record ActionReply(int V, string Type, string Episode, int Seq, int Tick, double[] Seen, double[] U,
        CoastSample? Neural = null);
    sealed record End(int V, string Type);
    readonly Handshake hello;
    readonly CoastReadout? readout;
    readonly string episode;
    int sequence;
    enum Phase { Hello, Reset, Active, Closed }
    Phase phase;

    public CoastProtocol(string backend, string episode, CoastReadout? readout = null)
    {
        if ((readout == null ? backend is not ("Z" or "R") : backend != "Coast-B0") ||
            !Guid.TryParseExact(episode, "N", out var id) || id == Guid.Empty)
            throw new ArgumentException("Expected an isolated coast policy and an opaque episode ID");
        this.readout = readout;
        hello = new(2, "hello", "coast-v1", backend, 38, 50000, readout?.Fingerprint);
        this.episode = episode;
    }

    static T Read<T>(string reply)
    {
        if (Encoding.UTF8.GetByteCount(reply) >= BrainProtocol.MaxLine || reply.Contains('\n'))
            throw new InvalidDataException("Invalid coast reply framing");
        return JsonSerializer.Deserialize<T>(reply, Json) ?? throw new InvalidDataException("Missing coast reply");
    }

    // No random stream is needed by these two deterministic policies.
    public void Start(Func<string, string> exchange)
    {
        if (phase != Phase.Hello ||
            Read<Handshake>(exchange(JsonSerializer.Serialize(hello, Json))) != (hello with { Type = "ready" }))
            throw new InvalidDataException("Expected coast-v1 protocol 2, width 38");
        phase = Phase.Reset;
        var reset = new ResetReply(2, "reset", episode);
        if (Read<ResetReply>(exchange(JsonSerializer.Serialize(reset, Json))) != (reset with { Type = "reset_ok" }))
            throw new InvalidDataException("Invalid coast reset");
        phase = Phase.Active;
    }

    public Controls Decide(CoastObservation input, int tick, Func<string, string> exchange)
    {
        if (phase != Phase.Active || tick != 6 * sequence)
            throw new InvalidOperationException("Coast decision clock");
        var request = new { v = 2, type = "step", episode, seq = sequence, tick, input.Obs, input.Scene };
        var a = Read<ActionReply>(exchange(JsonSerializer.Serialize(request, Json)));
        if (a.V != 2 || a.Type != "action" || a.Episode != episode || a.Seq != sequence || a.Tick != tick ||
            a.Seen.Length != 38 || !a.Seen.SequenceEqual(input.Flatten()) || a.U.Length != 4 ||
            a.U.Any(x => !double.IsFinite(x) || Math.Abs(x) > 1) ||
            (hello.Backend == "Z" && a.U.Any(x => x != 0)))
            throw new InvalidDataException($"Invalid coast action or observation at {tick}");
        if ((readout != null) != (a.Neural != null)) throw new InvalidDataException("Unexpected coast neural record");
        readout?.Verify(a.Neural!, a.U, sequence);
        sequence++;
        return new((float)a.U[0], (float)a.U[1], (float)a.U[2], (float)a.U[3], false);
    }

    public void Close(Func<string, string> exchange)
    {
        if (phase != Phase.Active || Read<End>(exchange(JsonSerializer.Serialize(new End(2, "close"), Json))) != new End(2, "closed"))
            throw new InvalidDataException("Invalid coast close");
        phase = Phase.Closed;
    }
}
