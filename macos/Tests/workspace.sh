#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
tmp="$(mktemp -d "$PWD/.build/WorkspaceChecks.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT
app="$tmp/WorkspaceChecks.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp Info.plist "$app/Contents/"
cp ../DriveExtractor/Languages.tsv "$app/Contents/Resources/Languages.tsv"
cp Mac.tsv "$app/Contents/Resources/Mac.tsv"
plist=/usr/libexec/PlistBuddy
"$plist" -c "Set :CFBundleIdentifier com.paul-rodenburg.google-drive-extractor.tests" "$app/Contents/Info.plist"
sources=()
for file in Sources/*.swift; do
    if [[ "$file" != Sources/Application.swift ]]; then sources+=("$file"); fi
done
xcrun swiftc -swift-version 5 -enable-bare-slash-regex -module-cache-path .build/ModuleCache \
    -F .build/sparkle -framework Sparkle -Xlinker -rpath -Xlinker "$PWD/.build/sparkle" \
    "$@" "${sources[@]}" Tests/WorkspaceChecks.swift -o "$app/Contents/MacOS/DriveExtractor"
"$app/Contents/MacOS/DriveExtractor"
