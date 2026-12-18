# FLY-007　怎样复核正常提示与对照的差异

2026-12-18 · [规格 §12.4.4 的手算表](flybrain-spec.md#intent-effects) · [切分与预算](flybrain-intent-design.md) · [双侧排程](#schedule) · [联合复核](#reconcile) · [四格联合结果](#joint) · [共用间距](#joint-precision) · [两项净胜数](#net) · [正式登记待定项](flybrain-intent-review.md#scope)

**先看一个容易误判的例子。** 正常提示和打乱提示都成功 16/72，逐对比较却有 32 对结果相反。两边的成功都集中在塔左。总差为零不足以说明逐对相同、两者等效或提示无效。

<a id="run"></a>
## 复核命令

在仓库根目录运行。默认使用手填布尔值，只在终端输出。输入不含航迹、观测或模型。脚本不生成参考，不从原始事件推断成绩。

```powershell
python -B -X utf8 tests/intent_effect.py
python -B -X utf8 -m unittest discover -s tests -p "test_intent_effect.py" -v
```

若要查看全部 144 行输入并保存复核结果，使用新文件。将预先记录的清单摘要传入生成和复核命令，可检出清单与输入同时被替换的情况。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-effect-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $d | Out-Null
$expected = "b3ca9dfb0052db03470367abe9c4336c889ec886eff88f5b7c6f369e40c6ba79"
python -B -X utf8 tests/intent_effect.py --write-example "$d/scores.json"
python -B -X utf8 tests/intent_effect.py --expect $expected --scores "$d/scores.json" "$d/report.json"
python -B -X utf8 tests/intent_effect.py --expect $expected --scores "$d/scores.json" --verify "$d/report.json"
```

[复核脚本](../tests/intent_effect.py)按清单逐项重建名额。换用其他合成清单时，另给出 `--design <路径>` 和匹配的成绩表。每张表只含一个分区、一个约定、一个对照、一个指标。首选成功用 `Success`，到达用 `Arrived`。无任务不参与。成绩字段是对原始意图的手填判断，不能从实收提示反推目标。

- `Slot` 指定完整身份。每个正常名额只能和同组、同方向、同拟合编号、同一格的对照配对。重复、漏行、跨区、错约定或多余名额均拒绝。调换行序不改变报告。
- `Delivered` 是实收的两位提示。本例打乱仅交换塔左时的甲乙，塔右保持原样。改为交换塔右也能保留甲乙总数与变化对数，故须逐格验证。静默对照全部送达零。提示未变的配对仍计分，结果有变化也照实记录。
- `Hit` 只允许布尔值或 `null`。后者表示结果未知，保留计划分母并标记缺失。下界把未知的正常结果按失败、未知的对照结果按成功计，上界反过来。任一结果未知时，相应格的净差、总体点估计与重采样方差留空。缺少整行与结果未知分开处理。

<a id="results"></a>
## 手算与实测

[固定样例](flybrain-spec.md#intent-effects)使用占位留出组 G5～G7、甲选塔、101～103 三个拟合编号，比较正常与打乱的首选成功。每个组和拟合编号组合有两个方向，每个方向四格，共 72 对。

| 实收提示 | 计划对数 | 仅正常成功 | 仅对照成功 | 双方成功 | 双方失败 | 缺失 |
|---|---:|---:|---:|---:|---:|---:|
| 改变 | 36 | 16 | 16 | 0 | 4 | 0 |
| 未变 | 36 | 0 | 0 | 0 | 36 | 0 |

正常和打乱两侧分别统计，结果恰好相同。甲塔左和乙塔左各 8/18，甲塔右和乙塔右各 0/18。同方向换提示均成功 8/36，换边均成功 0/36，四格全中 0/18。到达不套用首选的联合条件。

**两种复算方法。** 按组为行、拟合编号为列。先将每个组合的净成功对数除以 8，得到组内平均差。行均差为 +1/2、0、−1/2，列均差为 +1/6、0、−1/6，总均差为 0。

1. 从原有的 n 行和 m 列分别独立、有放回地抽 n 行和 m 列。对选中的所有交叉格取均值。若两轴长度均为 2 或 3，直接枚举全部有序抽法。本例 729 种抽法所得均值为 0，方差为 16/243。
2. 将行均差的总体方差除以 n，列均差的总体方差除以 m，剩余项的均方除以 nm，再求和。剩余项等于格均差减行均差、减列均差、加总均差。精确分数结果同为 16/243。某轴只有一个取值时不报告方差。

[14 项测试](../tests/test_intent_effect.py)包括全部 81 张取值为 −1、0、1 的二行二列表、单对九种已知与未知组合、三个未知结果的全部补全方式，以及保持总数的错位打乱。两次独立生成及 Python 3.12、3.14 复核均通过。从导出的输入重建也得到相同的 2,326 字节报告。

| 对象 | SHA-256 |
|---|---|
| 导出的成绩表文件 | `6ef5810089f0a342a045760c1c4816ee6828270c9d3a48a34f33722c6142d337` |
| 按名额排序后规范化的成绩表 | `0e1cd98534b7d3ea8abf02dec6a3c3f54222450fe2e594d0f664ec2db89a1a61` |
| 配对报告 | `0b0304b298e6ce85c56f34e3fd66513b9cf611f3f2d403d34ac832662fe4d40c` |

这里验证的是配对和重采样算法。样例只在塔左改变提示，不能据此估计塔右改变提示的效果。组数、拟合数、区间方法、主对照及最低实际差异均须在正式试验前另行登记。

<a id="joint"></a>
## 逐格成绩相同，四格全中能否不同

能。把四格按 AL、AR、BL、BR 排列，1 表示首选成功，0 表示失败。两行分别是 1111 与 0000 时，四格各成功一次，四格全中一行。改成 1001 与 0110 后，各格仍各成功一次，换提示双中、换边双中和四格全中却都变成零。[手算表](flybrain-spec.md#intent-joint)还列出了只在一种配对上双中的反例。

运行 `python -B -X utf8 tests/intent_joint.py "$d"`，其中 `$d` 是[同步证据目录](flybrain-intent-evidence.md#run)。[复核脚本](../tests/intent_joint.py)使用同一份已校验的证据与表，按分区、约定、交付条件分列 12 份。每个组合限定在同一组、方向和拟合编号内。两种对照共用的正常名额只数一次。无任务和到达结果不进入该计算。

**遇到缺项。** 已知失败的一格足以排除包含它的组合。例如 AL 失败、AR 成功、BL 和 BR 未知时，换提示的 AL 与 BL 已确定无法双中，AR 与 BR 仍未知。四格全中已经不可能。两行各四格，每格可为成功、失败或未知，共 6,561 种状态。对每种状态穷举所有补全，共 65,536 次。逐项最少、最多成功数均与已知成功数、已知成功加未知数相符。补全不写回原记录。

| 只作名额清点 | 计划 | 已知成功 | 已知失败 | 未知 |
|---|---:|---:|---:|---:|
| 换提示双中 | 360 | 0 | 5 | 355 |
| 换边双中 | 360 | 0 | 5 | 355 |
| 四格全中 | 180 | 0 | 4 | 176 |

开发区甲选塔的正常组在两种双中指标上各有 2 对确定失败，打乱与静默各有 1 对。占位留出甲选拱的打乱组各有 1 对。上述四组的四格全中均已确定失败。其余组合缺少足够证据。不能把 0 个已知成功解释为成功率为零。两版 Python 分别重建的 19 个同步文件与原件逐字节相同。

<a id="joint-precision"></a>
## 四格共用一个不确定的地标间距

[读数复核](flybrain-intent-zones.md#precision)可以求出单格的所有相容结果。若事先明确同组四格共用同一地标间距，联合结果也必须满足这个条件。这里的约束只用于旁观复算，单格原有记录保持不变。

例如四格按 AL、AR、BL、BR 排列，甲选塔。四格所见的端点读数都采用[手算表中的 P](flybrain-spec.md#intent-joint-precision)。间距平方为 300 时四格均先选塔，成功向量是 1100。间距平方为 900 时四格均先选拱，成功向量是 0011。每一格单独看都既可能成功也可能失败。但只要间距相同，就不可能四格全中。两种情况下换边双中都恰好有一对。

若后两格改用交换两处读数的 R，可能向量就变成 1111 和 0000。两类双中只能各有 0 对或 2 对。只报告最小值和最大值，会漏掉 1 对不可能这一点。若任何给定间距都无法同时满足四格，报告证据矛盾。缺失格单列，只允许在推算可能范围时补全。

`python -B -X utf8 tests/intent_joint_precision.py` 运行[共同间距复核](../tests/intent_joint_precision.py)。两种约定下，按四格各五种读数情况组合，1,250 次中有 862 次存在共同间距，388 次矛盾。独立真值表逐一核对 16 个可能的成功向量与三项联合计数。这些数字不代表成功率，不能用来推断另一场的驾驶选择。

<a id="net"></a>
## 两张表的净胜数能否同时成立

**先看开发区甲选塔的首选。** 正常减打乱的净胜数最多为 44，正常减静默最少为 −46。前者必须让正常成功 45 次，后者却要求只成功 1 次。同一批正常场不能同时给出这两个值。分别取上下界再拼接会多出 1,980 对不可能的结果。

### 只读核对已有的同步目录

先按[同步复核说明](flybrain-intent-evidence.md#run)准备 `$d`。下面的[联查工具](../tests/intent_net_evidence.py)核对证据、16 张表与两份汇总，按[规格 §12.4.24](flybrain-spec.md#intent-net-evidence)重新计数。各分区、约定、指标分别输出。无需模型，不写入目录。

```powershell
python -B -X utf8 tests/intent_net_evidence.py "$d"
python -B -X utf8 tests/intent_net_evidence.py "$d" --net 44 -46
python -B -X utf8 tests/intent_net_evidence.py "$d" --net 44 45
```

两个参数依次是正常减打乱、正常减静默的净胜数。查看 `Dev.ATower.Success`，第二条的 `Query.Normal` 为 `null`，第三条为 `[45, 45]`，表示只有正常成功 45 次才可能同时达到两项要求。相同查询在到达指标下得到的区间可能不同。

| 分区、约定 | 每项计划对数 | 每项指标已知 / 未知结果 | 可同时成立的净胜数对 | 排除的数对 |
|---|---:|---:|---:|---:|
| 开发、甲选塔 | 48 | 7 / 137 | 6,392 | 1,980 |
| 开发、甲选拱 | 48 | 0 / 144 | 7,057 | 2,352 |
| 占位留出、甲选塔 | 72 | 0 / 216 | 15,769 | 5,256 |
| 占位留出、甲选拱 | 72 | 2 / 214 | 15,480 | 5,112 |

上表的计数对首选和到达分别成立。每项指标按三个交付条件统计已知和未知结果，正常只数一次。两项指标合计 18 个已知、1,422 个未知。`Wins` 是各条件的可能成功次数，`Bounds` 是两项净胜数各自的范围。分别除以 `Planned` 后与 16 张旧表的均差边界逐项相符。未知仍占计划名额。这里只算能否补全，不给任何补全分配概率。

### 间距约束来自哪里

原同步日志没有共同间距的证明。另运行 `python -B -X utf8 tests/intent_net.py`，用[四格手算](flybrain-spec.md#intent-net)单独检验这种约束的影响。三种条件都用 P、P、R、R 时，十二场各自取间距可得 61 对净胜数。每个条件内共用间距时只剩 7 对，十二场全部共用时只剩 (0, 0)。同一间距仍允许不同运动或终止原因。

[联合复算](../tests/intent_net.py)与逐格穷举对照 3,000 次，2,808 次相容，192 次矛盾。另在[名额测试](../tests/test_intent_net_evidence.py)中，两个正常名额各配两个对照，729 种部分已知状态的 4,096 次补全与区间求交一致。复核识别共同错填和同值错源。以上数字均不增加试飞样本。

<a id="schedule"></a>
## 两种位置都有机会交换的排程

[规格 §12.4.5](flybrain-spec.md#intent-schedule)在原向与镜像选择互补的交换位置。保留上面的单侧反例，另用带来源的空表检查排程。`Delivered` 在空表中表示预期送达的两位值，不能证明已经送达。每个 `Hit` 初始均为 `null`。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-schedule-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $d | Out-Null
python -B -X utf8 tests/intent_effect.py --template Holdout ATower Shuffle Success "$d/table.json"
python -B -X utf8 tests/intent_effect.py --scores "$d/table.json" "$d/report.json"
python -B -X utf8 tests/intent_effect.py --scores "$d/table.json" --verify "$d/report.json"
python -B -X utf8 -m unittest discover -s tests -p "test_intent_schedule.py" -v
```

四个参数依次可选分区（`Dev`、`Holdout`）、约定（`ATower`、`AArch`）、对照（`Shuffle`、`Silent`）和指标（`Success`、`Arrived`）。此格式只接受[指定清单](flybrain-intent-design-example.json)。`Source` 记录完整的来源名额，静默没有来源。`DeliveryByCell` 分格报告提示改变与未变时的配对结果。

[排程脚本](../tests/intent_schedule.py)从打乱编号和镜像关系推导来源。第二条路径从分区成员出发，按规格给出的方向表查询[原 56 条任务](flybrain-intent-matrix-plan.md)的交付规则。只取规则，未复制任务的成绩。两条路径在 840 个名额上吻合。

| 每种约定、每格 | 配对数 | 打乱时改变 | 打乱时未变 | 静默时改变 |
|---|---:|---:|---:|---:|
| 开发 | 12 | 6 | 6 | 12 |
| 留出 | 18 | 9 | 9 | 18 |

[9 项测试](../tests/test_intent_schedule.py)覆盖全部 16 种组合。正常与打乱的 480 个来源逐个改成相同提示值的另一个拟合编号，均被拒绝。原向和镜像一起调反交换位置仍能维持逐格改变总数，也被检出。上例留出模板的 72 对均未知，可取均差范围为 −1 至 +1，点估计与方差留空。

两次导出与 Python 3.12、3.14 复算结果逐字节一致。重复导出到已有文件被拒绝，原单侧手算报告字节保持不变。

| 对象 | 字节数 | SHA-256 |
|---|---:|---|
| 上例空表 | 67,195 | `9017c1cb79f6df4929817f191d8ca0c4adc5bc1c8ae7c64ee9a8ecb09b06b5e4` |
| 上例配对报告 | 3,606 | `b6a002565904c66381028cb27a9677337dac1cbb75af32ee61ad4c0519f91e76` |

<a id="reconcile"></a>
## 同时复核 16 张表

**最短命令**为 `python -B -X utf8 tests/intent_comparisons.py`。默认在内存中核对全部空表。输出的通过标记只表示内部一致。空表中 1,440 个结果均未知。

[联合复核](../tests/intent_comparisons.py)按[规格 §12.4.6](flybrain-spec.md#intent-reconcile)检查每张表的身份、来源、计划名额，再用分区成员独立推导每个名额和指标应出现几次。同一条正常记录分别和打乱、静默比较，首选结果须在两张首选表间一致，到达结果须在两张到达表间一致。首选失败且最终到达仍是有效组合。

| 核对对象 | 手算与实测 |
|---|---:|
| 开发及留出名额 | 336 + 504 = 840 |
| 有任务名额 | 840 − 120 = 720 |
| 分别记录首选与到达 | 720 × 2 = 1,440 |
| 正常记录的重复引用 | 240 × 2 = 480 |
| 16 张表的行数合计 | 1,440 + 480 = 1,920 |

如需逐表检查，使用新目录。输入目录只放 16 个固定名称的 JSON 文件。报告放在输入目录外。联合报告保留 16 项明细，避免把不同分区、约定、对照或指标混成一个均差。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-comparisons-" + [guid]::NewGuid().ToString("N"))
python -B -X utf8 tests/intent_comparisons.py --write-templates "$d/tables"
python -B -X utf8 tests/intent_comparisons.py --tables "$d/tables" "$d/report.json"
python -B -X utf8 tests/intent_comparisons.py --tables "$d/tables" --verify "$d/report.json"
python -B -X utf8 -m unittest discover -s tests -p "test_intent_comparisons.py" -v
```

**反例。** 在 `Dev.ATower.Shuffle.Success` 与 `Dev.ATower.Silent.Success` 两表中分别把前两个正常名额填为一成一败、一败一成。每张表单独复核都通过，正常成功总数也相同。联合复核定位到冲突名额并拒绝写报告。未知与失败也不能互换。[6 项测试](../tests/test_intent_comparisons.py)还检查缺表、换名、重复、多表、乱序、成绩变化和汇总篡改。

两次生成、Python 3.12 与 3.14 复算以及从导出的空表重建，均得到相同的 65,641 字节报告，SHA-256 为 `0752a6be7be177341a8cdad64c061983cfc37b05893344ec7d4093b21f477915`。只读复核和重复导出被拒后，16 个输入文件的摘要与修改时间均未变。两张表若一起填错了同一成绩，仅凭一致性检查无法发现。[从原始事件复算](flybrain-intent-evidence.md#run)可检查两表共同错填，并将计划改变的对数与有日志证实的改变对数分开。
