# FlightLab · 飞行实验室

**Windows x64 · Godot 4.5.1 .NET · C# · Apache-2.0**

FlightLab is a desktop flight simulation sandbox with four interactive lessons, rule-based autopilot, replay and an optional Project Chrono backend. The interface and flight notes are in Chinese.

拉起机头时，飞机为什么还在下降？在同一条进近航线上，换用刚体求解器会怎样？你可以自己飞，也可以让自动驾驶完成试飞，再回放操纵、姿态和航迹。飞机、参数和评分规则均为教学游戏设计，仅用于虚拟实验。

## 首次运行

在 Windows x64 上准备 Python 3.11 或更高版本与 `curl.exe`。下载源码并解压到可写目录，在含 `project.godot` 的目录打开 PowerShell。原生模式无需安装 Chrono。

```powershell
python setup.py
.\run.cmd build
```

[安装脚本](setup.py)从微软和 Godot 的发布地址下载 .NET SDK 10.0.405 与 Godot 4.5.1 .NET 的 Windows x64 压缩包，校验 SHA-512 后解压到 `%LOCALAPPDATA%\FlightLab\tools`。首次安装需要网络，已有相应可执行文件时跳过下载。启动器仅在当前进程内设置工具路径。

- 双击 **[AI.cmd](AI.cmd)** 观看自动绕场。按 **V** 加速，按 **F** 接管。按 **P** 回看最近一段飞行，按 **Enter** 从所选帧接管。
- 双击 **[run.cmd](run.cmd)** 手动飞行。按 **1–4** 切换跑道起飞、陆地着陆、移动甲板着舰和眼镜蛇演示。按 **Tab** 查看操作说明。
- 按 **F6** 连续执行绕场、侧风进近、着舰、复飞和特技试飞。完成后按 **O** 打开报告。完整操作见[飞行手册](docs/guide.md)。

![相同飞机分别接近固定跑道和移动甲板的示意图](docs/landing.svg)

## 选择求解器

| 模式 | 计算方式 | 需要 PyChrono |
|---|---|---|
| F2 原生 | C# 飞行模型和等效接触，固定 120 Hz | 否 |
| F3 Chrono | 本地 Python 进程运行刚体动力学，三点轮组接触 | 是 |
| F4 对比 | Chrono 提供画面和反馈，原生参考机同步接收同一份操纵指令 | 是 |

先按[可选环境说明](docs/chrono.md)安装 PyChrono 10，再运行 [ChronoGame.cmd](ChronoGame.cmd) 或 [Compare.cmd](Compare.cmd)。两种模式共享部分气动力与角速度控制逻辑。F4 比较相同输入下的轨迹差异，不能代替两次独立闭环试飞。

## 命令行验证

在原生环境运行以下检查。`smoke` 以无窗口模式验证游戏操作，`trials` 将 HTML 和 CSV 写入 `reports/` 下的独立目录。命令失败时返回非零退出码。

```powershell
.\run.cmd check
.\run.cmd smoke
.\run.cmd trials
```

装好可选环境后，还可运行以下检查。

```powershell
.\run.cmd check-chrono
.\run.cmd smoke-compare
.\run.cmd trials chrono
.\run.cmd trials compare
.\ChronoFlight.cmd --check
```

## 已实现与规划

| 目录 | 内容 |
|---|---|
| [core](core/) | 飞行状态、求解器调度、规则驾驶员与试飞报告 |
| [game](game/) | Godot 场景、程序生成的模型、仪表、输入与回放 |
| [chrono_scene](chrono_scene/) | 物理桥接、可选的独立海岸试飞和仪表生成器 |
| [tests](tests/) | C# 无窗口回归与求解器集成检查 |
| [docs](docs/) | 设计、图解与拟议实验用例 |

当前驾驶员使用[规则与反馈控制](core/Pilot.cs)。[游戏设计](docs/design.md)中的海岸接力、NPC 与障碍场景，以及 [FlyBrain 规格](docs/flybrain-spec.md)中的神经控制仍处于设计阶段。[平飞](docs/flybrain-level-v1.json)和[海岸](docs/flybrain-coast-v1.json)配置用于规划验收，仓库未包含全脑连接数据、训练权重或可运行的神经驾驶员。

## 参与开发

阅读[贡献说明](CONTRIBUTING.md)了解测试范围与问题反馈。项目采用 [Apache License 2.0](LICENSE)，署名见 [NOTICE](NOTICE)。外部工具、可选依赖和本地生成资源见[第三方说明](THIRD_PARTY.md)。
