using System.Text;
using System.Text.Json;
using static System.FormattableString;

namespace FlightLab;

public static partial class WindReport
{
    const string MultiColumns = ",traffic_vz_mps,min_gap_id,forecast_id,active_conflicts,escape_id,avoid_id,target_x_m,avoid_decision";
    const string AircraftColumns = "run_id,seed,tick,id,x_m,y_m,z_m,vx_mps,vz_mps,bank_rad,step_gap_m,step_fraction,min_gap_m,min_gap_tick,min_gap_fraction,forecast_gap_m,forecast_in_s,conflict,first_alert,first_loss,contact,reference_min_gap_m,reference_contact";

    static void RecordAircraft(StreamWriter file, int runId, WindRun w)
    {
        foreach (var member in w.Traffic!.Group!.Aircraft)
        {
            var p = member.Pose;
            var s = member.State;
            int k = w.Tick;
            file.WriteLine(Invariant($"{runId},{w.Profile.Seed},{k},{member.Id},{p.X:R},{p.Height:R},{p.Z:R},{p.Vx:R},{p.Vz:R},{p.Bank:R},{s.Step.Gap.Metres:R},{s.Step.Gap.Fraction:R},{s.Closest.Gap.Metres:R},{s.Closest.Tick},{s.Closest.Gap.Fraction:R},{s.Forecast.Gap.Metres:R},{s.Forecast.Gap.Fraction * w.Profile.Traffic!.LookaheadSeconds:R},{s.Conflict},{s.FirstAlert?.Tick == k},{s.FirstLoss?.Tick == k},{s.ContactTick == k},{s.ReferenceClosest?.Gap.Metres:R},{s.ReferenceContactTick == k}"));
        }
    }

    static void DescribeGroup(StringBuilder html, WindRun w, bool replayed)
    {
        var plan = w.Profile.Traffic!;
        var t = w.Traffic!;
        html.Append($"风况 {plan.WindSeed}　·　要求 ≥ {plan.RequiredClearanceM:F0} m</small><p>");
        if (replayed) html.Append($"预期接触对照。第二次预警后沿用 {plan.SourceSeed} 的复飞操纵。");
        foreach (var m in t.Group!.Aircraft)
        {
            string alert = m.State.FirstAlert is { } first ? $"第 {first.Tick} 步预警" : "无预警";
            html.Append($"<b>{m.Id} 机</b> {alert}，最小净距 <em>{m.State.Closest.Gap.Metres:F2} m</em>（第 {m.State.Closest.Tick} 步）。");
        }
        if (t.FirstLoss is { } loss) html.Append($"第 {loss.Tick} 步与 {loss.Gap.ObjectId} 机间隔不足。");
        if (t.ContactTick is { } hit) html.Append($"第 {hit} 步接触。");
        if (t.ReferenceClosest is { } other) html.Append($"参考机最小净距 {other.Gap.Metres:F2} m。");
        html.Append("</p><p>");
    }

    static void GroupCharts(StringBuilder html, Flight[] trace)
    {
        var w = trace[^1].Weather!;
        var members = w.Traffic!.Group!.Aircraft;
        for (int i = 0; i < members.Count; i++)
        {
            int k = members[i].State.Closest.Tick;
            if (k < trace[0].Weather!.Tick) continue;
            var zoom = trace.Where(f => Math.Abs(f.Weather!.Tick - k) <= 2 * WindConfig.Hz).ToArray();
            html.Append(Chart(zoom, f => (float)f.Weather!.Traffic!.Group!.Aircraft[i].State.Step.Gap.Metres,
                $"{members[i].Id} 机净距", "m", i == 0 ? "#20649b" : "#a44925", k, (float)w.Profile.Traffic!.RequiredClearanceM));
        }
        // Save exact event frames between the regular 20 Hz plot samples.
        var events = new SortedDictionary<int, string>();
        void Mark(int? tick, string title)
        {
            if (tick is { } k && k >= trace[0].Weather!.Tick) events[k] = title;
        }
        foreach (var m in members)
        {
            Mark(m.State.FirstAlert?.Tick, $"{m.Id} 预警");
            Mark(m.State.Closest.Tick, $"{m.Id} 最近");
        }
        Mark(w.Escape?.Tick, "复飞");
        Mark(w.Avoid?.Tick, "转向");
        Mark(w.Touch?.Tick, "接地");
        Mark(w.Traffic.ContactTick, "接触");
        var frames = trace.Where(f => f.Weather!.Tick % 6 == 0 || events.ContainsKey(f.Weather.Tick) ||
            f == trace[0] || f == trace[^1]).ToArray();
        var data = frames.Select(f => new
        {
            k = f.Weather!.Tick,
            p = new[] { new double[] { f.Pos.X, f.Pos.Y, f.Pos.Z } }.Concat(f.Weather.Traffic!.Group!.Aircraft.Select(m =>
                new[] { m.Pose.X, m.Pose.Height, m.Pose.Z, m.State.Step.Gap.Metres })).Select(v => v.Select(n => Math.Round(n, 2)))
        });
        html.Append("<div class='pass'><b>交会回放</b>　<output></output><div>");
        foreach (var (tick, name) in events)
            html.Append($"<button type='button' data-step='{tick}'>{name}</button>");
        html.Append("<input type='range' aria-label='交会时刻' min='0' step='1' style='width:100%;accent-color:#007668'></div>");
        html.Append("<svg viewBox='0 0 780 218' aria-label='俯视与侧视航迹'></svg>");
        html.Append($"<script type='application/json'>{JsonSerializer.Serialize(data)}</script>");
        html.Append($"""<script type="application/json">{JsonSerializer.Serialize(members.Select(m => m.Id))}</script>""");
        html.Append(Playback);
    }

    const string Playback = """
        <style>.pass{grid-column:1/-1;margin-top:15px}.pass button{margin:6px 6px 0 0;border:1px solid #adc5cc;background:#f1f7f9;color:#184961;border-radius:6px;padding:6px 12px;cursor:pointer}.pass button:hover,.pass button.on{color:white;background:#11695f}.pass svg text{font:14px "Microsoft YaHei",sans-serif}</style>
        <script>
        (()=>{
          const box=document.currentScript.parentElement, json=box.querySelectorAll('script[type="application/json"]');
          const data=JSON.parse(json[0].textContent), ids=['本机',...JSON.parse(json[1].textContent)];
          const svg=box.querySelector('svg'), slider=box.querySelector('input'), buttons=[...box.querySelectorAll('button')];
          const colors=['#007668','#20649b','#b55426','#854aae'];
          slider.max=data.length-1;
          function show(){
            const i=+slider.value,f=data[i], points=f.p;
            buttons.forEach(b=>b.classList.toggle('on',+b.dataset.step===f.k));
            box.querySelector('output').textContent='第 '+f.k+' 步  ·  '+(f.k/120).toFixed(2)+' s  ·  '+points.slice(1).map((v,n)=>ids[n+1]+' '+v[3].toFixed(2)+' m').join('  /  ');
            let drawing='<path d="M390 0V218" stroke="#ccdae1"/>';
            for(let side=0;side<2;side++){
              const offset=390*side, trail=data.slice(Math.max(0,i-30),i+1);
              const project=p=>side?[-p[2],-p[1]]:[p[0],p[2]];
              const all=trail.flatMap(d=>d.p.map(project)), xs=all.map(p=>p[0]),ys=all.map(p=>p[1]);
              const cx=(Math.max(...xs)+Math.min(...xs))/2,cy=(Math.max(...ys)+Math.min(...ys))/2;
              const scale=Math.min(1.45,298/Math.max(1,Math.max(...xs)-Math.min(...xs)),135/Math.max(1,Math.max(...ys)-Math.min(...ys)));
              const xy=p=>{const [x,y]=project(p);return [offset+195+(x-cx)*scale,121+(y-cy)*scale]};
              drawing+='<text x="'+(offset+15)+'" y="22">'+(side?'侧视 · 前进方向向右':'俯视 · 前进方向向上')+'</text>';
              points.forEach((p,n)=>{
                const [x,y]=xy(p),color=colors[n%colors.length], path=trail.map(d=>xy(d.p[n]).join(',')).join(' ');
                drawing+='<polyline fill="none" stroke="'+color+'" stroke-width="2" points="'+path+'"/>';
                drawing+='<circle cx="'+x+'" cy="'+y+'" r="5" fill="'+color+'"/><text x="'+(x+(n?7:-36))+'" y="'+(y+(n===1?16:-7))+'">'+ids[n]+'</text>';
              });
            }
            svg.innerHTML=drawing;
          }
          buttons.forEach(b=>b.onclick=()=>{slider.value=data.findIndex(d=>d.k===+b.dataset.step);show()});
          slider.oninput=show;
          const at=buttons.find(b=>b.textContent==='B 最近')||buttons.at(-1);
          if(at) at.click(); else show();
        })()
        </script></div>
        """;
}
