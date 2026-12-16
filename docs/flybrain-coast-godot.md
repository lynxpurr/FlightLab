# CT-06　Godot 海岸驾驶、接管与复算

2026-12-14 · [FLY-002](flybrain-spec.md#coast-plan) · [CT-04 模型](flybrain-coast-training.md#results) · [CT-05 对照](flybrain-coast-controls.md#results)

[CT-06](https://github.com/lynxpurr/FlightLab/pull/6) 已合入 `develop`。准备环境前先核对[分支与发布范围](../ROADMAP.md#integration)。

## 试飞

普通游戏中的海岸练习仍由玩家驾驶。研究入口从混合航路 S5 的预览开始。航门、通勤机、气球和净距与普通练习共用同一场景。[规则教师](flybrain-coast.md)使用普通 Python 3.12 或更高版本，无需连接数据。下列两条命令分别启动带界面试飞和无窗口检查。

```powershell
.\FlyBrain.cmd coast demo --teacher native
.\FlyBrain.cmd coast smoke --teacher native
```

神经驾驶需要 [CT-04 环境及候选](flybrain-coast-training.md)。在同一 PowerShell 窗口沿用训练时的 `$d`。重新打开窗口时，先将 `$d` 设为已有实验目录，确认 `candidate` 子目录含 `model.json` 和 `frozen.sha256`。使用 Chrono 时另需配置 PyChrono。仓库不分发数据或权重。

```powershell
$model = Join-Path $d "candidate"
.\FlyBrain.cmd coast demo "$model" native
.\FlyBrain.cmd coast demo "$model" chrono
.\FlyBrain.cmd coast capture "$model" native
```

- **Enter** 开始，**Esc** 暂停或继续。启动时校验计划、候选、源码与 v2 握手。复现候选与首轮登记模型在面板上分开标识。加载失败不会切换成规则教师。
- **5～9** 选择 S1～S5，**N** 换变体，**R** 重置同一布局。每次均分配新会话。左上显示驾驶者、偏航指令与物理步，右侧显示门序、交通和净距。**Tab** 查看帮助。
- **F** 接管，飞行中按操纵键也可接管。外部驾驶期间锁定 F2～F4 和 F6。**1～4** 返回普通教学。接管后旧会话结束，手动续飞不计入模型成绩。
- **P** 回看最近 10 秒，再按一次恢复原暂停状态。**← / →** 逐帧，配合 **Shift** 跳秒。**Enter** 从选中帧手动接管，舍弃后续历史。回看期间不重新推演模型，不能从历史帧恢复脉冲网络内部状态。
- capture 使用图形窗口，在 S5 第 1800 步把游戏画面写入 captures 目录后停止。该次试飞标为 Capture，不计入完整回合。

## 时钟与退出

[游戏入口](../game/CoastBrain.cs)与命令行共用[会话](../core/CoastSession.cs)、[通信进程](../core/CoastWorker.cs)、[模型核验](../core/CoastModel.cs)和[世界记录](../core/CoastTrace.cs)。一次只发出一个请求，外部进程读取 38 维当前观测。每个回复驱动 6 个 120 Hz 物理步。界面不等待读取结果，暂停和回放不提交物理步或发出下一窗请求，已发出的结果最多保留一条。

[接管和退出](../core/CoastGameRun.cs)先使会话失效，后回收工作进程并写完日志。键盘接管优先于已到达的动作。回放分支同时恢复飞机、求解器状态和逐帧复制的场景。决策故障回到最后提交帧，需按 F 手动接管或 R 重试。界面显示同步状态，实际播放速度取决于本机和模型耗时。

## 验证与复算

在仓库根目录运行[规则教师回归脚本](../tests/coast-teacher.ps1)，即可复现 [Windows 工作流](../.github/workflows/windows.yml)中的检查，无需私有模型。

```powershell
pwsh -NoProfile -File .\tests\coast-teacher.ps1
```

脚本先运行 `coast smoke --teacher native`，再加上 [`--after-commit`](flybrain-coast-timing.md#after-commit) 复测。只检查本次输出列出的新目录，并逐个核对调度标记。每种调度必须恰好有一个 `End` 为 `Complete` 的回合，且由规则教师在 Native 通过 S5。脚本核对 `Coast completed` 标记后，对该目录运行 `coast verify-game`。两次完整飞行的种子、步数、决策窗数、状态与世界摘要及得分必须一致。如果输出指向历史目录、目录重复、只有中断记录或任一命令返回非零退出码，检查就会失败。

使用神经候选时，按引擎分别执行交互检查和整组试飞。

```powershell
.\FlyBrain.cmd coast smoke "$model" native
.\FlyBrain.cmd coast smoke "$model" chrono
.\FlyBrain.cmd coast game-check "$model" native
.\FlyBrain.cmd coast game-check "$model" chrono
```

每条命令单独检查退出码。smoke 运行 S5 与接管反例。game-check 使用同一 Godot 物理回调，在无窗口模式下依次飞完当前引擎的 5 类 × 4 个公开变体。每回合在 reports/flybrain 下建立独立目录，记录 state.csv、world.jsonl、wire.jsonl、summary.json。完成整组后才生成索引，记录目录名及摘要。新会话号、时间和延迟会改变文件摘要。

从 `Coast game records` 输出中选取 `summary.json` 里 `End` 为 `Complete` 的目录，赋给 `$run`。将 game-check 输出的 `Coast game set` 索引文件路径赋给 `$set`。第一条命令用于规则教师，第二条用于单次神经驾驶。后两条用于神经驾驶整组复算，最后一条另需首轮 CT-04 评测目录。

```powershell
.\FlyBrain.cmd coast verify-game "$run"
.\FlyBrain.cmd coast verify-game "$run" "$model"
.\FlyBrain.cmd coast verify-game-set "$set" "$model"
.\FlyBrain.cmd coast verify-game-set "$set" "$model" --against "$d\evaluation"
```

[复算器](../tests/CoastGameReplay.cs)检查每个状态、实体、观测、指令和得分，不启动解算器或脑模型。最后一个选项还要求首轮 CT-04 的原始评测，逐例核对状态和世界文件、得分、协议请求和回复。通信比较仅统一会话号、忽略实测耗时，保留神经脉冲摘要。普通复现可省略此选项。命令成功表示证据通过检查，驾驶成绩另看输出。接管、回放分支、重置、退出、截帧或故障均不能冒充一次完整试飞。

<a id="results"></a>

## 本机结果

从 [PR #5](https://github.com/lynxpurr/FlightLab/pull/5) 合并后的 `247bb87` 开始，使用首轮冻结 Coast-B0。每个引擎 20 个公开回合覆盖 S1～S5，每类 4/4。以下只计完整回合，交互反例单列。

| 引擎 | 通过 | 接触 | 物理步 | 决策窗 | 与 CT-04 完整一致 |
|---|---:|---:|---:|---:|---:|
| Native | 20/20 | 0 | 82,340 | 13,728 | 20/20 |
| Chrono | 20/20 | 0 | 82,330 | 13,728 | 20/20 |

- **交互。** [无窗口检查](../game/CoastSmoke.cs)分别在两个引擎用真实候选通过 26 项。S5 种子 52001 均为 4,122 步、687 窗，经 A、L、C。覆盖预览、暂停待取回复、恢复后只执行一次、禁止热切换、回看时钟与节点同步、非零偏航回复迟到、回放分支、切换布局、进程退出和返回教学。另用 Native 规则教师检查。超时反例在回复后注入异常，未测量真实系统卡顿时间。
- **异常证据。** 缺模型、6 份中断记录、缺世界文件、改写世界文件、改写后重算本地摘要、整组缺项、重复回合和索引摘要不符，共 13 个反例全部被拒。
- **兼容性。** Native 405 项、Chrono 603 项、Python 41 项、平飞 v1 模拟通信及接管、常规 Godot 操作与 F6 五项通过。复核平飞 144 回合、海岸 Z/R 80 回合、CT-04 的 120 回合及 CT-05 的 560 回合。
- **边界。** 这是公开布局上的接入回归，不能增加独立留出的样本量。没有重新训练模型，也未评定海岸带界面实时性能或拓扑贡献。平飞 E3、E4 结论保持各自范围。

| 首轮索引 | SHA-256 |
|---|---|
| Native | b2c6f683b8e67c40c0c1f463adf67f0963c7333e99230e66e5358796f45d7aae |
| Chrono | d68ecde9b445cf6ea5746de2d7eb60fa5efaf78539b28aa597cdbeafd34f74fa |

<a id="timing"></a>

## 计时复核与 CT-07 原调度

[CT-07 带界面计时](flybrain-coast-timing.md)比较下述原调度与第六步提交后派发。下面的通信数据来自先前无窗口回归，两次采样分开解释。

**回调预算推算。** 在[项目设定](../project.godot)的 120 Hz 下，假定每墙钟秒稳定收到 120 次物理回调，常速运行且无暂停、回放或额外等待。[场景回调](../game/Field.cs)每次进入一次 [PollCoastPilot](../game/CoastBrain.cs)，常速最多调用一次 [TryStep](../core/CoastSession.cs)。每到 6 步的边界，首次调用只发出请求就返回，下一次调用才可能取到动作。完整一窗至少占 7 次回调，理想稳态倍率上限为 **6/7 ≈ 0.857×**。以 S5、52001 为例，4,122 步加 687 次发请求共需至少 4,809 次回调，相当于用约 40.075 秒的回调预算推进 34.35 仿真秒。这个推算不含启动和退出。

**归档中的通信耗时。** 先复核上表两份索引及各回合的 `WireHash`。逐引擎合并 20 份 `wire.jsonl`，仅取 `Request` 解码后 `type` 为 `step` 的 `ElapsedMs`，排除握手、重置和关闭。升序排列后取第 `ceil(p × N)` 项。最后一列按未舍入的单次物理回调间隔计数。

| 无窗口批次 | 窗数 | P50（ms） | P95（ms） | P99（ms） | 最大（ms） | 超过 1000/120 ms 的窗数 |
|---|---:|---:|---:|---:|---:|---:|
| Native | 13,728 | 3.7298 | 8.3030 | 9.5535 | 12.7804 | 657 |
| Chrono | 13,728 | 3.6780 | 8.7044 | 10.1739 | 16.7594 | 916 |

[通信计时](../core/CoastWorker.cs)从请求编码前到读完并解码回复，未覆盖任务排队、日志写入、回复校验、物理推进和渲染。[无窗口检查](../game/CoastSmoke.cs)关闭自动物理回调，按测试循环手动推进。两批运行时间有重叠，表中数字只描述这两次通信采样。不能据此推算实际漏窗数、比较求解器快慢或认定带界面实时性达标。

**本地功能分支的可选调度。** [同机短测](flybrain-coast-timing.md#comparison)覆盖两个引擎的 S5，长期耐久仍待验证。[`--after-commit`](flybrain-coast-timing.md#after-commit) 保留首窗单独派发。在第六步完成判分、日志和快照后，用该步的观测发下一窗请求。结束、暂停、回看及失效会话禁止派发。保留单个在途请求、每步一次判分和原来的动作生效步号。上文的 6/7 上限只适用于原调度。
