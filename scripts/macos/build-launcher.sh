#!/usr/bin/env bash
# Platform: macOS only. Runs CoopHead.Tests and packages CoopHead.app (and optionally .dmg / .zip) into dist/.
set -euo pipefail

if [[ "$(uname -s)" != Darwin ]]; then
    echo 'This script requires macOS.' >&2
    exit 1
fi

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
props_file="$repo_root/Directory.Build.props"
dist_dir="$repo_root/dist"

usage() {
    cat <<'EOF'
Usage: scripts/macos/build-launcher.sh [options]

Options:
  --version X.Y.Z     Override bundle version (defaults to <Version> in Directory.Build.props)
  --rid RID           Target .NET RID (osx-arm64 or osx-x64; defaults to host arch)
  --dmg               Package dist/CoopHead-macOS.dmg
  --zip               Package dist/CoopHead.app.zip using ditto
  --skip-tests        Skip running CoopHead.Tests before building
  --skip-self-check   Skip running --self-check on the packaged app binary
  -h, --help          Show this help text
EOF
}

read_props_version() {
    local props="$1"
    python3 - "$props" <<'PY'
import sys, xml.etree.ElementTree as ET
tree = ET.parse(sys.argv[1])
el = tree.find("./PropertyGroup/Version")
print((el.text or "").strip() if el is not None else "0.1.0")
PY
}

version=""
rid=""
create_dmg=false
create_zip=false
skip_tests=false
skip_self_check=false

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
        --rid)
            rid="${2:?Missing RID}"
            shift 2
            ;;
        --rid=*)
            rid="${1#--rid=}"
            [[ -n "$rid" ]] || { echo 'Missing RID' >&2; exit 2; }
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
        --skip-tests)
            skip_tests=true
            shift
            ;;
        --skip-self-check)
            skip_self_check=true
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

if [[ -z "$rid" ]]; then
    if [[ "$(uname -m)" == "arm64" ]]; then
        rid="osx-arm64"
    else
        rid="osx-x64"
    fi
fi

if [[ "$skip_tests" == false ]]; then
    echo '1/4 Running CoopHead.Tests...'
    dotnet test "$repo_root/tests/CoopHead.Tests/CoopHead.Tests.csproj" -c Release
else
    echo '1/4 Tests skipped.'
fi

publish_dir="$dist_dir/macos-publish-$rid"
app_dir="$dist_dir/CoopHead.app"
rm -rf "$publish_dir" "$app_dir"
mkdir -p "$publish_dir" "$app_dir/Contents/MacOS" "$app_dir/Contents/Resources"

echo "2/4 Publishing CoopHead.Launcher v${version} ($rid, trimmed self-contained)..."
dotnet publish "$repo_root/src/CoopHead.Launcher/CoopHead.Launcher.csproj" \
    -c Release \
    -r "$rid" \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=none \
    -p:DebugSymbols=false \
    "-p:Version=$bundle_short_version" \
    -o "$publish_dir"

echo '3/4 Assembling and signing dist/CoopHead.app...'
cp -R "$publish_dir"/* "$app_dir/Contents/MacOS/"
chmod +x "$app_dir/Contents/MacOS/CoopHeadLauncher"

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

if [[ "$skip_self_check" == false ]]; then
    "$app_dir/Contents/MacOS/CoopHeadLauncher" --self-check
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
