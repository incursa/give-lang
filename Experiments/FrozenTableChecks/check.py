# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent little-endian encoding from the fixture's logical values."""
import hashlib
import json
import struct
import sys
from pathlib import Path


def digest(data):
    return hashlib.sha256(data).digest()


def directory(blobs, slots):
    result = struct.pack("<8sii", b"GIVETB01", len(blobs), len(slots))
    for key in sorted(blobs):
        result += struct.pack("<32sq", key, blobs[key])
    ids = []
    for item in slots:
        descriptor = struct.pack("<32s32sqq", *item)
        key = digest(b"FrozenResources/reference/1\0" + descriptor)
        ids.append(key.hex())
        result += key + descriptor
    return digest(result).hex(), ids, result


def check(path):
    small, first, second, status = path.read_text(encoding="utf-8").splitlines()
    if not status.startswith("PASS "):
        raise ValueError("incomplete run")
    raw = digest(b"give.frozen.type.v1\0raw-bytes.v1\0bytes")
    a, b = bytes([1, 2, 3, 4]), bytes([11, 12])
    x, y = digest(a), digest(b)
    values = {x: a, y: b}
    pin, _, wire = directory({x: 4, y: 2}, [
        (raw, x, 1, 2), (raw, y, 0, 2), (digest(b"other type"), x, 1, 2),
        (raw, x, 4, 0), (raw, x, 1, 2)])
    wire += b"".join(values[k] for k in sorted(values))
    if json.loads(small) != dict(Pin=pin, frame=wire.hex()):
        raise ValueError("different canonical frame")
    for row, size in zip((first, second), (4 << 20, 16 << 20)):
        reported = json.loads(row)
        h = hashlib.sha256()
        chunk = bytes([42, 43]) * 32768
        for _ in range(size // len(chunk)):
            h.update(chunk)
        blob = h.digest()
        pin, ids, _ = directory({blob: size}, [(raw, blob, 0, size)] * 2 + [(raw, blob, size - 1, 1)])
        if (reported["size"], reported["Pin"], reported["Id"], reported["sum"]) != (size, pin, ids[0], sum(chunk)):
            raise ValueError("different large table identity or read checksum")
    print("PASS independent frame, payload hashes, typed reference IDs and pins")


if __name__ == "__main__":
    check(Path(sys.argv[1]))
