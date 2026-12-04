#!/usr/bin/env bash
# Platform: Linux (Proton / SteamOS). Development entrypoint mirroring scripts/macos/dev.sh.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

usage() {
    cat <<'EOF'
Usage: scripts/linux/dev.sh <command> [args]

Commands:
  test             Run CoopHead.Tests (xUnit); Cuphead is not needed
  build            Build CoopHead.Dev.slnf (and deploy plugin when Cuphead is found)
  install-bepinex  Install BepInEx 5.4.23.6 (win-x64 for Proton), verified by SHA-256
  launcher         Build dist/CoopHead.AppDir (pass --appimage for AppImage)

Set CupheadDir to your Cuphead Steam folder to override auto-detection.
EOF
}

require_dotnet() {
    if ! command -v dotnet >/dev/null 2>&1; then
        echo 'The .NET 9 SDK is required. Install it and make dotnet available on PATH.' >&2
        exit 1
    fi
}

find_linux_game() {
    if [[ -n "${CupheadDir:-}" ]]; then
        printf '%s\n' "$CupheadDir"
        return
    fi

    local roots=(
        "$HOME/.local/share/Steam"
        "$HOME/.steam/steam"
        "$HOME/.steam/root"
        "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
        "$HOME/.var/app/com.valvesoftware.Steam/.steam/steam"
    )
    local steam_root lib game
    for steam_root in "${roots[@]}"; do
        [[ -d "$steam_root" ]] || continue
        while IFS= read -r lib; do
            game="$lib/steamapps/common/Cuphead"
            if [[ -f "$game/Cuphead.exe" && -f "$game/Cuphead_Data/Managed/Assembly-CSharp.dll" ]]; then
                printf '%s\n' "$game"
                return
            fi
        done < <(
            printf '%s\n' "$steam_root"
            if [[ -f "$steam_root/steamapps/libraryfolders.vdf" ]]; then
                sed -nE 's/^[[:space:]]*"path"[[:space:]]+"([^"]+)".*/\1/p' "$steam_root/steamapps/libraryfolders.vdf"
            fi
        )
    done
    echo 'Cuphead (Proton) was not found. Set CupheadDir to its Steam game folder.' >&2
    return 1
}

install_bepinex() {
    local game_dir
    game_dir="$(find_linux_game)"
    if [[ -f "$game_dir/winhttp.dll" && -f "$game_dir/BepInEx/core/BepInEx.dll" ]]; then
        echo "BepInEx is already installed in $game_dir"
        return
    fi

    local version=5.4.23.6
    local archive="BepInEx_win_x64_${version}.zip"
    local sha256=6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755
    local cache_dir="${XDG_DATA_HOME:-$HOME/.local/share}/CoopHead/cache"
    mkdir -p "$cache_dir"
    local cached="$cache_dir/$archive"

    if [[ ! -f "$cached" ]] || [[ "$(sha256sum "$cached" | awk '{print $1}')" != "$sha256" ]]; then
        curl --fail --location --retry 2 \
            "https://github.com/BepInEx/BepInEx/releases/download/v${version}/${archive}" \
            --output "$cached.tmp"
        if [[ "$(sha256sum "$cached.tmp" | awk '{print $1}')" != "$sha256" ]]; then
            rm -f "$cached.tmp"
            echo 'BepInEx archive SHA-256 did not match the official release.' >&2
            exit 1
        fi
        mv -f "$cached.tmp" "$cached"
    fi

    local scratch
    scratch="$(mktemp -d "${TMPDIR:-/tmp}/coophead-bepinex.XXXXXX")"
    trap 'rm -rf "$scratch"' RETURN
    unzip -oq "$cached" -d "$scratch/unpacked"
    python3 - "$scratch/unpacked" "$game_dir" <<'PY'
import pathlib, shutil, sys
src_root = pathlib.Path(sys.argv[1])
dst_root = pathlib.Path(sys.argv[2])
for src in src_root.rglob("*"):
    rel = src.relative_to(src_root)
    dst = dst_root / rel
    if src.is_dir():
        dst.mkdir(parents=True, exist_ok=True)
        continue
    if rel.as_posix().lower().startswith("bepinex/config/") and dst.exists():
        continue
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(src, dst)
PY
    echo "Installed BepInEx $version (Proton x64) in $game_dir"
    echo 'Note: In Steam -> Cuphead -> Properties -> Launch Options, set: WINEDLLOVERRIDES="winhttp=n,b" %command%'
}

case "${1:-}" in
    test)
        shift
        require_dotnet
        dotnet test "$repo_root/tests/CoopHead.Tests/CoopHead.Tests.csproj" -c Release "$@"
        ;;
    build)
        shift
        require_dotnet
        dotnet build "$repo_root/CoopHead.Dev.slnf" -c Release "$@"
        ;;
    install-bepinex)
        shift
        if [[ "$#" -ne 0 ]]; then usage >&2; exit 2; fi
        install_bepinex
        ;;
    launcher)
        shift
        "$repo_root/scripts/linux/build-launcher.sh" "$@"
        ;;
    -h|--help|"")
        usage
        ;;
    *)
        usage >&2
        exit 2
        ;;
esac
