"""Build a local free-1 report from completed flights and a matching axis sweep."""

import argparse
from html import escape
import json
import math
from pathlib import Path
import re
import sys

GAINS = [0, 1, 4, 8, 16]
COLORS = ["#556573", "#057766", "#8b5baf", "#0d62b3", "#b7490b"]
CASES = {"free-right": "右倾慢速", "free-left": "左倾快速", "free-high": "仅偏高"}
AXES = ["Pitch", "Roll", "Yaw", "Thrust"]
LABELS = ["俯仰", "滚转", "偏航", "油门"]
FRACTIONS = [0.05, 0.1, 0.25, 0.5, 0.75, 1.0]


def check(ok, why):
    if not ok:
        raise ValueError(why)


def trajectory(root, row, gain):
    path = root / (row["Id"] + ".jsonl")
    heights, active, previous = [], [0] * 4, None
    spikes = nonzero = clips = 0
    zero = []
    with path.open(encoding="utf8") as f:
        for n, line in enumerate(f):
            r = json.loads(line)
            w, b = r["Window"], r["Brain"]
            check(
                r["Gain"] == gain
                and w["Seq"] == n
                and w["Tick"] == n * 6
                and w["BrainSteps"] == 500
                and r["EndTick"] == min(6 * n + 6, row["Tick"]),
                "Invalid control clock",
            )
            check(previous is None or previous == w["Observation"], "Discontinuous observation")
            previous = r["Next"]
            counts = b["Counts"]
            check(
                len(counts) == 8
                and all(type(c) is int and 0 <= c <= 23 for c in counts)
                and sum(counts) <= b["Spikes"]
                and not w["Applied"]["Brake"],
                "Invalid readout",
            )
            moved = False
            for i, key in enumerate(AXES):
                raw = 0.0002 * (20 * (counts[2 * i] - counts[2 * i + 1]))
                applied = w["Applied"][key]
                check(
                    w["Raw"][i] == raw
                    and math.isclose(applied, min(1, max(-1, gain * raw)), abs_tol=1e-7),
                    "Wrong spike to action transform",
                )
                active[i] += applied != 0
                moved |= applied != 0
                clips += abs(raw * gain) > 1
            nonzero += moved
            spikes += b["Spikes"]
            heights.append(r["Position"][1])
            zero.append(r["Zero"])
            check(math.isclose(600 - previous[0], heights[-1], abs_tol=0.0001), "Wrong next height")
            if gain == 0:
                check(r["Position"] == r["Zero"], "Mute and Z diverged")
    check(
        len(heights) == row["Windows"] == (row["Tick"] + 5) // 6
        and active == row["Active"]
        and 0 < row["Tick"] <= 3600
        and (row["Tick"] == 3600 or row["StopReason"] is not None)
        and nonzero == row["Nonzero"]
        and clips == row["ClippedAxes"]
        and spikes == row["Spikes"]
        and heights[-1] == row["HeightM"]
        and zero[-1][1] == row["ZeroHeightM"],
        "Inconsistent free summary",
    )
    return heights, zero


def panel(root, case, rows):
    id_ = case["Id"]
    heading = CASES[id_]
    initial = 600 + case["DeltaHeightM"]
    lines = []
    body = ""
    reference = None
    for gain in GAINS:
        r = rows[f"{id_}-{gain}x"]
        heights, zero = trajectory(root, r, gain)
        if gain == 0:
            reference = zero
        check(zero == reference[: len(zero)], "Different Z trajectory")
        lines.append([initial] + heights)
        body += f"<tr><th>{gain}×</th><td>{r['HeightM']:.1f}</td><td>{r['MaxDistanceM']:.1f}</td>"
        body += "".join(f"<td>{x}</td>" for x in r["Active"])
        body += f"<td>{r['Nonzero']} / {r['Windows']}</td></tr>"
    low = 10 * math.floor((min(600, min(map(min, lines))) - 3) / 10)
    high = 10 * math.ceil((max(600, max(map(max, lines))) + 3) / 10)

    def y(h):
        return 224 - 200 * (h - low) / (high - low)

    svg = f'<svg role="img" aria-label="{heading}，五条高度曲线" viewBox="0 0 840 266">'
    for t in range(0, 31, 5):
        x = 65 + t * 25
        svg += f'<path d="M{x} 24v200" stroke="#d9e3e8"/><text x="{x}" y="249" text-anchor="middle">{t}s</text>'
    for h in sorted({low, 600, high}):
        svg += f'<path d="M65 {y(h)}h750" stroke="#a7b7bf" stroke-dasharray="4 4"/><text x="55" y="{y(h) + 5}" text-anchor="end">{h}</text>'
    for gain, c, line in zip(GAINS, COLORS, lines):
        pts = " ".join(f"{65 + 1.25 * t:.2f},{y(h):.2f}" for t, h in enumerate(line))
        svg += f'<polyline class="g{gain}" stroke="{c}" points="{pts}" fill="none" stroke-width="2.6"><title>{gain}× · {line[-1]:.1f} m</title></polyline>'
    return f"""<article><h2>{heading}</h2>
    <p>起始高度 {initial} m　空速 {100 + case["DeltaAirspeedMps"]} m/s　航向偏差 {case["HeadingDeg"]}°　坡度 {case["BankDeg"]}°</p>
    {svg}</svg><div><table><tr><th>增益</th><th>末高 m</th><th>最大间距 m</th><th>俯仰</th><th>滚转</th>
    <th>偏航</th><th>油门</th><th>非零窗 / 总窗</th></tr>{body}</table></div></article>"""


def sensitivity(sweep):
    rows = sweep["rows"]
    seeds = sweep["seeds"]
    check(
        len(rows) == 49 and seeds == list(range(75301, 75306)) and rows[0]["name"] == "neutral",
        "Sweep size",
    )
    for r in rows:
        check(r["strength"] == 600 and [t["seed"] for t in r["trials"]] == seeds, "Sweep parameters")
        for trial in r["trials"]:
            c = trial["count"]
            check(
                len(trial["digests"]) == 20
                and len(c) == 8
                and len(trial["actions"]) == 4
                and all(
                    math.isclose(0.004 * (c[2 * i] - c[2 * i + 1]), u, abs_tol=1e-9)
                    for i, u in enumerate(trial["actions"])
                ),
                "Inconsistent sweep readout",
            )
    neutral = [t["actions"][0] * 100 / 20 for t in rows[0]["trials"]]
    grid = "<tr><th>驱动</th>" + "".join(f"<th>{f:.0%}</th>" for f in FRACTIONS) + "</tr>"
    for i, name in enumerate(AXES):
        for sign, symbol in [(1, "+"), (-1, "-")]:
            grid += f"<tr><th>{LABELS[i]} {symbol}</th>"
            trials = [r for r in rows if r["name"] == name.lower() + symbol]
            check([r["fraction"] for r in trials] == FRACTIONS, "Sweep levels")
            for r in trials:
                correct = sum(t["actions"][i] * sign > 0 for t in r["trials"])
                check(correct == r["correct"], "Wrong signed count")
                grid += f'<td style="background:rgba(4,152,125,{0.06 * correct})">{correct} / 5</td>'
            grid += "</tr>"
    return f"""<article><h2>独立刺激测试 · 目标轴方向正确的次数</h2>
        <p>每次从静息态开始，5 个种子各运行 1 秒。列标题表示归一化输入幅度。动作总和为零或反向均不计入。未扣除中性输入的偏置。</p>
        <div><table>{grid}</table></div><p>中性输入下的平均俯仰指令，按种子顺序为
        {"、".join(f"{v:+.2f}%" for v in neutral)}。负值表示低头。</p></article>"""


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("batch", type=Path)
    parser.add_argument("sweep", type=Path, nargs="?")
    args = parser.parse_args()
    m = json.loads((args.batch / "summary.json").read_bytes())
    check(not (args.batch / "index.html").exists(), "An existing report will not be overwritten")
    check(
        m["Format"] == "free-1"
        and m["Status"] == "complete"
        and m["Scored"] is False
        and m["Engine"] == "Native"
        and m["Seed"] == 75280
        and m["StrengthHz"] == 600
        and m["Gains"] == GAINS
        and [r["Id"] for r in m["Cases"]] == list(CASES),
        "Unexpected batch",
    )
    for c, initial in zip(m["Cases"], [(32, -8, 16, 12), (-32, 8, -16, -12), (32, 0, 0, 0)]):
        check(
            (c["DeltaHeightM"], c["DeltaAirspeedMps"], c["HeadingDeg"], c["BankDeg"]) == initial,
            "Unexpected initial condition",
        )
    local_sweep = args.batch / "sensitivity.json"
    if args.sweep or local_sweep.exists():
        s = json.loads((args.sweep or local_sweep).read_bytes())
    else:
        sys.path.insert(0, str(Path(__file__).resolve().parent))
        from axis_check import measure

        s = measure(True)
    check(
        all(
            re.fullmatch("[0-9a-f]{64}", m[k]) and m[k] == s["profile"][k.lower()]
            for k in ("Model", "Mapping")
        ),
        "Build or mapping differs",
    )
    rows = {r["Id"]: r for r in m["Rows"]}
    check(len(rows) == len(m["Rows"]) == 15, "Missing flights")
    panels = "".join(panel(args.batch, c, rows) for c in m["Cases"])
    inputs = "".join(
        f'<input type="checkbox" id="s{g}" checked><label for="s{g}" style="color:{c}">{g}×</label>'
        for g, c in zip(GAINS, COLORS)
    )
    css = "".join(f"#s{g}:not(:checked) ~ article .g{g} {{display:none}}" for g in GAINS)
    html = (
        """<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
    <title>FlightLab · 自由试飞</title><style>
    body{background:#f2f6f8;color:#173346;margin:0;font:16px/1.65 system-ui,sans-serif;font-variant-numeric:tabular-nums}
    main{max-width:1020px;margin:auto;padding:32px 4vw}article,header{padding:20px 28px;border-radius:16px;margin:20px 0;background:white}
    header{background:#122f41;color:white}h1,h2{margin:6px 0}h2{font-size:22px}small{color:#70ecd3}
    svg{width:100%;fill:#496174;font-size:14px}div{overflow:auto}table{width:100%;border-collapse:collapse;white-space:nowrap}
    th,td{text-align:right;padding:9px;border-bottom:1px solid #dce7ed}th:first-child{text-align:left}
    label{font-weight:700;cursor:pointer;padding:8px 14px 8px 4px}input{accent-color:#006956}footer{overflow-wrap:anywhere;font-size:13px}
    @media print{article{break-inside:avoid}}
    """
        + css
        + """</style><main><header><small>FLIGHTLAB　 /　 FLYBRAIN A1　 ·　 NATIVE</small>
    <h1>自由试飞与弱信号检查</h1><p>3 种初态 × 5 档读出增益。单种子 75280，刺激上限增量 600 Hz，不计分。</p>
    <p>0 倍时网络继续放电，飞机执行零动作。间距是与同初态零输入飞机的三维距离。四轴列分别统计非零操纵的窗口数，每窗 50 ms。</p></header>
    <strong>切换高度曲线（米）　</strong>"""
        + inputs
        + panels
        + sensitivity(s)
        + f"""
    <footer>探索性记录，不能用于正式平飞计分或证明训练效果。<br>模型 {escape(m["Model"])}<br>映射 {escape(m["Mapping"])}</footer></main></html>"""
    )
    if not args.sweep and not local_sweep.exists():
        with local_sweep.open("x", encoding="utf8") as f:
            json.dump(s, f, allow_nan=False)
    with (args.batch / "index.html").open("x", encoding="utf8") as f:
        f.write(html)
    print(args.batch / "index.html")


if __name__ == "__main__":
    main()
