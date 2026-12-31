"""Recreate the expected bytes outside either timed implementation."""
import hashlib
import struct
import zlib
from functools import lru_cache
from pathlib import Path

REFERENCE = "9484e00b731815533b0014c5db8615865cafa8c0"
PUBLIC = {
    "test": "dc122cd797e76d1e0b07efe6262829098581816f1727d9a883bd4052a4e659ef",
    "simdev": "0a4de51504d2e72aee2c969b421f4af9b8fa40f5d9e67ca1815c4d9271cff30a",
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def source(name, directory):
    if name in PUBLIC:
        data = (directory / (name + ".dat")).read_bytes()
        if sha(data) != PUBLIC[name]:
            raise ValueError("public input pin")
        return data
    if name == "zeros":
        return bytes(65536)
    length, copies = {"unique": (8 << 20, 1), "mixed": (1 << 20, 8), "aligned": (1052048, 8)}[name]
    return hashlib.shake_256(b"dedup-r19").digest(length) * copies


def reduction(byte):
    for _ in range(32):
        byte = (byte << 1) ^ (0x145c2b6a1 if byte >> 31 else 0)
    return byte


TABLE = tuple(map(reduction, range(256)))


def boundary(data, start, limit):
    # PARSEC calls rabininit(0). The outgoing byte maps to itself.
    h = 0
    for i in range(start, limit):
        if i >= start + 32:
            h ^= data[i - 32]
        h = ((h << 8) & 0xffffffff) ^ data[i] ^ TABLE[h >> 24]
        if i >= start + 31 and not (h & 4095):
            return i + 1
    return limit


def chunks(data, cuts):
    pos = 0
    while pos < len(data):
        stop = len(data)
        if cuts == "pthreads":
            stop = boundary(data, pos + (2 << 20), stop)
        while pos < stop:
            end = boundary(data, pos, stop)
            yield data[pos:end]
            pos = end


@lru_cache(maxsize=16)
def expected(name, cuts, directory=Path("tmp/dedup-reference/inputs")):
    data = source(name, directory)
    seen = set()
    header = struct.pack("<IB", 123456, 0)
    wire = hashlib.sha256(header)
    decisions = hashlib.sha256()
    count, size = 0, len(header)
    for chunk in chunks(data, cuts):
        key = hashlib.sha1(chunk).digest()
        tag = int(key not in seen)
        seen.add(key)
        payload = zlib.compress(chunk) if tag else key
        wire.update(struct.pack("<BQ", tag, len(payload)))
        wire.update(payload)
        decisions.update(struct.pack("<QB20s", len(chunk), tag, key))
        size += 9 + len(payload)
        count += 1
    return dict(input_sha256=sha(data), input_bytes=len(data), output_sha256=wire.hexdigest(),
                output_bytes=size, decisions_sha256=decisions.hexdigest(), codec="zlib",
                chunks=count, literals=len(seen), duplicates=count - len(seen))
