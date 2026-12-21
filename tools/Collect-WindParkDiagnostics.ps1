<#
.SYNOPSIS
    Collects sanitized offline WindPark crash logs, session logs, settings, and
    non-PII system metadata into a single ZIP file for bug reporting.

.DESCRIPTION
    100% offline fallback diagnostic collector for WindPark (BL-091). Use this
    script whenever WindPark fails to launch or crashes before the UI opens.
    Makes zero network connections and automatically scrubs local Windows profile
    paths (C:\Users\<name>), usernames, and machine names before creating the ZIP.

.EXAMPLE
    .\Collect-WindParkDiagnostics.ps1
    Creates WindPark-Diagnostics-<timestamp>.zip on your Windows Desktop.

.EXAMPLE
    .\Collect-WindParkDiagnostics.ps1 -IncludeSaves
    Also includes local career save files (path-scrubbed) for reproducing issues.
#>
[CmdletBinding()]
param(
    [switch]$IncludeSaves,
    [string]$OutputDir = "",
    [string]$UserDataRoot = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function ConvertTo-SanitizedText {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return "" }

    $result = $Text
    $userProfile = [Environment]::GetFolderPath("UserProfile")
    if (-not [string]::IsNullOrWhiteSpace($userProfile)) {
        $trimmed = $userProfile.TrimEnd('\', '/')
        $slash = $trimmed -replace '\\', '/'
        $result = $result.Replace($trimmed, "%USERPROFILE%")
        $result = $result.Replace($slash, "%USERPROFILE%")
    }

    $result = [regex]::Replace($result, '(?i)[A-Z]:\\Users\\[^\\/:*?"<>|\r\n]+', '%USERPROFILE%')
    $result = [regex]::Replace($result, '(?i)[A-Z]:/Users/[^/:*?"<>|\r\n]+', '%USERPROFILE%')

    $userName = $env:USERNAME
    if (-not [string]::IsNullOrWhiteSpace($userName) -and $userName.Length -ge 2) {
        $escapedUser = [regex]::Escape($userName)
        $result = [regex]::Replace($result, "(?i)(?<![A-Za-z0-9_])$escapedUser(?![A-Za-z0-9_])", "<USER>")
    }

    $hostName = $env:COMPUTERNAME
    if (-not [string]::IsNullOrWhiteSpace($hostName) -and $hostName.Length -ge 2) {
        $escapedHost = [regex]::Escape($hostName)
        $result = [regex]::Replace($result, "(?i)(?<![A-Za-z0-9_])$escapedHost(?![A-Za-z0-9_])", "<HOST>")
    }

    return $result
}

$resolvedDataRoot = if ([string]::IsNullOrWhiteSpace($UserDataRoot)) {
    Join-Path ([Environment]::GetFolderPath("LocalApplicationData")) "WindPark"
} else {
    [System.IO.Path]::GetFullPath($UserDataRoot)
}

$resolvedOutputDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    [Environment]::GetFolderPath("Desktop")
} else {
    [System.IO.Path]::GetFullPath($OutputDir)
}

if (-not (Test-Path -LiteralPath $resolvedOutputDir)) {
    New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null
}

$stamp = (Get-Date).ToUniversalTime().ToString("yyyyMMdd-HHmmss")
$zipName = "WindPark-Diagnostics-$stamp.zip"
$zipPath = Join-Path $resolvedOutputDir $zipName
$stagingDir = Join-Path ([System.IO.Path]::GetTempPath()) ("windpark-diag-ps-" + [Guid]::NewGuid().ToString("N"))

Write-Host ""
Write-Host "WindPark Offline Diagnostic Bundle Collector" -ForegroundColor Cyan
Write-Host "  Source Data : $resolvedDataRoot"
Write-Host "  IncludeSaves: $IncludeSaves"
Write-Host ""

try {
    New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
    $includedCount = 0

    $readmeLines = @'
WindPark Offline Diagnostic Bundle (Standalone Collector)
=========================================================
Collected offline with Collect-WindParkDiagnostics.ps1.
WindPark never uploads logs or telemetry automatically.
Local Windows user paths (C:\Users\<name>), usernames, and machine names
were scrubbed before packaging.

How to Submit a Bug Report:
- Primary (GitHub Issues): https://github.com/WindParkSim/WindPark/issues
  Open a new issue and drag-and-drop this ZIP file into the description.
- Alternative (Email): maintainers@windparksim.com
  If you do not have a GitHub account, email this ZIP file and a brief note
  describing what happened directly to the maintainers.
'@
    Set-Content -Path (Join-Path $stagingDir "README-DIAGNOSTICS.txt") -Value $readmeLines -Encoding UTF8
    $includedCount++

    $exeVersion = "unknown"
    $localExe = Join-Path $PSScriptRoot "WindPark.exe"
    if (Test-Path -LiteralPath $localExe) {
        try {
            $vInfo = (Get-Item -LiteralPath $localExe).VersionInfo
            if ($vInfo.ProductVersion) { $exeVersion = $vInfo.ProductVersion }
            elseif ($vInfo.FileVersion) { $exeVersion = $vInfo.FileVersion }
        } catch {
            $exeVersion = "unknown"
        }
    }

    $sysInfo = [ordered]@{
        exportedAtUtc = (Get-Date).ToUniversalTime().ToString("O")
        collector = "Collect-WindParkDiagnostics.ps1"
        appVersion = ConvertTo-SanitizedText -Text $exeVersion
        osVersion = ConvertTo-SanitizedText -Text ([System.Environment]::OSVersion.VersionString)
        os64Bit = [System.Environment]::Is64BitOperatingSystem
        powershellVersion = $PSVersionTable.PSVersion.ToString()
        savesIncluded = [bool]$IncludeSaves
    }
    $sysInfoJson = $sysInfo | ConvertTo-Json -Depth 3
    Set-Content -Path (Join-Path $stagingDir "system-info.json") -Value $sysInfoJson -Encoding UTF8
    $includedCount++

    $logsDir = Join-Path $resolvedDataRoot "logs"
    if (Test-Path -LiteralPath $logsDir) {
        $stagedLogs = Join-Path $stagingDir "logs"
        New-Item -ItemType Directory -Path $stagedLogs -Force | Out-Null
        foreach ($logFile in @(Get-ChildItem -LiteralPath $logsDir -Filter "*.log" -File -ErrorAction SilentlyContinue)) {
            $raw = Get-Content -LiteralPath $logFile.FullName -Raw -Encoding UTF8
            $clean = ConvertTo-SanitizedText -Text $raw
            Set-Content -Path (Join-Path $stagedLogs $logFile.Name) -Value $clean -Encoding UTF8
            $includedCount++
        }
    }

    $settingsFile = Join-Path $resolvedDataRoot "user-settings.json"
    if (Test-Path -LiteralPath $settingsFile) {
        $rawSettings = Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8
        $cleanSettings = ConvertTo-SanitizedText -Text $rawSettings
        Set-Content -Path (Join-Path $stagingDir "user-settings.json") -Value $cleanSettings -Encoding UTF8
        $includedCount++
    }

    if ($IncludeSaves) {
        $savesDir = Join-Path $resolvedDataRoot "saves"
        if (Test-Path -LiteralPath $savesDir) {
            $stagedSaves = Join-Path $stagingDir "saves"
            New-Item -ItemType Directory -Path $stagedSaves -Force | Out-Null
            foreach ($saveFile in @(Get-ChildItem -LiteralPath $savesDir -Filter "*.json" -File -ErrorAction SilentlyContinue)) {
                $rawSave = Get-Content -LiteralPath $saveFile.FullName -Raw -Encoding UTF8
                $userProfile = [Environment]::GetFolderPath("UserProfile").TrimEnd('\', '/')
                $cleanSave = $rawSave.Replace($userProfile.Replace('\', '\\'), "%USERPROFILE%").Replace($userProfile, "%USERPROFILE%")
                Set-Content -Path (Join-Path $stagedSaves $saveFile.Name) -Value $cleanSave -Encoding UTF8
                $includedCount++
            }
        }
    }

    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stagingDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "Diagnostic bundle created ($includedCount files):" -ForegroundColor Green
    Write-Host "  $zipPath" -ForegroundColor White
    Write-Host ""
    Write-Host "How to report this issue:" -ForegroundColor Cyan
    Write-Host "  1. Primary (GitHub Issues): https://github.com/WindParkSim/WindPark/issues"
    Write-Host "     Create a new issue and drag-and-drop the ZIP file above into the description."
    Write-Host "  2. Alternative (Email): maintainers@windparksim.com"
    Write-Host "     If you do not have a GitHub account, email the ZIP file and a brief description directly."
    Write-Host ""
}
finally {
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
