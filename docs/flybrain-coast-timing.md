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

## 计时边界

- [场景计时](../game/CoastTiming.cs)固定 S5、52001，使用真实的物理与渲染回调，常速、无音频。每组第 0 回合预热，1～3 计时，第 4 回合单独测接管。各回合重建驾驶进程，组内共用游戏进程。计时回合要求连续飞行，暂停、回看、变速、故障或超时使该组无效。中断记录保留，不补场或并入分位数。
- 从开始建立场景到握手及预览绘制完成计为回合启动，不含命令构建与 Godot 进程初始化。有效时间从解除预览暂停前开始，至末次提交完成快照为止，包含等待。其后到主线程确认关闭任务结束另计。倍率为总提交步数 ÷ 120 ÷ 总有效墙钟秒数。
- [逐窗时钟](../core/CoastStepClock.cs)用 `Stopwatch` 记录观测构造后派发前、驾驶线程返回合法动作后、物理线程取出并即将用于第 `Tick + 1` 步的时刻。可用到应用含任务返回及等待物理回调。单次轮询耗时包围 [PollCoastPilot](../game/CoastBrain.cs) 内的驾驶轮询与快照。帧间隔取有效飞行中相邻 `_Process` 回调的墙钟差，不跨回合。
- [独立核验](../tests/coast_timing.py)检查四组设置和时间互不重叠、会话唯一、游戏摘要及三份原始日志哈希，核对每次通信所处的决策窗。从回调前后步数及在途状态重建派发、等待和提交，拒绝跳步、多提交、重复派发或应用错窗。每窗 6 步，终止可截短。各组只合并 3 个计时回合，分位数取升序第 `ceil(p × N)` 个样本。
- [逐步复算](../tests/CoastGameReplay.cs)检查原始观测、指令、状态、世界与评分。另对 B0 核对 CT-04 的协议往返，包括神经回复，统一会话号并排除实测耗时。该步骤不启动新网络。
