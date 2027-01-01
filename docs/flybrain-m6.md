# M6　B1 独立接入与回滚

> **v0.2.0 兼容性**　新环境使用 NumPy 2.2.6 和 PyArrow 26.0.1。下文的原实验记录、模型与登记摘要保留历史版本。新构建请使用独立目录，先阅读[升级与复现限制](release-v0.2.0.md#research)。

2026-12-14 · Windows 11 x64（26300）· [FLY-001 §9.3](flybrain-spec.md#delivery)

**结论**　从 [develop 集成提交 31559a6](https://github.com/lynxpurr/FlightLab/commit/31559a684483ce4625764c178d6cb355063ba236) 导出源码，在没有脑模型配置时启动并验证游戏。接入独立环境和 B1 副本，覆盖两种加载失败、正常闭环和手动接管。退出后再次以无配置环境启动。27 条命令中 25 条返回 0，两个预期失败均在第 0 步返回 1。四次检查均未找到该副本遗留的 Python 或 Godot 进程。

## 交付内容与范围

- [源码与普通游戏安装](../README.md)、[本地工具引导](../setup.py)、[检查程序](../tests/Program.cs)和[平飞配置](flybrain-level-v1.json)随源码交付。此次 Git 归档的 SHA-256 为 `13b3ee232994767267d1813becb2be941b22a3de3be7912b153061087c67e9b6`。复核其他机器生成的归档时先确认 Git 提交和套件字节，归档元数据可能不同。
- 可选模型依次参见[数据来源、校验与使用边界](flybrain-probe.md)、[依赖锁](../flybrain/requirements.lock)、[独立 CPU 构建与复算](flybrain-full.md)、[B1 训练及模型卡](flybrain-b1.md)和[双引擎性能及已知限制](flybrain-study.md#evidence)。本次 B1 的 model.json SHA-256 为 `8f135883c4e0e2c24aed8d20aabd1154e6db040efa65eccfe563f9b072718b2e`。
- 本机已有 .NET SDK 10.0.405 和 Godot 4.8 Mono。测试将两个工具目录复制到独立的 LOCALAPPDATA，运行 setup.py 确认两项已安装，使用独立的 NuGet 包目录重新构建。普通 Python 为 3.14.0，模型环境为单独安装的 Python 3.12.10 和锁定的 13 个包。使用已安装的 PyChrono 10 和现有的只读研究输入、稀疏 CPU 构建。
- 回滚通过进程隔离配置完成。未卸载共享依赖，未在空白 Windows 上联网重装全部工具，未验证其他平台或 B2。本记录不包含发行审批。上游代码、图数据、缓存、衍生权重及完整日志各自留在本机，分发条件未核清的材料不随源码发布。

## 如何复核

在包含[检查脚本](../tests/m6_rollback.py)的 Git 工作副本中运行。使用 PowerShell 7、Git、Python 3.12 和 3.14、uv，以及上述已安装工具和可运行的 B1。原有四项设置可通过项目的 `.local/brain-{python,data,home,b1}.txt` 或相应的 FLIGHTLAB_BRAIN_* 环境变量提供。目标目录选在工作副本以外，保留日志和模型副本所需的私有空间。

```powershell
$dest = Join-Path $env:USERPROFILE ("FlightLab-M6-" + [guid]::NewGuid().ToString("N"))
$brain = (Get-Content .local/brain-python.txt -Raw).Trim()
uv venv --no-python-downloads --python $brain "$dest\.venv"
uv pip install --no-python-downloads --no-deps --only-binary :all: --link-mode copy --python "$dest\.venv\Scripts\python.exe" -r flybrain/requirements.lock
python -I -B tests/m6_rollback.py --dest $dest --revision 31559a684483ce4625764c178d6cb355063ba236
Get-Content "$dest\receipt.json" -Raw | ConvertFrom-Json | Select-Object commit, passed, processes
```

本次安装使用本机 uv 缓存，可在两条 uv 命令中增加 `--offline`。如果只使用环境变量，示例中的 $brain 取自 $env:FLIGHTLAB_BRAIN_PYTHON。脚本从指定提交导出归档，子进程按阶段接收配置，原项目的设置文件不进入副本。命令、对应日志名、退出码、进程数和前后摘要见工作目录下的 receipt.json。日志可能含绝对路径。

## 实测记录

两轮普通检查均在无脑配置下运行。序号对应本机从 00 开始的日志编号。以下命令以 run.cmd 为入口。

| 接入前 / 退出后 | 参数 | 两轮结果 | 退出码 |
|---|---|---|---|
| 02 / 17 | check | 各 379 项通过 | 0 |
| 03 / 18 | smoke | 手动接管、规则驾驶、F6 与回放通过 | 0 |
| 04 / 19 | trials | Native 各 5/5 | 0 |
| 05 / 20 | level native | 各 72 回合 | 0 |
| 06 / 21 | level-replay 加上一批路径 | 各复算 72 回合 | 0 |
| 07 / 22 | check-chrono | 各 577 项通过 | 0 |
| 08 / 23 | smoke-compare | 双解算、接管与 F6 通过 | 0 |
| 09 / 24 | trials compare | 各 5/5 | 0 |
| 10 / 25 | level both | 各 144 回合 | 0 |
| 11 / 26 | level-replay 加上一批路径 | 各复算 144 回合 | 0 |

每批每引擎的正式平飞均为 Z 0/32、R 32/32，配平诊断两组各 4/4。00、01 分别检查工具副本和锁文件，均返回 0。两轮之间通过 FlyBrain.cmd 运行以下检查。

| 序号 | 参数与条件 | 实测 | 退出码 |
|---|---|---|---|
| 12 | check --backend mock --chrono | 4 个 v1 会话复算通过，故障注入和回收通过 | 0 |
| 13 | smoke | 模拟后端的暂停、接管和故障恢复通过 | 0 |
| 14 | smoke --backend b1，未提供候选 | 请求设置 FLIGHTLAB_BRAIN_B1 | 1 |
| 15 | 同上，只向副本的 weights.json 追加空格 | 拒绝权重摘要不匹配 | 1 |
| 16 | 同上，使用完整的四文件副本 | 真实 CPU 响应、重开混合扰动、四轴控制、暂停持有回复、回放冻结和手动分支丢弃待处理动作均通过 | 0 |

检查进程的时点为首次普通检查后、两次拒绝后、B1 接管退出后和最后一次普通检查后。以相对路径和内容逐文件计算 SHA-256，排除 Python 字节码缓存。普通 Python 4,817 个文件、PyChrono 11,281 个、.NET SDK 5,578 个、Godot 82 个、原研究环境 4,378 个、原候选 33 个、原本地设置 9 个，合计 26,178 个文件，七组摘要前后一致。
