# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Generate the BVR wire independently of either executable."""
import hashlib
import json
from pathlib import Path
import struct

mask = (1 << 64) - 1

def mix(x):
    x = ((x ^ (x >> 30))*0xbf58476d1ce4e5b9) & mask
    x = ((x ^ (x >> 27))*0x94d049bb133111eb) & mask
    return x ^ (x >> 31)

def skew(x):
    p = x % 100
    if p < 50:
        return x & 127
    if p < 75:
        return 128 + ((x >> 8) & 0x3f7f)
    if p < 90:
        return 16384 + ((x >> 8) & 0xfffffff)
    return x & ((1 << 56) - 1)

rows = bytearray()
wire = bytearray()
for i in range(0, 750000, 3):
    a,b,c = mix(i),mix(i+1),mix(i+2)
    n = (a >> 56) & 15
    rows.extend(struct.pack("<BQQQB15s", a & 31, skew(a), skew(b), skew(c), n,
        bytes(((c >> (8*(j%8))) ^ j) & 255 for j in range(n))))
    wire.append(a & 31)
    for v in (skew(a),skew(b),skew(c),n):
        while v >= 128:
            v,digit = divmod(v,128)
            wire.append(128+digit)
        wire.append(v)
    for j in range(n):
        wire.append(((c >> (8*(j%8))) ^ j) & 255)
assert len(wire) == 4175116

assert hashlib.sha256(wire).hexdigest()=="586d449c4972994c2728cdacbd56b2ed85c01a8892d19da229d198f5cd413791"
with Path("expected.bin").open("xb") as expected:
    expected.write(wire)
Path("input").mkdir()
count = json.loads(Path("jit/api.json").read_text())["inputs"]
assert count in (1, 16)
size = len(rows)//count
for i in range(count):
    Path(f"input/{i:02d}").write_bytes(rows[i*size:(i+1)*size])
