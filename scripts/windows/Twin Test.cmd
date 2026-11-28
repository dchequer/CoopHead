@echo off
rem Platform: Windows only (PowerShell + Cuphead.exe).
rem Double-click: opens two Cuphead windows (host left = gamepad, guest right = keyboard) for local co-op testing.
rem Works from scripts\windows\ in the repo and from the release zip root.
set "TWIN=%~dp0twin-test.ps1"
if not exist "%TWIN%" set "TWIN=%~dp0scripts\twin-test.ps1"
if not exist "%TWIN%" set "TWIN=%~dp0scripts\windows\twin-test.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%TWIN%" %*
