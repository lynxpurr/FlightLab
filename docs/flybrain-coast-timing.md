# CT-07　海岸带界面计时

2026-12-16 · [验收范围](flybrain-spec.md#coast-next) · [CT-06 原调度](flybrain-coast-godot.md#timing) · [实测](#results)

<a id="run"></a>
## 运行和复核

使用 [CT-04 登记候选](flybrain-coast-training.md#results)，将 `$d` 设为含 `candidate` 和 `evaluation` 的原实验目录。按[安装说明](../README.md)准备 Windows 图形桌面与 PyChrono。在源码根运行，保持窗口可见，避免调整窗口或操作游戏。每条命令在带界面的 Godot 中运行一个条件，完成后自动退出。保持串行，避免同时运行其他重负载任务。

```powershell
$model = Join-Path $d 'candidate'
.\FlyBrain.cmd coast timing --teacher native
.\FlyBrain.cmd coast timing "$model" native
.\FlyBrain.cmd coast timing --teacher chrono
.\FlyBrain.cmd coast timing "$model" chrono
```

每组输出一份新的 `Coast timing` 日志和五个独立的游戏目录。将四条日志路径依次赋给 `$nativeR`、`$nativeB0`、`$chronoR`、`$chronoB0`，同目录保留原游戏记录。先核对日志和逐窗时钟，再复算所有完整回合，B0 另与 CT-04 的公开 S5 比对。

```powershell
$logs = @($nativeR, $nativeB0, $chronoR, $chronoB0)
python -B tests/coast_timing.py @logs
if ($LASTEXITCODE -ne 0) { throw 'Invalid timing matrix' }
foreach ($file in $logs) {
    $data = Get-Content -Raw -Encoding UTF8 -LiteralPath $file | ConvertFrom-Json
    foreach ($row in $data.Rows) {
        if ($row.Role -eq 'Takeover') { continue }
        $run = Join-Path (Split-Path -Parent $file) $row.Folder
        if ($row.Policy -eq 'R') {
            .\FlyBrain.cmd coast verify-game "$run"
        } else {
            .\FlyBrain.cmd coast verify-game "$run" "$model" --against "$d\evaluation"
        }
        if ($LASTEXITCODE -ne 0) { throw $row.Folder }
    }
}
```

<a id="after-commit"></a>
## 第六步提交后派发

`coast demo`、`smoke`、`game-check`、`timing`、`capture` 可在明确指定引擎后追加 `--after-commit`。不加时仍用原调度。首窗等首次正常轮询，随后每当第六步完成判分、日志和游戏快照，[游戏线程](../game/CoastBrain.cs)就用当前已提交状态派发下一窗。新动作最早从下一物理回调生效。等待期间不沿用上一窗的操纵。终止、暂停、回看或已移交驾驶时不发新请求。

```powershell
foreach ($engine in 'native','chrono') {
    .\FlyBrain.cmd coast smoke --teacher $engine --after-commit
    .\FlyBrain.cmd coast smoke "$model" $engine --after-commit
    .\FlyBrain.cmd coast game-check "$model" $engine --after-commit
}
```

两份 `Coast game set` 索引分别按 [CT-06 的命令](flybrain-coast-godot.md)加 `--against` 复算。新调度在索引和每个回合摘要中写入 `AfterCommit=true`。复算拒绝混用两种调度，原摘要没有该字段。计时另按上方四条 `coast timing` 命令追加同一开关，单独保存四份日志。将其路径依次赋给 `$newNativeR`、`$newNativeB0`、`$newChronoR`、`$newChronoB0`。

```powershell
$changed = @($newNativeR, $newNativeB0, $newChronoR, $newChronoB0)
python -B tests/coast_timing.py @changed --baseline @logs
```

两组日志分别使用 `CT-07/baseline-v1` 和 `CT-07/after-commit-v1`。核验器逐回调检查在途状态及派发时刻。新调度只允许首窗单独派发，后续派发必须在提交第六步的回调内，末步终止时不得派发。若接管取消在途请求，保留其派发时间，不能计作一次应用。比较时要求渲染配置与计时频率相同，按引擎和驾驶逐项核对状态、世界、得分及统一会话号后的请求回复。用 `$changed` 替换上面逐场复算循环中的 `$logs` 再核对所有完整回合。

## 计时边界

- [场景计时](../game/CoastTiming.cs)固定 S5、52001，使用真实的物理与渲染回调，常速、无音频。每组第 0 回合预热，1～3 计时，第 4 回合单独测接管。各回合重建驾驶进程，组内共用游戏进程。计时回合要求连续飞行，暂停、回看、变速、故障或超时使该组无效。中断记录保留，不补场或并入分位数。
- 从开始建立场景到握手及预览绘制完成计为回合启动，不含命令构建与 Godot 进程初始化。有效时间从解除预览暂停前开始，至末次提交完成快照为止，包含等待。其后到主线程确认关闭任务结束另计。倍率为总提交步数 ÷ 120 ÷ 总有效墙钟秒数。
- [逐窗时钟](../core/CoastStepClock.cs)用 `Stopwatch` 记录观测构造后派发前、驾驶线程返回合法动作后、物理线程取出并即将用于第 `Tick + 1` 步的时刻。可用到应用含任务返回及等待物理回调。单次轮询耗时包围 [PollCoastPilot](../game/CoastBrain.cs) 内的驾驶轮询与快照。帧间隔取有效飞行中相邻 `_Process` 回调的墙钟差，不跨回合。
- [独立核验](../tests/coast_timing.py)检查四组设置和时间互不重叠、会话唯一、游戏摘要及三份原始日志哈希，核对每次通信所处的决策窗。从回调前后步数及在途状态重建派发、等待和提交，拒绝跳步、多提交、重复派发或应用错窗。每窗 6 步，终止可截短。各组只合并 3 个计时回合，分位数取升序第 `ceil(p × N)` 个样本。
- [逐步复算](../tests/CoastGameReplay.cs)检查原始观测、指令、状态、世界与评分。另对 B0 核对 CT-04 的协议往返，包括神经回复，统一会话号并排除实测耗时。该步骤不启动新网络。

<a id="results"></a>
## 2026-12-16 原调度实测

**四组有效倍率为 0.83273×～0.83384×。** 本机 Windows、Godot 4.8 stable、AMD Radeon 780M、OpenGL 3、1280 × 800、垂直同步开启、4× MSAA。物理回调 120 Hz，每帧最多 16 次，未设额外帧率上限。计时代码见 `b67d392`。表中 R 为规则教师。各行合计 3 个计时回合，最后一列另取一个接管探针。

| 条件 | 提交步数 | 有效秒数 | 倍率 | 派发回调 | 等待回调 | 接管确认（毫秒） |
|---|---:|---:|---:|---:|---:|---:|
| Native R | 12,363 | 123.555 | 0.83384× | 2,061 | 454 | 10.47 |
| Native Coast-B0 | 12,366 | 123.646 | 0.83343× | 2,061 | 458 | 11.04 |
| Chrono R | 12,363 | 123.569 | 0.83375× | 2,061 | 455 | 10.47 |
| Chrono Coast-B0 | 12,366 | 123.750 | 0.83273× | 2,061 | 472 | 11.24 |

每个完整回合 687 窗，教师在末窗第 5 步终止，共 4,121 步。B0 共 4,122 步。共 4 个预热和 12 个计时回合，全部完成并通过逐步复算。8 个 B0 回合与 CT-04 的状态、世界、得分和神经通信逐例一致。没有暂停、回看、超时或中断。4 次接管均通过游戏输入处理器注入 F，计至界面显示手动状态并完成绘制，不含键盘与显示器时延。四次都在第 12 步接管。Chrono 教师当时另有一个在途请求，接管后没有应用。其余三次没有挂起请求。

**怎样解释等待。** 8,244 个计时窗分别占用一次只派发的物理回调。另有 1,839 次等待回调，其中 1,828 次在派发后不到 1 毫秒内发生。这 4 组在下一次渲染回调前发生的等待分别为 454、455、455、464 次。物理回调有时紧接着发生，不能给每次等待都加上 1/120 秒。按上表顺序，派发到动作可用超过 1/120 秒的窗数分别为 0、15、2、40。教师比 B0 更早得到动作，但两者从派发到应用的中位数都接近 10 毫秒。

**下一步。** 本轮保留原调度。实测支持单独试验第六步提交后立即派发，并继续保留单个在途请求和暂停、回看限制。是否改善须重新测量并逐例复核 40 个公开回合。这里没有测量优化效果或长期耐久，也没有估算各因素的独立因果贡献。

### 时长分布

单位为毫秒。Chrono B0 保留了一个 106.8 毫秒的最大帧间隔，没有删去尾部样本。

| 条件 | 指标 | 样本数 | P50 | P95 | P99 | 最大 |
|---|---|---:|---:|---:|---:|---:|
| Native R | 帧间隔 | 12,354 | 9.982 | 10.715 | 11.153 | 21.531 |
| Native R | 轮询耗时 | 14,878 | 0.093 | 0.153 | 0.180 | 11.406 |
| Native R | 派发到可用 | 2,061 | 0.327 | 0.446 | 0.513 | 4.596 |
| Native R | 可用到应用 | 2,061 | 9.640 | 10.394 | 10.787 | 11.888 |
| Native R | 派发到应用 | 2,061 | 9.985 | 10.741 | 11.136 | 12.231 |
| Native Coast-B0 | 帧间隔 | 12,364 | 9.981 | 10.742 | 11.182 | 18.839 |
| Native Coast-B0 | 轮询耗时 | 14,885 | 0.093 | 0.154 | 0.183 | 8.750 |
| Native Coast-B0 | 派发到可用 | 2,061 | 4.980 | 6.297 | 7.993 | 14.841 |
| Native Coast-B0 | 可用到应用 | 2,061 | 5.371 | 9.291 | 9.668 | 10.646 |
| Native Coast-B0 | 派发到应用 | 2,061 | 9.969 | 10.762 | 11.181 | 20.455 |
| Chrono R | 帧间隔 | 12,356 | 9.988 | 10.793 | 11.294 | 20.585 |
| Chrono R | 轮询耗时 | 14,879 | 0.292 | 0.372 | 0.422 | 10.799 |
| Chrono R | 派发到可用 | 2,061 | 0.319 | 0.436 | 0.512 | 9.477 |
| Chrono R | 可用到应用 | 2,061 | 9.616 | 10.383 | 10.907 | 13.459 |
| Chrono R | 派发到应用 | 2,061 | 9.949 | 10.708 | 11.288 | 15.288 |
| Chrono Coast-B0 | 帧间隔 | 12,343 | 9.993 | 10.762 | 11.258 | 106.796 |
| Chrono Coast-B0 | 轮询耗时 | 14,899 | 0.287 | 0.380 | 0.429 | 15.920 |
| Chrono Coast-B0 | 派发到可用 | 2,061 | 5.048 | 7.168 | 9.399 | 15.935 |
| Chrono Coast-B0 | 可用到应用 | 2,061 | 5.194 | 9.303 | 9.929 | 22.043 |
| Chrono Coast-B0 | 派发到应用 | 2,061 | 9.994 | 10.746 | 11.572 | 23.385 |

### 启动与回收

预热回合的有效时间为 41.185～41.252 秒。12 个计时回合各自启动 0.225～1.456 秒，关闭 0.019～0.060 秒。每次确认驾驶进程退出后，待清理队列均为 0。计时回合的游戏进程工作集在开始时为 366.6～420.7 MiB，关闭后为 369.7～420.3 MiB。记录还包含握手后直接子进程的工作集，未统计完整进程树、显存或运行峰值。不能凭这些短回合判断内存泄漏。

| 条件 | 计时日志 SHA-256 |
|---|---|
| Native R | `D587CC228354DBF9999EF2D11B2B395421DEABBC4EA62C0222EF27C8E57EA753` |
| Native Coast-B0 | `9373AA8044195452B083D30F6B7C4ED3323C9F1B322D19D286AFB6482C2EAFB4` |
| Chrono R | `5597E14B41BD4E5EAE967CE4BD14A1E40B126970C39B762F1E4A94CDE98B2E77` |
| Chrono Coast-B0 | `4C63570E3BF8D33E36E5761C5EF550C1C61E8A0731FD4140DBF9A119CFEF96BA` |
