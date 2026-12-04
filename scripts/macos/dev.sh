#!/usr/bin/env bash
# Platform: macOS (the 'test' and 'build' subcommands also work on Linux).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

usage() {
    cat <<'EOF'
Usage: scripts/macos/dev.sh test [dotnet test arguments]
       scripts/macos/dev.sh build [dotnet build arguments]
       scripts/macos/dev.sh install-bepinex
       scripts/macos/dev.sh twin [--swap-roles]
       scripts/macos/dev.sh launcher [--dmg] [--zip] [--skip-tests]

Platform: macOS ('test' and 'build' also work on Linux; 'install-bepinex', 'twin', and 'launcher' require macOS).
Set CupheadDir to the Cuphead Steam game folder to override automatic detection.
The test command needs only the .NET 9 SDK. Build needs Cuphead and BepInEx 5.
EOF
}

require_dotnet() {
    if ! command -v dotnet >/dev/null 2>&1; then
        echo 'The .NET 9 SDK is required. Install it and make dotnet available on PATH.' >&2
        exit 1
    fi
}

find_mac_game() {
    if [[ -n "${CupheadDir:-}" ]]; then
        printf '%s\n' "$CupheadDir"
        return
    fi

    local steam_root="$HOME/Library/Application Support/Steam"
    local root game
    while IFS= read -r root; do
        game="$root/steamapps/common/Cuphead"
        if [[ -f "$game/Cuphead.app/Contents/Resources/Data/Managed/Assembly-CSharp.dll" ]]; then
            printf '%s\n' "$game"
            return
        fi
    done < <(
        printf '%s\n' "$steam_root"
        if [[ -f "$steam_root/steamapps/libraryfolders.vdf" ]]; then
            sed -nE 's/^[[:space:]]*"path"[[:space:]]+"([^"]+)".*/\1/p' "$steam_root/steamapps/libraryfolders.vdf"
        fi
    )
    echo 'Cuphead.app was not found. Set CupheadDir to its Steam game folder.' >&2
    return 1
}

require_mac_game() {
    if [[ "$(uname -s)" != Darwin ]]; then
        echo 'This command requires macOS.' >&2
        exit 1
    fi
    game_dir="$(find_mac_game)"
    if [[ ! -f "$game_dir/Cuphead.app/Contents/Resources/Data/Managed/Assembly-CSharp.dll" ]]; then
        echo "Cuphead.app game data was not found in: $game_dir" >&2
        exit 1
    fi
    export CupheadDir="$game_dir"
}

install_bepinex() {
    require_mac_game
    if [[ -f "$game_dir/run_bepinex.sh" && -f "$game_dir/libdoorstop.dylib" && -f "$game_dir/BepInEx/core/BepInEx.dll" ]]; then
        echo "BepInEx is already installed in $game_dir"
        return
    fi

    local version=5.4.23.6
    local archive="BepInEx_macos_universal_${version}.zip"
    local sha256=2e711e21f6570da964fce4654b1976500dbe043f61778bce0008500078564638
    local cache_dir="$HOME/Library/Application Support/CoopHead/cache"
    mkdir -p "$cache_dir"
    local cached="$cache_dir/$archive"

    if [[ ! -f "$cached" ]] || [[ "$(openssl dgst -sha256 "$cached" | awk '{print $NF}')" != "$sha256" ]]; then
        curl --fail --location --retry 2 \
            "https://github.com/BepInEx/BepInEx/releases/download/v${version}/${archive}" \
            --output "$cached.tmp"
        if [[ "$(openssl dgst -sha256 "$cached.tmp" | awk '{print $NF}')" != "$sha256" ]]; then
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
    if [[ ! -f "$scratch/unpacked/run_bepinex.sh" || ! -f "$scratch/unpacked/BepInEx/core/BepInEx.dll" ]]; then
        echo 'The BepInEx archive did not contain the expected files.' >&2
        exit 1
    fi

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

    sed 's/^executable_name=".*"/executable_name="Cuphead.app"/' \
        "$game_dir/run_bepinex.sh" > "$scratch/run_bepinex.sh"
    if ! grep -q '^executable_name="Cuphead.app"' "$scratch/run_bepinex.sh"; then
        echo 'Could not configure run_bepinex.sh for Cuphead.app.' >&2
        exit 1
    fi
    cp "$scratch/run_bepinex.sh" "$game_dir/run_bepinex.sh"
    chmod +x "$game_dir/run_bepinex.sh"
    xattr -dr com.apple.quarantine "$game_dir/run_bepinex.sh" "$game_dir/libdoorstop.dylib" "$game_dir/BepInEx" >/dev/null 2>&1 || true
    echo "Installed BepInEx $version in $game_dir"
}

run_twin() {
    require_mac_game
    if [[ ! -x "$game_dir/run_bepinex.sh" || ! -f "$game_dir/BepInEx/plugins/CoopHead/CoopHead.Plugin.dll" ]]; then
        echo 'Install BepInEx and build the plugin before running the twin test.' >&2
        exit 1
    fi

    local left_role=host right_role=guest
    if [[ "${1:-}" == --swap-roles ]]; then
        left_role=guest
        right_role=host
        shift
    fi
    if [[ "$#" -ne 0 ]]; then usage >&2; exit 2; fi

    if [[ ! -e "$game_dir/steam_appid.txt" ]]; then
        printf '268910' > "$game_dir/steam_appid.txt"
    fi
    echo "Launching two Cuphead instances through BepInEx in $game_dir"
    echo "First: $left_role (gamepad); second: $right_role (keyboard). Arrange the windows manually."
    (
        cd "$game_dir"
        ./run_bepinex.sh "--coop-role=$left_role" --coop-input=gamepad \
            --coop-host-port=27055 --coop-guest-port=27056 -screen-fullscreen 0
    ) &
    local first_pid=$!
    (
        cd "$game_dir"
        ./run_bepinex.sh "--coop-role=$right_role" --coop-input=keyboard \
            --coop-host-port=27055 --coop-guest-port=27056 -screen-fullscreen 0
    ) &
    local second_pid=$!
    wait "$first_pid"
    wait "$second_pid"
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
    twin)
        shift
        run_twin "$@"
        ;;
    launcher)
        shift
        "$repo_root/scripts/macos/build-launcher.sh" "$@"
        ;;
    *)
        usage >&2
        exit 2
        ;;
esac
