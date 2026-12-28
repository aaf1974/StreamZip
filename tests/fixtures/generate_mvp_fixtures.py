#!/usr/bin/env python3
"""Generate deterministic ZipStream MVP ZIP fixtures (Python standard library only).

Run from repository root: python tests/fixtures/generate_mvp_fixtures.py
zip64-synthetic.zip is metadata/transport-only: its actual Deflate payload is
small, while ZIP64 declares an uncompressed size > 4 GiB. CRC32 describes the
actual payload. It is intentionally not an extractable archive.
"""
from __future__ import annotations
import json
import struct
import zlib
from pathlib import Path

OUT = Path("tests/fixtures/mvp")
COMMENT_SIZE = 65_535
# +123 moves the value off the 4 GiB boundary and exercises ZIP64 parsing.
# 123 is a simple prime that is not divisible by 16.
ZIP64_SIZE = 0x1_0000_0000 + 123
LFH, CDFH, EOCD = 0x04034B50, 0x02014B50, 0x06054B50
ZIP64_EOCD, ZIP64_LOCATOR, ZIP64_EXTRA = 0x06064B50, 0x07064B50, 0x0001
STORED, DEFLATE = 0, 8
# Short readable string for checking the Store method; deterministic by design.
P_STORED = b"ZipStream MVP fixture: Stored method.\nThis payload is deterministic.\n"
# 32 repeats produce 1248 bytes: enough to exercise Deflate while staying compact.
# 32 is a multiple of 16, which is convenient for alignment-related test data.
P_DEFLATE = b"ZipStream MVP fixture: Deflate method.\n" * 32
# Short entry payload for the fixture whose ZIP-level comment is 65,535 bytes
# (the maximum). It verifies that TailSize covers EOCD plus the full comment.
P_COMMENT = b"ZipStream MVP fixture with maximum ZIP comment.\n"
# Synthetic ZIP64: 0xFFFFFFFF placeholders in central-directory fields and
# actual sizes in Extra Field 0x0001; exercises ZIP64 metadata parsing.
P_ZIP64 = b"ZipStream synthetic ZIP64 transport fixture.\n"


def crc(data: bytes) -> int:
    return zlib.crc32(data) & 0xFFFFFFFF


def raw_deflate(data: bytes) -> bytes:
    c = zlib.compressobj(6, zlib.DEFLATED, -15)
    return c.compress(data) + c.flush()


def u16(v: int) -> bytes:
    """Pack an unsigned 16-bit integer as little-endian bytes."""
    return struct.pack("<H", v)


def u64(v: int) -> bytes:
    """Pack an unsigned 64-bit integer as little-endian bytes."""
    return struct.pack("<Q", v)


def local_header(name: bytes, method: int, checksum: int, csize: int,
                 usize: int, zip64: bool = False) -> bytes:
    if zip64:
        cfield = ufield = 0xFFFFFFFF
        body = u64(usize) + u64(csize)
        extra = u16(ZIP64_EXTRA) + u16(len(body)) + body
        version = 45
    else:
        cfield, ufield, extra, version = csize, usize, b"", 20
    return struct.pack("<IHHHHHIIIHH", LFH, version, 0, method, 0, 0x21,
                       checksum, cfield, ufield, len(name), len(extra)) + name + extra


def cd_entry(name: bytes, method: int, checksum: int, csize: int, usize: int,
             local_offset: int, zip64: bool = False) -> bytes:
    if zip64:
        cfield = ufield = 0xFFFFFFFF
        body = u64(usize) + u64(csize)
        extra = u16(ZIP64_EXTRA) + u16(len(body)) + body
        version = 45
    else:
        cfield, ufield, extra, version = csize, usize, b"", 20
    fixed = struct.pack("<IHHHHHHIIIHHHHHII", CDFH, version, version, 0,
                        method, 0, 0x21, checksum, cfield, ufield,
                        len(name), len(extra), 0, 0, 0, 0, local_offset)
    return fixed + name + extra


def eocd(count: int, cd_size: int, cd_offset: int, comment: bytes = b"") -> bytes:
    return struct.pack("<IHHHHIIH", EOCD, 0, 0, count, count,
                       cd_size, cd_offset, len(comment)) + comment


def make_zip32(archive_name: str, entry_name: str, payload: bytes,
               method: int, comment: bytes = b"") -> tuple[dict, bytes]:
    name = entry_name.encode("utf-8")
    packed = payload if method == STORED else raw_deflate(payload)
    checksum = crc(payload)
    lh = local_header(name, method, checksum, len(packed), len(payload))
    data_offset = len(lh)
    cd_offset = len(lh) + len(packed)
    cd = cd_entry(name, method, checksum, len(packed), len(payload), 0)
    archive = lh + packed + cd + eocd(1, len(cd), cd_offset, comment)
    return ({"file": archive_name, "archive_size": len(archive),
             "entries": [{"name": entry_name,
                          "method": "Stored" if method == STORED else "Deflate",
                          "DataOffset": data_offset, "CompressedSize": len(packed),
                          "UncompressedSize": len(payload), "Crc32": f"0x{checksum:08X}",
                          "LocalHeaderOffset": 0}],
             "OffsetOfCD": cd_offset, "SizeOfCD": len(cd),
             "comment_length": len(comment)}, archive)


def make_zip64() -> tuple[dict, bytes]:
    entry_name = "zip64-entry.txt"
    name, payload = entry_name.encode(), P_ZIP64
    packed, checksum = raw_deflate(payload), crc(payload)
    usize = ZIP64_SIZE
    lh = local_header(name, DEFLATE, checksum, len(packed), usize, True)
    data_offset = len(lh)
    cd_offset = len(lh) + len(packed)
    cd = cd_entry(name, DEFLATE, checksum, len(packed), usize, 0, True)
    zip64_eocd_offset = cd_offset + len(cd)
    z_eocd = struct.pack("<IQHHIIQQQQ", ZIP64_EOCD, 44, 45, 45, 0, 0,
                         1, 1, len(cd), cd_offset)
    locator = struct.pack("<IIQI", ZIP64_LOCATOR, 0, zip64_eocd_offset, 1)
    classic_eocd = struct.pack("<IHHHHIIH", EOCD, 0, 0, 0xFFFF, 0xFFFF,
                               0xFFFFFFFF, 0xFFFFFFFF, 0)
    archive = lh + packed + cd + z_eocd + locator + classic_eocd
    return ({"file": "zip64-synthetic.zip", "archive_size": len(archive),
             "synthetic": True, "extractable": False,
             "note": "Transport/metadata fixture only. Actual Deflate payload is small; "
                     "ZIP64 metadata declares an uncompressed size > 4 GiB. "
                     "CRC32 describes actual payload bytes. Do not test extraction.",
             "entries": [{"name": entry_name, "method": "Deflate",
                          "DataOffset": data_offset, "CompressedSize": len(packed),
                          "UncompressedSize": usize, "ActualPayloadLength": len(payload),
                          "Crc32": f"0x{checksum:08X}", "LocalHeaderOffset": 0}],
             "OffsetOfCD": cd_offset, "SizeOfCD": len(cd),
             "Zip64EndOfCentralDirectoryOffset": zip64_eocd_offset}, archive)


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    manifests = []
    cases = [
        ("ordinary-stored.zip", "stored-entry.txt", P_STORED, STORED, b""),
        ("ordinary-deflate.zip", "deflate-entry.txt", P_DEFLATE, DEFLATE, b""),
        ("comment-64k.zip", "comment-entry.txt", P_COMMENT, STORED, b"C" * COMMENT_SIZE),
    ]
    for archive_name, entry_name, payload, method, comment in cases:
        item, data = make_zip32(archive_name, entry_name, payload, method, comment)
        (OUT / archive_name).write_bytes(data)
        manifests.append(item)
    item, data = make_zip64()
    (OUT / item["file"]).write_bytes(data)
    manifests.append(item)
    document = {
        "formatVersion": 1,
        "description": "ZipStream iteration 1b MVP ZIP fixtures. Offsets are zero-based and relative to archive start.",
        "zip64SyntheticDisclaimer": "zip64-synthetic.zip has a small actual Deflate payload but declares an uncompressed size > 4 GiB. It is a transport/metadata test artifact, not an extractable archive.",
        "archives": manifests,
    }
    (OUT / "manifest.json").write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8")
    for item in manifests:
        print(f"\n{item['file']} ({item['archive_size']} bytes)")
        print("Entry | DataOffset | CompressedSize | UncompressedSize | Crc32 | LocalHeaderOffset")
        for entry in item["entries"]:
            print(f"{entry['name']} | {entry['DataOffset']} | {entry['CompressedSize']} | "
                  f"{entry['UncompressedSize']} | {entry['Crc32']} | {entry['LocalHeaderOffset']}")
        print(f"OffsetOfCD={item['OffsetOfCD']}; SizeOfCD={item['SizeOfCD']}")
        if "comment_length" in item: print(f"CommentLength={item['comment_length']}")
    print(f"\nManifest: {OUT / 'manifest.json'}")

if __name__ == "__main__":
    main()
