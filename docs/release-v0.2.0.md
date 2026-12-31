# FlightLab v0.2.0 · Dynamic Skies 动态空域

[English](#english) · [研究环境兼容性](#research) · [飞行手册](guide.md) · [版本记录](../CHANGELOG.md)

这次试飞可以从一次复飞开始。按 **U → N → Enter**，观察本机为横穿跑道的 A 机复飞。第二架飞机正沿圆弧接近，本机还得转向。结束后按 **K** 跳到最近交会，用方向键回看，按 **P** 返回，再按 **O** 查看报告。

![55002 多机进近，约第 14 秒向右转避让](images/multi-pass.png)

### 练习路线

| 入口 | 观察重点 |
|---|---|
| **5–9** 海岸 S1–S5 | 从直航到浮标、通勤机、漂移气球和混合航路。按 Enter 开始，R 重试，N 换种子。 |
| **0** 变向侧风 | 比较 53003 的着陆和 53004 的复飞。 |
| **J** 单机横穿 | 从 54001 切换到 54002。横穿推迟 2.25 秒，本机从着陆改为复飞。 |
| **U** 多机进近 | 比较 55001 的着陆、55002 的向右避让和 55003 的向左避让。 |

![按 9 和 Enter 进入 S5，种子 52001，约第 13.75 秒的航门和交通](images/coast-s5.png)

四课与五项试飞仍可使用。**F2** 使用原生物理，**F3** 切换到可选的 Chrono，**F4** 比较同一输入下的两条轨迹。场景交通按脚本运动。练习与评分只适用于游戏。

### 安装和从 v0.1.0 升级

1. 在 Windows x64 上准备 Python 3.11+ 和 `curl.exe`。将源码包和同名 `.sha256` 文件放到一起。在 PowerShell 中比对以下两行输出的第一段十六进制值，忽略大小写。若不一致，请停止解压。
   ```powershell
   (Get-FileHash .\FlightLab-v0.2.0-source.zip -Algorithm SHA256).Hash
   Get-Content .\FlightLab-v0.2.0-source.zip.sha256
   ```
2. 解压到新的可写目录，保留旧项目和报告。不要复制旧项目的构建缓存、`.local` 配置或研究环境。要回退，重新使用原目录和对应工具。
3. 在含 `project.godot` 的目录运行 `python setup.py`，再运行 `.\run.cmd build`。首次联网安装 .NET SDK 10.0.405 与 Godot 4.8 .NET，安装脚本校验下载文件的 SHA-512。旧版引擎可保留。
4. 双击 `run.cmd` 手动试飞，或双击 `AI.cmd` 观看自动绕场。[可选 PyChrono 10](chrono.md) 单独安装。复核命令见 [README](../README.md#quick-start)。

建议使用 1280×800 或更大窗口。1024×768 下侧边航门可能被界面局部遮挡，960×540 下部分辅助文字偏小。白色交通机经过浅色跑道时可结合地图定位。

<a id="research"></a>
### 可选研究环境与复现限制

- 普通游戏不依赖 FlyBrain。另备 Python 3.12+ 可用 `.\FlyBrain.cmd coast demo --teacher native` 观看规则教师。完整 CPU 后端另需[外部输入和独立的 Python 3.12 环境](flybrain-probe.md)。源码包不含原始连接数据、运行库和训练权重。
- [研究依赖](../flybrain/requirements.lock)更新到 PyArrow 26.0.1 和 NumPy 2.2.6，涉及 [Arrow 安全公告](https://github.com/advisories/GHSA-9v8h-qqgm-4m35)。使用新的虚拟环境和新的 `FLIGHTLAB_BRAIN_HOME`，分别设置 `FLIGHTLAB_BRAIN_PYTHON` 和 `FLIGHTLAB_BRAIN_DATA`。按[构建说明](flybrain-full.md)重新 prepare，再运行 `.\FlyBrain.cmd smoke --backend full` 验证 A1。保留旧目录，勿覆盖冻结模型。
- 原 B1、B2、Coast-B0 等实验数字来自各自登记环境。旧 CPU 目录或候选可能报 `run prepare again` 或 `candidate or CPU drift`。[平飞归因](flybrain-attribution.md)的 `--graphs` 还要求原登记的 NumPy 1.26.4。CT-08 至 CT-10 依赖旧锁的登记摘要，当前锁会触发来源检查。合成测试用历史锁文本校验协议，运行时仍检查真实文件。新版 A1 通过不能证明旧模型和实验已复现。不要修改摘要或降低依赖版本来绕过校验。

<a id="english"></a>
## English

**Dynamic Skies** adds five coastal routes, four wind profiles including two reversals, a crossing aircraft and three two-aircraft encounters. The original four lessons and five trials remain available. Traffic follows scripts. The interface is in Chinese. This fictional simulator is for games and experiments only.

1. On Windows x64, use Python 3.11+ and `curl.exe`. Compare the SHA-256 of `FlightLab-v0.2.0-source.zip` with the adjacent `.zip.sha256` file before extracting. Use a fresh writable folder. Keep your old folder and reports for rollback. Leave old caches and local settings behind.
2. In the folder containing `project.godot`, run `python setup.py` and then `.\run.cmd build`. Setup downloads .NET SDK 10.0.405 and Godot 4.8 .NET and verifies both archives. Open `run.cmd` for manual flight or `AI.cmd` for a demonstration.
3. Press **U → N → Enter** for encounter 55002. Watch the go-around and the right turn to avoid the second aircraft. After the flight, press **K** for closest approach, use the arrow keys to step, **P** to return and **O** for the report. Try **9 → Enter** for the mixed coastal route, **0** for crosswind or **J** for crossing traffic.
4. **F2** runs the native model. **F3** and **F4** require [PyChrono 10](chrono.md). Compare mode applies the same controls to both models. Use a window of at least 1280×800 for legibility. Check the map when white aircraft blend into the runway.

**Optional research.** The rule-based coastal demo uses Python 3.12+ and `.\FlyBrain.cmd coast demo --teacher native`. The full backend requires separate inputs. No datasets or model weights are bundled. Use a fresh Python 3.12 environment with NumPy 2.2.6 and PyArrow 26.0.1 and rebuild A1 in a new research directory. Earlier frozen candidates, the attribution check with `--graphs` and CT-08 through CT-10 depend on their registered versions. Their published metrics are historical. Keep the original integrity checks in place.
