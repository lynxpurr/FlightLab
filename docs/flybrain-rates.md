# AF-04　第 23 窗改变判据会怎样

2026-12-16 · [开发筛选条件](flybrain-spec.md#rate-dev) · [观测时长](flybrain-duration.md#decision) · [v6 后的三批复盘](#coverage)

**结论。** 按 `43cb1c2` 写下的顺序，选择第 23 窗、1/256 区间和每秒 1/4 像素进入独立试验。相同时刻只换位置估计，沿用 0.35 像素，T 组无冲突方向会全部开放，甚至比原灰度重心更多。只改用每秒 1/4 像素，灰度重心又会误屏蔽部分冲突方向。两项同时改变才达到筛选要求。比较只覆盖已见 G、T 的等待历史，不预测新布局下的净距。

<a id="fixed"></a>
## 固定第 23 窗

表内每格是**冲突误屏蔽数 / 无冲突开放数**，两项各有 512 条历史。每批每种驾驶各 8 个布局 × 2 个方向 × 64 种相位。原位包含在网格中。两种驾驶的决定窗与状态逐条相同，下列数字只计一次。三个阈值在该窗分别等价于 0.35、0.21875、0.1875 像素。

| 位置估计 | G 原阈值 | T 原阈值 | G 每秒 7/24 | T 每秒 7/24 | G 每秒 1/4 | T 每秒 1/4 |
|---|---|---|---|---|---|---|
| 灰度重心 | 0 / 48 | 0 / 492 | 0 / 0 | 2 / 236 | 0 / 0 | 32 / 92 |
| 1/128 | 0 / 6 | 0 / 512 | 0 / 0 | 0 / 256 | 0 / 0 | 0 / 136 |
| 1/256 | 0 / 0 | 0 / 512 | 0 / 0 | 0 / 256 | 0 / 0 | 0 / 4 |
| 1/512 | 0 / 0 | 0 / 512 | 0 / 0 | 0 / 256 | 0 / 0 | 0 / 2 |

原位的灰度重心与原判据在 T 组开放 6 个无冲突方向，符合 [Early](flybrain-timing-v5.md#results)。入选条件在两批原位分别屏蔽无冲突 4/4 组，冲突均开放。T 全网格无冲突屏蔽 508/512，余下 4 项均为横移 +3/8、纵移 0 的 T07、T08 双向历史。绝对漂移下界分别为 0.18707275390625 和 0.185302734375 像素，上界均超过 0.1875，故未定时开放。1/512 档少两次回退，按筛选顺序仍选较粗的合格档。

## 继续等到能判断

两种速率的 G 组均无需等待。T 组每秒 1/4 像素在 1/128、1/256、1/512 档分别延后 136、4、2 条，均属无冲突，均改为屏蔽。1/128 档在第 24 窗确定 130 条，第 25 窗确定余下 6 条。另两档都只多等一窗。每秒 7/24 像素仅 1/128 档的 4 条未定延至第 32 窗，仍未定并开放。两批均无缺眼或无法估计。未定与缺眼的处理分别见[规格](flybrain-spec.md#rate-dev)。

延迟判断在这批历史上减少了回退。实际等待会改变后续操纵和净距，须用同输入自行确定等待长度的对照另做闭环。0.45 筛选时固定方案已达标，因此 v6 只采用固定第 23 窗判断。

<a id="run"></a>
## 复现与计算成本

从仓库根目录对 v4、v5 归档各执行一次。只读旧记录，输出在 `reports/flybrain/` 的新目录。

```powershell
.\FlyBrain.cmd avoid rates "<v4 批次目录>" "<原 AF-02 批次>"
.\FlyBrain.cmd avoid rates "<v5 批次目录>" "<原 AF-02 批次>"
```

[程序](../tests/AvoidanceRateStudy.cs)先做逐步复算和原位裁剪核对。[区间估计](../tests/AvoidanceRate.cs)只收已送达图像，保留首八窗区间总和及最近八窗的循环缓冲。每批 2,048 条历史，每条 12 项固定、6 项允许延后，写入 `rates.json` 的 `Rows`。分辨率 0 表示灰度重心。按 `Flight`、`OffsetPx`、`VerticalPx`、`Resolution`、`Rule`、`Extend` 唯一定位。读 `Decision` 的决定窗、有符号区间、状态与屏蔽。确定性文件两轮逐字节一致。

| 批次 | rates.json SHA-256 |
|---|---|
| G | `E7720F7D1B1FB0D9CCECF1E7A0ED7C65673B4400FD810A998C0BD35A79053DFF` |
| T | `09C195426978DC289C90E6DD2BC1CF02B34ABF7A0233BE1DD5226BC4B2F3D7B5` |

另用 Python 按相同批次摘要和键读取 [0.43 原表](flybrain-precision.md#run)，用分数重算阈值与首个决定窗，核对 73,728 条决定的区间、状态及屏蔽。[自动检查](../tests/AvoidanceRateChecks.cs)覆盖正负等号、缺眼、边界裁剪、时钟、锁定和截止回退。

`elapsed.json` 在预热后只计前 23 次送达的双眼估计和记忆更新，每批每档 47,104 次。两批两轮本机均值分别为 31.9～33.1、38.1～39.8、46.8～50.2 微秒。1/256 档 P95 为 52.6～55.8 微秒，最大 683 微秒。G、T 分别检查 7,004,758、6,868,880 个搜索框。未计渲染、网络、序列化和调度，无法据此保证整机时延。

<a id="coverage"></a>
## 0.46 复盘　哪些历史会触发延迟

**已见的冲突历史没有触发延迟。** v6 完成后，统一用 1/256 区间和每秒 1/4 像素复核三个批次。第 23 窗未定时，固定方案立即开放方向和水平运动，延后方案继续观察至首个确定窗，最迟第 32 窗回退开放。下表比较的是同一等待轨迹上的判断。v6 的正式结果仍按[原登记](flybrain-rate-v6-plan.md)计分。

| 批次与等待轨迹 | 冲突延迟 | 无冲突延迟 | 无冲突固定开放 | 无冲突延后方案开放 |
|---|---:|---:|---:|---:|
| G · Drift | 0/512 | 0/512 | 0/512 | 0/512 |
| T · Drift | 0/512 | 4/512 | 4/512 | 0/512 |
| Q · Wait | 0/512 | 256/512 | 256/512 | 2/512 |
| 合计 | 0/1,536 | 260/1,536 | 260/1,536 | 2/1,536 |

每行按**一种驾驶**统计，每批每层 4 个布局 × 2 个方向 × 64 个相位。按布局、方向、相位和方案配对，每批 1,024 条历史 × 2 种方案。用分数重算每次决定的阈值，三批共 6,144 对神经与直传的区间、决定窗、状态和屏蔽标记逐项一致。三批共 24 个已见布局，冲突与无冲突各 12 个。镜像、相位、驾驶和逐窗观察均不能增加独立布局数。分层来自各批零横向参考，只在事后统计。

- **原位。** 每种驾驶有 24 个冲突方向，均在第 23 窗开放。24 个无冲突方向中，只有 Q07、Q08 的双向历史触发延迟，分别到第 29、31 窗确定。G、T 的原位都没有延迟。
- **相位网格。** T 的 4 条在第 24 窗确定。Q 的 256 条中，254 条到截止窗前或当窗确定超过，余下 2 条是 Q07 同一相位的镜像。详见[逐窗分布与镜像取整](flybrain-rate-v6.md#grid)。无冲突方向开放不等于已经过度转向。
- **尚缺的证据。** [固定等待的 80 场直传复测](flybrain-wait-cost.md#results)量出了强制多等的代价。没有真实冲突触发等待，就无法用这些记录估计自适应等待对这类冲突的影响。[独立等时对照](#adaptive-replay)已复核等待长度。

<details>
<summary>从核验过的 G、T、Q 归档及三份诊断表复算上表</summary>

按[本页命令](#run)生成两份 `rates.json`，按 [Q 组命令](flybrain-rate-v6.md#waiting)生成 `rate-grid.json` 并做[网格核对](flybrain-rate-v6.md#grid)。核对各报告摘要后，在下例末尾替换六个目录。用 Python 标准库运行。每批依次输出神经和直传各四个计数，顺序与表头相同。

```python
from hashlib import sha256
from pathlib import Path
import json

def counts(archive, report, driver="Neural"):
    raw = (archive / "summary.json").read_bytes()
    routes = (archive / "routes.json").read_bytes()
    trial, data = json.loads(raw), json.loads(report.read_bytes())
    assert data["Format"] == trial["Format"]
    assert sha256(raw).hexdigest().upper() == data["SummaryHash"]
    assert sha256(routes).hexdigest().upper() == trial["RoutesHash"]
    layer = {r["Name"]: r["Conflict"] for r in json.loads(routes)["Runs"]}
    suffix = "Wait" if "Grid" in data else "Drift"
    flights = {f for f in layer if f.endswith(f"-{driver}-Full-{suffix}")}
    assert len(flights) == 16
    pairs = {}
    if "Grid" in data:
        assert data["LimitPxPerSecond"] == .25
        for p in data["Grid"]:
            s = p["Series"]
            if s["Resolution"] == 256 and s["Flight"] in flights:
                key = (s["Flight"], p["OffsetPx"], p["VerticalPx"])
                assert key not in pairs
                pairs[key] = [s["Readings"][0], s["IfWaiting"]]
    else:
        for r in data["Rows"]:
            if r["Driver"] == driver and r["Resolution"] == 256 and r["Rule"] == "Quarter":
                assert r["Flight"] in flights and layer[r["Flight"]] == r["Conflict"]
                key = (r["Flight"], r["OffsetPx"], r["VerticalPx"])
                pair = pairs.setdefault(key, [None, None])
                assert pair[r["Extend"]] is None
                pair[r["Extend"]] = r["Decision"]
    phases = range(-4, 4)
    assert set(pairs) == {(f, x/8, y/8) for f in flights for x in phases for y in phases}
    assert all(all(p) for p in pairs.values())
    assert all(a["Window"] == 23 and 23 <= b["Window"] <= 32 for a, b in pairs.values())
    assert all((a["State"] == "Uncertain") == (b["Window"] > 23) for a, b in pairs.values())
    hazard = [p for (f, x, y), p in pairs.items() if layer[f]]
    clear = [p for (f, x, y), p in pairs.items() if not layer[f]]
    assert len(hazard) == len(clear) == 512
    assert all(a["State"] == "BelowOrEqual" for a, b in hazard)
    return (sum(b["Window"] > 23 for a, b in hazard), sum(b["Window"] > 23 for a, b in clear),
            sum(not a["Suppressed"] for a, b in clear), sum(not b["Suppressed"] for a, b in clear))

for batch, src, table in [
    ("G", r"<G 原归档目录>", r"<G 诊断输出目录>/rates.json"),
    ("T", r"<T 原归档目录>", r"<T 诊断输出目录>/rates.json"),
    ("Q", r"<Q 原归档目录>", r"<Q 诊断输出目录>/rate-grid.json"),
]:
    print(batch, *(counts(Path(src), Path(table), d) for d in ("Neural", "Direct")))
```

</details>

<a id="adaptive-replay"></a>
## 开发验证　两条独立等待路径

先运行[原有诊断](#run)和 [Q 等待网格](flybrain-rate-v6.md#waiting)，或使用已核对的同批次输出。下例的 `$g`、`$t`、`$q`、`$af02` 指原始批次目录。其余变量指 JSON 文件，`$gNew` 等取对应命令末行输出的新路径。

```powershell
.\FlyBrain.cmd avoid adaptive $g $af02
.\FlyBrain.cmd avoid adaptive $t $af02
.\FlyBrain.cmd avoid adaptive $q $af02
python -B tests/avoid_adaptive.py --G $g $gRates $gNew --T $t $tRates $tNew --Q $q $qGrid $qNew
```

[复算器](../tests/AvoidanceRateReplay.cs)先从归档逐步核对 G 480 场、T 672 场、Q 768 场，包括零横向参考与分层。每种驾驶、布局、方向及双轴相位各建两份等待状态。观察端逐窗重绘，原位核对后用原图。每条路径到自身决定为止，保存区间、失效、决定、实际屏蔽和开销。旧表只由[独立脚本](../tests/avoid_adaptive.py)读取，按批次摘要与完整相位键配对，重新比较每个区间，核对 G/T 首末决定和 Q 截至决定的所有读数。

2026-12-16 本机核对 6,144 对，完全复现[分层表](#coverage)。原位 Q07、Q08 两方向、两驾驶均分别在第 29、31 窗决定。等时对照全部开放。每种驾驶 Q 组有 4 条历史等到第 32 窗，其中 2 条确定屏蔽，2 条未定回退。固定历史到决定为止，不能据此改算闭环成绩。

| 实例 | 历史数 | 送达次数 | 单窗平均 / P95 / 最大（微秒） | 每条历史平均累计（微秒） |
|---|---:|---:|---:|---:|
| 开发策略 | 6,144 | 144,440 | 43.8 / 64.3 / 985.0 | 1,029.8 |
| 等时对照 | 6,144 | 144,440 | 43.2 / 63.7 / 484.6 | 1,016.0 |
| 开发策略中第 32 窗决定 | 8 | 256 | 48.0 / 89.5 / 101.3 | 1,537.4 |
| 等时对照中第 32 窗决定 | 8 | 256 | 48.5 / 86.4 / 93.9 | 1,552.9 |

每批每个实例先预热一条原位历史。用单调时钟包围单次送达调用，含图像估计与判据，不含重绘、日志、物理或神经读出。P95 取升序第 `ceil(0.95 N)` 项。按当前线程托管分配量，每份实例初始化 336 字节，送达至锁定累计另分配 64 字节，最晚路径相同。此数不含栈、输入图像和观察端留存的表格，也不代表进程峰值。末两行是前两行的子集，不能用于推断实时性或冲突中的等待代价。
