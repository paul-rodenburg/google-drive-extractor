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
tag=""
release=false

usage() {
    echo "Usage: $0 [--version X.Y[.Z]] [--release [--tag GITHUB_TAG]]"
    exit 2
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) [[ $# -ge 2 ]] || usage; version="$2"; shift ;;
        --release) release=true ;;
        --tag) [[ $# -ge 2 ]] || usage; tag="$2"; shift ;;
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

if "$release"; then
    tag="${tag:-$build_version}"
    [[ "$tag" =~ ^[A-Za-z0-9._-]+$ ]] || usage
    # The test script signs with a temporary key file. Releases use the key in the Keychain.
    key=()
    if [[ -n "${SPARKLE_KEY_FILE:-}" ]]; then key=(--ed-key-file "$SPARKLE_KEY_FILE")
    else
        SPARKLE_PUBLIC_KEY="$("$sparkle/bin/generate_keys" -p)" || {
            echo "Create the update key once with: $sparkle/bin/generate_keys" >&2
            exit 1
        }
    fi
    [[ "${SPARKLE_PUBLIC_KEY:-}" =~ ^[A-Za-z0-9+/]{43}=$ ]] || { echo "Invalid Sparkle public key." >&2; exit 1; }
    identity="${MACOS_SIGN_IDENTITY:-}"
    if [[ -n "$identity" ]]; then
        [[ "$identity" == "Developer ID Application: "* ]] || { echo "MACOS_SIGN_IDENTITY must be a Developer ID Application identity." >&2; exit 1; }
        : "${MACOS_NOTARY_PROFILE:?Set MACOS_NOTARY_PROFILE to the notarytool Keychain profile}"
    fi
fi

staging="$(mktemp -d "$workspace/build.XXXXXX")"
trap 'rm -rf "$staging" "${download:-}"' EXIT
app="$staging/$app_name"
contents="$app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources" "$contents/Frameworks"
cp Info.plist "$contents/Info.plist"
cp "$root/DriveExtractor/Languages.tsv" "$contents/Resources/Languages.tsv"
cp Mac.tsv "$contents/Resources/Mac.tsv"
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

sign() {
    if "$release" && [[ -n "$identity" ]]; then codesign --force --timestamp --options runtime --sign "$identity" "$@"
    else codesign --force --sign - "$@"; fi
}
notarize() {
    xcrun notarytool submit "$1" --keychain-profile "$MACOS_NOTARY_PROFILE" --wait
}

if "$release"; then
    framework="$contents/Frameworks/Sparkle.framework/Versions/B"
    for component in "$framework/Autoupdate" "$framework/Updater.app" "$framework"/XPCServices/*.xpc "$framework"; do sign "$component"; done
    sign --entitlements DriveExtractor.entitlements "$app"
    codesign --verify --deep --strict "$app"
    if [[ -n "$identity" ]]; then
        ditto -c -k --keepParent "$app" "$staging/notarize.zip"
        notarize "$staging/notarize.zip"
        xcrun stapler staple "$app"
    fi

    artifacts="$staging/artifacts"
    mkdir "$artifacts"
    image="$artifacts/DriveExtractor-$build_version-macOS.dmg"
    /bin/bash dmg.sh "$app" "$image"
    if [[ -n "$identity" ]]; then
        sign "$image"
        notarize "$image"
        xcrun stapler staple "$image"
    fi
    printf '%s\n' "$notes" > "$staging/notes.md"
    /bin/bash appcast.sh "$sparkle/bin/sign_update" "$image" "$staging/notes.md" "$artifacts/appcast.xml" \
        "$version" "$build_version" "$minimum_os" "$tag" ${key[@]+"${key[@]}"}
    output="$workspace/releases/$build_version"
    rm -rf "$output"
    mkdir -p "$output"
    mv "$image" "$artifacts/appcast.xml" "$output/"
    printf 'Attach both files to the GitHub release %s: %s\n' "$tag" "$output"
    [[ -n "$identity" ]] || echo "Without a Developer ID, users approve the first launch in System Settings > Privacy & Security."
else
    codesign --force --sign - "$app"
    codesign --verify --deep --strict "$app"
    output="$workspace/$app_name"
    rm -rf "$output"
    mv "$app" "$output"
    printf 'Built %s\n' "$output"
fi
