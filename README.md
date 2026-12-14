# FlightLab · 飞行实验室

**开发分支 · 发布基线 v0.1.0 · Windows x64 · Godot 4.8 .NET · C# · Apache-2.0**

**An Open Flight Simulation and Embodied Intelligence Research Platform**

FlightLab pairs four interactive flight lessons with a rule-based autopilot, replay and an optional Project Chrono backend. You can compare two physics models using the same control inputs. The [roadmap](ROADMAP.md) outlines future learning experiments. The interface and flight notes are in Chinese.

拉起机头时，飞机为什么还在下降？在同一条进近航线上，换用刚体求解器会怎样？你可以自己飞，也可以让自动驾驶完成试飞，再回放操纵、姿态和航迹。飞机、参数和评分规则均为教学游戏设计，仅用于虚拟实验。

![海燕进入移动甲板进近，左侧显示相对高度与着舰钩，右侧显示自动驾驶操纵量](docs/images/carrier.png)

[下载 v0.1.0 源码和校验文件](https://github.com/lynxpurr/FlightLab/releases/tag/v0.1.0) · [快速开始](#quick-start) · [飞行手册](docs/guide.md) · [可选物理引擎](docs/chrono.md) · [版本说明](CHANGELOG.md) · [开发路线图](ROADMAP.md) · [贡献指南](CONTRIBUTING.md)

下载的 **v0.1.0** 提供四课、五项试飞、回放和双求解器。海岸航路、变向侧风、进近交通及 [FLY-001 平飞恢复](docs/flybrain-spec.md) 随开发分支提供，尚未打进发行包。平飞实验保留零输入和手写反馈对照，可选用独立的果蝇全脑模型。

<a id="quick-start"></a>
## 首次运行

在 Windows x64 上准备 Python 3.11 或更高版本与 `curl.exe`。体验发行版可下载 `FlightLab-v0.1.0-source.zip` 并解压到可写目录。使用开发分支时直接进入对应源码目录。两者均在含 `project.godot` 的目录打开 PowerShell。原生模式无需安装 Chrono。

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

**FlyBrain B2 中途扰动**　已配置 B1 时可运行 `.\FlyBrain.cmd demo --backend b2`。先看倒计时，第 9.75 秒两架模拟飞机同时升高 17 米。比较平滑读出和零输入参考机的高度。按 N 切换 8 种扰动。见[反馈、重连与耐久实验](docs/flybrain-study.md)。

**FlyBrain B1 平飞恢复**　按[训练与验收说明](docs/flybrain-b1.md)配置候选后，运行 `.\FlyBrain.cmd demo --backend b1`。首轮从 620 米恢复到 600 米。按 N 切到复合扰动，观察四轴操纵和零输入参考轨迹。B1 通过双引擎平飞测试，错时和直接映射对照也都过线。尚无连接结构优势的证据。

**FlyBrain A1 全脑诊断**　按[准备与复现说明](docs/flybrain-full.md)单独配置模型后，`.\FlyBrain.cmd demo --backend full` 可在 Native 查看全脑闭环，`.\FlyBrain.cmd check --backend full` 生成带零动作对照的可复算报告。A1 的固定映射未经训练，未通过平飞恢复目标。

**观察全脑操纵**　已准备好全脑后端时，运行 `.\FlyBrain.cmd free`。用 0～4 切换输出增益，按 N 换初态。左侧比较实际高度和同初态零输入飞机，右侧显示脉冲与四轴动作。见[自由试飞与弱信号检查](docs/flybrain-free.md)。

**FlyBrain 模拟数据**　开发分支用 `.\FlyBrain.cmd demo` 体验外部脚本驾驶，按 F 可接管。`.\FlyBrain.cmd check --backend mock` 验证通信与逐步操纵，附加 `--chrono` 可检查独立闭环和同输入对比。模拟驾驶仅需普通 Python。全脑连续运行探测在独立环境进行。见[诊断与复现说明](docs/flybrain-probe.md)。

**平飞恢复对照**　`.\run.cmd level native` 运行 [FLY-001](docs/flybrain-spec.md) 的零输入 Z 和手写控制 R 两组基线。可选 `chrono` 或 `both`。每组、每个引擎分别统计 32 次扰动恢复和 4 次配平诊断。打开输出目录的 `index.html` 可切换初态和种子，比较高度、空速、航向与坡度误差。双引擎批次约 170 MiB。用 `.\run.cmd level-replay "<批次目录>"` 从记录复算，无需安装脑模型或启动求解器。

教学场景使用[规则与反馈控制](core/Pilot.cs)。[海岸航路](docs/flybrain-coast-v1.json)由玩家手动飞行，交通按时间表移动。独立的平飞实验保留游戏自稳，关闭教学自动驾驶。A1 使用固定读出，B1 只训练从脉冲计数到操纵的外围系数，B2 对读出做因果平滑。普通教学和试飞不加载神经模型。仓库未包含全脑连接数据或训练权重。

## 参与开发

我们在本仓库持续开发。欢迎从[路线图](ROADMAP.md)中选一个可复现的问题，在 Issues 讨论预期结果，并通过 Pull Request 提交改动和验证记录。测试范围与反馈方式见[贡献说明](CONTRIBUTING.md)。项目采用 [Apache License 2.0](LICENSE)，署名见 [NOTICE](NOTICE)。外部工具、可选依赖和本地生成资源见[第三方说明](THIRD_PARTY.md)。
