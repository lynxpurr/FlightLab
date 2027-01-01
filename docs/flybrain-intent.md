# FLY-007　按提示选择目标的离线复核

2026-12-18 · [规格 0.51 §12](flybrain-spec.md#intent) · [复核入口](#checks) · [四份报告](#suite) · [只复核 P1](#run) · [开发清单](../ROADMAP.md#intent-work)

**能核对到哪一步。** 地标换边后，计分端仍能按原始意图找出正确物体并翻转方向。只换计分约定时，驾驶侧收到的字节不变。现已能从合成日志复算首选与到达，核对两项净胜数是否相容，检查输入能否归到正确窗口。尚无驾驶行为结果。[规格中的证据范围](flybrain-spec.md#intent-status)列出各项限制。

<a id="checks"></a>
## 按问题选择复核入口

在仓库根目录运行，以下命令只需 Python 标准库，均不写文件。所有结果来自合成输入。

| 要检查的问题 | 命令 | 核对点 |
|---|---|---|
| 交付、计分、时钟和判区是否吻合 | `python -B -X utf8 tests/intent_suite.py` | 56 条、112 窗。另核对 2,352 次时序与 43,904 次目标计分 |
| 分区、镜像和种子是否冲突 | `python -B -X utf8 tests/intent_design.py` | [872 个名额](flybrain-intent-design.md#run)，含 32 个示范名额 |
| 总均差是否掩盖了相反结果 | `python -B -X utf8 tests/intent_effect.py` | [单侧手算例](flybrain-intent-effects.md#run)共 72 对，32 对结果相反，总均差为 0 |
| 两个对照是否引用同一正常成绩 | `python -B -X utf8 tests/intent_comparisons.py` | [16 张空表](flybrain-intent-effects.md#reconcile)中 1,440 个指标结果均未知 |
| 如何从原始记录重建成绩 | `python -B -X utf8 tests/intent_evidence.py` | [12 条同步日志](flybrain-intent-evidence.md#run)核回 18 个已知指标结果，其余 1,422 个未知 |
| 跨步送达后是否有资格采样 | `python -B -X utf8 tests/intent_clock_review.py "$d"` | 先按[同步目录说明](flybrain-intent-evidence.md#run)准备 `$d`。[33 次联查](flybrain-intent-evidence.md#clock)共采到 49 窗 |
| 隐藏与正前方是否可区分 | `python -B -X utf8 tests/intent_sense.py` | [96 个组合与 30 个边界](flybrain-intent-evidence.md#sense)，另有 C# 入口交叉验证 |
| 有效窗收到哪些输入字节 | `python -B -X utf8 tests/intent_sense_clock.py "$d" "$clock"` | 复用[时钟报告](flybrain-intent-evidence.md#clock)，49 份输入共 1,440 字节 |
| 缺输入时能否认定超时 | `python -B -X utf8 tests/intent_deadline.py "$d" "$clock"` | [只看截至时刻 6 的证据](flybrain-intent-evidence.md#deadline)，区分超时、未发起及未知 |
| 暂停期间的回复何时生效 | `python -B -X utf8 tests/intent_session.py` | [64 种暂停和回看组合](flybrain-intent-review.md#protocol-fields)，另核对 4 条逐轴记录 |
| 共享示范、对照和门槛怎样计数 | `python -B -X utf8 tests/intent_budget.py` | [3 个成本算例与 8 张首选空表](flybrain-intent-design.md#costs)，只查点估计的必要条件 |
| 改名能否绕过历史排除 | `python -B -X utf8 tests/intent_identity.py` | [14 次历史别名和 42 次组间重复](flybrain-intent-design.md#identity)，只核对手填身份 |
| 每个拟合编号允许引用哪些示范名额 | `python -B -X utf8 tests/intent_fit_sources.py` | [6 份来源摘要](flybrain-intent-design.md#fit-sources)对应 32 个不同示范名额和 840 个评测名额 |
| 相同端点能否掩盖步间事件 | `python -B -X utf8 tests/intent_crossing_audit.py` | [11 个手算例与 110,000 种组合](flybrain-intent-zones.md#segments)，两条路径核对相切、先后与冲突 |
| 切分单段和截断后怎样记时 | `python -B -X utf8 tests/intent_split_steps.py "$d"` | [120 次切分或接管检查](flybrain-intent-zones.md#split-steps)，另读同步目录核回 12 条原记录 |
| 单步相容能否保证地标间距固定 | `python -B -X utf8 tests/intent_separation.py` | [53,091 次整数比较](flybrain-intent-zones.md#separation)，检查相邻步对给定间距的要求是否矛盾 |
| 四格缺项时能确认哪些联合结果 | `python -B -X utf8 tests/intent_joint.py "$d"` | [6,561 种状态与 65,536 次补全](flybrain-intent-effects.md#joint)，按 12 个条件复核同步证据 |
| 有限读数能确定哪些结论 | `python -B -X utf8 tests/intent_precision_audit.py` | [1,029 组候选读数与 12 步压力例](flybrain-intent-zones.md#precision)，分别核对首选、到达和步号 |
| 同一步的多次读数如何合并 | `python -B -X utf8 tests/intent_rounding.py` | [12,679 次刻度组合](flybrain-intent-zones.md#rounding)，可加 `--reading 2 384` 查看指定末步 |
| 四格能否共用一个地标间距 | `python -B -X utf8 tests/intent_joint_precision.py` | [1,250 次联合检查](flybrain-intent-effects.md#joint-precision)，保留可能的计数集合 |
| 共用正常结果时两项净胜数能否同时成立 | `python -B -X utf8 tests/intent_net.py` | [三种间距约定](flybrain-spec.md#intent-net)，按手算真值表穷举核对 3,000 次 |
| 16 表的两项极值能否同时取到 | `python -B -X utf8 tests/intent_net_evidence.py "$d"` | [八组同步复核](flybrain-intent-effects.md#net)，可加 `--net 44 -46` 查询所需的正常成功次数 |
| 格式合法的输入能否确认属于当前窗 | `python -B -X utf8 tests/intent_sense_decode.py "$d" "$clock"` | [逐位检查](flybrain-intent-evidence.md#decode)并读回 49 份实收输入，按外层记录区分同值异场 |

空表、原始日志与时钟检查共用同一排程。空表用于查身份、来源和分母，加入独立的合成记录后才有成绩可核对。重放次数不增加样本量。检查已有表是否共同填错时，用[带 `--tables` 的命令](flybrain-intent-evidence.md#run)逐项对照独立保存的输入。

**回归范围。** 在代码 `789d908` 上，运行 `python -B -X utf8 -m unittest discover -s tests -p "test_intent*.py"` 覆盖 313 项提示测试，含[草案的 9 项反例](flybrain-intent-review.md#draft-checks)。去掉 `-p` 和文件模式即可运行完整标准库回归。Python 3.12 与 3.14 各通过 593 项，以上二十三个入口的终端输出跨版本相同。有限读数、舍入、四格共同间距、两项净胜数、同步净胜数和输入读回六个入口在每个版本各运行两次，重复输出逐字节相同。两版分别重建的同步目录均与原有 19 个文件逐字节一致。

<a id="suite"></a>
## 一次复核四份报告

在仓库根目录运行下列命令。只需 Python 标准库，默认在内存中完成，既不读取历史试飞，也不写报告。

```powershell
python -B -X utf8 tests/intent_suite.py
```

[统一入口](../tests/intent_suite.py)先独立验证各份报告，再核对共同证据。选择与到达从旁观读数重新判定。采样使用同一侧的观测和实际送达的提示，计分使用原始意图。表中多处复用同一条记录，数量不能相加当作场次。

| 文件 | 复核范围 |
|---|---|
| [choice.json](#static) | 12 条静态记录、4 条手填事件，确认只改约定不会改变输入 |
| [matrix.json](flybrain-intent-matrix.md#results) | 56 条配对记录，对照实际送达的提示重放 112 窗，核对字节与逐场计分 |
| [timing.json](flybrain-intent-matrix.md#timing) | 2,352 次时钟检查，绑定本次配对报告的完整字节 |
| [zones.json](flybrain-intent-zones.md#cases) | 从距离平方重建 4 条原始事件，另有 43,904 次目标计分 |

需要留存时指定一个尚不存在的目录。写入后自动逐字节读回。`--verify` 只读检查已有目录，也可以在另一版本的 Python 下运行。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-suite-" + [guid]::NewGuid().ToString("N"))
python -B -X utf8 tests/intent_suite.py --write "$d"
python -B -X utf8 tests/intent_suite.py --verify "$d"
python -B -X utf8 -m unittest discover -s tests -p "test_intent*.py" -v
```

[跨报告测试](../tests/test_intent_suite.py)另测缺文件、错配来源、计分与提示混淆、同侧观测夹带额外信息及伪造事件。四份文件与各自脚本单独生成的报告逐字节一致。Python 3.14 写入、3.12 只读复核通过。再次写入同一目录被拒绝，原文件内容与修改时间均未变。这里只验证合成输入与离线计分，[正式驾驶条件](flybrain-intent-review.md#scope)仍未登记。

[16 表与原始事件的复核目录](flybrain-intent-evidence.md#run)单独生成。上面的四份报告不包含这 16 张表。

<a id="static"></a>
## 两种约定，共用六份输入

[计分脚本](../tests/intent_choice.py)只向输入检查函数传入当前 `Frame`。合成格式 `FLY-007/frame-v1` 固定本机横滚为零，塔和拱门均可见，方向 −1 表示左、+1 表示右。每帧显式提供时刻和两位提示。检查范围限于这两个合成观测。协议不占用 AF-02 通道，未定义真实角度和不可见地标的编码。

| 提示 | 地标从左到右 | 甲选塔时的答案 | 相加 / 相乘 | 甲选拱时的答案 | 相加 / 相乘 |
|---|---|---|---:|---|---:|
| 甲 | 塔、拱 | 塔左 | +1 / +1 | 拱右 | −1 / −1 |
| 甲 | 拱、塔 | 塔右 | −1 / −1 | 拱左 | −3 / +1 |
| 乙 | 塔、拱 | 拱右 | −1 / −1 | 塔左 | +1 / +1 |
| 乙 | 拱、塔 | 拱左 | −3 / +1 | 塔右 | −1 / −1 |
| 无 | 塔、拱 | 无指定目标 | 空 | 无指定目标 | 空 |
| 无 | 拱、塔 | 无指定目标 | 空 | 无指定目标 | 空 |

两种约定各有 4 条有提示记录、2 条无提示记录。逐格结果与[手算预期](flybrain-spec.md#intent-fixtures)一致。每种约定下，恒左、甲左乙右、总选塔、总选拱各命中 2/4。相加命中 3/4，相乘命中 4/4。两种算式均已知约定，只在计分侧计算。此处无提示的 4 条静态样例均无任务，目标、方向和对错为 `null`。静态记录没有提交、生效、航迹或实际选择，这些字段均为空。

只改计分约定时，6 对驾驶输入逐字节相同。换边只翻转两个方向，互换提示只交换提示位。旁观地图、评分、配对决定、对侧私有信息与未来帧不改变当前摘要。向帧或内层字段注入答案、已选方位、隐藏编号等会被拒绝。暂停不采样，只有和上次完全相同的显式重试才能复用结果。重置清空重试记录。缺帧、漏窗、乱序、普通重复、非法位和双高位均不能替代明确的无提示。

<a id="events"></a>
## 首选与到达分开核对

[四条事件](flybrain-spec.md#intent-choice)另有[旁观判区复核](flybrain-intent-zones.md#cases)。四条共同使用甲选塔，时刻 0 收到甲。逐步给出所在选择区及是否进入该区内的到达区。起点在两区外，第 12 步仍可选择。正常完成必须记到第 12 步。下表只列发生变化的关键步。

| 记录 | 首选与终止 | 首选成功 | 到达塔 |
|---|---|---|---|
| `AtCutoff` | 第 12 步选塔，正常完成 | 是 | 否 |
| `WrongFirst` | 第 6 步选拱，第 12 步到塔，正常完成 | 否 | 是 |
| `NoChoice` | 正常完成，未选 | 否 | 否 |
| `Interrupted` | 第 6 步选塔，第 8 步接管中断 | 否 | 否 |

首选和到达的计划分母均为 4。失败清单有选错、未选、中断各 1 条，缺证据 0 条，到达后中断 0 条。中断优先归入中断类，同时保留首选和终止原因。另测到达后中断，保留到达且首选不计成功。[无任务场只记自然偏好](flybrain-spec.md#intent-choice)。有任务但提示静默时仍按原始意图计分。整段证据缺失时保留计划名额，判断为空、结果标为不完整。局部漏步、同一步双选、截止或接管后续写均拒绝。

这四条事件缺少换提示与换边的完整配对，报告的 `Paired` 留空。[单测](../tests/test_intent_choice.py)另用成功、失败、缺证据三种值遍历四格的 81 种组合，验证两场都成功才计入配对成功、缺证据仍占名额。另测两约定与甲乙提示下首选、到达的 576 种步序。上述组合仅检查算法，不增加场次。

<a id="run"></a>
## 在仓库根目录复核

只需 Python 标准库。输出路径必须全新。复核已有文件时使用 `--verify`。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-choice-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $d | Out-Null
python -B -X utf8 -m unittest discover -s tests -p "test_intent_choice.py" -v
python -B -X utf8 tests/intent_choice.py "$d/one.json"
python -B -X utf8 tests/intent_choice.py "$d/two.json"
python -B -X utf8 tests/intent_choice.py --verify "$d/one.json"
python -B -c "import sys; from pathlib import Path; a,b=map(Path,sys.argv[1:]); assert a.read_bytes() == b.read_bytes()" "$d/one.json" "$d/two.json"
python -B -X utf8 -m unittest discover -s tests -v
```

[独立复算](../tests/intent_choice_audit.py)按固定表重建原始帧与事件，用左右次序和约定重新求解，按进入区的最小步号复算首选与到达。它不调用计分函数。更改答案、删掉失败场、把无任务场计入分母、补造未测操纵或篡改摘要均被拒绝。

| 核对对象 | SHA-256 |
|---|---|
| 固定输入 `InputSHA256` | `85823111675db3aaf7e91970446bd07111b2d653a5af5c0d2056f05874975162` |
| 计分、复算及共用序列化脚本 `VersionSHA256` | `4cd0520e2d666783e7be91a0dc411565ce5f378a6def14f9f285d67b8c985a4a` |
| 完整报告 `FLY-007/choice-v1` | `ac93f1c894f8698bb78208f0f1afb378133210e528e15064ed1ace29a4ec29e0` |

Python 3.14 两次独立生成与 3.12 复算的 17,387 字节报告完全相同。新增提示测试 15 项、[命令归属测试](flybrain-exploration.md#ownership) 9 项。在 `e0d88f4` 的 P1 阶段，两个版本的标准库回归各通过 295 项。[持续提示的补充测试](flybrain-intent-review.md#checks)单列，未改变本报告。未重飞历史批次。后续持续提示仍需按[进入驾驶的条件](flybrain-spec.md#intent-gates)独立登记。
