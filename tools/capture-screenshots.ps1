<#
.SYNOPSIS
    End-to-end automated demo-save generator and high-DPI WPF screenshot pipeline (BL-053).

.DESCRIPTION
    1. Validates JSON schemas and tools/demo-screenshots/{scenarios,manifests}/*.json via validate.py.
    2. Builds WindPark.Headless and WindPark.App (default: Release so it never collides with an active Debug instance).
    3. Deterministically regenerates demo saves into gitignored dist/demo-saves/ (unless -SkipGenerate).
    4. Runs WindPark.exe --demo-mode --capture-screenshots to capture full 1080p/4K windows,
       operational dialogs, cropped WP_* elements, optional auto-tracked tutorial callouts,
       paired .txt sidecars, root INDEX.txt, and automatic stale-file pruning into dist/screenshots/.
    5. Optionally copies/encodes curated readmeOutputPath images into docs/images/ when -SyncReadme is passed.

.EXAMPLE
    .\tools\capture-screenshots.ps1
    Full validation, demo-save regeneration, and 4K / 192 DPI (2x) promotional capture into dist/screenshots/.

.EXAMPLE
    .\tools\capture-screenshots.ps1 -Scale 1
    Optional 1080p / 96 DPI (1x) capture.

.EXAMPLE
    .\tools\capture-screenshots.ps1 -Only readme -SkipGenerate -SyncReadme
    Fast re-capture of README hero shots only and refresh docs/images/.

.EXAMPLE
    .\tools\capture-screenshots.ps1 -ListTargets
    Print all supported dialogKey values and discoverable MainWindow WP_* element names.
#>
[CmdletBinding()]
param(
    [ValidateSet(1, 2)]
    [int]$Scale = 2,
    [string]$Only = "",
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$ScenariosPath = "",
    [string]$ManifestPath = "",
    [string]$SavesDir = "",
    [string]$OutDir = "",
    [switch]$SkipValidate,
    [switch]$SkipBuild,
    [switch]$SkipGenerate,
    [switch]$SyncReadme,
    [switch]$SyncSite,
    [switch]$ListTargets
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ValidatorScript = Join-Path $RepoRoot "tools\schema-validator\validate.py"
$HeadlessProj = Join-Path $RepoRoot "src\headless\WindPark.Headless.csproj"
$AppProj = Join-Path $RepoRoot "src\app\WindPark.App.csproj"

if ([string]::IsNullOrWhiteSpace($ScenariosPath)) {
    $ScenariosPath = Join-Path $RepoRoot "tools\demo-screenshots\scenarios"
}
if ([string]::IsNullOrWhiteSpace($ManifestPath)) {
    $ManifestPath = Join-Path $RepoRoot "tools\demo-screenshots\manifests"
}
if ([string]::IsNullOrWhiteSpace($SavesDir)) {
    $SavesDir = Join-Path $RepoRoot "dist\demo-saves"
}
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $RepoRoot "dist\screenshots"
}

function Invoke-Checked {
    param(
        [string]$Label,
        [string]$Exe,
        [string[]]$Arguments
    )
    Write-Host "==> $Label" -ForegroundColor Cyan
    Write-Host "    $Exe $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Step '$Label' failed with exit code $LASTEXITCODE."
    }
}

function Invoke-GuiAppChecked {
    param(
        [string]$Label,
        [string]$Exe,
        [string[]]$Arguments,
        [string]$LogFile = ""
    )
    Write-Host "==> $Label" -ForegroundColor Cyan
    Write-Host "    $Exe $($Arguments -join ' ')" -ForegroundColor DarkGray
    if ($LogFile -and (Test-Path $LogFile)) {
        Remove-Item -Path $LogFile -Force
    }
    $quotedArgs = ($Arguments | ForEach-Object {
        if ($_ -match '\s') { '"' + $_ + '"' } else { $_ }
    }) -join ' '
    $proc = Start-Process -FilePath $Exe -ArgumentList $quotedArgs -Wait -PassThru
    if ($LogFile -and (Test-Path $LogFile)) {
        Get-Content -Path $LogFile | ForEach-Object { Write-Host "    $_" }
    }
    if ($proc.ExitCode -ne 0) {
        throw "Step '$Label' failed with exit code $($proc.ExitCode)."
    }
}

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " WindPark Automated Demo & Screenshot Pipeline (BL-053)" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host "  Configuration : $Configuration"
Write-Host "  Render Scale  : ${Scale}x ($($Scale * 96) DPI)"
Write-Host "  Filter (-Only): $(if ($Only) { $Only } else { '(all)' })"
Write-Host "  Saves Dir     : $SavesDir"
Write-Host "  Output Dir    : $OutDir"
Write-Host "  Sync README   : $SyncReadme"
Write-Host "  Sync Site     : $SyncSite"
Write-Host ""

# 1. Schema & manifest validation
if (-not $SkipValidate) {
    $UvCmd = Get-Command "uv" -ErrorAction SilentlyContinue
    if ($UvCmd) {
        Invoke-Checked -Label "Validate schemas, scenarios & screenshot manifests" -Exe "uv" -Arguments @("run", "--offline", $ValidatorScript)
    }
    else {
        Invoke-Checked -Label "Validate schemas, scenarios & screenshot manifests" -Exe "python" -Arguments @($ValidatorScript)
    }
}

# 2. Build Headless & WPF App
if (-not $SkipBuild) {
    Invoke-Checked -Label "Build WindPark.Headless ($Configuration)" -Exe "dotnet" -Arguments @(
        "build", $HeadlessProj, "-c", $Configuration, "--no-restore", "-p:UseSharedCompilation=false", "-nr:false", "-m:1"
    )
    Invoke-Checked -Label "Build WindPark.App ($Configuration)" -Exe "dotnet" -Arguments @(
        "build", $AppProj, "-c", $Configuration, "--no-restore", "-p:UseSharedCompilation=false", "-nr:false", "-m:1"
    )
}

$HeadlessExe = Join-Path $RepoRoot "src\headless\bin\$Configuration\net10.0\WindPark.Headless.exe"
$AppExe = Join-Path $RepoRoot "src\app\bin\$Configuration\net10.0-windows\WindPark.exe"

if (-not (Test-Path $AppExe)) {
    throw "Built WindPark.exe not found at '$AppExe'."
}

if ($ListTargets) {
    $listLog = Join-Path $OutDir "capture-targets.log"
    Invoke-GuiAppChecked -Label "List discoverable capture dialog keys & WP_* elements" -Exe $AppExe -Arguments @("--list-targets", "--out", $OutDir) -LogFile $listLog
    exit 0
}

# 3. Generate deterministic demo saves headlessly
if (-not $SkipGenerate) {
    if (-not (Test-Path $HeadlessExe)) {
        throw "Built WindPark.Headless.exe not found at '$HeadlessExe'."
    }

    $genArgs = @("--generate-demo-saves", "--scenarios", $ScenariosPath, "--out", $SavesDir)
    Invoke-Checked -Label "Generate deterministic demo saves" -Exe $HeadlessExe -Arguments $genArgs
}

# 4. Run in-process WPF screenshot capture harness
$capArgs = @(
    "--demo-mode",
    "--capture-screenshots",
    "--manifest", $ManifestPath,
    "--saves-dir", $SavesDir,
    "--out", $OutDir,
    "--scale", "$Scale"
)
if (-not [string]::IsNullOrWhiteSpace($Only)) {
    $capArgs += @("--only", $Only)
}

$capLog = Join-Path $OutDir "capture.log"
Invoke-GuiAppChecked -Label "Capture WPF screenshots & generate .txt sidecars" -Exe $AppExe -Arguments $capArgs -LogFile $capLog

# 5. Optional README image sync (docs/images/)
if ($SyncReadme) {
    Write-Host "==> Syncing curated README screenshots into docs/images/" -ForegroundColor Cyan
    Add-Type -AssemblyName PresentationCore
    Add-Type -AssemblyName WindowsBase

    $manifestFiles = if (Test-Path -Path $ManifestPath -PathType Leaf) {
        @(Get-Item $ManifestPath)
    }
    else {
        @(Get-ChildItem -Path $ManifestPath -Filter "*.json" -File | Sort-Object Name)
    }

    $syncedCount = 0
    foreach ($mf in $manifestFiles) {
        $doc = Get-Content -Path $mf.FullName -Raw | ConvertFrom-Json
        foreach ($shot in $doc.shots) {
            if (-not ($shot.PSObject.Properties.Name -contains "readmeOutputPath") -or [string]::IsNullOrWhiteSpace($shot.readmeOutputPath)) {
                continue
            }

            $srcPng = Join-Path (Join-Path $OutDir ($shot.categoryFolder -replace '/', '\')) $shot.filename
            if (-not (Test-Path $srcPng)) {
                Write-Host "    [SKIP] Source not present for '$($shot.id)': $srcPng" -ForegroundColor Yellow
                continue
            }

            $destFull = Join-Path $RepoRoot ($shot.readmeOutputPath -replace '/', '\')
            $destDir = Split-Path -Path $destFull -Parent
            if (-not (Test-Path $destDir)) {
                New-Item -ItemType Directory -Path $destDir -Force | Out-Null
            }

            $destExt = [System.IO.Path]::GetExtension($destFull).ToLowerInvariant()
            if ($destExt -eq ".jpg" -or $destExt -eq ".jpeg") {
                $bitmap = New-Object System.Windows.Media.Imaging.BitmapImage
                $bitmap.BeginInit()
                $bitmap.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
                $bitmap.UriSource = New-Object System.Uri($srcPng)
                $bitmap.EndInit()
                $bitmap.Freeze()

                $jpgEncoder = New-Object System.Windows.Media.Imaging.JpegBitmapEncoder
                $jpgEncoder.QualityLevel = 92
                $jpgEncoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
                $fs = [System.IO.File]::Open($destFull, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
                try {
                    $jpgEncoder.Save($fs)
                }
                finally {
                    $fs.Dispose()
                }
            }
            else {
                Copy-Item -Path $srcPng -Destination $destFull -Force
            }

            $kb = [math]::Round((Get-Item $destFull).Length / 1KB, 1)
            Write-Host "    [SYNCED] $($shot.readmeOutputPath) ($kb KB)" -ForegroundColor Green
            $syncedCount++
        }
    }

    Write-Host "    Synced $syncedCount README image(s)." -ForegroundColor Green
}

# 6. Optional website WebP/OG sync (site/assets/images/)
if ($SyncSite) {
    $SiteSyncScript = Join-Path $RepoRoot "tools\demo-screenshots\sync_site_images.py"
    $UvCmd = Get-Command "uv" -ErrorAction SilentlyContinue
    if ($UvCmd) {
        Invoke-Checked -Label "Sync optimized WebP/OG screenshots into site/assets/images/" -Exe "uv" -Arguments @("run", "--with", "pillow", "python", $SiteSyncScript, $RepoRoot, $ManifestPath, $OutDir)
    }
    else {
        Invoke-Checked -Label "Sync optimized WebP/OG screenshots into site/assets/images/" -Exe "python" -Arguments @($SiteSyncScript, $RepoRoot, $ManifestPath, $OutDir)
    }
}

Write-Host ""
Write-Host "DONE. Inspect '$OutDir\INDEX.txt' for the full asset catalog." -ForegroundColor Green
