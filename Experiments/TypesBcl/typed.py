# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check typed words, canonical formatting and two separately pinned libraries."""

from hashlib import sha256
import json
from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory

from Binary.check import LIB, ROOT, project, run, serve

HERE = Path(__file__).resolve().parent
BINARY = [HERE / "Binary" / name for name in ("Endian.gv", "Reinterpret.gv", "TypedEndian.gv")]
PARSING = [HERE / "Parsing" / name for name in ("Integers.gv", "Scalars.gv", "Format.gv")]
STORAGE = HERE / "Binary/Storage.gv"
MODEL = ROOT / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"


def samples(width):
    count = width // 8
    maximum = (1 << width) - 1
    rng = Random(20261216 + width)
    patterns = {0, maximum, *(rng.getrandbits(width) for _ in range(128))}
    for i in range(width):
        patterns.update((1 << i, maximum ^ (1 << i)))
    if width == 8:
        patterns.update(range(256))
    for n in sorted(patterns):
        yield n.to_bytes(count, "big")


def library_cases():
    for width in (8, 16, 32, 64):
        for signed in (False, True):
            type_name = ("Int" if signed else "UInt") + str(width)
            other = ("UInt" if signed else "Int") + str(width)
            orders = ("",) if width == 8 else ("BE", "LE")
            for raw in samples(width):
                value = int.from_bytes(raw, "big", signed=signed)
                bits = int.from_bytes(raw, "big", signed=not signed)
                yield "Give.Binary.Reinterpret" + other, [value], bits
                yield "Incursa.Parsing.Format" + type_name, [value], str(value)
                for order in orders:
                    data = raw[::-1] if order == "LE" else raw
                    yield "Give.Binary.Write" + type_name + order, [value], data
                    yield "Give.Binary.Read" + type_name + order, [b"!?" + data + b":", 2], value
            for order in orders:
                name = "Give.Binary.Read" + type_name + order
                for offset in (-(1 << 31), -1, 1, (1 << 31)-1):
                    yield name, [bytes(width//8), offset], None
                yield name, [bytes(width//8-1), 0], None
    for b in (False, True):
        yield "Incursa.Parsing.FormatBool", [b], str(b).lower()
        yield "Incursa.Parsing.FormatBit", [int(b)], str(int(b))
    for scalar in (0, 10, 0x7f, 0x301, 0xd7ff, 0xe000, 0x1f3b8, 0x10ffff):
        yield "Incursa.Parsing.FormatChar", [chr(scalar)], chr(scalar)
    for data in (b"", b"\0\1\xaa\xff", bytes(range(256))):
        yield "Incursa.Parsing.FormatHex", [data], data.hex()


def round_trips(folder):
    # Call the actual formatter and strict parser together. A default value
    # from a failed parse must never compare equal to the input zero.
    source = ["namespace RoundTrip; import Incursa.Parsing;"]
    rows = []
    for width, names in [(8, ("sbyte", "byte")), (16, ("short", "ushort")),
                         (32, ("int", "uint")), (64, ("long", "ulong"))]:
        for signed, typename in zip((True, False), names):
            suffix = ("Int" if signed else "UInt") + str(width)
            source.append(f"public bool Check{suffix}({typename} n) {{"
                          f"var parsed=TryParse{suffix}Strict(Format{suffix}(n));"
                          "return parsed.ok && parsed.value == n;}")
            for raw in samples(width):
                rows.append(("RoundTrip.Check" + suffix, [int.from_bytes(raw, "big", signed=signed)], True))
    client = project(folder, "RoundTrip", "\n".join(source))
    exports = [arg for entry in sorted({row[0] for row in rows}) for arg in ("--entry", entry)]
    data = run("dotnet", LIB, "package", *exports, *PARSING, client)
    serve(restored(folder, "strict", data, "characters"), rows)


def storage_cases():
    for raw in samples(64):
        unsigned = int.from_bytes(raw, "big")
        signed = int.from_bytes(raw, "big", signed=True)
        fields = dict(signed=str(signed), bits=str(unsigned), decimal=str(unsigned), hex=raw.hex())
        yield "Storage.Read", [b"!" + raw, 1], dict(type="Key", fields=fields)
        yield "Storage.Store", [str(unsigned)], raw
    for bad in ("", "01", "+1", "-1", "-0", " 1", "1 ", "3\0", "７", str(1 << 64)):
        yield "Storage.Store", [bad], b""
    yield "Storage.Read", [bytes(7), 0], None


def restored(folder, name, data, profile):
    paths = [folder / (name + ext) for ext in (".json", ".gasm", ".gmb", ".restored.json")]
    paths[0].write_bytes(data)
    for source, target in zip(paths, paths[1:]):
        run("dotnet", MODEL, profile, source, target)
    if paths[-1].read_bytes() != data:
        raise AssertionError("Typed word model changed on round trip")
    print("PASS", name, "JSON / text / compact", *(p.stat().st_size for p in paths[:3]))
    return paths[-1]


def pin(folder, name, sources):
    mod = folder / (name + ".module")
    parts = [project(folder, p.stem, p.read_text()) for p in sources]
    mod.write_bytes(run("dotnet", LIB, "pack", name, *parts))
    return ["--module", mod, sha256(mod.read_bytes()).hexdigest()]


def clients(folder, binary, parsing):
    def link(name, module, decl):
        unit = module[1].stem
        src = project(folder, name, f"namespace Client; import {unit}; public {decl}")
        plan = folder / (name + ".json")
        plan.write_bytes(run("dotnet", LIB, "link", *module[1:], src))
        return plan

    raw = link("ReadOpposite", binary,
               "ulong main(long value) { return ReadUInt64BE(WriteUInt64LE(ReinterpretUInt64(value)), 0); }")
    cast = link("Checked", binary, "ulong main(long value) { return (ulong)value; }")
    fmt = link("Decimal", parsing, "string main(ulong value) { return FormatUInt64(value); }")
    print(run("node", HERE / "typed.cjs", raw, cast, fmt).decode(), end="")


def check(folder):
    rows = list(library_cases())
    routes = sorted({name for name, _, _ in rows})
    expose = [arg for route in routes for arg in ("--entry", route)]
    library = run("dotnet", LIB, "package", *expose, *BINARY, *PARSING)
    serve(restored(folder, "words", library, "primitives"), rows)
    round_trips(folder)

    binary = pin(folder, "Give.Binary", BINARY)
    parsing = pin(folder, "Incursa.Parsing", PARSING)
    modules = binary + parsing
    expose = ["--entry", "Storage.Store", "--record-entry", "Storage.Read"]
    source = run("dotnet", LIB, "package", *expose, *BINARY, *PARSING, STORAGE)
    linked = run("dotnet", LIB, "package", *expose, *modules, STORAGE)
    if source != linked or json.loads(linked)["exports"] != ["Storage.Read", "Storage.Store"]:
        raise AssertionError("Pinned dependency changed a body or exposed a helper")
    serve(restored(folder, "storage", linked, "characters"), storage_cases())
    clients(folder, binary, parsing)
    for i in (2, 5):
        stale = modules.copy()
        stale[i] = "0" * 64
        run("dotnet", LIB, "package", *expose, *stale, STORAGE, reject=b"pin")
    print("PASS same package from source and two pinned modules, both stale pins rejected")


if __name__ == "__main__":
    for project_name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / project_name, "-c", "Release", "-v:q", "-m:2")
    with TemporaryDirectory(dir=HERE, prefix="word-controls-") as directory:
        check(Path(directory))
