# Upstream sync & conflict-radar helper for SSJJ-Source.
# Keeps local `main` aligned with `upstream/main` and guides/runs clean `rebase` on `local-dev`.
#
# Examples:
#   .\tools\sync_upstream.ps1                  # Fetch upstream/main and report incoming changes & overlaps
#   .\tools\sync_upstream.ps1 -NoFetch         # Offline inspection
#   .\tools\sync_upstream.ps1 -Action plan     # Print exact safe rebase command sequence
#   .\tools\sync_upstream.ps1 -Action rebase   # Fast-forward main + rebase local-dev + verify (clean tree only)

param(
    [ValidateSet("status", "plan", "rebase")]
    [string]$Action = "status",
    [switch]$NoFetch,
    [switch]$SkipVerify
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Push-Location $RepoRoot
try {
    $branch = (git rev-parse --abbrev-ref HEAD).Trim()
    $dirty = @(git status --porcelain)
    $hasUpstream = @((git remote) -split "`n" | Where-Object { $_.Trim() -eq "upstream" }).Count -gt 0
    if (-not $hasUpstream) {
        throw "Git remote 'upstream' is not configured. Expected: git remote add upstream https://github.com/mahuilai/SSJJ-Source.git"
    }

    Write-Host "=== SSJJ-Source Upstream Sync ($Action) ===" -ForegroundColor Cyan
    Write-Host "Branch       : $branch"
    Write-Host "Working Tree : $(if ($dirty.Count -eq 0) { 'CLEAN' } else { "DIRTY ($($dirty.Count) paths)" })"

    if (-not $NoFetch) {
        Write-Host "[Fetch] Fetching upstream/main ..."
        git fetch upstream main --quiet
    }

    $localMain = (git rev-parse main).Trim()
    $upMain = (git rev-parse upstream/main).Trim()
    $headSha = (git rev-parse HEAD).Trim()

    $incomingCommits = @(git log --oneline "main..upstream/main")
    $localCommits = @(git log --oneline "main..HEAD")

    Write-Host "local main   : $($localMain.Substring(0, 7))"
    Write-Host "upstream/main: $($upMain.Substring(0, 7)) (incoming commits: $($incomingCommits.Count))"
    Write-Host "HEAD ($branch): $($headSha.Substring(0, 7)) (local commits ahead of main: $($localCommits.Count))"

    if ($incomingCommits.Count -gt 0) {
        Write-Host "`n--- Incoming Upstream Commits ---" -ForegroundColor Yellow
        $incomingCommits | Select-Object -First 25 | ForEach-Object { Write-Host "  $_" }
        if ($incomingCommits.Count -gt 25) {
            Write-Host "  ... ($($incomingCommits.Count - 25) more)"
        }

        $incomingFiles = @(git diff --name-only "main..upstream/main")
        Write-Host "`n--- Incoming Changed Areas ($($incomingFiles.Count) files) ---" -ForegroundColor Yellow
        $incomingFiles |
            Group-Object { ($_ -split '/')[0] } |
            Sort-Object Count -Descending |
            ForEach-Object { Write-Host ("  {0,-28} {1} file(s)" -f $_.Name, $_.Count) }

        # Overlap check against our committed + uncommitted local modifications
        $ourFiles = New-Object System.Collections.Generic.HashSet[string]
        foreach ($f in @(git diff --name-only "main...HEAD")) { if ($f) { [void]$ourFiles.Add($f.Trim()) } }
        foreach ($f in @(git diff --name-only)) { if ($f) { [void]$ourFiles.Add($f.Trim()) } }
        foreach ($f in @(git diff --cached --name-only)) { if ($f) { [void]$ourFiles.Add($f.Trim()) } }

        $overlaps = @($incomingFiles | Where-Object { $ourFiles.Contains($_) })
        if ($overlaps.Count -gt 0) {
            Write-Host "`n[CONFLICT RADAR] $($overlaps.Count) incoming file(s) overlap with local modifications:" -ForegroundColor Red
            $overlaps | ForEach-Object { Write-Host "  ! $_" -ForegroundColor Red }
        } else {
            Write-Host "`n[CONFLICT RADAR] 0 overlapping files — rebase should apply cleanly!" -ForegroundColor Green
        }

        # Scan incoming additions for author-specific hardcoded paths
        $hardcodeHits = @(git diff "main..upstream/main" -- '*.cs' '*.py' '*.java' '*.ps1' |
            Select-String -Pattern '^\+.*(D:\\逆向|D:\\SSJJ|C:\\Users\\Mahuilai|d:/逆向)')
        if ($hardcodeHits.Count -gt 0) {
            Write-Host "`n[HARDCODE RADAR] $($hardcodeHits.Count) new author-path line(s) detected in upstream diff:" -ForegroundColor Yellow
            $hardcodeHits | Select-Object -First 10 | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
        }
    } else {
        Write-Host "`n[OK] local main is already up to date with upstream/main." -ForegroundColor Green
    }

    if ($Action -eq "status") {
        if ($dirty.Count -gt 0) {
            Write-Host "`n[Hint] Working tree has uncommitted changes. Group them into clean commits on '$branch' before running '-Action rebase'." -ForegroundColor DarkYellow
        }
        return
    }

    if ($Action -eq "plan") {
        Write-Host "`n--- Recommended Safe Sync Procedure (Clean Commit Stack + Rebase) ---" -ForegroundColor Cyan
        Write-Host "1. Ensure '$branch' has clean semantic commits (no uncommitted changes)."
        Write-Host "2. Fast-forward untouched local 'main' to 'upstream/main':"
        Write-Host "     git fetch upstream main:main"
        Write-Host "3. Replay '$branch' commits onto updated 'main':"
        Write-Host "     git rebase main"
        Write-Host "4. Refresh local assets (detects new DLLs / tables / client changes):"
        Write-Host "     python tools/sync_local_assets.py"
        Write-Host "5. Run full local verification:"
        Write-Host "     .\tools\verify_local.ps1"
        return
    }

    if ($Action -eq "rebase") {
        if ($branch -eq "main") {
            throw "Refusing to rebase on 'main'. Switch to 'local-dev' first so 'main' stays untouched."
        }
        if ($dirty.Count -gt 0) {
            throw "Working tree is dirty ($($dirty.Count) paths). Commit or stash your changes before '-Action rebase'."
        }
        if ($incomingCommits.Count -eq 0) {
            Write-Host "[Rebase] Nothing new on upstream/main." -ForegroundColor Green
        } else {
            Write-Host "[Rebase] Fast-forwarding local main -> upstream/main ..."
            git fetch upstream main:main
            Write-Host "[Rebase] Rebasing $branch onto main ..."
            git rebase main
            if ($LASTEXITCODE -ne 0) {
                throw "git rebase encountered conflicts. Resolve them, run 'git rebase --continue', then run .\tools\verify_local.ps1"
            }
        }
        if (-not $SkipVerify) {
            Write-Host "`n[Rebase] Running post-sync verification ..."
            & (Join-Path $PSScriptRoot "verify_local.ps1") -Quick
        }
    }
}
finally {
    Pop-Location
}
