# Load local .NET 10 SDK, JDK 21, and SSJJ client paths into current PowerShell session.
# Machine-specific overrides live in tools/local_env.local.json (gitignored via *.local.json).
# Usage: . .\tools\dev_env.ps1

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$LocalCfgPath = Join-Path $PSScriptRoot "local_env.local.json"
$LocalCfg = $null
if (Test-Path $LocalCfgPath) {
    $LocalCfg = Get-Content $LocalCfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Add-ToPathFront([string]$Dir) {
    if ($Dir -and (Test-Path $Dir)) {
        if (-not ($env:PATH.Split(';') -contains $Dir)) {
            $env:PATH = "$Dir;$env:PATH"
        }
    }
}

# 1. .NET SDK
$DotnetCand = @($env:DOTNET_ROOT)
if ($LocalCfg -and $LocalCfg.dotnet_root) { $DotnetCand += $LocalCfg.dotnet_root }
$DotnetCand += "C:\Program Files\dotnet"
foreach ($cand in $DotnetCand) {
    if ($cand -and (Test-Path (Join-Path $cand "dotnet.exe"))) {
        $env:DOTNET_ROOT = $cand
        Add-ToPathFront $cand
        break
    }
}

# 2. JDK
$JdkCand = @($env:JAVA_HOME)
if ($LocalCfg -and $LocalCfg.java_home) { $JdkCand += $LocalCfg.java_home }
foreach ($cand in $JdkCand) {
    if ($cand -and (Test-Path (Join-Path $cand "bin\javac.exe"))) {
        $env:JAVA_HOME = $cand
        Add-ToPathFront (Join-Path $cand "bin")
        break
    }
}

# 3. SSJJ paths
$env:SSJJ_PROJECT_ROOT = $RepoRoot

if (-not $env:SSJJ_BATTLE_DIR) {
    $BattleCands = @()
    if ($LocalCfg -and $LocalCfg.battle_dir) { $BattleCands += $LocalCfg.battle_dir }
    foreach ($root in @("D:\Game\SSJJ-4399\battle", "D:\SSJJ-4399\battle")) {
        if (Test-Path $root) {
            Get-ChildItem -Path $root -Directory -Filter "*_64" -ErrorAction SilentlyContinue |
                Sort-Object Name -Descending |
                ForEach-Object { $BattleCands += $_.FullName }
        }
    }
    foreach ($cand in $BattleCands) {
        if ($cand -and (Test-Path (Join-Path $cand "SSJJ_BattleClient_Unity.exe"))) {
            $env:SSJJ_BATTLE_DIR = $cand
            break
        }
    }
}

if (-not $env:SSJJ_LOBBY_DIR) {
    $LobbyCands = @()
    if ($LocalCfg -and $LocalCfg.lobby_dir) { $LobbyCands += $LocalCfg.lobby_dir }
    $LobbyCands += @("D:\Game\SSJJ-4399\Lobby", "D:\SSJJ\SSJJ-4399\Lobby")
    foreach ($cand in $LobbyCands) {
        if ($cand -and (Test-Path (Join-Path $cand "AirLobbyPreloader.exe"))) {
            $env:SSJJ_LOBBY_DIR = $cand
            break
        }
    }
}

if (-not $env:SSJJ_PRELOAD_DIR) {
    $preload = Join-Path $env:LOCALAPPDATA "Wooduan\Preload"
    if (Test-Path $preload) { $env:SSJJ_PRELOAD_DIR = $preload }
}
if (-not $env:SSJJ_BSP_DIR) {
    $env:SSJJ_BSP_DIR = Join-Path $RepoRoot "extracted\bsp"
}
if (-not $env:SSJJ_CDN_BASE) {
    $env:SSJJ_CDN_BASE = if ($LocalCfg -and $LocalCfg.cdn_base) { $LocalCfg.cdn_base } else { "http://cdn.4399ssjj.com/s21" }
}

Write-Host "[dev_env] DOTNET_ROOT = $env:DOTNET_ROOT"
Write-Host "[dev_env] JAVA_HOME   = $env:JAVA_HOME"
Write-Host "[dev_env] BATTLE_DIR  = $env:SSJJ_BATTLE_DIR"
Write-Host "[dev_env] LOBBY_DIR   = $env:SSJJ_LOBBY_DIR"
Write-Host "[dev_env] PRELOAD_DIR = $env:SSJJ_PRELOAD_DIR"
Write-Host "[dev_env] BSP_DIR     = $env:SSJJ_BSP_DIR"
