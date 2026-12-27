#!/bin/bash
# Creates a disk image with the app beside a link to Applications.
set -euo pipefail
cd "$(dirname "$0")"

app="$1"
output="$2"
name="Google Drive Extractor"
work="$(mktemp -d "$(dirname "$output")/dmg.XXXXXX")"
volume=""
trap 'if [[ -n "$volume" ]]; then hdiutil detach "$volume" -force >/dev/null 2>&1 || true; fi; rm -rf "$work"' EXIT

mkdir -p "$work/files/.background"
ditto "$app" "$work/files/$name.app"
ln -s /Applications "$work/files/Applications"
xcrun swift -module-cache-path "$PWD/.build/ModuleCache" DiskImage.swift "$work/files/.background/background.tiff"

hdiutil create -quiet -volname "$name" -srcfolder "$work/files" -fs HFS+ -format UDRW "$work/layout.dmg"
# Another image with this name may be open, so use the path that this one gets.
volume="$(hdiutil attach "$work/layout.dmg" -readwrite -noverify -noautoopen | sed -n 's#^.*\(/Volumes/.*\)$#\1#p')"
osascript - "$(basename "$volume")" "$name.app" <<'APPLESCRIPT'
on run {volumeName, appName}
    tell application "Finder"
        tell disk volumeName
            open
            set view to container window
            set current view of view to icon view
            set toolbar visible of view to false
            set statusbar visible of view to false
            set bounds of view to {300, 200, 940, 628}
            set options to icon view options of view
            set arrangement of options to not arranged
            set icon size of options to 112
            set text size of options to 13
            set background picture of options to file ".background:background.tiff"
            set position of item appName to {170, 190}
            set position of item "Applications" to {470, 190}
            -- Keep hidden files out of view when Finder shows them.
            repeat with hiddenName in {".background", ".VolumeIcon.icns"}
                try
                    set position of item (contents of hiddenName) to {320, 700}
                end try
            end repeat
            update without registering applications
            delay 1
            close
        end tell
    end tell
end run
APPLESCRIPT
for _ in {1..20}; do [[ -s "$volume/.DS_Store" ]] && break; sleep 0.5; done
[[ -s "$volume/.DS_Store" ]] || { echo "Finder did not save the disk image layout." >&2; exit 1; }
# Finder removes the volume icon when it is added before the layout.
cp "$app/Contents/Resources/DriveExtractor.icns" "$volume/.VolumeIcon.icns"
xcrun SetFile -a C "$volume"
rm -rf "$volume/.fseventsd"
sync
for _ in {1..10}; do hdiutil detach "$volume" >/dev/null 2>&1 && { volume=""; break; }; sleep 1; done
[[ -z "$volume" ]] || { echo "Could not close the disk image." >&2; exit 1; }
hdiutil convert -quiet "$work/layout.dmg" -format ULFO -o "$output"
hdiutil verify -quiet "$output"
