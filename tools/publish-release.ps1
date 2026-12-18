<#
.SYNOPSIS
    Builds a self-contained, SteamPipe-ready Windows 11 WindPark release package
    plus an optional portable .zip archive for external playtesters.

.DESCRIPTION
    Executes WindPark's release verification & packaging pipeline:
      1. Schema, skill & data preset validation (uv run tools/schema-validator/validate.py)
      2. Core simulation & headless UI xUnit test suites (WindPark.Tests + WindPark.UI.Tests)
      3. Self-contained multi-file win-x64 dotnet publish (PublishSingleFile=false, zero .pdb)
      4. Recursive copy of data/ (maps, events, wrenches, turbines, dispatch, optional audio)
      5. Generation of Launch-Debug-UI.cmd and Playtest-QuickStart.txt
      6. Optional Authenticode code signing (signtool.exe via -CertThumbprint or -PfxPath)
      7. Portable zip packaging (dist/WindPark-v<Version>-win-x64.zip)
      8. Optional isolated temp-directory manifest verification (-SmokeTest)

.EXAMPLE
    .\tools\publish-release.ps1
    Builds default version 0.5.0-playtest into dist/WindPark-win-x64/ and dist/WindPark-v0.5.0-playtest-win-x64.zip.

.EXAMPLE
    .\tools\publish-release.ps1 -Version "0.5.0-playtest" -DryRun
    Validates configuration and prints the release execution plan without writing to dist/.

.EXAMPLE
    .\tools\publish-release.ps1 -Version "1.0.0-rc1" -CertThumbprint "YOUR_CERT_SHA1"
    Builds and Authenticode-signs WindPark.App.exe using a certificate from the Windows cert store.
#>
[CmdletBinding()]
param(
    [string]$Version = "0.5.0-playtest",
    [string]$Runtime = "win-x64",
    [string]$OutputRoot = "dist",
    [switch]$SkipValidation,
    [switch]$SkipTests,
    [switch]$SkipZip,
    [switch]$SmokeTest,
    [string]$CertThumbprint = "",
    [string]$PfxPath = "",
    [string]$PfxPassword = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com",
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Resolve-NumericAssemblyVersion {
    param([string]$SemVer)
    if ($SemVer -match '^(\d+)\.(\d+)\.(\d+)') {
        return "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
    }
    throw "Version '$SemVer' must start with Major.Minor.Patch (e.g. '0.5.0-playtest' or '1.0.0')."
}

function Invoke-CheckedCommand {
    param(
        [string]$Label,
        [string]$FilePath,
        [string[]]$Arguments
    )
    Write-Host "==> $Label" -ForegroundColor Cyan
    Write-Host "    $FilePath $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Step '$Label' failed with exit code $LASTEXITCODE."
    }
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$NumericVersion = Resolve-NumericAssemblyVersion -SemVer $Version
$OutputRootFull = if ([System.IO.Path]::IsPathRooted($OutputRoot)) { $OutputRoot } else { Join-Path $RepoRoot $OutputRoot }
$PublishDir = Join-Path $OutputRootFull "WindPark-$Runtime"
$ZipPath = Join-Path $OutputRootFull "WindPark-v$Version-$Runtime.zip"
$AppProject = Join-Path $RepoRoot "src\app\WindPark.App.csproj"
$CoreTestsProject = Join-Path $RepoRoot "tests\WindPark.Tests.csproj"
$UiTestsProject = Join-Path $RepoRoot "tests\WindPark.UI.Tests\WindPark.UI.Tests.csproj"
$ValidatorScript = Join-Path $RepoRoot "tools\schema-validator\validate.py"
$SourceDataDir = Join-Path $RepoRoot "data"

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark Standalone Windows 11 Release Publisher (BL-003)" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Repo Root       : $RepoRoot"
Write-Host "  Release Version : $Version (Assembly/File: $NumericVersion)"
Write-Host "  Runtime ID      : $Runtime (self-contained, multi-file, SteamPipe-aligned)"
Write-Host "  Publish Folder  : $PublishDir"
Write-Host "  Portable Zip    : $(if ($SkipZip) { '(skipped)' } else { $ZipPath })"
Write-Host "  Code Signing    : $(if ($CertThumbprint -or $PfxPath) { 'ENABLED (Authenticode)' } else { 'UNSIGNED (playtest mode)' })"
Write-Host "  Dry Run         : $DryRun"
Write-Host ""

if ($DryRun) {
    if (-not (Test-Path $AppProject)) { throw "Missing app project: $AppProject" }
    if (-not (Test-Path $SourceDataDir)) { throw "Missing data directory: $SourceDataDir" }
    if (-not (Test-Path $ValidatorScript)) { throw "Missing schema validator: $ValidatorScript" }
    Write-Host "[DRY RUN] All required source paths verified. No files were written to '$OutputRootFull'." -ForegroundColor Yellow
    exit 0
}

# 1. Schema, skill & preset validation
if (-not $SkipValidation) {
    Invoke-CheckedCommand -Label "Validate JSON schemas, domain skills & data presets" -FilePath "uv" -Arguments @(
        "run", "--offline", $ValidatorScript
    )
} else {
    Write-Host "==> Skipping schema validation (-SkipValidation)" -ForegroundColor Yellow
}

# 2. Automated test suites (run sequentially to avoid shared project lock contention)
if (-not $SkipTests) {
    Invoke-CheckedCommand -Label "Run core simulation test suite (WindPark.Tests)" -FilePath "dotnet" -Arguments @(
        "test", $CoreTestsProject, "--nologo", "-m:1", "-nr:false", "-p:UseSharedCompilation=false"
    )
    Invoke-CheckedCommand -Label "Run headless UI ViewModel test suite (WindPark.UI.Tests)" -FilePath "dotnet" -Arguments @(
        "test", $UiTestsProject, "--nologo", "-m:1", "-nr:false", "-p:UseSharedCompilation=false"
    )
} else {
    Write-Host "==> Skipping test suites (-SkipTests)" -ForegroundColor Yellow
}

# 3. Clean output directory and publish self-contained multi-file win-x64 build
if (Test-Path $PublishDir) {
    Write-Host "==> Cleaning existing publish directory: $PublishDir" -ForegroundColor Cyan
    Remove-Item -Path $PublishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $PublishDir -Force | Out-Null

Invoke-CheckedCommand -Label "Publish WindPark.App ($Runtime, self-contained, multi-file)" -FilePath "dotnet" -Arguments @(
    "publish", $AppProject,
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", "true",
    "-o", $PublishDir,
    "-m:1", "-nr:false",
    "-p:UseSharedCompilation=false",
    "-p:PublishSingleFile=false",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-p:Version=$Version",
    "-p:InformationalVersion=$Version",
    "-p:AssemblyVersion=$NumericVersion",
    "-p:FileVersion=$NumericVersion"
)

# Remove any stray debug symbols so SteamPipe delta patches remain minimal
$StrayPdbs = @(Get-ChildItem -Path $PublishDir -Filter "*.pdb" -Recurse -ErrorAction SilentlyContinue)
if ($StrayPdbs.Count -gt 0) {
    Write-Host "==> Purging $($StrayPdbs.Count) stray .pdb file(s) from publish output" -ForegroundColor Cyan
    $StrayPdbs | Remove-Item -Force
}

# 4. Copy declarative data/ presets recursively
$DestDataDir = Join-Path $PublishDir "data"
Write-Host "==> Copying declarative presets (data/) into $DestDataDir" -ForegroundColor Cyan
Copy-Item -Path $SourceDataDir -Destination $DestDataDir -Recurse -Force

$RequiredDataDirs = @("maps", "events", "wrenches", "turbines", "dispatch")
foreach ($sub in $RequiredDataDirs) {
    $expected = Join-Path $DestDataDir $sub
    if (-not (Test-Path $expected)) {
        throw "Required data subdirectory missing from publish output: $expected"
    }
}

# 5. Generate helper launcher & Playtest QuickStart guide
$DebugLauncherPath = Join-Path $PublishDir "Launch-Debug-UI.cmd"
$DebugLauncherContent = @"
@echo off
setlocal
cd /d "%~dp0"
start "" "%~dp0WindPark.App.exe" -debug-ui %*
"@
Set-Content -Path $DebugLauncherPath -Value $DebugLauncherContent -Encoding ASCII

$QuickStartPath = Join-Path $PublishDir "Playtest-QuickStart.txt"
$BuildDateUtc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'")
$QuickStartContent = @"
======================================================================
  WindPark v$Version ($Runtime) - Playtest Quick-Start Guide
  Built: $BuildDateUtc
======================================================================

1. SYSTEM REQUIREMENTS
   - Windows 11 (64-bit) or Windows 10 x64 (1903 or newer).
   - The .NET runtime is bundled inside this folder. No separate .NET
     installation is required.

2. LAUNCHING WINDPARK
   - Double-click WindPark.App.exe to open the standard Supervisory
     Control and Data Acquisition (SCADA) console.
   - Double-click Launch-Debug-UI.cmd to launch with interface element
     tags and Debug Controls enabled (helpful when reporting layout
     issues or testing specific scenarios).

3. WINDOWS SMARTSCREEN NOTE (UNSIGNED PLAYTEST BUILDS)
   - Early playtest builds are distributed unsigned. If Windows
     Defender SmartScreen displays "Windows protected your PC":
       1) Click "More info"
       2) Click "Run anyway"

4. FIRST-SHIFT ORIENTATION
   - Press F1 (or click ? in the top bar) anytime to open the in-game
     Control-Room Operator Handbook.
   - Press Spacebar to pause or resume while reviewing telemetry,
     procedures, or upcoming market forecasts.
   - Click your cash balance in the top bar to open the Financial
     Ledger, or open MENU then Settings... to rename your station,
     adjust autosave intervals, and customize alarm audio.

5. SAVE SLOTS, SETTINGS, AND CUSTOM AUDIO
   - Career saves (5 slots) and operator settings are stored locally:
       %LOCALAPPDATA%\WindPark\saves\
       %LOCALAPPDATA%\WindPark\user-settings.json
   - Optional custom SCADA audio files can be placed in:
       %LOCALAPPDATA%\WindPark\audio\
   - Keep the bundled "data\" folder next to WindPark.App.exe. Moving
     or deleting it will prevent maps and presets from loading.

6. REPORTING BUGS AND FEEDBACK
   - Open Debug Controls (when launched via Launch-Debug-UI.cmd) to
     export a diagnostic report. Include your map name, world seed,
     and approximate in-game day and time when filing an issue.
======================================================================
"@
Set-Content -Path $QuickStartPath -Value $QuickStartContent -Encoding UTF8

# 6. Optional Authenticode signing hook
$ExePath = Join-Path $PublishDir "WindPark.App.exe"
if (-not (Test-Path $ExePath)) {
    throw "Expected published executable not found: $ExePath"
}

if ($CertThumbprint -or $PfxPath) {
    $SignTool = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if (-not $SignTool) {
        throw "Code signing requested, but signtool.exe was not found on PATH (install Windows SDK Signing Tools)."
    }

    $SignArgs = @("sign", "/fd", "SHA256", "/tr", $TimestampUrl, "/td", "SHA256")
    if ($CertThumbprint) {
        $SignArgs += @("/sha1", $CertThumbprint)
    } else {
        if (-not (Test-Path $PfxPath)) { throw "PFX certificate file not found: $PfxPath" }
        $SignArgs += @("/f", $PfxPath)
        if ($PfxPassword) {
            $SignArgs += @("/p", $PfxPassword)
        }
    }
    $SignArgs += $ExePath

    Invoke-CheckedCommand -Label "Authenticode-sign WindPark.App.exe" -FilePath $SignTool.Source -Arguments $SignArgs
}

# 7. Compress portable .zip archive for pre-Steam playtesters
if (-not $SkipZip) {
    if (Test-Path $ZipPath) {
        Remove-Item -Path $ZipPath -Force
    }
    Write-Host "==> Creating portable archive: $ZipPath" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $PublishDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
}

# 8. Optional isolated temp-directory manifest verification
if ($SmokeTest) {
    $TempSmokeDir = Join-Path ([System.IO.Path]::GetTempPath()) ("windpark-smoke-" + [System.Guid]::NewGuid().ToString("N"))
    try {
        Write-Host "==> Running isolated directory manifest verification in $TempSmokeDir" -ForegroundColor Cyan
        Copy-Item -Path $PublishDir -Destination $TempSmokeDir -Recurse -Force
        $RequiredSmokeFiles = @(
            "WindPark.App.exe",
            "Launch-Debug-UI.cmd",
            "Playtest-QuickStart.txt",
            "data\dispatch\dispatch-catalog.json",
            "data\maps\nebraska-great-plains.json"
        )
        foreach ($rel in $RequiredSmokeFiles) {
            $full = Join-Path $TempSmokeDir $rel
            if (-not (Test-Path $full)) {
                throw "Isolated smoke check failed — missing required file: $rel"
            }
        }
        $PdbCount = @(Get-ChildItem -Path $TempSmokeDir -Filter "*.pdb" -Recurse).Count
        if ($PdbCount -gt 0) {
            throw "Isolated smoke check failed — found $PdbCount unexpected .pdb file(s)."
        }
        Write-Host "    Isolated manifest verification PASSED." -ForegroundColor Green
    }
    finally {
        if (Test-Path $TempSmokeDir) {
            Remove-Item -Path $TempSmokeDir -Recurse -Force
        }
    }
}

# Manifest summary
$AllFiles = @(Get-ChildItem -Path $PublishDir -File -Recurse)
$TotalBytes = ($AllFiles | Measure-Object -Property Length -Sum).Sum
$TotalMb = [Math]::Round($TotalBytes / 1MB, 2)

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark v$Version Release Package READY" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Unpacked Folder : $PublishDir ($($AllFiles.Count) files, $TotalMb MB)"
if (-not $SkipZip -and (Test-Path $ZipPath)) {
    $ZipSizeMb = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
    $ZipHash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash
    Write-Host "  Portable Zip    : $ZipPath ($ZipSizeMb MB)"
    Write-Host "  SHA-256         : $ZipHash"
}
Write-Host ""
