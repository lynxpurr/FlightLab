# FlightLab 版本说明

## v0.2.0 · Dynamic Skies 动态空域

[中英文升级说明](docs/release-v0.2.0.md)介绍安装、操作和实验依赖。

- 新增五条海岸航路、四组进近风况、单机横穿和双机交通样例。回放可定位最近交会并从选中帧接管。
- 保留四课、五项试飞、Native、Chrono 与同输入对比。引擎更新至 Godot 4.8 .NET。
- FlyBrain 作为可选研究工具提供。下文的 0.49～0.51 为研究规格版本，历史结果和复现条件分开记录。

### FlyBrain 规格 0.51 · 按提示选择目标的离线验证

[离线复核入口](docs/flybrain-intent.md#checks)按问题列出二十三条命令。[当前证据](docs/flybrain-spec.md#intent-status)只覆盖合成输入，未接入提示驾驶或采集新布局。

- [统一复核命令](docs/flybrain-intent.md#suite)可在内存中交叉核对计分、配对、时钟与判区四份合成报告，也可保存到新目录或只读复核。
- [FLY-007 设计](docs/flybrain-spec.md#intent)根据[公开研究](docs/flybrain-intent-research.md)定义了塔和拱门换边的手算反例、输入隔离、首次选择与到达计分，分开验收提示撤除后的目标保持、途中改令和反转学习。
- [提示计分复核](docs/flybrain-intent.md#run)核对 8 条有提示和 4 条无任务的静态记录，另有 4 条手填事件。只换计分约定时驾驶输入字节相同，首次选对和到达分别计分。
- [持续提示草案](docs/flybrain-intent-review.md#checks)另用合成事件验证打乱、静默与无指定任务的区别。主指标沿用原始意图，不随错误送达改变。尚未登记试飞。
- [持续提示配对复核](docs/flybrain-intent-matrix.md#run)逐场核对发出、送达与采样。打乱后未变化的记录保留在分母中，配对证据不足时净差留空。
- [提示送达时钟](docs/flybrain-intent-matrix.md#timing)区分采样前收到、迟到和截至末步未见。合成时钟复核覆盖 2,352 次，缺交付不能沿用旧值。
- [旁观判区](docs/flybrain-intent-zones.md)从距离平方重建原四条事件。三步历史中每个目标各有 3,888 条先选错再到达，均只计到达。
- [切分预检](docs/flybrain-intent-design.md#results)核对 872 个占位名额及镜像、种子隔离。[配对差复核](docs/flybrain-intent-effects.md#results)用 72 对手填结果验证缺失范围、逐格计数和按组与拟合编号重采样。
- [双侧排程与联合复核](docs/flybrain-intent-effects.md#schedule)检查两个位置的提示来源，核回 16 张合成表中共用的正常记录，拒绝总数相同但成功名额不同的对照。
- [从原始记录复核成绩](docs/flybrain-intent-evidence.md#run)核对 12 条手填交付记录和 23 个采样窗，检出两个对照共同填错正常成绩的情况，分列预期和已证实的提示改变次数。
- 同一次[成绩核对](docs/flybrain-intent-evidence.md#results)只复算一次排程，16 张表的可修改字段彼此独立。优化前后 19 个文件逐字节一致。
- [跨步送达与原始日志联查](docs/flybrain-intent-evidence.md#clock)在 33 次检查中核回 49 个采样窗。迟到只记旁观，单侧采样不比较提示变化，接管结束后不再发起新窗。
- [持续提示登记草案评审](docs/flybrain-intent-review.md#draft)补充六项建议，用独立手填记录核对四轴命令归属及正常对打乱的均差上限和失效条件。正式参数尚未确定。
- [当前输入与采样检查](docs/flybrain-intent-evidence.md#sense)区分隐藏地标和正前方，核对 Python、C# 的 126 行输出与合成时钟的 49 份有效输入。[截止证据检查](docs/flybrain-intent-evidence.md#deadline)另将明确超时、接管未发起和证据缺失分开。
- [会话检查](docs/flybrain-intent-review.md#protocol-fields)区分采样、接受回复和首次生效，覆盖暂停、回看、重置、同值异场、拒绝与接管。手填 C# 字段检查保持原 126 行输入向量不变。
- [登记前的名额复核](docs/flybrain-intent-design.md#costs)核算共享示范和对照成本，检查历史别名及镜像重复，逐项核对 840 个评测名额允许引用的拟合编号。
- [步间穿越与接管](docs/flybrain-intent-zones.md#segments)用手填位移复核相切、同段先后和首次到达，另以[固定间距](docs/flybrain-intent-zones.md#separation)检出相邻步矛盾。原端点成绩与证据文件保持不变。
- [四格联合结果](docs/flybrain-intent-effects.md#joint)在证据不完整时分列已知成功、已知失败和未知。穷举 65,536 次补全，核对各项可能范围。
- [读数精度检查](docs/flybrain-intent-zones.md#precision)可反推同一步多条显示值对应的原整数，分别核对首选、到达和步号。新增[四格共用间距检查](docs/flybrain-intent-effects.md#joint-precision)，检出单格相容但联合无解的记录。
- [两项净胜数查询](docs/flybrain-intent-effects.md#net)可检查正常减打乱、正常减静默是否能同时成立。只读联查原始日志和 16 张表，保留计划分母与旧计分。
- [输入读回](docs/flybrain-intent-evidence.md#decode)分开检查格式、字节内容和场次归属。新增翻转一个标志位后塔与拱门的可见性互换、长度和数值仍合法的反例。

### FlyBrain 0.50 本地开发 · 无模型探索计分与合成读出

- [AF-05 合成命令归属](docs/flybrain-exploration.md#ownership)已复算七条记录。同值接管能改变逐轴来源，数值可以完全相同。未新增驾驶入口、模型或试飞。
- [AF-05 网格与配对计分](docs/flybrain-exploration.md#pair-run)分别核对覆盖、重访、停留、航程及提前终止。2,401 条人工线段的停留时间与独立复算相符。
- [`explore baseline`](docs/flybrain-exploration.md#baseline-run)完成 24 场无模型驾驶对照。6 对覆盖差在对齐时长后反号，局部规则的横向操纵与[固定方向表](docs/flybrain-exploration.md#baseline-turns)逐步一致，尚未验证神经探索能力。
- [AF-05 外部驱动复算](docs/flybrain-exploration.md#drive-audit)核对 320 个手算样例模式窗和 155,520 个穷举模式窗。新颖性与习惯化能随输入历史改变刺激，尚未接入驾驶。
- [合成横滚角映射](docs/flybrain-exploration.md#bank-run)核对 16 对扰动和 5,832 条三窗边界历史。同档扰动未改变刺激，跨档后新颖性与习惯化的差异可延续一窗。
- [分层计数](docs/flybrain-exploration.md#layer-run)用四对手填记录区分刺激、读出、限幅、命令和生效步的首差。该检查使用手填数值。
- [离线算术读出](docs/flybrain-exploration.md#readout-audit)验证 132 对样例与 311,040 个穷举读出窗。限幅消除了新颖性增益的一半差异窗。没有连接模型或提交驾驶命令。
- [回看长度检查](docs/flybrain-exploration.md#readout-depth)表明，固定窗数的后缀无法保证复现习惯化读出，连续三个未观察窗可清除外部计数。
- [外部状态断点与分段重放](docs/flybrain-exploration.md#checkpoint-audit)核回 54 个断点和 9,331 个合成前缀。完整恢复重现了连续读出，只保存末段可能丢失习惯化计数。
- [长记录增量校验](docs/flybrain-exploration.md#segment-audit)核回 84 个段末和 960 个首窗读出。写入中断后可在新进程核验已有段并补齐尾段，无须反复读取同一前缀。
- [限幅读出的采样时刻](docs/flybrain-exploration.md#sampling)核对两种时钟、49 个末步下的 12,936 次配对比较。延迟一窗时，固定输入与扰动组分别少采到 26 和 2 个差异窗。实际命令和操纵仍未测。

### FlyBrain 0.49 本地开发 · 方位恢复与首次失联搜索

- [交还时刻对照](docs/flybrain-companion-channels.md#release-timing)核回 112 条原记录，补飞 224 场，提前或推迟一窗均未增加合格方向。

- [交还可见性复算](docs/flybrain-companion-channels.md#search-visibility)区分没有可见方位、清零后脉冲不变与实际操纵改变，逐项核对全部 224 个中断配对。
- [`companion turns search-factors`](docs/flybrain-companion-channels.md#search-factor-trials) 补齐搜索期横向系数与机体量化的两种交叉组合。新增 168 场，四种组合共 336 场独立复算，另核对 47,172 个固定输入搜索窗。
- [`companion turns search-gaps`](docs/flybrain-companion-channels.md#search-gaps)新增 56 场，逐方向核对搜索期交换前后各自的完整与中断场。直传起飞的 5 秒组恢复 4 个合格方向，完整场余量增加更多。
- [`companion turns search-readout`](docs/flybrain-companion-channels.md#search-readout)只在首次失联搜索期切换既有驾驶。新增 28 场完整参照，复飞与独立复算通过。
- [重见前固定输入复算](docs/flybrain-companion-channels.md#early-readout)核回 28,816 个单机窗，分开统计首次可见前、连续可见与失联搜索期的操纵差异。
- [重见和交还时钟对齐](docs/flybrain-companion-channels.md#clock-alignment)从原有 28 场复算 14 对，逐步定位交还操纵生效前的机距差反转。
- [`companion turns switch-time`](docs/flybrain-companion-channels.md#switch-time)在交还或中断开始时切换横向读出。新增 196 场和独立复算，按两条路径分解余量差。三批本地报告复飞逐字节一致。
- [`companion turns coefficients`](docs/flybrain-companion-channels.md#coefficients)在恢复时交换既有横向系数。448 场均完成，与上一批对应条件相比，余量有变化，合格方向不变。
- [恢复时序复算](docs/flybrain-companion-channels.md#recovery)逐席重建 84 场记录。新增 [`companion turns recovery`](docs/flybrain-companion-channels.md#recovery-run) 与独立检查，420 场已见条件下固定读出系数，只切换恢复后的方位与机体量化。直传 5 秒组的四个丢失方向在四种表示下均超距。未更改默认驾驶或原评分。

### FlyBrain 0.49 补充 · [PR #16](https://github.com/lynxpurr/FlightLab/pull/16) 已合入 `develop`

2026-12-17 合并于 [`100d4a1`](https://github.com/lynxpurr/FlightLab/commit/100d4a12a222a7129912a11d9010d30a8ba6562e)。保留 21 笔提交，[常规 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49946209720)通过。九批开发试飞合计 4,632 场，含重复参照。未更改首轮独立留出结果。

- [MA-04 固定观测复算](docs/flybrain-companion-channels.md#quantization)在 28 场完整参照上分开比较方位量化、机体量化和读出系数，逐窗复现 33,344 个原操纵。
- [MA-04 短时中断](docs/flybrain-companion-channels.md#gaps)新增 `companion turns gaps`。252 场已见条件中，中断方位 1 窗未丢失原达标方向，100 窗后恢复输入仍未保住末段距离。
- [MA-04 同伴标记](docs/flybrain-companion-channels.md)新增 `companion turns fixed|channels`。96 项固定对照和 1,036 场已见布局闭环中，交还并停搜后单清方位复现整枚撤除的操纵，单清仰角不改变操纵。
- [MA-04 交还控制](docs/flybrain-companion-release.md)新增 `companion turns release|stop-search|delayed`。已见条件下，最后方位组交还控制并停止失联搜索后，教师、直传各有 5/7 个镜像对达到持续结伴。交还 5 秒或 15 秒后撤除标记会改变终场距离。单席干预和撤除条件下仍有接触。未更改原留出、冻结读出或默认驾驶。
- [MA-04 重见后转向](docs/flybrain-companion-turns.md#matrix)新增 `companion turns pilot|duration|matrix|feedback`、逐帧重飞核验和独立统计检查。已见条件下，最后方位搜索配合双席定时反向转弯后，教师 12/14、直传 10/14 个方向达到重聚后持续结伴。[撤除标记对照](docs/flybrain-companion-turns.md#feedback)显示，接管期间后续标记未影响实际操纵。首次独立留出成绩、默认驾驶和冻结模型不变。

### FlyBrain 0.46～0.49 · [PR #15](https://github.com/lynxpurr/FlightLab/pull/15) 已合入 `develop`

- [FlyBrain 规格 0.49](docs/flybrain-spec.md#companion-stages) 新增 `companion stages` 和 `companion search`。复核 MA-04 三批共 312 场及补充 16 场，完成 [780 场已见条件搜索对照](docs/flybrain-companion-search.md#results)。双方按最后方位搜索时，规则驾驶和直传在 H02～H08 各重聚 14/14 个方向，均未持续结伴。首次独立留出成绩不变。补充[游戏场景复核清单](docs/scenarios-v0.2.md#release-review)。
- [FlyBrain 规格 0.48](docs/flybrain-coast-topology.md#paired-results) 新增 `coast paired` 试飞、独立复算与离线配对报告。CT-10 完成 440 个回合。原图和三张重排图在两引擎各通过 20/20，L1 的最低净距降低。
- [FlyBrain 规格 0.47](docs/flybrain-coast-topology.md#signal-results) 新增 `coast graphs` 与 `coast signals`。CT-08 三图各复建两次，保留 18/18 条指定直连。CT-09 复核同输入下的信号和指令，冻结匹配读出。
- 修复 Windows 启动器在部分参数错误时仍返回成功的问题。仪表按颜色和圆角复用样式并在退出时释放，相关异常与复查见[交互回归](docs/flybrain-coast-timing.md#comparison)。
- [CT-07](docs/flybrain-coast-timing.md) 新增 `coast timing` 和可选的 `--after-commit` 调度。本机 S5 带界面实测倍率从约 0.833× 提高至 0.99921×～0.99994×。另测两引擎 40 个公开回合，全部与 CT-04 一致。保留默认原调度。
- [FlyBrain 规格 0.46](docs/flybrain-spec.md#adaptive-wait)新增两份独立等待实例及 `avoid adaptive`。逐条核对[三批 6,144 对已见历史](docs/flybrain-rates.md#adaptive-replay)，补齐缺眼、截止、时钟与覆盖反例。未登记 v7，保留原驾驶和评分。

### 已合入开发分支

- [PR #14](https://github.com/lynxpurr/FlightLab/pull/14) 将 FlyBrain 0.41～0.45 及 0.46 验收计划合入 `develop`。加入纵向采样、区间精度、v6 避让评测与等待代价复核。[合并后 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49690184361)通过。

- [FlyBrain 规格 0.45](docs/flybrain-spec.md#rate-trial)新增[同窗判据筛选](docs/flybrain-rates.md)与[独立登记的 v6 闭环](docs/flybrain-rate-v6.md#results)。768 场复算与网络重算通过。冲突净距和恢复达标，无冲突直行未达标。回放可切换四个主对照，另有[等待网格](docs/flybrain-rate-v6.md#grid)和[固定等待代价复核](docs/flybrain-wait-cost.md#run)。默认驾驶与旧评分保留。

- [FlyBrain 规格 0.44](docs/flybrain-spec.md#duration)加入[离线时长诊断](docs/flybrain-duration.md#run)，比较逐窗状态、跨窗速率分界和完整布局移除的影响。明确 [v6 准备要求](docs/flybrain-spec.md#v6)，[后续开发清单](ROADMAP.md#flybrain-tasks)分列研究与游戏交付。
- [FlyBrain 规格 0.43](docs/flybrain-spec.md#precision)加入 [`avoid precision` 和独立核验](docs/flybrain-precision.md#run)。在已见双眼图像上核对区间细化和同图跨阈值反例。保留 `avoid vertical` 默认结果及原评分。
- [FlyBrain 规格 0.42](docs/flybrain-spec.md#precision)汇总已见 G、T 两批[全部未定窗](docs/flybrain-vertical.md#inventory)，规定三档搜索精度、逐项核对和同图跨阈值反例的验收方法。本次只更新分析与计划。
- [FlyBrain 规格 0.41](docs/flybrain-spec.md#vertical)加入 [AF-04 纵向偏移复核](docs/flybrain-vertical.md)。`avoid vertical` 分列两行估计、单列中心、灰度重心回退和缺眼，用灰度取整范围检查原阈值下的未定项。未接入驾驶。
- [PR #13](https://github.com/lynxpurr/FlightLab/pull/13) 将观测时长、水平亚像素采样和两行亮斑估计的离线诊断合入 `develop`。[合并后 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49550439256)通过。
- [FlyBrain 规格 0.40](docs/flybrain-spec.md#symmetry)增加[两行亮斑位置估计](docs/flybrain-sampling.md#symmetry)的离线对照，保留单列、不可估计和误差增大的情况。`avoid sampling` 另写 `symmetry.json`，原逐窗表不变。
- [FlyBrain 规格 0.39](docs/flybrain-spec.md#sampling)加入 [AF-04 观测时长与亚像素诊断](docs/flybrain-sampling.md)。`avoid sampling` 从 v4、v5 归档核对送达时间和原像素，输出有符号漂移、投影误差和偏移后的阈值翻转。未改变默认驾驶和原评分。
- [FlyBrain 规格 0.38](docs/flybrain-spec.md#sampling)明确观测时长与像素采样的离线复核计划，未变更驾驶或评分。
- [PR #12](https://github.com/lynxpurr/FlightLab/pull/12) 将提前判断、逐窗灰度核验和三个对照的回放合入 `develop`。[合并后 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49527140839)通过。
- [FlyBrain 规格 0.37](docs/flybrain-spec.md#timing)增加 [AF-04 v5](docs/flybrain-timing-v5.md) 与逐窗灰度核验。672 场独立闭环完成逐步复算和网络重算。第 23 窗判断改善了冲突净距，无冲突直行未达标。离线报告支持三个对照，默认编码不变。
- [PR #11](https://github.com/lynxpurr/FlightLab/pull/11) 将 MA-03～04、AF-03～04 和相关回放合入 `develop`。[合并后 Windows 检查](https://github.com/lynxpurr/FlightLab/actions/runs/49514742804)通过。[规格 0.36](docs/flybrain-spec.md#timing)明确等待代价的评估方法，未引入新的驾驶条件或评分。

- [FlyBrain 规格 0.35](docs/flybrain-spec.md#bearing)加入[固定感觉诊断](docs/flybrain-route-v3.md#probe)和[视线漂移评测](docs/flybrain-bearing-v4.md)。报告可定位第 192 步决策，在等时等待与不等待的航向辅助之间切换。新布局中无冲突过度转向减少，冲突组最小净距也下降。
- [FlyBrain 规格 0.34](docs/flybrain-spec.md#route-recovery)增加 AF-04 逐步有符号横偏与横向速度曲线、交会后时段和[独立 v3 评测](docs/flybrain-route-v3.md)。航向辅助达到冲突组恢复门槛，无冲突组仍有多余转向。沿用原版默认编码和既有评分。
- 规格 0.33 补充 AF-04 v2 的[末步横偏与速度复核](docs/flybrain-route-recovery.md#audit)，列出航路恢复和无冲突对照计划。
- 加入[海岸练习](docs/scenarios-v0.2.md) S1～S5，支持航门、浮标、脚本交通、连续间距判定、回放接管和独立复算。
- 加入变向侧风、通勤机横穿和多机进近。规则驾驶员可以复飞并为另一架飞机做一次横向避让。原 F6 五项保留。
- 建立 [FLY-001 平飞基线](docs/flybrain-spec.md)。用 `level` 分别运行零输入和手写反馈控制，用 `level-replay` 复算逐帧记录。原基线独立运行。
- 增加 [FlyBrain 诊断](docs/flybrain-probe.md)。全脑 CPU 探测与游戏隔离。独立模拟脚本可接管平飞，支持逐窗复核、故障停步和手动接管。
- 接入 [A1 全脑闭环](docs/flybrain-full.md)和[自由试飞](docs/flybrain-free.md)。稀疏 CPU 后端用指定刺激逐脉冲对照 Brian2，OpenCL 用于离线测试。可切换增益，对照脉冲、实际动作和零输入航迹。
- 增加 [B1 读出训练与独立评测](docs/flybrain-b1.md)。同一候选在 Native 和 Chrono 的平飞回归各通过 32/32，达到 E2。补齐 A1 和三组随机重连后，错时回放与直接映射仍与 B1 同分，E3 两项均未通过。
- 增加 [B2 平滑读出、中途扰动和交互式报告](docs/flybrain-study.md)。B1、B2 在两个引擎的单轴扰动各恢复 8/8。B1 在本机专用场景完成双引擎带界面耐久和接管测试，达到 E4。
- 完成[平飞归因及留出复核](docs/flybrain-spec.md#next-suite)，补充[海岸模型与对照](docs/flybrain-coast-controls.md)和 [Godot 海岸驾驶](docs/flybrain-coast-godot.md)。保留脉冲直传可复现相关操纵的结果。
- 集成[单机无航门探索](docs/flybrain-exploration.md)、[地标方向响应](docs/flybrain-landmarks.md)、[双机共享时钟](docs/flybrain-interaction.md#clock)和[单个神经驾驶员与同伴的对照](docs/flybrain-encounter.md)。
- 增加 [MA-03 双神经实例共飞与观察窗口](docs/guide.md#twin)，支持 3.5 秒短测和 60 秒连续观察。长场支持最近点与时间轴回看。
- 增加 [MA-04 同伴短期方位记忆](docs/flybrain-companion.md#first)，支持无模型试飞、固定观测诊断、预录与实时同伴、双神经与直传对照、镜像布局和单侧视野检查。新增[逐窗神经重算和离线交互报告](docs/flybrain-companion.md#replay)。
- 增加 [AF-03 双眼虚拟相机与 AF-04 视觉避让](docs/flybrain-avoidance.md)，支持灰度图、稀疏光流、逐窗回看、脚本交通和固定输入历史诊断。增加 [MA-04 独立布局评测](docs/flybrain-companion.md#holdout)与持续结伴判据。
- 加入 [Godot 单机实时双眼](docs/guide.md#vision)，支持规则教师、冻结神经读出、面板开关和逐步回看。新增[横穿接触的单项干预](docs/flybrain-avoidance.md#crossing)与 [MA-04 视野诊断](docs/flybrain-companion.md#sight)。原有避让、重聚判据和成绩不变。
- 加入 [AF-04 v2 横穿评测](docs/flybrain-avoidance-v2.md)。支持 Godot 切换三种编码、旧版报告复核、配对计分、首次差异定位和共同末步横偏对照。宽方向在 8 组新布局中比原版多完成 4 组，保留原版为默认。
- 修正 [AF-04 双眼报告](docs/guide.md#vision)默认定位到最近步时可能出现的黑屏。报告优先显示可见帧，支持播放、暂停和重新定位，并逐眼解释空帧原因。旧记录可直接重新生成报告。

## [v0.1.0](https://github.com/lynxpurr/FlightLab/releases/tag/v0.1.0) · 2026-12-13

首个 Windows x64 源码版本。发行附件包含 `FlightLab-v0.1.0-source.zip` 和对应的 `.sha256` 文件，游戏引擎与 SDK 由安装脚本另行安装。运行方式见 [README](README.md)。当前提供中文界面，适用于虚构飞机的教学和游戏体验。

### 可以体验

- 跑道起飞、陆地降落、移动甲板着舰和高迎角侧视演示。
- 手动接管、规则自动驾驶、回放分支和五项连续试飞，结果可导出为 HTML 与 CSV。
- 默认 C# 求解器，以及可选的 PyChrono 10 刚体求解和同输入对比。另有独立的海岸试飞窗口。

### 安装与兼容性

- 使用 Godot 4.8 .NET 和 .NET 10。已有旧工具的用户在根目录重跑 `python setup.py` 即可并存安装新版。
- 独立窗口兼容含中文和空格的项目路径。遇到只含非 ASCII 字符的可用临时路径时，请参考[环境与图形回归说明](docs/chrono.md)。
- 两套物理模型共享部分简化控制与气动力计算。对比模式中仅主机接受反馈和评分。
- 目前没有跨局回放保存、FlyBrain 神经驾驶、NPC 竞技或障碍任务。有关内容只出现在设计提案中。
