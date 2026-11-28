# One-click local environment, asset, build, test, and E2E verification for SSJJ-Source.
# Examples:
#   .\tools\verify_local.ps1            # Full verification (env + assets + py_compile + build + 196 tests + VerifyE2E --lobby-only)
#   .\tools\verify_local.ps1 -Quick     # Skip VerifyE2E --lobby-only
#   .\tools\verify_local.ps1 -SkipBuild # Skip dotnet build (reuse existing binaries)

param(
    [switch]$Quick,
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$swTotal = [System.Diagnostics.Stopwatch]::StartNew()
. (Join-Path $PSScriptRoot "dev_env.ps1")

$RepoRoot = $env:SSJJ_PROJECT_ROOT
$Results = New-Object System.Collections.Generic.List[object]

function Run-Check([string]$Name, [scriptblock]$Body) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    Write-Host "`n>>> [$Name]" -ForegroundColor Cyan
    try {
        & $Body
        $sw.Stop()
        $Results.Add([pscustomobject]@{ Step = $Name; Status = "PASS"; Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 2) })
        Write-Host "<<< [$Name] PASS ($($sw.Elapsed.TotalSeconds.ToString('F2'))s)" -ForegroundColor Green
    } catch {
        $sw.Stop()
        $Results.Add([pscustomobject]@{ Step = $Name; Status = "FAIL"; Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 2) })
        Write-Host "<<< [$Name] FAIL: $($_.Exception.Message)" -ForegroundColor Red
    }
}

Push-Location $RepoRoot
try {
    Run-Check "Runtimes (.NET 10 / JDK 21 / Python)" {
        $dn = (dotnet --version).Trim()
        if ($LASTEXITCODE -ne 0 -or -not $dn.StartsWith("10.")) { throw "Expected .NET 10 SDK, got '$dn'" }
        $jv = (& javac -version 2>&1 | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $jv -notmatch '21\.') { throw "Expected JDK 21 javac, got '$jv'" }
        python -c "import UnityPy, PIL; print('UnityPy + PIL OK')"
        if ($LASTEXITCODE -ne 0) { throw "Python dependencies UnityPy / PIL missing" }
        Write-Host "dotnet=$dn | $jv"
    }

    Run-Check "Local Assets Integrity" {
        python -u (Join-Path $PSScriptRoot "sync_local_assets.py") --check
        if ($LASTEXITCODE -ne 0) {
            throw "Missing or outdated local assets. Run: python tools/sync_local_assets.py"
        }
    }

    Run-Check "Python Syntax (py_compile)" {
        $pyFiles = @(
            "_work\gateway_8080.py",
            "_work\launch_lobby.py",
            "_work\launch_server_client.py",
            "_work\launch_battle_from_lobby.py",
            "_work\lobby_host_window.py",
            "tools\local_runtime.py",
            "tools\sync_local_assets.py"
        )
        python -m py_compile @pyFiles
        if ($LASTEXITCODE -ne 0) { throw "py_compile failed" }
        Write-Host "Compiled $($pyFiles.Count) Python files cleanly."
    }

    if (-not $SkipBuild) {
        Run-Check "Dotnet Build (Server Debug+Release / Tests / VerifyE2E)" {
            dotnet build "SSJJ-Server\SSJJ-Server.csproj" -c Release --nologo -v minimal
            if ($LASTEXITCODE -ne 0) { throw "dotnet build (Release) failed for SSJJ-Server.csproj" }
            foreach ($proj in @(
                "SSJJ-Server\SSJJ-Server.csproj",
                "SSJJ-Server.Tests\SSJJ-Server.Tests.csproj",
                "_work\VerifyE2E\VerifyE2E.csproj"
            )) {
                dotnet build $proj -c Debug --nologo -v minimal
                if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $proj" }
            }
        }
    }

    Run-Check "Unit Tests (SSJJ-Server.Tests)" {
        $testExe = Join-Path $RepoRoot "SSJJ-Server.Tests\bin\Debug\net10.0\SSJJ-Server.Tests.exe"
        if (-not (Test-Path $testExe)) { throw "Missing $testExe" }
        $out = & $testExe 2>&1
        $code = $LASTEXITCODE
        $summary = $out | Select-String -Pattern 'PASS|FAIL|Summary|passed|total' | Select-Object -Last 6
        if ($summary) { $summary | ForEach-Object { Write-Host $_.Line } }
        else { $out | Select-Object -Last 8 | ForEach-Object { Write-Host $_ } }
        if ($code -ne 0) { throw "SSJJ-Server.Tests exited with code $code" }
    }

    if (-not $Quick) {
        Run-Check "Lobby E2E (VerifyE2E --lobby-only)" {
            $e2eExe = Join-Path $RepoRoot "_work\VerifyE2E\bin\Debug\net10.0\VerifyE2E.exe"
            if (-not (Test-Path $e2eExe)) { throw "Missing $e2eExe" }
            $out = & $e2eExe --lobby-only 2>&1
            $code = $LASTEXITCODE
            $out | Select-Object -Last 10 | ForEach-Object { Write-Host $_ }
            if ($code -ne 0) { throw "VerifyE2E --lobby-only exited with code $code" }
        }
    }
}
finally {
    Pop-Location
    $swTotal.Stop()
}

Write-Host "`n=== Local Verification Summary ($($swTotal.Elapsed.TotalSeconds.ToString('F1'))s) ===" -ForegroundColor Cyan
$Results | Format-Table -AutoSize
$failed = @($Results | Where-Object { $_.Status -ne "PASS" })
if ($failed.Count -gt 0) {
    exit 1
}
exit 0
