#!/usr/bin/env bash
# Platform: macOS only. Builds and packages CoopHead.app (and optionally CoopHead-macOS.dmg / CoopHead.app.zip) into dist/.
set -euo pipefail

if [[ "$(uname -s)" != Darwin ]]; then
    echo 'This script requires macOS.' >&2
    exit 1
fi

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
pkg_dir="$repo_root/src/CoopHead.Launcher.Mac"
props_file="$repo_root/Directory.Build.props"
dist_dir="$repo_root/dist"

usage() {
    cat <<'EOF'
Usage: scripts/macos/build-launcher.sh [options]

Options:
  --version X.Y.Z     Override bundle version (defaults to <Version> in Directory.Build.props)
  --universal         Build a universal macOS binary (--arch arm64 --arch x86_64)
  --skip-tests        Skip running CoopHeadLauncherTests before building
  --dmg               Package dist/CoopHead-macOS.dmg
  --zip               Package dist/CoopHead.app.zip using ditto
  --disable-sandbox   Pass --disable-sandbox to swift commands
  -h, --help          Show this help text
EOF
}

read_props_version() {
    local props="$1"
    local parsed=""
    if [[ ! -f "$props" ]]; then
        echo "Directory.Build.props not found at: $props" >&2
        return 1
    fi

    if command -v xmllint >/dev/null 2>&1; then
        parsed="$(xmllint --xpath 'string((/Project/PropertyGroup/Version)[1])' "$props" 2>/dev/null | tr -d '[:space:]' || true)"
    fi
    if [[ -z "$parsed" ]] && command -v python3 >/dev/null 2>&1; then
        parsed="$(python3 -c '
import sys, xml.etree.ElementTree as ET
tree = ET.parse(sys.argv[1])
el = tree.find("./PropertyGroup/Version")
print((el.text or "").strip() if el is not None else "")
' "$props" 2>/dev/null || true)"
    fi
    if [[ -z "$parsed" ]]; then
        parsed="$(sed -nE 's/^[[:space:]]*<Version>([^<]+)<\/Version>[[:space:]]*$/\1/p' "$props" | head -n 1 | tr -d '[:space:]')"
    fi
    if [[ -z "$parsed" ]]; then
        echo "Could not read <Version> from $props; pass --version X.Y.Z." >&2
        return 1
    fi
    printf '%s\n' "$parsed"
}

version=""
skip_tests=false
create_dmg=false
create_zip=false
universal=false
swiftpm_flags=()

while [[ "$#" -gt 0 ]]; do
    case "$1" in
        --version)
            version="${2:?Missing version value}"
            shift 2
            ;;
        --version=*)
            version="${1#--version=}"
            [[ -n "$version" ]] || { echo 'Missing version value' >&2; exit 2; }
            shift
            ;;
        --universal)
            universal=true
            shift
            ;;
        --skip-tests)
            skip_tests=true
            shift
            ;;
        --dmg)
            create_dmg=true
            shift
            ;;
        --zip)
            create_zip=true
            shift
            ;;
        --disable-sandbox)
            swiftpm_flags+=(--disable-sandbox)
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            usage >&2
            exit 2
            ;;
    esac
done

if [[ -z "$version" ]]; then
    version="$(read_props_version "$props_file")"
fi
bundle_short_version="${version%%+*}"

# Select a matching macOS SDK if CommandLineTools' default symlink lags/leads the installed Swift compiler.
resolve_sdk_args() {
    local sdk_dir
    if [[ -n "${SDKROOT:-}" && -d "$SDKROOT" ]]; then
        return
    fi

    local dev_dir=""
    dev_dir="$(xcode-select -p 2>/dev/null || true)"
    if [[ "$dev_dir" == *".app/"* ]] && command -v xcrun >/dev/null 2>&1; then
        sdk_dir="$(xcrun --show-sdk-path 2>/dev/null || true)"
        if [[ -n "$sdk_dir" && -d "$sdk_dir" ]]; then
            export SDKROOT="$sdk_dir"
            return
        fi
    fi

    local compiler_major
    compiler_major="$(sw_vers -productVersion | cut -d. -f1)"
    for sdk_dir in \
        "/Library/Developer/CommandLineTools/SDKs/MacOSX${compiler_major}.sdk" \
        "/Library/Developer/CommandLineTools/SDKs/MacOSX26.sdk" \
        "/Library/Developer/CommandLineTools/SDKs/MacOSX.sdk"; do
        if [[ -d "$sdk_dir" ]]; then
            export SDKROOT="$sdk_dir"
            return
        fi
    done

    if command -v xcrun >/dev/null 2>&1; then
        sdk_dir="$(xcrun --show-sdk-path 2>/dev/null || true)"
        if [[ -n "$sdk_dir" && -d "$sdk_dir" ]]; then
            export SDKROOT="$sdk_dir"
        fi
    fi
}

resolve_sdk_args
export CLANG_MODULE_CACHE_PATH="${CLANG_MODULE_CACHE_PATH:-/tmp/coophead-clang-cache}"

arch_flags=()
arch_label=""
if [[ "$universal" == true ]]; then
    if ! swift build --help-hidden 2>/dev/null | grep -q -- '--arch'; then
        echo "This Swift toolchain does not support '--arch' universal builds. Re-run without --universal or install Xcode / Swift 5.10+." >&2
        exit 1
    fi
    arch_flags=(--arch arm64 --arch x86_64)
    arch_label=" (universal: arm64 + x86_64)"
fi

if [[ "$skip_tests" == false ]]; then
    echo '1/4 Running Swift unit tests...'
    swift run ${swiftpm_flags[@]+"${swiftpm_flags[@]}"} --package-path "$pkg_dir" CoopHeadLauncherTests
else
    echo '1/4 Tests skipped.'
fi

echo "2/4 Building release binary v${version}${arch_label}..."
if ! swift build ${swiftpm_flags[@]+"${swiftpm_flags[@]}"} ${arch_flags[@]+"${arch_flags[@]}"} --package-path "$pkg_dir" -c release --product CoopHeadLauncher; then
    if [[ "$universal" == true ]]; then
        echo 'Universal build (--arch arm64 --arch x86_64) failed. Re-run without --universal for a native-arch build.' >&2
    fi
    exit 1
fi
bin_dir="$(swift build ${swiftpm_flags[@]+"${swiftpm_flags[@]}"} ${arch_flags[@]+"${arch_flags[@]}"} --package-path "$pkg_dir" -c release --product CoopHeadLauncher --show-bin-path)"
binary_path="$bin_dir/CoopHeadLauncher"
if [[ ! -x "$binary_path" ]]; then
    echo "Missing built executable: $binary_path" >&2
    exit 1
fi

echo '3/4 Rendering AppIcon.icns and assembling dist/CoopHead.app...'
mkdir -p "$dist_dir"
app_dir="$dist_dir/CoopHead.app"
rm -rf "$app_dir"
mkdir -p "$app_dir/Contents/MacOS" "$app_dir/Contents/Resources"

cp "$binary_path" "$app_dir/Contents/MacOS/CoopHeadLauncher"
chmod +x "$app_dir/Contents/MacOS/CoopHeadLauncher"

if [[ "$universal" == true ]] && command -v lipo >/dev/null 2>&1; then
    built_archs="$(lipo -archs "$app_dir/Contents/MacOS/CoopHeadLauncher" || true)"
    echo "    Built architectures: ${built_archs:-unknown}"
    if [[ "$built_archs" != *"arm64"* || "$built_archs" != *"x86_64"* ]]; then
        echo "Expected universal binary (arm64 + x86_64), got: ${built_archs:-none}" >&2
        exit 1
    fi
fi

swift "$repo_root/scripts/macos/render-icon.swift" "$app_dir/Contents/Resources/AppIcon.icns"

cat > "$app_dir/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleDevelopmentRegion</key>
    <string>en</string>
    <key>CFBundleDisplayName</key>
    <string>CoopHead</string>
    <key>CFBundleExecutable</key>
    <string>CoopHeadLauncher</string>
    <key>CFBundleIconFile</key>
    <string>AppIcon</string>
    <key>CFBundleIdentifier</key>
    <string>com.dchequer.coophead.launcher</string>
    <key>CFBundleInfoDictionaryVersion</key>
    <string>6.0</string>
    <key>CFBundleName</key>
    <string>CoopHead</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>${bundle_short_version}</string>
    <key>CFBundleVersion</key>
    <string>${version}</string>
    <key>LSApplicationCategoryType</key>
    <string>public.app-category.games</string>
    <key>LSMinimumSystemVersion</key>
    <string>13.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
</dict>
</plist>
EOF

printf 'APPL????' > "$app_dir/Contents/PkgInfo"

codesign_identity="${CODESIGN_IDENTITY:--}"
if command -v codesign >/dev/null 2>&1; then
    if [[ "$codesign_identity" == "-" ]]; then
        codesign --force --deep --sign - "$app_dir" >/dev/null 2>&1 || true
    else
        codesign --force --deep --options runtime --timestamp --sign "$codesign_identity" "$app_dir"
    fi
fi

outputs=("App: $app_dir")

if [[ "$create_zip" == true ]]; then
    zip_path="$dist_dir/CoopHead.app.zip"
    rm -f "$zip_path"
    ditto -c -k --sequesterRsrc --keepParent "$app_dir" "$zip_path"
    outputs+=("ZIP: $zip_path")
fi

if [[ "$create_dmg" == true ]]; then
    echo '4/4 Creating dist/CoopHead-macOS.dmg...'
    dmg_path="$dist_dir/CoopHead-macOS.dmg"
    dmg_stage="$(mktemp -d "$dist_dir/dmg-stage.XXXXXX")"
    trap 'rm -rf "$dmg_stage"' EXIT
    rm -f "$dmg_path"
    cp -R "$app_dir" "$dmg_stage/CoopHead.app"
    ln -s /Applications "$dmg_stage/Applications"
    hdiutil create -volname "CoopHead" -srcfolder "$dmg_stage" -ov -format UDZO "$dmg_path" >/dev/null
    rm -rf "$dmg_stage"
    trap - EXIT
    if [[ "$codesign_identity" != "-" ]] && command -v codesign >/dev/null 2>&1; then
        codesign --force --timestamp --sign "$codesign_identity" "$dmg_path"
    fi
    outputs+=("DMG: $dmg_path")
else
    echo '4/4 Packaging complete.'
fi

printf 'Done! %s\n' "${outputs[*]}"
