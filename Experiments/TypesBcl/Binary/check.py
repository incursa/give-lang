# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the library independently of Python's unbounded integer representation."""
from base64 import b64encode
from hashlib import sha256
import json
from pathlib import Path
from random import Random
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
GIVE = ROOT / "give"
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"


def run(*cmd, data=b"", reject=None):
    result = subprocess.run(cmd, cwd=ROOT, input=data, capture_output=True, timeout=180)
    if reject is not None:
        if result.returncode != 1 or result.stdout or reject not in result.stderr:
            raise RuntimeError((cmd, result.returncode, result.stdout[:200], result.stderr[:300]))
    elif result.returncode:
        raise RuntimeError((cmd, result.returncode, result.stdout[:200], result.stderr[:300]))
    return result.stdout


def wire(value):
    if isinstance(value, bytes):
        return b64encode(value).decode()
    if type(value) is int:
        return str(value)
    return value


def cases():
    rng = Random(723)
    for width in (8, 16, 32, 64):
        size = width // 8
        mask = (1 << width) - 1

        def word(n):
            return int.from_bytes((n & mask).to_bytes(size, 'big'), 'big', signed=width >= 32)

        read, write = f"Flags.Read{width}", f"Flags.Set{width}"
        for i in range(width):
            bit = 1 << i
            for raw in (0, mask, bit, mask ^ bit, rng.getrandbits(width)):
                n = word(raw)
                yield read, [n, i], int(bool(raw & bit))
                yield write, [n, i, 1], word(raw | bit)
                yield write, [n, i, 0], word(raw & ~bit)
                if width == 64:
                    yield "Flags.Toggle", [n, i], word(raw ^ bit)
                    yield "Flags.WasSet", [n, i, True], bool(raw & bit)
        for i in (-2147483648, -1, width, 2147483647):
            yield read, [0, i], None
            yield write, [0, i, 0], None
            if width == 64:
                yield "Flags.WasSet", [0, i, False], False
                yield "Flags.WasSet", [0, i, True], None
        for bad in (-1, 2, 2147483647):
            yield write, [0, 0, bad], None
        if width < 32:
            for bad in (-1, mask + 1):
                yield read, [bad, 0], None
                yield write, [bad, 0, 1], None
        if width != 8:
            for order in ("big", "little"):
                suffix = str(width) + ("BE" if order == "big" else "LE")
                reader, writer = "Give.Binary.Read" + suffix, "Give.Binary.Write" + suffix
                for raw in [0, mask, 1, 1 << (width-1)] + [rng.getrandbits(width) for _ in range(48)]:
                    data = raw.to_bytes(size, order)
                    value = int.from_bytes(data, order, signed=width == 64)
                    yield reader, [data, 0], value
                    yield reader, [b"\x7f" + data + b"\xff", 1], value
                    yield writer, [value], data
                for start in (-2147483648, -1, 1, 2147483647):
                    yield reader, [bytes(size), start], None
                for length in range(size):
                    yield reader, [bytes(length), 0], None
                if width < 64:
                    for bad in (-1, mask+1):
                        yield writer, [bad], None
    for seed in [0, -1] + [1 << i for i in range(64)] + [rng.getrandbits(64) for _ in range(64)]:
        # Transpose via byte columns, independently of the Give index formula.
        columns = (seed % (1 << 64)).to_bytes(8, "little")
        n = int.from_bytes(columns, "little", signed=True)
        expected = bytes(sum(((b >> row) & 1) << col for col, b in enumerate(columns)) for row in range(8))
        answer = int.from_bytes(expected, "little", signed=True)
        yield "Flags.Transpose", [n], answer
        yield "Flags.Transpose", [answer], n


def serve(plan, rows):
    requests, expected = [], {}
    for i, (entry, args, value) in enumerate(rows):
        requests.append(json.dumps(dict(id=str(i), entry=entry, args=list(map(wire, args)))))
        expected[str(i)] = dict(id=str(i), value=wire(value), failure="Contract" if value is None else None,
                                calls=[], publication=None)
    for mode in (["--checked"], ["--workers", "4"]):
        pending = expected.copy()
        for line in run("dotnet", HOST, "--serve", plan, *mode, data=("\n".join(requests)+"\n").encode()).splitlines():
            row = json.loads(line)
            want = pending.pop(row["id"])
            if row != want:
                raise AssertionError((requests[int(row["id"])], want, row))
        if pending:
            raise AssertionError(("missing replies", len(pending)))
        print("PASS", plan.name, *mode, len(expected), "cases", flush=True)


def project(folder, name, code):
    file = folder / (name+".gv")
    file.write_text(code)
    Path(str(file)+".json").write_text(json.dumps(dict(schema="give.project.v3", source=file.name)))
    return file


def check(folder):
    parts = [HERE / name for name in ("Words.gv", "Endian.gv")]
    flags = HERE / "Flags.gv"
    plan = folder / "binary.json"
    plan.write_bytes(run(GIVE, "package", *parts, flags))
    compact = folder / "binary.gmb"
    restored = folder / "restored.json"
    run(GIVE, "model", "loops", plan, compact)
    run(GIVE, "model", "loops", compact, restored)
    if restored.read_bytes() != plan.read_bytes():
        raise AssertionError("compact model changed the package")
    run("dotnet", "build", "Experiments/RequestHost", "-c", "Release", "-v:q")
    rows = list(cases())
    serve(restored, rows)
    module = folder / "binary.module.json"
    module.write_bytes(run("dotnet", LIB, "pack", "Give.Binary",
                           *(project(folder, f.stem, f.read_text()) for f in parts)))
    pin = sha256(module.read_bytes()).hexdigest()
    # Bring each endian call across the same pinned boundary as the bit calls.
    wire_code = ["namespace Endian; import Give.Binary;"]
    for width in (16, 32, 64):
        scalar = "int" if width == 16 else "long"
        for order in ("LE", "BE"):
            suffix = f"{width}{order}"
            wire_code.extend([
                f"public {scalar} Get{suffix}(bytes data, int offset) {{ return Read{suffix}(data, offset); }}",
                f"public bytes Put{suffix}({scalar} n) {{ return Write{suffix}(n); }}",
            ])
    endian = project(folder, "EndianClient", "\n".join(wire_code))
    pinned = folder / "pinned.json"
    pinned.write_bytes(run("dotnet", LIB, "package", "--module", module, pin, flags, endian))
    serve(pinned, ((entry.replace("Give.Binary.Read", "Endian.Get").replace("Give.Binary.Write", "Endian.Put"),
                    args, value) for entry, args, value in rows))
    for i, body in enumerate(("WithBit32(n, 2, true)", "WithBit32(n, 2, 1)", "BitAt32(n, true).digit")):
        bad = project(folder, "Bad"+str(i), "namespace Test; import Give.Binary; public int main(int n){return "+body+";}")
        run("dotnet", LIB, "link", module, pin, bad, reject=b"MS5108")
    print("PASS typed Bit boundaries and byte-identical compact round trip", compact.stat().st_size, "bytes")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
