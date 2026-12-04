#!/usr/bin/env bash
# Build on macOS and attach release assets to an existing GitHub draft or published release.
set -euo pipefail

usage() {
    cat <<'EOF'
Usage: scripts/macos/attach-release.sh --version X.Y.Z [options]

Options:
  --with-launcher      Rebuild and replace macOS assets even if already attached
  --launcher-only      Rebuild macOS assets without building plugin files
  --skip-launcher      Require and keep existing macOS assets
  --skip-tests         Skip .NET tests
  --dry-run            Build and stage assets without uploading or editing the release
  --allow-dirty        Permit uncommitted changes
  --allow-non-master   Permit running outside master
  -h, --help           Show this help text

By default, existing macOS assets are kept byte-for-byte. Missing macOS assets
are built and attached. Requires GitHub CLI (gh) and the .NET 9 SDK. Building the
plugin also requires Cuphead and BepInEx 5; see scripts/macos/dev.sh.
The release must point at the checked-out commit. A complete plugin attachment
also needs CoopHeadInstaller.exe already on the release.
EOF
}

version=""
with_launcher=false
launcher_only=false
skip_launcher=false
skip_tests=false
dry_run=false
allow_dirty=false
allow_non_master=false

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version)
            [[ $# -ge 2 ]] || { echo 'Missing --version value.' >&2; exit 2; }
            version="$2"
            shift 2
            ;;
        --version=*) version="${1#--version=}"; shift ;;
        --with-launcher) with_launcher=true; shift ;;
        --launcher-only) launcher_only=true; shift ;;
        --skip-launcher) skip_launcher=true; shift ;;
        --skip-tests) skip_tests=true; shift ;;
        --dry-run) dry_run=true; shift ;;
        --allow-dirty) allow_dirty=true; shift ;;
        --allow-non-master) allow_non_master=true; shift ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; exit 2 ;;
    esac
done

if [[ "$(uname -s)" != Darwin ]]; then
    echo 'This script requires macOS.' >&2
    exit 1
fi
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo '--version must look like 0.1.4.' >&2
    exit 2
fi
if [[ "$skip_launcher" == true && ( "$launcher_only" == true || "$with_launcher" == true ) ]]; then
    echo '--skip-launcher cannot be combined with --launcher-only or --with-launcher.' >&2
    exit 2
fi
for tool in git gh; do
    command -v "$tool" >/dev/null 2>&1 || { echo "Required command not found: $tool" >&2; exit 1; }
done
if [[ "$launcher_only" == false ]]; then
    command -v dotnet >/dev/null 2>&1 || { echo 'The .NET 9 SDK is required to build plugin files.' >&2; exit 1; }
fi

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"
tag="v$version"
stage_dir="$repo_root/dist/release-macos"

if [[ "$allow_dirty" == false && "$dry_run" == false && -n "$(git status --porcelain)" ]]; then
    echo 'Working tree has uncommitted changes. Commit them or pass --allow-dirty.' >&2
    exit 1
fi
branch="$(git rev-parse --abbrev-ref HEAD)"
if [[ "$branch" != master && "$allow_non_master" == false && "$dry_run" == false ]]; then
    echo "Run from master (current branch: $branch), or pass --allow-non-master." >&2
    exit 1
fi

head_commit="$(git rev-parse HEAD)"
release_assets=""
build_launcher=false
has_asset() { grep -Fxq "$1" <<< "$release_assets"; }

if [[ "$dry_run" == false ]]; then
    if ! gh release view "$tag" --json tagName >/dev/null 2>&1 && [[ "$launcher_only" == true ]]; then
        if gh release view "launcher-v$version" --json tagName >/dev/null 2>&1; then
            tag="launcher-v$version"
        fi
    fi

    release_commit="$(gh release view "$tag" --json targetCommitish --jq '.targetCommitish')"
    [[ -n "$release_commit" ]] || { echo "Release $tag has no target commit." >&2; exit 1; }
    # Published tags identify the exact commit even if targetCommitish is a branch name.
    git fetch origin --tags --quiet
    if git rev-parse --verify "refs/tags/$tag^{commit}" >/dev/null 2>&1; then
        release_commit="$(git rev-parse "refs/tags/$tag^{commit}")"
    elif [[ "$release_commit" =~ ^[[:xdigit:]]{7,40}$ ]]; then
        release_commit="$(git rev-parse "$release_commit^{commit}")"
    else
        echo "Cannot resolve target commit '$release_commit' for $tag." >&2
        exit 1
    fi
    if [[ "$head_commit" != "$release_commit" ]]; then
        echo "Release $tag targets $release_commit, but HEAD is $head_commit. Check out the release commit first." >&2
        exit 1
    fi

    release_assets="$(gh release view "$tag" --json assets --jq '.assets[].name')"
    if [[ "$launcher_only" == false ]] && ! has_asset CoopHeadInstaller.exe; then
        echo "Release $tag needs CoopHeadInstaller.exe before plugin attachment." >&2
        exit 1
    fi
    if [[ "$skip_launcher" == true ]]; then
        for asset in CoopHead-macOS.dmg CoopHead.app.zip; do
            has_asset "$asset" || { echo "Release $tag is missing $asset; build the launcher instead." >&2; exit 1; }
        done
    fi

    if [[ "$with_launcher" == true || "$launcher_only" == true ]]; then
        build_launcher=true
    elif [[ "$skip_launcher" == false ]] && { ! has_asset CoopHead-macOS.dmg || ! has_asset CoopHead.app.zip; }; then
        build_launcher=true
    fi
else
    if [[ "$with_launcher" == true || "$launcher_only" == true ]]; then
        build_launcher=true
    fi
fi

mkdir -p "$stage_dir"
assets=()
if [[ "$build_launcher" == true ]]; then
    echo "Building macOS launcher for $tag..."
    launcher_args=(--version "$version" --dmg --zip)
    if [[ "$skip_tests" == true ]]; then launcher_args+=(--skip-tests); fi
    "$repo_root/scripts/macos/build-launcher.sh" "${launcher_args[@]}"
    cp "$repo_root/dist/CoopHead-macOS.dmg" "$repo_root/dist/CoopHead.app.zip" "$stage_dir/"
    assets+=("$stage_dir/CoopHead-macOS.dmg" "$stage_dir/CoopHead.app.zip")
else
    echo "Keeping existing macOS launcher assets on $tag."
fi

if [[ "$launcher_only" == false ]]; then
    echo "Building plugin for $tag..."
    dotnet build "$repo_root/src/CoopHead.Plugin/CoopHead.Plugin.csproj" \
        -c Release -p:CopyToCupheadPlugins=false "-p:Version=$version"
    if [[ "$skip_tests" == false ]]; then
        dotnet test "$repo_root/tests/CoopHead.Tests/CoopHead.Tests.csproj" -c Release
    fi

    plugin_bin="$repo_root/src/CoopHead.Plugin/bin/Release/net35"
    for file in CoopHead.Plugin.dll CoopHead.Core.dll; do
        [[ -f "$plugin_bin/$file" ]] || { echo "Missing build output: $plugin_bin/$file" >&2; exit 1; }
        cp "$plugin_bin/$file" "$stage_dir/$file"
        assets+=("$stage_dir/$file")
    done
    plugin_hash="$(shasum -a 256 "$stage_dir/CoopHead.Plugin.dll" | awk '{print $1}')"
    core_hash="$(shasum -a 256 "$stage_dir/CoopHead.Core.dll" | awk '{print $1}')"
    plugin_size="$(stat -f%z "$stage_dir/CoopHead.Plugin.dll")"
    core_size="$(stat -f%z "$stage_dir/CoopHead.Core.dll")"
    cat > "$stage_dir/coophead-manifest.json" <<EOF
{
  "version": "$version",
  "tag": "$tag",
  "commit": "${head_commit:0:7}",
  "publishedUtc": "$(date -u '+%Y-%m-%dT%H:%M:%SZ')",
  "files": [
    { "name": "CoopHead.Plugin.dll", "sha256": "$plugin_hash", "size": $plugin_size },
    { "name": "CoopHead.Core.dll", "sha256": "$core_hash", "size": $core_size }
  ]
}
EOF
    assets+=("$stage_dir/coophead-manifest.json")

    # The draft workflow may have built the Windows installer but not the plugin ZIP.
    if [[ "$dry_run" == false ]] && ! has_asset "CoopHead-$version.zip"; then
        zip_stage="$(mktemp -d "${TMPDIR:-/tmp}/coophead-release.XXXXXX")"
        trap 'rm -rf "$zip_stage"' EXIT
        mkdir -p "$zip_stage/scripts"
        gh release download "$tag" --pattern CoopHeadInstaller.exe --dir "$zip_stage"
        cp "$repo_root/scripts/windows/Twin Test.cmd" "$zip_stage/"
        cp "$repo_root/scripts/windows/twin-test.ps1" "$zip_stage/scripts/"
        cat > "$zip_stage/README.txt" <<EOF
CoopHead $version

1. Run CoopHeadInstaller.exe and click "Install CoopHead" (it finds Cuphead automatically).
   Later updates download when you click Update or Launch Cuphead.
2. Play online: in Cuphead's main menu choose MULTIPLAYER to invite a Steam friend.
3. Test co-op alone on one PC: double-click "Twin Test.cmd".
   Left window = host (gamepad only), right window = guest (keyboard only).
EOF
        rm -f "$stage_dir/CoopHead-$version.zip"
        (cd "$zip_stage" && zip -q -r -X "$stage_dir/CoopHead-$version.zip" .)
        assets+=("$stage_dir/CoopHead-$version.zip")
    fi
fi

if [[ "$dry_run" == true ]]; then
    printf 'Dry run: staged %s\n' "${assets[@]}"
    exit 0
fi

gh release upload "$tag" "${assets[@]}" --clobber
if [[ "$launcher_only" == false ]]; then
    notes_file="$stage_dir/release-notes.md"
    gh release view "$tag" --json body --jq '.body' | awk '
        /^>[[:space:]]*\*\*Draft Note/ { in_note = 1; next }
        in_note && /^>/ { next }
        { in_note = 0; print }
    ' > "$notes_file"
    gh release edit "$tag" --notes-file "$notes_file"
fi
echo "Attached macOS release assets to $tag."
