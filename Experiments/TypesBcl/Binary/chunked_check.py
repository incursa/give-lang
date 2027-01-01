# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Split canonical words and frames, verify exact consumption and rejected prefixes."""
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, project, run, serve, wire
from compact_check import encode


def step(next_offset, pending=b"", value=None, end=False):
    fields = dict(complete=value is not None, end=end, value=str(value or 0),
                  pending=wire(pending), next=str(next_offset))
    return dict(type="VarUIntStep", fields=fields)


def feed_cases():
    for bits, width in [(32, 5), (64, 10)]:
        entry = f"Give.Binary.FeedVarUInt{bits}"
        values = {0, 127, 128, 300, 2**bits - 1}
        for i in range(7, bits, 7):
            values.update([2**i - 1, 2**i, 2**i + 1])
        for value in sorted(values):
            data = encode(value)
            for cut in range(len(data)):
                left, right = data[:cut], data[cut:]
                yield entry, [b"", b"!" + left, 1, False], step(cut + 1, left)
                yield entry, [left, b"", 0, False], step(0, left)
                yield entry, [left, b"", 0, True], None if cut else step(0, end=True)
                for final in (True, False):
                    yield entry, [left, b"!" + right + b"\xff", 1, final], step(len(right) + 1, value=value)
            # Progress a byte at a time, including low zero groups.
            for i, octet in enumerate(data):
                expected = step(1, data[:i+1]) if octet >= 128 else step(1, value=value)
                yield entry, [data[:i], bytes([octet]), 0, False], expected
        for offset in [-2147483648, -1, 2, 2147483647]:
            yield entry, [b"", b"!", offset, False], None
        for carry in [b"\0", b"\x80\0", b"\x80"*width]:
            yield entry, [carry, b"!", 0, True], None
        for n in range(1, width):
            yield entry, [b"\x80"*n, b"\0", 0, False], None
        for last in [1 << (bits % 7), 127, 128, 255]:
            yield entry, [b"\xff"*(width-1), bytes([last]), 0, False], None
    for bad in (b"\x80\0", b"\xff\xff\xff\xff\x10", b"\x80"*5, b"\x80"):
        yield "Inspect.Cursor", [bad], None
    yield "Inspect.Cursor", [b"\xac\x02\xff"], 2


def frames():
    route = "Samples.ReadSplitFrame"
    for size in [0, 1, 2, 127, 128, 129, 16384]:
        body = bytes(i % 251 for i in range(size))
        encoded = encode(size) + body
        data = encoded + b"\xff\xff"
        cuts = range(len(data) + 1) if size <= 129 else [0, 1, 2, 3, 8, 16384, len(data)]
        for cut in cuts:
            first, second = data[:cut], data[cut:]
            fields = dict(payload=wire(body), firstNext=str(min(cut, len(encoded))),
                          secondNext=str(max(0, len(encoded)-cut)))
            yield route, [first, second, size], dict(type="SplitFrame", fields=fields)
        yield route, [encoded, b"", size-1], None
        yield route, [b"", encoded[:-1], size], None
    for bad in (b"", b"\x80", b"\x80\0", b"\xff"*5, encode(2**32 - 1)):
        yield route, [bad[:1], bad[1:], 1048576], None
    yield route, [b"\0", b"", 1048577], None


def check(folder):
    files = [HERE / "VarInt.gv", HERE / "Chunked.gv"]
    inspect = project(folder, "Inspect", """namespace Inspect;
import Give.Binary;
public int Cursor(bytes data) { return FeedVarUInt32(Utf8(""), data, 0, true).next; }
""")
    rows = list(feed_cases())
    api = ["--entry", "Inspect.Cursor", "--record-entry", "Give.Binary.FeedVarUInt32",
           "--record-entry", "Give.Binary.FeedVarUInt64"]
    feed = folder / "feed.json"
    feed.write_bytes(run("dotnet", LIB, "package", *api, *files, inspect))
    serve(feed, rows)
    module = folder / "Give.Binary.module"
    sources = [project(folder, f.stem, f.read_text()) for f in files]
    module.write_bytes(run("dotnet", LIB, "pack", "Give.Binary", *sources))
    args = ["package", "--record-entry", "Samples.ReadSplitFrame"]
    client = HERE / "SplitFrame.gv"
    original = run("dotnet", LIB, *args, *files, client)
    pinned = run("dotnet", LIB, *args, "--module", module, sha256(module.read_bytes()).hexdigest(), client)
    if pinned != original:
        raise AssertionError("Pinned frame reader differs")
    sample = folder / "split.json"
    sample.write_bytes(pinned)
    serve(sample, list(frames()))


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        check(Path(tmp))
