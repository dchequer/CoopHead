#!/usr/bin/env bash
# Builds CoopHead.Launcher (Avalonia) for Linux x64 into dist/ (AppDir + optional CoopHead-linux-x64.AppImage).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
props_file="$repo_root/Directory.Build.props"
dist_dir="$repo_root/dist"

usage() {
    cat <<'EOF'
Usage: scripts/linux/build-launcher.sh [options]

Options:
  --version X.Y.Z     Override version (defaults to <Version> in Directory.Build.props)
  --appimage          Package dist/CoopHead-linux-x64.AppImage (requires appimagetool)
  --skip-tests        Skip running CoopHead.Tests before building
  --skip-self-check   Skip running --self-check
  -h, --help          Show this help text
EOF
}

version=""
create_appimage=false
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
        --appimage)
            create_appimage=true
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
    version="$(python3 - "$props_file" <<'PY'
import sys, xml.etree.ElementTree as ET
tree = ET.parse(sys.argv[1])
el = tree.find("./PropertyGroup/Version")
print((el.text or "").strip() if el is not None else "0.1.0")
PY
)"
fi
short_version="${version%%+*}"

if [[ "$skip_tests" == false ]]; then
    echo '1/4 Running CoopHead.Tests...'
    dotnet test "$repo_root/tests/CoopHead.Tests/CoopHead.Tests.csproj" -c Release
else
    echo '1/4 Tests skipped.'
fi

appdir="$dist_dir/CoopHead.AppDir"
rm -rf "$appdir"
mkdir -p "$appdir/usr/bin"

echo "2/4 Publishing CoopHead.Launcher v${version} (linux-x64, trimmed self-contained)..."
dotnet publish "$repo_root/src/CoopHead.Launcher/CoopHead.Launcher.csproj" \
    -c Release \
    -r linux-x64 \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=none \
    -p:DebugSymbols=false \
    "-p:Version=$short_version" \
    -o "$appdir/usr/bin"

chmod +x "$appdir/usr/bin/CoopHeadLauncher"

if [[ "$skip_self_check" == false && "$(uname -s)" == Linux ]]; then
    echo '3/4 Running --self-check...'
    "$appdir/usr/bin/CoopHeadLauncher" --self-check
else
    echo '3/4 Self-check skipped.'
fi

echo '4/4 Staging Linux AppDir desktop metadata...'
cp "$repo_root/src/CoopHead.Launcher/Assets/CoopHead.png" "$appdir/coophead.png"
cat > "$appdir/coophead.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=CoopHead Launcher
Comment=Online co-op mod installer and launcher for Cuphead
Exec=CoopHeadLauncher
Icon=coophead
Categories=Game;Utility;
Terminal=false
EOF

cat > "$appdir/AppRun" <<'EOF'
#!/usr/bin/env bash
HERE="$(dirname "$(readlink -f "${0}")")"
export LD_LIBRARY_PATH="$HERE/usr/bin:${LD_LIBRARY_PATH:-}"
exec "$HERE/usr/bin/CoopHeadLauncher" "$@"
EOF
chmod +x "$appdir/AppRun"

if [[ "$create_appimage" == true ]]; then
    if ! command -v appimagetool >/dev/null 2>&1; then
        echo "appimagetool was not found on PATH." >&2
        exit 1
    fi
    out_img="$dist_dir/CoopHead-linux-x64.AppImage"
    rm -f "$out_img"
    ARCH=x86_64 appimagetool --no-appstream "$appdir" "$out_img"
    chmod +x "$out_img"
    echo "Done! AppImage: $out_img"
else
    echo "Done! AppDir: $appdir"
fi
