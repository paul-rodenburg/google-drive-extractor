#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
tmp="$(mktemp -d "$PWD/.build/FeedChecks.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT
signer="$PWD/.build/sparkle/bin/sign_update"
# Use one throwaway test key. Never access a release key or the login keychain.
openssl rand -base64 32 > "$tmp/key"
printf 'Test release\n' > "$tmp/notes"
image="$tmp/DriveExtractor-1.1.0-macOS.dmg"
printf 'image' > "$image"
/bin/bash appcast.sh "$signer" "$image" "$tmp/notes" "$tmp/appcast.xml" 1.1 1.1.0 14.0 1.1.0 --ed-key-file "$tmp/key"
url="$(xmllint --xpath 'string(//enclosure/@url)' "$tmp/appcast.xml")"
test "$url" = https://github.com/paul-rodenburg/google-drive-extractor/releases/download/1.1.0/DriveExtractor-1.1.0-macOS.dmg
# A changed feed or disk image must fail verification.
sed 's/1\.1\.0/1.1.1/' "$tmp/appcast.xml" > "$tmp/changed.xml"
if "$signer" --ed-key-file "$tmp/key" --verify "$tmp/changed.xml" 2>/dev/null; then exit 1; fi
signature="$(xmllint --xpath 'string(//enclosure/@*[local-name()="edSignature"])' "$tmp/appcast.xml")"
printf 'other' > "$image"
if "$signer" --ed-key-file "$tmp/key" --verify "$image" "$signature" 2>/dev/null; then exit 1; fi
echo "Signed update feed passed"
