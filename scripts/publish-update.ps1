<#
.SYNOPSIS
    Publishes a new CoopHead plugin build as a GitHub Release so every existing
    CoopHeadInstaller.exe picks it up automatically (on "Install/Update" and on "Launch Cuphead").
    No new installer exe has to be built or shared.

.DESCRIPTION
    1. Builds CoopHead.Plugin (Release) and runs the tests.
    2. Writes dist\update\ with the plugin DLLs + coophead-manifest.json (version, tag, SHA-256 per file).
    3. Creates a GitHub Release (marked "latest") with those files using the GitHub CLI (gh).

    Requires: gh (winget install GitHub.cli) authenticated with `gh auth login`.

.EXAMPLE
    .\scripts\publish-update.ps1 -Notes "Fix boss HP desync"
.EXAMPLE
    .\scripts\publish-update.ps1 -DryRun   # build + manifest only, no release
#>
param(
    [string]$Configuration = "Release",
    [string]$Notes = "",
    [switch]$DryRun,
    [switch]$SkipTests,
    [switch]$AllowDirty
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$updateDir = Join-Path $repoRoot "dist\update"
$pluginBin = Join-Path $repoRoot "src\CoopHead.Plugin\bin\$Configuration\net35"
$files = @("CoopHead.Plugin.dll", "CoopHead.Core.dll")

Push-Location $repoRoot
try {
    $dirty = git status --porcelain
    if ($dirty -and -not $AllowDirty -and -not $DryRun) {
        throw "Working tree has uncommitted changes. Commit/push first (or pass -AllowDirty) so the release matches a commit."
    }
    $commit = (git rev-parse --short HEAD).Trim()
    $branch = (git rev-parse --abbrev-ref HEAD).Trim()

    Write-Host "1/4 Building CoopHead.Plugin ($Configuration)..."
    dotnet build (Join-Path $repoRoot "src\CoopHead.Plugin\CoopHead.Plugin.csproj") -c $Configuration -p:CopyToCupheadPlugins=false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if (-not $SkipTests) {
        Write-Host "2/4 Running CoopHead.Tests..."
        dotnet test (Join-Path $repoRoot "tests\CoopHead.Tests\CoopHead.Tests.csproj") -c $Configuration
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } else {
        Write-Host "2/4 Tests skipped."
    }

    Write-Host "3/4 Writing update manifest..."
    if (Test-Path $updateDir) { Remove-Item $updateDir -Recurse -Force }
    New-Item -ItemType Directory -Force $updateDir | Out-Null

    [xml]$props = Get-Content (Join-Path $repoRoot "Directory.Build.props")
    $baseVersion = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
    $now = (Get-Date).ToUniversalTime()
    $stamp = $now.ToString("yyyyMMdd.HHmm")
    $version = "$baseVersion+$stamp.$commit"
    $tag = "plugin-v$baseVersion-$($now.ToString('yyyyMMdd-HHmmss'))"

    $fileEntries = @()
    foreach ($name in $files) {
        $src = Join-Path $pluginBin $name
        if (-not (Test-Path $src)) { throw "Missing build output: $src" }
        $dest = Join-Path $updateDir $name
        Copy-Item $src $dest
        $fileEntries += [ordered]@{
            name   = $name
            sha256 = (Get-FileHash $dest -Algorithm SHA256).Hash.ToLowerInvariant()
            size   = (Get-Item $dest).Length
        }
    }

    $manifest = [ordered]@{
        version      = $version
        tag          = $tag
        commit       = $commit
        publishedUtc = $now.ToString("o")
        files        = $fileEntries
    }
    $manifestPath = Join-Path $updateDir "coophead-manifest.json"
    # UTF-8 without BOM so the installer's JSON parser is happy on Windows PowerShell 5.1 too.
    [System.IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "    version $version  tag $tag"

    if ($DryRun) {
        Write-Host "4/4 Dry run: release NOT created. Files are in $updateDir"
        return
    }

    Write-Host "4/4 Creating GitHub Release $tag..."
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw "GitHub CLI (gh) not found. Install it with 'winget install GitHub.cli', run 'gh auth login', then re-run this script."
    }
    $fullCommit = (git rev-parse HEAD).Trim()
    git fetch origin --quiet
    if (-not (git branch -r --contains $fullCommit)) {
        throw "Commit $commit is not pushed to origin yet. Run 'git push' first so the release tag points at a published commit."
    }
    if (-not $Notes) { $Notes = "CoopHead plugin build $version (commit $commit on $branch)." }

    $assets = @($manifestPath) + ($files | ForEach-Object { Join-Path $updateDir $_ })
    gh release create $tag @assets --title "CoopHead $version" --notes $Notes --target $fullCommit --latest
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Done! Every CoopHeadInstaller.exe will now download $version on Install/Update or Launch."
}
finally {
    Pop-Location
}
