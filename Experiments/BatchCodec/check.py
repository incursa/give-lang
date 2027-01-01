# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the ordinary checked and prepared package against the CIL export."""
import base64
import json
import os
from pathlib import Path
import random
import struct
import subprocess
import tempfile
import contextlib

here = Path(__file__).resolve().parent
root = here.parents[1]
binary = root / "Experiments/TypesBcl/Binary"
compiler = root / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
host = root / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
files = [binary / (s+".gv") for s in ["BitOperations","Endian","TypedEndian","Reinterpret","VarInt"]]
rng = random.Random(2049)


def call(*args, stdin=None, ok=True):
    result = subprocess.run(args, input=stdin, capture_output=True, timeout=45)
    if (result.returncode == 0) != ok:
        raise AssertionError((args, result.stdout[:200], result.stderr[:500]))
    return result.stdout if ok else result.stdout + result.stderr


def build(name, source, entry="Batch.main", rejected=False, libs=files):
    src = Path(name + ".gv")
    src.write_text(source)
    model = call("dotnet", compiler, "package", "--entry", entry, src, *libs)
    Path(name + ".json").write_bytes(model)
    result = call("dotnet", compiler, "build-batch", name + ".json", name, ok=not rejected)
    if rejected:
        assert b"GV3010" in result and not Path(name).exists(), result
        return
    api = json.loads(Path(name,"api.json").read_text())
    if api["inputs"] == 1:
        assert api["partition"]["kind"] == "row-range" and api["independentPages"] == 0
        assert api["storage"]["record"] == "reuse-after-decode"
        assert api["storage"]["scratchBytesPerRange"] == api["maxEncodedRow"]
        assert api["storage"]["serialFusion"] == (name != "fallible")
        assert api["storage"]["seedUsesEncodedLength"] == (name not in ("weighted","fallible"))
    else:
        assert api["independentPages"] == api["inputs"]
    assert api["reduction"] == "ordered"


def execute(name, pages, cap, error=False):
    with tempfile.TemporaryDirectory(dir=".") as stage:
        d = Path(stage)
        inputs = [d/("page"+str(i)) for i in range(len(pages))]
        for p, data in zip(inputs,pages):
            p.write_bytes(data)
        output = call("dotnet", Path(name, "GiveBatch.dll"), str(cap), d, *inputs, ok=not error)
        if len(inputs) == 1:
            scalar = call("dotnet", Path(name,"GiveBatch.dll"), str(cap), "--checksum", *inputs, ok=not error)
            assert scalar == output, (name,cap,output,scalar)
        if error:
            assert not any((d/str(i)).exists() for i in range(len(pages)))
            return output.decode().strip(), []
        return output.decode().strip(), [(d/str(i)).read_bytes() for i in range(len(pages))]


def checked(name, entry, cases):
    stdin = b"".join(json.dumps(dict(id=str(i), entry=entry, policy="allow",
        args=[base64.b64encode(x).decode() for x in pages])).encode()+b"\n" for i,pages in enumerate(cases))
    def reference(*mode):
        lines = call("dotnet",host,"--serve",name+".json","--workers","1",*mode,stdin=stdin)
        replies = [json.loads(line) for line in lines.splitlines()]
        assert len(replies) == len(cases)
        return [r["failure"] or r["value"] for r in replies]
    expected = reference("--checked")
    assert reference() == expected
    for pages, result in zip(cases, expected):
        for limit in (1,0):
            actual, _ = execute(name,pages,limit,not result.isdecimal())
            assert actual == result, (name,actual,result)
    return expected


def row(width, order, size, value):
    return struct.pack(order+"BQB"+str(width)+"s",rng.randrange(256),value,size,rng.randbytes(width))


def single():
    src = (here/"Single.gv").read_text()
    alt = (here/"Messages.gv").read_text()
    build("single", src, "Single.main")
    build("messages", alt, "Messages.main")
    cases = [[b""], [bytes(41)], [b"X"]]
    for n in (0,1,7,15,16):
        cases.append([b"".join(struct.pack("<BQQQB15s",255,2**bits-1,128,2**64-1,n,
                    rng.randbytes(15)) for bits in range(0,65,8))])
    checked("single", "Single.main", cases)
    high = row(7, ">", 0, 2**64-1)
    bad = row(7, ">", 8, 3)
    good = row(7, ">", 7, 19)
    inputs = [[v] for v in (b"", b"!", high, good+high, good+bad)]
    original = checked("messages", "Messages.main", inputs)
    # Swapping declarations, updates and addition operands must not make
    # the partition proof depend on slot order or user function names.
    reverse = alt.replace("var size = 0;\n    var values = ulong[]();",
                          "var values = ulong[]();\n    var size = 0;")
    reverse = reverse.replace("size = size + ByteCount(recordBytes);\n        ", "")
    reverse = reverse.replace("Inspect(recordBytes));",
                              "Inspect(recordBytes));\n        size = ByteCount(recordBytes) + size;")
    build("reverse", reverse.replace("Inspect", "Project"), "Messages.main")
    assert checked("reverse", "Messages.main", inputs) == original
    weighted = alt.replace("Update(17UL, (ulong)size)", "17UL").replace(
        "Update(folded, (ulong)size)", "folded ^ (ulong)size")
    build("weighted", weighted, "Messages.main")
    assert checked("weighted", "Messages.main", inputs) != original
    # An unsafe eager fold would overflow on the first record and
    # hide the next invalid length. The original producer fails first.
    fallible = weighted.replace("(state >>> 1) ^ entry", "state + entry")
    build("fallible", fallible, "Messages.main")
    fault = bytes(1) + bytes([255])*8 + bytes(8)
    assert checked("fallible","Messages.main",[[fault],[fault+bad]]) == ["Overflow","Contract"]
    for cap in (1, 0):
        assert execute("fallible", [fault+good*8191+bad], cap, True)[0] == "Contract"
    # Refresh all 15 payload bytes before reading a short or empty row.
    # This also exercises the width pass over every varint boundary.
    rows = []
    for j in range(0,64,7):
        for n in (15, 0, 1):
            rows.append(struct.pack("<BQQQB15s", 0, 2**j-1, 2**j, 2**64-1, n, rng.randbytes(15)))
    checked("single","Single.main",[[b"".join(rows)]])
    # A failure in a later range must never win a race to publication.
    faults = alt.replace("counter.value ^", "(counter.value + 1UL) ^")
    build("conflict", faults, "Messages.main")
    assert checked("conflict", "Messages.main", [[high+bad], [bad+high]]) == ["Overflow","Contract"]
    # Put the earlier fault at the end of range 0, later fault at
    # the beginning of range 1. Check both orders against the oracle.
    for cap in (0,1,2,3,4):
        for first, second, outcome in ((high,bad,"Overflow"),(bad,high,"Contract")):
            rows = good*2047 + first + second + good*6143
            assert execute("conflict", [rows], cap, True)[0] == outcome
    # Same executable on both sides of the scheduling threshold and
    # uneven partitions, including a final row with a ten-byte word.
    for n in (7710, 7711, 7712, 7713, 31007, 65537):
        size = 10*n + 12
        h = 17 >> 1 ^ size
        for _ in range(n):
            h = h >> 1 ^ 19 ^ good[-1]
        h = h >> 1 ^ (2**64-1) ^ high[0]
        expected = str(h >> 1 ^ size)
        wire = (bytes([good[0],19,7])+good[10:])*n + bytes([high[0]])+bytes([255])*9+bytes([1,0])
        for cap in (0,1,3):
            actual, output = execute("messages", [good*n+high], cap)
            assert actual == expected and output == [wire]
            if n == 31007:
                assert execute("reverse", [good*n+high], cap) == (expected, output)
    for name, new in [
        ("dependent", src.replace("i * 41", "i * 41 + size")),
        ("index", src.replace("i * 41", "i * 40")),
        ("cross", src.replace("p + 17", "p + 37")),
        ("prefix", src.replace("var recordBytes", "if (i > 5) { break; }\n        var recordBytes")),
        ("ordered", src.replace("public ulong main", "public serial ulong main")),
        ("carry", src.replace("size + ByteCount", "size * 2 + ByteCount")),
        ("before", src.replace("return Mix(folded, (ulong)size);",
                               "return (18446744073709551615UL + (ulong)size) ^ folded;")),
        ("column", src.replace("Read(recordBytes)", "Read(recordBytes) ^ (ulong)size"))]:
        build(name, new, "Single.main", rejected=True)
    print("PASS single-input checked/prepared, edge sizes, uneven ranges, ordered errors and eight refusals")


def run():
    single()
    src = (here/"Batch.gv").read_text()
    alt = (here/"Packets.gv").read_text()
    build("codec",src)
    build("other",alt,"Packets.main")
    # The ordinary interpreter is the oracle for small pages, including
    # empty branches, a short final row and values requiring ten groups.
    cases = [[b""]*16, [bytes(41)]*16, [b"x"]+[b""]*15]
    for n in (0,1,7,15,16):
        def payload():
            return struct.pack("<BQQQB15s",255,2**64-1,128,0,n,rng.randbytes(15))
        cases.append([payload()*rng.randrange(1,4) for _ in range(16)])
    checked("codec","Batch.main",cases)
    large = 2**64-1
    packets = [[row(7,">",n,large),row(7,">",0,17)] for n in (0,1,7,8)]
    packets += [[rng.randbytes(1), b""], [b"", b""]]
    for bits in range(0,64,7):
        packets.append([row(7,">",0,2**bits - 1), row(7,">",2,2**bits)])
    checked("other","Packets.main",packets)
    # More than the scheduling threshold, deliberately unequal work and
    # reverse page order. Reference goes through the same scalar fold.
    left = row(7,">",7,19)*8100
    right = row(7,">",0,large)*39
    expected = 17 >> 1 ^ (8100*10 + 39*12)
    for _ in range(39):
        expected = (expected >> 1) ^ large ^ right[0]
    for _ in range(8100):
        expected = (expected >> 1) ^ 19 ^ left[16]
    for cap in (0,1,2,4):
        actual, wires = execute("other",[left,right],cap)
        assert actual == str(expected), (actual,expected)
        assert wires[0] == (bytes([left[0],19,7])+left[10:17])*8100
        assert wires[1] == (bytes([right[0]])+bytes([255])*9+bytes([1,0]))*39
    # Overflow from the second page can settle before a later length
    # failure on the first. The checked length still takes precedence.
    faults = alt.replace("counter.value ^ (ulong)sample","(counter.value + 1UL) ^ (ulong)sample")
    build("failure",faults,"Packets.main")
    bad = row(7,">",8,3)
    assert checked("failure","Packets.main",[[bad,right],[left[:17],right]]) == ["Contract","Overflow"]
    for cap in (0,1,2):
        assert execute("failure",[left+bad,right],cap,True)[0] == "Contract"
        assert execute("failure",[left,right],cap,True)[0] == "Overflow"
    assert "bound" in execute("codec",[bytes(21846*41)]+[b""]*15,0,True)[0]
    # The backend must reject unproved shapes before creating any output.
    for name, new in [
        ("serial",src.replace("public ulong main","public serial ulong main")),
        ("shifted",src.replace("p + 17","p + 37")),
        ("wrong",src.replace("ByteCount(r0) / 41","ByteCount(r1) / 41")),
        ("shared",src.replace("var w1 = Encode(r1)","var w1 = Encode(r0)"))]:
        build(name,new,rejected=True)
    custom = Path("VarInt.gv")
    custom.write_text(files[-1].read_text().replace("octet != 0","octet != 1"))
    build("mutant",src,rejected=True,libs=files[:-1]+[custom])
    print(call("dotnet", "fsi", "--nologo", "--quiet", "--exec",
               here.parent / "Library/KernelFlags.fsx", "batch").decode().strip())
    print("PASS checked/prepared and CIL, two layouts, reverse order, failures, bounds and five refusals")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-batch-check-") as work:
        with contextlib.chdir(work):
            run()
