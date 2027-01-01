# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare ordinary wrapping functions with Python integers and optionally a Metal device."""
import argparse
from hashlib import sha256
from itertools import product
import json
from operator import add, mul, sub
from pathlib import Path
from random import Random
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
TOOL = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll"
METAL = ROOT / "Experiments/MetalHost/bin/Release/net10.0/MetalHost.dll"


def run(program, *args, data=b"", refuse=False):
    reply = subprocess.run(["dotnet", program, *args], input=data, cwd=ROOT,
                           capture_output=True, timeout=120)
    if refuse:
        if reply.returncode != 1 or reply.stdout or b"MS5299" not in reply.stderr:
            raise AssertionError(("stale module", reply.returncode, reply.stderr[:300]))
    elif reply.returncode:
        raise RuntimeError((args, reply.returncode, reply.stderr[:500]))
    return reply.stdout


def edges(width):
    top = 1 << width
    return sorted({0, 1, 2, 3, 7, top - 2, top - 1} |
                  {value + delta for value in (top >> 1, 1 << (width // 2)) for delta in (-1, 0, 1)})


def pulse(start, current, period):
    elapsed = (current - start) % (1 << 64)
    if elapsed and not period:
        return "2,0"
    ticks = elapsed + (-elapsed % period) if elapsed else 0
    return f"0,{(start + ticks) % (1 << 64)}"


def cases():
    rng = Random(3281)
    for width, word in ((8, "byte"), (16, "ushort"), (32, "uint"), (64, "ulong")):
        pairs = list(product(range(256), repeat=2)) if width == 8 else (
            list(product(edges(width), repeat=2)) +
            [(rng.getrandbits(width), rng.getrandbits(width)) for _ in range(4096)])
        for fn, op, apply in (("Add", "Add", add), ("Subtract", "Sub", sub), ("Multiply", "Mul", mul)):
            name = f"{fn}{width}"
            source = (f"namespace {name};\nimport Give.Binary;\n"
                      f"record Inputs {{ {word} a; {word} b; }}\n"
                      f"public {word} main(Inputs r) {{ return Wrapping{name}(r.a, r.b); }}\n")
            rows = [(f"{a},{b}", f"0,{apply(a, b) % (1 << width)}") for a, b in pairs]
            yield name, source, [(op, width)], rows
    timers = list(product(edges(64), repeat=3)) + [tuple(rng.getrandbits(64) for _ in range(3))
                                                   for _ in range(4096)]
    yield ("Pulse", (HERE / "Pulse.gv").read_text(), [("Sub", 64), ("Mul", 64), ("Add", 64)],
           [(f"{s},{c},{p}", pulse(s, c, p)) for s, c, p in timers])


def verify(name, program, args, rows):
    data = "".join(row + "\n" for row, _ in rows).encode()
    actual = run(program, *args, data=data).decode().splitlines()
    if len(actual) != len(rows):
        raise AssertionError((name, program, len(actual), len(rows)))
    for (row, expected), found in zip(rows, actual):
        if found != expected:
            raise AssertionError((name, program, row, expected, found))


def check(root, metal):
    source = HERE / "Wrapping.gv"
    module = root / "words.json"
    module.write_bytes(run(TOOL, "pack", "Give.Binary", source))
    pin = sha256(module.read_bytes()).hexdigest()
    local = source.read_text().split(";", 1)[1].replace("public ", "private ")
    total = 0
    for name, client, sites, rows in cases():
        caller = root / (name + ".gv")
        caller.write_text(client)
        caller.with_suffix(".gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": caller.name}))
        plan = root / (name + ".json")
        plan.write_bytes(run(TOOL, "link", module, pin, caller))
        if name == "Pulse":
            run(TOOL, "link", module, "0" * 64, caller, refuse=True)
        report = json.loads(run(TOOL, "explain-plan", plan))
        matches = report["numeric"]["wrappingWords"]
        if [(m["operation"], m["width"]) for m in matches] != sites:
            raise AssertionError((name, matches))
        # The device command binds one source. Require byte identity before comparing.
        caller.write_text(client.replace("import Give.Binary;", local))
        if run(TOOL, "project-plan", caller) != plan.read_bytes():
            raise AssertionError((name, "private and linked plans differ"))
        verify(name, HOST, [plan], rows)
        if metal:
            verify(name, METAL, ["compare", caller], rows)
        total += len(rows)
    print("PASS wrapping arithmetic", total, "cases on checked reader" + (" and Metal compare" if metal else ""))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--metal", action="store_true", help="also require the optional Metal device host")
    options = parser.parse_args()
    with TemporaryDirectory(prefix="give-words-") as temp:
        check(Path(temp), options.metal)
