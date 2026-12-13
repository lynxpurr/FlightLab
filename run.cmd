@echo off
setlocal
cd /d "%~dp0"
set "TOOLS=%LOCALAPPDATA%\FlightLab\tools"
set "DOTNET_ROOT=%TOOLS%\sdk-10.0.405"
set "PATH=%DOTNET_ROOT%;%PATH%"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_CLI_HOME=%TOOLS%"
set "NUGET_PACKAGES=%TOOLS%\packages"
set "MONO=Godot_v4.8-stable_mono_win64"
set "ENGINE=%TOOLS%\engine-4.8\%MONO%"
if not exist "%DOTNET_ROOT%\dotnet.exe" goto missing
if /i "%1"=="level" (
    dotnet run --project tests/Checks.csproj -- level %2 || goto failed
    exit /b 0
)
if /i "%1"=="level-replay" (
    if "%~2"=="" (
        echo Usage: run.cmd level-replay "batch-directory"
        goto failed
    )
    dotnet run --project tests/Checks.csproj -- level-replay "%~2\." || goto failed
    exit /b 0
)
if /i "%1"=="coast-replay" (
    if "%~2"=="" (
        echo Usage: run.cmd coast-replay "batch-directory"
        goto failed
    )
    dotnet run --project tests/Checks.csproj -- coast-replay "%~2\." || goto failed
    exit /b 0
)
if not exist "%ENGINE%\%MONO%.exe" goto missing
dotnet build FlightLab.csproj --verbosity quiet || goto failed
if /i "%1"=="check" (
    dotnet run --project tests/Checks.csproj || goto failed
    exit /b 0
)
if /i "%1"=="trials" (
    dotnet run --project tests/Checks.csproj -- trials %2 || goto failed
    exit /b 0
)
if /i "%1"=="wind" (
    dotnet run --project tests/Checks.csproj -- wind %2 || goto failed
    exit /b 0
)
if /i "%1"=="traffic" (
    dotnet run --project tests/Checks.csproj -- traffic %2 || goto failed
    exit /b 0
)
if /i "%1"=="multi" (
    dotnet run --project tests/Checks.csproj -- multi %2 || goto failed
    exit /b 0
)
if /i "%1"=="ai" (
    start "" "%ENGINE%\%MONO%.exe" --path . -- --ai
    exit /b 0
)
if /i "%1"=="chrono" (
    start "" "%ENGINE%\%MONO%.exe" --path . -- --chrono --ai
    exit /b 0
)
if /i "%1"=="compare" (
    start "" "%ENGINE%\%MONO%.exe" --path . -- --compare --ai
    exit /b 0
)
if /i "%1"=="build" exit /b 0
if /i "%1"=="capture-compare" goto capture
if /i "%1"=="capture" goto capture
if /i "%1"=="smoke" goto smoke
if /i "%1"=="smoke-compare" goto smoke
if /i "%1"=="smoke-chrono" goto smoke
if /i "%1"=="check-chrono" (
    dotnet run --project tests/Checks.csproj -- integration || goto failed
    exit /b 0
)
start "" "%ENGINE%\%MONO%.exe" --path .
exit /b 0
:capture
set "MODE="
if /i "%1"=="capture-compare" set "MODE=--compare"
"%ENGINE%\%MONO%_console.exe" --path . -- --capture %MODE%
exit /b %ERRORLEVEL%
:smoke
set "MODE="
if /i "%1"=="smoke-compare" set "MODE=--compare"
if /i "%1"=="smoke-chrono" set "MODE=--chrono"
"%ENGINE%\%MONO%_console.exe" --headless --path . -- --smoke %MODE%
exit /b %ERRORLEVEL%
:missing
echo Missing SDK or engine. See README.md for setup.
:failed
if "%1"=="" pause
exit /b 1
