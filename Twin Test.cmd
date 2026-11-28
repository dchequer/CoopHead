@echo off
rem Double-click: opens two Cuphead windows (host left = gamepad, guest right = keyboard) for local co-op testing.
rem Works from the repo root and from the release zip (both keep the script in .\scripts\).
set "TWIN=%~dp0scripts\twin-test.ps1"
if not exist "%TWIN%" set "TWIN=%~dp0twin-test.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%TWIN%" %*
