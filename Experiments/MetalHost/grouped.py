# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""End-to-end Give grouped reductions. Run after a Release MetalHost build.

Pass --cpu-only to check the portable path on a machine without Metal.
No timing, installation, persistent data or private dispatch flags.
"""

import base64
import ctypes
import hashlib
import os
from pathlib import Path
import random
import shutil
import struct
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
APP = HERE / "bin/Release/net10.0/MetalHost.dll"
ORDERS = HERE.parents[1] / "examples/collections/orders"
PACKED = HERE.parent / "ArrayFusionChecks"
GPU = "--cpu-only" not in sys.argv
CHECKS = 0


def check(ok, why):
    global CHECKS
    if not ok:
        raise AssertionError(why)
    CHECKS += 1


def call(*args, fail=None, tool=APP, env=None, cwd=None):
    p = subprocess.run(["dotnet", tool, *args], capture_output=True, timeout=90, cwd=cwd, env=env)
    message = p.stderr.decode()
    check(p.returncode == int(fail is not None), (args, message[:500]))
    if fail is not None:
        check(not p.stdout and fail in message, (args, fail, message[:500]))
    return p


def csv(header, rows):
    return (header + "\n" + "".join(",".join(map(str, row)) + "\n" for row in rows)).encode()


def expected(rows):
    groups = [[0, 0, 0, 0] for _ in range(1024)]
    for key, units, price in rows:
        group = groups[key % 1024]
        units %= 32
        cost = units * (price % 256)
        group[0] += 1
        group[1] += units
        group[2] += cost
        group[3] = max(group[3], cost)
    return groups


def compare(folder):
    header = "store,units,price"
    output = "orders,items,revenue,peak"
    source = ORDERS / "Orders.gv"
    client = ORDERS / "Counter.gv"
    data = folder / "sample.csv"
    raw = folder / "raw"
    entry = ["--rows", "Orders.Group", source]
    via_source = ["--rows", "Counter.Stores", "--source", source, client]
    seal = folder / "Orders.json"
    module = call("pack", "Orders", source, tool=APP.parent / "Monad.Library.dll").stdout
    seal.write_bytes(module)
    sha = hashlib.sha256(module).hexdigest()
    pinned = ["--rows", "Counter.Stores", "--module", seal, sha, client]
    explain = call("explain", *pinned).stdout.decode()
    check(explain.count(" = Mul ") == 1 and "max=2072161365" in explain, explain)
    check(call("explain", *via_source).stdout.decode() == explain, "source and pin")
    shader = call("msl", *pinned).stdout
    check(shader.count(b"atomic_fetch_max_explicit") == 1 and b"give_encode" not in shader, "typed shader")
    call("cpu", *pinned[:4], "0" * 64, client, data, fail="pin")
    fixed = [(1, 2, 5), (1, 3, 6), (2, 1, 7)]
    randomizer = random.Random(20925)
    varied = [tuple(randomizer.randrange(-(2**31), 2**31) for _ in range(3)) for _ in range(6991)]
    varied.extend([(-2**31, 2**31-1, -1), (-1, -1, -1), (2**31-1, 1, 2**31-1)])
    for rows in [[], fixed, varied[:33], varied, [(-1, -1, -1)] * 262133]:
        data.write_bytes(csv(header, rows).replace(b"\n", b"\r\n"))
        groups = expected(rows)
        result = csv(output, groups)
        modes = ["cpu"]
        if len(rows) <= 33:
            modes += ["checked", "prepared"]
        if GPU:
            modes += ["gpu", "compare"]
        for mode in modes:
            selection = entry if mode == "checked" else via_source if mode == "prepared" else pinned
            p = call(mode, *selection, data)
            check(p.stdout == result, (mode, len(rows)))
            if mode == "compare":
                check(b"path=compare" in p.stderr, "expected an actual comparison")
        if rows is varied:
            env = dict(os.environ, DOTNET_EnableHWIntrinsic="0")
            p = call("cpu", *entry, data, env=env)
            check(p.stdout == result and b"vectorBlocks=0" in p.stderr, "no hardware intrinsics")
        raw.write_bytes(b"".join(struct.pack(">HBB", k % 65536, u % 256, v % 256) for k, u, v in rows))
        encoded = b"".join(struct.pack("<4i", *r) for r in groups)
        for mode in (["compare", "gpu"] if GPU else ["cpu"]):
            p = call(mode, "--bytes", PACKED / "Orders.gv", raw)
            check(p.stdout == b"0," + base64.b64encode(encoded) + b"\n", "byte output vs typed rows")
    with data.open("ab") as sink:
        sink.write(b"1,2,3\n")
    call("cpu", *entry, data, fail="262133")
    raw.write_bytes(b"partial")
    check(call("compare" if GPU else "cpu", "--bytes", PACKED / "Orders.gv", raw).stdout == b"4,\n", "shape")

    telemetry = randomizer.randbytes(3 * 4097)
    totals, peaks = [0] * 37, [0] * 37
    for a, b, value in struct.iter_unpack("BBB", telemetry):
        k = (a + b) % 37
        totals[k] += value
        peaks[k] = max(value, peaks[k])
    raw.write_bytes(telemetry)
    normal = b"".join(bytes((peak, total % 251)) for peak, total in zip(peaks, totals))
    p = call("compare" if GPU else "cpu", "--bytes", PACKED / "Telemetry.gv", raw)
    check(p.stdout == b"0," + base64.b64encode(normal) + b"\n", "arithmetic encoding")

    for content, reason in [(b"", "header"), (b"Store,units,price\n", "header"),
                            (b"store,units,price\n1,2\n", "integer cells"),
                            (b"store,units,price\n1,-,1\n", "units"),
                            (b"store,units,price\n1,0,2147483648", "price"),
                            (b"store,units,price\n\xff", "ASCII"),
                            (b"store,units,price\n1,0,\0", "ASCII"),
                            (b"x"*2049, "2048")]:
        data.write_bytes(content)
        call("auto", *entry, data, fail=reason)

    data.write_bytes(csv(header, fixed))
    changed = folder / "Orders.gv"
    changed.write_text(source.read_text().replace("prior.revenue + cost", "prior.items + cost"))
    unsafe = ["--rows", "Orders.Group", changed]
    check(b"dependent update" in call("explain", *unsafe).stdout, "cross-field dependency")
    p = call("auto", *unsafe, data)
    check(p.stdout.splitlines()[2] == b"2,5,20,18" and b"path=prepared" in p.stderr, "prepared path")
    call("compare", *unsafe, data, fail="dependent")
    call("gpu", *unsafe, data, fail="dependent")
    call("msl", *unsafe, fail="dependent")
    changed.write_text(source.read_text().replace("namespace Orders;", "namespace Orders;\nread int Price(int n);"))
    call("auto", *unsafe, data, fail="GV4011")
    dormant = folder / "Dormant.gv"
    dormant.write_text("namespace Dormant; read int Price(int n); public int Identity(int n) { return n; }")
    call("auto", "--rows", "Orders.Group", "--source", dormant, source, data, fail="dormant")
    changed.write_text(source.read_text())
    Path(str(changed) + ".json").write_text('{"schema":"give.project.v3","source":"Elsewhere.gv"}')
    call("cpu", *unsafe, data, fail="source")

    # Leave the real bridge in the working directory. The copied tool
    # must only look beside its own assembly.
    isolated = folder / "isolated"
    isolated.mkdir()
    for part in APP.parent.iterdir():
        if part.suffix in (".dll", ".json"):
            shutil.copyfile(part, isolated / part.name)
    bare = isolated / APP.name
    p = call("auto", *pinned, data, tool=bare, cwd=APP.parent)
    check(p.stdout == csv(output, expected(fixed)) and b"path=cpu-fallback" in p.stderr, "missing bridge")
    for mode in ["gpu", "compare"]:
        call(mode, *pinned, data, fail="Metal", tool=bare, cwd=APP.parent)

    if GPU:
        check_completion(shader)
        p = call("auto", *pinned, data)
        check(p.stdout == csv(output, expected(fixed)) and b"path=device" in p.stderr, "auto on Apple GPU")


def check_completion(shader):
    # Perturb only the test copy of the emitted kernel. Leave production
    # inputs, signatures, offsets and buffer extents unchanged throughout.
    bridge = ctypes.CDLL(str(APP.parent / "libGiveMetal.dylib"))
    dispatch = bridge.give_grouped
    u = ctypes.c_uint32
    dispatch.argtypes = [ctypes.c_char_p, ctypes.c_void_p, u, u, u, ctypes.POINTER(u), u, ctypes.c_void_p, u]
    dispatch.restype = ctypes.c_int
    data = (u * 3)(1, 2, 5)
    for old, new in [(b"status + 2, 1u", b"status + 2, 0u"),
                     (b"status, done,", b"status, done + 1u,"),
                     (b"status + 2, 1u", b"status + 1, 1u")]:
        check(shader.count(old) == 1, old)
        out = (u * 4096)(*([12] * 4096))
        status = dispatch(shader.replace(old, new), data, 12, 1, 1024, out, len(out), None, 0)
        check(status == 2 and all(v == 12 for v in out), "invalid completion leaked output")


def signed_rows(folder):
    """Positive and negative partial sums must fit independently."""
    path = folder / "signed.csv"
    header = "store,receipt,quantity,cents"
    out = "lines,units,amount,largest"
    sales = ORDERS / "Sales.gv"
    command = ["--rows", "Sales.Close", sales]
    modes = ["checked", "prepared", "cpu", "auto"]
    gpu_modes = ["compare", "gpu"] if GPU else []
    lo, hi = -2147483648, 2147483647
    # Both extreme debits are fine in different stores. A total across
    # the stores may be outside the signed 32-bit interval.
    for rows in [[(0, 1, lo, 1), (2, 2, lo, 1)], [(1, 3, 1, lo)], [(3, 4, -17, -12)]]:
        path.write_bytes(csv(header, rows))
        groups = [[0, 0, 0, 0] for _ in range(16)]
        for k, _, q, cents in rows:
            cost = q * cents
            groups[k] = [1, q, cost, max(0, cost)]
        for mode in modes + gpu_modes:
            p = call(mode, *command, path)
            check(p.stdout == csv(out, groups), ("signed endpoint", mode, rows))
            if mode == "cpu":
                check(b"path=grouped" in p.stderr, p.stderr)

    for edge, adjustment in [(hi, -1), (lo, 1)]:
        # Moving the last receipt by one place changes the checked outcome.
        for ordered in (True, False):
            quantities = [edge, adjustment, -adjustment] if ordered else [edge, -adjustment, adjustment]
            path.write_bytes(csv(header, [(0, i, q, 1) for i, q in enumerate(quantities)]))
            for mode in modes:
                if ordered:
                    p = call(mode, *command, path)
                    check(p.stdout.splitlines()[1] == f"3,{edge},{edge},{max(1, edge)}".encode(), p.stdout)
                    if mode in ("cpu", "auto"):
                        check(b"path=prepared" in p.stderr, "canceling signed sums must stay ordered")
                else:
                    call(mode, *command, path, fail="Overflow")
            for mode in ("gpu", "compare"):
                call(mode, *command, path, fail="refused")
    for row in [(0, 0, lo, -1), (0, 0, -1, lo)]:
        path.write_bytes(csv(header, [row]))
        for mode in modes:
            call(mode, *command, path, fail="Overflow")
        for mode in ("gpu", "compare"):
            call(mode, *command, path, fail="refused")

    # A non-multiple of the SIMD width, both key patterns and signed
    # integer division/remainder. Python // and % differ for negative x.
    minimum = folder / "Lows.gv"
    minimum.write_text(sales.read_text().replace("cost > day.largest", "cost < day.largest")
                       .replace("line.quantity * line.cents;", "(line.quantity * line.cents) / 3 + line.quantity % 5;"))
    app = ["--rows", "Sales.Close", minimum]
    rng = random.Random(1043)
    for clustered in (True, False):
        data = [((i // 61 if clustered else i) % 16, i, rng.randrange(-20, 21), rng.randrange(-477, 495))
                for i in range(4097)]
        path.write_bytes(csv(header, data))
        def divide(x, y):
            return (-1 if x < 0 else 1) * (abs(x) // y)
        table = [[0, 0, 0, 0] for _ in range(16)]
        for k, _, q, cents in data:
            value = divide(q * cents, 3) + (q - 5 * divide(q, 5))
            dest = table[k]
            dest[0] += 1
            dest[1] += q
            dest[2] += value
            dest[3] = min(dest[3], value)
        for mode in modes + gpu_modes:
            p = call(mode, *app, path)
            check(p.stdout == csv(out, table), ("signed min/div/mod", mode, clustered, p.stderr))
            if mode == "cpu":
                check(b"path=grouped" in p.stderr and b"quantity=-20..20" in p.stderr, p.stderr)


def dynamic(folder):
    rows = folder / "receipts.csv"
    app = ["--rows", "Sales.Close", ORDERS / "Sales.gv"]
    info = call("explain", *app).stdout
    check(b"row count, store, quantity, cents" in info and b"receipt" not in info, "conditional proof")
    template = (ORDERS / "receipts.csv").read_bytes()
    for extra, eligible, first in [(b"", True, b"2,5,9560,6570"), (b"1,3704,-2,1495\n", True, b"3,3,6570,6570"),
                                    (b"15,-9,1,2147483647\n", False, b"2,5,9560,6570"), (b"", True, b"2,5,9560,6570")]:
        rows.write_bytes(template + extra)
        reference = call("checked", *app, rows).stdout
        check(reference.splitlines()[2] == first, "receipt total")
        for mode in (["prepared", "cpu", "auto"] + (["gpu", "compare"] if GPU and eligible else [])):
            p = call(mode, *app, rows)
            check(p.stdout == reference, f"receipt mismatch on {mode}")
            if mode == "auto":
                check((b"path=prepared" not in p.stderr) == eligible, "safe fallback")
        if not eligible:
            call("gpu", *app, rows, fail="refused")
            call("compare", *app, rows, fail="refused")
    # Only a single receipt fits in each destination. The combined total
    # across those destinations legitimately exceeds the signed cell limit.
    rows.write_bytes(csv("store,receipt,quantity,cents", [(1, -5, 1, 2147483647), (2, -6, 1, 2147483647)]))
    reference = call("checked", *app, rows).stdout
    check(reference.splitlines()[2:4] == [b"1,1,2147483647,2147483647"] * 2, "wide overall sales")
    for mode in ["cpu", "auto"] + (["gpu", "compare"] if GPU else []):
        p = call(mode, *app, rows)
        check(p.stdout == reference and b"maxRowsPerKey=1" in p.stderr, "missing count proof " + mode)
    rows.write_bytes(csv("store,receipt,quantity,cents", [(1, -5, 1, 2147483647), (1, -6, 1, 2147483647)]))
    for mode in ("checked", "prepared", "cpu", "auto"):
        call(mode, *app, rows, fail="Overflow")
    for mode in ("gpu", "compare"):
        call(mode, *app, rows, fail="refused")
    for tail, reason in [(b"1,-1,2147483647,2", "Overflow"),
                         (b"1,7,2147483647,2\n16,1,1,1", "Bounds"),
                         (b"16,1,1,1\n1,7,2147483647,2", "Bounds")]:
        rows.write_bytes(template + tail)
        for mode in ("checked", "prepared", "auto"):
            call(mode, *app, rows, fail=reason)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-grouped-") as base:
        scratch = Path(base)
        compare(scratch)
        dynamic(scratch)
        signed_rows(scratch)
    print(f"PASS {CHECKS} grouped command checks (Metal={GPU})")
