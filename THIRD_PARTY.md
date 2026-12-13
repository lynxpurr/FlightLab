# 外部组件与资源来源

[LICENSE](LICENSE) 和 [NOTICE](NOTICE) 适用于本项目发布的内容。下表说明运行时需要另外获取的组件。发布可执行包时须另行核对实际随包分发的组件与许可。

| 资源 | 在项目中的用途 | 来源 |
|---|---|---|
| Godot 4.5.1 .NET 及随附的 GodotSharp、SDK 和源生成器 | 编辑器、运行时、离线 NuGet 源 | [发行包](https://github.com/godotengine/godot-builds/releases/tag/4.5.1-stable) · [许可及鸣谢](https://godotengine.org/license/) |
| .NET SDK 10.0.405 | 编译 C#、执行测试 | [微软发布元数据](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json) · [.NET 项目](https://github.com/dotnet/core) |
| Python、micromamba、Project Chrono、Irrlicht 和相关依赖 | 可选的物理桥与独立窗口 | [Project Chrono](https://github.com/projectchrono/chrono) · [环境清单](chrono_scene/win-64.lock) |
| Consolas、Microsoft YaHei UI | 仅在独立窗口使用本机已安装的字体绘制仪表 | [本地生成脚本](chrono_scene/lettering.ps1) |

仓库不包含上述软件的二进制包、系统字体或预生成字图。飞机与海岸场景由 [Godot 代码](game/Models.cs) 和 [Chrono 代码](chrono_scene/visuals.py)构造。文档中的 SVG 是项目示意图，JSON 是场景参数。FlyWire、Eon 和相关论文仅作[研究设计参考](docs/flybrain-spec.md)，没有引入其源代码、原始数据或模型权重。
