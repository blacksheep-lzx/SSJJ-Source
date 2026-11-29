# One-click local 3D battle launcher using shared .NET 10 + local SSJJ client
# Examples:
#   .\tools\run_local_battle.ps1
#   .\tools\run_local_battle.ps1 -Map map1 -Mode explode -Bots 7
#   .\tools\run_local_battle.ps1 -SmokeSeconds 15

param(
    [string]$Map = "map12",
    [string]$Mode = "team_ai",
    [int]$Bots = -1,
    [string]$BotMode = "",
    [string]$BotDifficulty = "",
    [int]$SmokeSeconds = 0,
    [switch]$Fullscreen,
    [switch]$Rebuild
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "dev_env.ps1")

$RepoRoot = $env:SSJJ_PROJECT_ROOT
$ServerExe = Join-Path $RepoRoot "SSJJ-Server\bin\Debug\net10.0\SSJJ-Server.exe"
$TablesJson = Join-Path $RepoRoot "Game source\06_singleplayer\tables_json\Weapon.json"
$MapBsp = Join-Path $env:SSJJ_BSP_DIR "$Map\model.bsp.raw"

if (-not (Test-Path $TablesJson)) {
    Write-Host "[run_local_battle] Extracting missing battle tables ..."
    python -u (Join-Path $PSScriptRoot "sync_local_assets.py") --scope tables
}
if (-not (Test-Path $MapBsp)) {
    Write-Host "[run_local_battle] Extracting missing map BSP ($Map) ..."
    python -u (Join-Path $PSScriptRoot "sync_local_assets.py") --scope bsp --maps $Map
}

if ($Rebuild -or -not (Test-Path $ServerExe)) {
    Write-Host "[run_local_battle] Building SSJJ-Server (Debug) ..."
    dotnet build (Join-Path $RepoRoot "SSJJ-Server\SSJJ-Server.csproj") -c Debug --nologo -v minimal
}

$argsList = @("-u", (Join-Path $RepoRoot "_work\launch_server_client.py"), "--kill-existing", "--map", $Map, "--mode", $Mode)
if ($Bots -ge 0) { $argsList += @("--bots", "$Bots") }
if ($BotMode) { $argsList += @("--bot-mode", $BotMode) }
if ($BotDifficulty) { $argsList += @("--bot-difficulty", $BotDifficulty) }
if ($SmokeSeconds -gt 0) { $argsList += @("--smoke-seconds", "$SmokeSeconds") }
if ($Fullscreen) { $argsList += "--fullscreen" }

Write-Host "[run_local_battle] Launching: python $($argsList -join ' ')"
& python @argsList
