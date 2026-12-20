#!/usr/bin/env bash
# Wrap a NativeAOT macOS publish folder in an ad-hoc signed .app bundle and zip it.
# Usage: installer/package-macos.sh <rid> <version> <publish-dir> <output-dir>
set -euo pipefail
rid=$1 version=$2 publish=$3 out=$4
name="NurseScheduler-$version-$rid"
short=${version%%-*}   # CFBundleShortVersionString must be numeric
stage=$(mktemp -d)
app="$stage/NurseScheduler.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
# Debug symbols (*.dSYM, *.dbg) are left out.
cp -R "$publish/." "$app/Contents/MacOS/"
find "$app/Contents/MacOS" \( -name '*.dSYM' -o -name '*.dbg' \) -prune -exec rm -rf {} +
cp LICENSE NOTICE THIRD_PARTY_NOTICES.md "$app/Contents/Resources/"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>NurseScheduler</string>
  <key>CFBundleDisplayName</key><string>NurseScheduler</string>
  <key>CFBundleIdentifier</key><string>io.github.bytecakelake.NurseScheduler</string>
  <key>CFBundleExecutable</key><string>NurseScheduler</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>CFBundleShortVersionString</key><string>$short</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
chmod +x "$app/Contents/MacOS/NurseScheduler"
# Apple Silicon refuses to run unsigned code; an ad-hoc signature is enough
# to launch locally (users still confirm on first open: no notarization).
codesign --force --deep --sign - "$app"
ditto -c -k --keepParent "$app" "$out/$name.zip"
echo "Created $out/$name.zip"
