# FlyBrain 全脑探测与外部控制

> **v0.2.0 兼容性**　新环境使用 NumPy 2.2.6 和 PyArrow 26.0.1。下文的原实验记录、模型与登记摘要保留历史版本。新构建请使用独立目录，先阅读[升级与复现限制](release-v0.2.0.md#research)。

本文保留两个独立诊断入口。M1 在独立的 Python 环境推进真实连接组。M2 让一个纯标准库 Python 脚本控制虚构飞机。这两个入口用于单独排查模型和控制链路。接下来按[稀疏 CPU 构建](flybrain-full.md)运行未训练的 A1。要观察平飞恢复，继续准备[B1 训练读出](flybrain-b1.md)或使用同一候选运行[B2 中途扰动](flybrain-study.md)。各入口的验收范围见[规格第 4、5、8、9 节](flybrain-spec.md)。

## M2　先试外部控制

安装[原生开发环境](../README.md)，让 `python` 指向可用的 Python 3.12 或以上版本，也可用 `FLIGHTLAB_MOCK_PYTHON` 指定解释器绝对路径。只有带 `--chrono` 的检查需要现有 PyChrono 环境。

```powershell
.\FlyBrain.cmd demo
.\FlyBrain.cmd smoke
.\FlyBrain.cmd check --backend mock
.\FlyBrain.cmd check --backend mock --chrono
.\FlyBrain.cmd verify --run "<上次 check 输出的完整批次目录>"
```

- **demo** 在 Native 上从 620 m 开始。屏幕显示“模拟数据”、物理步号、控制窗和实际四轴。Esc 暂停或恢复，R 重置，F 或操纵键结束外控。P 进入或退出回放，方向键逐帧，Enter 从所选帧接管。接管后可用场景键、F2～F4 和 F6。交互诊断只保留内存回放。
- **smoke** 用无窗口 Godot 验证等待中的暂停、缓存动作与接管优先级、回放分支、重置、故障停步与恢复。
- **check** 用首个种子进行 Native 零动作配平，逐帧对照本地 Z，另用 `mixed1` 验证观察反馈。加 `--chrono` 会再跑 Chrono 独立闭环与 Compare 同输入诊断。每条轨迹有 600 次请求、3,600 个物理步和含初态的 3,601 帧。Compare 每步核对参考机输入，不额外请求。模拟反馈只用于检验通路，不能当作 R 或神经组成绩。
- **verify** 不启动物理或控制进程。读取 `mock-1` 清单，重建每步误差和每窗输入，对照握手、重置、600 组请求应答及关闭记录。原来的 `baseline-2` 继续使用 `run.cmd level-replay`。

[外部客户端](../core/FlyBrainClient.cs)采用协议 v1。每行 UTF-8 JSON 含换行至多 64 KiB。模拟后端的 `model` 为脚本 SHA-256，`mapping` 为 UTF-8 字符串 `mock-v1/zero` 或 `mock-v1/feedback` 的 SHA-256，`window_us=50000` 表示控制周期。模拟进程不推进神经时间。每次仅一个请求在途，失败窗不重试。新会话使用新 ID。加载、重置、单次决策和关闭默认上限依次为 300、60、60、2 秒。

[诊断批次](../tests/MockBatch.cs)写入 `reports/flybrain/<run-id>/`，包含 `index.html`、清单、套件、汇总、回合表、逐帧状态、逐窗动作和 `wire.jsonl`。后者每行是一对请求与应答及等待毫秒数。错误时保留未完成清单和原因。[故障夹具](../tests/MockChecks.cs)另测超时、断流、错序、错误版本、非有限值、动作越界等。故障与接管检查以命令退出码和控制台输出为准，不能仅凭批次目录判断。

## M1　复现全脑连续推进

### 来源和使用范围

本地 CPU 原型使用 [Eon fly-brain 的固定提交](https://github.com/eonsystemspbc/fly-brain/tree/72b04ce1436cd2a6d864bfac7d278e3a168a6d4a) 中的 FlyWire v783 数据和参考刺激定义。按 [Shiu 等的积分发放模型](https://doi.org/10.1038/s41586-024-07763-9)与上游参数独立构建 Brian2 网络。没有运行上游批处理脚本，没有将本地结果与上游某次随机基准的输出作逐脉冲比较。

| 对象 | 核查记录 |
|---|---|
| 代码 | [上游许可说明](https://github.com/eonsystemspbc/fly-brain/blob/72b04ce1436cd2a6d864bfac7d278e3a168a6d4a/README.md#license)列出 GPL-2.0-or-later 及第三方例外。探测器只对输入文件校验哈希并静态读取刺激常量 |
| 数据 | [FlyWire 发布与引用指南](https://home.flywire.ai/guidelines)列出 CC BY-NC 4.0。使用时保留来源和版本，按指南引用[连接组论文](https://doi.org/10.1038/s41586-024-07558-y)及相关数据贡献者。使用上游整理表时还应核对其具体条款 |
| 权重 | 运行时从有符号连接计数计算突触效力。无训练检查点。未确认衍生权重的分发条件，不打包或发布 |

### 2026-12-13 本机记录

使用 Windows 11 x64、Ryzen 7 8845HS、Python 3.12.10、Brian2 2.8.0 的 NumPy CPU 运行模式。完整加载 138,639 个神经元、15,091,983 条连接记录，`Connectivity` 列合计 54,492,922。已核对全部前后神经元索引和带符号权重。没有用子图或 GPU。

| 对照 | 结果 |
|---|---|
| 参考刺激与种子恢复 | 两次各 16,477 个脉冲，逐项相同，输入组外 12,465 个 |
| 预生成刺激，1 秒与 20 × 50 ms | 各 17,198 个脉冲，396 个活跃神经元，全部索引及步号相同 |
| 500 ms 后将刺激率从 200 Hz 改为 50 Hz | 在线切换与预先安排各 10,284 个脉冲，逐项一致，切换前缀未改变 |
| 回合隔离 | 静默回合零脉冲，恢复原输入后重现全部 17,198 个脉冲 |

进程内从脚本启动到建网约 4.97 秒，含第一个参考秒共 58.46 秒。预热后 100 窗平均 **2,663 ms**，P50、P95、P99 依次为 2,611、3,180、3,246 ms。进程峰值工作集约 971 MiB，测量期平均占用约一个逻辑核的 99.3%。同期有本地开发和回归负载，数字以本机本次运行记录为准。

仿真倍率约 **0.0188×**。按均值估算，Brian2 NumPy 运行 30 秒回合仅神经计算就需约 **26.6 分钟**。该路径保留用于核对脉冲。闭环使用[稀疏 CPU 后端](flybrain-full.md)，保留时间比例、控制频率和冻结计分阈值。

首次探测在重置后遇到 Brian2 刺激时间表长度不一致，结果作废。显式清空后，独立原型完整跑通并保存脚本快照。仓库命令追加了预检和离线复核。预检单独覆盖随机刺激、预生成刺激、再恢复随机刺激的顺序。完整数字来自原型，仓库命令已用原始记录复核。

### 输入与独立环境

按使用范围取得以下四个原始文件，保留字节和文件名，放在仓库外同一目录。两个数据文件合计 104,270,629 字节。完整 SHA-256 在[探测器](../flybrain/probe.py)的 `FILES` 中，读取前强制核对。不要安装到 PyChrono 环境。

| 上游路径 | 用途 |
|---|---|
| [data/2025_Completeness_783.csv](https://github.com/eonsystemspbc/fly-brain/blob/72b04ce1436cd2a6d864bfac7d278e3a168a6d4a/data/2025_Completeness_783.csv) | 位置到神经元 ID 的对应关系 |
| [data/2025_Connectivity_783.parquet](https://github.com/eonsystemspbc/fly-brain/blob/72b04ce1436cd2a6d864bfac7d278e3a168a6d4a/data/2025_Connectivity_783.parquet) | 前后神经元索引、连接计数和符号 |
| [code/benchmark.py](https://github.com/eonsystemspbc/fly-brain/blob/72b04ce1436cd2a6d864bfac7d278e3a168a6d4a/code/benchmark.py) | 默认 sugar 刺激，21 个输入 ID，200 Hz |
| [code/run_brian2_cuda.py](https://github.com/eonsystemspbc/fly-brain/blob/72b04ce1436cd2a6d864bfac7d278e3a168a6d4a/code/run_brian2_cuda.py) | 固定参考参数来源 |

Windows x64、Python 3.12。下例在仓库同级的独立研究区准备新环境。普通玩家和 M2 不需要执行。

```powershell
$lab = Join-Path (Split-Path (Get-Location) -Parent) 'FlightLab-Research'
$data = Join-Path $lab 'external-data\eon-72b04ce'
$out = Join-Path $lab 'experiments\flybrain-m1'
$venv = Join-Path $out '.venv'
py -3.12 -m venv $venv
$env:FLIGHTLAB_BRAIN_PYTHON = Join-Path $venv 'Scripts\python.exe'
& $env:FLIGHTLAB_BRAIN_PYTHON -m pip install --only-binary=:all: -r flybrain\requirements.lock
.\FlyBrain.cmd probe "$data" "$out" --preflight
.\FlyBrain.cmd probe "$data" "$out"
.\FlyBrain.cmd probe --verify "<完整探测结果目录>"
```

`--preflight` 检查输入与依赖，再用三个 50 ms 窗口验证从随机刺激切换到预生成刺激后能重置并复现随机刺激。完整探测使用 0.1 ms 内部步长，跨窗保留膜电位、不应期和突触延迟队列。每次重置恢复随机流并显式清空事件时间表。按神经元索引和内部步号排列全部脉冲，记录成双列 int32 数组。先重放同种子参考刺激，再用同一份预生成刺激比较连续和分窗运行。两种刺激的随机源不同，只在同一对照内比较。另测 500 ms 时切换刺激、静默回合和恢复。逐项结果、运行脚本和依赖快照仅保存在独立目录。

计时预热 10 窗，采样 100 窗。30 分钟预算用完时在运行边界停止并保留部分数据。只有完整结果可复核。`--verify` 重建预生成事件、检查脉冲摘要并直接比较数组，再按原始耗时重算分位数和倍率。它不会重新仿真。单回合神经计算估算取 600 倍平均窗耗时，尚需另计重置、通信和物理成本。
