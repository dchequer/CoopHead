<#
.SYNOPSIS
    Windows only: downloads and installs BepInEx 5.4.23.6 (win-x64) with SHA-256 verification.

.DESCRIPTION
    Platform: Windows only (PowerShell). Auto-detects Cuphead from Steam (Registry + libraryfolders.vdf)
    or uses -CupheadDir / $env:CupheadDir. Caches the verified archive in %LOCALAPPDATA%\CoopHead\cache
    and preserves existing BepInEx\config\ files.
#>
param(
    [string]$CupheadDir = "",
    [string]$Version = "5.4.23.6",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "This script only runs on Windows. On macOS run ./scripts/macos/dev.sh install-bepinex; on Linux run ./scripts/linux/dev.sh install-bepinex."
}

$expectedSha256 = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755"

function Test-ValidCupheadDir([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path $Path)) { return $false }
    return (Test-Path (Join-Path $Path "Cuphead.exe")) -and (Test-Path (Join-Path $Path "Cuphead_Data\Managed\Assembly-CSharp.dll"))
}

function Find-CupheadDir {
    if ($env:CupheadDir -and (Test-ValidCupheadDir $env:CupheadDir)) { return $env:CupheadDir }

    $steamRoots = New-Object System.Collections.Generic.List[string]
    foreach ($reg in @(
        @{ Path = "HKCU:\Software\Valve\Steam"; Name = "SteamPath" },
        @{ Path = "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam"; Name = "InstallPath" },
        @{ Path = "HKLM:\SOFTWARE\Valve\Steam"; Name = "InstallPath" }
    )) {
        try {
            $val = (Get-ItemProperty -Path $reg.Path -Name $reg.Name -ErrorAction Stop).$($reg.Name)
            if ($val -and (Test-Path $val) -and -not $steamRoots.Contains($val)) { $steamRoots.Add($val) }
        } catch {}
    }

    foreach ($root in $steamRoots) {
        $libs = New-Object System.Collections.Generic.List[string]
        $libs.Add($root)
        $vdf = Join-Path $root "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"([^"]+)"', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
                $p = $m.Groups[1].Value.Replace("\\", "\")
                if ($p -and -not $libs.Contains($p)) { $libs.Add($p) }
            }
        }
        foreach ($lib in $libs) {
            $acf = Join-Path $lib "steamapps\appmanifest_268910.acf"
            if (Test-Path $acf) {
                $im = [regex]::Match((Get-Content $acf -Raw), '"installdir"\s+"([^"]+)"', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
                if ($im.Success) {
                    $cand = Join-Path $lib ("steamapps\common\" + $im.Groups[1].Value)
                    if (Test-ValidCupheadDir $cand) { return $cand }
                }
            }
            $def = Join-Path $lib "steamapps\common\Cuphead"
            if (Test-ValidCupheadDir $def) { return $def }
        }
    }

    foreach ($fb in @(
        "C:\Program Files (x86)\Steam\steamapps\common\Cuphead",
        "C:\Program Files\Steam\steamapps\common\Cuphead",
        "D:\SteamLibrary\steamapps\common\Cuphead",
        "D:\Games\SteamLibrary\steamapps\common\Cuphead",
        "E:\SteamLibrary\steamapps\common\Cuphead"
    )) {
        if (Test-ValidCupheadDir $fb) { return $fb }
    }
    return ""
}

if (-not $CupheadDir) { $CupheadDir = Find-CupheadDir }
if (-not (Test-ValidCupheadDir $CupheadDir)) {
    throw "Cuphead directory not found. Pass -CupheadDir or set `$env:CupheadDir."
}

$bepDll = Join-Path $CupheadDir "BepInEx\core\BepInEx.dll"
if ((Test-Path $bepDll) -and (Test-Path (Join-Path $CupheadDir "winhttp.dll")) -and -not $Force) {
    Write-Host "BepInEx is already installed in $CupheadDir"
    return
}

$archiveName = "BepInEx_win_x64_$Version.zip"
$url = "https://github.com/BepInEx/BepInEx/releases/download/v$Version/$archiveName"
$cacheDir = Join-Path $env:LOCALAPPDATA "CoopHead\cache"
$cacheZip = Join-Path $cacheDir $archiveName
New-Item -ItemType Directory -Force $cacheDir | Out-Null

$useCached = $false
if (Test-Path $cacheZip) {
    $cachedHash = (Get-FileHash $cacheZip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($Version -ne "5.4.23.6" -or $cachedHash -eq $expectedSha256) {
        $useCached = $true
        Write-Host "Using cached $archiveName from $cacheDir"
    }
}

if (-not $useCached) {
    Write-Host "Downloading $archiveName..."
    $tmpZip = "$cacheZip.tmp"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $tmpZip
    if ($Version -eq "5.4.23.6") {
        $actualHash = (Get-FileHash $tmpZip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualHash -ne $expectedSha256) {
            Remove-Item $tmpZip -Force -ErrorAction SilentlyContinue
            throw "$archiveName SHA-256 mismatch (expected $expectedSha256, got $actualHash)."
        }
    }
    Move-Item $tmpZip $cacheZip -Force
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($cacheZip)
try {
    $fullRoot = [System.IO.Path]::GetFullPath($CupheadDir).TrimEnd('\') + '\'
    foreach ($entry in $archive.Entries) {
        if ([string]::IsNullOrEmpty($entry.Name)) { continue }
        $rel = $entry.FullName.Replace('/', '\')
        $dest = [System.IO.Path]::GetFullPath((Join-Path $CupheadDir $rel))
        if (-not $dest.StartsWith($fullRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Unsafe zip entry path: $($entry.FullName)"
        }
        if ($rel.StartsWith("BepInEx\config\", [System.StringComparison]::OrdinalIgnoreCase) -and (Test-Path $dest)) {
            continue
        }
        $destDir = [System.IO.Path]::GetDirectoryName($dest)
        if ($destDir) { New-Item -ItemType Directory -Force $destDir | Out-Null }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true)
    }
}
finally {
    $archive.Dispose()
}

Write-Host "Installed BepInEx $Version in $CupheadDir"
