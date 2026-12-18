# FLY-007　持续提示的配对计分复核

2026-12-18 · [预先提交的检查表](flybrain-intent-matrix-plan.md) · [手填事件](flybrain-intent.md#events) · [复核命令](#run)

**结论。** 只改变送达的提示，保留原任务和手填选择事件，计分保持不变。即使甲乙总数、提示位和采样时刻都对，换成另一场的来源也会被拒绝。这里没有驾驶员根据提示行动，不能由零差推断提示对驾驶无效。

<a id="results"></a>
## 逐场核对

`4f499ac` 先固定任务表与手算值。[排程与计分](../tests/intent_matrix.py)按约定、组、条件和格号构造 56 个名额。每个名额分别检查发出、送达与采样，共 112 窗、336 条事件。每窗先核对原始意图，再按计划指定的来源核对送达值，最后核对采样字节。三个事件同一时刻按序发生，没有测量传输延迟。

- 48 条有任务。每种约定各有正常、打乱、静默三组条件，每种条件 8 条。表中四格按甲塔左、甲塔右、乙塔左、乙塔右排列，每格分母 2。
- 8 条无任务。每种约定下各有 2 条先选塔、1 条先选拱、1 条未选。即使同样送达无提示，有任务的静默场仍按原意图评分。

| 约定 | 四格首选成功数 | 首选成功 | 到达 | 换提示两场均成功 | 换边两场均成功 | 四格均成功 |
|---|---|---:|---:|---:|---:|---:|
| 甲选塔 | 1、1、1、1 | 4/8 | 2/8 | 2/4 | 2/4 | 1/2 |
| 甲选拱 | 1、1、0、0 | 2/8 | 2/8 | 0/4 | 1/4 | 0/2 |

正常、打乱、静默分别得到同一张表。甲选塔时每种条件有 2 条先选错、1 条未选、1 条接管。甲选拱时依次为 4、1、1。两者到达总数相同，甲选塔时到达发生在前两格，甲选拱时发生在后两格。四格使用同一批既有事件，约定间差异只反映判分条件。

**按正常交付逐一配对。** 每种约定下，打乱有 4/8 对实际改变提示，静默有 8/8 对改变。两种比较都保留 8 对。报告逐项列出双方成功、仅正常成功、仅干预成功、双方失败和证据不足。`Delta` 是仅正常成功数减去仅干预成功数，单位为对。首选和到达的净差均为 0，两个方向的单侧成功也均为 0。

**额外反例。** [11 项测试](../tests/test_intent_matrix.py)逐一抽掉 56 条记录的整段选择证据，计划名额均保留，整份报告的 `Complete` 变为假。受影响的配对差为 `null`。另替换 48 条有任务记录两个窗的同值来源，96 次均拒绝。测试还覆盖保持总数的错误置换、删场、重复、错时、额外驾驶字段、串场、单向变化、双向抵消、伪造摘要与重算后替换证据。

<a id="run"></a>
## 在仓库根目录复核

只需 Python 标准库。每次写入新文件。已有报告用 `--verify` 只读复核。

```powershell
$d = Join-Path "reports/flybrain" ("fly007-matrix-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $d | Out-Null
python -B -X utf8 -m unittest discover -s tests -p "test_intent_matrix.py" -v
python -B -X utf8 tests/intent_matrix.py "$d/one.json"
python -B -X utf8 tests/intent_matrix.py "$d/two.json"
python -B -X utf8 tests/intent_matrix.py --verify "$d/one.json"
python -B -c "import sys; from pathlib import Path; a,b=map(Path,sys.argv[1:]); assert a.read_bytes() == b.read_bytes()" "$d/one.json" "$d/two.json"
```

[独立复算](../tests/intent_matrix_audit.py)按手算表展开来源、帧和逐步事件，按最小步号复算首选和到达，用已知分子分母逐条核对明细与汇总。没有导入排程或计分函数。报告绑定检查表、原始输入与脚本版本。Python 3.14 两次独立生成和 Python 3.12 复算的 243,137 字节完全相同。

| 对象 | SHA-256 |
|---|---|
| 检查表 | `a2db1adb4345f5f59d1ef2c6c4a46571c7304f8f56b951607952e762afcc5309` |
| 合成输入 | `aacc864616bc7f17b4e8a6a55e940ea3e6ae201264a5142e85214fc5ced73a5a` |
| 脚本版本 | `690d06be91b7ba7c740052be35b856dfc99ac6edd3b65c262a5d5bbed9a44bda` |
| 报告 `FLY-007/matrix-v1` | `6ed9ee36c215f823da66a6ddaa7df432f513359e58660207dcdfc021151d8c87` |

本检查没有修改 [P1 的固定输入及报告](flybrain-intent.md#run)。后续模型、候选与新布局仍需按[§12.4](flybrain-spec.md#intent-gates)另行登记。
