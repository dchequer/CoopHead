param(
    [string]$CupheadDir = "D:\Games\SteamLibrary\steamapps\common\Cuphead",
    [string]$Version = "5.4.23.6"
)

$ErrorActionPreference = "Stop"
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
