#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")/.."
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

xcrun python3 - "$tmp" <<'PY'
from pathlib import Path
import stat
import struct
import sys
import zipfile

root = Path(sys.argv[1])
source = root / "input"
nested = source / "subfolder"
nested.mkdir(parents=True)
with zipfile.ZipFile(source / "drive-download-20260101T100000Z-001.zip", "w", zipfile.ZIP_DEFLATED) as archive:
    dated = zipfile.ZipInfo("Photos/cat.txt", (2010, 1, 2, 10, 0, 0))
    archive.writestr(dated, "first")
    archive.writestr("Empty/", "")
    archive.writestr("Folder", "file")
    archive.writestr("Large.txt", "a" * 1_000_000)
    archive.writestr("Photos/100%2F#file.txt", "literal")
    archive.writestr("Zero.txt", "")

# Force ZIP64 central records and local size fields without making a multi-gigabyte fixture.
zipfile.ZIP64_LIMIT = 4
with zipfile.ZipFile(nested / "drive-download-20260101T100000Z-003.zip", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("photos/CAT.TXT", "second")
    archive.writestr("Folder/nested.txt", "nested")
zipfile.ZIP64_LIMIT = (1 << 31) - 1
with zipfile.ZipFile(root / "Traversal.zip", "w") as archive:
    archive.writestr("../outside", "invalid")
with zipfile.ZipFile(root / "Symlink.zip", "w") as archive:
    item = zipfile.ZipInfo("link")
    item.create_system = 3
    item.external_attr = (stat.S_IFLNK | 0o777) << 16
    archive.writestr(item, "/tmp/outside")
damaged = root / "CRC.zip"
with zipfile.ZipFile(damaged, "w") as archive:
    archive.writestr("file", "original")
data = bytearray(damaged.read_bytes())
offset = 30 + sum(struct.unpack_from("<HH", data, 26))
data[offset] ^= 0x01
damaged.write_bytes(data)
with zipfile.ZipFile(root / "inside.zip", "w") as archive:
    archive.writestr("note.txt", "nested")
with zipfile.ZipFile(root / "takeout-20260101T100000Z-001.zip", "w") as archive:
    archive.writestr("Takeout/Album/metadata.json", '{"title":"Summer"}')
    archive.writestr("Takeout/Album/picture.jpg", "some bytes")
    archive.writestr("Takeout/Album/picture.jpg.supplemental-metadata.json", '{"photoTakenTime":{"timestamp":"1234567890"}}')
    archive.writestr("Takeout/other.jpg", "some bytes")
    archive.write(root / "inside.zip", "Takeout/inside.zip")
with zipfile.ZipFile(root / "merge.zip", "w") as archive:
    archive.writestr("a.txt", "new")
    archive.writestr("b.txt", "later")
PY

xcrun swiftc -swift-version 5 -enable-bare-slash-regex -module-cache-path "$tmp/ModuleCache" \
    Sources/Localization.swift Sources/ZIP.swift Sources/Extraction.swift Sources/ReviewTools.swift Sources/Output.swift Sources/Jobs.swift Tests/ExtractionChecks.swift -o "$tmp/ExtractionChecks"
"$tmp/ExtractionChecks" "$tmp"
