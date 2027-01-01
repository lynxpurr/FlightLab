using System.Net;
using System.Text;
using System.Text.Json;
using static System.FormattableString;

namespace FlightLab;

// The game can export a manual branch. The test harness exports a complete set of guided approaches.
public static partial class WindReport
{
    static string Chart(Flight[] samples, Func<Flight, float> read, string title, string unit, string color,
        int? highlight = null, float? threshold = null)
    {
        int first = samples[0].Weather!.Tick;
        var last = samples[^1].Weather!;
        float low = samples.Min(read), high = samples.Max(read);
        string range = low == high ? Invariant($"恒定 {low:F1}") : Invariant($"{low:F1} ～ {high:F1}");
        float min = Math.Min(0, low), max = Math.Max(threshold ?? 0, high);
        float span = Math.Max(1, max - min);
        float X(int tick) => 10 + 420f * (tick - first) / Math.Max(1, last.Tick - first);
        float Y(float value) => 54 - (value - (max + min) / 2) * 84 / span;
        var points = string.Join(" ", samples.Where(f => f.Weather!.Tick % 6 == 0 || f.Weather.Tick == highlight || f == samples[0] || f == samples[^1])
            .Select(f => Invariant($"{X(f.Weather!.Tick):F2},{Y(read(f)):F2}")));
        string marker = (highlight ?? last.Escape?.Tick ?? last.Touch?.Tick) is { } t && t >= first && t <= last.Tick
            ? Invariant($"<line x1='{X(t):F2}' x2='{X(t):F2}' y1='6' y2='102' stroke='#cc591e' stroke-dasharray='4 3'/>") : "";
        if (threshold is { } limit)
            marker += Invariant($"<line x1='10' x2='430' y1='{Y(limit):F2}' y2='{Y(limit):F2}' stroke='#ae3c51' stroke-dasharray='6 4'/>");
        return Invariant($"""
            <div><b>{title}</b><span>{range} {unit}</span>
            <svg viewBox="0 0 440 126" role="img" aria-label="{title}">
            <line x1="10" x2="430" y1="{Y(0):F2}" y2="{Y(0):F2}" stroke="#b7cbd4"/>
            <polyline fill="none" stroke="{color}" stroke-width="2.6" points="{points}"/>{marker}
            <text x="10" y="121">{first / (double)WindConfig.Hz:F2} s</text><text x="430" y="121" text-anchor="end">{last.Tick / (double)WindConfig.Hz:F2} s</text>
            </svg></div>
            """);
    }

    const string TrafficColumns = ",run_id,traffic_id,traffic_x_m,traffic_y_m,traffic_z_m,traffic_vx_mps,step_fraction,min_gap_m,min_gap_tick,min_gap_fraction,forecast_gap_m,forecast_in_s,conflict,first_alert,first_loss,contact,traffic_escape,reference_min_gap_m,reference_contact";

    static string TrafficRow(WindRun w, int runId)
    {
        if (w.Traffic is not { } t || w.Profile.Traffic is not { } plan) return "";
        int tick = w.Tick;
        var min = t.Closest;
        var pose = t.Group?.Aircraft.First(a => a.Id == t.Step.Gap.ObjectId).Pose ??
            new TrafficPose(t.X, plan.HeightM, plan.ZM, plan.SpeedXMps, 0, 0);
        var row = Invariant($",{runId},{t.Step.Gap.ObjectId},{pose.X:R},{pose.Height:R},{pose.Z:R},{pose.Vx:R},{t.Step.Gap.Fraction:R},{min.Gap.Metres:R},{min.Tick},{min.Gap.Fraction:R},{t.Forecast.Gap.Metres:R},{t.Forecast.Gap.Fraction * plan.LookaheadSeconds:R},{t.Conflict},{t.FirstAlert?.Tick == tick},{t.FirstLoss?.Tick == tick},{t.ContactTick == tick},{w.Escape?.TrafficId != null && w.Escape.Tick == tick},{t.ReferenceClosest?.Gap.Metres:R},{t.ReferenceContactTick == tick}");
        if (t.Group == null) return row;
        return row + Invariant($",{pose.Vz:R},{min.Gap.ObjectId},{t.Forecast.Gap.ObjectId},{t.Group.Aircraft.Count(a => a.State.Conflict)},{w.Escape?.TrafficId},{w.Avoid?.TrafficId},{w.Avoid?.TargetX:R},{w.Avoid?.Tick == tick}");
    }

    public static string Save(string root, IReadOnlyList<Flight[]> runs, IReadOnlyList<Flight[]>? controls = null)
    {
        bool traffic = runs[0][0].Weather!.Traffic != null;
        bool multi = runs[0][0].Weather!.Traffic?.Group != null;
        var suite = multi ? MultiTraffic.SuiteId : traffic ? ApproachTraffic.SuiteId : "approach-wind-v1";
        int regular = runs.Count;
        if (controls != null) runs = [.. runs, .. controls];
        var modes = runs.SelectMany(trace => trace).Select(f => f.Engine).Distinct().ToArray();
        string engine = modes.Length == 1 ? modes[0].ToString() : "Mixed";
        var dir = Directory.CreateDirectory(Path.Combine(root, suite,
            $"{engine}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}")).FullName;
        var summary = new List<object>();
        var html = new StringBuilder("""
            <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>FlightLab · 风况与进近</title>
            <style>
            body{background:#eff4f6;color:#143249;font:16px/1.6 "Microsoft YaHei",sans-serif;margin:0}
            main{max-width:1040px;margin:auto;padding:32px 4%}header,section{border-radius:15px;padding:22px 28px;margin-bottom:18px}
            header{background:#0b263b;color:white}header b,a{color:#6ef0d7}a{margin-right:20px}h1,h2{margin:5px 0}
            section{background:white;border:1px solid #dfe9ed;break-inside:avoid}h2{font-size:21px}
            small,span{color:#47647b}span{float:right;font:15px/1.6 Consolas,monospace}strong{color:#007668;float:right}
            article{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,360px),1fr));gap:12px 28px}
            svg{display:block;width:100%;margin-top:5px;background:#f6fafb}text{fill:#4e6577;font:13px Consolas,monospace}
            .loss{color:#ae3c51}em{font-style:normal;color:#007668;font-weight:bold}
            </style><main><header><b>FLIGHTLAB　/　120 Hz</b>
            """);
        html.Append(multi ? "<h1>多机进近 · 转弯与避让</h1>" : traffic ? "<h1>进近交通 · 通勤机横穿</h1>" : "<h1>风况与进近</h1>");
        html.Append($"<p>{engine}　·　{runs.Count} 条轨迹　·　横风向右为正。橙色虚线标出首次接地或复飞决策。</p>");
        if (multi)
        {
            html.Append("<p>A 机横穿跑道，B 机沿圆弧转弯。用本机当前地速和交通机预设航迹预测冲突。下排分别标出各机最近交会的时刻和净距要求。</p>");
            html.Append("<a href='aircraft.csv'>分机记录 CSV</a>");
        }
        else if (traffic) html.Append("<p>下排放大最近交会过程，竖线标出最小净距步，红色水平线为样例要求的净距。预测仅使用当时的位置和速度。</p>");
        html.Append("<a href='telemetry.csv'>逐步遥测 CSV</a><a href='summary.json'>风况与事件 JSON</a></header>");
        using var csv = new StreamWriter(Path.Combine(dir, "telemetry.csv"), false, new UTF8Encoding(true));
        using var aircraft = multi ? new StreamWriter(Path.Combine(dir, "aircraft.csv"), false, new UTF8Encoding(true)) : null;
        aircraft?.WriteLine(AircraftColumns);
        csv.WriteLine("seed,tick,time_s,engine,phase,wind_x_mps,wind_y_mps,wind_z_mps,x_m,y_m,z_m,vx_mps,vy_mps,vz_mps,ground_speed_mps,airspeed_mps,traffic_gap_m,ground,landed,go_around,pitch,roll,yaw,thrust,brake,touch_x_m,touch_dz_m,touch_sink_mps,escape_decision,reference_wind_x_mps,reference_ground_speed_mps,reference_airspeed_mps,reference_end" +
            (traffic ? TrafficColumns : "") + (multi ? MultiColumns : ""));
        foreach (var trace in runs)
        {
            var end = trace[^1];
            var weather = end.Weather!;
            var profile = weather.Profile;
            int first = trace[0].Weather!.Tick;
            var outcome = end.WindOutcome;
            var touch = weather.Touch;
            var escape = weather.Escape;
            var encounter = weather.Traffic;
            int runId = summary.Count + 1;
            bool replayed = runId > regular;
            summary.Add(new
            {
                RunId = runId, ReplayedLandingInputs = replayed && !multi, ReplayedClimbInputs = replayed && multi,
                weather.Avoid,
                profile.Seed, profile.Name, profile.OffsetM, profile.Keys,
                StartTick = first, EndTick = weather.Tick, Outcome = outcome, Touchdown = touch, Escape = escape,
                LastHeightM = end.ApproachHeight, LastClimbMps = end.Vel.Y, MinimumTrafficGapM = encounter?.Closest.Gap.Metres,
                TrafficPlan = profile.Traffic, Traffic = encounter,
                end.Failure, end.Auto.Reason
            });
            foreach (var f in trace)
            {
                int tick = f.Weather!.Tick;
                if (aircraft != null) RecordAircraft(aircraft, runId, f.Weather);
                var c = f.Input;
                string contact = touch?.Tick == tick ? Invariant($"{touch.X:R},{touch.DeltaZ:R},{touch.Sink:R}") : ",,";
                string reference = f.Reference is { } r
                    ? Invariant($"{r.Wind.X:R},{r.GroundSpeed:R},{r.Speed:R},{r.End}") : ",,,";
                csv.WriteLine(Invariant($"{profile.Seed},{tick},{(double)tick / WindConfig.Hz:F6},{f.Engine},{f.Auto.Phase},{f.Wind.X:R},{f.Wind.Y:R},{f.Wind.Z:R},{f.Pos.X:R},{f.Pos.Y:R},{f.Pos.Z:R},{f.Vel.X:R},{f.Vel.Y:R},{f.Vel.Z:R},{f.GroundSpeed:R},{f.Speed:R},{f.Weather.Traffic?.Step.Gap.Metres:R},{f.Ground},{f.Landed},{f.GoAround},{c.Pitch:R},{c.Roll:R},{c.Yaw:R},{c.Thrust:R},{c.Brake},{contact},{escape?.Tick == tick},{reference}") +
                    TrafficRow(f.Weather, runId));
            }
            string label = replayed ? multi ? "对照 · 仅复飞" : "对照 · 继续进近" : WebUtility.HtmlEncode(profile.Name);
            string result = encounter?.ContactTick != null ? "接触通勤机" : outcome;
            if (multi && encounter?.ContactTick != null) result = $"接触 {encounter.Step.Gap.ObjectId} 机";
            html.Append($"<section><strong class='{(encounter?.FirstLoss != null ? "loss" : "")}'>{result}</strong><h2>{profile.Seed}　{label}</h2>");
            html.Append($"<small>初始横偏 {profile.OffsetM:F1} m　·　结束步 {weather.Tick}　·　");
            if (multi) DescribeGroup(html, weather, replayed);
            else if (profile.Traffic is { } path && encounter != null)
            {
                html.Append($"风况 {path.WindSeed}　·　通勤机在 {path.CrossingTick / (double)WindConfig.Hz:F2} 秒穿过中线</small><p>");
                if (replayed) html.Append($"预期失败对照。预警后回放 {path.WindSeed} 的原着陆操纵。");
                if (encounter.FirstAlert is { } alert)
                    html.Append($"第 {alert.Tick} 步预测未来 {path.LookaheadSeconds:F1} 秒内净距将降至 {alert.Gap.Metres:F2} m。");
                if (encounter.FirstLoss is { } loss) html.Append($"第 {loss.Tick} 步实际间隔不足。");
                if (encounter.ContactTick is { } hit) html.Append($"第 {hit} 步接触通勤机。");
                html.Append($"<em>最小净距 {encounter.Closest.Gap.Metres:F2} m</em>（第 {encounter.Closest.Tick} 步），要求 ≥ {path.RequiredClearanceM:F0} m。");
                if (encounter.ReferenceClosest is { } other) html.Append($"参考机最小净距 {other.Gap.Metres:F2} m。");
                html.Append("</p><p>");
            }
            else html.Append("进近空域无交通</small><p>");
            if (first > 0) html.Append($"仅保留第 {first} 步起的遥测。");
            if (escape != null)
                html.Append($"第 {escape.Tick} 步决定复飞，横偏 {escape.X:F2} m，轮高 {escape.Height:F2} m。");
            if (weather.Avoid is { } avoid)
                html.Append($"第 {avoid.Tick} 步向{(avoid.TargetX > 0 ? "右" : "左")}转，避让 {avoid.TrafficId} 机。");
            if (touch != null)
                html.Append($"第 {touch.Tick} 步首次接地，横偏 {touch.X:F2} m，纵偏 {touch.DeltaZ:F2} m，下沉率 {touch.Sink:F2} m/s。");
            else html.Append($"未接地，结束轮高 {end.ApproachHeight:F2} m，垂直速度 {end.Vel.Y:F2} m/s。");
            string reason = end.Auto.Phase == Leg.Failed ? end.Auto.Reason ?? end.Failure : end.Failure;
            if (encounter?.ContactTick == null) html.Append(WebUtility.HtmlEncode(reason));
            html.Append("</p><article>");
            html.Append(Chart(trace, f => f.Wind.X, "横风", "m/s", "#087b73"));
            html.Append(Chart(trace, f => f.Pos.X, "跑道中线横偏", "m", "#20649b"));
            if (multi) GroupCharts(html, trace);
            else if (encounter != null && encounter.Closest.Tick >= first)
            {
                int nearest = encounter.Closest.Tick;
                var zoom = trace.Where(f => Math.Abs(f.Weather!.Tick - nearest) <= 2 * WindConfig.Hz).ToArray();
                html.Append(Chart(zoom, f => (float)f.Weather!.Traffic!.Step.Gap.Metres, "实际净距", "m", "#087b73",
                    nearest, (float)profile.Traffic!.RequiredClearanceM));
                html.Append(Chart(zoom, f => f.Pos.Y - (float)profile.Traffic.HeightM, "相对高度", "m", "#20649b", nearest));
            }
            html.Append("</article></section>");
        }
        File.WriteAllText(Path.Combine(dir, "summary.json"), JsonSerializer.Serialize(new
        {
            Suite = suite, Hz = WindConfig.Hz, Engine = engine, AimZ = Flight.LandingAimZ, Runs = summary
        }, new JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        string index = Path.Combine(dir, "index.html");
        File.WriteAllText(index, html.Append("<small>偏差单位为米。纵偏取接地 Z 减去评分基准 800 m，向跑道入口一侧为正。曲线每 6 步采样，CSV 保留全部物理步。</small></main></html>").ToString());
        return index;
    }
}
