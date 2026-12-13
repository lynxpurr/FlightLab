using FlightLab;
using System.Text.Json;

static class LevelPage
{
    public static string Render(LevelSuite suite, LevelSummary summary, List<List<LevelAxes>> traces,
        List<double> latency, string mode)
    {
        latency.Sort();
        double Percentile(double p) => latency[(int)Math.Ceiling(p * latency.Count) - 1];
        var data = new
        {
            summary.Groups, summary.Episodes, Traces = traces,
            Cases = suite.Cases.Select(c => new { c.Id, c.WindTicks, Diagnostic = suite.Diagnostic(c.Id) }),
            suite.Seeds, suite.PhysicsHz, suite.Duration, suite.ScoreAfter, suite.FinalLimit, suite.MinTotal, suite.MinPerCase,
            P50 = Percentile(.5), P95 = Percentile(.95)
        };
        return $$$"""
<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>FLY-001 · 平飞恢复对照</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#f2f5f6;color:#153344;font:15px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
main{width:min(1100px,94%);margin:32px auto}h1,h2,p{margin:6px 0}h1{font-size:clamp(26px,4vw,38px)}h2{font-size:19px}
section,article{background:white;border-radius:14px;padding:18px;margin-top:16px;border:1px solid #d9e4e6}
header,nav,.grid{display:flex;gap:14px;align-items:center;flex-wrap:wrap}header{justify-content:space-between}
article{flex:1;min-width:145px;margin:12px 0 0}article strong{display:block;font-size:28px;color:#075f61}
small,p{color:#536977}a{color:#056969}button,select{background:white;color:inherit;border:1px solid #aec4c9;border-radius:6px;cursor:pointer;padding:5px 9px;font:inherit}
table{border-collapse:collapse;width:100%;text-align:right;white-space:nowrap}td,th{padding:8px 12px;border-bottom:1px solid #dfebed}
th:first-child,td:first-child{text-align:left}.scroll{overflow:auto}tr.selected{background:#edf6f6}
.good,.R{color:#006a64}.bad,.Z{color:#a6491d}.charts{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(380px,100%),1fr));gap:12px;margin:18px 0}
svg{display:block;width:100%;background:#f9fbfc;border-radius:8px}svg text{font:12px system-ui;fill:#455762}
footer{margin-top:20px}#links{margin:12px 0}b{font-weight:650}
</style>
<main>
<header><div><b>FLIGHTLAB　/　FLY-001　·　level-v1</b><h1>平飞恢复对照</h1></div>
<nav><a href="manifest.json">运行清单</a><a href="suite.json">配置</a><a href="episodes.csv">回合表</a><a href="summary.json">完整指标</a></nav></header>
<p>Z 组保持零输入，R 组用手写反馈控制。两组保留飞机自稳，均未调用神经模型。固定种子用于配对，重复轨迹不增加独立样本量。</p>
<div id="cards" class="grid"></div>
<section>
<h2>用例通过数</h2><p id="gate"></p>
<div class="scroll"><table id="matrix"></table></div>
</section>
<section>
<nav><h2>逐回合对照</h2><label>引擎 <select id="engine"></select></label><label>用例 <select id="scenario"></select></label><label>种子 <select id="seed"></select></label></nav>
<p><b class="Z">━ Z 零输入</b>　<b class="R">━ R 规则控制</b>　蓝底为横风，绿底为评分段，虚线为末窗 RMSE 上限的正负值。横轴为仿真秒，每半秒取样显示，判定使用全部物理帧。</p>
<div id="charts" class="charts"></div>
<div class="scroll"><table id="detail"></table></div>
<p id="links"></p><small>误差按目标减实际计算。持续达标时间从四项瞬时误差均进入末窗限值且此后保持的第一帧算起。</small>
</section>
<footer><p id="timing"></p><code>run.cmd level {{{mode}}}</code>　·　<code>run.cmd level-replay "&lt;本批次目录&gt;"</code></footer>
</main>
<script>
const d={{{JsonSerializer.Serialize(data, LevelLog.Json)}}};
const el=id=>document.getElementById(id), opts=values=>values.map(v=>'<option>'+v+'</option>').join('');
const rate=g=>g.Tally.Passed+'/'+g.Tally.Total;
el('cards').innerHTML=d.Groups.map(g=>`<article><b>${g.Engine} · ${g.Group==='Z'?'Z 零输入':'R 规则控制'}</b><strong>${rate(g)}</strong><span class="${g.Tally.MeetsTarget?'good':'bad'}">${g.Tally.MeetsTarget?'达到任务线':'未达任务线'}</span></article>`).join('');
el('gate').textContent=`每组至少通过 ${d.MinTotal} 回合，每个正式用例至少通过 ${d.MinPerCase}/${d.Seeds.length}。trim 单列。选择用例查看下方曲线。`;
el('engine').innerHTML=opts([...new Set(d.Groups.map(g=>g.Engine))]);
el('scenario').innerHTML=opts(d.Cases.map(c=>c.Id)); el('scenario').value='mixed1';
el('seed').innerHTML=opts(d.Seeds);
const axes=['HeightM','AirspeedMps','HeadingDeg','BankDeg'], labels=['高度 m','空速 m/s','航向 °','坡度 °'];
const tMax=d.Duration/d.PhysicsHz,x=s=>46+400*s/tMax;
function plot(c,rows,key,i){
 const limit=d.FinalLimit[key], series=rows.map(r=>d.Traces[d.Episodes.indexOf(r)].map(v=>v[key]));
 const top=Math.ceil(Math.max(limit,...series.flat().map(Math.abs))*1.15), y=v=>86-64*v/top;
 const band=(a,b,fill)=>`<rect x="${x(a/d.PhysicsHz)}" y="16" width="${x(b/d.PhysicsHz)-x(a/d.PhysicsHz)}" height="140" fill="${fill}"/>`;
 return `<div><b>${labels[i]}</b><svg viewBox="0 0 470 184" role="img" aria-label="${labels[i]}误差">
 ${c.WindTicks?band(...c.WindTicks,'#dceaf8'):''}${band(d.ScoreAfter,d.Duration,'#dbf2e9')}
 ${[-top,0,top].map(v=>`<text x="38" y="${y(v)+4}" text-anchor="end">${v}</text><path d="M46 ${y(v)}h400" stroke="#cbdcde"/>`).join('')}
 ${[-limit,limit].map(v=>`<path d="M46 ${y(v)}h400" stroke="#67808b" stroke-dasharray="4 4"/>`).join('')}
 ${[0,5,10,15,20,25,30].map(s=>`<text x="${x(s)}" y="174" text-anchor="middle">${s}</text>`).join('')}
 ${series.map((points,j)=>`<polyline fill="none" stroke="${j?'#006a64':'#ba501d'}" stroke-width="2.3" points="${points.map((v,n)=>x(n/2)+','+y(v)).join(' ')}"/>`).join('')}</svg></div>`;
}
function draw(){
 const c=d.Cases.find(v=>v.Id===el('scenario').value);
 const rows=d.Episodes.filter(r=>r.Id.Engine===el('engine').value && r.Id.Case===c.Id && r.Id.Seed===Number(el('seed').value));
 el('matrix').innerHTML='<tr><th>初态</th>'+d.Groups.map(g=>`<th>${g.Engine} · ${g.Group}</th>`).join('')+'</tr>'+
 d.Cases.map(v=>`<tr class="${v===c?'selected':''}"><td><button>${v.Id}</button>${v.Diagnostic?'　诊断':''}</td>${d.Groups.map(g=>`<td>${v.Diagnostic?g.Tally.TrimPassed:g.Tally.ByCase[v.Id]} / ${d.Seeds.length}</td>`).join('')}</tr>`).join('');
 el('matrix').querySelectorAll('button').forEach(b=>b.onclick=()=>{el('scenario').value=b.textContent;draw();el('engine').scrollIntoView({block:'center'})});
 el('charts').innerHTML=axes.map((a,i)=>plot(c,rows,a,i)).join('');
 el('detail').innerHTML='<tr><th>组别</th><th>结果与首因</th>'+labels.map(l=>'<th>'+l+' RMSE</th>').join('')+'<th>持续达标起点</th></tr>'+
 rows.map(({Id,Score:s})=>`<tr><td>${Id.Group}</td><td>${s.Passed?'通过':s.Failure+' @ '+s.FailedAt+' 步'}</td>${axes.map(a=>`<td>${s.Rmse?s.Rmse[a].toFixed(3):'—'}</td>`).join('')}<td>${s.SettledAt?(s.SettledAt/d.PhysicsHz).toFixed(2)+' s':'—'}</td></tr>`).join('');
 el('links').innerHTML=rows.map(({Id:id})=>`<b>${id.Group}</b>　<a href="${id.Folder}/state.csv">逐步记录</a>　<a href="${id.Folder}/windows.jsonl">决策窗口</a>`).join('　　 ');
}
el('timing').textContent=`本地控制函数耗时 P50 ${(d.P50*1000).toFixed(2)} µs，P95 ${(d.P95*1000).toFixed(2)} µs。未计物理和文件写入。神经推进步数为零。`;
document.querySelectorAll('select').forEach(s=>s.onchange=draw);draw();
</script>
</html>
""";
    }
}
