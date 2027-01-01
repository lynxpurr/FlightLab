using System.Globalization;
using System.Text;
using static System.MathF;

namespace FlightLab;

public record Trial(string Name, Lesson Mode, float Shift = 0, float Wind = 0, bool Jam = false, bool ExpectClimb = false)
{
    public static readonly Trial[] Plan = [
        new("起飞与绕场返航",Lesson.Runway),
        new("侧风修正与降落",Lesson.Approach,30,4),
        new("移动甲板着舰",Lesson.Deck,-14),
        new("着舰钩故障复飞",Lesson.Deck,Jam:true,ExpectClimb:true),
        new("眼镜蛇与恢复",Lesson.Cobra)
    ];

    public Flight Start()
    {
        Flight f = new(Mode) { HookFault = Jam };
        if (Jam) f.Hook = false;
        f.Pos.X += Shift;
        f.Wind.X = Wind;
        f.Auto = Pilot.Engage(f);
        return f;
    }

    public string? Reject(Flight f)
    {
        if (f.Failure != "") return f.Failure;
        if (f.Weather?.Traffic?.FirstLoss != null) return "交通间隔不足";
        if (f.Auto.Phase != Leg.Complete) return f.Auto.Reason ?? "未完成";
        if (ExpectClimb) return f.GoAround && !f.Captured && !f.Landed && f.ApproachHeight > 45 && f.Vel.Y > 0 ? null : "未完成复飞";
        if (Mode == Lesson.Cobra) return f.Peak / Flight.Rad is >= 90 and < 125 && Abs(f.Vel.Y) < 1 && Abs(f.Pos.Y - 600) < 20 && f.Speed > 65 ? null : "姿态或高度未恢复";
        if (Mode == Lesson.Runway && !(f.Takeoff && f.Auto.TurnedOut && f.Auto.TurnedIn)) return "未完成两次转弯";
        if (!f.Landed || f.RelativeSpeed >= .6f) return "未停稳";
        if (Mode == Lesson.Deck && !f.Captured) return "未挂索";
        if (f.Sink > 4 || f.Score < 75) return "接地质量未达标";
        return null;
    }
}

public sealed class Trials
{
    public record Result(string Name, string? Problem, string Metric, Flight[] Samples);
    public readonly List<Result> Results = new();
    readonly List<Flight> trace = new();
    int tick;
    public bool Finished => Results.Count == Trial.Plan.Length;
    public int Passed => Results.Count(r => r.Problem == null);
    public Flight Next(Dynamics? physics = null)
    {
        tick = 0;
        trace.Clear();
        var f = Trial.Plan[Results.Count].Start();
        physics?.Bind(f);
        trace.Add(f.Copy());
        return f;
    }

    // Shared by the real-time player and the command-line runner.
    public bool Observe(Flight f)
    {
        bool done = f.End || f.Auto.Done;
        if (++tick % 12 == 0 || done || trace[^1].Auto.Phase != f.Auto.Phase) trace.Add(f.Copy());
        if (!done) return false;
        var trial = Trial.Plan[Results.Count];
        string metric = trial.ExpectClimb ? $"相对高度 {f.ApproachHeight:F1} m" :
            trial.Mode == Lesson.Cobra ? $"峰值迎角 {f.Peak / Flight.Rad:F1}°" :
            $"下沉率 {f.Sink:F1} m/s · {f.Score} 分";
        Results.Add(new(trial.Name, trial.Reject(f), metric, trace.ToArray()));
        return true;
    }

    public void Run(Dynamics? physics = null)
    {
        while (!Finished)
        {
            var f = Next(physics);
            do
            {
                if (physics == null) f.Advance(default); else physics.Step(f, default);
            } while (!Observe(f));
        }
    }

    static string Plot(Flight[] samples, Func<Flight, float> value, string label, string unit, string color)
    {
        float max = samples.Max(value), min = samples.Min(value), end = samples[^1].Time;
        var points = string.Join(" ", samples.Select(s => FormattableString.Invariant(
            $"{2 + 396 * s.Time / end:F1},{81 - 75 * (value(s) - min) / Max(.01f, max - min):F1}")));
        return $"<div>{label} <b>{min:F1} – {max:F1} {unit}</b><svg viewBox='0 0 400 88'><polyline fill='none' stroke='{color}' stroke-width='2' points='{points}'/></svg></div>";
    }
    static string Track(Flight[] s)
    {
        var all = s.SelectMany(f => new[] { f.Pos, f.Reference!.Pos }).ToArray();
        var midX = (all.Max(p => p.X) + all.Min(p => p.X)) / 2;
        var midZ = (all.Max(p => p.Z) + all.Min(p => p.Z)) / 2;
        var scale = Math.Min(380 / Math.Max(1, all.Max(p => p.Z) - all.Min(p => p.Z)),
                           136 / Math.Max(1, all.Max(p => p.X) - all.Min(p => p.X)));
        string Line(bool native)
        {
            string points = string.Join(" ", s.Select(f =>
            {
                var p = native ? f.Reference!.Pos : f.Pos;
                return FormattableString.Invariant($"{200 - (p.Z - midZ) * scale:F2},{78 + (p.X - midX) * scale:F2}");
            }));
            string style = native ? "stroke='#cc650b' stroke-dasharray='5 3'" : "stroke='#00796f'";
            return $"<polyline fill='none' {style} stroke-width='2' points='{points}'/>";
        }
        return $"<div>地面航迹　·　向右为前方 −Z<svg viewBox='0 0 400 156'>{Line(false)}{Line(true)}</svg></div>";
    }
    static float Separation(Flight f) => (f.Pos - f.Reference!.Pos).Length();

    public string Save(string root)
    {
        var engine = Results[0].Samples[0].Engine;
        string dir = Path.Combine(root, engine + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        var html = new StringBuilder("""
        <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>FlightLab 自动试飞报告</title>
        <style>body{font:16px/1.7 'Microsoft YaHei',sans-serif;max-width:1080px;margin:36px auto;padding:0 24px;background:#edf3f7;color:#153346}
        strong,a{color:#00756d}em{color:#ae3516}section{background:white;border-radius:12px;padding:20px 28px;margin:20px 0;break-inside:avoid}
        h2{margin:0;font-size:21px}b{float:right;font:15px/1.7 Consolas,monospace}
        svg{display:block;width:100%;background:linear-gradient(#edf6fc,#fcfdff)}article{display:grid;grid-template-columns:repeat(auto-fit,minmax(240px,1fr));gap:18px}
        small{display:block;color:#4c6375;padding-top:12px}</style>
        <strong>FLIGHTLAB　/　120 Hz</strong><h1>自动试飞报告</h1>
        """);
        html.Append($"<p>{engine}　·　主机通过 {Passed} / {Trial.Plan.Length} 项　·　<a href='telemetry.csv'>下载遥测 CSV</a></p>");
        if (engine == Solver.Compare) html.Append("<p><strong>Chrono 实线</strong>驱动画面和自动驾驶。<em>原生虚线</em>从相同状态出发，使用相同操纵、构型和风速，独立积分。评分只针对 Chrono。原生提前结束时保留终点。位置差为三维距离，包含沿途累计偏差。</p>");
        html.Append("<p>除俯视航迹外，曲线横轴表示该任务的仿真时间。数值显示采样范围。</p>");
        using var csv = new StreamWriter(Path.Combine(dir, "telemetry.csv"), false, new UTF8Encoding(true));
        csv.WriteLine("任务,阶段,时间_s,X_m,Y_m,Z_m,空速_mps,升降_mps,迎角_deg,滚转_deg,目标空速_mps,目标轮高_m,横向误差_m,俯仰输入,滚转输入,偏航输入,油门变化输入,油门,轮刹,起落架,着舰钩,挂索,接地下沉率_mps,模式,左轮压缩_mm,右轮压缩_mm,前轮压缩_mm,原生时间_s,原生X_m,原生Y_m,原生Z_m,原生空速_mps,原生状态,位置差_m");
        foreach (var r in Results)
        {
            var s = r.Samples;
            string status = r.Problem == null ? "<strong>通过</strong>" : "<em>" + System.Net.WebUtility.HtmlEncode(r.Problem) + "</em>";
            html.Append($"<section><h2>{r.Name}　{status}</h2><p>{s[^1].Time:F1} 秒　·　{r.Metric}</p>");
            if (s[^1].Reference is { } last)
            {
                var state = last.Landed ? "已停稳" : last.End ? last.Failure : "仍在飞行或滑行";
                html.Append($"<p>原生参考在 {last.Time:F1} 秒时{state}，最终位置差 {Separation(s[^1]):F2} 米。</p><article>");
                html.Append(Track(s));
                html.Append(Plot(s, Separation, "三维位置差", "m", "#824393"));
                html.Append("</article>");
            }
            html.Append("<article>");
            html.Append(Plot(s, f => f.Pos.Y, "高度", "m", "#2074a1"));
            html.Append(Plot(s, f => f.Speed, "空速", "m/s", "#008b80"));
            html.Append(Plot(s, f => f.Alpha / Flight.Rad, "迎角", "°", "#cd662d"));
            html.Append("</article><small>");
            Leg previous = Leg.Off;
            foreach (var f in s)
            {
                var p = f.Auto; var c = p.Command;
                if (previous != p.Phase) html.Append($"{f.Time:F1}s　{p.Label}　 ");
                previous = p.Phase;
                var wheels = f.Engine == Solver.Native ? ",," : FormattableString.Invariant($"{1000 * f.Travel.X:F2},{1000 * f.Travel.Y:F2},{1000 * f.Travel.Z:F2}");
                var other = f.Reference is { } n ? FormattableString.Invariant($"{n.Time:F3},{n.Pos.X:F3},{n.Pos.Y:F3},{n.Pos.Z:F3},{n.Speed:F3},{(n.Landed ? "停稳" : n.End ? n.Failure : "运行")},{Separation(f):F3}") : ",,,,,,";
                csv.WriteLine(FormattableString.Invariant($"{r.Name},{p.Label},{f.Time:F3},{f.Pos.X:F3},{f.Pos.Y:F3},{f.Pos.Z:F3},{f.Speed:F2},{f.Vel.Y:F2},{f.Alpha / Flight.Rad:F2},{f.Bank / Flight.Rad:F2},{p.TargetSpeed:F1},{p.TargetHeight:F2},{p.Offset:F2},{c.Pitch:F3},{c.Roll:F3},{c.Yaw:F3},{c.Thrust:F3},{f.Throttle:F3},{c.Brake},{f.Gear},{f.Hook},{f.Captured},{f.Sink:F2},{f.Engine},{wheels},{other}"));
            }
            html.Append("</small></section>");
        }
        string path = Path.Combine(dir, "index.html");
        File.WriteAllText(path, html.Append("</html>").ToString());
        return path;
    }
}
