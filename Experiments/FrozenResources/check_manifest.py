# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent little-endian fixture for the standalone --manifest probe."""
import hashlib
import json
from pathlib import Path
import struct
import sys


def sha(data):
    return hashlib.sha256(data).digest()


def record_type(scope, port):
    assert "\0" not in scope + port
    return sha(("give.frozen.type.v1\0owned-record-json.v1\0" + scope + "\0" + port).encode())


def main(result):
    row = b'{"type":"Row","fields":{"z":"42","a":"-3"}}'
    octets = bytes([3, 2, 1, 0])
    blobs = {sha(value): value for value in (row, octets, b"")}
    module = record_type("module", "record.Row.z.int.a.int@" + "a" * 64)
    local = record_type("package." + "B" * 64, "record.Row.z.int.a.int@unit.Test")
    binary = sha(b"example.octets")
    rows, uses = {}, []

    def add(t, data, offset, size):
        descriptor = struct.pack("<32s32sQQ", t, sha(data), offset, size)
        key = sha(b"FrozenResources/reference/1\0" + descriptor)
        rows[key] = descriptor
        uses.append(dict(Id=key.hex(), TypeId=t.hex()))

    for t in (module, local, module):
        add(t, row, 0, len(row))
    add(binary, octets, 1, 2)
    add(binary, octets, 4, 0)
    add(binary, b"", 0, 0)
    wire = struct.pack("<8sII", b"FRZMAN01", len(blobs), len(rows))
    wire += b"".join(struct.pack("<32sQ", key, len(blobs[key])) for key in sorted(blobs))
    wire += b"".join(key + rows[key] for key in sorted(rows))
    payload = b"".join(blobs[key] for key in sorted(blobs))
    expected = dict(Pin=sha(wire).hex(), wire=wire.hex(), payload=payload.hex(), uses=uses)
    if result["fixture"] != expected or result["passed"] is not True:
        raise ValueError("fixture differs from independent encoder")
    print(f'PASS {len(wire)} manifest bytes, {len(payload)} payload bytes, {len(uses)} uses, pin {expected["Pin"]}')


if __name__ == "__main__":
    main(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8")))
