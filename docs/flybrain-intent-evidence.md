# FLY-007　从合成交付日志与距离读数复核成绩

2026-12-18 · [规格和 12 行手算表](flybrain-spec.md#intent-evidence) · [排程与联合复核](flybrain-intent-effects.md#reconcile) · [联合净胜数](flybrain-intent-effects.md#net) · [字节归属](#decode) · [登记草案评审](flybrain-intent-review.md#scope)

**这项检查能发现什么。** 在开发区甲选塔的两个对照中，同时把正常 AL 与 AR 的首选成败对调。两张表仍然相互吻合，正常成功总数也没变。查看原始读数就能发现 AL 在第 12 步先选塔，AR 在第 6 步先选拱、第 12 步才到塔。新复核会指出冲突场次与指标。

**当前时钟范围。** 本目录只接受同步的发出、接收与采样记录。原有[跨步时钟检查](flybrain-intent-matrix.md#timing)单独重放另一组例子，不会改变本目录的成绩。[跨步联查](#clock)复用本目录中已通过复核的五条日志，另存时钟报告。

<a id="run"></a>
## 运行与只读复核

在仓库根目录运行，只用 Python 标准库。默认在内存中从合成记录重建 16 张表。通过标记表示记录和结果一致，不能证明驾驶效果。

```powershell
python -B -X utf8 tests/intent_evidence.py
python -B -X utf8 -m unittest discover -s tests -p "test_intent_evidence*.py" -v
```

留存时指定新目录。写入完成后自动重读和复算。`--verify` 从原始读数开始核对整个目录。`--tables` 可以单独把已有的 16 张表与手算样例核对。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-evidence-" + [guid]::NewGuid().ToString("N"))
python -B -X utf8 tests/intent_evidence.py --write "$d"
python -B -X utf8 tests/intent_evidence.py --verify "$d"
python -B -X utf8 tests/intent_evidence.py --tables "$d/tables"
```

| 文件 | 如何使用 |
|---|---|
| `evidence.json` | 840 个名额的原始合成记录。无记录的名额显式保留 |
| `tables/*.json` | 按分区、约定、对照和指标分开的 16 张表，保留共同的正常记录 |
| `comparisons.json` | [联合复核报告](flybrain-intent-effects.md#reconcile)。可用原有 `tests/intent_comparisons.py --tables "$d/tables" --verify "$d/comparisons.json"` 复核表间一致性 |
| `audit.json` | 逐场首选、到达、终止、采样字节摘要及实收对照计数。包含原始输入和联合报告的规范化摘要 |

若另用同一排程的合成样例，给生成和复核命令都加上 `--source <独立保存的合成记录路径>`。默认以[手算表](flybrain-spec.md#intent-evidence)为准。若直接拿待查目录自己的输入作基准，就失去了识别整套替换的能力。原始行和计分行可重排，步序和窗序必须保持。

<a id="method"></a>
## 如何从记录核回成绩

1. [排程](../tests/intent_schedule.py)规定名额及提示来源。正常按原始提示交付，打乱按所在方向的指定格交付。静默和无任务都交付 00。只有静默保留原始任务。每个场次名绑定分区、组、方向、约定、拟合编号、条件和格。
2. [记录复核](../tests/intent_evidence.py)检查每窗的发出、接收、采样和指定来源。只有尚有可执行物理步的窗口才采样。正常 12 步采时刻 0、6 两窗，第 6 步接管只采时刻 0。独立拼出允许的当前帧并核对采样器实际返回的字节。驾驶输入没有名额、约定、旁观读数、目标、成绩或后续帧。
3. [端点判区](flybrain-intent-zones.md#cases)先将距离平方变为逐步事件，再按原始意图和约定计分。另一条路径直接在两个距离序列中找最早进入选择区和最早到达指定目标的步，核对首选、时刻、终止及两项结果。首选成功要求正常结束。已到达后接管保留到达。
4. 将每一个已知或未知的指标结果与表中所有引用核对。同时检查 16 表的名额、来源、分母和共用记录。即使原始读数的变化不影响成绩，也须与独立保存的输入一致。

<a id="results"></a>
## 手算与实测

| 项目 | 结果 |
|---|---|
| 计划名额 | 840 个，含有任务 720 个、无任务 120 个 |
| 合成日志 | 12 条、23 个窗口。另有 828 个名额无记录 |
| 有任务记录 | 10 条有完整交付，其中 1 条整段距离缺失。其余 9 条中首选成功 3 条，到达 4 条，含到达后接管 1 条 |
| 无任务记录 | 选塔、选拱各 1 条，另有 118 个名额无证据 |
| 成绩引用 | 1,440 个指标结果中已知 18 个、未知 1,422 个。正常记录在两个对照中共用，1,920 行里已知 28 行 |

**区分计划和实收。** 以开发区甲选塔、正常对打乱为例。`comparisons.json` 的 `Pairs.Changed` 是按预定交付计算的 24 对。`audit.json` 的 `Receipts` 要求双方均有经过核对的交付日志。48 对中，44 对双方均缺、2 对仅正常有日志、1 对实际改变、1 对实际未变。全部对照合计 4 对能比较实收，3 对改变、1 对未变。正常记录可被多个对照引用。

整场记录缺失用 `Record: null`，只有距离整段缺失用 `Distances: null`。后一种情况仍可复核交付。两种情况都保留计划分母，有任务的首选与到达均未知。若日志和距离完整，正常结束仍未选择才可计为已知的未选择。任何一侧缺成绩时，按[缺失范围](flybrain-intent-effects.md#results)处理，点估计与方差留空。

[15 项记录测试](../tests/test_intent_evidence.py)和[4 项文件测试](../tests/test_intent_evidence_io.py)覆盖共同错填、错源、额外输入、跨窗、终止后续写、距离缺失、采样后篡改、同分不同原始读数和报告替换。两次独立生成及 Python 3.12 与 3.14 的复算中，19 个文件共 1,103,195 字节，逐文件完全相同。重复写入被拒绝，原文件字节与修改时间均未变。

| 文件 | 字节数 | 原始文件 SHA-256 |
|---|---:|---|
| `evidence.json` | 222,204 | `1875c7e154028766da08a7a42692ffa9249569d58c15bc85c0bcc916ab14c546` |
| `comparisons.json` | 65,689 | `ff0d3062fd6cd694e864d51efee260b710238c2b2c4dafab598fbf8a4b9f7b4e` |
| `audit.json` | 8,390 | `24c60775e0aa2e24bfec5fda0a93a72d750c91fd6706809c42d09d53c06a6703` |

**重复复核开销。** 每次调用 `assess` 都从指定清单重新核对一次排程，16 张表共用本次核对结果。各表的名额、来源和提示列表分别复制，避免改一行时连带改动另一张表。重复调用会重新核对清单。相同输入下，两次独立生成和跨版本复算的全部 19 个文件与优化前逐字节一致。

下表是同机 Python 3.14 的 5 次调用中位数，计时只含内存中的 `assess`，不含启动、构造样例与读写。数值只用于定位重复工作。

| 操作 | 排程核对次数 | 优化前 | 优化后 |
|---|---:|---:|---:|
| 由记录生成 16 表并核对 | 33 → 1 | 532.7 毫秒 | 87.7 毫秒 |
| 核对已有 16 表与记录 | 17 → 1 | 313.6 毫秒 | 74.2 毫秒 |

终端的 `EvidenceSHA256` 对原始记录按名额排序、规范化后计算，本例为 `aefb0ff16c037d6c84bf03cbb560771b4aa513a29e45c6959f55fec003628ea0`。所有数字只描述手填的合成检查，未采集真实布局、训练或接入模型。

<a id="clock"></a>
## 跨步送达时，哪些窗口确实采到了输入

沿用[上面的 `$d`](#run)，须为按默认手算表保存的同步目录。[联查工具](../tests/intent_clock_review.py)先把完整目录与独立手算样例核对，随后读取这次核对过的记录。第一条命令仅输出计数。留存报告时在目录外指定新文件，已有路径不会被覆盖。

```powershell
python -B -X utf8 tests/intent_clock_review.py "$d"
$clock = "$d-clock.json"
python -B -X utf8 tests/intent_clock_review.py "$d" --write "$clock"
python -B -X utf8 tests/intent_clock_review.py "$d" --verify "$clock"
python -B -X utf8 -m unittest discover -s tests -p "test_intent_clock_review.py" -v
```

[§12.4.8](flybrain-spec.md#intent-clock-review)只改变第二窗的发出时刻和延迟。每次重放都重置接收器，按物理时刻依次发出、接收、采样。接收器只将当前观测与实际收到的两位提示合成输入，再与原始帧逐字节核对。`--verify` 只读复核同步目录，用发出时刻加延迟与采样时刻、观察末步分别比较，不调用跨步重放。逐窗核对原意图、来源、实收、采样时间与字节摘要。

**出错定位。** 同步日志错源时，错误中的 `expected` 给出该窗应有的发收时刻。重放时若接收器拒绝旧场消息，错误会保留原始原因并附上场次、从零开始的窗号、发出与到达时刻。尚未观察到到达时显示 `received=None`。任一窗口不一致就停止，不能继续引用合计。

| 第二窗发出与延迟 | 截至第 8 步 | 截至第 12 步 | 四种条件合计采到的第二窗 |
|---|---|---|---:|
| 5 + 0 | 时刻 5 收到 | 时刻 5 收到 | 8 |
| 5 + 1 | 时刻 6 收到，先收后采 | 时刻 6 收到，先收后采 | 8 |
| 5 + 2 | 时刻 7 迟到 | 时刻 7 迟到 | 0 |
| 6 + 6 | 未见，来源和实收留空 | 时刻 12 迟到，只记旁观 | 0 |

**实测。** 16 次及时、12 次迟到、4 次未见。第 8 步只截断旁观记录，原来的正常结束仍为第 12 步。另有正常 BL 在第 6 步接管，根本没有第二窗。共 33 次检查、33 个首窗和 16 个有效第二窗。同步样例仍为 23 窗，首选成功 3 个、到达 4 个，没有新增成绩。

**单侧采样。** `Pair` 用从零开始的下标引用 `Checks` 中第 3 号正常 AL 和第 13 号打乱 AL。观察至第 12 步时，前者在时刻 6 采到甲，后者在时刻 7 收到乙，采样时已超时。第二窗记 `OnlyNormal`，`Changed` 留空。不得沿用上一窗、填入 00 或将旁观记录补作输入。此配对不另计次数。

[11 项测试](../tests/test_intent_clock_review.py)还注入同值错源、旧场消息、损坏的输入字节、跨窗补采、终止后续写及报告替换。Python 3.14 与 3.12 各生成一次并交叉复算，报告同为 31,620 字节，SHA-256 为 `6059ad987a7254ee911d1298d4153f95d2f64f4c3cb81126e378283bcf75d52f`。报告里的 `EvidenceSHA256` 和 `AuditSHA256` 分别绑定规范化的原始输入和同步复核结果。原四份报告与同步目录的 19 个文件均通过复核，内容和修改时间未变。

<a id="sense"></a>
## 当前输入的字节与采样资格

**单独查字节。** [Python 入口](../tests/intent_sense.py)与 [C# 入口](../tests/IntentSenseChecks.cs)各自用手填量构造[同一组输入](flybrain-spec.md#intent-sense)。前者直接用标准库，后者使用仓库的 .NET 测试工具。两者都不启动模型或飞行。使用新的目录可以保留两份文件并互相复核。

```powershell
$p = Join-Path "reports/flybrain" ("fly007-sense-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $p | Out-Null
python -B -X utf8 tests/intent_sense.py --write "$p/python.txt"
.\FlyBrain.cmd intent check-input --write "$p/native.txt"
python -B -X utf8 tests/intent_sense.py --verify "$p/native.txt"
.\FlyBrain.cmd intent check-input --verify "$p/python.txt"
```

**把字节与采样时刻对上。** 复用[同步目录](#run)的 `$d` 和[跨步联查](#clock)的 `$clock`，报告保存到上面新建的 `$p`。若只使用 Python，先创建目录即可，无需生成 C# 文件。

```powershell
python -B -X utf8 tests/intent_sense_clock.py "$d" "$clock" --write "$p/samples.json"
python -B -X utf8 tests/intent_sense_clock.py "$d" "$clock" --verify "$p/samples.json"
python -B -X utf8 -m unittest discover -s tests -p "test_intent_sense*.py" -v
```

[联查入口](../tests/intent_sense_clock.py)先核对同步目录与旧时钟报告，重放时只在接收器成功采样后读取当窗手填观测。仅时刻与实收提示传给采样回调，感觉字节不含时刻。复核路径用发收时刻与手写字节独立拼出结果，不调用重放或感觉输入函数。报告用 `ClockSHA256` 绑定时钟文件原始字节，`EvidenceSHA256` 绑定原始同步记录的规范化摘要。

| 复核项 | 实测 |
|---|---|
| 96 份组合 | 6 份双隐藏、36 份单处可见、54 份双可见，共 2,688 字节。仅换时刻的 48 对完全一致 |
| 30 个数值边界 | 正负边界及内侧相邻值 20 份通过，外侧相邻值 10 份拒绝。隐藏地标只有一个零标志，可见且正对机头还保留两个零角 |
| 33 次时钟检查 | 首窗 33 × 32 字节，第二窗 16 × 24 字节，共 1,440 字节、6 种输入。时刻 6 塔不可见，原角度没有沿用 |
| 空输入 | 迟到 12 次、未见 4 次，第二窗为 `null`。接管例仅有首窗。静默与无任务在有效窗收到的 00 仍有完整字节 |

[9 项字节测试](../tests/test_intent_sense.py)与[8 项时钟测试](../tests/test_intent_sense_clock.py)还检查错窗、额外字段、旧角度、超时填零、重复采样及替换报告。重复通知有可能写回完全相同的值，故另核对取观测与编码的次数和顺序。改错第 99 行后，两种语言都定位到该行。覆盖已有输出被拒绝。

| 保存的文件 | 文件长度 | SHA-256 |
|---|---:|---|
| Python 3.12、3.14 及 C# 各自输出的 126 行 | 6,842 字节 | `c1fe233db9e577e9e697b433abf486cf813e2886a43c8e5ddca182e01d25cb2a` |
| 两个 Python 版本各自输出的 `samples.json` | 8,804 字节 | `978d4b91e1075ed3e5a8d8b61699d4fe30fe8117270b5f8e1f5e40b564ec5344` |

各行内逐字节相同。原四份报告、同步目录 19 个文件和所用时钟报告的内容及修改时间均未变。这里没有重新生成飞行参考或改判成绩。

<a id="decode"></a>
## 输入能读回，怎样确认属于当前窗

使用[同步目录](#run)和[时钟报告](#clock)运行第一条命令。若已保存[上面的两份文件](#sense)，第二条直接读取 C# 向量和 Python 采样报告，不重新采样。两条命令均只读。

```powershell
python -B -X utf8 tests/intent_sense_decode.py "$d" "$clock"
python -B -X utf8 tests/intent_sense_decode.py "$d" "$clock" --vectors "$p/native.txt" --samples "$p/samples.json"
```

**一个标志位的反例。** 塔隐藏、拱门正前方时，输入共 24 字节。只看末尾十字节，翻转塔可见标志的最低位后，余下九字节完全相同，却可以按另一种顺序读完。

| 地标部分，按字段分开 | 塔 | 拱门 |
|---|---|---|
| `00 01 00000000 00000000` | 隐藏 | 可见，两角为零 |
| `01 01000000 00000000 00` | 可见，方位为最小正单精度数，仰角为零 | 隐藏 |

原拱门标志变成塔方位的最低字节。按小端读取，数值为 2⁻¹⁴⁹ 弧度。两种格式都合法。将改后的字节代入已保存报告的副本，复核会指出第二窗不匹配。相反，静默和无任务虽在不同场次，实际收到的字节可能完全一样，仍要查外层身份。

[解码复核](../tests/intent_sense_decode.py)分开报告三个问题。

1. **能否读完。** 126 行里有 116 份可读输入和 10 个拒绝标记。对原 96 份组合逐一截短，2,688 个真前缀均被拒绝。独立按位型和按浮点值检查全部 21,504 次单比特改变，6,586 次不合格式，14,918 次仍合法。
2. **是否等于原输入。** 两类变化均未通过原字节比对。上表的反例覆盖两个时刻、三种实收提示，共 6 次，已修正[手算预期](flybrain-spec.md#intent-decode)。
3. **是否属于当前窗。** 在先核对场次、来源和采样时刻的前提下，读回 49 份输入，共 1,440 字节，16 个未采样的第二窗保持空值。6 种输入中有 3 种出现在不同场次。重放和读取已有采样报告得到相同结论。

[11 项测试](../tests/test_intent_sense_decode.py)还覆盖隐藏与可见的两种等长布局、负零、有限值边界、额外字节、错窗和同值异场。上述结果只适用于合成格式。正式传输的版本、拒绝规则和等待时限仍待登记。

<a id="deadline"></a>
## 没有第二窗输入时，如何核对原因

沿用[上面的目录和时钟文件](#clock)。[截止检查](../tests/intent_deadline.py)只读运行，先核对原始来源，再让接收器在重放时记录第二窗的发出、实际接收和采样结果。只把截至时刻 6 的事件交给判定函数。另从当窗感觉字节核对该判定，不向感觉输入函数传入判定结果。

```powershell
python -B -X utf8 tests/intent_deadline.py "$d" "$clock"
python -B -X utf8 -m unittest discover -s tests -p "test_intent_deadline.py" -v
```

| 截止证据 | 结论 | 实测 |
|---|---|---:|
| 已接收并采样，含显式 00 | 有第二窗输入 | 16 |
| 接收器明确报告超时 | 无输入。后来的消息只供旁观 | 16 |
| 第 6 步接管终止 | 未发起第二窗 | 1 |
| 在复核副本中移除整段截止证据 | 仅对应名额的资格和提示未知 | 33 次逐项移除 |

最后一行是在原 33 次检查上分别做的反例。任何时候都保留完整分母。迟到 12 次与截至末步未见 4 次在采样时刻均超时。观察到第 8 步或第 12 步的 16 对记录，截至时刻 6 的事件与判定均相同。只删接收而保留采样成功标记会造成矛盾，必须拒绝，不能记成超时。

[8 项测试](../tests/test_intent_deadline.py)还核对同刻先收后采、错序、重复、接管后续写、调换行序、配对错位及错误提示。Python 3.12 和 3.14 的逐条事件与结论一致。这里只检验合成接收证据，正式的超时中断与成绩处置仍须登记。
