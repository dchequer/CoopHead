<#
.SYNOPSIS
    Windows only: opens two Cuphead windows side by side, connected to each other over local UDP,
    so co-op can be tested on one PC without a second player.

.DESCRIPTION
    Platform: Windows only (Windows PowerShell 5.1+ / PowerShell on Windows). For macOS, use
    scripts\macos\Twin Test.command or scripts\macos\dev.sh twin.

    Left window : Host  (PlayerOne), controlled ONLY with the gamepad.
    Right window: Guest (PlayerTwo), controlled ONLY with the keyboard/mouse (keep it focused).
    Both windows keep animating while unfocused (the CoopHead plugin enables run-in-background and
    background controller input when started this way).

    The game's display/input settings (HKCU\Software\Studio MDHR\Cuphead) are backed up first and
    restored when both windows are closed, so your normal fullscreen setup is untouched.

    Double-click "scripts\windows\Twin Test.cmd" (or "Twin Test.cmd" in the release zip) to run this.

.PARAMETER SwapRoles
    Put the Guest on the left (gamepad) and the Host on the right (keyboard).

.PARAMETER DevDebug
    Start both windows with the developer sync debug view enabled (press F10 in game).
#>
param(
    [string]$CupheadDir = "",
    [switch]$SwapRoles,
    [switch]$DevDebug,
    [int]$HostPort = 27055,
    [int]$GuestPort = 27056
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script only runs on Windows. On macOS, use scripts/macos/dev.sh twin (or scripts/macos/Twin Test.command)."
}
$regKey = "HKCU\Software\Studio MDHR\Cuphead"

function Find-CupheadDir {
    $candidates = @()
    $steam = (Get-ItemProperty "HKCU:\Software\Valve\Steam" -Name SteamPath -ErrorAction SilentlyContinue).SteamPath
    if ($steam) {
        $steam = $steam -replace '/', '\'
        $vdf = Join-Path $steam "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            $text = Get-Content $vdf -Raw
            foreach ($m in [regex]::Matches($text, '"path"\s+"([^"]+)"')) {
                $candidates += ($m.Groups[1].Value -replace '\\\\', '\')
            }
        }
        $candidates += $steam
    }
    $candidates += "C:\Program Files (x86)\Steam", "D:\Games\SteamLibrary", "D:\SteamLibrary", "E:\SteamLibrary"
    foreach ($lib in $candidates) {
        $dir = Join-Path $lib "steamapps\common\Cuphead"
        if (Test-Path (Join-Path $dir "Cuphead.exe")) { return $dir }
    }
    return $null
}

function Wait-MainWindow([System.Diagnostics.Process]$proc, [int]$timeoutSec = 60) {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline) {
        if ($proc.HasExited) { return [IntPtr]::Zero }
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { return $proc.MainWindowHandle }
        [System.Threading.Thread]::Sleep(500)
    }
    return [IntPtr]::Zero
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class TwinWin {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
"@
# Physical pixels, so window math matches what Unity uses.
[TwinWin]::SetProcessDPIAware() | Out-Null

try {
    if (-not $CupheadDir) { $CupheadDir = Find-CupheadDir }
    if (-not $CupheadDir -or -not (Test-Path (Join-Path $CupheadDir "Cuphead.exe"))) {
        throw "Cuphead not found. Run with -CupheadDir 'X:\...\steamapps\common\Cuphead'."
    }
    if (Get-Process Cuphead -ErrorAction SilentlyContinue) {
        throw "Cuphead is already running. Close it first."
    }
    if (-not (Test-Path (Join-Path $CupheadDir "BepInEx\plugins\CoopHead\CoopHead.Plugin.dll"))) {
        throw "CoopHead is not installed in $CupheadDir. Install it with CoopHeadInstaller.exe first."
    }
    $exe = Join-Path $CupheadDir "Cuphead.exe"

    # Direct launches (twice) need steam_appid.txt so Steamworks doesn't relaunch through Steam.
    $appIdFile = Join-Path $CupheadDir "steam_appid.txt"
    if (-not (Test-Path $appIdFile)) {
        Set-Content -Path $appIdFile -Value "268910" -NoNewline
    }

    # Back up display/input settings; Unity saves the small windowed size on exit.
    # reg.exe prints its success message on stderr, which PowerShell 5.1 treats as an error: go through cmd.
    $backup = Join-Path $env:TEMP "coophead-twin-settings-backup.reg"
    cmd.exe /c "reg export `"$regKey`" `"$backup`" /y >nul 2>&1"
    $hasBackup = $LASTEXITCODE -eq 0

    # Two 16:9 windows, one per half of the primary screen's work area.
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $w = [int][Math]::Floor($area.Width / 2)
    $h = [int][Math]::Min($area.Height, [Math]::Round($w * 9 / 16))
    $y = $area.Top + [int](($area.Height - $h) / 2)
    $leftX = $area.Left
    $rightX = $area.Left + $w

    $leftRole = if ($SwapRoles) { "guest" } else { "host" }
    $rightRole = if ($SwapRoles) { "host" } else { "guest" }

    function Start-Instance([string]$role, [string]$inputMode, [int]$x) {
        $gameArgs = @(
            "--coop-role=$role", "--coop-input=$inputMode",
            "--coop-host-port=$HostPort", "--coop-guest-port=$GuestPort",
            "--coop-window=$x,$y,$w,$h",
            "-popupwindow", "-screen-fullscreen", "0", "-screen-width", "$w", "-screen-height", "$h"
        )
        if ($DevDebug) { $gameArgs += "--coop-debug" }
        Start-Process -FilePath $exe -WorkingDirectory $CupheadDir -ArgumentList $gameArgs -PassThru
    }

    Write-Host "Cuphead: $CupheadDir"
    Write-Host "Left  : $leftRole (gamepad)  | Right: $rightRole (keyboard)  | ${w}x${h} each"

    $left = Start-Instance $leftRole "gamepad" $leftX
    $leftHwnd = Wait-MainWindow $left
    $right = Start-Instance $rightRole "keyboard" $rightX
    $rightHwnd = Wait-MainWindow $right

    # Unity centers its window and re-applies resolution while booting: keep both pinned for a while.
    $SWP_NOZORDER = 0x0004; $SWP_NOACTIVATE = 0x0010
    $pinUntil = (Get-Date).AddSeconds(30)
    $focused = $false
    while ((Get-Date) -lt $pinUntil -and -not ($left.HasExited -and $right.HasExited)) {
        if ($leftHwnd -ne [IntPtr]::Zero) { [TwinWin]::SetWindowPos($leftHwnd, [IntPtr]::Zero, $leftX, $y, $w, $h, $SWP_NOZORDER -bor $SWP_NOACTIVATE) | Out-Null }
        if ($rightHwnd -ne [IntPtr]::Zero) { [TwinWin]::SetWindowPos($rightHwnd, [IntPtr]::Zero, $rightX, $y, $w, $h, $SWP_NOZORDER -bor $SWP_NOACTIVATE) | Out-Null }
        if (-not $focused -and $rightHwnd -ne [IntPtr]::Zero) {
            [TwinWin]::SetForegroundWindow($rightHwnd) | Out-Null   # keyboard goes to the focused (right) window
            $focused = $true
        }
        [System.Threading.Thread]::Sleep(1000)
    }

    Write-Host ""
    Write-Host "Both windows are running. Gamepad -> left, keyboard -> right (keep the right window focused)."
    Write-Host "Close both games to restore your normal Cuphead display settings."

    while (-not ($left.HasExited -and $right.HasExited)) {
        [System.Threading.Thread]::Sleep(1000)
    }

    if ($hasBackup) {
        cmd.exe /c "reg delete `"$regKey`" /f >nul 2>&1 & reg import `"$backup`" >nul 2>&1"
        if ($LASTEXITCODE -eq 0) {
            Write-Host "Restored your Cuphead display/input settings."
        } else {
            Write-Host "Could not restore settings automatically. Backup: $backup (double-click it to import)." -ForegroundColor Yellow
            Read-Host "Press Enter to close"
        }
    }
}
catch {
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Read-Host "Press Enter to close"
    exit 1
}
