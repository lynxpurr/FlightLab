@echo off
setlocal
pushd "%~dp0chrono_scene" || exit /b 1
set "PREFIX=%LOCALAPPDATA%\ProjectChrono\pychrono-10"
if not exist "%PREFIX%\python.exe" (
    echo PyChrono 10 is missing. See docs/chrono.md. 1>&2
    goto failed
)
if /i not "%~1"=="--check" if not exist "instruments.png" (
    pwsh.exe -NoProfile -NonInteractive -File .\lettering.ps1
    if errorlevel 1 goto failed
    if not exist "instruments.png" goto failed
)
set "PATH=%PREFIX%\Library\bin;%PATH%"
"%PREFIX%\python.exe" -E -s -B -X utf8 flight.py %*
set "rc=%errorlevel%"
popd
if not "%rc%"=="0" if "%~1"=="" pause
exit /b %rc%
:failed
popd
exit /b 1
