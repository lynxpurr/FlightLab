# 命令行验证与试飞报告

先按[首次运行](../README.md#quick-start)完成构建。所有命令均从项目根目录执行。

## 原生模式

在原生环境运行以下检查。`smoke` 以无窗口模式验证游戏操作，`trials` 将 HTML 和 CSV 写入 `reports/` 下的独立目录。命令失败时返回非零退出码。`level` 和两种离线复算入口随 v0.2.0 提供。

```powershell
.\run.cmd check
.\run.cmd smoke
.\run.cmd trials
.\run.cmd wind
.\run.cmd traffic
.\run.cmd multi
.\run.cmd level native
```

## Chrono 与同输入对比

按[可选环境说明](chrono.md)安装 PyChrono 10。独立试飞分别运行两套求解器，Compare 模式将同一份操纵指令同步给参考机。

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

[Windows 自动检查](../.github/workflows/windows.yml)覆盖安装脚本、渲染文件处理、原生飞行、Godot 无窗口操作和试飞。手动运行工作流时可选 Chrono 集成检查。独立窗口需在有图形桌面的 Windows 电脑上执行[图形回归](chrono.md)。

## 项目目录

| 目录 | 内容 |
|---|---|
| [core](../core/) | 飞行状态、求解器调度、规则驾驶员、试飞报告与海岸场景几何 |
| [game](../game/) | Godot 场景、程序生成的模型、海岸俯视图、仪表、输入与回放 |
| [chrono_scene](../chrono_scene/) | 物理桥接、可选的独立海岸试飞和仪表生成器 |
| [tests](../tests/) | C# 无窗口回归、求解器集成、Python 单元测试与桌面图形回归 |
| [docs](../docs/) | 设计、图解与拟议实验用例 |

## 场景检查与报告

**风况试飞**　`wind` 单独验证[四组进近样例](approach-wind-v1.json)，在 `reports/approach-wind-v1/` 生成横风和横偏曲线、逐步遥测与接地或复飞记录。`check` 包含原生风况验证，`check-chrono` 还会检查 Chrono 和对比模式。结果与评审范围见[场景规格](scenarios-v0.2.md)。

**进近交通**　`traffic` 在相同侧风下验证[两个横穿时刻](approach-traffic-v1.json)，并复用原着陆操纵做一次预期接触的对照。报告保存在 `reports/approach-traffic-v1/`，可比较预测、实际净距、复飞决策和接触步号。交通专项也已纳入 `check` 和 `check-chrono`。

**多机进近**　`multi` 验证[错时通行和两种转弯交会](approach-multi-v1.json)，另用普通复飞操纵进行两次对照。打开 `reports/approach-multi-v1/` 本次生成的 `index.html`，可以在俯视图和侧视图中拖动时间滑块，比较每架飞机的预警和最近交会时刻。多机专项也纳入了两套完整检查。

**海岸场景试飞**　`.\run.cmd check` 预检 20 个布局，并用 Native 验证直航、侧门绕行和交通接触。`.\run.cmd check-chrono` 还会用 Chrono 独立试飞。每套求解器运行 72 回合，既检查能否通过，也检查在何时与哪个实体失去间隔。S2 沿中线直飞应先间隔不足再接触浮标。

每次检查都会在 `reports/coast-v1/` 下保存一个批次。双求解器批次约占 432 MiB，重复运行会保留先前记录。将输出的批次目录传给 `.\run.cmd coast-replay "<批次目录>"`，即可从逐步记录离线复算，包括在仅安装原生环境的机器上复核 Chrono 记录。记录格式与绕行几何样本见[场景规格](scenarios-v0.2.md)。
