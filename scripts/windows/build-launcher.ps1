<#
.SYNOPSIS
    Windows only: optionally builds CoopHead.Plugin, runs CoopHead.Tests, and publishes CoopHeadInstaller.exe.

.DESCRIPTION
    Platform: Windows only (PowerShell). Publishes CoopHead.Launcher (Avalonia 11, .NET 9 win-x64)
    as a trimmed, compressed, self-contained single-file executable at dist\CoopHeadInstaller.exe.
    Pass -SkipPlugin (e.g. in CI) to publish standalone without Cuphead assemblies.
    On macOS run ./scripts/macos/build-launcher.sh; on Linux run ./scripts/linux/build-launcher.sh.
#>
param(
    [string]$Configuration = "Release",
    # Release version stamped on CoopHeadInstaller.exe (and CoopHead.Plugin when built).
    # Defaults to <Version> in Directory.Build.props.
    [string]$Version = "",
    [switch]$SkipPlugin,
    [switch]$SkipTests,
    [switch]$SkipSelfCheck
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script only runs on Windows. On macOS run ./scripts/macos/build-launcher.sh; on Linux run ./scripts/linux/build-launcher.sh."
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$distDir = Join-Path $repoRoot "dist"
$stageDir = Join-Path $distDir "win-x64-publish"
$versionArgs = @()
if ($Version) { $versionArgs = @("-p:Version=$Version") }

if (-not $SkipPlugin) {
    Write-Host "1/4 Building CoopHead.Plugin ($Configuration)..."
    dotnet build (Join-Path $repoRoot "src\CoopHead.Plugin\CoopHead.Plugin.csproj") -c $Configuration -p:CopyToCupheadPlugins=false @versionArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Host "1/4 Plugin build skipped (-SkipPlugin); CoopHeadInstaller.exe builds standalone without Cuphead assemblies."
}

if (-not $SkipTests) {
    Write-Host "2/4 Running CoopHead.Tests..."
    dotnet test (Join-Path $repoRoot "tests\CoopHead.Tests\CoopHead.Tests.csproj") -c $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Host "2/4 Tests skipped."
}

Write-Host "3/4 Publishing trimmed self-contained CoopHeadInstaller.exe (win-x64)..."
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
dotnet publish (Join-Path $repoRoot "src\CoopHead.Launcher\CoopHead.Launcher.csproj") `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    @versionArgs `
    -o $stageDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force $distDir | Out-Null
$exe = Join-Path $distDir "CoopHeadInstaller.exe"
Copy-Item (Join-Path $stageDir "CoopHeadLauncher.exe") $exe -Force

if (-not $SkipSelfCheck) {
    Write-Host "4/4 Running CoopHeadInstaller.exe --self-check..."
    $stdoutLog = Join-Path ([System.IO.Path]::GetTempPath()) "coophead-self-check.out.log"
    $stderrLog = Join-Path ([System.IO.Path]::GetTempPath()) "coophead-self-check.err.log"
    $proc = Start-Process -FilePath $exe -ArgumentList "--self-check" `
        -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog -Wait -PassThru
    if (Test-Path $stdoutLog) { Get-Content $stdoutLog }
    if (Test-Path $stderrLog) { Get-Content $stderrLog | Write-Warning }
    if ($proc.ExitCode -ne 0) {
        throw "CoopHeadInstaller.exe --self-check exited with code $($proc.ExitCode)."
    }
} else {
    Write-Host "4/4 Self-check skipped."
}

Write-Host "Done! Standalone installer created at: $exe"
