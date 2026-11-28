@echo off
rem Double-click: opens two Cuphead windows (host left = gamepad, guest right = keyboard) for local co-op testing.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\twin-test.ps1" %*
