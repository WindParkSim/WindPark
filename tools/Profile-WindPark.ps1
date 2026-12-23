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

    # Stress mode parameters (uses --stress-test which locks requested speed without alarm auto-slowdown).
    [ValidateSet(1, 10, 50, 100)]
    [int]$Speed = 100,
    [switch]$Mimic,
    [string]$Seed = "",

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

    # Output root (defaults to gitignored dist/perf-reports) or explicit directory.
    [string]$OutDir = "",
    [switch]$DiscardRaw,

    # Compare mode inputs.
    [string]$Before = "",
    [string]$After = "",
    [string]$CompareOut = "",

    # Automatically install missing global dotnet-trace / dotnet-counters / dotnet-gcdump tools.
    [switch]$InstallTools
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$AnalyzerScript = Join-Path $RepoRoot "tools\perf\analyze_perf.py"
$AppProject = Join-Path $RepoRoot "src\app\WindPark.App.csproj"
$AppExe = Join-Path $RepoRoot "src\app\bin\$Configuration\net10.0-windows\WindPark.exe"
$DotnetToolsDir = Join-Path $env:USERPROFILE ".dotnet\tools"

function Format-TraceDuration {
    param([int]$Seconds)
    $ts = [TimeSpan]::FromSeconds($Seconds)
    return "{0:D2}:{1:D2}:{2:D2}:{3:D2}" -f $ts.Days, $ts.Hours, $ts.Minutes, $ts.Seconds
}

function Resolve-DiagnosticTool {
    param(
        [string]$ToolName,
        [switch]$AllowInstall
    )
    $exeName = "$ToolName.exe"
    $inToolsDir = Join-Path $DotnetToolsDir $exeName
    if (Test-Path $inToolsDir) {
        return $inToolsDir
    }
    $cmd = Get-Command $ToolName -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }
    if ($AllowInstall) {
        Write-Host "==> Installing global .NET diagnostic tool '$ToolName'..." -ForegroundColor Yellow
        & dotnet tool install -g $ToolName
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to install '$ToolName' (exit code $LASTEXITCODE)."
        }
        if (Test-Path $inToolsDir) {
            return $inToolsDir
        }
    }
    throw @"
Required .NET diagnostic tool '$ToolName' was not found in PATH or '$DotnetToolsDir'.
Install the official Microsoft tools once (or re-run with -InstallTools):
  dotnet tool install -g dotnet-trace
  dotnet tool install -g dotnet-counters
  dotnet tool install -g dotnet-gcdump
"@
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
        [string]$GcDumpExe,
        [int]$ProcessId,
        [string]$DumpPath,
        [string]$TextPath
    )
    Write-Host "==> Capturing managed heap dump: $(Split-Path -Leaf $DumpPath)" -ForegroundColor Cyan
    & $GcDumpExe collect -p $ProcessId -o $DumpPath
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet-gcdump collect failed with exit code $LASTEXITCODE."
    }
    & $GcDumpExe report $DumpPath | Out-File -FilePath $TextPath -Encoding utf8
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet-gcdump report failed with exit code $LASTEXITCODE."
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
$TraceExe = Resolve-DiagnosticTool -ToolName "dotnet-trace" -AllowInstall:$InstallTools
$CountersExe = Resolve-DiagnosticTool -ToolName "dotnet-counters" -AllowInstall:$InstallTools
$GcDumpExe = ""
if ($IncludeMemory -or $MemoryDiff) {
    $GcDumpExe = Resolve-DiagnosticTool -ToolName "dotnet-gcdump" -AllowInstall:$InstallTools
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
        $Label = "stress-${Speed}x${mimicSuffix}-${DurationSeconds}s"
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
$stressReportDir = Join-Path $ReportDir "stress-report"

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark Performance Profiling Harness" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Mode            : $Mode"
Write-Host "  Capture Length  : $DurationSeconds seconds"
Write-Host "  Label           : $Label"
Write-Host "  Git Commit      : $GitCommit"
Write-Host "  Memory Capture  : $(if ($MemoryDiff) { 'Before + After Heap Diff' } elseif ($IncludeMemory) { 'End-of-Run Heap Snapshot' } else { 'Counters Only' })"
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
            $launchArgParts += "--stress-test"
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
        if (-not [string]::IsNullOrWhiteSpace($AppArgs)) {
            $launchArgParts += $AppArgs
        }

        $joinedArgs = $launchArgParts -join " "
        Write-Host "==> Launching WindPark.exe $joinedArgs" -ForegroundColor Cyan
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

    if ($MemoryDiff) {
        Capture-GcDump -GcDumpExe $GcDumpExe -ProcessId $TargetPid `
            -DumpPath (Join-Path $ReportDir "mem-before.gcdump") `
            -TextPath (Join-Path $ReportDir "mem-before.gcdump.txt")
    }

    $durationFormatted = Format-TraceDuration -Seconds $DurationSeconds
    $countersPath = Join-Path $ReportDir "counters.json"
    $nettracePath = Join-Path $ReportDir "trace.nettrace"

    Write-Host "==> Capturing CPU stacks + runtime counters for ${DurationSeconds}s (perform your test sequence in WindPark now)..." -ForegroundColor Green

    $countersArgLine = "collect -p $TargetPid --duration $durationFormatted --refresh-interval 1 --format json -o `"$countersPath`""
    $countersProc = Start-Process -FilePath $CountersExe -ArgumentList $countersArgLine -NoNewWindow -PassThru
    $null = $countersProc.Handle

    & $TraceExe collect --process-id $TargetPid --duration $durationFormatted --format NetTrace -o $nettracePath
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet-trace collect failed with exit code $LASTEXITCODE."
    }

    $countersProc.WaitForExit()
    if ($null -ne $countersProc.ExitCode -and $countersProc.ExitCode -ne 0) {
        Write-Warning "dotnet-counters exited with code $($countersProc.ExitCode)."
    }

    Write-Host "==> Converting trace.nettrace to Speedscope JSON for analysis..." -ForegroundColor Cyan
    & $TraceExe convert $nettracePath --format Speedscope
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet-trace convert failed with exit code $LASTEXITCODE."
    }

    if ($MemoryDiff) {
        Capture-GcDump -GcDumpExe $GcDumpExe -ProcessId $TargetPid `
            -DumpPath (Join-Path $ReportDir "mem-after.gcdump") `
            -TextPath (Join-Path $ReportDir "mem-after.gcdump.txt")
    }
    elseif ($IncludeMemory) {
        Capture-GcDump -GcDumpExe $GcDumpExe -ProcessId $TargetPid `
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
