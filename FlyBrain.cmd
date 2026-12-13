@echo off
setlocal
cd /d "%~dp0"
if /i "%~1"=="probe" goto probe
set "TOOLS=%LOCALAPPDATA%\FlightLab\tools"
set "DOTNET_ROOT=%TOOLS%\sdk-10.0.405"
set "PATH=%DOTNET_ROOT%;%PATH%"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_CLI_HOME=%TOOLS%"
set "NUGET_PACKAGES=%TOOLS%\packages"
if not exist "%DOTNET_ROOT%\dotnet.exe" (
    echo Missing FlightLab .NET SDK. See README.md.
    exit /b 2
)
if /i "%~1"=="demo" goto game
if /i "%~1"=="smoke" goto game
dotnet run --project tests/Checks.csproj -- flybrain %*
exit /b %errorlevel%
:probe
if not defined FLIGHTLAB_BRAIN_PYTHON (
    echo Set FLIGHTLAB_BRAIN_PYTHON to the separate research Python. See docs\flybrain-probe.md.
    exit /b 2
)
set "OPENBLAS_NUM_THREADS=1"
if /i "%~2"=="--verify" (
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\probe.py --verify "%~3\."
) else (
    if "%~2"=="" exit /b 2
    if "%~3"=="" exit /b 2
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\probe.py "%~2\." "%~3\." %4
)
exit /b %errorlevel%
:game
set "MONO=Godot_v4.8-stable_mono_win64"
set "ENGINE=%TOOLS%\engine-4.8\%MONO%"
dotnet build FlightLab.csproj --verbosity quiet || exit /b 3
if /i "%~1"=="smoke" (
    "%ENGINE%\%MONO%_console.exe" --headless --path . -- --mock-smoke
) else (
    "%ENGINE%\%MONO%.exe" --path . -- --mock
)
exit /b %errorlevel%
