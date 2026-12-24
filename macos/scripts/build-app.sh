#!/usr/bin/env bash
# Builds Clipword.app from the Swift package.
#   scripts/build-app.sh            → release build in build/Clipword.app
#   scripts/build-app.sh debug      → debug build
#   CLIPWORD_APP_OUT=/path/X.app     → write the bundle somewhere else
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CONFIG="${1:-release}"
cd "$ROOT"

swift build -c "$CONFIG" --product Clipword
BIN_DIR="$(swift build -c "$CONFIG" --show-bin-path)"

APP="${CLIPWORD_APP_OUT:-$ROOT/build/Clipword.app}"
mkdir -p "$(dirname "$APP")"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

cp "$BIN_DIR/Clipword" "$APP/Contents/MacOS/Clipword"
cp "$ROOT/Resources/Info.plist" "$APP/Contents/Info.plist"
printf 'APPL????' > "$APP/Contents/PkgInfo"

# SwiftPM resource bundles (KeyboardShortcuts strings, …) are looked up in
# Contents/Resources by the generated Bundle.module accessors.
for bundle in "$BIN_DIR"/*.bundle; do
    [ -e "$bundle" ] && cp -R "$bundle" "$APP/Contents/Resources/"
done

# App icon
ICONSET="$(mktemp -d)/AppIcon.iconset"
mkdir -p "$ICONSET"
SRC="$ROOT/Resources/AppIcon"
cp "$SRC/app_icon_16.png"   "$ICONSET/icon_16x16.png"
cp "$SRC/app_icon_32.png"   "$ICONSET/icon_16x16@2x.png"
cp "$SRC/app_icon_32.png"   "$ICONSET/icon_32x32.png"
cp "$SRC/app_icon_64.png"   "$ICONSET/icon_32x32@2x.png"
cp "$SRC/app_icon_128.png"  "$ICONSET/icon_128x128.png"
cp "$SRC/app_icon_256.png"  "$ICONSET/icon_128x128@2x.png"
cp "$SRC/app_icon_256.png"  "$ICONSET/icon_256x256.png"
cp "$SRC/app_icon_512.png"  "$ICONSET/icon_256x256@2x.png"
cp "$SRC/app_icon_512.png"  "$ICONSET/icon_512x512.png"
cp "$SRC/app_icon_1024.png" "$ICONSET/icon_512x512@2x.png"
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"

# Ad-hoc signature (set CODESIGN_IDENTITY to sign with a real certificate).
codesign --force --deep --options runtime \
    --entitlements "$ROOT/Resources/Clipword.entitlements" \
    --sign "${CODESIGN_IDENTITY:--}" "$APP"

echo "Built $APP"
