<#
.SYNOPSIS
    Durable on-demand CPU, UI responsiveness & managed memory profiling harness for WindPark.

.DESCRIPTION
    Orchestrates Microsoft's official .NET diagnostics CLIs (dotnet-trace, dotnet-counters,
    dotnet-gcdump) against a live or newly launched WindPark instance and runs
    tools/perf/analyze_perf.py to emit compact, PII-sanitized, agent-ready reports
    (summary.md + report.json) under gitignored dist/perf-reports/.

    Adjust -DurationSeconds to control how long the capture runs (useful when you need
    extra time to manually execute a UI/gameplay sequence inside WindPark).

.EXAMPLE
    .\tools\Profile-WindPark.ps1 -Mode Attach -DurationSeconds 45 -WaitForEnter -Note "Opening Mimic + Sensor Matrix on Nebraska save"
    Waits for Enter so you can prepare WindPark, then captures 45s of CPU stacks and runtime counters.

.EXAMPLE
    .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 100 -Mimic -DurationSeconds 20 -Label "mimic-100x-baseline"
    Builds Release (unless -NoBuild), runs the 48-turbine speed-locked Mimic stress test for 20s, closes cleanly, and writes summary.md + report.json.

.EXAMPLE
    .\tools\Profile-WindPark.ps1 -Mode Attach -DurationSeconds 60 -MemoryDiff -WaitForEnter -Note "Open and close 5 consoles to check for leaks"
    Captures before/after dotnet-gcdump heap snapshots across a 60s manual sequence and reports top growing retained types.

.EXAMPLE
    .\tools\Profile-WindPark.ps1 -Mode Launch -LoadSlot slot-1 -Speed 50 -DurationSeconds 25 -Label "slot1-50x-baseline"
    Launches WindPark directly into save slot-1 (read-only, zero save mutation) at 50x speed, captures CPU stacks + System.Runtime + WindPark-Perf counters, and exits cleanly.

.EXAMPLE
    .\tools\Profile-WindPark.ps1 -Mode Compare -Before dist/perf-reports/<before> -After dist/perf-reports/<after>
    Prints and saves a side-by-side Before vs. After Markdown + JSON performance delta report.
#>
[CmdletBinding()]
param(
    [ValidateSet("Attach", "Launch", "Stress", "Compare")]
    [string]$Mode = "Attach",

    # Adjustable capture length in seconds: increase this when manually performing a longer sequence in WindPark.
    [ValidateRange(5, 3600)]
    [int]$DurationSeconds = 25,

    # Warmup wait after launching WindPark before profiling starts (Launch / Stress modes).
    [ValidateRange(1, 120)]
    [int]$WarmupSeconds = 5,

    # Optional explicit PID for -Mode Attach (auto-discovers running 'WindPark' process when 0).
    [int]$TargetPid = 0,

    # Friendly run label used in folder naming and summary.md header.
    [string]$Label = "",

    # Freeform description of what scenario or manual actions you performed during the capture.
    [string]$Note = "",

    # Stress / Launch mode parameters (--stress-test locks requested speed without alarm auto-slowdown).
    [ValidateSet(1, 10, 50, 100)]
    [int]$Speed = 100,
    [ValidateSet("Phased", "Steady")]
    [string]$StressProfile = "Phased",
    [switch]$Mimic,
    [string]$Seed = "",

    # Dev-only reproducible save-slot launch target for -Mode Launch (read-only; passes --load-slot=<id>).
    [string]$LoadSlot = "",

    # Optional build configuration and extra CLI arguments for -Mode Launch.
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$AppArgs = "",
    [switch]$NoBuild,
    [switch]$KeepOpen,

    # Pause and wait for the developer to press Enter before starting the capture timer.
    [switch]$WaitForEnter,

    # Managed heap capture switches.
    [switch]$IncludeMemory,
    [switch]$MemoryDiff,
    [switch]$NoMemoryDiff,

    # Output root (defaults to gitignored dist/perf-reports) or explicit directory.
    [string]$OutDir = "",
    [switch]$DiscardRaw,

    # Compare mode inputs.
    [string]$Before = "",
    [string]$After = "",
    [string]$CompareOut = "",

    # Automatically restore local manifest tools or install missing global diagnostic tools.
    [switch]$InstallTools
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$AnalyzerScript = Join-Path $RepoRoot "tools\perf\analyze_perf.py"
$AppProject = Join-Path $RepoRoot "src\app\WindPark.App.csproj"
$AppExe = Join-Path $RepoRoot "src\app\bin\$Configuration\net10.0-windows\WindPark.exe"
$DotnetToolsDir = Join-Path $env:USERPROFILE ".dotnet\tools"
$LocalToolManifest = Join-Path $RepoRoot ".config\dotnet-tools.json"
$script:LocalToolsRestored = $false
$script:LocalToolsAvailable = $false

function Format-TraceDuration {
    param([int]$Seconds)
    $ts = [TimeSpan]::FromSeconds($Seconds)
    return "{0:D2}:{1:D2}:{2:D2}:{3:D2}" -f $ts.Days, $ts.Hours, $ts.Minutes, $ts.Seconds
}

function Ensure-LocalToolManifestRestored {
    if ($script:LocalToolsRestored) {
        return $script:LocalToolsAvailable
    }
    $script:LocalToolsRestored = $true
    if (-not (Test-Path $LocalToolManifest)) {
        $script:LocalToolsAvailable = $false
        return $false
    }

    Push-Location $RepoRoot
    try {
        $null = & dotnet tool list 2>$null
        if ($LASTEXITCODE -eq 0) {
            # Attempt lazy local restore so repo-pinned versions are always ready without polluting global PATH.
            & dotnet tool restore --verbosity quiet 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) {
                $script:LocalToolsAvailable = $true
                return $true
            }
        }
    }
    catch {
        $script:LocalToolsAvailable = $false
    }
    finally {
        Pop-Location
    }

    $script:LocalToolsAvailable = $false
    return $false
}

function Resolve-DiagnosticTool {
    param(
        [string]$ToolName,
        [switch]$AllowInstall
    )
    if (Ensure-LocalToolManifestRestored) {
        return @{
            FilePath   = "dotnet"
            PrefixArgs = @("tool", "run", $ToolName, "--")
            Display    = "dotnet tool run $ToolName"
        }
    }

    $exeName = "$ToolName.exe"
    $inToolsDir = Join-Path $DotnetToolsDir $exeName
    if (Test-Path $inToolsDir) {
        return @{
            FilePath   = $inToolsDir
            PrefixArgs = @()
            Display    = $inToolsDir
        }
    }
    $cmd = Get-Command $ToolName -ErrorAction SilentlyContinue
    if ($cmd) {
        return @{
            FilePath   = $cmd.Source
            PrefixArgs = @()
            Display    = $cmd.Source
        }
    }
    if ($AllowInstall) {
        Write-Host "==> Installing global .NET diagnostic tool '$ToolName'..." -ForegroundColor Yellow
        & dotnet tool install -g $ToolName
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to install '$ToolName' (exit code $LASTEXITCODE)."
        }
        if (Test-Path $inToolsDir) {
            return @{
                FilePath   = $inToolsDir
                PrefixArgs = @()
                Display    = $inToolsDir
            }
        }
    }
    throw @"
Required .NET diagnostic tool '$ToolName' was not found via .config/dotnet-tools.json or '$DotnetToolsDir'.
Run 'dotnet tool restore' from the repo root, or install the official Microsoft tools globally:
  dotnet tool install -g dotnet-trace
  dotnet tool install -g dotnet-counters
  dotnet tool install -g dotnet-gcdump
"@
}

function Invoke-DiagnosticTool {
    param(
        [hashtable]$Tool,
        [string[]]$Arguments
    )
    $allArgs = @($Tool.PrefixArgs) + @($Arguments)
    Push-Location $RepoRoot
    try {
        & $Tool.FilePath @allArgs | Out-Host
        return $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
}

function Invoke-PythonAnalyzer {
    param([string[]]$ScriptArgs)
    $uvCmd = Get-Command "uv" -ErrorAction SilentlyContinue
    if ($uvCmd) {
        & uv run $AnalyzerScript @ScriptArgs
    }
    else {
        & python $AnalyzerScript @ScriptArgs
    }
    if ($LASTEXITCODE -ne 0) {
        throw "analyze_perf.py failed with exit code $LASTEXITCODE."
    }
}

function Capture-GcDump {
    param(
        [hashtable]$GcDumpTool,
        [int]$ProcessId,
        [string]$DumpPath,
        [string]$TextPath
    )
    Write-Host "==> Capturing managed heap dump: $(Split-Path -Leaf $DumpPath)" -ForegroundColor Cyan
    $rc = Invoke-DiagnosticTool -Tool $GcDumpTool -Arguments @("collect", "-p", "$ProcessId", "-o", $DumpPath)
    if ($rc -ne 0) {
        throw "dotnet-gcdump collect failed with exit code $rc."
    }
    $reportArgs = @($GcDumpTool.PrefixArgs) + @("report", $DumpPath)
    Push-Location $RepoRoot
    try {
        & $GcDumpTool.FilePath @reportArgs | Out-File -FilePath $TextPath -Encoding utf8
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet-gcdump report failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }
}

# Handle -Mode Compare immediately (no .NET diagnostic tools required).
if ($Mode -eq "Compare") {
    if ([string]::IsNullOrWhiteSpace($Before) -or [string]::IsNullOrWhiteSpace($After)) {
        throw "-Mode Compare requires both -Before <dirOrReportJson> and -After <dirOrReportJson>."
    }
    $cmpArgs = @("compare", "--before", $Before, "--after", $After)
    if (-not [string]::IsNullOrWhiteSpace($CompareOut)) {
        $cmpArgs += @("--out", $CompareOut)
    }
    Invoke-PythonAnalyzer -ScriptArgs $cmpArgs
    exit 0
}

# Resolve required diagnostic tools.
$effectiveMemoryDiff = $MemoryDiff -or (($Mode -eq "Stress") -and (-not $NoMemoryDiff))
$TraceTool = Resolve-DiagnosticTool -ToolName "dotnet-trace" -AllowInstall:$InstallTools
$CountersTool = Resolve-DiagnosticTool -ToolName "dotnet-counters" -AllowInstall:$InstallTools
$GcDumpTool = $null
if ($IncludeMemory -or $effectiveMemoryDiff) {
    $GcDumpTool = Resolve-DiagnosticTool -ToolName "dotnet-gcdump" -AllowInstall:$InstallTools
}

# Resolve git commit SHA for report metadata.
$GitCommit = "unknown"
try {
    $sha = (& git -C $RepoRoot rev-parse --short=12 HEAD 2>$null)
    if ($LASTEXITCODE -eq 0 -and $sha) {
        $GitCommit = ($sha | Select-Object -First 1).Trim()
    }
}
catch {
    $GitCommit = "unknown"
}

# Build default run label & output folder under gitignored dist/perf-reports/.
if ([string]::IsNullOrWhiteSpace($Label)) {
    if ($Mode -eq "Stress") {
        $mimicSuffix = if ($Mimic) { "-mimic" } else { "" }
        $Label = "stress-$($StressProfile.ToLowerInvariant())-${Speed}x${mimicSuffix}-${DurationSeconds}s"
    }
    elseif ($Mode -eq "Launch" -and (-not [string]::IsNullOrWhiteSpace($LoadSlot))) {
        $speedSuffix = if ($PSBoundParameters.ContainsKey("Speed")) { "-${Speed}x" } else { "" }
        $Label = "slot-${LoadSlot}${speedSuffix}-${DurationSeconds}s"
    }
    else {
        $Label = "$($Mode.ToLowerInvariant())-${DurationSeconds}s"
    }
}
$safeLabel = ($Label -replace '[^A-Za-z0-9._-]', '-')
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $ReportDir = Join-Path $RepoRoot "dist\perf-reports\${timestamp}_${safeLabel}"
}
else {
    $ReportDir = if ([System.IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $RepoRoot $OutDir }
}
New-Item -ItemType Directory -Force -Path $ReportDir | Out-Null

$launchedProc = $null
$launchStopwatch = $null
$effectiveWarmup = $WarmupSeconds
$stressReportDir = Join-Path $ReportDir "stress-report"

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark Performance Profiling Harness" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Mode            : $Mode"
Write-Host "  Capture Length  : $DurationSeconds seconds"
Write-Host "  Label           : $Label"
Write-Host "  Git Commit      : $GitCommit"
Write-Host "  Memory Capture  : $(if ($effectiveMemoryDiff) { 'Before + After Heap Diff' } elseif ($IncludeMemory) { 'End-of-Run Heap Snapshot' } else { 'Counters Only' })"
if ($Mode -eq "Stress") {
    Write-Host "  Stress Profile  : $StressProfile"
    Write-Host "  Window Leak Chk : $(if ($effectiveMemoryDiff) { 'Enabled (dotnet-gcdump before/after)' } else { 'Open-window counter only' })"
}
Write-Host "  Output Folder   : $ReportDir"
if (-not [string]::IsNullOrWhiteSpace($Note)) {
    Write-Host "  Developer Note  : $Note"
}
Write-Host ""

try {
    if ($Mode -eq "Attach") {
        if ($TargetPid -le 0) {
            $procs = @(Get-Process -Name "WindPark" -ErrorAction SilentlyContinue)
            if ($procs.Count -eq 0) {
                throw "No running 'WindPark' process found. Launch WindPark first, pass -TargetPid <id>, or use -Mode Launch / -Mode Stress."
            }
            $TargetPid = $procs[0].Id
        }
        else {
            $null = Get-Process -Id $TargetPid -ErrorAction Stop
        }
        Write-Host "==> Attached target: WindPark (PID=$TargetPid)" -ForegroundColor Cyan
    }
    else {
        if (-not $NoBuild) {
            Write-Host "==> Building WindPark ($Configuration)..." -ForegroundColor Cyan
            & dotnet build $AppProject -c $Configuration --nologo
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet build failed with exit code $LASTEXITCODE."
            }
        }
        if (-not (Test-Path $AppExe)) {
            throw "WindPark executable not found at '$AppExe'. Re-run without -NoBuild."
        }

        $launchArgParts = @("--start-muted")
        if ($Mode -eq "Stress") {
            New-Item -ItemType Directory -Force -Path $stressReportDir | Out-Null
            $effectiveWarmup = $WarmupSeconds + $(if ($effectiveMemoryDiff) { 3 } else { 0 })
            $launchArgParts += "--stress-test"
            $launchArgParts += "--stress-profile"
            $launchArgParts += $StressProfile.ToLowerInvariant()
            $launchArgParts += "--stress-duration"
            $launchArgParts += "$DurationSeconds"
            $launchArgParts += "--stress-warmup"
            $launchArgParts += "$effectiveWarmup"
            $launchArgParts += "--speed"
            $launchArgParts += "$Speed"
            if ($Mimic) {
                $launchArgParts += "--stress-mimic"
            }
            if (-not [string]::IsNullOrWhiteSpace($Seed)) {
                $launchArgParts += "--seed"
                $launchArgParts += $Seed
            }
            $launchArgParts += "--out"
            $launchArgParts += "`"$stressReportDir`""
        }
        elseif ($Mode -eq "Launch") {
            if (-not [string]::IsNullOrWhiteSpace($LoadSlot)) {
                $launchArgParts += "--load-slot=$LoadSlot"
            }
            if ($PSBoundParameters.ContainsKey("Speed")) {
                $launchArgParts += "--speed"
                $launchArgParts += "$Speed"
            }
            if ($Mimic) {
                $launchArgParts += "--stress-mimic"
            }
        }
        if (-not [string]::IsNullOrWhiteSpace($AppArgs)) {
            $launchArgParts += $AppArgs
        }

        $joinedArgs = $launchArgParts -join " "
        Write-Host "==> Launching WindPark.exe $joinedArgs" -ForegroundColor Cyan
        $launchStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
        if ([string]::IsNullOrWhiteSpace($joinedArgs)) {
            $launchedProc = Start-Process -FilePath $AppExe -PassThru
        }
        else {
            $launchedProc = Start-Process -FilePath $AppExe -ArgumentList $joinedArgs -PassThru
        }

        if ($WaitForEnter) {
            Write-Host "==> WindPark launched (PID=$($launchedProc.Id)). Prepare your save/windows, then press Enter to start the ${DurationSeconds}s capture..." -ForegroundColor Yellow
            $null = Read-Host
        }
        else {
            Write-Host "==> Waiting ${WarmupSeconds}s for WindPark startup hydration (PID=$($launchedProc.Id))..." -ForegroundColor DarkGray
            Start-Sleep -Seconds $WarmupSeconds
        }

        if ($launchedProc.HasExited) {
            throw "WindPark exited prematurely with code $($launchedProc.ExitCode)."
        }
        $TargetPid = $launchedProc.Id
    }

    if ($Mode -eq "Attach" -and $WaitForEnter) {
        Write-Host "==> Ready to profile WindPark (PID=$TargetPid) for ${DurationSeconds}s. Press Enter to start the capture timer..." -ForegroundColor Yellow
        $null = Read-Host
    }

    if ($effectiveMemoryDiff) {
        Capture-GcDump -GcDumpTool $GcDumpTool -ProcessId $TargetPid `
            -DumpPath (Join-Path $ReportDir "mem-before.gcdump") `
            -TextPath (Join-Path $ReportDir "mem-before.gcdump.txt")
    }

    if (($Mode -eq "Stress") -and (-not $WaitForEnter) -and ($null -ne $launchStopwatch)) {
        $remainingWarmupSec = $effectiveWarmup - $launchStopwatch.Elapsed.TotalSeconds
        if ($remainingWarmupSec -gt 0.05) {
            Start-Sleep -Milliseconds ([int][Math]::Ceiling($remainingWarmupSec * 1000))
        }
    }

    $durationFormatted = Format-TraceDuration -Seconds $DurationSeconds
    $countersPath = Join-Path $ReportDir "counters.json"
    $nettracePath = Join-Path $ReportDir "trace.nettrace"

    Write-Host "==> Capturing CPU stacks + System.Runtime & WindPark-Perf counters for ${DurationSeconds}s..." -ForegroundColor Green

    $countersPrefix = if ($CountersTool.PrefixArgs.Count -gt 0) { ($CountersTool.PrefixArgs -join " ") + " " } else { "" }
    $countersArgLine = "${countersPrefix}collect -p $TargetPid --counters System.Runtime,WindPark-Perf --duration $durationFormatted --refresh-interval 1 --format json -o `"$countersPath`""
    $countersProc = Start-Process -FilePath $CountersTool.FilePath -ArgumentList $countersArgLine -WorkingDirectory $RepoRoot -NoNewWindow -PassThru
    $null = $countersProc.Handle

    $traceRc = Invoke-DiagnosticTool -Tool $TraceTool -Arguments @("collect", "--process-id", "$TargetPid", "--duration", $durationFormatted, "--format", "NetTrace", "-o", $nettracePath)
    if ($traceRc -ne 0) {
        throw "dotnet-trace collect failed with exit code $traceRc."
    }

    $countersProc.WaitForExit()
    if ($null -ne $countersProc.ExitCode -and $countersProc.ExitCode -ne 0) {
        Write-Warning "dotnet-counters exited with code $($countersProc.ExitCode)."
    }

    Write-Host "==> Converting trace.nettrace to Speedscope JSON for analysis..." -ForegroundColor Cyan
    $convertRc = Invoke-DiagnosticTool -Tool $TraceTool -Arguments @("convert", $nettracePath, "--format", "Speedscope")
    if ($convertRc -ne 0) {
        throw "dotnet-trace convert failed with exit code $convertRc."
    }

    if ($effectiveMemoryDiff) {
        Capture-GcDump -GcDumpTool $GcDumpTool -ProcessId $TargetPid `
            -DumpPath (Join-Path $ReportDir "mem-after.gcdump") `
            -TextPath (Join-Path $ReportDir "mem-after.gcdump.txt")
    }
    elseif ($IncludeMemory) {
        Capture-GcDump -GcDumpTool $GcDumpTool -ProcessId $TargetPid `
            -DumpPath (Join-Path $ReportDir "mem.gcdump") `
            -TextPath (Join-Path $ReportDir "mem.gcdump.txt")
    }
}
finally {
    if ($launchedProc -and (-not $KeepOpen) -and (-not $launchedProc.HasExited)) {
        Write-Host "==> Closing launched WindPark instance cleanly (flushing stress report if active)..." -ForegroundColor DarkGray
        $null = $launchedProc.CloseMainWindow()
        if (-not $launchedProc.WaitForExit(5000)) {
            $launchedProc.Kill()
        }
        Start-Sleep -Milliseconds 500
    }
}

Write-Host "==> Analyzing capture into agent-ready summary.md and report.json..." -ForegroundColor Cyan
$analyzeArgs = @(
    "analyze",
    "--dir", $ReportDir,
    "--duration", "$DurationSeconds",
    "--mode", $Mode,
    "--label", $Label,
    "--git-commit", $GitCommit
)
if (-not [string]::IsNullOrWhiteSpace($Note)) {
    $analyzeArgs += @("--note", $Note)
}
Invoke-PythonAnalyzer -ScriptArgs $analyzeArgs

if ($DiscardRaw) {
    Get-ChildItem -Path $ReportDir -Include "*.nettrace", "*.gcdump" -File -ErrorAction SilentlyContinue | Remove-Item -Force
}

$summaryFile = Join-Path $ReportDir "summary.md"
Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " Capture Complete!" -ForegroundColor Green
Write-Host "  Summary (for AI agent) : $summaryFile"
Write-Host "  Machine JSON           : $(Join-Path $ReportDir 'report.json')"
Write-Host "  Compare next run with  : powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Compare -Before `"$ReportDir`" -After <newDir>"
Write-Host "============================================================" -ForegroundColor Green
Write-Host ""
Get-Content -Path $summaryFile -Encoding UTF8 | Select-Object -First 45
