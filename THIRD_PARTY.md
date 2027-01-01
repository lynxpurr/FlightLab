# 外部组件与资源来源

[LICENSE](LICENSE) 和 [NOTICE](NOTICE) 适用于本项目发布的内容。下表说明运行时需要另外获取的组件。发布可执行包时须另行核对实际随包分发的组件与许可。

| 资源 | 在项目中的用途 | 来源 |
|---|---|---|
| Godot 4.8 .NET 及随附的 GodotSharp、SDK 和源生成器 | 编辑器、运行时、离线 NuGet 源 | [官方下载](https://godotengine.org/download/archive/4.8-stable/) · [发行包](https://github.com/godotengine/godot-builds/releases/tag/4.8-stable) · [许可及鸣谢](https://godotengine.org/license/) |
| .NET SDK 10.0.405 | 编译 C#、执行测试 | [微软发布元数据](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json) · [.NET 项目](https://github.com/dotnet/core) |
| Python、micromamba、Project Chrono、Irrlicht 和相关依赖 | 可选的物理桥与独立窗口 | [Project Chrono](https://github.com/projectchrono/chrono) · [环境清单](chrono_scene/win-64.lock) |
| Consolas、Microsoft YaHei UI | 仅在独立窗口使用本机已安装的字体绘制仪表 | [本地生成脚本](chrono_scene/lettering.ps1) |

仓库不包含上述软件的二进制包、系统字体或预生成字图。飞机与海岸场景由 [Godot 代码](game/Models.cs) 和 [Chrono 代码](chrono_scene/visuals.py)构造。文档中的 SVG 是项目示意图，JSON 包括场景参数、实验计划、合成样例、验证摘要与汇总指标。[可选 CPU 探测器](docs/flybrain-probe.md)使用独立安装的 [Brian2](https://github.com/brian-team/brian2)、NumPy、PyArrow 和 psutil，[环境锁文件](flybrain/requirements.lock)列出依赖。FlyWire 数据、Eon 源码和模型权重均未随项目分发。参考来源与使用范围见探测说明。

[首页和版本说明截图](docs/images/)由 Godot 在游戏内直接导出，记录的是本项目画面。截图生成步骤见[贡献说明](CONTRIBUTING.md)。Windows 自动检查使用 [actions/checkout](https://github.com/actions/checkout) 和 [actions/setup-python](https://github.com/actions/setup-python)，工作流固定到相应的提交。可选集成任务从 conda-forge 下载 micromamba 并检查 SHA-256。
