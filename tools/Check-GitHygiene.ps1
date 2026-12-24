<#
.SYNOPSIS
    Audits WindPark Git working tree, local branches, and open GitHub PRs for branch hygiene.

.DESCRIPTION
    Read-only by default. Fetches and prunes origin (unless -NoFetch is specified), inspects
    working-tree cleanliness, compares main against origin/main, lists open GitHub PRs (when
    gh CLI is available), and classifies every local branch into:
      - ACTIVE      (ahead > 0, behind < StaleBehindThreshold)
      - SUPERSEDED  (ahead > 0, behind >= StaleBehindThreshold — review or delete)
      - MERGED      (ahead == 0, non-main — safe to delete with -PruneMerged)

    Use -ReleasePreflight before triggering a GitHub Release to fail (exit code 1) if the
    working tree is dirty, HEAD is not synced with origin/main, any PR is open, or any local
    branch still holds unmerged commits.

    Use -PruneMerged to safely delete local branches that have 0 commits ahead of origin/main
    (never touches main, the currently checked-out branch, or any unmerged branch).

.EXAMPLE
    .\tools\Check-GitHygiene.ps1
    .\tools\Check-GitHygiene.ps1 -ReleasePreflight
    .\tools\Check-GitHygiene.ps1 -PruneMerged
    .\tools\Check-GitHygiene.ps1 -NoFetch -Json
#>
[CmdletBinding()]
param(
    [string]$BaseRef = "origin/main",
    [int]$StaleBehindThreshold = 30,
    [switch]$ReleasePreflight,
    [switch]$PruneMerged,
    [switch]$NoFetch,
    [switch]$SkipGh,
    [switch]$Json
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Invoke-Git {
    param([string[]]$GitArgs)
    $out = & git @GitArgs 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "git $($GitArgs -join ' ') failed (exit $LASTEXITCODE): $($out -join [Environment]::NewLine)"
    }
    $lines = @($out | ForEach-Object { "$_" })
    return , $lines
}

function Invoke-GitLine {
    param([string[]]$GitArgs)
    $lines = Invoke-Git $GitArgs
    if ($lines.Count -eq 0) { return "" }
    return $lines[0].Trim()
}

$repoRoot = Invoke-GitLine @("rev-parse", "--show-toplevel")
Push-Location $repoRoot
try {
    if (-not $NoFetch) {
        $null = Invoke-Git @("fetch", "origin", "--prune")
    }

    $currentBranch = Invoke-GitLine @("rev-parse", "--abbrev-ref", "HEAD")
    $rawStatus = Invoke-Git @("status", "--porcelain")
    $dirtyLines = @()
    foreach ($s in $rawStatus) {
        if (-not [string]::IsNullOrWhiteSpace($s)) { $dirtyLines += $s }
    }
    $isDirty = $dirtyLines.Count -gt 0

    $mainAhead = [int](Invoke-GitLine @("rev-list", "--count", "$BaseRef..main"))
    $mainBehind = [int](Invoke-GitLine @("rev-list", "--count", "main..$BaseRef"))

    $activeBranches = @()
    $supersededBranches = @()
    $mergedBranches = @()
    $prunedBranches = @()

    $branchRefs = Invoke-Git @("for-each-ref", "--format=%(refname:short)|%(objectname:short)|%(subject)", "refs/heads/")
    foreach ($line in $branchRefs) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line -split '\|', 3
        $name = $parts[0]
        $tip = $parts[1]
        $subject = if ($parts.Length -ge 3) { $parts[2] } else { "" }

        if ($name -eq "main") { continue }

        $ahead = [int](Invoke-GitLine @("rev-list", "--count", "$BaseRef..$name"))
        $behind = [int](Invoke-GitLine @("rev-list", "--count", "$name..$BaseRef"))

        $entry = [PSCustomObject]@{
            Branch      = $name
            AheadOfMain = $ahead
            BehindMain  = $behind
            Tip         = $tip
            Subject     = $subject
            IsCurrent   = ($name -eq $currentBranch)
        }

        if ($ahead -eq 0) {
            if ($name -eq $currentBranch -and $isDirty) {
                $activeBranches += $entry
            }
            elseif ($PruneMerged -and ($name -ne $currentBranch)) {
                $null = Invoke-Git @("branch", "-d", $name)
                $prunedBranches += $name
            }
            else {
                $mergedBranches += $entry
            }
        }
        elseif ($behind -ge $StaleBehindThreshold) {
            $supersededBranches += $entry
        }
        else {
            $activeBranches += $entry
        }
    }

    $openPrs = @()
    $ghChecked = $false
    if (-not $SkipGh -and (Get-Command gh -ErrorAction SilentlyContinue)) {
        try {
            $ghRaw = & gh pr list --state open --json number,title,headRefName,baseRefName,url 2>$null
            if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace(($ghRaw -join ""))) {
                $parsed = ($ghRaw -join "") | ConvertFrom-Json
                if ($null -ne $parsed) {
                    $openPrs = @($parsed)
                }
                $ghChecked = $true
            }
        }
        catch {
            $ghChecked = $false
        }
    }

    $issues = @()
    if ($isDirty) {
        $issues += "Working tree has $($dirtyLines.Count) uncommitted change(s) on '$currentBranch'."
    }
    if ($mainAhead -gt 0 -or $mainBehind -gt 0) {
        $issues += "Local 'main' diverges from '$BaseRef' (ahead=$mainAhead, behind=$mainBehind)."
    }
    if ($activeBranches.Count -gt 0) {
        $names = ($activeBranches | ForEach-Object { "$($_.Branch) (+$($_.AheadOfMain))" }) -join ", "
        $issues += "Unmerged active local branch(es): $names."
    }
    if ($supersededBranches.Count -gt 0) {
        $names = ($supersededBranches | ForEach-Object { "$($_.Branch) (+$($_.AheadOfMain)/-$($_.BehindMain))" }) -join ", "
        $issues += "Stale/possibly superseded branch(es) >=$StaleBehindThreshold commits behind: $names."
    }
    if ($mergedBranches.Count -gt 0) {
        $names = ($mergedBranches | ForEach-Object { $_.Branch }) -join ", "
        $issues += "Merged stale local branch(es) ready to prune: $names."
    }
    if ($openPrs.Count -gt 0) {
        $nums = ($openPrs | ForEach-Object { "#$($_.number) ($($_.headRefName))" }) -join ", "
        $issues += "Open GitHub PR(s): $nums."
    }

    $releaseBlockers = @()
    if ($ReleasePreflight) {
        if ($currentBranch -ne "main") {
            $releaseBlockers += "HEAD must be on 'main' before releasing (currently on '$currentBranch')."
        }
        if ($isDirty) {
            $releaseBlockers += "Working tree must be clean before releasing ($($dirtyLines.Count) uncommitted path(s))."
        }
        if ($mainAhead -gt 0 -or $mainBehind -gt 0) {
            $releaseBlockers += "Local 'main' must exactly match '$BaseRef' (ahead=$mainAhead, behind=$mainBehind)."
        }
        if ($openPrs.Count -gt 0) {
            $releaseBlockers += "Resolve or defer $($openPrs.Count) open PR(s) before cutting a release."
        }
        if ($activeBranches.Count -gt 0) {
            $releaseBlockers += "$($activeBranches.Count) unmerged local branch(es) hold commits not yet on '$BaseRef'."
        }
        if ($supersededBranches.Count -gt 0) {
            $releaseBlockers += "$($supersededBranches.Count) superseded/stale local branch(es) require review or cleanup."
        }
    }

    $report = [PSCustomObject]@{
        CurrentBranch      = $currentBranch
        IsDirty            = $isDirty
        DirtyCount         = $dirtyLines.Count
        MainAheadOfOrigin  = $mainAhead
        MainBehindOrigin   = $mainBehind
        GhChecked          = $ghChecked
        OpenPrCount        = $openPrs.Count
        OpenPrs            = $openPrs
        ActiveBranches     = $activeBranches
        SupersededBranches = $supersededBranches
        MergedBranches     = $mergedBranches
        PrunedBranches     = $prunedBranches
        Issues             = $issues
        ReleasePreflight   = [bool]$ReleasePreflight
        ReleaseReady       = ($releaseBlockers.Count -eq 0)
        ReleaseBlockers    = $releaseBlockers
    }

    if ($Json) {
        $report | ConvertTo-Json -Depth 6
    }
    else {
        Write-Host "=== WindPark Git Branch Hygiene Report ===" -ForegroundColor Cyan
        Write-Host ("Current branch : {0}  (working tree: {1})" -f $currentBranch, $(if ($isDirty) { "DIRTY ($($dirtyLines.Count) file(s))" } else { "clean" }))
        Write-Host ("Local main     : ahead {0}, behind {1} vs {2}" -f $mainAhead, $mainBehind, $BaseRef)
        Write-Host ("Open PRs       : {0}" -f $(if ($ghChecked) { $openPrs.Count } else { "skipped/unavailable" }))

        if ($prunedBranches.Count -gt 0) {
            Write-Host ("Pruned merged  : {0}" -f ($prunedBranches -join ", ")) -ForegroundColor Green
        }
        if ($activeBranches.Count -gt 0) {
            Write-Host "`nActive Unmerged Branches:" -ForegroundColor Yellow
            $activeBranches | Format-Table Branch, AheadOfMain, BehindMain, Tip, Subject -AutoSize | Out-String | Write-Host
        }
        if ($supersededBranches.Count -gt 0) {
            Write-Host "`nStale / Potentially Superseded Branches:" -ForegroundColor Yellow
            $supersededBranches | Format-Table Branch, AheadOfMain, BehindMain, Tip, Subject -AutoSize | Out-String | Write-Host
        }
        if ($mergedBranches.Count -gt 0) {
            Write-Host "`nMerged Stale Local Branches (run with -PruneMerged to clean):" -ForegroundColor DarkYellow
            $mergedBranches | Format-Table Branch, BehindMain, Tip, Subject -AutoSize | Out-String | Write-Host
        }
        if ($openPrs.Count -gt 0) {
            Write-Host "`nOpen GitHub Pull Requests:" -ForegroundColor Yellow
            $openPrs | Format-Table number, headRefName, baseRefName, title -AutoSize | Out-String | Write-Host
        }

        if ($issues.Count -eq 0) {
            Write-Host "`nStatus: CLEAN — single synced main, zero open PRs, zero stale branches." -ForegroundColor Green
        }
        else {
            Write-Host "`nHygiene Notes ($($issues.Count)):" -ForegroundColor Yellow
            foreach ($i in $issues) { Write-Host "  - $i" }
        }

        if ($ReleasePreflight) {
            if ($releaseBlockers.Count -eq 0) {
                Write-Host "`nRelease Pre-Flight: PASSED" -ForegroundColor Green
            }
            else {
                Write-Host "`nRelease Pre-Flight: BLOCKED ($($releaseBlockers.Count) blocker(s))" -ForegroundColor Red
                foreach ($b in $releaseBlockers) { Write-Host "  ! $b" -ForegroundColor Red }
            }
        }
    }

    if ($ReleasePreflight -and $releaseBlockers.Count -gt 0) {
        exit 1
    }
}
finally {
    Pop-Location
}
