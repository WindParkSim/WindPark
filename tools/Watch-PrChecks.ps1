<#
.SYNOPSIS
    Deterministically watches GitHub Pull Request CI checks and exits cleanly on pass, fail, or timeout.

.DESCRIPTION
    Designed for WindPark's non-blocking background PR verification loop (run with WaitMsBeforeAsync=500)
    or direct CLI use. Resolves the open PR for the current branch when -PrNumber is omitted, waits
    through an initial startup grace period so GitHub Actions workflows can register required checks,
    and polls quietly until all required checks pass, a check fails, the PR closes/merges, or timeout
    is reached.

    Exit codes:
      0 = All required checks passed (or PR already MERGED)
      1 = One or more checks failed/canceled, or required checks never registered after grace period
      2 = Timed out before checks finished
      3 = PR was CLOSED without merging
      4 = Transient GitHub CLI / API failure threshold exceeded (or PR resolution failed)
      8 = Checks still pending (only returned when -Once is specified)

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/Watch-PrChecks.ps1 -FailFast
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/Watch-PrChecks.ps1 -PrNumber 44 -Once
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/Watch-PrChecks.ps1 -PrNumber 44 -Once -Json
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/Watch-PrChecks.ps1 -PrNumber 45 -RequiredChecks @()
#>
[CmdletBinding()]
param(
    [int]$PrNumber = 0,
    [int]$PollIntervalSeconds = 15,
    [int]$StartupGraceSeconds = 60,
    [int]$TimeoutSeconds = 1800,
    [string[]]$RequiredChecks = @("validate", "build-and-test", "Analyze (csharp)", "Analyze (python)"),
    [switch]$FailFast,
    [switch]$Once,
    [switch]$Json
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ($PollIntervalSeconds -lt 5) {
    $PollIntervalSeconds = 5
}
if ($StartupGraceSeconds -lt 0) {
    $StartupGraceSeconds = 0
}
if ($TimeoutSeconds -lt 10) {
    $TimeoutSeconds = 10
}

# Normalize RequiredChecks so empty strings are dropped cleanly
$requiredList = @()
if ($null -ne $RequiredChecks) {
    foreach ($req in $RequiredChecks) {
        if (-not [string]::IsNullOrWhiteSpace($req)) {
            $requiredList += $req.Trim()
        }
    }
}

function Invoke-GhCapture {
    param([string[]]$GhArgs)
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $raw = & gh @GhArgs 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prevPref
    }
    $stdoutLines = @()
    $stderrLines = @()
    foreach ($item in @($raw)) {
        if ($item -is [System.Management.Automation.ErrorRecord]) {
            $stderrLines += $item.ToString()
        }
        elseif ($null -ne $item) {
            $stdoutLines += "$item"
        }
    }
    return [PSCustomObject]@{
        ExitCode = $exitCode
        StdOut   = ($stdoutLines -join [Environment]::NewLine).Trim()
        StdErr   = ($stderrLines -join [Environment]::NewLine).Trim()
    }
}

function Get-RunIdFromLink {
    param([string]$Link)
    if ([string]::IsNullOrWhiteSpace($Link)) { return "" }
    if ($Link -match '/actions/runs/(\d+)') {
        return $Matches[1]
    }
    return ""
}

function Format-Elapsed {
    param([double]$Seconds)
    $ts = [TimeSpan]::FromSeconds([Math]::Max(0, [Math]::Round($Seconds)))
    if ($ts.TotalHours -ge 1) {
        return ("{0}h {1}m {2}s" -f [int]$ts.TotalHours, $ts.Minutes, $ts.Seconds)
    }
    if ($ts.TotalMinutes -ge 1) {
        return ("{0}m {1}s" -f $ts.Minutes, $ts.Seconds)
    }
    return ("{0}s" -f $ts.Seconds)
}

function Write-ResultAndExit {
    param(
        [int]$ExitCode,
        [string]$Status,
        [string]$Message,
        [object]$PrInfo,
        [object[]]$PassedChecks,
        [object[]]$FailedChecks,
        [object[]]$PendingChecks,
        [string[]]$MissingRequired,
        [double]$ElapsedSeconds
    )

    $passedArr = @($PassedChecks)
    $failedArr = @($FailedChecks)
    $pendingArr = @($PendingChecks)
    $missingArr = @($MissingRequired)

    $prNum = if ($null -ne $PrInfo) { [int]$PrInfo.number } else { $PrNumber }
    $prUrl = if ($null -ne $PrInfo -and $null -ne $PrInfo.url) { "$($PrInfo.url)" } else { "" }
    $prState = if ($null -ne $PrInfo -and $null -ne $PrInfo.state) { "$($PrInfo.state)" } else { "" }
    $prTitle = if ($null -ne $PrInfo -and $null -ne $PrInfo.title) { "$($PrInfo.title)" } else { "" }
    $headSha = if ($null -ne $PrInfo -and $null -ne $PrInfo.headRefOid -and "$($PrInfo.headRefOid)".Length -ge 7) { "$($PrInfo.headRefOid)".Substring(0, 7) } else { "" }
    $mergeable = if ($null -ne $PrInfo -and $null -ne $PrInfo.mergeable) { "$($PrInfo.mergeable)" } else { "" }
    $mergeState = if ($null -ne $PrInfo -and $null -ne $PrInfo.mergeStateStatus) { "$($PrInfo.mergeStateStatus)" } else { "" }

    if ($Json) {
        $payload = [PSCustomObject]@{
            prNumber         = $prNum
            title            = $prTitle
            url              = $prUrl
            prState          = $prState
            headSha          = $headSha
            mergeable        = $mergeable
            mergeStateStatus = $mergeState
            status           = $Status
            exitCode         = $ExitCode
            message          = $Message
            elapsedSeconds   = [Math]::Round($ElapsedSeconds, 1)
            counts           = [PSCustomObject]@{
                passed  = $passedArr.Count
                failed  = $failedArr.Count
                pending = $pendingArr.Count
                missing = $missingArr.Count
            }
            failedChecks     = @($failedArr | ForEach-Object {
                $rid = Get-RunIdFromLink "$($_.link)"
                [PSCustomObject]@{
                    name     = "$($_.name)"
                    workflow = "$($_.workflow)"
                    state    = "$($_.state)"
                    bucket   = "$($_.bucket)"
                    link     = "$($_.link)"
                    runId    = $rid
                }
            })
            pendingChecks    = @($pendingArr | ForEach-Object {
                [PSCustomObject]@{
                    name     = "$($_.name)"
                    workflow = "$($_.workflow)"
                    state    = "$($_.state)"
                    bucket   = "$($_.bucket)"
                }
            })
            missingRequired  = $missingArr
        }
        Write-Output ($payload | ConvertTo-Json -Depth 6)
        exit $ExitCode
    }

    $elapsedText = Format-Elapsed $ElapsedSeconds
    Write-Output "=== PR #$prNum CI Watcher: $Status ($elapsedText) ==="
    if (-not [string]::IsNullOrWhiteSpace($prTitle)) {
        Write-Output "PR      : #$prNum — $prTitle"
    }
    if (-not [string]::IsNullOrWhiteSpace($prUrl)) {
        Write-Output "URL     : $prUrl"
    }
    if (-not [string]::IsNullOrWhiteSpace($prState)) {
        $meta = "State=$prState"
        if (-not [string]::IsNullOrWhiteSpace($headSha)) { $meta += "  Head=$headSha" }
        if (-not [string]::IsNullOrWhiteSpace($mergeable)) { $meta += "  Mergeable=$mergeable" }
        if (-not [string]::IsNullOrWhiteSpace($mergeState)) { $meta += "  MergeState=$mergeState" }
        Write-Output "Status  : $meta"
    }
    Write-Output ("Counts  : {0} passed, {1} failed, {2} pending, {3} missing required" -f $passedArr.Count, $failedArr.Count, $pendingArr.Count, $missingArr.Count)
    Write-Output "Summary : $Message"

    if ($failedArr.Count -gt 0) {
        Write-Output "Failed Checks:"
        foreach ($chk in $failedArr) {
            $wf = if (-not [string]::IsNullOrWhiteSpace("$($chk.workflow)")) { " [$($chk.workflow)]" } else { "" }
            $lnk = "$($chk.link)"
            $rid = Get-RunIdFromLink $lnk
            Write-Output ("  - {0}{1}: {2} ({3})" -f $chk.name, $wf, $chk.state, $lnk)
            if (-not [string]::IsNullOrWhiteSpace($rid)) {
                Write-Output ("    Logs: gh run view {0} --log-failed" -f $rid)
            }
        }
    }

    if ($missingArr.Count -gt 0) {
        Write-Output ("Missing Required Checks: {0}" -f ($missingArr -join ", "))
    }

    if ($pendingArr.Count -gt 0) {
        Write-Output "Pending Checks:"
        foreach ($chk in $pendingArr) {
            $wf = if (-not [string]::IsNullOrWhiteSpace("$($chk.workflow)")) { " [$($chk.workflow)]" } else { "" }
            Write-Output ("  - {0}{1}: {2}" -f $chk.name, $wf, $chk.state)
        }
    }

    exit $ExitCode
}

# Verify gh CLI exists
if ($null -eq (Get-Command gh -ErrorAction SilentlyContinue)) {
    Write-ResultAndExit -ExitCode 4 -Status "ERROR" -Message "GitHub CLI ('gh') not found on PATH." -PrInfo $null -PassedChecks @() -FailedChecks @() -PendingChecks @() -MissingRequired @() -ElapsedSeconds 0
}

# Auto-resolve PR number from current branch if omitted
if ($PrNumber -le 0) {
    $resolveRes = Invoke-GhCapture @("pr", "view", "--json", "number", "-q", ".number")
    $parsedPr = 0
    if ($resolveRes.ExitCode -ne 0 -or -not [int]::TryParse($resolveRes.StdOut, [ref]$parsedPr) -or $parsedPr -le 0) {
        $errDetail = if (-not [string]::IsNullOrWhiteSpace($resolveRes.StdErr)) { $resolveRes.StdErr } else { $resolveRes.StdOut }
        Write-ResultAndExit -ExitCode 4 -Status "ERROR" -Message "Could not resolve an open PR for the current branch: $errDetail" -PrInfo $null -PassedChecks @() -FailedChecks @() -PendingChecks @() -MissingRequired @() -ElapsedSeconds 0
    }
    $PrNumber = $parsedPr
}

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$consecutiveErrors = 0
$maxConsecutiveErrors = 3

if (-not $Json) {
    $modeNote = if ($Once) { "single-shot" } elseif ($FailFast) { "poll ${PollIntervalSeconds}s, fail-fast, timeout ${TimeoutSeconds}s" } else { "poll ${PollIntervalSeconds}s, timeout ${TimeoutSeconds}s" }
    Write-Output "Watching PR #$PrNumber checks ($modeNote)..."
}

while ($true) {
    $elapsed = $stopwatch.Elapsed.TotalSeconds

    $prRes = Invoke-GhCapture @("pr", "view", "$PrNumber", "--json", "number,title,url,state,mergeable,mergeStateStatus,headRefOid")
    if ($prRes.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($prRes.StdOut)) {
        $consecutiveErrors++
        $errMsg = if (-not [string]::IsNullOrWhiteSpace($prRes.StdErr)) { $prRes.StdErr } else { $prRes.StdOut }
        if ($Once -or $consecutiveErrors -ge $maxConsecutiveErrors) {
            Write-ResultAndExit -ExitCode 4 -Status "ERROR" -Message "Failed to query PR #$PrNumber after $consecutiveErrors attempt(s): $errMsg" -PrInfo $null -PassedChecks @() -FailedChecks @() -PendingChecks @() -MissingRequired @() -ElapsedSeconds $elapsed
        }
        Start-Sleep -Seconds $PollIntervalSeconds
        continue
    }

    try {
        $prInfo = $prRes.StdOut | ConvertFrom-Json
    }
    catch {
        $consecutiveErrors++
        if ($Once -or $consecutiveErrors -ge $maxConsecutiveErrors) {
            Write-ResultAndExit -ExitCode 4 -Status "ERROR" -Message "Failed to parse PR #$PrNumber JSON response: $($_.Exception.Message)" -PrInfo $null -PassedChecks @() -FailedChecks @() -PendingChecks @() -MissingRequired @() -ElapsedSeconds $elapsed
        }
        Start-Sleep -Seconds $PollIntervalSeconds
        continue
    }

    $checksRes = Invoke-GhCapture @("pr", "checks", "$PrNumber", "--json", "name,state,bucket,link,workflow")
    $combinedErr = "$($checksRes.StdErr) $($checksRes.StdOut)"
    $checks = @()
    $checksOk = $false

    if ($checksRes.ExitCode -in @(0, 1, 8) -and -not [string]::IsNullOrWhiteSpace($checksRes.StdOut) -and $checksRes.StdOut.TrimStart().StartsWith("[")) {
        try {
            $parsedChecks = $checksRes.StdOut | ConvertFrom-Json
            $checks = @($parsedChecks)
            $checksOk = $true
        }
        catch {
            $checksOk = $false
        }
    }
    elseif ($combinedErr -match "no checks reported") {
        $checks = @()
        $checksOk = $true
    }

    if (-not $checksOk) {
        $consecutiveErrors++
        $errMsg = if (-not [string]::IsNullOrWhiteSpace($checksRes.StdErr)) { $checksRes.StdErr } else { $checksRes.StdOut }
        if ($Once -or $consecutiveErrors -ge $maxConsecutiveErrors) {
            Write-ResultAndExit -ExitCode 4 -Status "ERROR" -Message "Failed to query checks for PR #$PrNumber after $consecutiveErrors attempt(s): $errMsg" -PrInfo $prInfo -PassedChecks @() -FailedChecks @() -PendingChecks @() -MissingRequired @() -ElapsedSeconds $elapsed
        }
        Start-Sleep -Seconds $PollIntervalSeconds
        continue
    }

    $consecutiveErrors = 0

    $passed = @()
    $failed = @()
    $pending = @()
    foreach ($c in $checks) {
        $bucket = "$($c.bucket)".ToLowerInvariant()
        switch ($bucket) {
            "pass"     { $passed += $c }
            "skipping" { $passed += $c }
            "fail"     { $failed += $c }
            "cancel"   { $failed += $c }
            default    { $pending += $c }
        }
    }

    $missingRequired = @()
    foreach ($reqName in $requiredList) {
        $found = $false
        foreach ($c in $checks) {
            if ("$($c.name)" -eq $reqName) {
                $found = $true
                break
            }
        }
        if (-not $found) {
            $missingRequired += $reqName
        }
    }

    $prState = "$($prInfo.state)".ToUpperInvariant()
    if ($prState -eq "MERGED") {
        Write-ResultAndExit -ExitCode 0 -Status "MERGED" -Message "PR #$PrNumber is already merged." -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired @() -ElapsedSeconds $elapsed
    }
    if ($prState -eq "CLOSED") {
        Write-ResultAndExit -ExitCode 3 -Status "CLOSED" -Message "PR #$PrNumber was closed without merging." -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired $missingRequired -ElapsedSeconds $elapsed
    }

    # Check failure exit conditions
    if ($failed.Count -gt 0 -and ($FailFast -or $pending.Count -eq 0 -or $Once)) {
        $msg = if ($FailFast -and $pending.Count -gt 0) {
            "$($failed.Count) check(s) failed (fail-fast triggered while $($pending.Count) check(s) still pending)."
        }
        else {
            "$($failed.Count) check(s) failed."
        }
        Write-ResultAndExit -ExitCode 1 -Status "FAILED" -Message $msg -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired $missingRequired -ElapsedSeconds $elapsed
    }

    # Determine if all expected checks are present and complete
    $hasEnoughChecks = if ($requiredList.Count -gt 0) { $missingRequired.Count -eq 0 } else { $checks.Count -gt 0 }
    if ($pending.Count -eq 0 -and $failed.Count -eq 0 -and $hasEnoughChecks) {
        $mergeState = "$($prInfo.mergeStateStatus)"
        $summary = if (-not [string]::IsNullOrWhiteSpace($mergeState)) {
            "All $($passed.Count) check(s) passed (mergeStateStatus=$mergeState). Ready for user-approved merge."
        }
        else {
            "All $($passed.Count) check(s) passed. Ready for user-approved merge."
        }
        Write-ResultAndExit -ExitCode 0 -Status "PASSED" -Message $summary -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired @() -ElapsedSeconds $elapsed
    }

    # Handle missing required checks after startup grace window (when nothing is pending)
    if ($pending.Count -eq 0 -and $failed.Count -eq 0 -and -not $hasEnoughChecks) {
        if (-not $Once -and $elapsed -ge $StartupGraceSeconds) {
            $missingMsg = if ($requiredList.Count -gt 0) {
                "No pending checks remain, but required check(s) did not report after ${StartupGraceSeconds}s grace period."
            }
            else {
                "No checks reported on PR #$PrNumber after ${StartupGraceSeconds}s grace period."
            }
            Write-ResultAndExit -ExitCode 1 -Status "MISSING_CHECKS" -Message $missingMsg -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired $missingRequired -ElapsedSeconds $elapsed
        }
    }

    # Single-shot pending exit
    if ($Once) {
        $pendingMsg = "Checks still pending ($($pending.Count) pending, $($missingRequired.Count) required missing)."
        Write-ResultAndExit -ExitCode 8 -Status "PENDING" -Message $pendingMsg -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired $missingRequired -ElapsedSeconds $elapsed
    }

    # Hard timeout guard
    if ($elapsed -ge $TimeoutSeconds) {
        Write-ResultAndExit -ExitCode 2 -Status "TIMEOUT" -Message "Timed out after ${TimeoutSeconds}s with $($pending.Count) pending check(s) and $($missingRequired.Count) missing required check(s)." -PrInfo $prInfo -PassedChecks $passed -FailedChecks $failed -PendingChecks $pending -MissingRequired $missingRequired -ElapsedSeconds $elapsed
    }

    Start-Sleep -Seconds $PollIntervalSeconds
}
