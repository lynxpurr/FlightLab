# FLY-007　从合成交付日志与距离读数复核成绩

2026-12-18 · [规格和 12 行手算表](flybrain-spec.md#intent-evidence) · [排程与联合复核](flybrain-intent-effects.md#reconcile) · [登记草案评审](flybrain-intent-review.md#scope)

**这项检查能发现什么。** 在开发区甲选塔的两个对照中，同时把正常 AL 与 AR 的首选成败对调。两张表仍然相互吻合，正常成功总数也没变。查看原始读数就能发现 AL 在第 12 步先选塔，AR 在第 6 步先选拱、第 12 步才到塔。新复核会指出冲突场次与指标。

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

[13 项记录测试](../tests/test_intent_evidence.py)和[4 项文件测试](../tests/test_intent_evidence_io.py)覆盖共同错填、错源、额外输入、跨窗、终止后续写、距离缺失、采样后篡改、同分不同原始读数和报告替换。两次独立生成及 Python 3.12 与 3.14 的复算中，19 个文件共 1,103,195 字节，逐文件完全相同。重复写入被拒绝，原文件字节与修改时间均未变。

| 文件 | 字节数 | 原始文件 SHA-256 |
|---|---:|---|
| `evidence.json` | 222,204 | `1875c7e154028766da08a7a42692ffa9249569d58c15bc85c0bcc916ab14c546` |
| `comparisons.json` | 65,689 | `ff0d3062fd6cd694e864d51efee260b710238c2b2c4dafab598fbf8a4b9f7b4e` |
| `audit.json` | 8,390 | `24c60775e0aa2e24bfec5fda0a93a72d750c91fd6706809c42d09d53c06a6703` |

终端的 `EvidenceSHA256` 对原始记录按名额排序、规范化后计算，本例为 `aefb0ff16c037d6c84bf03cbb560771b4aa513a29e45c6959f55fec003628ea0`。所有数字只描述手填的合成检查，未采集真实布局、训练或接入模型。
