# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent, exact integer oracle for the portable binary additions."""
from hashlib import sha256
from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory
import json

from check import HERE, HOST, LIB, project, run, serve, wire


def encode(n):
    groups = [n >> k & 127 for k in range(0, max(1, n.bit_length()), 7)]
    return bytes([group + 128 for group in groups[:-1]] + [groups[-1]])


def cases():
    rng = Random(20261217)
    for bits in (32, 64):
        limit = 1 << bits
        samples = {0, 1, limit - 1, *(rng.getrandbits(bits) for _ in range(256))}
        for i in range(bits):
            samples.update([(1 << i) - 1, 1 << i, (1 << i) + 1, (limit - 1) ^ (1 << i)])
        suffix = str(bits)
        for word in sorted(samples):
            yield "PopCount" + suffix, [word], word.bit_count()
            yield "LeadingZeroCount" + suffix, [word], bits - word.bit_length()
            yield "TrailingZeroCount" + suffix, [word], (word & -word).bit_length() - 1 if word else bits
            yield "IsPowerOfTwo" + suffix, [word], word.bit_count() == 1
            yield "ReverseBits" + suffix, [word], int(f"{word:0{bits}b}"[::-1], 2)
            rounded = 1 << max(0, word - 1).bit_length()
            yield "RoundUpPowerOfTwo" + suffix, [word], rounded if rounded < limit else "Overflow"
            signed = (word // 2) ^ -(word % 2)
            yield "ZigZag" + suffix, [signed], word
            yield "UnZigZag" + suffix, [word], signed
            data = encode(word)
            for prefix, value in [("UInt", word), ("Int", signed)]:
                kind = "Var" + prefix + suffix
                yield "Write" + kind, [value], data
                yield "Read" + kind, [b"!" + data + b"\xff", 1], {
                    "type": kind, "fields": {"value": str(value), "next": str(len(data) + 1)}
                }
        # Every illegal final group, including continuation and excess value bits.
        groups = (bits + 6) // 7
        bad = [b"\x80" * i for i in range(groups + 1)]
        bad += [b"\x81" * i + b"\0" for i in range(1, groups)]
        bad += [b"\xff" * (groups - 1) + bytes([i]) + b"\0" for i in range(1 << (bits % 7), 256)]
        for prefix in ("UInt", "Int"):
            name = "ReadVar" + prefix + suffix
            for malformed in bad:
                yield name, [malformed, 0], "Contract"
            for offset in (-2147483648, -1, 1, 2147483647):
                yield name, [b"\0", offset], "Contract"

    for length in (0, 1, 2, 127, 128, 255, 16383, 16384, 65536):
        payload = rng.randbytes(length)
        frame = encode(length) + payload
        yield "WriteVarFrame", [payload, length], frame
        yield "ReadVarFrame", [b"!" + frame + b"\x01x", 1, length], {
            "type": "ByteFrame", "fields": {"payload": wire(payload), "next": str(1 + len(frame))}
        }
        yield "ReadVarFrame", [frame, 0, length - 1], "Contract"
        yield "WriteVarFrame", [payload, length - 1], "Contract"
        yield "ReadVarFrame", [frame[:-1], 0, length], "Contract"
    for data in (b"\x80\0", encode(2**31), encode(2**32-1), encode(2**32)):
        yield "ReadVarFrame", [data, 0, 2147483647], "Contract"


def messages():
    for n in [0, 1, 127, 128, 300, (1 << 64) - 1]:
        for payload in [b"", b"Hi", bytes(range(256)), bytes(65536)]:
            data = encode(n) + encode(len(payload)) + payload
            yield "Samples.EncodeMessage", [n, payload], data
            yield "Samples.DecodeMessage", [data], {
                "type": "Message", "fields": {"id": str(n), "body": wire(payload)}
            }
            yield "Samples.DecodeMessage", [data[:-1]], None
            yield "Samples.DecodeMessage", [data + b"\0"], None
    yield "Samples.EncodeMessage", [0, bytes(65537)], None
    yield "Samples.DecodeMessage", [b"\0" + encode(65537) + bytes(65537)], None


def check(folder):
    rows = list(cases())
    names = sorted({row[0] for row in rows})
    expose = [arg for name in names for arg in
              ("--record-entry" if name.startswith("Read") else "--entry", "Give.Binary." + name)]
    files = [HERE / f for f in ("BitOperations.gv", "VarInt.gv", "Frames.gv")]
    # A separately compiled client must see the same layouts and contracts.
    sources = [project(folder, f.stem, f.read_text()) for f in files]
    module = folder / "Give.Binary.module"
    module.write_bytes(run("dotnet", LIB, "pack", "Give.Binary", *sources))
    api = ["--entry", "Samples.EncodeMessage", "--record-entry", "Samples.DecodeMessage"]
    client = HERE / "CompactMessage.gv"
    by_source = run("dotnet", LIB, "package", *api, *files, client)
    linked = run("dotnet", LIB, "package", *api, "--module", module,
                 sha256(module.read_bytes()).hexdigest(), client)
    if by_source != linked:
        raise AssertionError("Module and source builds differ")
    sample = folder / "sample.json"
    sample.write_bytes(linked)
    serve(sample, list(messages()))
    plan = folder / "compact.json"
    plan.write_bytes(run("dotnet", LIB, "package", *expose, *files))
    requests, expected = [], {}
    for index, (name, args, answer) in enumerate(rows):
        key = str(index)
        requests.append(json.dumps(dict(id=key, entry="Give.Binary." + name, args=list(map(wire, args)))))
        failure = answer if answer in ("Overflow", "Contract") else None
        expected[key] = dict(id=key, value=None if failure else wire(answer),
                             failure=failure, calls=[], publication=None)
    data = ("\n".join(requests) + "\n").encode()
    for mode in (["--checked"], ["--workers", "4"]):
        pending = expected.copy()
        for line in run("dotnet", HOST, "--serve", plan, *mode, data=data).splitlines():
            actual = json.loads(line)
            key = actual["id"]
            want = pending.pop(key)
            if actual != want:
                raise AssertionError((requests[int(key)][:150], str(actual)[:180], str(want)[:180]))
        if pending:
            raise AssertionError(("Missing responses", len(pending)))
        print("PASS", *mode, len(rows), "cases for", len(names), "Give.Binary entries")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        check(Path(tmp))
