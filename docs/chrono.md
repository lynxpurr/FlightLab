# 可选的 PyChrono 环境

原生 F2 和原生试飞独立运行。F3、F4 与独立窗口使用同一份 PyChrono 10 环境。运行前先完成[原生安装](../README.md)。

## Windows x64 安装

从 [micromamba 官方安装说明](https://mamba.readthedocs.io/en/latest/installation/micromamba-installation.html)准备命令行工具。以下示例使用 micromamba 2.10.0。请确认 PowerShell 能调用 `micromamba`，从项目根目录运行。环境只在目标目录不存在时创建，已有其他用途的环境请先检查兼容性。

```powershell
$prefix = Join-Path $env:LOCALAPPDATA 'ProjectChrono\pychrono-10'
if (-not (Test-Path -LiteralPath $prefix)) {
    micromamba create --no-rc -y -p $prefix -f .\chrono_scene\win-64.lock
    if ($LASTEXITCODE -ne 0) { throw 'PyChrono installation failed.' }
}
.\ChronoFlight.cmd --check
```

[环境清单](../chrono_scene/win-64.lock)记录 Windows x64 的官方软件源 URL 和 SHA-256，含 Python 3.12、PyChrono 10 和 Irrlicht。压缩包合计约 1.9 GB，需另外预留解压及缓存空间。包列表包含上游构建所需的 CUDA 运行库。游戏不会启动训练任务。依赖需要从各自源站取得，请先核对其许可和适用条件。

## 验证与排错

- 独立检查分别跑 120、240、480 Hz，成功时各行显示 `PASS`，报告输出到 `reports/chrono-…/`。接着可按 [README](../README.md) 检查 Godot 和 Chrono 的集成。
- 独立图形窗口还需要 PowerShell 7 的 `pwsh.exe` 和 Windows 字体。第一次打开 [ChronoFlight.cmd](../ChronoFlight.cmd) 会从 [lettering.ps1](../chrono_scene/lettering.ps1) 在本机生成仪表图。无窗口检查和 F3、F4 不依赖这张图。修改文字后可在项目根目录执行 `pwsh -NoProfile -File .\chrono_scene\lettering.ps1` 重建。
- 若缺少 `python.exe` 或 `bridge.py`，核对目标目录和源文件。若导入失败，检查是否用了错误的 Python 环境、安装是否中断。不要把其他环境的 DLL 复制到游戏目录。
- 引擎中断时暂停，按 F3 重试或按 F2 回到原生，再按 Esc 继续。独立窗口在部分电脑上会切换到 OpenGL。场景操作见[飞行手册](guide.md)。
