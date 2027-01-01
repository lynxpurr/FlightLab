# FlightLab · 飞行实验室

在移动甲板上着舰，迎着侧风进近，或从回放里接管飞机，试试另一条避让路线。FlightLab 是一款开源飞行模拟游戏，也能用相同的操纵指令比较两套物理引擎的航迹。

FlightLab is an open-source flight simulator for Windows x64 with a Chinese interface. [English setup and controls](docs/release-v0.2.0.md#english)

**[下载 v0.2.0 源码包](https://github.com/lynxpurr/FlightLab/releases/download/v0.2.0/FlightLab-v0.2.0-source.zip)** · [安装与启动](#quick-start) · [飞行手册](docs/guide.md) · [FlyBrain 实验](#flybrain) · [发行说明](https://github.com/lynxpurr/FlightLab/releases/tag/v0.2.0)

| [![自动驾驶沿下滑线接近移动甲板](docs/images/carrier.png)](docs/images/carrier.png) | [![本机复飞后右转，避让沿圆弧接近的 B 机](docs/images/multi-pass.png)](docs/images/multi-pass.png) |
|:---:|:---:|
| **移动甲板着舰** · 对准甲板上的落点 | **动态空域** · 复飞后还要避开第二架飞机 |

<a id="quick-start"></a>
## 安装与启动

需要 **Windows x64、Python 3.11+ 和 `curl.exe`**。首次安装需要联网。普通飞行无需 PyChrono、FlyBrain 或模型数据。

1. 下载上方源码包，和 [SHA-256 校验文件](https://github.com/lynxpurr/FlightLab/releases/download/v0.2.0/FlightLab-v0.2.0-source.zip.sha256)，按[升级指南](docs/release-v0.2.0.md)核对摘要，再解压到新的可写目录。
2. 在包含 `project.godot` 的文件夹打开 PowerShell，依次运行以下命令。

   ```powershell
   python setup.py
   .\run.cmd build
   ```

3. 双击 **[AI.cmd](AI.cmd)** 观看自动绕场，按 **F** 接管。想自己驾驶，双击 **[run.cmd](run.cmd)**，按 **Tab** 查看操作。

[安装脚本](setup.py)下载并校验 Godot 4.8 .NET 和 .NET SDK 10.0.405。工具保存在 `%LOCALAPPDATA%\FlightLab\tools`，已有安装可复用。

## 第一次试飞 · 复飞后为什么还要转弯？

打开 `run.cmd`，依次按 **U → N → Enter** 进入多机进近 **55002**。先看蓝色 A 机横穿跑道，再看右侧地图。橙色 B 机正沿圆弧接近，本机复飞后向右转弯避让。

结束后按 **K** 跳到最近交会，用 **← / →** 逐步回看。按 **Enter** 可从选中帧接管。只想看报告，按 **P** 返回结束画面，再按 **O** 保存并打开报告。

| 想试什么 | 操作 | 观察重点 |
|---|---|---|
| 四节基础课 | **1–4** | 跑道起飞、陆地降落、移动甲板着舰和[眼镜蛇演示](docs/images/cobra.png) |
| [海岸航路](docs/images/coast-s5.png) | **5–9 → Enter** | 从直航到混合航路，绕开浮标、通勤机与漂移气球 |
| 变向侧风 | **0 → Enter** | 看 53003 着陆，再按 **N → Enter** 看 53004 复飞 |
| 单机横穿 | **J → Enter** | 再按 **N → Enter**，看横穿推迟 2.25 秒后本机如何决策 |
| 自动试飞 | **F6** | 连续飞完五项，按 **O** 查看报告 |

在海岸、风况和交通练习中，按 **N** 切换样例，按 **R** 重试。飞机、参数与评分为虚拟实验设计。

## 比较物理引擎

默认的 **F2 原生模式**使用 C# 飞行模型，以 120 Hz 更新。按[安装说明](docs/chrono.md)准备 PyChrono 10 后，按 **F3** 或启动 [ChronoGame.cmd](ChronoGame.cmd) 使用 Chrono。按 **F4** 或启动 [Compare.cmd](Compare.cmd) 进入对比模式。

[对比画面](docs/images/compare.png)中，两架飞机接收相同的操纵指令。观察第一次转弯时的高度、空速和位置差。要比较两套引擎各自完成任务的能力，请分别运行[独立试飞](docs/verification.md)。

<a id="flybrain"></a>
## FlyBrain · 可选研究实验

想先看规则驾驶如何穿过海岸航门，可用 Python 3.12+ 在项目根目录运行 `.\FlyBrain.cmd coast demo --teacher native`。这个示范无需模型权重。

- [实验索引与复现命令](docs/flybrain-experiments.md)涵盖平飞恢复、海岸驾驶、双眼避障和双机互动。
- [研究环境与兼容性](docs/release-v0.2.0.md#research)说明外部数据、冻结模型和依赖版本限制。历史结果不能直接当作新版环境的复现结果。

## 开发与验证

- [文档目录](docs/) · [命令行验证与报告](docs/verification.md) · [场景规格](docs/scenarios-v0.2.md) · [Windows CI](https://github.com/lynxpurr/FlightLab/actions/workflows/windows.yml)
- [版本记录](CHANGELOG.md) · [路线图](ROADMAP.md) · [贡献指南](CONTRIBUTING.md) · [提交问题](https://github.com/lynxpurr/FlightLab/issues)

[Apache-2.0](LICENSE) · [署名](NOTICE) · [第三方说明](THIRD_PARTY.md)
