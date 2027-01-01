# FlightLab 开发路线图

[代码与发布状态](#integration) · [游戏 v0.2.0 验收](docs/scenarios-v0.2.md#release-review) · [当前任务](#intent-next) · [提示与目标选择](#intent-work) · [AF-05 探索](#af05-work) · [FlyBrain 开发清单](#flybrain-tasks) · [海岸试飞](#next) · [多机与探索](#autonomy)

我们希望用同一架虚构飞机回答两个问题。更换物理模型后，同一组操纵会产生怎样的航迹？更换驾驶员后，谁能在相同的起始条件下稳定完成任务？

[v0.1.0](CHANGELOG.md) 已提供四个教学场景、规则自动驾驶、回放、五项试飞和两种物理求解器。F4 可以回答第一个问题。第二个问题需要让每个驾驶员独立获得反馈、完成试飞，再比较结果。

<a id="integration"></a>

## v0.2.0 范围

本版基于 [PR #17](https://github.com/lynxpurr/FlightLab/pull/17) 合入后的 `ceab41d`。下方 12 月 18 日记录中标为“本地”的双机恢复、AF-05 基线和 FLY-007 合成检查已随该 PR 集成。实际功能与研究依赖见[本版说明](docs/release-v0.2.0.md)。

### 合入前的开发记录（2026-12-18）

**0.51 本地进度**　[FLY-007](#intent-work)已[交叉复核四份离线报告](docs/flybrain-intent.md#suite)，核回 56 条记录的首选与到达计分、112 窗的实收输入。另将[12 条手填事件与 16 张表逐项核对](docs/flybrain-intent-evidence.md#run)，区分计划改变与实收改变。[跨步联查](docs/flybrain-intent-evidence.md#clock)核回 49 个有效窗。[当前输入](docs/flybrain-intent-evidence.md#sense)已通过跨语言字节比较。[持续提示评审](docs/flybrain-intent-review.md#draft)已核对会话时序、成本、符号身份和示范名额来源。[步间穿越](docs/flybrain-intent-zones.md#segments)与[读数精度](docs/flybrain-intent-zones.md#precision)另用手填位移复核，未回填旧记录。提示能否改变驾驶选择仍须另行登记和验证。

**0.50 本地进度**　[AF-05 空场对照](docs/flybrain-exploration.md#baseline-run)共 24 场。局部规则的横向操纵可由固定方向表复现。另用合成输入核对了刺激、限幅读出、断点恢复和[采样时刻](docs/flybrain-exploration.md#sampling)。这些读出没有控制飞机。[七条手填记录](docs/flybrain-exploration.md#ownership)已核回同值接管时的控制来源。

**其他开发线**　[MA-04](docs/flybrain-companion-channels.md#release-timing)保留 90 窗，双神经扩展暂缓。[AF-04](docs/flybrain-rate-v6.md#results)保留 v6，暂缓 v7。AF-02 维持冻结，Original 仍为默认编码。[海岸任务](#next)保留原调度与原评分。[游戏 v0.2.0](#engineering-tasks)另按发布前清单验收。

**已集成与本地补充**　[PR #16](https://github.com/lynxpurr/FlightLab/pull/16) 已合入 `develop`。在已见条件下，[单清方位](docs/flybrain-companion-channels.md#results)复现撤除标记的操纵。本地已完成[七批共 1,540 场](docs/flybrain-companion-release.md#inventory)及逐字节复飞。恢复时改变表示或交换读出系数均未挽回直传组丢失的四个方向。提前切换读出改变了合格方向。[时钟对齐](docs/flybrain-companion-channels.md#clock-alignment)将机距差反转定位在交还操纵生效前。[搜索期改用教师](docs/flybrain-companion-channels.md#search-gaps-results)让直传起飞的 5 秒组从 6/14 升至 10/14，完整场余量增幅更大。[交叉试飞](docs/flybrain-companion-channels.md#search-factor-results)显示机体量化会改变换系数对重见时间的影响。[相邻时长对照](docs/flybrain-companion-channels.md#release-timing)保留原 90 窗设置。详见[开发任务](#flybrain-tasks)。

| 范围 | 已核对的版本 | 可用能力与证据 |
|---|---|---|
| 正式发布 | `main` · `66db327` | [v0.1.0](https://github.com/lynxpurr/FlightLab/releases/tag/v0.1.0)。v0.2.0 尚未发布 |
| PR #1～10 | `f9b4721` | 已合入 [AT-11～16](https://github.com/lynxpurr/FlightLab/pull/1)、[AT-17～19](https://github.com/lynxpurr/FlightLab/pull/2)、[M6 与海岸协议](https://github.com/lynxpurr/FlightLab/pull/3)、[CT-04](https://github.com/lynxpurr/FlightLab/pull/4)、[CT-05](https://github.com/lynxpurr/FlightLab/pull/5)、[CT-06](https://github.com/lynxpurr/FlightLab/pull/6)、[AF-01](https://github.com/lynxpurr/FlightLab/pull/7)、[AF-02](https://github.com/lynxpurr/FlightLab/pull/8)、[MA-01](https://github.com/lynxpurr/FlightLab/pull/9) 和 [MA-02](https://github.com/lynxpurr/FlightLab/pull/10)。[合并后 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49298979351)通过 |
| PR #11 | [`082247d`](https://github.com/lynxpurr/FlightLab/commit/082247d524141c2d0e33adcadc6f11bfbc9918eb) | [PR #11](https://github.com/lynxpurr/FlightLab/pull/11) 保留 50 笔提交，合入 [MA-03 共飞](docs/flybrain-twin.md#validation)、[MA-04 同伴记忆](docs/flybrain-companion.md#holdout)、[AF-03～04 视觉避让](docs/flybrain-avoidance.md)和[回放](docs/guide.md#vision)。[合并后 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49514742804)通过 |
| PR #12 | [`2f014aa`](https://github.com/lynxpurr/FlightLab/commit/2f014aa45c5d1412635da53e200316c3986ec915) | [PR #12](https://github.com/lynxpurr/FlightLab/pull/12) 保留 6 笔提交，合入 [v5 提前判断](docs/flybrain-timing-v5.md#results)、逐窗灰度核验和三个对照的回放。常规 Windows 检查通过 |
| PR #13 | [`a7ff6dd`](https://github.com/lynxpurr/FlightLab/commit/a7ff6dd74d4f6a49344fa8c237393893eb9981e3) | [PR #13](https://github.com/lynxpurr/FlightLab/pull/13) 保留 6 笔提交，合入[观测时长与像素采样诊断](docs/flybrain-sampling.md#run)和[两行估计](docs/flybrain-sampling.md#symmetry)。原驾驶和评分不变 |
| PR #14 | [`697fa05`](https://github.com/lynxpurr/FlightLab/commit/697fa052522f8bd5d98f6da63a00c1e8daa31e29) | [PR #14](https://github.com/lynxpurr/FlightLab/pull/14) 保留 28 笔提交，合入 0.41～0.45 诊断、评测与 0.46 验收计划。后续试飞见 PR #15 和 #16 |
| 已集成 · 0.41 | [纵向偏移与区间](docs/flybrain-vertical.md#run) | `a0aa4f1`、`7a5b9da` 验证非对称亮斑和跨阈值未定项。原评分保留，无新增留出 |
| 已集成 · 0.43 | [区间精度与歧义](docs/flybrain-precision.md#run) | `33a4983`、`01a74a0` 完成 0.42 计划的三档复算与逐眼重绘。原 1/128 输出不变 |
| 已集成 · 0.44 | [时长与判据](docs/flybrain-duration.md#run) | `938af62` 复核两批历史、跨窗速率分界与布局影响 |
| 已集成 · 0.45 | [第 23 窗判断](docs/flybrain-rates.md)与[v6 登记](docs/flybrain-rate-v6-plan.md) | `f8daeda` 开发筛选、`6caeaec` 独立登记、`ddb015f` 实现闭环。另有[等待轨迹复核](docs/flybrain-rate-v6.md#waiting)和[固定等待对照](docs/flybrain-wait-cost.md#results) |
| PR #15 | `a6bd9b8` | [FlyBrain 0.46～0.49](https://github.com/lynxpurr/FlightLab/pull/15) 保留 29 笔提交。推送、PR 和[合入后的 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49801190129)均通过 |
| 开发基线 | `develop` · [`100d4a1`](https://github.com/lynxpurr/FlightLab/commit/100d4a12a222a7129912a11d9010d30a8ba6562e) | [PR #16](https://github.com/lynxpurr/FlightLab/pull/16) 保留 21 笔提交，合入 MA-04 转向、交还、通道与中断对照。[推送](https://github.com/lynxpurr/FlightLab/actions/runs/49945593238)、[PR](https://github.com/lynxpurr/FlightLab/actions/runs/49945627355) 和[合并后](https://github.com/lynxpurr/FlightLab/actions/runs/49946209720)的常规 Windows 检查均通过。以下分列本机实测范围 |
| 研究结果 | [v2 横穿](docs/flybrain-avoidance-v2.md) → [v3 航路恢复](docs/flybrain-route-v3.md) → [v4 视线漂移](docs/flybrain-bearing-v4.md) → [v5 提前判断](docs/flybrain-timing-v5.md) → [v6 区间速率](docs/flybrain-rate-v6.md#results) | 各批独立计分。v5、v6 无冲突直行均未达标。Original 仍为默认。MA-04 留出未改善重聚 |
| 已集成 · 0.46 | [独立等时对照](docs/flybrain-rates.md#adaptive-replay)与[CT-07 调度对照](docs/flybrain-coast-timing.md#comparison) | 6,144 对历史逐条核对，未登记 v7。海岸带界面约 0.833× → 0.999×，原调度仍为默认 |
| 已集成 · 0.47 | [CT-08 保留直连](docs/flybrain-coast-topology.md#results) | 三图各复建两次，18/18 直连保持。[匹配读出](docs/flybrain-coast-topology.md#signal-results)已冻结 |
| 已集成 · 0.48 | [CT-10 新布局](docs/flybrain-coast-topology.md#paired-results) | 440 回合、400 对，三图配原读出或匹配读出均在每引擎通过 20/20。L1 相对原图的最低净距降低 |
| 已集成 · 0.49 | [MA-04 分阶段诊断](docs/flybrain-companion.md#stages) | `78d444e` 复核 312 场及补充 16 场，两次输出完全相同。Native 868 项通过 |
| 已集成 · 0.49 | [MA-04 已见条件搜索](docs/flybrain-companion-search.md#results) | `ebb0889` 完成 780 场规则和直传对照。H02～H08 双方按最后方位搜索时各重聚 14/14 个方向，无持续结伴。Native 892 项、含 PyChrono 1,090 项、Python 标准库 61 项及[独立交叉检查](docs/flybrain-companion-search.md#independent)通过 |
| 已集成 · 0.49 补充 | [重见后转向与反馈](docs/flybrain-companion-turns.md#matrix) | `397ce35` 比较五档时长，`6e64234` 完成 1,160 场矩阵，`5edcf93` 核对持续区间与实际可见位，`b7c0f04` 完成 224 场撤除标记对照。Native 913 项、含 PyChrono 1,111 项、Python 单测 67 项通过 |
| 已集成 · 0.49 补充 | [交还控制与反馈诊断](docs/flybrain-companion-release.md) | `bdd9948` 完成 840 场交还对照，`bf2a9af` 完成 588 场停搜对照，`4f50e84` 完成 280 场延迟撤除，均含重复条件。Native 931 项、含 PyChrono 1,129 项、Python 单测 78 项通过 |
| 已集成 · 0.49 补充 | [同伴方位与仰角](docs/flybrain-companion-channels.md) | `b61b991` 与 `fd73af7` 完成 96 项固定输入、1,036 场闭环、逐字节复飞与独立复算。Native 945 项、Python 单测 84 项通过 |
| 已集成 · 0.49 补充 | [短时方位中断](docs/flybrain-companion-channels.md#gaps) | `832bc13` 完成 252 场、复飞和独立复算。Native 947 项、含 PyChrono 1,145 项、Python 单测 88 项通过 |
| 本地 · 0.51 离线 | [按外部提示选择目标](docs/flybrain-spec.md#intent) | `9105922` 汇总[公开研究](docs/flybrain-intent-research.md)。`789d908` 已核到[两项净胜数与输入归属](docs/flybrain-spec.md#intent-status)，尚未接入提示驾驶 |
| 本地 · 0.50 | [AF-05 空场计分与驾驶对照](docs/flybrain-exploration.md#baseline) | `901347f` 登记，`2dd556e` 采集，`aac892e` 复算 24 对，`381faeb` 核回 8 场局部规则与固定表逐步相同 |
| 本地 · 0.50 | [外部驱动](docs/flybrain-exploration.md#drive-audit)与[读出](docs/flybrain-exploration.md#readout-audit) | `3b3e244` 核回 155,520 个模式窗。`10aff9f` 登记读出，`4d807b3` 核回 311,040 个读出窗，`6306537` 验证习惯化无固定有限回看长度 |
| 本地 · 0.50 | [状态恢复](docs/flybrain-exploration.md#checkpoint-audit)与[采样时刻](docs/flybrain-exploration.md#sampling) | `3099691` 核回 9,331 个前缀，`2bab716` 核回 84 个长记录段末，`0321707` 核回 12,936 次截断比较。`b327971` 核回[七条手填命令的归属](docs/flybrain-exploration.md#ownership)。全部为合成输入 |
| 本地 · 0.49 补充 | [搜索期单因素对照](docs/flybrain-companion-channels.md#search-factor-results) | `2c2797f` 补飞 168 场，336 场两次独立复算。Native 1,047 项、含 PyChrono 1,245 项。补查交还可见性后，标准库 146 项、研究环境 48 项通过 |
| 本地 · 0.49 补充 | [搜索后中断](docs/flybrain-companion-channels.md#search-gaps-results) | `ace9649` 完成 56 场。新入口下 28 场完整与 56 场中断复飞一致。Native 1,012 项、含 PyChrono 1,210 项、标准库 134 项、研究环境 48 项通过 |
| 本地 · 0.49 补充 | [首次失联搜索时交换读出](docs/flybrain-companion-channels.md#search-readout-results) | `fe53814` 完成 28 场，四批 1,092 场逐字节复飞通过。Native 1,006 项、含 PyChrono 1,204 项、标准库 130 项、研究环境 48 项通过 |
| 本地 · 0.49 离线 | [逐席时钟对齐](docs/flybrain-companion-channels.md#clock-alignment) | `842b709` 从 28 场原驾驶参照复算 14 对，输出两次一致。标准库 120 项、研究环境 48 项通过。未新增试飞 |
| 本地 · 0.49 补充 | [切换时刻](docs/flybrain-companion-channels.md#switch-results) | `188dc7a` 完成 196 场，三批共 1,064 场复飞一致。Native 998 项、含 PyChrono 1,196 项、标准库 115 项、研究环境 48 项通过 |
| 本地 · 0.49 补充 | [恢复时交换系数](docs/flybrain-companion-channels.md#coefficient-results) | `c6330c6` 完成 448 场和复飞。复核前一批 420 场。Native 978 项、含 PyChrono 1,176 项、标准库 112 项、研究环境 48 项通过 |
| 本地 · 0.49 补充 | [方位恢复后的量化](docs/flybrain-companion-channels.md#recovery-results) | `7033430` 重建 56 对，`0fb1282` 完成 420 场闭环和逐字节复飞。`4eac9c3` 独立复算 224 对。完成末段诊断后，Native 964 项、含 PyChrono 1,162 项、Python 标准库 108 项和研究环境 48 项通过 |
| 已集成 · 0.49 补充 | [固定观测量化对照](docs/flybrain-companion-channels.md#quantization) | `d58ff9e` 核对 33,344 个交还后单机窗，两次输出一致，Python 单测 91 项通过。无新增飞行 |

<details>
<summary>PR #11～14 的审查顺序、合并验证和历次本机回归</summary>

**PR #11 审查顺序**　先看 `f9b4721..0fb9c3c` 的双实例、共享时钟和 Godot 共飞，再看 `0fb9c3c..12af25c` 的 MA-04、单机视觉与避让，随后是 `12af25c..252951f` 的文档盘点。`252951f..6eb1bbd` 覆盖逐步报告、v3 登记、采集与复核。`6eb1bbd..06185fe` 覆盖固定感觉诊断、v4 登记、采集与双对照回放。`a99ff8d` 汇总规格 0.35 和验证结果。合并提交与该版本的文件树一致。

**PR #11 合并验证**　[功能分支推送](https://github.com/lynxpurr/FlightLab/actions/runs/49513899763)、[PR](https://github.com/lynxpurr/FlightLab/actions/runs/49513991287) 与 [develop](https://github.com/lynxpurr/FlightLab/actions/runs/49514742804) 的常规 Windows 检查均通过。三次均未运行可选 PyChrono 步骤。真实模型重算和图形观察的范围见各项实验记录。

**PR #12 合并验证**　[`68b086e` 预登记](docs/flybrain-timing-v5-plan.md)先于 `81589a1` 采集。`dbc3cbc` 加入[连续投影对照](docs/flybrain-timing-v5.md#projection)，`b0900e0` 汇总结果，文件树与合并提交一致。[推送](https://github.com/lynxpurr/FlightLab/actions/runs/49526651482)、[PR](https://github.com/lynxpurr/FlightLab/actions/runs/49526694685) 和 [develop](https://github.com/lynxpurr/FlightLab/actions/runs/49527140839) 的常规 Windows 检查均通过，三次均跳过可选 PyChrono。真实网络重算在本机独立完成。

**PR #13 合并验证**　`aa57c77`、`7a4c38d` 复核 G、T 两批归档，`f28c9a2` 加入两行估计。合并后的文件树与 `02740e1` 一致。[推送](https://github.com/lynxpurr/FlightLab/actions/runs/49541102224)、[PR](https://github.com/lynxpurr/FlightLab/actions/runs/49541185374) 和 [develop](https://github.com/lynxpurr/FlightLab/actions/runs/49550439256) 的常规 Windows 检查均通过，三次均跳过可选 PyChrono。

**PR #14 合并验证**　`d034876` 加强了双眼灰度重心、三档区间嵌套与固定等待时钟的独立复核。合并结果与该提交的文件树一致。[功能分支](https://github.com/lynxpurr/FlightLab/actions/runs/49689667457)、[PR](https://github.com/lynxpurr/FlightLab/actions/runs/49689674640) 与 [develop](https://github.com/lynxpurr/FlightLab/actions/runs/49690184361) 的常规 Windows 检查通过，均跳过可选 PyChrono。合入前本机 Native 777 项、Python 标准库 35 项通过。原有批次复核结果及评分不变。

**本机回归**　Windows 上复查 `12af25c`。Native 638 项、常规 Godot 92 项、Python 标准库 10 项与合成测试 34 项通过。相机 17 项单测、MA-03 六场和 MA-04 四场规则教师复算通过。AF-04 v2 两批共 468 场再次通过离线复算。[原批次神经重算](docs/flybrain-avoidance-v2.md#run)与本轮复算分开记录。测试可能互有覆盖，不能相加为独立样本数。

**航路回归**　`8498b50` 的 Native 660 项和常规 Godot 92 项通过。五份报告涵盖 v1 两批、v2 两批和 v3 一批，均从各自原始记录复算，存在重叠。另核对 v2 留出 48 场神经完整视觉的逐步投影。[v3](docs/flybrain-route-v3.md#run)在 `c572463` 采集并完成真实网络重算。

**视线漂移回归**　`06185fe` 的 Native 676 项、常规 Godot 92 项、相机 17 项、Python 标准库 10 项与合成测试 34 项通过。v1～v4 六份原始记录重新复算。用模拟页面元素检查报告脚本的曲线、步号和对照切换，另核对 v2 留出 48 场的逐步投影以及 v4 的 96 对 Drift 与 Return。尚未目视核对浏览器排版。[v4](docs/flybrain-bearing-v4.md#run)在 `2446ccd` 采集并完成真实网络重算。

**提前判断回归**　Native 702 项、相机 17 项、Python 两组 10 和 34 项通过。六批含模型的 AF-04 记录覆盖 v1、v2 回归与留出、v3、v4、v5。各批离线复算与报告脚本检查通过，未目视核对浏览器排版。v4、v5 分别复核 544、800 个灰度读数。v5 的 336 对同编码直传和神经操纵与航迹一致，不能据此主张神经结构优势。

**采样回归**　复查 `02740e1` 时，Native 719 项、相机 17 项、Python 两组 10 和 34 项及模拟协议检查通过。离线复算 G 组 480 场和 T 组 672 场。原 `prefix` 两份输出与修改前逐字节一致，4,096 份零偏移单眼裁剪与归档一致。两批 `sampling.json` 和 `symmetry.json` 均复现[记录的哈希](docs/flybrain-sampling.md#run)。未重跑真实网络或带界面试飞。

**纵移回归**　复查本地 `4290c36` 时，Native 732 项、相机 17 项、Python 两组 10 和 34 项及模拟协议检查通过。G、T 归档重新离线复算，两批共 69,632 个区间覆盖对应投影。[四份诊断报告](docs/flybrain-vertical.md#run)与 0.41 记录逐字节相同。独立抽查 119 个区间的端点，另核对全部未定项。未新增闭环试飞。

**精度回归**　对应本地 `01a74a0`，Native 750 项、相机 17 项、Python 两组 10 和 34 项及模拟协议检查通过。两批三档共 208,896 个漂移区间逐项核对，独立抽查 612 个区间的双端点。[独立重绘](docs/flybrain-precision.md#run)核对 200,336 份单眼图像。两轮确定性报告逐字节一致。未重跑真实网络、PyChrono 或带界面试飞。

**0.41～0.45 本地审查。** 从与 PR #13 合并结果同树的 `02740e1` 起，先看至 `894edb5` 的纵移和区间，再看至 `d160040` 的三档细化与重绘、至 `6752da3` 的时长诊断。0.45 按 `43cb1c2` 筛选条件、`f8daeda` 开发比较、`6caeaec` 独立登记、`ddb015f` 闭环与 `67dfcfd` 独立复核的顺序审查。四份纵移、四份精度和反例、时长清单及两份速率表的摘要均与记录一致。

**0.45 本地回归（合入前）。** Native 773 项、相机 17 项、Python 两组 28 和 34 项、模拟协议、Godot 常规与模拟接管、海岸教师 S5 及五项常规试飞通过。v1～v5 六批共 2,088 场重新离线复算。v6 完成[独立复核](docs/flybrain-rate-v6.md#run)，Edge 无头检查遍历 16 个方向与四个对照。后续 `44083b8` 与 `7ccab2f` 加入原位及网格复核，Native 775 项、Python 标准库 32 项通过。固定等待复核在 `9f2a368` 单独提交开发方案，`63df7aa` 增加 80 场已见直传复测，Native 777 项通过。当时未执行可选 PyChrono 或带界面耐久。后续 CI 见上方 PR #14 记录。

**0.46 合入前盘点。** 截至 `50d7aa9`，功能分支有 26 笔本地提交未进入本地 `develop`，共同祖先为 `02740e1`。本次用独立脚本复核 [v6 的 768 场和网格](docs/flybrain-rate-v6.md#run)、[固定等待的 80 场](docs/flybrain-wait-cost.md#run)，并从 G、T、Q 归档及诊断表按驾驶复算延迟分布。沿用原网络重算与本机回归记录，未新增试飞或远端检查。

</details>

**0.46 合入后本地开发（2026-12-16）。** `4a54017` 增加独立等待状态，`fb50311` 从 G/T/Q 逐步复算，`6c1ac55` 核对覆盖分母和失败反例。`b67d392` 记录 CT-07 原调度。Native 831 项、含 PyChrono 的 1,029 项、相机 17 项、Python 标准库 43 项和研究环境 34 项通过。另查模拟协议、常规 Godot、Native 教师和 Chrono B0 的暂停、回放分支、接管与故障恢复。带界面计时与无窗口回归分开。未重跑 AF-04 神经网络，未新增正式留出或远端 CI。

**CT-07 调度对照与 0.47 构图（2026-12-16）。** `2fdf5cb` 增加可选调度，`8544444` 复用并回收仪表样式。[调度对照](docs/flybrain-coast-timing.md#comparison)记录两引擎带界面实测和一次退出异常的复查。`ce1d5e1` 预登记后完成 [CT-08 全图复建](docs/flybrain-coast-topology.md#results)，另从日志复算 CT-04、CT-05 共 680 个回合。`6bc8c45` 修复部分参数错误被报告为成功的问题。本机通过 Native 841 项、含 PyChrono 的 1,039 项、Python 标准库 50 项、研究环境 41 项。常规游戏、模拟协议及接管、海岸双调度教师脚本通过。未运行新的远端 CI。

**0.47 同输入诊断与 0.48 配对试飞（2026-12-16）。** `7112e65` 在开封前提交[读出与证据摘要](docs/flybrain-coast-frozen-v1.json)。`d625805` 运行并回放 440 回合，`d164de0` 从观测重算 296,150 个决策窗，逐字节核对[离线配对报告](docs/flybrain-coast-topology.md#paired-run)。另复算 CT-04 评测 120 回合与 CT-05 两批共 560 回合。本机通过 Native 846 项、含 PyChrono 的 1,044 项、Python 标准库 56 项、研究环境 48 项。常规 Godot 回归、海岸双调度教师脚本和离线报告交互检查通过。未运行新的远端 CI。

**0.49 文档盘点（2026-12-16）。** 在 `4f2a368` 用 `companion verify` 复算四批归档。另从视野区间复核 356,704 个完整双机窗，重现原事件起点与分组，补充批次的 8 条重复记录只作交叉核对。对照 CT-10 报告摘要和 22 行分组数据。未重跑网络、采集新布局或触发远端 CI。

[Windows 工作流](.github/workflows/windows.yml)默认检查 Native、安装、合成用例、常规 Godot 回归和[海岸规则教师交互与复算](tests/coast-teacher.ps1)。PyChrono 需另选，CT-06 的真实模型、双引擎海岸回归与交互检查见[本机记录](docs/flybrain-coast-godot.md#results)。

## 从 v0.1.0 到 v0.2.0

[发布基线](https://github.com/lynxpurr/FlightLab/releases/tag/v0.1.0)已有固定侧风试飞、移动甲板和双引擎对照。开发分支在预设场景里记录首次违规、最近交会和终止原因，并用另一组操纵复核能否避免接触。具体用例和复算规则见[场景规格](docs/scenarios-v0.2.md)。

| 开发方向 | 当前能力 | 验收证据 |
|---|---|---|
| P4a 静态场地 | 开发分支已接入航门、浮标、连续净距、俯视预览和回放 | Native 与 Chrono 独立验证 S1 直航、S2 直航接触和逐步复算。Godot 检查偏航绕行与回放分支 |
| P4b 动态交通 | 开发分支已接入 S3～S5 的通勤机、气球和混合航路。移动站另行开发 | 20 个布局完成几何预检与双求解器试飞。暂停、回放接管、最小净距和接触步可复查 |
| 天气与进近 | 已接入[四组风况](docs/approach-wind-v1.json)和[通勤机横穿](docs/approach-traffic-v1.json)，可回看最近交会 | 对照正常着陆、冲突复飞与沿原操纵继续进近的接触记录。风值、交通布局和判定参数仍待评审 |
| 多机进近 | [转弯交通样例](docs/approach-multi-v1.json)支持两架脚本交通机与本机交会，自动驾驶能在复飞时向左或向右避让 | 逐机记录净距和预警，对照单独复飞与复飞后转向。交通机根据预设航迹飞行，自主决策另行验证 |

本轮规划针对脚本交通。自主 NPC、竞技玩法和神经驾驶有各自的验收条件。P4a、P4b 是[游戏设计](docs/design.md)的工作分组，M0～M6 是 [FlyBrain](docs/flybrain-spec.md) 的研究里程碑，两者都不能直接当作已发布的版本号。

<a id="flybrain-tasks"></a>
## FlyBrain 后续开发清单

2026-12-18 · [规格 0.51](docs/flybrain-spec.md#intent) · [当前任务](#intent-next) · [提示与目标选择](#intent-work) · [AF-05 探索](#af05-work) · [工程与游戏交付](#engineering-tasks) · [集成与回归](#integration) · [已完成的诊断与试飞](#flybrain-done)

<a id="intent-work"></a>
### 0.51　FLY-007 按提示选择目标

[设计与信息权限](docs/flybrain-spec.md#intent) · [研究依据](docs/flybrain-intent-research.md) · [进入驾驶的条件](docs/flybrain-spec.md#intent-gates)

**进展盘点。** P1 已核实输入隔离与原意图计分。P2 已能在同一份合成证据上核对计时、名额和成绩来源。[两项净胜数](docs/flybrain-intent-effects.md#net)已能按共用的正常名额联合核对。[输入读回](docs/flybrain-intent-evidence.md#decode)确认格式合法仍可能用错场次或地标。正式协议、训练与冻结、真实布局排除和统计门槛仍待登记。

**本地验证（2026-12-18，代码 `789d908`）。** Python 3.12 与 3.14 标准库回归各通过 593 项，每个版本均包含 313 项提示测试和 9 项 AF-05 命令归属测试。[二十三个离线入口](docs/flybrain-intent.md#checks)均无需模型或重飞。下表只列本地合成验证，尚无提示驾驶、训练或独立留出成绩。

| 已完成 | 对应提交 | 结果与限制 |
|---|---|---|
| P1 · [输入隔离、首选与到达](docs/flybrain-intent.md#run) | `e0d88f4`、`a0dc30b` | 8 条有提示、4 条无任务。换约定时 6 对驾驶输入字节相同。4 条手填事件中首选和到达各成功 1/4，分属不同记录 |
| P2 · [配对、时钟与判区](docs/flybrain-intent.md#suite) | `dd175b0`～`da63c98` | 56 条记录、112 窗。另有 2,352 次时序检查及 43,904 次目标计分，均不增加试飞样本 |
| P2 · [切分与预算](docs/flybrain-intent-design.md#results)、[配对差](docs/flybrain-intent-effects.md#results) | `68363be`、`2b72868` | 872 个符号名额含 32 个示范名额。另用 72 对手填结果复算均差及缺失范围，729 种抽法与精确分解一致 |
| P2 · [双侧排程与跨表一致性](docs/flybrain-intent-effects.md#schedule) | `1bee87a`、`5814761` | 拒绝 480 次同值错源。16 张表共 1,920 行，其中 480 行重复引用正常成绩，去重后是 720 个任务各 2 项指标 |
| P2 · [从交付与距离复核成绩](docs/flybrain-intent-evidence.md#results) | `544e694`～`60d4ffa` | 12 条同步日志、23 个采样窗，能判定 9 个任务。18 个结果已知，1,422 个未知。两个对照共同填错也能检出 |
| P2 · [跨步送达与原始日志联查](docs/flybrain-intent-evidence.md#clock) | `f12e7d6`、`43c76a0` | 第二窗 16 次及时、12 次迟到、4 次未见。另有 1 次接管只采首窗。共 33 次检查、49 个有效窗，未新增成绩 |
| P2 · [持续提示草案与反例](docs/flybrain-intent-review.md#draft-checks) | `4d2a3d1`、`15a2d73` | 核对 4 条独立手填的四轴记录及配对差的条件上限。未变对同分时，正常减打乱的全计划均差最多为 1/2。未登记驾驶 |
| P2 · [可见性与采样字节](docs/flybrain-intent-evidence.md#sense) | `488787c`、`f109024`、`64de540` | Python 与 C# 的 126 行一致。按时采样 49 份，共 1,440 字节。迟到和截至末步未见均未取观测 |
| P2 · [采样截止证据](docs/flybrain-intent-evidence.md#deadline) | `4ff0773`、`9fe1639` | 截止时 16 次及时、16 次超时、1 次未发起。改变旁观期限的 16 对判定一致，逐项移除证据时只有该项未知 |
| P2 · [协议字段和会话时序](docs/flybrain-intent-review.md#protocol-fields) | `da238b1`、`efcde46`、`838a907` | 手填字段分流，12 行手算、64 种暂停和回看组合、4 条逐轴记录均吻合。未接入真实会话 |
| P2 · [预算与分母](docs/flybrain-intent-design.md#costs) | `7da63c8`、`06ef187` | 3 个成本算例、8 张首选空表与手算一致。配置上限未知与零拟合分开，未锁定正式预算 |
| P2 · [改名与镜像查重](docs/flybrain-intent-design.md#identity) | `f058fc9`、`9050e9b` | 14 次历史别名、42 次重复组反例与手算一致。未验证真实布局身份 |
| P2 · [拟合编号和示范来源](docs/flybrain-intent-design.md#fit-sources) | `250d209`、`f8d7f19` | 6 个编号共 96 次引用，去重后 32 个示范名额，840 个评测名额引用均吻合。没有训练产物 |
| P2 · [步间穿越证据](docs/flybrain-intent-zones.md#segments) | `43aa85f`、`44a6e21`、`7872d86` | 11 个手算例与 110,000 种组合逐项复核。只验证旁观侧直线插值算例 |
| P2 · [切分与接管](docs/flybrain-intent-zones.md#split-steps) | `de52c74`、`f92120e` | 120 次按手算还原段内时刻或截断。旧同步目录的 12 条记录均无段证据，原端点成绩不变 |
| P2 · [固定间距](docs/flybrain-intent-zones.md#separation) | `616a454`、`448932f` | 53,091 次比较的两种算法结论一致，20 条手填记录相容。未建立真实坐标或验证可达性 |
| P2 · [四格联合结果](docs/flybrain-intent-effects.md#joint) | `aa89172`、`6d87d88` | 6,561 种状态与 65,536 次补全相符。未将未知组合计为失败 |
| P2 · [有限读数与判区](docs/flybrain-intent-zones.md#precision) | `722244f`、`efc0d63`、`d65771f` | 1,029 组读数与独立穷举相符。12 步压力例的 91 个联合计数与手算一致 |
| P2 · [舍入与同源复测](docs/flybrain-intent-zones.md#rounding) | `7b8b913`、`003cb96`、`2d933a3` | 12,679 次读数组合和 30,675 次追加证据检查通过，刻度仅供手算 |
| P2 · [四格共用间距](docs/flybrain-intent-effects.md#joint-precision) | `5e9ae4e`、`fc6022d` | 1,250 次检查中，862 次有共同间距，388 次矛盾。未将各格可能性任意拼接 |
| P2 · [两项净胜数](docs/flybrain-intent-effects.md#net) | `21851f4`、`91313b2`、`46b86af`、`f4f26a5` | 按手算真值表穷举核对 3,000 次。同步目录另核回 8 组联合范围与原 16 表边界，未假定跨场共用间距 |
| P2 · [输入字节与场次归属](docs/flybrain-intent-evidence.md#decode) | `1d8c686`、`5eac7c7`、`789d908` | 21,504 次单比特变化中 14,918 次格式仍合法。核回 49 份输入，6 种字节中的 3 种跨场相同 |

<a id="intent-next"></a>
#### 接下来按什么顺序推进

1. [ ] **P2 · 复核采样后的回复时限。** 按[协议评审](docs/flybrain-intent-review.md#next)用手填时刻区分提示未及时送达、采样后等待回复、明确拒绝和接管。核对暂停、回看和重试是否影响计时，先写截止边界反例，不接入真实会话。
2. [ ] **P2 · 补齐登记前的待定项。** 按[六项评审意见](docs/flybrain-intent-review.md#draft)确定输入版本、可见性与数值边界、接收时限和拒绝策略。再核实候选与训练冻结方案、真实布局身份和历史排除办法、预算、判区及统计门槛。按[评审清单](docs/flybrain-intent-review.md#review-outputs)逐项核对，合成测试不能充当正式登记。
3. [ ] **P2 · 独立登记后再比较固定观测。** 涉及新候选、模型或未见布局时，按[§11.25.6](docs/flybrain-spec.md#exploration-drive-gates)和[§12.4](docs/flybrain-spec.md#intent-gates)先独立登记并本地提交，随后才可生成参考、抽取或采集。独立改变提示和地标次序，核对信息权限及读出差异。若答案泄漏或提示差异到不了输出，停止进入闭环。
4. [ ] **P2 · 开发验证后才进入独立留出。** 开发条件下逐轴核对提交、生效和中断，复算失败案例。达到预定条件并冻结后再按约定、引擎、位置与分组评测。纳入同信息直传、静默、打乱、线性及同数据训练的简单非线性对照。分别回答能否选对、提示是否有用、复杂结构是否增加收益。
5. [ ] **P3 · 目标保持和途中改令。** 持续提示取得行为证据且 [AF-07 分项重置](docs/flybrain-exploration.md#stages)可复算后，再测撤除提示。保持通过后，在同一决策前状态比较改令、重复原提示与不发新提示。
6. [ ] **独立研究 · 学习与迁移。** [§12.5](docs/flybrain-spec.md#intent-stages)将反转约定交由 FLY-005 单独验证。探索与按提示选择各自取得闭环证据后，再测模式切换。未见环境另行登记。

### 0.49　MA-04 交还后的可见性与距离保持

- [x] **[交叉核对已有记录](docs/flybrain-companion-channels.md#release-review)。** 112 场中有 38 场末段全程超距，其中 30 场从交还到结束始终单侧可见。H05 有 4 场曾连续达标 5 秒，随后失守。本次只读核对，未增加试飞。
- [x] **[核对交还边界](docs/flybrain-companion-channels.md#release-windows)。** 两次复算 9,184 个单席窗、4,592 个双机窗，输出字节一致。另用交还后 66,794 窗核回 102 场始终单侧可见、8 场短暂失联、2 场持续失联。
- [x] **[分解超距](docs/flybrain-companion-channels.md#release-distance)。** 逐步核回四类失败各 18 / 10 / 6 / 4 场，112 对峰值差均核回。8 对判定变化全部在 H05 及镜像。两次复算字节一致。
- [x] **[检查首个切换窗](docs/flybrain-companion-channels.md#release-probe)。** 224 对固定输入比较中，两轴操纵均改变，满足相邻时长闭环对照的启动条件。
- [x] **[验证原路径并比较相邻时长](docs/flybrain-companion-channels.md#release-timing)。** 90 窗的 112 条记录字节一致，新增 224 场。89、90、91 窗各合格 72、74、74 场。提前一窗后 H03 恢复可见仍超距，H05 另失两场。保留 90 窗，结束时长对照。

### 0.49　MA-04 搜索后交还的可见性

- [x] **[核对异常机距与中断实际影响](docs/flybrain-spec.md#companion-search-visibility)。** 在所有 112 场完整记录中查交还前后可见位，逐对核对 224 场中断实际清零的方位，[214 对改变操纵](docs/flybrain-companion-channels.md#search-visibility)，4 对无可见方位，6 对非零方位未形成脉冲。

### 0.49　MA-04 搜索期机体量化与读出系数

- [x] **[固定输入分解](docs/flybrain-spec.md#companion-search-factors)。** 从 56 场完整记录取每席的有效搜索窗，交叉比较两种机体表示和两种系数。两条计算顺序分别核回横滚和偏航差。单列沿最后可见方位符号的偏航差、连续同号段、单精度和限幅掩盖的差异。[47,172 窗复算](docs/flybrain-companion-channels.md#search-factors)两次一致，标准库 138 项、研究环境 48 项通过。
- [x] **[固定闭环条件](docs/flybrain-spec.md#companion-search-factor-trials)。** 保留本席首次失联期切换、两个中断时点与四种搜索期读出。先按起飞驾驶固定原场和交换场的对应关系。
- [x] **补齐两种组合。** 只新增教师系数配量化机体和直传系数配连续机体，共 168 场。检查旧入口字节、异步边界和错配。
- [x] **分解重见时间和距离余量。** 复用原场、交换场各 84 场，从日志核回 336 场的配对、两条计算顺序与交互项。[换系数的时钟差](docs/flybrain-companion-channels.md#search-factor-results)随机体表示变化。

### 0.49　MA-04 搜索期和交还后的方位中断

- [x] **[分离完整场余量与中断损失](docs/flybrain-spec.md#companion-search-gaps)。** 复用搜索期交换的 28 场完整参照，另飞两个延时共 56 场，逐方向核回四场结果、配对差与合格变化。[直传 5 秒组](docs/flybrain-companion-channels.md#search-gaps-results)恢复 4 个合格方向，14 个方向的 ΔM 则全部下降。

### 0.49　MA-04 首次失联前与搜索期间

- [x] **[核对早期读出](docs/flybrain-spec.md#companion-early-readout)。** 对两种来源轨迹的相同输入比较读出，在首次失联前和失联搜索期间分别检查横向操纵、限幅与搜索填入。[23,588 个搜索窗](docs/flybrain-companion-channels.md#early-readout)只量化方位均无影响，两读出逐窗有差。标准库 125 项、研究环境 48 项通过。
- [x] **[失联期闭环对照](docs/flybrain-spec.md#companion-search-readout)。** 新飞 28 场，只在本席首次失联搜索时互换横向读出。[逐场核对](docs/flybrain-companion-channels.md#search-readout-results)共同前缀、重见与交还时机距，复飞并独立复算。

### 0.49　MA-04 交还前的距离差

- [x] **[核对时钟对齐](docs/flybrain-spec.md#companion-clock-alignment)。** 从原有 28 场逐席定位失联、重见和交还，比较同一步和各自事件步的距离差，分开报告 14 个方向。[重见步的取样方式](docs/flybrain-companion-channels.md#clock-alignment)改变了 10 个方向的机距差符号。两轮输出逐字节一致，标准库 120 项和研究环境 48 项通过。

### 0.49　MA-04 切换时刻

- [x] **[区分交还、中断和恢复时段](docs/flybrain-spec.md#companion-switch-time)。** 复用两批参照，新飞 196 场。按方向比较交还和中断开始时切换、恢复时切换以及全程原驾驶。分别核回两条路径上的余量变化。
- [x] **[核对时段差异](docs/flybrain-companion-channels.md#switch-results)。** 直传起飞、交还 5 秒后中断，在交还、中断开始、恢复时切教师或不切换时依次合格 8、4、6、6 个方向。两条路径的绝对余量差均以交还前一项最大。

### 0.49　MA-04 恢复后的读出系数

- [x] **[固定表示，交换系数](docs/flybrain-spec.md#companion-coefficients)。** 验证逐席切换、异步和重放，覆盖原条件下的 448 场。逐方向对照上一批 224 对，分开核对完整场、20 窗中断场以及二者的余量差。
- [x] **[核对两批结果](docs/flybrain-companion-channels.md#coefficient-results)。** 复飞及独立复算逐字节一致。交换后逐方向判定不变。固定恢复后的读出，直传前段的中断场余量在所有 224 个对照中均较低。

### 0.49　MA-04 方位恢复后的距离余量

[§11.24.7](docs/flybrain-spec.md#companion-recovery)保留全部 28 个已见条件。固定各驾驶系数，恢复后的量化改变末段距离余量，没有一种表示能挽回直传 5 秒组丢失的四个方向。

- [x] **[重建恢复时刻](docs/flybrain-companion-channels.md#recovery)。** 84 场原记录、56 对，两次复算逐字节一致。直传 5 秒组丢失的四个方向在恢复采样步已相差约 4.2 或 12.1 厘米。
- [x] **[验证切换与原路径](docs/flybrain-companion-channels.md#recovery-run)。** 已测固定输入、异步、暂停、共同提交与重置。84 场原路径逐行指纹相同。
- [x] **[完成闭环与独立复算](docs/flybrain-companion-channels.md#recovery-results)。** 另飞 336 场，含参照共 420 场。复飞和独立复算均逐字节一致。224 对中保持 142、丢失 18、新增 0、均未合格 64。直传 5 秒组只量化机体时另失去 H06 及镜像。
- [x] **[复核超距区间与峰值时刻](docs/flybrain-companion-channels.md#recovery-tail)。** 同批 224 对中有 49 对峰值时刻错开。H06 两方向只在末段开头超距，回到范围内后只剩 567 个完整区间。事后诊断未另飞。

### 0.49　MA-04 已完成的开发验证

**[试飞计数](docs/flybrain-companion-release.md#inventory)。** 已集成九批 4,632 场，加上本地 1,540 场共 6,172 场、43,741,816 个共同物理步，含重复参照。分开统计重聚、连续 5 秒、首次达标后未中断和终场前 5 秒合格。

**持续结伴与持续跟随分开验收。** 原 20 窗记忆的首次留出全开、全关仍各 0/8。已见布局下，最后方位搜索使 H02～H08 的两席再次互见。原搜索重聚后的 15,206 个距离合格帧均不满足航向要求。最后方位组加上定时反向转弯后，部分方向达到持续结伴，首次达标的 5 秒内均为单侧可见。H01 扫视仍受初始方向影响。

- [x] **核对归档。** `70629f0` 记录[三批 312 场与补充 16 场](docs/flybrain-companion.md#inventory)的离线复算、分母与重复条件。原始记录和计分不变。
- [x] **逐场失败表。** 按[§11.23](docs/flybrain-spec.md#companion-stages)从原记录重建可见段，列出首次互见、分离、单侧重见、双方重聚及结伴。区分起点与确认步，标出不适用和早停，复现 104 场遮蔽、16 场未互见、176 场分离后未重聚及 16 场接触。
- [x] **自动化边界检查。** 补充短窗、重聚后早停、角度跨零、镜像、乱序、记录篡改和错配反例。合成正例与历史负例分开。同一输入两次输出的数值明细须一致。
- [x] **已见布局的搜索对照。** [§11.24](docs/flybrain-spec.md#companion-search) 的规则驾驶和直传已完成。验证本机信息隔离、双席重置和遮蔽。保留 Shallow 既有接触以及扫视和固定方向的 20 场新增接触。
- [x] **评估是否进入独立试飞。** [原搜索逐帧核对](docs/flybrain-companion-search.md#audit)表明两种驾驶均能复现重聚，原搜索未达到持续结伴。后续转向和交还对照已使用同一批布局选参。暂缓双神经对照和正式独立试飞。
- [x] **[重见后的转向与结伴](docs/flybrain-companion-turns.md#matrix)。** 比较前段三种搜索与后段双席、单席开关及特殊视野。最后方位搜索、双席反向转弯时，教师 12/14、直传 10/14 个方向达到重聚后持续结伴。改平和单席同号转弯共新增 26 场接触。
- [x] **[撤除标记检查](docs/flybrain-companion-turns.md#feedback)。** 原搜索 84 场均改变航迹。反向转弯接管后，撤除标记会改变原驾驶指令，84 场实际操纵和航迹均未变。
- [x] **[交还横向控制](docs/flybrain-companion-release.md#normal)。** 最后方位组交还后继续搜索，教师和直传各 0/14 个方向维持达标。[交还时停止失联搜索](docs/flybrain-companion-release.md#stop-search)后，两种驾驶各升至 10/14，均为 H04～H08 及其镜像。
- [x] **[延迟撤除同伴标记](docs/flybrain-companion-release.md#delayed)。** 交还 5 秒或 15 秒后撤除双方标记，两种驾驶末段合格数均从 10/14 降至 0/14。成功方向只有单侧可见。原留出结果不变。
- [x] **[观测通道的作用](docs/flybrain-companion-channels.md#results)。** 完成 96 项固定对照、280 个已有条件和 756 个通道干预。交还并停搜后，仅清方位即复现撤除航迹。仅清仰角未改变实际操纵。
- [x] **[短时中断后恢复方位](docs/flybrain-spec.md#companion-gaps)。** 84 个参照与上一批一致。中断 1 窗均保住原达标方向。交还 5 秒后中断 20 窗，直传失去 H04、H05 及镜像。中断 100 窗后两时点都没有方向达标。
- [x] **[固定观测下的量化差异](docs/flybrain-spec.md#companion-quantization)。** 已按方向核对距离余量，固定读出后分别检查方位和机体量化。可见时方位量化造成的平均操纵变化较大。两种驾驶的通过数差异仍无法单独归因。

### 0.49　独立评测的前提

**独立评测暂缓。** 当前只验证已见条件下的单侧反馈，双向互动和独立泛化均未证明。若进入正式试验，在抽取未见布局、生成参考或采集前单独提交候选、布局划分、对照、判据和预算。

### 0.50　AF-05 无模型试飞与合成输入验证

**本地验证（2026-12-17）。** `0321707` 的 Python 3.14 标准库测试共 271 项通过，其中 105 项探索测试在 Python 3.12 下也通过。另有研究环境检查 48 项通过。引擎沿用 `381faeb` 的验证，Native 1,058 项，含 PyChrono 的集成检查共 1,256 项。此后 AF-05 变更仅涉及离线脚本、测试和文档。

**场次口径。** 24 场 Native 试飞共 329,784 步、54,968 个决策窗，另计于 [MA-04 的 6,172 场](docs/flybrain-companion-release.md#inventory)之外。复飞文件和独立复算的重复输出分别逐字节相同。下列符号历史、角度、断点和采样检查均不增加试飞场次。

- [x] **[AF-05 无模型网格计分](docs/flybrain-exploration.md#grid-run)。** 完成逐格停留、覆盖、重访和航程复算，2,401 条人工线段的访问顺序与独立计时结果相同。
- [x] **[AF-05 同预算与共同末步比较](docs/flybrain-exploration.md#pair-run)。** 已用人工轨迹验证提前终止、空分母、缺失证据、共同前缀与错配拒绝。
- [x] **[AF-05 无模型驾驶对照](docs/flybrain-exploration.md#baseline-run)。** 24 场重放、复飞及独立复算通过。按预算末值和共同末步比较，6 对覆盖差反号。局部规则每场 23 段始终同向。
- [x] **[核对固定方向表](docs/flybrain-exploration.md#baseline-turns)。** 局部规则 19,200 窗、115,200 步全部相同。176 次下一段决策时，横滚角均已与前段指令方向相反。
- [x] **[外部驱动与手算对照](docs/flybrain-exploration.md#drive-plan)。** 320 个模式窗、30 对。背景、新颖性与习惯化分别改变 20、29、41 窗的刺激。交替输入下习惯化只改变内部状态。
- [x] **[独立复算与信息隔离](docs/flybrain-exploration.md#drive-audit)。** 核对全部 7,776 条五窗序列、155,520 个模式窗，重置、暂停、饱和、恢复、镜像、缺失拒绝和信息隔离通过。两次报告字节一致。
- [x] **[合成横滚角映射](docs/flybrain-exploration.md#bank-run)。** 16 对扰动、5,832 条三窗边界历史通过。跨档后新颖性和习惯化的刺激差延续到下一窗。
- [x] **[合成记录的分层计数](docs/flybrain-exploration.md#layer-run)。** 四对手填记录验证读出未变、限幅抵消、提交尚未生效及末窗截断。未测层与无差异分列。
- [x] **[算术读出对照](docs/flybrain-exploration.md#readout-audit)。** 按[登记](docs/flybrain-exploration-readout-plan.md)复算 132 对、311,040 个穷举读出窗。限幅后仍有历史差异的组数为增益新颖性 8/30、习惯化 16/30。
- [x] **[读出需要多少前史](docs/flybrain-exploration.md#readout-depth)。** 新颖性增益只需上一窗。习惯化即使共享最近 512 窗仍可能不同，状态遍历和反例证明没有固定有限回看长度。
- [x] **[外部状态与分段重放](docs/flybrain-exploration.md#checkpoint-audit)。** 54 个断点和 9,331 个前缀恢复通过。16 条交替历史完整恢复均一致，只回看末段有 8 条偏离，清零计数则全部偏离。
- [x] **[增量校验](docs/flybrain-spec.md#exploration-segments)。** 绑定前一断点、窗号范围和观测摘要。短序列与完整前缀校验一致，1,020 种计数组合通过。
- [x] **[写入中断与冷启动](docs/flybrain-exploration.md#segment-recovery)。** 第 35 段写到一半中断，新进程核回前 34 段并补齐 50 段。所有正式文件与一次写完的结果相同。
- [x] **[长记录复算](docs/flybrain-exploration.md#segment-audit)。** 84 个段末、80 个首窗及其后继断点一致。校验观测交付量由 187,372 窗降到 16,396 窗。
- [x] **[合成读出的采样时刻](docs/flybrain-exploration.md#sampling)。** 两种时钟、49 个末步、12,936 次配对检查通过。延迟一窗时固定输入与扰动组分别少采到 26、2 个末窗差异。

<a id="af05-work"></a>
#### AF-05 后续任务与依赖

1. [x] **P1 · 手算控制来源。** [七条记录](docs/flybrain-spec.md#exploration-ownership)的 B 生效步数为 6、0、0、1、0、2、2。时刻 8 同值接管，归属从第 9 步起不同，数值没有变化。
2. [x] **P1 · 独立复算。** [逐步回放与区间复算](docs/flybrain-exploration.md#ownership)核对 73 步、292 个轴值及其来源。9 项测试通过，两次报告字节一致。未接入驾驶。
3. [ ] **独立评审 · 从读出到操纵。** 先核对[已有输入依赖](docs/flybrain-spec.md#exploration-drive-gates)能否排除纯时序表，列清尚缺的提交、生效和覆盖证据。若时序表可复现，停止该项收益归因。若提出闭环比较，保留静默、时序、随机转向、同编码直传和连续角度对照。新候选、模型接入和未见布局须在生成参考、抽取或采集前另行登记并本地提交。

**其他分支的约束。** AF-02 保持冻结，Original 为默认编码。MA-04 保留 90 窗和原留出结论，不再扫描时长。双神经扩展暂缓。CT 保留原调度和评分。[工程与游戏交付](#engineering-tasks)另列，当前不纳入 AF-05 合成验证。

- **AF-04 暂缓 v7。** [v6](docs/flybrain-rate-v6.md#results)冲突恢复 4/4，无冲突直行 2/4，低于 3/4 的目标。[G、T、Q 已见网格](docs/flybrain-rates.md#coverage)中每种驾驶的 1,536 条冲突历史都未延迟，260 条延迟均来自无冲突层。[固定等待](docs/flybrain-wait-cost.md#results)使 Q 组八个冲突方向都损失净距。未定冲突的实际代价仍无样本，重启条件见[§11.22](docs/flybrain-spec.md#adaptive-coverage)。
- **海岸归因。** CT-10 已完成，保留原图和直传基线。若继续检验拓扑收益，先提出能区分任务表现的判据，再独立登记。不得在原留出上重选最有利的布局或读出。

<a id="engineering-tasks"></a>
### 工程与游戏交付

- [x] **P1 · 集成验证。** PR #14～16 已合入 `develop`。[审查与回归](#integration)覆盖 0.41～0.49。PR #16 的三轮常规 CI 均跳过可选 PyChrono。本机复查 Native 947 项、含 PyChrono 1,145 项和 Python 标准库 91 项通过。集成数包含 Native。
- [ ] **P1 · 游戏 v0.2.0。** 按[发布前复核清单](docs/scenarios-v0.2.md#release-review)评审参数，分引擎重放 S1～S5、53001～53004、54001～54002、55001～55003。保留预期接触对照，核对首次违规、终止、复飞和回放接管。
- [ ] **P2 · 海岸耐久。** 固定机器、渲染负载、引擎、驾驶和种子，分开复测[两种调度](docs/flybrain-coast-timing.md#comparison)。记录长场倍率、等待分位数、内存、迟到回复、接管及退出回收，保留失败日志。
- [ ] **P2 · 复现与分发。** 给报告补上跨版本对照及失败定位。分别验证普通游戏与可选研究环境的干净安装、模型边界和[回滚](docs/flybrain-spec.md#delivery)。
- [ ] **P3 · 后续工具。** 按[游戏里程碑](#game-milestones)先统一重置、观测和操纵接口，再推进模仿学习与强化学习评测。

<a id="flybrain-done"></a>
<details>
<summary>已完成的等待、海岸与避让工作 · 0.44～0.48</summary>

### P1 · 0.46　AF-04 自适应等待和独立等时对照

- [x] **盘点已见样本。** [分批、分层复算](docs/flybrain-rates.md#coverage)固定与延后判断。原位和网格分列，保留[早期同图搜索](docs/flybrain-precision.md#transitions)中每种驾驶的 574 项未解记录。
- [x] **逐窗测试。** 按[§11.21](docs/flybrain-spec.md#adaptive-wait)给两个实例逐窗送入合成双眼输入。覆盖正负阈值相等、首次确定、缺眼、截止、提前终止、锁定及重置。验证第 23～32 窗的决定与操纵最早生效步。
- [x] **独立计算等待长度。** 开发策略和等时对照只读各自已送达图像。交换执行顺序和修改未来帧均不得改变决定。记录等待结束窗和首次分歧，核对决定前的脉冲、操纵及世界状态。对照结束等待即开放。
- [x] **[回放并量出开销](docs/flybrain-rates.md#adaptive-replay)。** 按批次、驾驶、布局、方向及相位逐条核对决定窗。开发策略复现延后方案的屏蔽标记，等时对照一律开放。核对原位 Q07、Q08 的第 29、31 窗。报告每窗耗时、记忆开销和最迟决定路径，复算 v6 与固定等待原批次。
- [x] **检查报告能否识别覆盖不足。** 按[§11.22](docs/flybrain-spec.md#adaptive-coverage)用合成样例验证零触发、仅单向、仅一个双向布局、多个双向布局、早停和对照失配。无样本时不填零损失，技术失败保留原记录。
- [x] **评估是否进入下一轮闭环。** [审查结果](docs/flybrain-spec.md#adaptive-coverage)暂缓 v7，未定冲突无样本。若推进，单独提交正式登记，冻结候选、未见布局、最低覆盖、效果判据、预算与失败处理，再生成参考轨迹及采集。保留 v6 原成绩。

### 0.46～0.48　海岸调度与连接对照

- [x] **P1 · 0.46 · CT-07 基线。** 保留原调度，[带界面计时](docs/flybrain-coast-timing.md#results)完成两个引擎、两种策略的 4 个预热和 12 个计时回合。由日志重算运行倍率、帧间隔和等待分位数，区分回调耗时与等待回复。
- [x] **P1 · 0.46 · CT-07 回归。** [可选调度](docs/flybrain-coast-timing.md#comparison)同机复测为 0.99921×～0.99994×。两引擎另测 40 个公开回合全部对齐 CT-04，复核暂停、回看、接管、迟到回复和故障退出。
- [x] **P1 · 0.47 · CT-08。** `ce1d5e1` 先登记，`02db708` 实施。三图各从原图复建两次，目标摘要、修复记录、18 条锁定直连和[结构判据](docs/flybrain-coast-topology.md#results)全部通过。
- [x] **P2 · 0.47 · CT-09。** `e5454e6` 登记，`7baa537` 封存，`cbf5197` 复算 80 回合的信号传递，`7112e65` 冻结[匹配读出](docs/flybrain-coast-topology.md#signal-results)。
- [x] **P2 · 0.48 · CT-10。** 按[登记矩阵](docs/flybrain-coast-topology.md#holdout)完成 440 回合。分图、分引擎报告[400 对结果](docs/flybrain-coast-topology.md#paired-results)，分别复核计数、实际操纵、净距和任务成绩。

### P1 · 0.44　AF-04 离线诊断（已集成）

- [x] 复核 0.43 两批报告的摘要和分母，记录[跨窗速率初查](docs/flybrain-precision.md#rate)与零偏移反例。当前只有已见数据的描述性结果。
- [x] **输入与回归。** 读取同批纵移与精度报告，按摘要和四个键配对。检查错批、漏窗、重复、缺眼和未来帧隔离。沿用原两个诊断入口及报告格式。
- [x] **逐窗比较。** 对原灰度重心与三档区间分列原位、全网格、各批与合并结果。保留决定上下界的全部并列项，逐次移去一个完整布局，重点追踪 T01、T08。
- [x] **追踪同一历史。** 在原 0.35 像素判据下列出首次确定、反转、重回未定和不可用。对照实际执行过的第 23、32 窗决策及等待代价。
- [x] **比较跨窗分界。** 先复现第 16～32 和 23～32 窗的像素、像素/秒结果，再列所有起始窗至第 32 窗的变化。检查读数与阈值同时换算后同窗判断的一致性。
- [x] **交付复核。** [诊断和反例测试](docs/flybrain-duration.md#run)与结果分开提交。两轮确定性输出逐字节一致，独立核对 38,080 条间距记录，保留重叠与无解窗段。

### P1 · 0.45　AF-04 判据筛选与 v6 独立闭环（已集成）

- [x] **决定是否进入闭环。** [73,728 条开发判断](docs/flybrain-rates.md#run)均已复核。按事先列出的顺序选第 23 窗、1/256、每秒 1/4 像素，保留四项未定回退。
- [x] **先登记再采集。** [独立登记](docs/flybrain-rate-v6-plan.md)冻结 Rate、Q01～Q08 及镜像、等时对照、失败处理和判据。
- [x] **验证实际收益。** [768 场复算和网络重算](docs/flybrain-rate-v6.md#run)通过，冲突层达标，无冲突层未达标。同编码直传复现全部实际操纵和航迹。
- [x] **复核未定回退。** [已见等待历史](docs/flybrain-rate-v6.md#waiting)显示，1/256 原位下 Q07、Q08 分别需要再等 6、8 窗。
- [x] **检查相位影响。** [Q 组 61,440 个读数](docs/flybrain-rate-v6.md#grid)中，各档冲突均未延迟。1/256 仍有一对镜像到截止窗未定。已重绘复核取整差异。
- [x] **量化等待代价。** [80 场固定等待](docs/flybrain-wait-cost.md#results)均完成并恢复，72 对相邻窗中 8 对净距反向变化。

</details>

## FlyBrain 研究进展（2026-12-18）

[平飞 B1](docs/flybrain-spec.md) 和 [海岸 Coast-B0](docs/flybrain-coast-training.md#results) 都能用神经计数完成各自的任务。两者共用 18 对刺激与读出节点，观测、训练尺度和输出不同。现有对照未显示网络中其余连接带来额外收益。海岸试飞已验证任务成绩与回放一致性，[带界面 S5 同机短测](docs/flybrain-coast-timing.md#comparison)中，默认调度约 0.833×，可选调度约 0.999×。

| 阶段 | 进展和验收依据 |
|---|---|
| M0 平飞基线 | 已完成。两个求解器分别测得零输入 0/32、手写反馈控制 32/32。配平诊断单列，详见规格第 8.3 节 |
| M1 全脑探测 | 独立 CPU 运行验证连续推进、刺激切换、复现和隔离。见[条件与成本](docs/flybrain-probe.md) |
| M1.5 稀疏计算 | 已接入 C++ 稀疏 CPU 后端，对指定参考刺激逐脉冲复现 Brian2。OpenCL 只作离线压力测试，未接入 NPU |
| M2 外部控制 | 已用模拟进程验证协议、超时、暂停、手动接管、回放分支和离线复算。保留本地 Z/R 对照 |
| M3 真实闭环 | 已在 Native 完成[固定映射诊断](docs/flybrain-full.md)，逐窗复核刺激、脉冲、动作和飞机反馈。平飞恢复未过线 |
| M3 补充诊断 | 已做[自由试飞与弱信号检查](docs/flybrain-free.md)。中性输入有低头偏置，部分低强度刺激无法驱动滚转或油门 |
| M4 外围训练 | [B1](docs/flybrain-b1.md) 冻结连接组，只训练 18 个读出系数。Native 闭环验证 6/6，留出 8/8，正式扰动 32/32 |
| M5 跨引擎与归因 | 同一 B1 在 Chrono 也达到 32/32，E2 通过。静默读出为 0/32，错时和直接映射均为 32/32，E3 未通过。[固定 A1 与三组随机重连 W](docs/flybrain-study.md) 在两引擎各为 0/32 |
| M5 补充实验 | 独立中途扰动中，B1、B2、D 和 R 各 8/8，无扰动指令回放 0/8。B2 在公开平飞中比 B1 降低四轴总变差约 82% |
| AT-11～16 归因 | [复核 B1 的非零输入窗口](docs/flybrain-study.md#count-agreement)后，两套引擎各有超过 99% 的窗口满足全部 18 路输入与下游计数相等。[独立试飞与复算](docs/flybrain-attribution.md#paired-flights)显示，编码直传和三组保留直连的重排在两种读出与两套引擎上各通过 32/32。动作和操纵总变差可有差异，B1 净胜数均为 0 |
| AT-17～18 开发集 | [组合跳变与连续跟踪](docs/flybrain-feedback-dev.md)共复核 100 个回合。两引擎各自的双轴扰动中，规则教师恢复 8/8，零输入恢复 0/8。动态航向和 24 秒变风能区分这两组，16 秒变风下教师也超限 |
| AT-19 留出评测 | [432 回合双引擎评测](docs/flybrain-holdout.md#results)已完成。B1 与冻结直传在主比较中逐例打平。D 通过数与 B1 相同，恢复更快、跟踪误差更低。没有观察到 B1 的额外优势 |
| M6 本机交付与回滚 | B1 在两套引擎各完成 10 分钟带界面耐久和 20 次应用内接管，达到本机 E4。[独立源码复核](docs/flybrain-m6.md)通过，覆盖拒绝错误模型、接管和隔离配置后重启。未做空白系统安装或发行审批 |
| CT-03 与 CT-04 基线 | [海岸协议 v2](docs/flybrain-coast.md)双引擎共 80 回合，逐窗复核 38 维输入。零输入各 4/20，同观测规则教师各 20/20、零接触 |
| CT-04 海岸神经闭环 | [Coast-B0](docs/flybrain-coast-training.md#results)只训练偏航读出。独立留出、公开回归在两引擎分别通过 20/20，零接触。54,927 个决策窗的下游计数都与输入刺激次数一致，未显示额外的拓扑收益 |
| CT-05 海岸驾驶对照 | [560 个新增回合](docs/flybrain-coast-controls.md#results)已复算。新布局每引擎 B、P、D 各 20/20，屏蔽邻近实体后 M 各 16/20，S、T 和三张重连图各 4/20。脉冲直传复现 120 对实际操纵和轨迹 |
| CT-06 Godot 海岸驾驶 | [独立入口与回放](docs/flybrain-coast-godot.md#results)已验证。两个引擎各 20/20、零接触。40 个公开回合与 CT-04 的状态、世界、得分和神经通信记录相符。接管、迟到回复和进程回收测试通过 |
| FLY-003 单机探索 | [AF-04 结果与证据范围](#autonomy)覆盖双眼视觉、横穿和航路恢复。等待与回退已用旧记录复核，未覆盖未定冲突，暂缓 v7。[AF-05](#af05-work) 已完成无模型试飞、合成读出采样和手填命令归属复算 |
| FLY-004 多机互动 | [MA-04 留出](docs/flybrain-companion.md#holdout)中记忆全开、全关均为 0/8 组重聚。[原搜索](docs/flybrain-companion-search.md#audit)能重聚。[双方交还并停搜](docs/flybrain-companion-release.md#delayed)后，最后方位组观察到影响末段维持的单侧反馈，未验证双向合作 |

<a id="next"></a>

### 海岸任务的依赖与验收

海岸任务按下表推进。[自主探索与多机互动](#autonomy)单列开发顺序。CT-07 带界面计时与 CT-08～10 的结构、信号及命令行闭环验证分开报告。

| 优先级与任务 | 交付和进入下一步的条件 |
|---|---|
| 已测 · CT-07 调度对照 | [同机复测与逐例复算](docs/flybrain-coast-timing.md#comparison)通过，保留原调度与可选开关。长期耐久另测 |
| 已测 · CT-08 保留直连的构图 | [图身份与结构检查](docs/flybrain-coast-topology.md#results)通过。三图均保留 18/18 条直连，整图改边率 99.389808%～99.393526% |
| 已测 · CT-09 信号与拟合 | 复核 54,927 个同输入窗并冻结读出。L1 与 L3 的第 17 路差异均传到单精度偏航，L2 原读出下未见差异 |
| 已测 · CT-10 新布局评测 | [11 组 × 20 回合 × 2 引擎](docs/flybrain-coast-topology.md#paired-results)已复核。每引擎除零输入外均通过 20/20。固定原读出后，L1 各有 16 对操纵不同，L2、L3 与原图逐步一致 |

[研究规格](docs/flybrain-spec.md#coast-next)列出各阶段的验收边界。游戏 v0.2.0 另需评审风况、交通预设和判定参数，补做同种子回放与复飞复核。连续避让、动态改航和自动返航着陆留待场景扩展。可选研究环境的空白系统安装与分发审查仍待完成。

<a id="autonomy"></a>

### 自主探索与多机互动

**[AF-01 单机短测](docs/flybrain-exploration.md#first)和 [AF-02 地标对照](docs/flybrain-landmarks.md)已合入开发分支。** [MA-01](docs/flybrain-interaction.md#results) 已验证两架规则飞机同帧决策并合入开发分支。[MA-02](docs/flybrain-encounter.md#results) 已合入开发分支，完成神经驾驶员与预录同伴、规则 NPC 的对照。[MA-03](docs/flybrain-twin.md#results) 已在开发分支提供 Native 双脑共飞，支持 [Godot 实时观察](docs/flybrain-twin.md#viewer)。[60 秒延长观察](docs/flybrain-twin.md#free)里双方交错后均未再看见同伴。[MA-04](docs/flybrain-companion.md#matrix) 中，短期方位记忆改变了本机转向，主实验 76 对神经和直传双机状态逐帧相同，未见重聚。

**从 v5 到 v6**　[v5 提前判断](docs/flybrain-timing-v5.md#results)收回部分冲突净距，但失去两组无冲突直行。T01、T07 的[第 32 窗读数](docs/flybrain-timing-v5.md#clock)表明，延长观察也可能使两层读数重叠。[亚像素复核](docs/flybrain-sampling.md#phase)显示，按原灰度重心计算，T 组每个受测窗都存在跨相位重叠。[两行灰度估计](docs/flybrain-sampling.md#symmetry)减小了最大误差，但只覆盖两行对称的亮斑。[纵移复核](docs/flybrain-vertical.md#bounds)给出了不要求上下对称的漂移区间。[六个未定窗](docs/flybrain-vertical.md#inventory)中，T 组第 27、32 窗各有 256 项未定，连续投影却分别在阈值两侧。[完整重绘](docs/flybrain-precision.md#stereo)在这两个窗分别找到 4、256 项同图跨阈值反例。[0.44 时长诊断](docs/flybrain-duration.md#start)显示，在全网格以速率比较时，三档能与后续窗共用分界的最早起点为第 20、19、18 窗。[v6](docs/flybrain-rate-v6.md#directions)在固定第 23 窗遇到四次未定回退。

| 顺序 | 工作与依赖 | 如何验收 |
|---|---|---|
| 已集成 · FLY-003 | AF-01 无航门空场、分段记录与复算 | 两个镜像初态 × 两套输入 × 两次重复。8 次短测共 57,600 步、9,600 窗。另测零输入连续观察、暂停、接管中断和缺项拒绝 |
| 已集成 · AF-02 | [地标响应与复算](docs/flybrain-landmarks.md#results) | 8 个示范、80 个开发回合，11,200 个神经窗重新计算通过。10 对神经与脉冲直传中有 3 对航迹不同，尚未证明结构优势 |
| 已集成 · MA-01 | [共享时钟与双规则控制](docs/flybrain-interaction.md#clock) | 15 场 18,000 个共同物理步已复算。颠倒调度和回复顺序后结果一致，第二架求解失败时两架均保留上一共同帧 |
| 已集成 · MA-02 | [神经驾驶员与规则同伴](docs/flybrain-encounter.md#results) | 复现 8 场单机记录，完成 28 场双机对照与 1,920 个双机神经窗重算。仅 NPC 发起扰动时出现双向操纵差异，直传复现 14/14 组世界状态 |
| 已集成 · MA-03 | [双实例共飞](docs/flybrain-twin.md#results)与[资源检查](docs/flybrain-twin.md#timing) | 重算 2,000 个隔离窗与 980 个共飞神经窗。两侧均有反馈，互相可见时直传复现双机状态和操纵。暂停接管与超时后无残留进程。观察窗口复现 Both 的 421 帧和 140 个控制窗。[60 秒延长观察](docs/flybrain-twin.md#free)中两机交错后持续分离 |
| 已复核 · MA-03 集成 | [常规 Windows 检查](#integration)与[模型和图形验证](docs/flybrain-twin.md#validation)分别列证 | 短测、长场与旧版复算入口保留。常规 CI 不运行双神经模型 |
| 已集成 · MA-04 首项 | [无模型方位记忆与独立复算](docs/flybrain-companion.md#first) | 同一布局四场共 28,800 步、9,600 个单机窗。关闭时复现 MA-03 教师长场。已检查过期、重见、席位交换、回滚和篡改反例 |
| 已集成 · MA-04 神经对照 | [固定观测、同伴角色、双机交错和扩展布局](docs/flybrain-companion.md#matrix) | 主实验重算 164,720 个神经窗。152 场闭环中 136 场完成，16 场在 Shallow 和镜像接触。已复现 MA-03 长场摘要 |
| 已集成 · MA-04 单侧视野 | [补充诊断](docs/flybrain-companion.md#visibility)及[离线报告](docs/flybrain-companion.md#replay) | 追加 16 场，重算 14,780 个神经窗。记忆全关时仅双侧接收出现接触。8 场重复基线已核对，不增加布局数 |
| 已集成 · AF-03～04 | [双眼成像、光流与避让](docs/flybrain-avoidance.md#results) | 相机 17 项检查、含模型 180 场已复算，其中 90 场与无模型批次逐帧一致。6,004 个神经窗重算通过。单帧和完整视觉各有 2 场神经驾驶接触，均为横穿交通 |
| 已集成 · AF-04 报告 | [双眼回放和空帧提示](docs/flybrain-avoidance.md#preview) | 96 场能直接定位双眼亮斑，84 场遮蔽或空场。保留最近步、可见段播放和计数差异定位 |
| 已集成 · MA-04 留出 | [预登记的重聚与持续结伴](docs/flybrain-companion.md#holdout) | 8 组新几何各带镜像。192 场全部完成，230,400 个神经窗重算通过。全开和全关均无重聚，未达标 |
| 已集成 · 单机实时双眼 | [Native 规则教师和冻结神经读出](docs/flybrain-avoidance.md#viewer) | 教师 4 场、神经 6 次窗口回归匹配原记录。面板开关复现单障碍原场，带界面检查 8 对双眼图像。耗时与仿真时间分列 |
| 已集成 · 横穿接触诊断 | [两方向逐眼测量与固定历史干预](docs/flybrain-avoidance.md#crossing) | 第 637 步操纵首次不同，第 642 步双眼位移缺测，第 696 步触边，第 711 步仍接触。神经诊断 1,190 窗，未更换候选 |
| 已集成 · AF-04 v2 | [独立横穿留出](docs/flybrain-avoidance-v2.md#results)与[编码切换](docs/flybrain-avoidance-v2.md#viewer) | 回归 180 场、留出 288 场，合计重算 43,804 个神经窗。原版与双边缘各完成 4/8 组，宽方向完成 8/8 组。神经与直传 144 对留出逐步一致。Godot 追加两场匹配 |
| 已集成 · MA-04 视野诊断 | [原始标记与分离段](docs/flybrain-companion.md#sight) | 复算三批 312 场。H01 正常视野只有 B 看见 A，其他留出正常视野场次分离后均未重见。未修改留出成绩 |
| 已集成 · 交会后航迹 | [旁观测量与回放](docs/flybrain-route-recovery.md#replay)，逐步复核 48 场 | 32 场完成复现全部 12 个区间。16 场接触保留末步，检查镜像符号、共同末步和单方提前终止 |
| 已集成 · MA-04 搜索与反馈 | [搜索](docs/flybrain-companion-search.md#results)、[转向与控制交还](docs/flybrain-companion-release.md#inventory)、[方位与仰角](docs/flybrain-companion-channels.md#results) | 搜索 780 场另计。后续九批 4,632 场含重复参照，156 场因接触终止。完整标记下的维持结果仅支持已见条件的单侧跟随 |
| 已集成 · AF-04 v3 | [新几何的分层验证](docs/flybrain-route-v3.md#results) | 288 场。外部辅助使冲突组恢复从 0/4 提至 4/4。无冲突完成且未过度转向仍为 0/4 |
| 已集成 · 交会前转向 | [方向与运动脉冲逐对清零](docs/flybrain-route-v3.md#probe) | 48 份固定历史、60,576 个神经窗。操纵变化均与直传一致 |
| 已集成 · AF-04 v4 | [视线漂移与等时等待](docs/flybrain-bearing-v4.md#results) | 480 场。保持 4/4 冲突恢复，无冲突双向完成且未过度转向从 0/4 提到 4/4 |
| 已集成 · AF-04 v5 | [提前判断与净距](docs/flybrain-timing-v5.md#cost) | 672 场，132,604 个神经窗。冲突恢复 4/4，相对 Drift 收回 2.97～6.16 米净距。无冲突直行 3/4 降到 1/4，未达标 |
| 已集成 · 观测时长 | [同一 Drift 历史逐窗核对](docs/flybrain-sampling.md#time) | 两批各 544 个读数。T 组第 23 窗无冲突方向的连续投影都未超过阈值，灰度读数有 2 个方向超过 |
| 已集成 · 像素采样 | [零偏移核对与固定偏移重绘](docs/flybrain-sampling.md#phase) | 两批共 4,096 份单眼图像与原记录一致。G 组在 8 个相位上要等到第 25 窗才全部分对。T 组第 32 窗仍有误分 |
| 已集成 · 两行估计 | [同一时刻比较亮斑位置误差](docs/flybrain-spec.md#symmetry) | T 组八相位最大漂移误差从 0.124575 降至 0.004113 像素。仍有 14 条变差，原阈值下第 23 窗无冲突全部开放 |
| 已集成 · 适用范围 | [纵向偏移与漂移区间](docs/flybrain-vertical.md#bounds) | 两批各 34,816 个区间覆盖相应投影。T07、T08 第 32 窗在所测网格上仍跨原阈值 |
| 已集成 · 区间精度 | [三档细化与双眼反例](docs/flybrain-precision.md#transitions) | 每种驾驶在原 1,034 项未定中有 34 项得到确定判断，426 项找到反例，574 项未解。仅限成像模型 |
| 已集成 · 时长与判据 | [逐窗变化和跨窗分界](docs/flybrain-duration.md#states) | 所有历史第 16 窗都确定未超过原阈值，此后出现反转或再次未定。移去 T08 改变两档速率起点 |
| 已集成 · 独立闭环 | [v6 区间速率](docs/flybrain-rate-v6.md#results) | Q02 相对 Drift 新增双向恢复，Q07 失去无冲突直行。无新增失败方向，联合目标未达标 |
| 已集成 · 等待代价 | [强制等待至第 23～32 窗](docs/flybrain-wait-cost.md#results) | 8 个已见冲突方向均在第 23 窗净距最大。等到第 32 窗少 2.75～5.64 米，不能按固定速率外推 |
| 复核 · 0.46 | [延迟与等时对照](docs/flybrain-spec.md#adaptive-wait) | 逐窗决定与覆盖反例已验证。未覆盖未定冲突，新布局须另行登记 |
| 本地完成 · FLY-007 离线 | [外部提示与两种地标](#intent-work) | 已核对输入隔离、实收提示与首选及到达。合成检查不计入 AF-05 探索成绩。[后续任务](#intent-next)另列 |
| P2 · 互动与探索 | MA-04 分开检查首次互见、分离后重聚和持续结伴。保留 Shallow 和 H01～H08 供回归。[AF-05](docs/flybrain-exploration.md#baseline) 已在离线输入上区分时钟和历史效应，尚未验证这些驱动的实际控制效果 | 保留原有记忆与直传基线。另行冻结新候选和未见布局，分别报告避让、重聚、结伴及单机覆盖 |
| P3 · 双脑与四轴 | [MA-04～05](docs/flybrain-interaction.md#two-brains) 研究编队、信号、共同探索和扩容。单机 [AF-05～09](docs/flybrain-exploration.md#stages) 分步撤除辅助并做归因 | 每架独立运行、故障回收与复算可验证。分列外部驱动、实际控制轴、共同覆盖、个体表现和长时运行成本 |
| 远期 · FLY-005、006 | [记忆、适应与长期生态观察](docs/flybrain-spec.md#autonomy) | 先区分外部记忆和神经状态。单机耐久与多机扩容有证据后再设计长期场次 |

[AF-05 无模型计分基线](docs/flybrain-exploration.md#baseline-run)和[合成读出采样](docs/flybrain-exploration.md#sampling)已在本地验证。闭环探索驱动、MA-05 和后续阶段仍是提案。AF-01 的零输入与预录操纵只用于工程验证。A1 的 [30 秒自由试飞](docs/flybrain-free.md)、海岸航门成绩和脚本交通均不计入自主探索或群体行为的验收。

<a id="game-milestones"></a>
## 后续里程碑

以下是拟议的开发顺序。版本范围会随实验结果调整，尚未承诺发布日期。

| 版本 | 目标 | 如何判断是否完成 |
|---|---|---|
| v0.2.0 | 天气、障碍物和其他飞机 | 用同一场景和随机种子重现一次侧风进近，记录交通轨迹、最近距离与复飞结果 |
| v0.3.0 | 统一观测、操纵与训练接口 | 命令行可重置场景、推进仿真、读取状态，并用现有规则驾驶员跑完基准任务 |
| v0.4.0 | 模仿学习驾驶员 | 在未用于训练的起始条件下，比较学习驾驶员与规则驾驶员的平飞恢复误差 |
| v0.5.0 | 强化学习与自动评估 | 保存训练配置和种子，绘制独立评测曲线，能从报告找到失败案例 |
| v0.6.0 | FlyBrain 可选实验交付 | 依[平飞实验规格](docs/flybrain-spec.md)复核安装、模型选择、复算、性能和回滚，标明数据与权重的获取边界 |
| v0.7.0 | 多驾驶员比较 | 用相同的场景集分别运行闭环试飞，分求解器报告结果和局限。同一世界中互相影响的 [FLY-004](docs/flybrain-interaction.md) 另行验收 |
| v1.0.0 | 稳定接口与可复现实验 | 新用户能依照版本文档安装、试飞、接入一个示例驾驶员并复核报告 |

平飞实验已在开发分支运行。它能从神经计数产生有效操纵，仍需验证这些操纵有多少依赖所选直连以外的网络。连接数据由研究者另行准备，仓库未附带模型数据或训练权重。

## 从哪里开始

- **飞行体验**　按照[飞行手册](docs/guide.md)完成一次进近。反馈时写明场景、求解器、操作顺序和出现偏差的时刻。
- **物理与测试**　从 [C# 回归用例](tests/Program.cs)中选择一项，补充能复现边界情况的测试。对比模式共享操纵输入，只有主机接受反馈和评分。
- **场景与研究**　参照[场景设计](docs/design.md)和[海岸配置](docs/flybrain-coast-v1.json)，先定义可测量的结果，再讨论如何实现。

请先阅读[贡献说明](CONTRIBUTING.md)。研究类改动请说明数据来源、许可、可复现步骤和适用范围。不要在问题报告或提交里附带凭据、私人路径或未经授权的数据。
