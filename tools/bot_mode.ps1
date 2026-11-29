# Global out-of-match Bot mode & difficulty switcher for SSJJ-Server.
# Persists to gitignored tools/bot_mode.local.json and applies to ALL launch paths
# (Lobby singleplayer/multiplayer, run_local_battle.ps1, .bat, headless) on the next match start
# without restarting the Lobby.
#
# Examples:
#   .\tools\bot_mode.ps1                          # Show current bot mode & difficulty
#   .\tools\bot_mode.ps1 static                   # Stationary no-AI test target bots (aliases: dummy, idle, no_ai)
#   .\tools\bot_mode.ps1 combat                   # Normal full AI bots (aliases: normal, ai)
#   .\tools\bot_mode.ps1 peaceful                 # Move/navigate only, no fire/melee (alias: nofire)
#   .\tools\bot_mode.ps1 off                      # Disable all bots (0 bots)
#   .\tools\bot_mode.ps1 -Difficulty hard         # Set AI difficulty (easy|normal|hard|auto)
#   .\tools\bot_mode.ps1 combat -Difficulty easy  # Set both mode and difficulty
#   .\tools\bot_mode.ps1 reset                    # Remove tools/bot_mode.local.json (restore defaults)

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Mode = "",

    [Parameter()]
    [string]$Difficulty = ""
)

$ErrorActionPreference = "Stop"

$ConfigPath = Join-Path $PSScriptRoot "bot_mode.local.json"

function Resolve-BotMode([string]$Raw) {
    if ([string]::IsNullOrWhiteSpace($Raw)) { return $null }
    switch ($Raw.Trim().ToLowerInvariant()) {
        "status"   { return "status" }
        "show"     { return "status" }
        "reset"    { return "reset" }
        "clear"    { return "reset" }
        "combat"   { return "combat" }
        "normal"   { return "combat" }
        "default"  { return "combat" }
        "ai"       { return "combat" }
        "full"     { return "combat" }
        "static"   { return "static" }
        "dummy"    { return "static" }
        "idle"     { return "static" }
        "stand"    { return "static" }
        "still"    { return "static" }
        "no_ai"    { return "static" }
        "none_ai"  { return "static" }
        "target"   { return "static" }
        "peaceful" { return "peaceful" }
        "nofire"   { return "peaceful" }
        "no_fire"  { return "peaceful" }
        "pacifist" { return "peaceful" }
        "off"      { return "off" }
        "none"     { return "off" }
        "zero"     { return "off" }
        "disabled" { return "off" }
        default    { throw "Unknown bot mode '$Raw'. Allowed: combat | static (dummy) | peaceful (nofire) | off | status | reset" }
    }
}

function Resolve-BotDifficulty([string]$Raw) {
    if ([string]::IsNullOrWhiteSpace($Raw)) { return $null }
    switch ($Raw.Trim().ToLowerInvariant()) {
        "auto"   { return "auto" }
        "easy"   { return "easy" }
        "normal" { return "normal" }
        "hard"   { return "hard" }
        default  { throw "Unknown difficulty '$Raw'. Allowed: auto | easy | normal | hard" }
    }
}

function Get-ModeDescription([string]$M) {
    switch ($M) {
        "combat"   { return "正常完整 AI 对战" }
        "static"   { return "无 AI 站定测试靶子（不移动/不转身/不开火，正常受击死亡重生）" }
        "peaceful" { return "仅移动寻路不开火/不挥刀（用于导航与身法测试）" }
        "off"      { return "关闭全部 Bot（0 人机纯跑图）" }
        default    { return $M }
    }
}

function Read-CurrentConfig {
    if (Test-Path $ConfigPath) {
        try {
            $raw = Get-Content -Path $ConfigPath -Raw -Encoding UTF8
            $obj = $raw | ConvertFrom-Json
            return [ordered]@{
                exists         = $true
                bot_mode       = if ($obj.bot_mode) { [string]$obj.bot_mode } else { "combat" }
                bot_difficulty = if ($obj.bot_difficulty) { [string]$obj.bot_difficulty } else { "auto" }
            }
        } catch {
            Write-Warning "Failed to parse $ConfigPath, treating as default: $($_.Exception.Message)"
        }
    }
    return [ordered]@{
        exists         = $false
        bot_mode       = "combat"
        bot_difficulty = "auto"
    }
}

function Show-Status {
    $cur = Read-CurrentConfig
    Write-Host "=== SSJJ Global Bot Mode ==="
    if ($cur.exists) {
        Write-Host "  Config file : $ConfigPath (active)"
    } else {
        Write-Host "  Config file : (not set, using built-in defaults)"
    }
    Write-Host "  bot_mode    : $($cur.bot_mode)  -- $(Get-ModeDescription $cur.bot_mode)"
    Write-Host "  difficulty  : $($cur.bot_difficulty)"
    Write-Host "  Priority    : CLI (--bot-mode) > Env (SSJJ_BOT_MODE) > tools/bot_mode.local.json > launch_config.json"
    Write-Host "  Switch cmd  : .\tools\bot_mode.ps1 <combat|static|peaceful|off|reset> [-Difficulty auto|easy|normal|hard]"
}

$normMode = Resolve-BotMode $Mode
$normDiff = Resolve-BotDifficulty $Difficulty

if (($null -eq $normMode -or $normMode -eq "status") -and $null -eq $normDiff) {
    Show-Status
    exit 0
}

if ($normMode -eq "reset") {
    if (Test-Path $ConfigPath) {
        Remove-Item -Path $ConfigPath -Force
        Write-Host "[bot_mode] Removed $ConfigPath. Restored built-in defaults (combat / auto)."
    } else {
        Write-Host "[bot_mode] Already using built-in defaults (no override file found)."
    }
    exit 0
}

$cur = Read-CurrentConfig
$nextMode = if ($null -ne $normMode -and $normMode -ne "status") { $normMode } else { $cur.bot_mode }
$nextDiff = if ($null -ne $normDiff) { $normDiff } else { $cur.bot_difficulty }

$payload = [ordered]@{
    bot_mode       = $nextMode
    bot_difficulty = $nextDiff
}
$json = ($payload | ConvertTo-Json -Depth 3) + "`n"
[System.IO.File]::WriteAllText($ConfigPath, $json, [System.Text.UTF8Encoding]::new($false))

Write-Host "[bot_mode] Updated $ConfigPath"
Write-Host "  bot_mode   : $nextMode  -- $(Get-ModeDescription $nextMode)"
Write-Host "  difficulty : $nextDiff"
Write-Host "  Note       : Takes effect on the next battle start (Lobby or standalone, no Lobby restart needed)."
