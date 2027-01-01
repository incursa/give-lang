# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify real Metal loop splits. Add --bench for warm, interleaved timings."""
import base64
import json
import os
import random
import statistics
import subprocess
import sys
import tempfile
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent
PROGRAMS = HERE.parent / "ArrayFusionChecks"
TOOL = HERE / "bin/Release/net10.0/MetalHost.dll"
LIMIT = 262133
MIB = 1 << 20


def command(scratch, mode, source, data=None, refuse=False):
    args = ["dotnet", TOOL, mode, "--bytes", source]
    if data is not None:
        raw = scratch / "input.bin"
        raw.write_bytes(data)
        args.append(raw)
    p = subprocess.run(args, capture_output=True, text=True, timeout=60,
                       env=dict(os.environ, DOTNET_PROCESSOR_COUNT="4", DOTNET_TieredCompilation="0"))
    if refuse:
        if p.returncode != 1 or p.stdout or not p.stderr.strip() or "Metal device=" in p.stderr:
            raise RuntimeError(f"Expected refusal before dispatch: {source} {p.stderr[:400]}")
    elif p.returncode or (mode in ("compare", "bench") and "Metal device=" not in p.stderr):
        raise RuntimeError(f"{args}: {p.returncode} {p.stderr[:800]}")
    return p


def contrast(data):
    if not data:
        return b""
    ordered = sorted(data)
    k = len(data) // 100
    lo, hi = ordered[k], ordered[-1-k]
    if lo == hi:
        return data
    return data.translate(bytes(max(0, min(255, (x-lo)*255//(hi-lo))) for x in range(256)))


def suppress(data):
    counts = Counter(data)
    return data.translate(bytes(x if counts[x] >= 3 else 0 for x in range(256)))


def price(data):
    return sum(x*3+25 for x in data if x >= 12)


def check(folder):
    comparisons = 0

    def compare(source, data, expected, status=0):
        nonlocal comparisons
        if isinstance(source, str):
            source = PROGRAMS / (source + ".gv")
        p = command(folder, "compare", source, data)
        value = base64.b64encode(expected).decode() if isinstance(expected, bytes) else str(expected)
        if p.stdout != f"{status},{value}\n" or "CIL and Metal matched" not in p.stderr:
            raise RuntimeError(f"{source.name}, {len(data)} bytes: expected {status},{value[:50]}, got {p.stdout[:60]}")
        comparisons += 1

    def variant(name, base, old, new):
        code = (PROGRAMS / (base + ".gv")).read_text()
        if code.count(old) != 1:
            raise RuntimeError(f"Missing unique substitution for {old}")
        target = folder / (name + ".gv")
        target.write_text(code.replace(old, new))
        return target

    rng = random.Random(1969)
    sums = {"Direct": lambda data: 7 + price(data), "Tickets": price,
            "Signal": lambda data: 7 + sum(x & 63 for x in data if x != 255 and (x & 63) > 20),
            "Exposure": lambda data: sum((x & 63)**2 for x in data if x != 255),
            "Scale": lambda data: 2 * sum(data), "Lines": lambda data: data.count(10)}
    for data in (b"", b"\x00", bytes(range(256)), rng.randbytes(257), rng.randbytes(65537)):
        for name, oracle in sums.items():
            compare(name, data, oracle(data))
        compare("Contrast", data, contrast(data))
        compare("Rare", data, suppress(data))
    for data in (bytes([190])*MIB, rng.randbytes(MIB), bytes([0, 1, 2])+bytes([255])*(MIB-3)):
        compare("Contrast", data, contrast(data))
        compare("Rare", data, suppress(data))
        compare("Direct", data, 7 + price(data))
    for n in (LIMIT, LIMIT+1):
        # The first filter fills a real column. The second drops every item.
        compare("Signal", bytes(n), 7 if n == LIMIT else 0, 0 if n == LIMIT else 5)
        compare("Scale", bytes([1])*n, n*2 if n == LIMIT else 0, 0 if n == LIMIT else 5)
    compare("Signal", bytes([255])*MIB, 7)
    compare("Tickets", bytes(MIB), 0)
    fault = variant("BadPixels", "Rare", "if (bins[value] < 3) { 0 } else { value }",
                    "if (value == 2) { 300 } else { bins[value] / value }")
    compare(fault, b"\x01"*3, b"\x03"*3)
    for prefix in (b"", (bytes(range(64, 256))*342)[:65537]):
        for first, second, status in ((2, 0, 1), (0, 2, 2)):
            compare(fault, prefix+bytes([first])+b"\x05"*1000+bytes([second]), b"", status)
    inline = variant("Inline", "Direct", "Price(age)", "(age * 3 + 25)")
    if command(folder, "msl", inline).stdout != command(folder, "msl", PROGRAMS/"Direct.gv").stdout:
        raise RuntimeError("Inlining a pure helper changed the emitted kernel")
    unfiltered = variant("Every", "Direct", "if (age < 12) { continue; }", "")
    branch = variant("Branch", "Direct", "if (age < 12) { continue; }\n        total = total + Price(age);",
                     "if (age >= 12) { total = total + Price(age); }")
    data = rng.randbytes(MIB)
    compare(unfiltered, data, 7+3*sum(data)+25*len(data))
    compare(branch, data, 7+price(data))
    ordered = variant("Ordered", "Scale", "public int main", "public serial int main")
    for source in (ordered, variant("Unsafe", "Scale", "* 2", "* 1000000"),
                   variant("Carry", "Direct", "total + Price(age)", "total + total"),
                   variant("TooLarge", "Direct", "age * 3", "age * 1000"),
                   variant("Offset", "Direct", "ages[i]", "ages[i + 1]"),
                   variant("WrongBin", "Rare", "bins[level] + 1", "bins[0] + 1")):
        command(folder, "gpu", source, b"\x04", refuse=True)
    fallback = command(folder, "auto", ordered, b"\x04")
    if fallback.stdout != "0,8\n" or "Using CPU." not in fallback.stderr:
        raise RuntimeError("Ordered execution lost CPU fallback")
    command(folder, "gpu", inline, bytes(MIB+1), refuse=True)
    print(f"{comparisons} CIL/Metal/reference matches, identical inline kernel, 7 refusals, serial CPU fallback")


def bench(folder):
    cycle = bytes(range(256))*4096
    gradient = bytes(range(80,144))*16384
    cases = [("Direct", "small", cycle[:16384]), ("Direct", "full", cycle),
             ("Signal", "two filters", cycle[:256000]), ("Contrast", "small", gradient[:16384]),
             ("Contrast", "medium", gradient[:262144]), ("Contrast", "full", gradient),
             ("Contrast", "noise", random.Random(1969).randbytes(MIB)), ("Rare", "full", cycle)]
    observations = []
    for i in range(5):
        for name, label, data in cases[i:]+cases[:i]:
            p = command(folder, "bench", PROGRAMS / (name + ".gv"), data)
            observations.append(dict(json.loads(p.stdout), program=name, label=label, trial=i+1, device=p.stderr.strip()))
    for name, label, data in cases:
        rows = [r["microseconds"] for r in observations if (r["program"],r["label"]) == (name,label)]
        medians = {k: round(statistics.median(statistics.median(row[k]) for row in rows), 2) for k in rows[0]}
        print(name, label, len(data), medians, file=sys.stderr)
    print(json.dumps(observations))


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-metal-loops-") as root:
        if sys.argv[1:] == ["--bench"]:
            bench(Path(root))
        elif len(sys.argv) == 1:
            check(Path(root))
        else:
            sys.exit("usage: loops.py [--bench]")
