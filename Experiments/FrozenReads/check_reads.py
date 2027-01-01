# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Rebuild raw-table identities and read results independently of the .NET storage layer."""
import hashlib
import json
import struct
import sys
from pathlib import Path


def digest(data):
    return hashlib.sha256(data).digest()


def octet(i):
    return ((i * 73) ^ (i >> 13) ^ 251) & 255


def verify(report):
    n = report["length"]
    h = hashlib.sha256()
    for pos in range(0, n, 8192):
        block = bytes(octet(pos + i) for i in range(256)) * 32
        h.update(block[:n-pos])
    blob = h.digest()
    typ = digest(b"give.frozen.type.v1\0raw-bytes.v1\0bytes")
    descriptor = typ + blob + struct.pack("<QQ", 0, n)
    table = digest(b"FrozenResources/reference/1\0" + descriptor)
    model = struct.pack("<8sII32sQ", b"FRZMAN01", 1, 1, blob, n) + table + descriptor
    if table.hex() != report["tableId"] or digest(model).hex() != report["modelPin"]:
        raise ValueError("wrong type, binding or payload identity")
    if report["ReferencedBytes"] != 2*n:
        raise ValueError("charge both input uses")
    for count, key in [(1 << 20, "sum"), (report["reads"], "dynamicSum")]:
        if sum(octet(i*65537 % n) for i in range(count)) != report[key]:
            raise ValueError(f"mismatched {key}")
    print(f"PASS {n} bytes, table {table.hex()}, both read checksums")


if __name__ == "__main__":
    lines = Path(sys.argv[1]).read_text(encoding="utf-8").splitlines()
    reports = [json.loads(line) for line in lines if line.startswith("{")]
    if [r["length"] for r in reports] != [4194561, 16777216] or not lines[-1].startswith("PASS "):
        raise ValueError("incomplete read controls")
    for report in reports:
        verify(report)
