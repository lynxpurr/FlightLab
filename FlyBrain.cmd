@echo off
setlocal
cd /d "%~dp0"
if not defined FLIGHTLAB_BRAIN_PYTHON if exist ".local\brain-python.txt" set /p "FLIGHTLAB_BRAIN_PYTHON="<".local\brain-python.txt"
if not defined FLIGHTLAB_BRAIN_DATA if exist ".local\brain-data.txt" set /p "FLIGHTLAB_BRAIN_DATA="<".local\brain-data.txt"
if not defined FLIGHTLAB_BRAIN_HOME if exist ".local\brain-home.txt" set /p "FLIGHTLAB_BRAIN_HOME="<".local\brain-home.txt"
if not defined FLIGHTLAB_BRAIN_B1 if exist ".local\brain-b1.txt" set /p "FLIGHTLAB_BRAIN_B1="<".local\brain-b1.txt"
if /i "%~1"=="report" (
    if /i not "%~2"=="--free" goto rejected
    if "%~3"=="" goto rejected
    if not defined FLIGHTLAB_BRAIN_PYTHON goto rejected
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\free_report.py "%~3\."
    goto done
)
if /i "%~1"=="coast" if /i "%~2"=="graphs" (
    if not defined FLIGHTLAB_BRAIN_PYTHON goto rejected
    if "%~3"=="" goto rejected
    if "%~4"=="" goto rejected
    if not "%~6"=="" goto rejected
    if not "%~5"=="" if not "%~5"=="--verify" goto rejected
    set "OPENBLAS_NUM_THREADS=1"
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\coast_graphs.py "%~3\." "%~4\." %5
    goto done
)
if /i "%~1"=="prepare" goto probe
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
    goto rejected
)
if /i "%~1"=="endurance" goto game
if /i "%~1"=="free" goto game
if /i "%~1"=="capture" goto game
if /i "%~1"=="demo" goto game
if /i "%~1"=="smoke" goto game
if /i "%~1"=="avoid" if /i "%~2"=="demo" goto af02game
if /i "%~1"=="avoid" if /i "%~2"=="smoke" goto af02game
if /i "%~1"=="avoid" if /i "%~2"=="capture" goto af02game
if /i "%~1"=="twin" if /i "%~2"=="demo" goto twingame
if /i "%~1"=="twin" if /i "%~2"=="free" goto twingame
if /i "%~1"=="twin" if /i "%~2"=="smoke" goto twingame
if /i "%~1"=="twin" if /i "%~2"=="capture" goto twingame
if /i "%~1"=="coast" if /i "%~2"=="demo" goto coastgame
if /i "%~1"=="coast" if /i "%~2"=="smoke" goto coastgame
if /i "%~1"=="coast" if /i "%~2"=="game-check" goto coastgame
if /i "%~1"=="coast" if /i "%~2"=="timing" goto coastgame
if /i "%~1"=="coast" if /i "%~2"=="capture" goto coastgame
dotnet run --project tests/Checks.csproj -- flybrain %*
exit /b %errorlevel%
:twingame
set "TWIN_LENGTH="
if /i "%~2"=="free" set "TWIN_LENGTH=--twin-free"
if /i "%~3"=="--free" (
    if /i "%~2"=="demo" goto rejected
    if /i "%~2"=="free" goto rejected
    set "TWIN_LENGTH=--twin-free"
    shift /3
)
:af02game
if not "%~4"=="" exit /b 2
if not defined FLIGHTLAB_BRAIN_AF02 if exist ".local\brain-af02.txt" set /p "FLIGHTLAB_BRAIN_AF02="<".local\brain-af02.txt"
if not "%~3"=="" set "FLIGHTLAB_BRAIN_AF02=%~f3"
if /i "%~3"=="--teacher" (
    set "FLIGHTLAB_BRAIN_AF02=--teacher"
    goto buildgame
)
if not defined FLIGHTLAB_BRAIN_PYTHON goto missingaf02
if not defined FLIGHTLAB_BRAIN_AF02 goto missingaf02
if not exist "%FLIGHTLAB_BRAIN_AF02%\candidate.json" goto missingaf02
if not exist "%FLIGHTLAB_BRAIN_AF02%\plan.json" goto missingaf02
goto buildgame
:missingaf02
echo Missing AF-02 model or Python. See docs\guide.md or run FlyBrain.cmd %~1 demo --teacher.
exit /b 2
:coastgame
if "%~3"=="" exit /b 2
if not "%~6"=="" exit /b 2
set "COAST_SCHEDULE="
if not "%~5"=="" (
    if /i not "%~5"=="--after-commit" goto rejected
    if "%~4"=="" goto rejected
    set "COAST_SCHEDULE=--after-commit"
)
set "FLIGHTLAB_COAST_ENGINE=native"
if /i "%~4"=="chrono" set "FLIGHTLAB_COAST_ENGINE=chrono"
if not "%~4"=="" if /i not "%~4"=="%FLIGHTLAB_COAST_ENGINE%" exit /b 2
set "FLIGHTLAB_COAST_MODEL=%~f3"
if /i "%~3"=="--teacher" set "FLIGHTLAB_COAST_MODEL=--teacher"
if /i "%~2"=="game-check" if "%FLIGHTLAB_COAST_MODEL%"=="--teacher" exit /b 2
if not "%FLIGHTLAB_COAST_MODEL%"=="--teacher" if not exist "%FLIGHTLAB_COAST_MODEL%\model.json" exit /b 2
goto buildgame
:probe
if not defined FLIGHTLAB_BRAIN_PYTHON (
    echo Set FLIGHTLAB_BRAIN_PYTHON to the separate research Python. See docs\flybrain-probe.md.
    goto rejected
)
set "OPENBLAS_NUM_THREADS=1"
if /i "%~1"=="prepare" (
    if "%~2"=="" goto rejected
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\prepare.py "%~2\." %3
    goto done
)
if /i "%~2"=="--verify" (
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\probe.py --verify "%~3\."
) else (
    if "%~2"=="" goto rejected
    if "%~3"=="" goto rejected
    "%FLIGHTLAB_BRAIN_PYTHON%" -I -B -u flybrain\probe.py "%~2\." "%~3\." %4
)
:done
exit /b %errorlevel%
:rejected
rem Returning from inside a parenthesized block can leave cmd /c with status 0.
exit /b 2
:game
set "BACKEND=mock"
if /i "%~1"=="endurance" (
    if /i not "%~2"=="native" if /i not "%~2"=="chrono" goto rejected
    if not "%~3"=="" if not "%~3"=="--short" goto rejected
    set "BACKEND=endurance"
) else if /i "%~1"=="free" (
    if not "%~2"=="" goto rejected
    set "BACKEND=free"
) else if /i "%~2"=="--free" (
    if /i not "%~1"=="smoke" if /i not "%~1"=="capture" goto rejected
    if not "%~3"=="" goto rejected
    set "BACKEND=free"
) else if /i "%~2"=="--backend" (
    if /i not "%~3"=="mock" if /i not "%~3"=="full" if /i not "%~3"=="b1" if /i not "%~3"=="b2" goto rejected
    if /i "%~3"=="b2" set "BACKEND=b2"
    if /i "%~3"=="b1" set "BACKEND=b1"
    if /i "%~3"=="full" set "BACKEND=full"
) else if not "%~2"=="" goto rejected
if /i "%~1"=="capture" if "%BACKEND%"=="mock" exit /b 2
:buildgame
set "MONO=Godot_v4.8-stable_mono_win64"
set "ENGINE=%TOOLS%\engine-4.8\%MONO%"
dotnet build FlightLab.csproj --verbosity quiet || exit /b 3
if /i "%~1"=="avoid" (
    if /i "%~2"=="capture" (
        "%ENGINE%\%MONO%_console.exe" --audio-driver Dummy --path . res://game/AvoidViewer.tscn -- --avoid-capture
    ) else if /i "%~2"=="smoke" (
        "%ENGINE%\%MONO%_console.exe" --headless --path . res://game/AvoidViewer.tscn -- --avoid-smoke
    ) else (
        "%ENGINE%\%MONO%.exe" --path . res://game/AvoidViewer.tscn
    )
    goto done
)
if /i "%~1"=="twin" (
    if /i "%~2"=="capture" (
        "%ENGINE%\%MONO%_console.exe" --audio-driver Dummy --path . res://game/TwinViewer.tscn -- --twin-capture %TWIN_LENGTH%
    ) else if /i "%~2"=="smoke" (
        "%ENGINE%\%MONO%_console.exe" --headless --path . res://game/TwinViewer.tscn -- --twin-smoke %TWIN_LENGTH%
    ) else (
        "%ENGINE%\%MONO%.exe" --path . res://game/TwinViewer.tscn -- %TWIN_LENGTH%
    )
    goto done
)
if /i "%~1"=="coast" (
    if /i "%~2"=="demo" (
        "%ENGINE%\%MONO%.exe" --path . -- --coast-game %COAST_SCHEDULE%
    ) else if /i "%~2"=="timing" (
        "%ENGINE%\%MONO%_console.exe" --audio-driver Dummy --path . -- --coast-game --coast-timing %COAST_SCHEDULE%
    ) else if /i "%~2"=="capture" (
        "%ENGINE%\%MONO%_console.exe" --audio-driver Dummy --path . -- --coast-capture %COAST_SCHEDULE%
    ) else (
        "%ENGINE%\%MONO%_console.exe" --headless --path . -- --coast-%~2 %COAST_SCHEDULE%
    )
    goto done
)
if /i "%~1"=="endurance" (
    "%ENGINE%\%MONO%_console.exe" --audio-driver Dummy --path . -- --endurance "%~2" "%~3"
) else if /i "%~1"=="capture" (
    "%ENGINE%\%MONO%_console.exe" --audio-driver Dummy --path . -- --%BACKEND%-capture
) else if /i "%~1"=="smoke" (
    "%ENGINE%\%MONO%_console.exe" --headless --path . -- --%BACKEND%-smoke
) else (
    "%ENGINE%\%MONO%.exe" --path . -- --%BACKEND%
)
exit /b %errorlevel%
