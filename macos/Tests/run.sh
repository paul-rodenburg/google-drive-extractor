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
PY

xcrun swiftc -swift-version 5 -enable-bare-slash-regex -module-cache-path "$tmp/ModuleCache" \
    Sources/ZIP.swift Sources/Extraction.swift Tests/ExtractionChecks.swift -o "$tmp/ExtractionChecks"
"$tmp/ExtractionChecks" "$tmp"
