#!/usr/bin/env bash
# Package a NativeAOT Linux publish folder as a .tar.gz.
# Usage: installer/package-linux.sh <rid> <version> <publish-dir> <output-dir>
set -euo pipefail
rid=$1 version=$2 publish=$3 out=$4
name="NurseScheduler-$version-$rid"
stage=$(mktemp -d)
mkdir -p "$stage/$name" "$out"
# Debug symbols (*.dbg) are left out.
cp -a "$publish/." "$stage/$name/"
find "$stage/$name" -name '*.dbg' -delete
cp LICENSE NOTICE THIRD_PARTY_NOTICES.md "$stage/$name/"
chmod +x "$stage/$name/NurseScheduler"
tar -C "$stage" -czf "$out/$name.tar.gz" "$name"
echo "Created $out/$name.tar.gz"
