param(
    [string]$CupheadDir = "D:\Games\SteamLibrary\steamapps\common\Cuphead",
    [int]$HostPort = 27055,
    [int]$GuestPort = 27056
)

$ErrorActionPreference = "Stop"
$exe = Join-Path $CupheadDir "Cuphead.exe"
if (-not (Test-Path $exe)) {
    throw "Cuphead.exe not found at $exe"
}

$appIdFile = Join-Path $CupheadDir "steam_appid.txt"
if (-not (Test-Path $appIdFile)) {
    Set-Content -Path $appIdFile -Value "268910" -NoNewline
    Write-Host "Created steam_appid.txt (268910) for direct launch."
}

Write-Host "Launching Host instance (127.0.0.1:$HostPort -> :$GuestPort)..."
Start-Process -FilePath $exe -WorkingDirectory $CupheadDir -ArgumentList "--coop-role=host --coop-host-port=$HostPort --coop-guest-port=$GuestPort"

Start-Sleep -Seconds 3

Write-Host "Launching Guest instance (127.0.0.1:$GuestPort -> :$HostPort)..."
Start-Process -FilePath $exe -WorkingDirectory $CupheadDir -ArgumentList "--coop-role=guest --coop-host-port=$HostPort --coop-guest-port=$GuestPort"
