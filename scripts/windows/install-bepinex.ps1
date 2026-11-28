<#
.SYNOPSIS
    Windows only: downloads and installs BepInEx x64 into the Windows Cuphead folder.

.DESCRIPTION
    Platform: Windows only (PowerShell). For macOS, run ./scripts/macos/dev.sh install-bepinex.
#>
param(
    [string]$CupheadDir = "D:\Games\SteamLibrary\steamapps\common\Cuphead",
    [string]$Version = "5.4.23.6"
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script only runs on Windows (downloads BepInEx_win_x64). On macOS, run ./scripts/macos/dev.sh install-bepinex."
}
if (-not (Test-Path $CupheadDir)) {
    throw "Cuphead directory not found: $CupheadDir"
}

$url = "https://github.com/BepInEx/BepInEx/releases/download/v$Version/BepInEx_win_x64_$Version.zip"
$zip = Join-Path $env:TEMP "BepInEx_win_x64_$Version.zip"

Write-Host "Downloading BepInEx $Version x64..."
Invoke-WebRequest -Uri $url -OutFile $zip
Expand-Archive -Path $zip -DestinationPath $CupheadDir -Force
Remove-Item $zip -Force
Write-Host "BepInEx installed to $CupheadDir"
