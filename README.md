# FlightLab · 飞行实验室

**开发版 · [分支与功能范围](ROADMAP.md#integration) · 发布基线 v0.1.0 · Windows x64 · Godot 4.8 .NET · C# · Apache-2.0**

**An Open Flight Simulation and Embodied Intelligence Research Platform**

FlightLab pairs four interactive flight lessons with a rule-based autopilot, replay and an optional Project Chrono backend. You can compare two physics models using the same control inputs. The development branch also includes an optional [FlyBrain experiment](docs/flybrain-spec.md) that tests level-flight recovery with a frozen connectome and a trained readout. The interface and flight notes are in Chinese.

拉起机头时，飞机为什么还在下降？在同一条进近航线上，换用刚体求解器会怎样？你可以自己飞，也可以让自动驾驶完成试飞，再回放操纵、姿态和航迹。飞机、参数和评分规则均为教学游戏设计，仅用于虚拟实验。

![海燕进入移动甲板进近，左侧显示相对高度与着舰钩，右侧显示自动驾驶操纵量](docs/images/carrier.png)

[下载 v0.1.0 源码和校验文件](https://github.com/lynxpurr/FlightLab/releases/tag/v0.1.0) · [快速开始](#quick-start) · [飞行手册](docs/guide.md) · [可选物理引擎](docs/chrono.md) · [版本说明](CHANGELOG.md) · [开发路线图](ROADMAP.md) · [贡献指南](CONTRIBUTING.md)

下载的 **v0.1.0** 提供四课、五项试飞、回放和双求解器。海岸航路、变向侧风、进近交通、[Godot 海岸驾驶](docs/flybrain-coast-godot.md)及 [FLY-001 平飞恢复](docs/flybrain-spec.md) 已在 [develop](https://github.com/lynxpurr/FlightLab/tree/develop) 集成，尚未打进发行包。平飞实验保留零输入和手写反馈对照，可选用独立的果蝇全脑模型。

<a id="quick-start"></a>
## 首次运行

在 Windows x64 上准备 Python 3.11 或更高版本与 `curl.exe`。按用途选择源码，解压或克隆到可写目录，在含 `project.godot` 的目录打开 PowerShell。原生模式无需安装 Chrono。

- **发行版**　下载 `FlightLab-v0.1.0-source.zip` 体验四课与五项试飞。
- **开发版**　在 GitHub 选择 `develop` 下载源码，或在已有克隆的工作树干净时运行 `git switch develop`。截至 2026-12-17，`develop` 已合入 [PR #16](https://github.com/lynxpurr/FlightLab/pull/16)，当前基线为 [`100d4a1`](https://github.com/lynxpurr/FlightLab/commit/100d4a12a222a7129912a11d9010d30a8ba6562e)。开发版包含 [CT-06 海岸外部驾驶](docs/flybrain-coast-godot.md)、[v6 评测](docs/flybrain-rate-v6.md#results)及[等待代价复核](docs/flybrain-wait-cost.md#results)。海岸示范可直接运行 `coast demo`。
- **研究进度**　[集成状态](ROADMAP.md#integration)分列各版本。`avoid adaptive`、`--after-commit` 和 CT-07～10 的命令已合入开发分支。[规格 0.49](docs/flybrain-spec.md#companion-stages)已完成双机归档复核与已见条件搜索对照，新增[交还控制与延迟撤除标记](docs/flybrain-companion-release.md#delayed)、[方位中断与量化复算](docs/flybrain-companion-channels.md#gaps)，本地[规格 0.50](docs/flybrain-spec.md#exploration-next)已完成 24 场 AF-05 无模型基线和[合成读出采样](docs/flybrain-exploration.md#sampling)。本地 0.51 已能[从同步日志核对提示与成绩](docs/flybrain-intent-evidence.md#results)，并[跨语言复核地标可见性和有效窗的输入字节](docs/flybrain-intent-evidence.md#sense)。详见[当前任务](ROADMAP.md#intent-next)与[AF-05 后续条件](ROADMAP.md#af05-work)。

```powershell
python setup.py
.\run.cmd build
```

[安装脚本](setup.py)从微软和 Godot 的发布地址下载 .NET SDK 10.0.405 与 Godot 4.8 .NET 的 Windows x64 压缩包，校验 SHA-512 后解压到 `%LOCALAPPDATA%\FlightLab\tools`。首次安装需要网络。下载中断时脚本会在本次安装中尝试续传，安装完成后再运行会跳过已有工具。新版引擎位于 `engine-4.8` 子目录，可以与旧版并存。启动器仅在当前进程内设置工具路径。

- 双击 **[AI.cmd](AI.cmd)** 观看自动绕场。按 **V** 加速，按 **F** 接管。按 **P** 回看最近一段飞行，按 **Enter** 从所选帧接管。
- 双击 **[run.cmd](run.cmd)** 手动飞行。按 **1–4** 切换跑道起飞、陆地着陆、移动甲板着舰和眼镜蛇演示。按 **Tab** 查看操作说明。
- 按 **F6** 连续执行绕场、侧风进近、着舰、复飞和特技试飞。完成后按 **O** 打开报告。完整操作见[飞行手册](docs/guide.md)。

### 开发分支新增的练习

- 按 **5** 直航、**6** 绕浮标、**7** 避让通勤机、**8** 绕开漂移气球、**9** 挑战混合航路。按 **Enter** 开始，**N** 切换种子，**R** 同种子重试。右侧地图会标出下一道航门、交通位置和首次违规点。
- 按 **0** 预览变向侧风，按 **Enter** 观看自动进近。首次进入时是 53003，观察飞机纠偏着陆。按 **N** 切到 53004 再按 **Enter**，观察更强的横风怎样触发复飞。结束后按 **O** 查看风况报告。
- 按 **J** 进入进近交通，按 **Enter** 观看通勤机提前横穿时的着陆。按 **N** 将横穿时刻延后 2.25 秒，再按 **Enter** 观察自动复飞。结束后按 **K** 定位两机最近交会，按 **P** 返回，再按 **O** 查看报告。
- 按 **U** 进入多机进近。首次进入后按 **N → Enter** 观看 55002。本机先为横穿的 A 机复飞，再向右转避让沿圆弧飞来的 B 机。再按 **N → Enter** 观察 55003 的向左避让。

## 两个值得试的实验

| 眼镜蛇演示 · 观察迎角 | 双引擎对照 · 观察航迹差异 |
|---|---|
| [![侧视下白色机头箭头朝上，青色空速箭头仍指向前方](docs/images/cobra.png)](docs/images/cobra.png) | [![同一转弯中两套求解器的高度、空速和位置差](docs/images/compare.png)](docs/images/compare.png) |
| 按 **4** 慢放，观察白色机头箭头和青色空速箭头何时分开。按 **P** 回看，再用方向键逐帧检查。 | 安装可选环境后运行 **Compare.cmd**。首次转弯时，观察左侧的高度、空速和位置差如何变化。 |

以上为 Windows 上运行项目时导出的游戏画面。

## 选择求解器

| 模式 | 计算方式 | 需要 PyChrono |
|---|---|---|
| F2 原生 | C# 飞行模型和等效接触，固定 120 Hz | 否 |
| F3 Chrono | 本地 Python 进程运行刚体动力学，三点轮组接触 | 是 |
| F4 对比 | Chrono 提供画面和反馈，原生参考机同步接收同一份操纵指令 | 是 |

先按[可选环境说明](docs/chrono.md)安装 PyChrono 10，再运行 [ChronoGame.cmd](ChronoGame.cmd) 或 [Compare.cmd](Compare.cmd)。两种模式共享部分气动力与角速度控制逻辑。F4 比较相同输入下的轨迹差异，不能代替两次独立闭环试飞。

## 命令行验证

在原生环境运行以下检查。`smoke` 以无窗口模式验证游戏操作，`trials` 将 HTML 和 CSV 写入 `reports/` 下的独立目录。命令失败时返回非零退出码。`wind`、`traffic`、`multi`、`level`、`level-replay` 和 `coast-replay` 仅适用于开发分支。

```powershell
.\run.cmd check
.\run.cmd smoke
.\run.cmd trials
.\run.cmd wind
.\run.cmd traffic
.\run.cmd multi
.\run.cmd level native
```

装好可选环境后，还可运行以下检查。

```powershell
.\run.cmd check-chrono
.\run.cmd smoke-chrono
.\run.cmd smoke-compare
.\run.cmd trials chrono
.\run.cmd trials compare
.\run.cmd wind chrono
.\run.cmd wind compare
.\run.cmd traffic chrono
.\run.cmd traffic compare
.\run.cmd multi chrono
.\run.cmd multi compare
.\run.cmd level both
.\ChronoFlight.cmd --check
```

[Windows 自动检查](.github/workflows/windows.yml)覆盖安装脚本、渲染文件处理、原生飞行、Godot 无窗口操作和试飞。手动运行工作流时可选 Chrono 集成检查。独立窗口需在有图形桌面的 Windows 电脑上执行[图形回归](docs/chrono.md)。

## 已实现与规划

| 目录 | 内容 |
|---|---|
| [core](core/) | 飞行状态、求解器调度、规则驾驶员、试飞报告与海岸场景几何 |
| [game](game/) | Godot 场景、程序生成的模型、海岸俯视图、仪表、输入与回放 |
| [chrono_scene](chrono_scene/) | 物理桥接、可选的独立海岸试飞和仪表生成器 |
| [tests](tests/) | C# 无窗口回归、求解器集成、Python 单元测试与桌面图形回归 |
| [docs](docs/) | 设计、图解与拟议实验用例 |

**风况试飞**　`wind` 单独验证[四组进近样例](docs/approach-wind-v1.json)，在 `reports/approach-wind-v1/` 生成横风和横偏曲线、逐步遥测与接地或复飞记录。`check` 包含原生风况验证，`check-chrono` 还会检查 Chrono 和对比模式。结果与评审范围见[场景规格](docs/scenarios-v0.2.md)。

**进近交通**　`traffic` 在相同侧风下验证[两个横穿时刻](docs/approach-traffic-v1.json)，并复用原着陆操纵做一次预期接触的对照。报告保存在 `reports/approach-traffic-v1/`，可比较预测、实际净距、复飞决策和接触步号。交通专项也已纳入 `check` 和 `check-chrono`。

**多机进近**　`multi` 验证[错时通行和两种转弯交会](docs/approach-multi-v1.json)，另用普通复飞操纵进行两次对照。打开 `reports/approach-multi-v1/` 本次生成的 `index.html`，可以在俯视图和侧视图中拖动时间滑块，比较每架飞机的预警和最近交会时刻。多机专项也纳入了两套完整检查。

**海岸场景试飞**　开发分支的 `.\run.cmd check` 预检 20 个布局，并用 Native 验证直航、侧门绕行和交通接触。`.\run.cmd check-chrono` 还会用 Chrono 独立试飞。每套求解器运行 72 回合，既检查能否通过，也检查在何时与哪个实体失去间隔。S2 沿中线直飞应先间隔不足再接触浮标。

每次检查都会在 `reports/coast-v1/` 下保存一个批次。双求解器批次约占 432 MiB，重复运行会保留先前记录。将输出的批次目录传给 `.\run.cmd coast-replay "<批次目录>"`，即可从逐步记录离线复算，包括在仅安装原生环境的机器上复核 Chrono 记录。记录格式与绕行几何样本见[场景规格](docs/scenarios-v0.2.md)。

<a id="flybrain"></a>
## FlyBrain 平飞实验（开发分支）

想看飞机主动纠偏，已有冻结的 B1 模型时，运行 `.\FlyBrain.cmd demo --backend b2`。先等左上角倒计时结束。仿真第 **9.75 秒**，程序把两架飞机从 600 米同时移到 617 米。看青线回落到目标高度，再和蓝色零输入参考机比较。按 **N** 换扰动，按 **F** 接管。操作与依赖见[飞行手册](docs/guide.md#flybrain)。

| 从项目根目录运行 | 谁在操纵 | 适合观察 |
|---|---|---|
| `.\FlyBrain.cmd demo` | [Python 模拟脚本](docs/flybrain-probe.md) | 验证外部控制与接管，无需连接数据 |
| `.\FlyBrain.cmd demo --backend full` | [A1 全脑与固定读出](docs/flybrain-full.md) | 网络已在运行，部分操纵很弱，未通过平飞恢复 |
| `.\FlyBrain.cmd free` | [A1 自由试飞](docs/flybrain-free.md) | 用 0～4 切换输出增益，比较动作与零输入航迹，不计分 |
| `.\FlyBrain.cmd demo --backend b1` | [B1 全脑与训练读出](docs/flybrain-b1.md) | 从 620 米恢复到 600 米，按 N 看复合扰动下的四轴操纵 |
| `.\FlyBrain.cmd demo --backend b2` | [B2 平滑读出](docs/flybrain-study.md) | 复用 B1 权重，比较扰动前后的动作和恢复过程 |

全脑入口使用独立的稀疏 CPU 后端。首次配置按[数据与环境](docs/flybrain-probe.md) → [构建与校验](docs/flybrain-full.md) → [训练并选择 B1](docs/flybrain-b1.md)操作。仓库不含连接数据或训练权重。平飞实验保留游戏自稳，关闭教学自动驾驶。普通教学仍用[规则驾驶](core/Pilot.cs)，海岸航路仍由玩家操纵。

**目前能证明什么**　[FLY-001 规格](docs/flybrain-spec.md)中的 B1 在 Native、Chrono 独立平飞各通过 32/32，达到 E2。本机 B1 带界面耐久达到 E4。错时回放与直接映射同样各通过 32/32，E3 两项均未通过，尚无证据表明连接结构具有独特优势。查看[完整对照、恢复时间和复算步骤](docs/flybrain-study.md)、[独立留出结果](docs/flybrain-holdout.md#results)及[后续计划](ROADMAP.md#next)。

**无需脑模型的基线**　`.\run.cmd level native` 运行零输入 Z 和手写反馈 R，也可选 `chrono` 或 `both`。每组、每引擎分别统计 32 次扰动和 4 次配平诊断。双引擎批次约 170 MiB。打开输出目录的 `index.html` 比较轨迹，用 `.\run.cmd level-replay "<批次目录>"` 离线复算。

## FlyBrain 海岸实验

**海岸规则驾驶**　`.\FlyBrain.cmd check --coast` 使用普通 Python 运行零输入和规则教师。加 `--chrono` 可在两套引擎独立试飞。见[38 维协议、结果与复算](docs/flybrain-coast.md)。B1 的[独立接入与回滚](docs/flybrain-m6.md)另有记录。

**海岸神经驾驶**　[Coast-B0](docs/flybrain-coast-training.md) 使用独立研究环境。[CT-05 配对试飞](docs/flybrain-coast-controls.md#results)在新布局每引擎通过 20/20，屏蔽邻近实体后各降至 16/20。脉冲直传复现了 120 对回合的实际操纵和轨迹，尚未显示网络结构带来额外收益。本地[CT-10 新布局试飞](docs/flybrain-coast-topology.md#paired-results)中，保留 18 条直连的三张重排图均在每引擎通过 20/20。其中一张图改变了操纵，最低净距从约 42 米降到约 26 米。[复算和离线报告](docs/flybrain-coast-topology.md#paired-run)可逐例比较。

**在 Godot 中观察与接管（CT-06）**　准备好 Python 3.12 或更高版本后，用 `.\FlyBrain.cmd coast demo --teacher native` 观察规则驾驶。已有候选时，用 `.\FlyBrain.cmd coast demo "<候选目录>" native` 启动 Coast-B0。按 **Enter** 开始、**F** 接管、**P** 回看。两引擎的 40 个公开回合均与原命令行记录一致。详见 [CT-06 指南与验收](docs/flybrain-coast-godot.md)。可在引擎名后追加 [`--after-commit`](docs/flybrain-coast-timing.md#after-commit) 试用第六步提交后派发，默认保持原调度。

## 无航门单机短测（AF-01）

[AF-01](docs/flybrain-exploration.md#first) 的 Native 命令行样例已[合入开发分支](https://github.com/lynxpurr/FlightLab/pull/7)。运行 `.\FlyBrain.cmd explore check` 可在无风空场检查 8 次镜像短测及复算。运行 `.\FlyBrain.cmd explore observe` 可在终端连续观察零输入航迹。两者均无需神经模型或 PyChrono。

这里的转向来自预录操纵。原有 `.\FlyBrain.cmd free` 保留 30 秒的 A1 响应诊断。见[开发顺序和验收条件](ROADMAP.md#autonomy)。

## 无模型探索计分与合成读出（AF-05，本地开发）

以下入口仅在含 0.50 改动的本地源码中可用，尚未合入 `develop`。`.\FlyBrain.cmd explore baseline` 在无风空场比较零输入、随机转向和按横滚角转向的局部规则。每场最多 120 秒。用 `.\FlyBrain.cmd explore baseline --verify "<本次目录>"` 从初态复飞。见[独立复算与 24 场结果](docs/flybrain-exploration.md#baseline-run)。按共同末步比较时，6 对覆盖差反号。局部规则的操纵可由[固定方向表](docs/flybrain-exploration.md#baseline-turns)完整复现，暂无额外探索收益的证据。

[离线检查](docs/flybrain-exploration.md#baseline)只需 Python 标准库，无需重飞。7,776 条五窗历史显示，新颖性和习惯化能在同一窗号、同一当前符号下改变刺激。[算术读出](docs/flybrain-exploration.md#readout-audit)的一部分差异会被限幅消除。[长记录恢复](docs/flybrain-exploration.md#segment-recovery)可核验已有段并补齐尾段。[采样时刻](docs/flybrain-exploration.md#sampling)也会影响记录到的差异。[手填命令](docs/flybrain-exploration.md#ownership)验证了同值接管后如何逐步核对控制来源。这些合成读出没有控制飞机。

## 地标与转向（AF-02）

[AF-02](https://github.com/lynxpurr/FlightLab/pull/8) 已合入开发分支。运行 `.\FlyBrain.cmd landmarks check`，可用四种无模型策略观察移除或交换地标的影响。用 `.\FlyBrain.cmd landmarks report "<本次目录>"` 复算并生成交互航迹图。另有[冻结神经网络的本机对照与复现说明](docs/flybrain-landmarks.md)。

从示范拟合的神经读出会随地标改变转向。同编码直传在 10 对中复现了 7 对的全部操纵和位置。结果只覆盖有纵向辅助的合成感觉实验，自主目标选择仍待验证。

**按提示选择目标（本地 0.51）**　[FLY-007](ROADMAP.md#intent-work)用塔和拱门换边检验目标选择。[离线入口](docs/flybrain-intent.md#checks)可复核合成输入、计分、会话时序和登记草案中的名额。可[查询两项净胜数能否同时成立](docs/flybrain-intent-effects.md#net)，也可[联查地标可见性、输入字节与场次记录](docs/flybrain-intent-evidence.md#decode)。尚无提示驾驶成绩。现有 `landmarks` 命令没有提示输入。[调研笔记](docs/flybrain-intent-research.md)介绍了相关实验与限制。

在仓库根目录运行 `python -B -X utf8 tests/intent_suite.py` 可[核对四份合成报告](docs/flybrain-intent.md#suite)。运行 `python -B -X utf8 tests/intent_evidence.py` 可[从 12 条手填日志复核 16 张表](docs/flybrain-intent-evidence.md#run)。两条命令均只需 Python 标准库，默认不写文件。[按问题选择复核入口](docs/flybrain-intent.md#checks)另列切分、配对差和跨表检查。

## 虚拟视觉与避让（AF-03～04）

**[FlyBrain 规格 0.49](docs/flybrain-spec.md#autonomy)**　[PR #11](https://github.com/lynxpurr/FlightLab/pull/11) 将单机双眼、双脑共飞和同伴记忆合入 `develop`。[PR #12](https://github.com/lynxpurr/FlightLab/pull/12) 加入提前判断评测、逐窗诊断和回放。[PR #13](https://github.com/lynxpurr/FlightLab/pull/13) 加入 `avoid sampling` 离线诊断。[PR #14](https://github.com/lynxpurr/FlightLab/pull/14) 合入纵向采样、区间速率评测与等待代价复核。[PR #15](https://github.com/lynxpurr/FlightLab/pull/15) 合入等待对照、海岸计时与拓扑实验、双机诊断和搜索。[PR #16](https://github.com/lynxpurr/FlightLab/pull/16) 合入重见后转向、交还控制、同伴方位中断与量化复算。下列命令在相应版本的源码根目录运行，v0.1.0 发行包不含这些入口。

执行 `.\FlyBrain.cmd vision check` 检查双眼相机和光流，再用 `.\FlyBrain.cmd avoid check` 采集并复算 90 场无模型试飞。执行 `.\FlyBrain.cmd avoid report "<本次目录>"` 生成本地报告，可回看航迹、接触和实际送达的图像。

[查看双眼画面](docs/guide.md#vision)时，选 **单障碍** 和 **完整视觉**，点击 **播放可见段**。最近步可能已经看不到目标，点击 **定位可见帧** 即可返回。实时观察可运行 `.\FlyBrain.cmd avoid demo --teacher` 并按空格开始。[神经驾驶](docs/flybrain-avoidance.md#viewer)需配置冻结的 AF-02 模型。

[含模型的 180 场开发对照](docs/flybrain-avoidance.md#results)中，神经驾驶员使用完整视觉时避开了固定障碍与迎面交通，横穿交通仍发生接触。视觉编码器显式提供远离亮斑的偏好。运行方法和读出诊断见[视觉实验说明](docs/flybrain-avoidance.md#run)。

[横穿避让 v2](docs/flybrain-avoidance-v2.md)另测 8 组新布局及镜像。宽方向完成 8 组，原版和双边缘各 4 组。宽方向横偏更大，单帧和直传也复现完成数。在 Godot 单机窗口按 **B** 换编码并重置，默认仍为原版。

[离线报告](docs/flybrain-route-recovery.md#replay)支持逐步查看有符号横偏和横向速度。[v3 航路评测](docs/flybrain-route-v3.md#results)另测 8 组新布局。给宽方向加入外部航向辅助后，4 组冲突场景均恢复航线，4 组无冲突场景仍全部过度转向。同编码直传复现所有神经航迹。

[v4 视线漂移](docs/flybrain-bearing-v4.md#results)用前 32 个送达窗判断是否需要转向。在另 8 组布局中，Drift 保持 4/4 组冲突恢复，4/4 组无冲突双向完成且未过度转向。等待使冲突组最小净距减少 11.61～14.43 米。[回放 G02](docs/guide.md#vision)可在同一步切换两个对照。该判断使用外部视觉记忆，默认仍为原版。[第 23 窗的漂移读数](docs/flybrain-bearing-v4.md#prefix)在 v4 中只用于回看，实际决策仍在第 32 窗。

[v5 提前判断](docs/flybrain-timing-v5.md#results)另用 8 组更接近冲突分界的布局。把决策提前 0.45 秒，冲突组相对同批 Drift 多留出 2.97～6.16 米净距，双向恢复保持 4/4。无冲突双向完成且未过度转向从 3/4 降至 1/4，未达登记目标。[回放 T08](docs/guide.md#vision)可对照两次独立试飞，查看第 139 步开始的操纵差异。

[离线采样复核](docs/flybrain-sampling.md#phase)固定原航迹，只改变亮斑在像素内的位置。用原灰度重心计算时，T 组第 16～32 窗的每一窗都出现冲突与无冲突读数重叠。含本诊断的源码可用 [`avoid sampling`](docs/flybrain-sampling.md#run) 从 v4 或 v5 归档生成逐窗表。[两行估计](docs/flybrain-sampling.md#symmetry)在上下两行完全相同的亮斑上减小了最大漂移误差，未接入驾驶。默认 Original 和既有评分保持不变。

0.41 起支持[纵向偏移诊断](docs/flybrain-vertical.md#run)，用 `avoid vertical` 检查不对称亮斑。纵移 1/8 像素时，这两批图像都无法继续使用两行估计。按灰度取整反推漂移范围时，T07、T08 第 32 窗仍跨过原阈值。

0.43 新增 [`avoid precision`](docs/flybrain-precision.md#run)，在同一批图像上比较三档搜索精度。以 T07 第 32 窗为例，两套参数能重绘出完全相同的双眼灰度，漂移却分处原阈值两侧。[反例](docs/flybrain-precision.md#stereo)受双眼成像约束，未验证飞行动力学。原驾驶和评分不变。

0.44 新增[观测时长诊断](docs/flybrain-duration.md#run)，只读原纵移和精度报告。合并两批全网格时，三档区间按漂移速率比较，从第 20、19、18 窗到第 32 窗分别可以共用一个分界。这些起点由完整历史事后算出。

0.45 在[同一时刻比较判断](docs/flybrain-rates.md)后，独立登记并完成 [v6 闭环](docs/flybrain-rate-v6.md#results)。新布局中，区间速率判断让冲突组双向恢复达到 4/4，无冲突直行只有 2/4，未达标。全部 384 对神经与直传操纵、航迹一致。另用[80 场直传复核](docs/flybrain-wait-cost.md#results)比较不同等待时长的净距。

0.46 [复核三批已见图像](docs/flybrain-rates.md#coverage)。每种驾驶的 1,536 条冲突历史都能在第 23 窗决定，260 条需要继续观察的历史全部来自无冲突层。尚无法估计未定冲突下自适应等待的净距代价。开发分支已完成[独立等时对照](docs/flybrain-rates.md#adaptive-replay)和[覆盖检查](docs/flybrain-spec.md#adaptive-coverage)。[海岸带界面调度对照](docs/flybrain-coast-timing.md#comparison)在本机 S5 上由约 0.833× 提高到约 0.999×。两引擎共 40 个公开回合与原记录逐例一致。

## 双机共享时钟（MA-01）

[MA-01](https://github.com/lynxpurr/FlightLab/pull/9) 已合入开发分支。运行 `.\FlyBrain.cmd pair check`，可让两架规则飞机同帧决策，复算 15 场 Native 短测。把输出的 `MA-01 records` 目录传给 `.\FlyBrain.cmd pair report "<本次目录>"`，即可在离线报告里切换发起机，查看同伴响应和反馈传回的时刻。

[首轮双机实验](docs/flybrain-interaction.md#results)使用规则控制器和预录航迹，不需要神经模型或 PyChrono。

## 神经驾驶员与规则同伴（MA-02）

[MA-02](https://github.com/lynxpurr/FlightLab/pull/10) 已合入开发分支。运行 `.\FlyBrain.cmd encounter check`，可先用两种规则策略检查 14 场无模型对照。运行 `.\FlyBrain.cmd encounter report "<本次目录>"` 查看方位角何时跨过脉冲编码边界。[神经试飞与复核方法](docs/flybrain-encounter.md)另需原 AF-02 候选和研究环境。

NPC 发起扰动时，神经驾驶员改变了操纵，随后 NPC 的操纵也出现微小变化。交换发起方后，神经驾驶员收到的反馈未改变输入脉冲。直传对照复现了全部 14 组双机航迹。

## 双脑共飞（MA-03）

[MA-03](docs/flybrain-twin.md) 已合入开发分支。两架飞机在固定场景中交错后持续分离，60 秒内均未再次看见同伴。

两个独立神经实例通过单机复现、重置和故障回收检查。互相可见时，两架飞机都根据同伴的回应改变了操纵。同编码直传复现了该场双机状态与操纵。

用 `.\FlyBrain.cmd twin free "<原 AF-02 批次>"` 打开 [60 秒自由共飞](docs/flybrain-twin.md#free)。空格开始，C 定位最近点，拖动时间轴回看。已配置 `.local\brain-af02.txt` 时可省略目录。没有模型时可使用 `.\FlyBrain.cmd twin free --teacher`。

用 `.\FlyBrain.cmd twin demo "<原 AF-02 批次>"` 运行 3.5 秒 [Godot 实时短测](docs/flybrain-twin.md#viewer)。无神经模型时可用 `.\FlyBrain.cmd twin demo --teacher` 观看规则教师试飞。空格开始或暂停，1～4 切换双机、跟随 A、跟随 B 和自由视角，T 变速，R 重飞，Esc 退出。

在开发分支运行 `.\FlyBrain.cmd twin check`，可用规则教师检查 6 种双机条件。再运行 `.\FlyBrain.cmd twin report "<本次目录>"`，逐步比较看见同伴和收到同伴反馈的影响。[双神经实例试飞与资源复核](docs/flybrain-twin.md)另需原 AF-02 候选和研究环境。

## 同伴短期方位记忆（MA-04）

在 `develop` 分支执行 `.\FlyBrain.cmd companion check`，可用规则教师对照双方关闭、仅 A、仅 B 和双方启用记忆四种条件。每场 60 秒，无需模型或图形窗口。用 `.\FlyBrain.cmd companion verify "<本次目录>"` 从初态独立复算。[首批对照](docs/flybrain-companion.md#results)中，保留最后方位改变了操纵，四场均未重见。

有原 AF-02 批次时，可运行[神经与同编码直传实验](docs/flybrain-companion.md#replay)，用 `.\FlyBrain.cmd companion report "<原 AF-02 批次>" "<实验目录>"` 生成离线交互报告。新命令 [`companion stages`](docs/flybrain-companion.md#stages) 可从四批原记录重建逐场失败表并核对原评分。原主实验中 76 对双机状态逐帧一致，未观察到重聚。新增 [`companion search`](docs/flybrain-companion-search.md#run) 在已见条件测试规则和直传驾驶，双方按最后方位搜索时 H02～H08 能重聚，未持续结伴。[Shallow 追加诊断](docs/flybrain-companion.md#visibility)中，记忆全关时仅双方都接收同伴标记的条件发生接触。

[首次独立留出](docs/flybrain-companion.md#holdout)的 192 场均已完成并重算。在预先指定的 8 组新几何上，双方记忆全开和全关均无重聚，未达到净增 2 组的目标。[视野复核](docs/flybrain-companion.md#inventory)显示，H01 只有 B 席看到 A，H02～H08 则在分离后没有重见。[后续开发对照](docs/flybrain-companion-search.md#audit)分开检验首次发现和失去同伴后的搜索。

有原 AF-02 批次时，在 `develop` 上运行 [`companion turns`](docs/flybrain-companion-turns.md#pilot)。以 `pilot` 短测、`duration` 比较统一时长、`matrix` 核对单席与双方的效果、`feedback` 检验重见后的标记是否影响操纵。已见布局中，双方定时转弯后有部分方向达到持续结伴。接管横向操纵后，撤除后续标记未改变这些试飞的航迹。

接着用 [`release`](docs/flybrain-companion-release.md#normal) 定时交还控制、[`stop-search`](docs/flybrain-companion-release.md#stop-search) 检验失联搜索，再用 [`delayed`](docs/flybrain-companion-release.md#delayed) 检验交还 5 秒及 15 秒后的反馈。已见布局中，最后方位组在双方交还并停搜后，教师与冻结直传各有 10/14 个方向在终场前 5 秒连续满足距离和航向要求。延迟撤除双方标记后均降至 0/14。成功方向均为单侧可见，初始搜索和定时转向仍有外部辅助。

用 [`fixed` 与 `channels`](docs/flybrain-companion-channels.md#verify) 分开检验方位和仰角，用 [`gaps`](docs/flybrain-companion-channels.md#gaps) 检查输入中断后恢复。交还并停搜后，单清方位就复现了撤除整枚标记的航迹。参见[开发试飞计数](docs/flybrain-companion-release.md#inventory)及[固定观测量化复算](docs/flybrain-companion-channels.md#quantization)。本地补充的 [`recovery` 对照](docs/flybrain-companion-channels.md#recovery-run)在 420 场已见条件下检验恢复后的量化。直传改为全连续仍未挽回丢失的四个方向。

本地分支另有 [`coefficients`](docs/flybrain-companion-channels.md#coefficients) 和 [`switch-time`](docs/flybrain-companion-channels.md#switch-time)。恢复时交换横向系数未改变合格方向。直传起飞、交还 5 秒后中断时，交还时切换为教师能保住 H04 及镜像，中断开始才切换则另失去 H06 及镜像。三批合计 1,064 场，均为已见条件。用[逐席时钟复算](docs/flybrain-companion-channels.md#clock-alignment)可检查两种驾驶在同一物理步和各自事件步的机距差。

本地的 [`search-readout`](docs/flybrain-companion-channels.md#search-readout) 和 [`search-gaps`](docs/flybrain-companion-channels.md#search-gaps) 另飞 84 场。直传起飞时只在首次失联搜索期用教师，交还 5 秒后中断方位 20 窗，合格方向从 6/14 回到 10/14。完整场的距离余量增加得更多，不能据此推断中断损失减小。

[`search-factors`](docs/flybrain-companion-channels.md#search-factor-trials) 补飞 168 场，将搜索期的机体量化和横向系数分开比较。固定连续机体输入时，换用直传系数早 24 或 30 步重见。机体输入量化后，同样换系数只早 6 步或不变。[交还时刻对照](docs/flybrain-companion-channels.md#release-timing)新增 224 场。提前一窗缓解 H03 持续失联，同时丢失 H05 两个合格方向。七批本地试飞合计 1,540 场，均为已见条件，未更改默认驾驶。

## 参与开发

我们在本仓库持续开发。欢迎从[路线图](ROADMAP.md)中选一个可复现的问题，在 Issues 讨论预期结果，从 `develop` 创建功能分支，并向 `develop` 提交 Pull Request 和验证记录。测试范围与反馈方式见[贡献说明](CONTRIBUTING.md)。项目采用 [Apache License 2.0](LICENSE)，署名见 [NOTICE](NOTICE)。外部工具、可选依赖和本地生成资源见[第三方说明](THIRD_PARTY.md)。
