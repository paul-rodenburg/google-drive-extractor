#!/bin/bash
set -euo pipefail

signer="$1"
archive="$2"
notes="$3"
appcast="$4"
version="$5"
build_version="$6"
minimum_os="$7"
shift 7

repository=https://github.com/paul-rodenburg/google-drive-extractor
asset="$(basename "$archive")"
length="$(stat -f %z "$archive")"
signature="$("$signer" "$@" -p "$archive")"
"$signer" "$@" --verify "$archive" "$signature"

cat > "$appcast" <<XML
<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
  <channel>
    <title>Google Drive Extractor for macOS</title>
    <link>$repository/releases</link>
    <sparkle:bundleIdentifier>com.paul-rodenburg.google-drive-extractor</sparkle:bundleIdentifier>
    <item>
      <title>Google Drive Extractor $version</title>
      <link>$repository/releases/tag/v$version</link>
      <sparkle:version>$build_version</sparkle:version>
      <sparkle:shortVersionString>$version</sparkle:shortVersionString>
      <sparkle:minimumSystemVersion>$minimum_os</sparkle:minimumSystemVersion>
      <description sparkle:descriptionFormat="plain-text"><![CDATA[
$(sed 's/]]>/]]]]><![CDATA[>/g' "$notes")
]]></description>
      <enclosure url="$repository/releases/download/v$version/$asset" type="application/octet-stream" length="$length" sparkle:edSignature="$signature"/>
    </item>
  </channel>
</rss>
XML

xmllint --noout "$appcast"
"$signer" "$@" "$appcast"
"$signer" "$@" --verify "$appcast"
