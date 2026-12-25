#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")"
root="$(cd .. && pwd)"
workspace="$PWD/.build"
sparkle_version=2.11.1
sparkle_checksum=d1ab0b72bb04127d1bc3c530a65521a69399149c772d18937e4b5a18a73ade98
sparkle="$workspace/sparkle"
app_name="Google Drive Extractor.app"
minimum_os=14.0
version=""
release=false

usage() {
    echo "Usage: $0 [--version X.Y[.Z]] [--release]"
    exit 2
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) [[ $# -ge 2 ]] || usage; version="$2"; shift ;;
        --release) release=true ;;
        *) usage ;;
    esac
    shift
done

if [[ -z "$version" ]]; then
    version="$(awk '{ sub(/\r$/, "") } /^## [0-9]+\.[0-9]+(\.[0-9]+)?[[:space:]]*$/ { print $2; exit }' "$root/versions.md")"
fi
[[ "$version" =~ ^[0-9]+\.[0-9]+(\.[0-9]+)?$ ]] || usage
notes="$(awk -v version="$version" '
    { sub(/\r$/, "") }
    /^## [0-9]+\.[0-9]+(\.[0-9]+)?[[:space:]]*$/ {
        if (reading) exit
        reading = ($2 == version)
        if (reading) found = 1
        next
    }
    reading { print }
    END { if (!found) exit 1 }
' "$root/versions.md")" || { echo "Add a ## $version section to versions.md." >&2; exit 1; }

build_version="$version"
if [[ ! "$version" =~ \.[0-9]+\.[0-9]+$ ]]; then build_version="$version.0"; fi

if "$release"; then
    : "${MACOS_SIGN_IDENTITY:?Set MACOS_SIGN_IDENTITY to the Developer ID Application identity}"
    : "${MACOS_NOTARY_PROFILE:?Set MACOS_NOTARY_PROFILE to the notarytool Keychain profile}"
    : "${SPARKLE_PUBLIC_KEY:?Set SPARKLE_PUBLIC_KEY to the public key from generate_keys}"
    if [[ ! "$MACOS_SIGN_IDENTITY" == "Developer ID Application: "* ||
          ! "$SPARKLE_PUBLIC_KEY" =~ ^[A-Za-z0-9+/]{43}=$ ]]; then
        echo "Use a Developer ID Application identity and a base64 Sparkle public key." >&2
        exit 1
    fi
fi

mkdir -p "$workspace"
if [[ ! -x "$sparkle/bin/sign_update" || ! -f "$sparkle/.version" || "$(cat "$sparkle/.version")" != "$sparkle_version" ]]; then
    download="$(mktemp -d "$workspace/sparkle.XXXXXX")"
    trap 'rm -rf "$download"' EXIT
    curl --fail --location --retry 2 -o "$download/Sparkle.tar.xz" \
        "https://github.com/sparkle-project/Sparkle/releases/download/$sparkle_version/Sparkle-$sparkle_version.tar.xz"
    printf '%s  %s\n' "$sparkle_checksum" "$download/Sparkle.tar.xz" | shasum -a 256 -c
    mkdir "$download/payload"
    tar -xJf "$download/Sparkle.tar.xz" -C "$download/payload"
    printf '%s\n' "$sparkle_version" > "$download/payload/.version"
    rm -rf "$sparkle"
    mv "$download/payload" "$sparkle"
fi

staging="$(mktemp -d "$workspace/build.XXXXXX")"
trap 'rm -rf "$staging" "${download:-}"' EXIT
app="$staging/$app_name"
contents="$app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources" "$contents/Frameworks"
cp Info.plist "$contents/Info.plist"
cp "$root/versions.md" "$contents/Resources/versions.md"
cp "$sparkle/LICENSE" "$contents/Resources/Sparkle-LICENSE"
ditto "$sparkle/Sparkle.framework" "$contents/Frameworks/Sparkle.framework"
plist=/usr/libexec/PlistBuddy
"$plist" -c "Set :CFBundleShortVersionString $version" "$contents/Info.plist"
"$plist" -c "Set :CFBundleVersion $build_version" "$contents/Info.plist"
if "$release"; then
    "$plist" -c "Add :SUPublicEDKey string $SPARKLE_PUBLIC_KEY" "$contents/Info.plist"
else
    "$plist" -c 'Set :CFBundleIdentifier com.paul-rodenburg.google-drive-extractor.dev' "$contents/Info.plist"
fi

# Convert the largest representation from the existing project icon.
sips -s format png "$root/DriveExtractor/DriveExtractor.ico" --out "$staging/icon.png" >/dev/null
sips -s format icns "$staging/icon.png" --out "$contents/Resources/DriveExtractor.icns" >/dev/null

swift_flags=(-swift-version 5 -enable-bare-slash-regex -O -F "$sparkle" -framework Sparkle
    -module-cache-path "$workspace/ModuleCache" -Xlinker -rpath -Xlinker @executable_path/../Frameworks)
if [[ "${SWIFT_DISABLE_PLUGIN_SANDBOX:-0}" == 1 ]]; then swift_flags+=(-disable-sandbox); fi

for arch in arm64 x86_64; do
    xcrun swiftc "${swift_flags[@]}" -target "$arch-apple-macos$minimum_os" Sources/*.swift -o "$staging/DriveExtractor-$arch"
done
lipo -create "$staging"/DriveExtractor-{arm64,x86_64} -output "$contents/MacOS/DriveExtractor"

if "$release"; then
    if [[ "$("$sparkle/bin/generate_keys" -p)" != "$SPARKLE_PUBLIC_KEY" ]]; then
        echo "SPARKLE_PUBLIC_KEY must match the signing key in your Keychain." >&2
        exit 1
    fi
    framework="$contents/Frameworks/Sparkle.framework/Versions/B"
    for component in "$framework/Autoupdate" "$framework/Updater.app" "$framework"/XPCServices/*.xpc "$framework" "$app"; do
        codesign --force --timestamp --options runtime --sign "$MACOS_SIGN_IDENTITY" "$component"
    done
    codesign --verify --deep --strict "$app"

    upload="$staging/notarize.zip"
    ditto -c -k --keepParent "$app" "$upload"
    xcrun notarytool submit "$upload" --keychain-profile "$MACOS_NOTARY_PROFILE" --wait
    xcrun stapler staple "$app"
    xcrun stapler validate "$app"

    artifacts="$staging/artifacts"
    mkdir "$artifacts"
    asset="DriveExtractor-$build_version-macOS"
    ditto -c -k --keepParent "$app" "$artifacts/$asset.zip"
    printf '%s\n' "$notes" > "$artifacts/$asset.md"
    /bin/bash appcast.sh "$sparkle/bin/sign_update" "$artifacts/$asset.zip" "$artifacts/$asset.md" \
        "$artifacts/appcast.xml" "$version" "$build_version" "$minimum_os"
    output="$workspace/releases/$build_version"
    mkdir -p "$output"
    mv "$artifacts/$asset.zip" "$artifacts/appcast.xml" "$output/"
    printf 'Release artifacts: %s\n' "$output"
else
    codesign --force --sign - "$app"
    codesign --verify --deep --strict "$app"
    output="$workspace/$app_name"
    rm -rf "$output"
    mv "$app" "$output"
    printf 'Built %s\n' "$output"
fi
