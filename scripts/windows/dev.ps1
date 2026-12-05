<#
.SYNOPSIS
    Windows development entrypoint mirroring scripts/macos/dev.sh and scripts/linux/dev.sh.

.EXAMPLE
    .\scripts\windows\dev.ps1 test
    .\scripts\windows\dev.ps1 build
    .\scripts\windows\dev.ps1 install-bepinex
    .\scripts\windows\dev.ps1 twin -SwapRoles
    .\scripts\windows\dev.ps1 launcher -SkipPlugin
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet("test", "build", "install-bepinex", "twin", "launcher", "help")]
    [string]$Command = "help",
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RemainingArgs
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script requires Windows."
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

# VS Code C# Dev Kit injects .NET 10 MSBuild hooks (Microsoft.NET.ProjectData.targets / EnableProjectDataOnBuild)
# into integrated terminals, which fails under this repo's pinned .NET 9 SDK with MSB4062 (System.Runtime 10.0.0.0).
$env:EnableProjectDataOnBuild = "false"
$env:EnableProjectDataInProjectFolder = "false"
foreach ($hookVar in @(
    "CustomBeforeMicrosoftCommonProps",
    "CustomAfterMicrosoftCommonProps",
    "CustomBeforeMicrosoftCommonTargets",
    "CustomAfterMicrosoftCommonTargets",
    "CustomBeforeMicrosoftCSharpTargets",
    "CustomAfterMicrosoftCSharpTargets"
)) {
    $val = [System.Environment]::GetEnvironmentVariable($hookVar)
    if ($val -and ($val -match 'csdevkit|ProjectData|BuildX')) {
        Remove-Item "Env:$hookVar" -ErrorAction SilentlyContinue
    }
}

switch ($Command) {
    "test" {
        dotnet test (Join-Path $repoRoot "tests\CoopHead.Tests\CoopHead.Tests.csproj") -c Release -p:EnableProjectDataOnBuild=false @RemainingArgs
        exit $LASTEXITCODE
    }
    "build" {
        dotnet build (Join-Path $repoRoot "CoopHead.Dev.slnf") -c Release -p:EnableProjectDataOnBuild=false @RemainingArgs
        exit $LASTEXITCODE
    }
    "install-bepinex" {
        & (Join-Path $PSScriptRoot "install-bepinex.ps1") @RemainingArgs
    }
    "twin" {
        & (Join-Path $PSScriptRoot "twin-test.ps1") @RemainingArgs
    }
    "launcher" {
        & (Join-Path $PSScriptRoot "build-launcher.ps1") @RemainingArgs
    }
    default {
        Write-Host @"
Usage: scripts\windows\dev.ps1 <command> [args]

Commands:
  test             Run CoopHead.Tests (xUnit); Cuphead is not needed
  build            Build CoopHead.Dev.slnf and deploy plugin into Cuphead
  install-bepinex  Install BepInEx 5.4.23.6 (x64), verified by SHA-256
  twin             Launch two local UDP game instances (pass -SwapRoles)
  launcher         Build standalone dist\CoopHeadInstaller.exe (pass -SkipPlugin)
"@
    }
}
