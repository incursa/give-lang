# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise repeated typed reductions from a Release build of MetalHost.

--cpu-only uses a copy without the bridge. --large adds three streams of
32,768 holdings. Results are checked independently of placement and timing.
"""
import argparse
from collections import Counter
from pathlib import Path
import random
import re
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
APP = HERE / "bin/Release/net10.0/MetalHost.dll"
SOURCE = HERE.parents[1] / "examples/collections/orders/Equipment.gv"
HEADER = b"@batch,holdings,units,value,largest\n"
checks = 0


def require(ok, context):
    global checks
    if not ok:
        raise AssertionError(context)
    checks += 1


def batch(base, name, rows):
    values = [[0, 0, 0, 0] for _ in range(16)]
    path = base / (name + ".csv")
    with path.open("w", encoding="ascii") as stream:
        print("site,asset,quantity,price", file=stream)
        for site, asset, quantity, price in rows:
            print(site, asset, quantity, price, sep=",", file=stream)
            present = quantity * price
            for _ in range(12):
                # Give divides toward zero, even on the ordinary refund path.
                n = present * 97 + 50
                present = (-1 if n < 0 else 1) * (abs(n) // 100)
            group = values[site]
            group[0] += 1
            group[1] += quantity
            group[2] += present
            group[3] = max(group[3], present)
    return path, values


def run(tool, mode, series, *, fault=None, bad=None):
    args = ["dotnet", tool, mode, "--rows", "Equipment.Close", SOURCE, "--batches"]
    args.extend(p for p, _ in series)
    if bad is not None:
        args.extend([bad, series[0][0]])
    p = subprocess.run(args, capture_output=True, timeout=120, cwd=APP.parent)
    err = p.stderr.decode()
    require((p.returncode == 0 if fault is None else p.returncode == 1 and fault in err),
            (mode, p.returncode, err[-600:]))
    expected = HEADER if series else b""
    expected += b"".join(("%d,%d,%d,%d,%d\n" % (i, *row)).encode("ascii")
                         for i, (_, values) in enumerate(series) for row in values)
    require(p.stdout == expected, (mode, p.stdout[:80], expected[:80], len(p.stdout), len(expected)))
    calls = re.findall(r"^Equipment\.Close path=([^ ]+) .*? batch=(\d+)(?: keys=(\w+))?$", err, re.M)
    require([int(i) for _, i, _ in calls] == list(range(len(series))), (mode, err[-400:]))
    return [(path, keys) for path, _, keys in calls]


def test(base, gpu, large):
    # A copy of the same driver with no native helper runs the portable cases.
    isolated = base / "cpu-only"
    isolated.mkdir()
    for path in APP.parent.iterdir():
        if path.suffix in (".dll", ".json"):
            shutil.copyfile(path, isolated / path.name)
    portable = isolated / APP.name
    tool = APP if gpu else portable
    rng = random.Random(4520)
    empty = batch(base, "empty", [])
    one = batch(base, "one", [(12, -4000, 3, 8)])
    credit = batch(base, "credit", [(1, 12, -7, 39)])
    mixed = batch(base, "mixed", ((rng.randrange(16), i, i % 16, i % 383) for i in range(1024)))
    revised = batch(base, "revised", ((5, i, 1 + i % 9, i % 113) for i in range(1024)))
    # Alternate extents, numeric bounds and contents at the same row count.
    signed = batch(base, "signed", ((i % 11, i, i % 17 - 8, (i % 137) - 68) for i in range(1024)))
    # Both rows have a zero product, but the independent bounds on their
    # two inputs admit products that overflow before the first division.
    crossed = batch(base, "crossed", [(1, 12, -2147483648, 0), (1, 14, 0, -2147483648)])
    series = [one, empty, mixed, signed, revised, credit, one, mixed, empty]
    for mode in ["checked", "prepared", "cpu", "auto"] + (["compare", "gpu"] if gpu else []):
        run(tool, mode, series)
    routes = run(tool, "auto", [mixed, revised, credit, crossed, mixed, empty])
    require([x[0] for x in routes] == ["grouped", "grouped", "grouped", "prepared", "grouped", "grouped"], routes)
    require([routes[i][1] for i in (0, 1, 4, 5)] == ["Spread", "Single", "Spread", "Small"], routes)
    error = base / "fault.csv"
    for data, reason in [("0,1,2147483647,1", "Overflow"), ("16,1,2,3", "Bounds"), ("4,12,3,?", "price")]:
        error.write_text("site,asset,quantity,price\n" + data + "\n", encoding="ascii")
        run(tool, "auto", [mixed, revised], bad=error, fault=reason)
    for mode in ("gpu", "compare"):
        run(portable, mode, [], bad=None, fault="--batches")
        p = subprocess.run(["dotnet", portable, mode, "--rows", "Equipment.Close", SOURCE, "--batches",
                            mixed[0], revised[0]], capture_output=True, timeout=30, cwd=APP.parent)
        require(p.returncode == 1 and not p.stdout and b"Metal" in p.stderr, mode)
    if gpu:
        run(tool, "gpu", [mixed], bad=crossed[0], fault="refused")
    if not large:
        return

    records = 32768
    groups = [
        batch(base, "spread", ((rng.randrange(16), i, 1 + i % 7, i % 255) for i in range(records))),
        batch(base, "clustered", ((i // 2048, i, 1 + i % 7, i % 255) for i in range(records))),
        batch(base, "single", ((1, i, 1 + i % 7, i % 255) for i in range(records))),
    ]
    batches = [value for value in groups for _ in range(20)]
    run(tool, "cpu", groups)
    routed = run(tool, "auto", batches)
    for start in range(0, len(batches), 20):
        if routed[start][1] != "Offline":
            require(all(row[0] == "grouped" for row in routed[start:start + 8]), routed)
    print("observed", dict(Counter(routed)))
    offline = run(portable, "auto", [groups[0]] * 20) if gpu else routed
    require(sum(path == "cpu-fallback" for path, _ in offline) <= 1 and
            all(path in ("grouped", "cpu-fallback") for path, _ in offline), offline)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cpu-only", action="store_true")
    parser.add_argument("--large", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="give-row-batches-") as scratch:
        test(Path(scratch), not args.cpu_only, args.large)
    print(f"PASS {checks} repeated typed batch checks")
