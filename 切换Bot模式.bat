@echo off
setlocal EnableExtensions
chcp 65001 >nul
title 4399生死狙击 - 局外全局 Bot 模式切换
cd /d "%~dp0" || goto :failed

set "PS_EXE=powershell"
where pwsh >nul 2>&1 && set "PS_EXE=pwsh"
set "BOT_SCRIPT=%~dp0tools\bot_mode.ps1"

if not exist "%BOT_SCRIPT%" (
    echo [错误] 找不到脚本: "%BOT_SCRIPT%"
    pause
    exit /b 1
)

if not "%~1"=="" (
    "%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -File "%BOT_SCRIPT%" %*
    exit /b %errorlevel%
)

:menu
cls
echo =================================================================
echo   4399生死狙击 - 局外全局 Bot 模式切换 (无需重启大厅, 下局生效)
echo =================================================================
echo.
"%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -File "%BOT_SCRIPT%" status
echo.
echo -----------------------------------------------------------------
echo   请选择要切换的模式:
echo     [1] combat    - 正常完整 AI 对战 (默认)
echo     [2] static    - 无 AI 站定测试靶子 (不移动/不转身/不开火)
echo     [3] peaceful  - 仅移动寻路, 不开火/不挥刀 (导航测试)
echo     [4] off       - 关闭全部 Bot (0 人机纯跑图)
echo     [5] 调整 AI 难度 (auto / easy / normal / hard)
echo     [6] 恢复默认 (删除 tools\bot_mode.local.json)
echo     [0] 退出
echo -----------------------------------------------------------------
set "choice="
set /p "choice=请输入选项编号 [0-6] 并回车: "

if "%choice%"=="1" call :apply combat & goto :menu
if "%choice%"=="2" call :apply static & goto :menu
if "%choice%"=="3" call :apply peaceful & goto :menu
if "%choice%"=="4" call :apply off & goto :menu
if "%choice%"=="5" goto :diff_menu
if "%choice%"=="6" call :apply reset & goto :menu
if "%choice%"=="0" exit /b 0
if "%choice%"=="" exit /b 0

echo.
echo [提示] 无效输入 "%choice%", 请输入 0-6。
pause
goto :menu

:diff_menu
echo.
echo   请选择全局 AI 难度:
echo     [1] auto   - 跟随房间/配置默认 (不强制覆写)
echo     [2] easy   - 简单
echo     [3] normal - 普通
echo     [4] hard   - 困难
echo     [0] 返回主菜单
set "dchoice="
set /p "dchoice=请输入难度编号 [0-4] 并回车: "
if "%dchoice%"=="1" call :apply -Difficulty auto & goto :menu
if "%dchoice%"=="2" call :apply -Difficulty easy & goto :menu
if "%dchoice%"=="3" call :apply -Difficulty normal & goto :menu
if "%dchoice%"=="4" call :apply -Difficulty hard & goto :menu
if "%dchoice%"=="0" goto :menu
if "%dchoice%"=="" goto :menu
echo [提示] 无效输入 "%dchoice%"。
pause
goto :diff_menu

:apply
echo.
"%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -File "%BOT_SCRIPT%" %*
echo.
pause
exit /b %errorlevel%

:failed
echo [错误] 无法切换到仓库目录 "%~dp0"。
pause
exit /b 1