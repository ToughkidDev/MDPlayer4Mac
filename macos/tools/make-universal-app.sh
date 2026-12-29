#!/bin/bash
#
# Builds the release app: a self-contained MDPlayer4Mac.app for Apple Silicon and Intel Macs,
# ad-hoc signed, and its zip. Runs on either kind of Mac (Xcode command line tools and the
# .NET SDK 9.0.300 or later). Used by .github/workflows/release-macos.yml and xcode-build.yml.
#
# Usage: macos/tools/make-universal-app.sh <version, as 0.3.10> <new output folder>

set -euo pipefail

if [ $# -ne 2 ]; then
    echo "usage: $0 <version> <output folder>" >&2
    exit 2
fi
NAME="$1"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# .NET takes only numbers as a Version: a release name that ends in a letter (0.3.8c)
# goes in as the informational version, and its numbers (0.3.8) as the Version.
NUMBERS="$(printf '%s' "$NAME" | sed 's/[^0-9.].*$//')"
if [ -e "$2" ]; then
    echo "error: $2 is already there." >&2
    exit 1
fi
mkdir -p "$2"
OUT="$(cd "$2" && pwd)"
APP="$OUT/MDPlayer4Mac.app"
MACOS_DIR="$APP/Contents/MacOS"
RESOURCES_DIR="$APP/Contents/Resources"
BRIDGE="libMDPlayerForceTouch.dylib"
ZIP="MDPlayer4Mac-osx-universal.zip"

# --- Both builds -------------------------------------------------------------------
for rid in osx-arm64 osx-x64; do
    dotnet publish "$ROOT/macos/MDPlayerUI/MDPlayerUI.csproj" \
        --configuration Release \
        --runtime "$rid" \
        --self-contained true \
        --property:PublishSingleFile=true \
        --property:DebugType=None \
        --property:Version="$NUMBERS" \
        --property:InformationalVersion="$NAME" \
        --output "$OUT/publish/$rid"
done
# Only the executable and the Force Touch bridge are per architecture. Anything else that
# differs would be wrong on one of the two Macs.
diff -r -x MDPlayer4Mac -x "$BRIDGE" "$OUT/publish/osx-arm64" "$OUT/publish/osx-x64"

# --- The bundle ----------------------------------------------------------------------
mkdir -p "$MACOS_DIR" "$RESOURCES_DIR/Licenses"
cp -R "$OUT/publish/osx-arm64/." "$MACOS_DIR/"
mv "$MACOS_DIR/MDPlayer4Mac" "$MACOS_DIR/MDPlayer4Mac-arm64"
cp "$OUT/publish/osx-x64/MDPlayer4Mac" "$MACOS_DIR/MDPlayer4Mac-x86_64"
xcrun clang -O2 -Wall -Werror -arch arm64 -arch x86_64 -mmacosx-version-min=13.0 \
    "$ROOT/macos/MDPlayerUI/Native/UniversalLauncher.c" -o "$MACOS_DIR/MDPlayer4Mac"
lipo -create "$OUT/publish/osx-arm64/$BRIDGE" "$OUT/publish/osx-x64/$BRIDGE" -output "$MACOS_DIR/$BRIDGE"

cp "$ROOT/macos/MDPlayerUI/Assets/MDPlayer4Mac.icns" "$RESOURCES_DIR/MDPlayer4Mac.icns"
cp "$ROOT/LICENSE.txt" "$RESOURCES_DIR/Licenses/MDPlayer4Mac.txt"
cp "$ROOT/macos/MDSound/LICENSE.txt" "$RESOURCES_DIR/Licenses/MDSound.txt"
cp "$ROOT/macos/ThirdParty/mucomDotNET/LICENSE.txt" "$RESOURCES_DIR/Licenses/mucomDotNET.txt"
cp "$ROOT/macos/MucomDriver/YMFM-LICENSE.txt" "$RESOURCES_DIR/Licenses/YMFM.txt"
cp "$ROOT/macos/ThirdParty/PMDDotNET/LICENSE.txt" "$RESOURCES_DIR/Licenses/PMDDotNET.txt"
cp "$ROOT/macos/ThirdParty/muapDotNET/license/LICENSE.txt" "$RESOURCES_DIR/Licenses/muapDotNET.txt"
cp "$ROOT/macos/ThirdParty/muapDotNET/license/COPYING.TXT" "$RESOURCES_DIR/Licenses/muapDotNET-COPYING.txt"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key><string>en</string>
  <key>CFBundleDisplayName</key><string>MDPlayer4Mac</string>
  <key>CFBundleExecutable</key><string>MDPlayer4Mac</string>
  <key>CFBundleIconFile</key><string>MDPlayer4Mac.icns</string>
  <key>CFBundleIdentifier</key><string>com.toughkiddev.mdplayer4mac</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleName</key><string>MDPlayer4Mac</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$NAME</string>
  <key>CFBundleVersion</key><string>$NAME</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

# --- Signing: everything inside first, then the bundle ----------------------------------
# (data files too: codesign takes everything in Contents/MacOS for code)
find "$MACOS_DIR" -type f ! -path "$MACOS_DIR/MDPlayer4Mac" \
    ! -path "$MACOS_DIR/MDPlayer4Mac-arm64" ! -path "$MACOS_DIR/MDPlayer4Mac-x86_64" \
    -exec codesign --force --sign - --timestamp=none {} +
# (the two executables are the app itself, so they carry its identifier)
codesign --force --sign - --timestamp=none --identifier com.toughkiddev.mdplayer4mac \
    "$MACOS_DIR/MDPlayer4Mac-arm64" "$MACOS_DIR/MDPlayer4Mac-x86_64"
codesign --force --sign - --timestamp=none "$APP"

# --- Checks ---------------------------------------------------------------------------
plutil -lint "$APP/Contents/Info.plist"
lipo "$MACOS_DIR/MDPlayer4Mac-arm64" -verify_arch arm64
lipo "$MACOS_DIR/MDPlayer4Mac-x86_64" -verify_arch x86_64
lipo "$MACOS_DIR/MDPlayer4Mac" -verify_arch arm64 x86_64
for lib in "$MACOS_DIR"/*.dylib; do
    lipo "$lib" -verify_arch arm64 x86_64
done
for sample in BD SD TOP HH TOM RIM; do
    test -s "$MACOS_DIR/2608_${sample}.WAV"
done

ditto -c -k --sequesterRsrc --keepParent "$APP" "$OUT/$ZIP"
(cd "$OUT" && shasum -a 256 "$ZIP" > "$ZIP.sha256")
mkdir "$OUT/verified"
ditto -x -k "$OUT/$ZIP" "$OUT/verified"
codesign --verify --deep --strict --verbose=2 "$OUT/verified/MDPlayer4Mac.app"
ls -la "$OUT/verified/MDPlayer4Mac.app/Contents/MacOS" "$OUT/$ZIP"
