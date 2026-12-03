@echo off
setlocal
chcp 65001 >nul
title 4399生死狙击 - 本地 Web 控制台
cd /d "%~dp0" || goto :failed

set "PYTHONIOENCODING=utf-8"
echo 正在启动 SSJJ 本地 Web 控制台（仅回环 127.0.0.1），按 Ctrl+C 或关闭此窗口即可退出...
where python >nul 2>&1
if %errorlevel%==0 (
    python -u "%~dp0tools\local_studio.py" %*
) else (
    py -3 -u "%~dp0tools\local_studio.py" %*
)
if errorlevel 1 goto :failed
exit /b 0

:failed
set "studio_exit=%errorlevel%"
echo.
echo 控制台启动失败，退出码 %studio_exit%。请保留上方错误信息。
pause
exit /b %studio_exit%
