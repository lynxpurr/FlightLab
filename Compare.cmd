@echo off
call "%~dp0run.cmd" compare
if errorlevel 1 pause
