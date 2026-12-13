# FlightLab 版本说明

## 开发中 · 尚未发布

- 加入[海岸练习](docs/scenarios-v0.2.md) S1～S5，支持航门、浮标、脚本交通、连续间距判定、回放接管和独立复算。
- 加入变向侧风、通勤机横穿和多机进近。规则驾驶员可以复飞并为另一架飞机做一次横向避让。原 F6 五项保留。
- 建立 [FLY-001 平飞基线](docs/flybrain-spec.md)。用 `level` 分别运行零输入和手写反馈控制，用 `level-replay` 复算逐帧记录。原基线独立运行。
- 增加可选的 [FlyBrain 全脑闭环](docs/flybrain-full.md)。C++ 稀疏 CPU 与 Brian2 逐脉冲对照，OpenCL 支持离线比对。Native 可执行未训练的平飞诊断、回放与复算。
- 增加[全脑自由试飞](docs/flybrain-free.md)，支持切换初态和输出增益。固定演示同时显示脉冲、四轴操纵历史和零输入高度对照。
- 增加 [FlyBrain 诊断](docs/flybrain-probe.md)。全脑 CPU 探测与游戏隔离。独立模拟脚本可接管平飞，支持逐窗复核、故障停步和手动接管。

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
