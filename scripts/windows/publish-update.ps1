<#
.SYNOPSIS
    Windows only: publishes a CoopHead release (vX.Y.Z) on GitHub. Every existing CoopHeadInstaller.exe
    picks up the new plugin automatically (on "Install/Update" and on "Launch Cuphead").

.DESCRIPTION
    Platform: Windows only (PowerShell). Packages the Windows Avalonia launcher and plugin release.

    1. Picks the version: -Version if given, otherwise the latest vX.Y.Z release + 1 patch (0.1.0 -> 0.1.1).
    2. Builds the plugin and CoopHeadInstaller.exe stamped with that version, and runs the tests.
    3. Writes dist\update\: plugin DLLs + coophead-manifest.json (what installers download), and
       CoopHead-X.Y.Z.zip (installer exe + two-window test) for people to download and test.
       CoopHeadInstaller.exe is also attached as its own asset.
    4. Creates the GitHub Release "CoopHead X.Y.Z" (tag vX.Y.Z, marked latest) with those assets via gh.

    Requires: gh (winget install GitHub.cli) authenticated with `gh auth login`. Run it from an
    up-to-date master with everything pushed.

.EXAMPLE
    .\scripts\windows\publish-update.ps1 -Notes "Fix boss HP desync"           # 0.1.0 -> 0.1.1
.EXAMPLE
    .\scripts\windows\publish-update.ps1 -Version 0.2.0 -Notes "New features"   # explicit version
.EXAMPLE
    .\scripts\windows\publish-update.ps1 -DryRun                                 # build files only, no release
.EXAMPLE
    .\scripts\windows\publish-update.ps1 -AttachToRelease -Version 0.1.4
    # The CI release v0.1.4 has no plugin files (runners have no Cuphead): build them here at the
    # release's commit, upload manifest + DLLs + zip to it, and drop the "Draft Note" from its notes.
    # Works for drafts and for releases that were already published.
#>
param(
    [string]$Version = "",
    [string]$Notes = "",
    [string]$Configuration = "Release",
    [switch]$DryRun,
    [switch]$SkipTests,
    [switch]$AllowDirty,
    [switch]$AllowNonMaster,
    # Add the plugin files to a release that already exists (keeps CoopHeadInstaller.exe unchanged unless -WithLauncher).
    [switch]$AttachToRelease,
    [switch]$WithLauncher,
    [switch]$SkipLauncher,
    [switch]$LauncherOnly
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script only runs on Windows (publishes the Windows launcher and plugin release)."
}
if ($SkipLauncher -and ($WithLauncher -or $LauncherOnly)) {
    throw "-SkipLauncher cannot be combined with -WithLauncher or -LauncherOnly."
}
if ($LauncherOnly -and -not $AttachToRelease) {
    throw "-LauncherOnly is only supported with -AttachToRelease."
}
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$updateDir = Join-Path $repoRoot "dist\update"
$pluginBin = Join-Path $repoRoot "src\CoopHead.Plugin\bin\$Configuration\net35"
$files = @("CoopHead.Plugin.dll", "CoopHead.Core.dll")

function Get-ReleaseVersions {
    # Tags on GitHub named vX.Y.Z (older plugin-v... tags are ignored).
    $versions = @()
    foreach ($line in (git ls-remote --tags origin 2>$null)) {
        if ($line -match 'refs/tags/v(\d+)\.(\d+)\.(\d+)$') {
            $versions += [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
        }
    }
    return $versions
}

Push-Location $repoRoot
try {
    $dirty = git status --porcelain
    if ($dirty -and -not $AllowDirty -and -not $DryRun) {
        throw "Working tree has uncommitted changes. Commit/push first (or pass -AllowDirty) so the release matches a commit."
    }
    $branch = (git rev-parse --abbrev-ref HEAD).Trim()
    if ($branch -ne "master" -and -not $AllowNonMaster -and -not $DryRun) {
        throw "Releases are published from master (current branch: $branch). Merge your PR first, or pass -AllowNonMaster."
    }
    $commit = (git rev-parse --short HEAD).Trim()

    # Release line from Directory.Build.props (docs/SYNC_CONTRACT.md D2): a minimum version and a channel.
    [xml]$props = Get-Content (Join-Path $repoRoot "Directory.Build.props")
    $groups = @($props.Project.PropertyGroup)
    $baseVersion = ($groups | Where-Object { $_.CoopHeadBaseVersion } | Select-Object -First 1).CoopHeadBaseVersion
    $channel = ($groups | Where-Object { $_.CoopHeadChannel } | Select-Object -First 1).CoopHeadChannel
    $isPrerelease = "$channel".Trim().ToLowerInvariant() -eq "beta"

    $existing = @(Get-ReleaseVersions)
    if ($Version) {
        if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "-Version must look like 0.1.1" }
    } else {
        if ($existing.Count -gt 0) {
            $latest = ($existing | Sort-Object -Descending)[0]
            $Version = "{0}.{1}.{2}" -f $latest.Major, $latest.Minor, ($latest.Build + 1)
        } else {
            $Version = ($groups | Where-Object { $_.Version } | Select-Object -First 1).Version
        }
        # Automatic bumps never go below the release line's base (0.1.9 + patch -> 0.2.0).
        if ("$baseVersion" -match '^\d+\.\d+\.\d+$' -and [version]$Version -lt [version]$baseVersion) {
            $Version = "$baseVersion"
        }
    }
    if ($isPrerelease) {
        Write-Host "Channel 'beta' (Directory.Build.props): publishing as a GitHub pre-release."
    }
    $tag = "v$Version"
    $releaseExists = [bool]($existing | Where-Object { $_.ToString() -eq $Version })
    if ($AttachToRelease) {
        if (-not $PSBoundParameters.ContainsKey('Version')) { throw "-AttachToRelease needs -Version (the release to complete)." }
        # Draft releases have no tag yet, so ask the API instead of git.
        gh release view $tag --json tagName 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Release $tag not found on GitHub." }
        $targetCommit = (gh release view $tag --json targetCommitish -q .targetCommitish).Trim()
        if ($releaseExists) {
            git fetch origin --tags --quiet
            $targetCommit = (git rev-list -n 1 $tag).Trim()
        }
        $head = (git rev-parse HEAD).Trim()
        if ($targetCommit -match '^[0-9a-f]{7,40}$' -and -not $head.StartsWith($targetCommit) -and -not $targetCommit.StartsWith($head)) {
            throw "Release $tag was built from $targetCommit but HEAD is $head. Run 'git checkout $targetCommit' first so the plugin matches the release."
        }
    } elseif ($releaseExists -and -not $DryRun) {
        throw "Release $tag already exists. Pass a higher -Version, or -AttachToRelease to add plugin files to it."
    }
    Write-Host "Publishing CoopHead $Version (tag $tag, commit $commit)"

    $buildLauncher = $true
    $existingInstallerOnRelease = $false
    if ($AttachToRelease) {
        $existingAssets = @(gh release view $tag --json assets --jq '.assets[].name' 2>$null)
        $existingInstallerOnRelease = $existingAssets -contains "CoopHeadInstaller.exe"
        if ($SkipLauncher) {
            if (-not $existingInstallerOnRelease) {
                throw "Release $tag is missing CoopHeadInstaller.exe; drop -SkipLauncher to build it."
            }
            $buildLauncher = $false
        } elseif ($WithLauncher -or $LauncherOnly -or -not $existingInstallerOnRelease) {
            $buildLauncher = $true
        } else {
            # Default on -AttachToRelease: preserve CI-built CoopHeadInstaller.exe byte-for-byte.
            $buildLauncher = $false
        }
    }

    if (Test-Path $updateDir) { Remove-Item $updateDir -Recurse -Force }
    New-Item -ItemType Directory -Force $updateDir | Out-Null

    if ($buildLauncher) {
        Write-Host "1/3 Building launcher ($Version)..."
        $buildArgs = @{ Configuration = $Configuration; Version = $Version }
        if ($SkipTests -or $LauncherOnly) { $buildArgs.SkipTests = $true }
        if ($LauncherOnly) { $buildArgs.SkipPlugin = $true }
        & (Join-Path $PSScriptRoot "build-launcher.ps1") @buildArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } elseif (-not $LauncherOnly) {
        Write-Host "1/3 Keeping existing CoopHeadInstaller.exe on $tag; building CoopHead.Plugin $Version..."
        dotnet build (Join-Path $repoRoot "src\CoopHead.Plugin\CoopHead.Plugin.csproj") -c $Configuration -p:CopyToCupheadPlugins=false "-p:Version=$Version"
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        if (-not $SkipTests) {
            dotnet test (Join-Path $repoRoot "tests\CoopHead.Tests\CoopHead.Tests.csproj") -c $Configuration
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
    }

    if ($LauncherOnly) {
        $installerExe = Join-Path $repoRoot "dist\CoopHeadInstaller.exe"
        if ($DryRun) {
            Write-Host "Dry run: built $installerExe (release NOT updated)."
            return
        }
        gh release upload $tag $installerExe --clobber
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Write-Host "Done! Updated CoopHeadInstaller.exe on $tag."
        return
    }

    Write-Host "2/3 Writing update manifest and download zip..."

    $now = (Get-Date).ToUniversalTime()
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
        version      = $Version
        tag          = $tag
        commit       = $commit
        publishedUtc = $now.ToString("o")
        files        = $fileEntries
    }
    $manifestPath = Join-Path $updateDir "coophead-manifest.json"
    # UTF-8 without BOM so the installer's JSON parser is happy on Windows PowerShell 5.1 too.
    [System.IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))

    # Download package for testers: installer + double-click two-window test.
    $stage = Join-Path $updateDir "zip"
    New-Item -ItemType Directory -Force (Join-Path $stage "scripts") | Out-Null
    $installerExe = Join-Path $repoRoot "dist\CoopHeadInstaller.exe"
    if ($AttachToRelease -and -not $buildLauncher) {
        gh release download $tag --pattern CoopHeadInstaller.exe --dir $stage
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } else {
        Copy-Item $installerExe $stage
    }
    Copy-Item (Join-Path $PSScriptRoot "Twin Test.cmd") $stage
    Copy-Item (Join-Path $PSScriptRoot "twin-test.ps1") (Join-Path $stage "scripts")
    $readme = @"
CoopHead $Version

1. Run CoopHeadInstaller.exe and click "Install CoopHead" (it finds Cuphead automatically).
   Later updates download by themselves when you click Update or Launch Cuphead.
2. Play online: in Cuphead's main menu choose MULTIPLAYER to invite a Steam friend.
3. Test co-op alone on one PC: double-click "Twin Test.cmd".
   Left window = host (gamepad only), right window = guest (keyboard only).
"@
    [System.IO.File]::WriteAllText((Join-Path $stage "README.txt"), $readme, (New-Object System.Text.UTF8Encoding($false)))
    $zipPath = Join-Path $updateDir "CoopHead-$Version.zip"
    Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zipPath -CompressionLevel Optimal
    Remove-Item $stage -Recurse -Force
    Write-Host "    $manifestPath"
    Write-Host "    $zipPath"

    if ($DryRun) {
        Write-Host "3/3 Dry run: release NOT created. Files are in $updateDir"
        return
    }

    if ($AttachToRelease) {
        Write-Host "3/3 Uploading assets to existing release $tag..."
        $assets = @($manifestPath, $zipPath) + ($files | ForEach-Object { Join-Path $updateDir $_ })
        if ($buildLauncher) { $assets += (Join-Path $repoRoot "dist\CoopHeadInstaller.exe") }
        gh release upload $tag @assets --clobber
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        # Remove the workflow's "> **Draft Note ...**" paragraph now that the plugin files are there.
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
        $notesFile = Join-Path $updateDir "release-notes.md"
        [System.IO.File]::WriteAllText($notesFile, $newBody, (New-Object System.Text.UTF8Encoding($false)))
        # Keep the release flagged as a pre-release on the beta channel (workflow drafts already are).
        $editArgs = @("--notes-file", $notesFile)
        if ($isPrerelease) { $editArgs += "--prerelease" }
        gh release edit $tag @editArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Write-Host "Done! $tag now has the plugin files and no Draft Note."
        return
    }

    Write-Host "3/3 Creating GitHub Release CoopHead $Version..."
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw "GitHub CLI (gh) not found. Install it with 'winget install GitHub.cli', run 'gh auth login', then re-run this script."
    }
    $fullCommit = (git rev-parse HEAD).Trim()
    git fetch origin --quiet
    if (-not (git branch -r --contains $fullCommit)) {
        throw "Commit $commit is not pushed to origin yet. Run 'git push' first so the release tag points at a published commit."
    }
    if (-not $Notes) { $Notes = "CoopHead $Version (commit $commit)." }

    # The installer exe is also attached on its own, for people who just want to install.
    $installerExe = Join-Path $repoRoot "dist\CoopHeadInstaller.exe"
    $assets = @($manifestPath, $zipPath, $installerExe) + ($files | ForEach-Object { Join-Path $updateDir $_ })
    # beta: pre-release (only visible with the launcher's "Include beta releases"); stable: becomes "Latest".
    $channelArgs = if ($isPrerelease) { @("--prerelease") } else { @("--latest") }
    gh release create $tag @assets --title "CoopHead $Version" --notes $Notes --target $fullCommit @channelArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Done! Released CoopHead $Version. Installers download it on Install/Update or Launch."
}
finally {
    Pop-Location
}
