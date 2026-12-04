<#
.SYNOPSIS
    Windows only: builds on Windows and attaches release assets to an existing GitHub draft or published release.

.DESCRIPTION
    Platform: Windows only (PowerShell). Mirrors scripts/macos/attach-release.sh.

    By default, existing CoopHeadInstaller.exe on the release is kept byte-for-byte. Missing
    CoopHeadInstaller.exe is built and attached. Pass -WithLauncher to rebuild and replace it,
    or -LauncherOnly to update only CoopHeadInstaller.exe.
    Requires GitHub CLI (gh), .NET 9 SDK, and Cuphead + BepInEx 5 when building plugin files.
    Supports both vX.Y.Z and launcher-vX.Y.Z (with -LauncherOnly) releases.
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$Configuration = "Release",
    [switch]$WithLauncher,
    [switch]$LauncherOnly,
    [switch]$SkipLauncher,
    [switch]$SkipTests,
    [switch]$DryRun,
    [switch]$AllowDirty,
    [switch]$AllowNonMaster
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script requires Windows."
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "-Version must look like 0.2.7."
}
if ($SkipLauncher -and ($WithLauncher -or $LauncherOnly)) {
    throw "-SkipLauncher cannot be combined with -WithLauncher or -LauncherOnly."
}
if (-not $DryRun -and -not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "Required command not found: gh (winget install GitHub.cli, then gh auth login)."
}
if (-not $LauncherOnly -and -not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET 9 SDK is required to build plugin files."
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$stageDir = Join-Path $repoRoot "dist\update"
$pluginBin = Join-Path $repoRoot "src\CoopHead.Plugin\bin\$Configuration\net35"
$files = @("CoopHead.Plugin.dll", "CoopHead.Core.dll")

Push-Location $repoRoot
try {
    $dirty = git status --porcelain
    if ($dirty -and -not $AllowDirty -and -not $DryRun) {
        throw "Working tree has uncommitted changes. Commit them or pass -AllowDirty."
    }
    $branch = (git rev-parse --abbrev-ref HEAD).Trim()
    if ($branch -ne "master" -and -not $AllowNonMaster -and -not $DryRun) {
        throw "Run from master (current branch: $branch), or pass -AllowNonMaster."
    }

    $headCommit = (git rev-parse HEAD).Trim()
    $shortCommit = $headCommit.Substring(0, 7)

    $tag = "v$Version"
    $existingAssets = @()
    $buildLauncher = $false

    if (-not $DryRun) {
        gh release view $tag --json tagName 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0 -and $LauncherOnly) {
            $launcherTag = "launcher-v$Version"
            gh release view $launcherTag --json tagName 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) {
                $tag = $launcherTag
            }
        }
        $targetCommit = (gh release view $tag --json targetCommitish -q .targetCommitish 2>$null)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($targetCommit)) {
            throw "Release $tag not found on GitHub."
        }
        $targetCommit = $targetCommit.Trim()

        git fetch origin --tags --quiet
        $tagCommit = (git rev-parse --verify "refs/tags/$tag^{commit}" 2>$null)
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($tagCommit)) {
            $releaseCommit = $tagCommit.Trim()
        } elseif ($targetCommit -match '^[0-9a-fA-F]{7,40}$') {
            $releaseCommit = (git rev-parse "$targetCommit^{commit}").Trim()
        } else {
            throw "Cannot resolve target commit '$targetCommit' for $tag."
        }
        if ($headCommit -ne $releaseCommit) {
            throw "Release $tag targets $releaseCommit, but HEAD is $headCommit. Check out the release commit first."
        }

        $existingAssets = @(gh release view $tag --json assets --jq '.assets[].name')
        $hasInstaller = $existingAssets -contains "CoopHeadInstaller.exe"
        if ($SkipLauncher -and -not $hasInstaller) {
            throw "Release $tag is missing CoopHeadInstaller.exe; drop -SkipLauncher to build it."
        }
        if ($WithLauncher -or $LauncherOnly -or (-not $SkipLauncher -and -not $hasInstaller)) {
            $buildLauncher = $true
        }
    } else {
        # DryRun builds locally (always builds launcher when -WithLauncher or -LauncherOnly).
        $buildLauncher = [bool]($WithLauncher -or $LauncherOnly)
    }

    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Force $stageDir | Out-Null
    $assetsToUpload = New-Object System.Collections.Generic.List[string]
    $installerExe = Join-Path $repoRoot "dist\CoopHeadInstaller.exe"

    if ($buildLauncher) {
        Write-Host "Building Windows launcher for $tag..."
        $buildArgs = @{ Configuration = $Configuration; Version = $Version; SkipPlugin = $true }
        if ($SkipTests -or -not $LauncherOnly) { $buildArgs.SkipTests = $true }
        & (Join-Path $PSScriptRoot "build-launcher.ps1") @buildArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        $stagedExe = Join-Path $stageDir "CoopHeadInstaller.exe"
        Copy-Item $installerExe $stagedExe -Force
        $assetsToUpload.Add($stagedExe)
    } else {
        Write-Host "Keeping existing Windows launcher asset on $tag."
    }

    if (-not $LauncherOnly) {
        Write-Host "Building plugin for $tag..."
        dotnet build (Join-Path $repoRoot "src\CoopHead.Plugin\CoopHead.Plugin.csproj") -c $Configuration -p:CopyToCupheadPlugins=false "-p:Version=$Version"
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        if (-not $SkipTests) {
            dotnet test (Join-Path $repoRoot "tests\CoopHead.Tests\CoopHead.Tests.csproj") -c $Configuration
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }

        $now = (Get-Date).ToUniversalTime()
        $fileEntries = @()
        foreach ($name in $files) {
            $src = Join-Path $pluginBin $name
            if (-not (Test-Path $src)) { throw "Missing build output: $src" }
            $dest = Join-Path $stageDir $name
            Copy-Item $src $dest -Force
            $assetsToUpload.Add($dest)
            $fileEntries += [ordered]@{
                name   = $name
                sha256 = (Get-FileHash $dest -Algorithm SHA256).Hash.ToLowerInvariant()
                size   = (Get-Item $dest).Length
            }
        }

        $manifest = [ordered]@{
            version      = $Version
            tag          = $tag
            commit       = $shortCommit
            publishedUtc = $now.ToString("o")
            files        = $fileEntries
        }
        $manifestPath = Join-Path $stageDir "coophead-manifest.json"
        [System.IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
        $assetsToUpload.Add($manifestPath)

        $zipName = "CoopHead-$Version.zip"
        if ($DryRun -or $buildLauncher -or -not ($existingAssets -contains $zipName)) {
            $zipStage = Join-Path $stageDir "zip"
            New-Item -ItemType Directory -Force (Join-Path $zipStage "scripts") | Out-Null
            if ($buildLauncher) {
                Copy-Item $installerExe $zipStage -Force
            } else {
                gh release download $tag --pattern CoopHeadInstaller.exe --dir $zipStage
                if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            }
            Copy-Item (Join-Path $PSScriptRoot "Twin Test.cmd") $zipStage -Force
            Copy-Item (Join-Path $PSScriptRoot "twin-test.ps1") (Join-Path $zipStage "scripts") -Force
            $readme = @"
CoopHead $Version

1. Run CoopHeadInstaller.exe and click "Install CoopHead" (it finds Cuphead automatically).
   Later updates download when you click Update or Launch Cuphead.
2. Play online: in Cuphead's main menu choose MULTIPLAYER to invite a Steam friend.
3. Test co-op alone on one PC: double-click "Twin Test.cmd".
   Left window = host (gamepad only), right window = guest (keyboard only).
"@
            [System.IO.File]::WriteAllText((Join-Path $zipStage "README.txt"), $readme, (New-Object System.Text.UTF8Encoding($false)))
            $zipPath = Join-Path $stageDir $zipName
            Compress-Archive -Path (Join-Path $zipStage "*") -DestinationPath $zipPath -CompressionLevel Optimal
            Remove-Item $zipStage -Recurse -Force
            $assetsToUpload.Add($zipPath)
        }
    }

    if ($DryRun) {
        Write-Host ("Dry run: staged " + ($assetsToUpload -join ", "))
        return
    }

    gh release upload $tag @($assetsToUpload) --clobber
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if (-not $LauncherOnly) {
        $body = (gh release view $tag --json body -q .body) -join "`n"
        $kept = @()
        $inNote = $false
        foreach ($line in ($body -split "`r?`n")) {
            if ($line -match '^>\s*\*\*Draft Note') { $inNote = $true; continue }
            if ($inNote -and $line -match '^>') { continue }
            $inNote = $false
            $kept += $line
        }
        $newBody = (($kept -join "`n") -replace "(`n){3,}", "`n`n").TrimEnd() + "`n"
        $notesFile = Join-Path $stageDir "release-notes.md"
        [System.IO.File]::WriteAllText($notesFile, $newBody, (New-Object System.Text.UTF8Encoding($false)))
        gh release edit $tag --notes-file $notesFile
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    Write-Host "Attached Windows release assets to $tag."
}
finally {
    Pop-Location
}
