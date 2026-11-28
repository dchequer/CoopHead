<#
.SYNOPSIS
    Windows only: builds CoopHead.Plugin, runs CoopHead.Tests, and publishes CoopHeadInstaller.exe.

.DESCRIPTION
    Platform: Windows only (PowerShell). CoopHeadInstaller is a Windows WPF (.NET 9 win-x64) app.
    On macOS/Linux, run ./scripts/macos/dev.sh build and ./scripts/macos/dev.sh test instead.
#>
param(
    [string]$Configuration = "Release",
    # Release version stamped on the installer exe and on the plugin bundled inside it (e.g. 0.1.1).
    # Defaults to <Version> in Directory.Build.props.
    [string]$Version = "",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script only runs on Windows (CoopHeadInstaller is a Windows WPF app). On macOS/Linux, run ./scripts/macos/dev.sh build and ./scripts/macos/dev.sh test."
}
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$distDir = Join-Path $repoRoot "dist"
$versionArgs = @()
if ($Version) { $versionArgs = @("-p:Version=$Version") }

Write-Host "1/3 Building CoopHead.Plugin ($Configuration)..."
dotnet build (Join-Path $repoRoot "src\CoopHead.Plugin\CoopHead.Plugin.csproj") -c $Configuration -p:CopyToCupheadPlugins=false @versionArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
    Write-Host "2/3 Running CoopHead.Tests..."
    dotnet test (Join-Path $repoRoot "tests\CoopHead.Tests\CoopHead.Tests.csproj") -c $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Host "2/3 Tests skipped."
}

Write-Host "3/3 Publishing single-file CoopHeadInstaller.exe..."
dotnet publish (Join-Path $repoRoot "src\CoopHead.Installer\CoopHead.Installer.csproj") `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    @versionArgs `
    -o $distDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $distDir "CoopHeadInstaller.exe"
Write-Host "Done! Standalone installer created at: $exe"
