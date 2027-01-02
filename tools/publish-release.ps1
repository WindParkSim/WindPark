<#
.SYNOPSIS
    Builds a minimal, audited standalone Windows 11 WindPark release package
    for GitHub Releases (Portable single-file ZIP) or SteamPipe (multi-file depot).

.DESCRIPTION
    Executes WindPark's release verification & packaging pipeline:
      1. Schema, skill, backlog & data preset validation (tools/schema-validator/validate.py)
      2. Core simulation & headless UI xUnit test suites (WindPark.Tests + WindPark.UI.Tests)
      3. Self-contained win-x64 dotnet publish (Portable: single-file WindPark.exe; SteamPipe: multi-file)
         with zero .pdb/.xml files and English-only resources (SatelliteResourceLanguages=en)
      4. Strict allowlist copy of runtime data/ presets (.json, .wav, audio/README.txt) + LICENSE
      5. Generation of Playtest-QuickStart.txt and (in Portable mode) Create-Desktop-Shortcut.cmd
      6. Strict prohibited-file audit ensuring zero dev/test/source/symbol files ship
      7. Optional Authenticode code signing (signtool.exe via -CertThumbprint or -PfxPath)
      8. Generation of RELEASE-MANIFEST.txt (complete file inventory with byte sizes & SHA-256)
      9. Portable ZIP archive (wrapped in a clean top-level folder) + SHA256SUMS.txt
     10. Optional isolated temp-directory ZIP extraction & 1:1 SHA-256 manifest verification (-SmokeTest)

.EXAMPLE
    .\tools\publish-release.ps1
    Builds default Portable GitHub Release package into dist/WindPark-v0.6.0-playtest-win-x64.zip.

.EXAMPLE
    .\tools\publish-release.ps1 -Version "0.6.0-playtest" -SmokeTest
    Builds, zips, extracts into an isolated temp folder, and verifies 1:1 SHA-256 manifest parity.

.EXAMPLE
    .\tools\publish-release.ps1 -Version "1.0.0" -PackageMode SteamPipe -SkipZip
    Builds unpacked multi-file SteamPipe depot output under dist/WindPark-win-x64/.
#>
[CmdletBinding()]
param(
    [string]$Version = "0.6.0-playtest",
    [ValidateSet("Portable", "SteamPipe")]
    [string]$PackageMode = "Portable",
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
    throw "Version '$SemVer' must start with Major.Minor.Patch (e.g. '0.6.0-playtest' or '1.0.0')."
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

function Get-RelativeUnixPath {
    param(
        [string]$BaseDir,
        [string]$FullPath
    )
    $base = $BaseDir.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $baseUri = New-Object System.Uri($base)
    $fileUri = New-Object System.Uri($FullPath)
    return [System.Uri]::UnescapeDataString($baseUri.MakeRelativeUri($fileUri).ToString())
}

function Format-ByteSize {
    param([long]$Bytes)
    if ($Bytes -ge 1MB) { return "{0:N2} MB" -f ($Bytes / 1MB) }
    if ($Bytes -ge 1KB) { return "{0:N1} KB" -f ($Bytes / 1KB) }
    return "$Bytes B"
}

function Assert-ValidWindParkExecutable {
    param(
        [string]$ExecutablePath,
        [string]$ExpectedNumericVersion,
        [string]$ExpectedSemVer,
        [string]$PackageMode
    )

    if (-not (Test-Path -LiteralPath $ExecutablePath -PathType Leaf)) {
        throw "Executable verification failed: file not found at '$ExecutablePath'."
    }

    $fileInfo = Get-Item -LiteralPath $ExecutablePath
    $minBytes = if ($PackageMode -eq "Portable") { 20MB } else { 100KB }
    if ($fileInfo.Length -lt $minBytes) {
        throw "Executable verification failed: '$ExecutablePath' is $($fileInfo.Length) bytes, below minimum expected $minBytes bytes for $PackageMode mode."
    }

    $stream = [System.IO.File]::OpenRead($ExecutablePath)
    $reader = New-Object System.IO.BinaryReader($stream)
    try {
        if ($stream.Length -lt 64) {
            throw "Executable verification failed: '$ExecutablePath' is too small to contain a valid PE header."
        }
        $mz = $reader.ReadUInt16()
        if ($mz -ne 0x5A4D) {
            throw ("Executable verification failed: invalid DOS signature 0x{0:X4} (expected 0x5A4D 'MZ') in '$ExecutablePath'." -f $mz)
        }
        $stream.Seek(0x3C, [System.IO.SeekOrigin]::Begin) | Out-Null
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 64 -or ($peOffset + 6) -gt $stream.Length) {
            throw "Executable verification failed: invalid PE header offset $peOffset in '$ExecutablePath'."
        }
        $stream.Seek($peOffset, [System.IO.SeekOrigin]::Begin) | Out-Null
        $peSig = $reader.ReadUInt32()
        if ($peSig -ne 0x00004550) {
            throw ("Executable verification failed: invalid PE signature 0x{0:X8} (expected 0x00004550) in '$ExecutablePath'." -f $peSig)
        }
        $machine = $reader.ReadUInt16()
        if ($machine -ne 0x8664) {
            throw ("Executable verification failed: unexpected PE machine architecture 0x{0:X4} (expected 0x8664 AMD64/x64) in '$ExecutablePath'." -f $machine)
        }
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }

    $verInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($ExecutablePath)
    if ($verInfo.ProductName -ne "WindPark") {
        throw "Executable verification failed: unexpected ProductName '$($verInfo.ProductName)' (expected 'WindPark') in '$ExecutablePath'."
    }
    if ($verInfo.FileVersion -ne $ExpectedNumericVersion) {
        throw "Executable verification failed: unexpected FileVersion '$($verInfo.FileVersion)' (expected '$ExpectedNumericVersion') in '$ExecutablePath'."
    }
    if (-not $verInfo.ProductVersion -or -not $verInfo.ProductVersion.StartsWith($ExpectedSemVer, [System.StringComparison]::Ordinal)) {
        throw "Executable verification failed: unexpected ProductVersion '$($verInfo.ProductVersion)' (expected prefix '$ExpectedSemVer') in '$ExecutablePath'."
    }

    if ($PackageMode -eq "SteamPipe") {
        $companionDll = Join-Path (Split-Path -Path $ExecutablePath -Parent) "WindPark.dll"
        if (-not (Test-Path -LiteralPath $companionDll -PathType Leaf)) {
            throw "Executable verification failed: missing companion assembly '$companionDll' for SteamPipe multi-file build."
        }
    }

    Write-Host "    Binary integrity OK: PE64 x64, $(Format-ByteSize -Bytes $fileInfo.Length), FileVersion $($verInfo.FileVersion), Product '$($verInfo.ProductName)'." -ForegroundColor Green
}

function Assert-ZipContainsExecutable {
    param(
        [string]$ZipArchivePath,
        [string]$ExpectedEntryPath,
        [long]$MinUncompressedBytes
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipArchivePath)
    try {
        $entry = $zip.Entries | Where-Object { ($_.FullName -replace '\\', '/') -ceq $ExpectedEntryPath } | Select-Object -First 1
        if (-not $entry) {
            throw "ZIP integrity check failed: expected entry '$ExpectedEntryPath' was not found in '$ZipArchivePath'."
        }
        if ($entry.Length -lt $MinUncompressedBytes) {
            throw "ZIP integrity check failed: '$ExpectedEntryPath' is $($entry.Length) bytes uncompressed (minimum expected $MinUncompressedBytes bytes)."
        }
        if ($entry.CompressedLength -le 0) {
            throw "ZIP integrity check failed: '$ExpectedEntryPath' has invalid compressed length $($entry.CompressedLength)."
        }
        Write-Host "    ZIP entry check OK: '$ExpectedEntryPath' ($(Format-ByteSize -Bytes $entry.Length) uncompressed, $(Format-ByteSize -Bytes $entry.CompressedLength) compressed)." -ForegroundColor Green
    }
    finally {
        $zip.Dispose()
    }
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$NumericVersion = Resolve-NumericAssemblyVersion -SemVer $Version
$OutputRootFull = if ([System.IO.Path]::IsPathRooted($OutputRoot)) { $OutputRoot } else { Join-Path $RepoRoot $OutputRoot }
$FolderName = if ($PackageMode -eq "Portable") { "WindPark-v$Version-$Runtime" } else { "WindPark-$Runtime" }
$PublishDir = Join-Path $OutputRootFull $FolderName
$ZipFileName = "WindPark-v$Version-$Runtime.zip"
$ZipPath = Join-Path $OutputRootFull $ZipFileName
$DistManifestPath = Join-Path $OutputRootFull "RELEASE-MANIFEST.txt"
$ChecksumsPath = Join-Path $OutputRootFull "SHA256SUMS.txt"

$AppProject = Join-Path $RepoRoot "src\app\WindPark.App.csproj"
$CoreTestsProject = Join-Path $RepoRoot "tests\WindPark.Tests.csproj"
$UiTestsProject = Join-Path $RepoRoot "tests\WindPark.UI.Tests\WindPark.UI.Tests.csproj"
$ValidatorScript = Join-Path $RepoRoot "tools\schema-validator\validate.py"
$DiagCollectorScript = Join-Path $RepoRoot "tools\Collect-WindParkDiagnostics.ps1"
$SourceDataDir = Join-Path $RepoRoot "data"
$LicensePath = Join-Path $RepoRoot "LICENSE"
$ExeFileName = "WindPark.exe"

$GitCommit = "unknown"
try {
    $gitOut = (& git -C $RepoRoot rev-parse --short=12 HEAD 2>$null)
    if ($LASTEXITCODE -eq 0 -and $gitOut) {
        $GitCommit = ($gitOut | Select-Object -First 1).Trim()
    }
}
catch {
    $GitCommit = "unknown"
}

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark Standalone Windows 11 Release Publisher" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Repo Root       : $RepoRoot"
Write-Host "  Git Commit      : $GitCommit"
Write-Host "  Release Version : $Version (Assembly/File: $NumericVersion)"
Write-Host "  Package Mode    : $PackageMode ($(if ($PackageMode -eq 'Portable') { 'single-file self-contained ZIP' } else { 'multi-file SteamPipe depot' }))"
Write-Host "  Runtime ID      : $Runtime"
Write-Host "  Staging Folder  : $PublishDir"
Write-Host "  Portable Zip    : $(if ($SkipZip) { '(skipped)' } else { $ZipPath })"
Write-Host "  Code Signing    : $(if ($CertThumbprint -or $PfxPath) { 'ENABLED (Authenticode)' } else { 'UNSIGNED (playtest mode)' })"
Write-Host "  Dry Run         : $DryRun"
Write-Host ""

if ($DryRun) {
    if (-not (Test-Path $AppProject)) { throw "Missing app project: $AppProject" }
    if (-not (Test-Path $SourceDataDir)) { throw "Missing data directory: $SourceDataDir" }
    if (-not (Test-Path $ValidatorScript)) { throw "Missing schema validator: $ValidatorScript" }
    if (-not (Test-Path $DiagCollectorScript)) { throw "Missing offline diagnostic collector script: $DiagCollectorScript" }
    if (-not (Test-Path $LicensePath)) { throw "Missing LICENSE file: $LicensePath" }
    Write-Host "[DRY RUN] All required source paths verified. No files were written to '$OutputRootFull'." -ForegroundColor Yellow
    exit 0
}

# 1. Schema, preset, Chaos Firewall & backlog validation
if (-not $SkipValidation) {
    $UvCmd = Get-Command "uv" -ErrorAction SilentlyContinue
    if ($UvCmd) {
        Invoke-CheckedCommand -Label "Validate JSON schemas, data presets & Chaos Firewall" -FilePath "uv" -Arguments @(
            "run", "--offline", $ValidatorScript
        )
    }
    else {
        Invoke-CheckedCommand -Label "Validate JSON schemas, data presets & Chaos Firewall" -FilePath "python" -Arguments @(
            $ValidatorScript
        )
    }
}
else {
    Write-Host "==> Skipping schema validation (-SkipValidation)" -ForegroundColor Yellow
}

# 2. Automated test suites (run sequentially to avoid shared project lock contention)
if (-not $SkipTests) {
    Invoke-CheckedCommand -Label "Run core simulation test suite (WindPark.Tests)" -FilePath "dotnet" -Arguments @(
        "test", $CoreTestsProject, "-c", "Release", "--nologo", "-m:1", "-nr:false", "-p:UseSharedCompilation=false"
    )
    Invoke-CheckedCommand -Label "Run headless UI ViewModel test suite (WindPark.UI.Tests)" -FilePath "dotnet" -Arguments @(
        "test", $UiTestsProject, "-c", "Release", "--nologo", "-m:1", "-nr:false", "-p:UseSharedCompilation=false"
    )
}
else {
    Write-Host "==> Skipping test suites (-SkipTests)" -ForegroundColor Yellow
}

# 3. Clean staging directory and publish self-contained win-x64 build
New-Item -ItemType Directory -Path $OutputRootFull -Force | Out-Null
if (Test-Path $PublishDir) {
    Write-Host "==> Cleaning existing staging directory: $PublishDir" -ForegroundColor Cyan
    Remove-Item -Path $PublishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $PublishDir -Force | Out-Null

$PublishArgs = @(
    "publish", $AppProject,
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", "true",
    "-o", $PublishDir,
    "-m:1", "-nr:false",
    "-p:UseSharedCompilation=false",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-p:PublishReadyToRun=true",
    "-p:SatelliteResourceLanguages=en",
    "-p:Version=$Version",
    "-p:InformationalVersion=$Version+$GitCommit",
    "-p:AssemblyVersion=$NumericVersion",
    "-p:FileVersion=$NumericVersion"
)

if ($PackageMode -eq "Portable") {
    $PublishArgs += @(
        "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true"
    )
}
else {
    $PublishArgs += @(
        "-p:PublishSingleFile=false"
    )
}

Invoke-CheckedCommand -Label "Publish WindPark ($Runtime, self-contained, $PackageMode)" -FilePath "dotnet" -Arguments $PublishArgs

# Purge any stray debug symbols or XML doc comments
$StrayArtifacts = @(Get-ChildItem -Path $PublishDir -Include "*.pdb", "*.xml" -Recurse -File -ErrorAction SilentlyContinue)
if ($StrayArtifacts.Count -gt 0) {
    Write-Host "==> Purging $($StrayArtifacts.Count) stray symbol/doc file(s) from staging output" -ForegroundColor Cyan
    $StrayArtifacts | Remove-Item -Force
}

# 4. Copy ONLY strict-allowlist runtime data/ files + LICENSE
$DestDataDir = Join-Path $PublishDir "data"
New-Item -ItemType Directory -Path $DestDataDir -Force | Out-Null
Write-Host "==> Copying runtime data presets (strict allowlist) into $DestDataDir" -ForegroundColor Cyan

$AllowedDataExtensions = @(".json", ".wav")
$SourceDataFiles = @(Get-ChildItem -Path $SourceDataDir -File -Recurse)
$CopiedDataCount = 0
foreach ($file in $SourceDataFiles) {
    $rel = Get-RelativeUnixPath -BaseDir $SourceDataDir -FullPath $file.FullName
    $ext = $file.Extension.ToLowerInvariant()
    $isAudioReadme = ($rel -ieq "audio/README.txt")
    if (($AllowedDataExtensions -contains $ext) -or $isAudioReadme) {
        $destFile = Join-Path $DestDataDir ($rel -replace '/', '\')
        $destParent = Split-Path -Path $destFile -Parent
        if (-not (Test-Path $destParent)) {
            New-Item -ItemType Directory -Path $destParent -Force | Out-Null
        }
        Copy-Item -Path $file.FullName -Destination $destFile -Force
        $CopiedDataCount++
    }
    else {
        Write-Host "    [Excluded non-runtime file] data/$rel" -ForegroundColor DarkGray
    }
}
Write-Host "    Copied $CopiedDataCount runtime data file(s)." -ForegroundColor DarkGray

$RequiredDataDirs = @("maps", "events", "wrenches", "turbines", "bess", "dispatch", "upgrades", "contracts", "messages")
foreach ($sub in $RequiredDataDirs) {
    $expected = Join-Path $DestDataDir $sub
    if (-not (Test-Path $expected)) {
        throw "Required data subdirectory missing from publish output: $expected"
    }
}

if (Test-Path $LicensePath) {
    Copy-Item -Path $LicensePath -Destination (Join-Path $PublishDir "LICENSE") -Force
}

if (Test-Path $DiagCollectorScript) {
    Copy-Item -Path $DiagCollectorScript -Destination (Join-Path $PublishDir "Collect-WindParkDiagnostics.ps1") -Force
}
else {
    throw "Required offline diagnostic collector script missing: $DiagCollectorScript"
}

# 5. Generate Desktop Shortcut helper (Portable mode) & Playtest QuickStart guide
if ($PackageMode -eq "Portable") {
    $ShortcutHelperPath = Join-Path $PublishDir "Create-Desktop-Shortcut.cmd"
    $ShortcutHelperContent = @'
@echo off
setlocal
set "APP_DIR=%~dp0"
if "%APP_DIR:~-1%"=="\" set "APP_DIR=%APP_DIR:~0,-1%"
set "EXE_PATH=%APP_DIR%\WindPark.exe"

if not exist "%EXE_PATH%" (
    echo [ERROR] Could not find WindPark.exe in "%APP_DIR%".
    echo Please extract the entire ZIP archive before running this shortcut creator.
    pause
    exit /b 1
)

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$desktop = [Environment]::GetFolderPath('Desktop');" ^
  "$lnk = Join-Path $desktop 'WindPark.lnk';" ^
  "$ws = New-Object -ComObject WScript.Shell;" ^
  "$sc = $ws.CreateShortcut($lnk);" ^
  "$sc.TargetPath = $env:EXE_PATH;" ^
  "$sc.WorkingDirectory = $env:APP_DIR;" ^
  "$sc.IconLocation = ($env:EXE_PATH + ',0');" ^
  "$sc.Description = 'WindPark - Utility-Scale SCADA Wind Power Plant Simulation';" ^
  "$sc.Save();" ^
  "Write-Host ('Created Desktop shortcut: ' + $lnk) -ForegroundColor Green"

if errorlevel 1 (
    echo [ERROR] Failed to create the Desktop shortcut.
    pause
    exit /b 1
)

echo.
echo You can now launch WindPark directly from your Desktop!
echo Keep this extracted folder in place so the shortcut stays valid.
pause
'@
    Set-Content -Path $ShortcutHelperPath -Value $ShortcutHelperContent -Encoding ASCII
}

$QuickStartPath = Join-Path $PublishDir "Playtest-QuickStart.txt"
$BuildDateUtc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'")
$QuickStartTemplate = @'
======================================================================
  WindPark v__VERSION__ (__RUNTIME__) - Playtest Quick-Start Guide
  Built: __BUILD_DATE__  (Commit: __GIT_COMMIT__)
======================================================================

1. SYSTEM REQUIREMENTS
   - Windows 11 (64-bit) or Windows 10 x64 (1903 or newer).
   - The .NET 10 runtime is bundled inside WindPark.exe. No separate
     .NET installation is required.

2. INSTALLING AND LAUNCHING WINDPARK
   - Extract the entire ZIP archive to a folder of your choice
     (for example: C:\Games\WindPark\). Do not run directly from
     inside the ZIP preview window.
   - Double-click WindPark.exe to launch the SCADA console.
   - Optional: Double-click Create-Desktop-Shortcut.cmd once after
     extracting to add a WindPark shortcut to your Windows Desktop.

3. WINDOWS SMARTSCREEN NOTE (UNSIGNED PLAYTEST BUILDS)
   - Early playtest builds are distributed unsigned. If Windows
     Defender SmartScreen displays "Windows protected your PC":
       1) Click "More info"
       2) Click "Run anyway"
   - Missing WindPark.exe after extracting?
       * Verify you downloaded WindPark-v__VERSION__-__RUNTIME__.zip
         from Releases Assets (not "Source code (zip)").
       * If your antivirus quarantined the unsigned WindPark.exe on
         extraction, restore/allow it and verify its SHA-256 hash
         against RELEASE-MANIFEST.txt.

4. FIRST-SHIFT ORIENTATION
   - New operators start in Texas (Beginner default), with seven
     additional US-state maps ready when you want a bigger challenge.
   - Press F1 (or click ? in the top bar) anytime to open the in-game
     Control-Room Operator Handbook.
   - Press Spacebar to pause or resume, 1-4 to switch speed (1X-100X),
     Ctrl+D for Dispatch Console, Ctrl+S to Save, F9 to silence horns,
     and Ctrl+M to mute or restore alarm audio.
   - Click Cash Balance in Plant-Wide Operations to open the Financial
     Ledger.

5. PLAYTESTER DEBUG AND TEST MODE (IN-GAME TOGGLE)
   - To enable playtester diagnostic tools without launch flags:
       1) Click MENU -> Settings... -> Plant & Career
       2) Enable "Debug and Test mode"
   - This activates two controls in the lower-right corner of the
     main window:
       * Debug...   -> Inject or clear weather fronts, faults, events,
                       or export a diagnostic dump.
       * Debug Tags -> Hover any UI panel or control to see its
                       [WP-...] element ID for bug reports.

6. SAVE SLOTS, LOGS, SETTINGS, AND CUSTOM AUDIO
   - Career saves, rolling session/crash logs, and settings are stored
     strictly locally (100% offline, zero telemetry):
       %LOCALAPPDATA%\WindPark\saves\
       %LOCALAPPDATA%\WindPark\logs\
       %LOCALAPPDATA%\WindPark\diagnostics\
       %LOCALAPPDATA%\WindPark\user-settings.json
   - Optional custom SCADA audio files can be placed in:
       %LOCALAPPDATA%\WindPark\audio\
   - Keep the bundled "data\" folder next to WindPark.exe. Moving or
     deleting it will prevent maps and presets from loading.

7. EXPORTING DIAGNOSTIC BUNDLES AND REPORTING BUGS
   - WindPark never uploads logs automatically. Local Windows user
     paths (C:\Users\<name>), usernames, and machine names are
     automatically scrubbed before creating a diagnostic ZIP.
   - Option A (In-App): Open MENU -> Settings... -> Plant & Career
     (or press F1 / click ?) and click "Export Diagnostic Bundle...".
     Optionally check "Include active career save slot".
   - Option B (If WindPark crashes or will not launch): Right-click
     Collect-WindParkDiagnostics.ps1 in this folder and select
     "Run with PowerShell" to create a diagnostic ZIP on your Desktop
     (pass -IncludeSaves from PowerShell to include save slots).
   - Submit your report and attach the generated ZIP:
       * Primary (GitHub Issues):
         https://github.com/WindParkSim/WindPark/issues
         (drag and drop the ZIP file directly into the issue box)
       * Alternative (Email, no GitHub account required):
         maintainers@windparksim.com
   - Please include version (v__VERSION__), map name, approximate
     in-game day/time, and any [WP-...] tag IDs for UI issues.
======================================================================
'@
$QuickStartContent = $QuickStartTemplate.
    Replace('__VERSION__', $Version).
    Replace('__RUNTIME__', $Runtime).
    Replace('__BUILD_DATE__', $BuildDateUtc).
    Replace('__GIT_COMMIT__', $GitCommit)
Set-Content -Path $QuickStartPath -Value $QuickStartContent -Encoding UTF8

# 6. Strict Prohibited-File & Binary Integrity Audit
Write-Host "==> Running prohibited-file & binary integrity release audit" -ForegroundColor Cyan
$ExePath = Join-Path $PublishDir $ExeFileName
Assert-ValidWindParkExecutable `
    -ExecutablePath $ExePath `
    -ExpectedNumericVersion $NumericVersion `
    -ExpectedSemVer $Version `
    -PackageMode $PackageMode

$ProhibitedExtensions = @(".pdb", ".xml", ".cs", ".csproj", ".sln", ".md", ".py", ".vdf", ".suo", ".user")
$ProhibitedSegments = @("schemas", "docs", "tests", "tools", ".git", ".agents", "obj", "bin", "demo", "demo-screenshots", "demo-saves", "screenshots")
$StagedFilesPreManifest = @(Get-ChildItem -Path $PublishDir -File -Recurse)
foreach ($f in $StagedFilesPreManifest) {
    $rel = Get-RelativeUnixPath -BaseDir $PublishDir -FullPath $f.FullName
    $ext = $f.Extension.ToLowerInvariant()
    if ($ProhibitedExtensions -contains $ext) {
        throw "Prohibited file extension '$ext' found in release staging: $rel"
    }
    if ($f.Name -ieq "AGENTS.md" -or $f.Name -like "*.Tests.*" -or $f.Name -like "*.save.json" -or $f.Name -like "*screenshot-manifest*" -or $f.Name -like "*demo-scenario*") {
        throw "Prohibited file found in release staging: $rel"
    }
    $segments = $rel.Split('/')
    foreach ($seg in $segments) {
        if ($ProhibitedSegments -contains $seg.ToLowerInvariant()) {
            throw "Prohibited directory segment '$seg' found in release staging: $rel"
        }
    }
}
Write-Host "    Audit PASSED ($($StagedFilesPreManifest.Count) staged runtime files verified clean)." -ForegroundColor Green

# 7. Optional Authenticode signing hook (sign BEFORE hashing manifest)
if ($CertThumbprint -or $PfxPath) {
    $SignTool = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if (-not $SignTool) {
        throw "Code signing requested, but signtool.exe was not found on PATH (install Windows SDK Signing Tools)."
    }

    $SignArgs = @("sign", "/fd", "SHA256", "/tr", $TimestampUrl, "/td", "SHA256")
    if ($CertThumbprint) {
        $SignArgs += @("/sha1", $CertThumbprint)
    }
    else {
        if (-not (Test-Path $PfxPath)) { throw "PFX certificate file not found: $PfxPath" }
        $SignArgs += @("/f", $PfxPath)
        if ($PfxPassword) {
            $SignArgs += @("/p", $PfxPassword)
        }
    }
    $SignArgs += $ExePath

    Invoke-CheckedCommand -Label "Authenticode-sign $ExeFileName" -FilePath $SignTool.Source -Arguments $SignArgs
}

# 8. Generate deterministic RELEASE-MANIFEST.txt (inside package + dist copy)
$ManifestPath = Join-Path $PublishDir "RELEASE-MANIFEST.txt"
if (Test-Path $ManifestPath) {
    Remove-Item -Path $ManifestPath -Force
}

Write-Host "==> Generating RELEASE-MANIFEST.txt (SHA-256 inventory of all included files)" -ForegroundColor Cyan
$ManifestFiles = @(Get-ChildItem -Path $PublishDir -File -Recurse | Sort-Object { Get-RelativeUnixPath -BaseDir $PublishDir -FullPath $_.FullName })
$TotalBytes = ($ManifestFiles | Measure-Object -Property Length -Sum).Sum
$ManifestLines = New-Object System.Collections.Generic.List[string]
$ManifestLines.Add("# WindPark Release File Manifest")
$ManifestLines.Add("# Version      : v$Version ($NumericVersion)")
$ManifestLines.Add("# Package Mode : $PackageMode ($Runtime)")
$ManifestLines.Add("# Git Commit   : $GitCommit")
$ManifestLines.Add("# Built (UTC)  : $BuildDateUtc")
$ManifestLines.Add("# File Count   : $($ManifestFiles.Count) files (plus RELEASE-MANIFEST.txt)")
$ManifestLines.Add("# Total Size   : $(Format-ByteSize -Bytes $TotalBytes) ($TotalBytes bytes)")
$ManifestLines.Add("# Format       : <SHA256>  <BYTES>  <RELATIVE_PATH>")
$ManifestLines.Add("")

foreach ($f in $ManifestFiles) {
    $rel = Get-RelativeUnixPath -BaseDir $PublishDir -FullPath $f.FullName
    $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $ManifestLines.Add(("{0}  {1,12}  {2}" -f $hash, $f.Length, $rel))
}

Set-Content -Path $ManifestPath -Value $ManifestLines -Encoding UTF8
Copy-Item -Path $ManifestPath -Destination $DistManifestPath -Force

# 9. Compress portable .zip archive (wrapped in top-level versioned folder) + SHA256SUMS.txt
if (-not $SkipZip) {
    if (Test-Path $ZipPath) {
        Remove-Item -Path $ZipPath -Force
    }
    Write-Host "==> Creating portable archive: $ZipPath" -ForegroundColor Cyan
    Compress-Archive -Path $PublishDir -DestinationPath $ZipPath -CompressionLevel Optimal

    $ZipHashLower = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $ManifestHashLower = (Get-FileHash -Path $DistManifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $ChecksumLines = @(
        "$ZipHashLower  $ZipFileName"
        "$ManifestHashLower  RELEASE-MANIFEST.txt"
    )
    Set-Content -Path $ChecksumsPath -Value $ChecksumLines -Encoding ASCII
}

# 10. Optional isolated temp-directory ZIP extraction, 1:1 SHA-256 manifest verification & live boot smoke test
if ($SmokeTest) {
    $TempSmokeDir = Join-Path ([System.IO.Path]::GetTempPath()) ("windpark-smoke-" + [System.Guid]::NewGuid().ToString("N"))
    try {
        New-Item -ItemType Directory -Path $TempSmokeDir -Force | Out-Null
        if (-not $SkipZip -and (Test-Path $ZipPath)) {
            $minExeBytes = if ($PackageMode -eq "Portable") { 20MB } else { 100KB }
            Write-Host "==> Verifying $ExeFileName entry inside $ZipFileName" -ForegroundColor Cyan
            Assert-ZipContainsExecutable `
                -ZipArchivePath $ZipPath `
                -ExpectedEntryPath "$FolderName/$ExeFileName" `
                -MinUncompressedBytes $minExeBytes
            Write-Host "==> Extracting $ZipFileName into isolated smoke directory: $TempSmokeDir" -ForegroundColor Cyan
            Expand-Archive -Path $ZipPath -DestinationPath $TempSmokeDir -Force
            $SmokeRoot = Join-Path $TempSmokeDir $FolderName
        }
        else {
            Write-Host "==> Copying staging directory into isolated smoke directory: $TempSmokeDir" -ForegroundColor Cyan
            $SmokeRoot = Join-Path $TempSmokeDir $FolderName
            Copy-Item -Path $PublishDir -Destination $SmokeRoot -Recurse -Force
        }

        if (-not (Test-Path $SmokeRoot)) {
            throw "Isolated smoke check failed: expected top-level folder '$FolderName' not found after extraction."
        }

        $RequiredSmokeFiles = @(
            $ExeFileName,
            "Collect-WindParkDiagnostics.ps1",
            "Playtest-QuickStart.txt",
            "RELEASE-MANIFEST.txt",
            "LICENSE",
            "data\dispatch\dispatch-catalog.json",
            "data\upgrades\upgrade-catalog.json",
            "data\contracts\contract-catalog.json",
            "data\maps\texas-high-plains.json",
            "data\maps\nebraska-great-plains.json",
            "data\turbines\mega-onshore-9mw.json"
        )
        if ($PackageMode -eq "Portable") {
            $RequiredSmokeFiles += "Create-Desktop-Shortcut.cmd"
        }

        foreach ($rel in $RequiredSmokeFiles) {
            $full = Join-Path $SmokeRoot $rel
            if (-not (Test-Path $full)) {
                throw "Isolated smoke check failed: missing required file '$rel'."
            }
        }

        # Verify 1:1 exact parity and SHA-256 checksums against RELEASE-MANIFEST.txt
        $ExtractedManifestPath = Join-Path $SmokeRoot "RELEASE-MANIFEST.txt"
        $ManifestEntries = @{}
        foreach ($line in Get-Content -Path $ExtractedManifestPath) {
            if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith("#")) { continue }
            if ($line -match '^([0-9a-f]{64})\s+(\d+)\s+(.+)$') {
                $ManifestEntries[$Matches[3].Trim()] = @{
                    Hash  = $Matches[1].ToLowerInvariant()
                    Bytes = [long]$Matches[2]
                }
            }
            else {
                throw "Isolated smoke check failed: malformed manifest line '$line'."
            }
        }

        $ExtractedFiles = @(Get-ChildItem -Path $SmokeRoot -File -Recurse)
        $VerifiedCount = 0
        foreach ($ef in $ExtractedFiles) {
            $rel = Get-RelativeUnixPath -BaseDir $SmokeRoot -FullPath $ef.FullName
            if ($rel -eq "RELEASE-MANIFEST.txt") { continue }
            if (-not $ManifestEntries.ContainsKey($rel)) {
                throw "Isolated smoke check failed: unlisted extra file present in archive: '$rel'."
            }
            $expected = $ManifestEntries[$rel]
            if ($ef.Length -ne $expected.Bytes) {
                throw "Isolated smoke check failed: size mismatch for '$rel' (expected $($expected.Bytes), actual $($ef.Length))."
            }
            $actualHash = (Get-FileHash -Path $ef.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($actualHash -ne $expected.Hash) {
                throw "Isolated smoke check failed: SHA-256 mismatch for '$rel'."
            }
            $VerifiedCount++
        }

        if ($VerifiedCount -ne $ManifestEntries.Count) {
            throw "Isolated smoke check failed: manifest listed $($ManifestEntries.Count) file(s) but only $VerifiedCount existed in extracted archive."
        }

        Write-Host "    Isolated ZIP extraction & 1:1 SHA-256 manifest verification PASSED ($VerifiedCount/$VerifiedCount files)." -ForegroundColor Green

        $ExtractedExePath = Join-Path $SmokeRoot $ExeFileName
        Write-Host "==> Verifying extracted executable binary integrity" -ForegroundColor Cyan
        Assert-ValidWindParkExecutable `
            -ExecutablePath $ExtractedExePath `
            -ExpectedNumericVersion $NumericVersion `
            -ExpectedSemVer $Version `
            -PackageMode $PackageMode

        $SmokeLogDir = Join-Path $TempSmokeDir "smoke-run"
        New-Item -ItemType Directory -Path $SmokeLogDir -Force | Out-Null
        Write-Host "==> Running live boot smoke test: $ExeFileName --release-smoke-test" -ForegroundColor Cyan
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ExtractedExePath
        $psi.WorkingDirectory = $SmokeRoot
        $psi.Arguments = "--release-smoke-test --out `"$SmokeLogDir`""
        $psi.UseShellExecute = $false
        $proc = [System.Diagnostics.Process]::Start($psi)
        if (-not $proc) {
            throw "Isolated boot smoke test failed: Process.Start returned null for '$ExtractedExePath'."
        }
        try {
            if (-not $proc.WaitForExit(90000)) {
                try { $proc.Kill() } catch { }
                throw "Isolated boot smoke test timed out after 90 seconds for '$ExtractedExePath'."
            }
            $smokeLogPath = Join-Path $SmokeLogDir "release-smoke-test.log"
            $smokeOutput = if (Test-Path -LiteralPath $smokeLogPath) { Get-Content -LiteralPath $smokeLogPath -Raw } else { "(no release-smoke-test.log written)" }
            if ($proc.ExitCode -ne 0) {
                throw "Isolated boot smoke test failed with exit code $($proc.ExitCode). Output:`n$smokeOutput"
            }
            if ($smokeOutput -notmatch 'RELEASE-SMOKE-OK') {
                throw "Isolated boot smoke test did not emit RELEASE-SMOKE-OK. Output:`n$smokeOutput"
            }
            $smokeSummary = ($smokeOutput -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) -join " | "
            Write-Host "    Live boot smoke test PASSED: $smokeSummary" -ForegroundColor Green
        }
        finally {
            $proc.Dispose()
        }
    }
    finally {
        if (Test-Path $TempSmokeDir) {
            Remove-Item -Path $TempSmokeDir -Recurse -Force
        }
    }
}

# Final summary
$AllFiles = @(Get-ChildItem -Path $PublishDir -File -Recurse)
$FinalBytes = ($AllFiles | Measure-Object -Property Length -Sum).Sum

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark v$Version ($PackageMode) Release Package READY" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Staged Folder   : $PublishDir ($($AllFiles.Count) files, $(Format-ByteSize -Bytes $FinalBytes))"
Write-Host "  Manifest        : $DistManifestPath"
if (-not $SkipZip -and (Test-Path $ZipPath)) {
    $ZipBytes = (Get-Item $ZipPath).Length
    $ZipHash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  Portable Zip    : $ZipPath ($(Format-ByteSize -Bytes $ZipBytes))"
    Write-Host "  Checksums File  : $ChecksumsPath"
    Write-Host "  ZIP SHA-256     : $ZipHash"
}
Write-Host ""
