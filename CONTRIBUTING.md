# 参与 FlightLab

复现问题时请注明 Windows 版本、启动方式、场景、求解器、按键顺序、期望与实际表现。截取报告或日志前请清除用户名、本机路径、凭据等个人信息。涉及安全问题时，请勿在公共讨论中张贴敏感数据。

1. 从 [README](README.md) 的原生安装与验证开始。保持 `core/` 独立于 Godot，游戏和命令行共用物理状态与裁判。
2. 修改物理、驾驶或计分逻辑时，在 [tests/Program.cs](tests/Program.cs) 补充正常场景和失败反例。修改 Godot 输入或回放时运行 `smoke`。涉及桥接时同步检查 C# 和 Python 的消息布局，并运行可选验证。
3. 比较求解器时说明是同输入对照还是独立闭环。说明已运行的命令、未覆盖的平台和限制，避免把游戏计算结果解释成实际机型参数。
4. 提交前检查暂存文件。不要提交本地工具、环境、录屏、报告、缓存、字形图集、数据集或模型权重。新增外部资产时需说明来源和使用条件。
5. 改动功能时更新对应的运行说明。设计文档中的提案请与已实现功能分开描述。文档和代码使用 UTF-8，命令脚本的换行由 `.gitattributes` 管理。

## 分支与合入

- 默认分支 `main` 保留稳定版本。开发工作从 [develop](https://github.com/lynxpurr/FlightLab/tree/develop) 分出 `feature/*`。提交 Pull Request 时将目标分支设为 `develop`，确认差异里只包含本次工作。
- 合入前附上相应的本地测试和未测范围，核对 GitHub Actions 结果。清理临时分支前确认所需改动已合入且没有仍在使用它的 Pull Request。发行评审、合入 `main`、打标签和发布分别处理。
- FlyBrain 实验请按[主规格第 9 节](docs/flybrain-spec.md#next-plan)区分现有基线和待实现对照。报告应能追溯到具体提交、配置和数据指纹。公开文档只放复现方法、汇总与限制，原始批次和本机路径留在本地。

## 回归测试

推送和拉取请求触发 [Windows 自动检查](.github/workflows/windows.yml)。默认任务覆盖原生构建与试飞、Python 单测和模拟控制进程。它不下载全脑连接数据或训练权重。全脑、双引擎独立评测和带界面耐久须另列证据。`python -B -m unittest discover -s tests -v` 使用标准库，覆盖中断续传、校验失败、临时目录选择、异常恢复、缺失字图与失败输出保护。手动触发并选择 `chrono` 后，还会安装 [Windows 锁定环境](chrono_scene/win-64.lock)并执行无窗口集成测试。

自动检查另用一次性 Python 3.12 环境，按 [FlyBrain 依赖版本](flybrain/requirements.lock)只安装 NumPy 和 PyArrow。已有独立研究环境可用其解释器执行 `python -I -B -m unittest discover -s tests -p "*_checks.py" -v`，复核小图重排、锁边、脉冲编码和读出。该组检查无需原始连接数据或训练好的模型。`.\run.cmd check` 还覆盖[反馈开发集](docs/flybrain-feedback-dev.md)的事件时钟、暂停与复算反例。

修改图形资源、启动方式或文件路径时，在带桌面的 Windows 上额外运行 [Chrono 图形回归](docs/chrono.md)。改动引擎或项目画面时，`.\run.cmd capture` 和 `.\run.cmd capture-compare` 可重新生成游戏截图。首页和版本说明使用以下五张项目内画面，更新时复查无个人路径或外部窗口内容。

| 生成文件 | 文档文件 |
|---|---|
| `captures/AI-Deck.png` | `docs/images/carrier.png` |
| `captures/Cobra.png` | `docs/images/cobra.png` |
| `captures/Compare-AI-Circuit.png` | `docs/images/compare.png` |
| `captures/Coast-S5.png` | `docs/images/coast-s5.png` |
| `captures/Multi-Pass-55002.png` | `docs/images/multi-pass.png` |
