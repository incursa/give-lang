# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check typed row paths from Give through optional Metal. Run after a Release MetalHost build."""
from pathlib import Path
import hashlib
import random
import runpy
import tempfile

helpers = runpy.run_path(str(Path(__file__).with_name("grouped.py")))
call, check, csv = (helpers[key] for key in ("call", "check", "csv"))
ORDERS, APP, GPU = (helpers[key] for key in ("ORDERS", "APP", "GPU"))
GAUGES = ORDERS.parent / "gauges"
INPUT = "branch.region,branch.code,quantity,price.code,price.cents"
OUTPUT = "volume.sales,volume.items,charges.cents,charges.largest"
COLUMNS = "site,data.left.low,data.left.high,data.right.low,data.right.high"
PEAKS = "peaks.left.low,peaks.left.high,peaks.right.low,peaks.right.high"
MODES = ("cpu", "compare", "gpu") if GPU else ("cpu",)


def close(rows):
    data = [[0] * 4 for _ in range(16)]
    for region, key, units, _, price in rows:
        check(region > 0 and 0 <= key < 16, "incorrect test data")
        entry = data[key]
        entry[0] += 1
        entry[1] += units
        entry[2] += units * price
        entry[3] = max(entry[3], units * price)
    return data


def peaks(rows):
    data = [[0] * 4 for _ in range(4)]
    for site, a, b, c, d in rows:
        group = data[site % 4]
        group[:] = min(group[0], a), max(group[1], b), min(group[2], c), max(group[3], d)
    return data


def verify(args, data, expected):
    for mode in ("checked", "prepared", *MODES):
        p = call(mode, *args, data)
        path = {"cpu": "grouped", "gpu": "device"}.get(mode, mode)
        check(p.stdout == expected and f"path={path} ".encode() in p.stderr,
              (mode, p.stderr, p.stdout[:200], expected[:200]))


def exercise(folder):
    library = ORDERS / "Receipts.gv"
    client = ORDERS / "Register.gv"
    module = call("pack", "Receipts", library, tool=APP.parent / "Monad.Library.dll").stdout
    path = folder / "receipts.json"
    path.write_bytes(module)
    digest = hashlib.sha256(module).hexdigest()
    direct = ["--rows", "Receipts.Group", library]
    source = ["--rows", "Register.Close", "--source", library, client]
    sealed = ["--rows", "Register.Close", "--module", path, digest, client]
    data = folder / "sales.csv"
    sample = [(40, 2, 3, 9, 120), (41, 1, 7, 2, 13), (30, 2, 4, 11, 50), (41, 1, -1, 2, 13)]
    saved = ORDERS / "branches.csv"
    check(saved.read_bytes() == csv(INPUT, sample), "example no longer matches documented rows")
    explain = call("explain", *sealed).stdout
    check(explain == call("explain", *source).stdout and b"branch.code, quantity, price.cents" in explain,
          "wrong nested field ordinals")
    call("cpu", *sealed[:4], "0" * 64, client, saved, fail="pin")
    for command in (direct, source, sealed):
        verify(command, saved, csv(OUTPUT, close(sample)))

    generator = random.Random(12718)
    prices = [(7, i % 16, i % 7 - 3, 2147483647 - i, i % 101) for i in range(8193)]
    generator.shuffle(prices)
    data.write_bytes(csv(INPUT, prices))
    expected = close(prices)
    for mode in MODES:
        p = call(mode, *sealed, "--batches", saved, data)
        grouped = [[i, *record] for i, table in enumerate((close(sample), expected)) for record in table]
        check(p.stdout == csv("@batch," + OUTPUT, grouped), "separate input batches")
        check(p.stderr.count(b"price.cents=") == 2 and b"price.code=" not in p.stderr,
              "wrong required range")

    data.write_bytes(csv(INPUT.replace("branch.code", "price.code", 1), sample))
    call("cpu", *direct, data, fail="Expected header")
    for row, error in [((1, "bad", 1, 2, 1), "branch.code"), ((1, 2, 3, "bad", 1), "price.code"),
                       ((1, 2, 3, 4, 2147483648), "price.cents"), ((1, 2, 3), "5 integer cells")]:
        data.write_bytes(csv(INPUT, [row]))
        call("cpu", *direct, data, fail=error)
    overflow = (5, 3, 2, 99, 2147483647)
    key = (2, 16, 1, 0, 1)
    for rows, reason in [([overflow], "Overflow"), ([key, overflow], "Bounds"),
                         ([overflow, key], "Bounds"), ([*sample, (0, 3, 2, 7, 4)], "Contract")]:
        data.write_bytes(csv(INPUT, rows))
        for mode in ("checked", "prepared", "cpu"):
            call(mode, *sealed, data, fail=reason)
        call("compare", *sealed, data, fail="Contract" if reason == "Contract" else "refused")

    risky = [(7, 3, 1, 1, 2147483647), (7, 3, -1, 1, 1)]
    data.write_bytes(csv(INPUT, risky))
    p = call("cpu", *sealed, data)
    check(p.stdout == csv(OUTPUT, close(risky)) and b"path=prepared" in p.stderr and
          b"possible overflow in charges.cents" in p.stderr, "unsafe reassociation")
    call("gpu", *sealed, data, fail="charges.cents")

    # The quantity comes from the other running field. The program
    # remains legal, but the four independent merges no longer apply.
    changed = folder / "Receipts.gv"
    changed.write_text(library.read_text().replace("prior.charges.cents + cost", "prior.volume.items + cost"))
    cross = ["--rows", "Receipts.Group", changed]
    call("compare", *cross, saved, fail="dependent")
    fallback = call("cpu", *cross, saved)
    check(fallback.stdout == call("checked", *cross, saved).stdout and b"path=prepared" in fallback.stderr,
          "dependent nested update")
    # Change just the validation. A pin retains the old rule on identical input.
    changed.write_text(library.read_text().replace("region > 0", "region > 40"))
    call("cpu", *cross, saved, fail="Contract")
    check(call("cpu", *sealed, saved).stdout == csv(OUTPUT, close(sample)), "replaced sealed condition")

    gauges = ["--rows", "Gauges.Peaks", GAUGES / "Gauges.gv"]
    observations = [(-1, -50, 31, -11, 11), (3, -20, 91, -121, 3)]
    verify(gauges, GAUGES / "frames.csv", csv(PEAKS, peaks(observations)))
    data.write_bytes(csv(COLUMNS, []))
    verify(gauges, data, csv(PEAKS, peaks([])))
    varied = [tuple(generator.randrange(-(2**31), 2**31) for _ in range(5)) for _ in range(3207)]
    data.write_bytes(csv(COLUMNS, varied))
    for mode in MODES:
        check(call(mode, *gauges, data).stdout == csv(PEAKS, peaks(varied)), "repeated nested shapes")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="nested rows ") as base:
        exercise(Path(base))
    print(f"PASS nested sales and sensor rows, source, pin, validation and fallback (Metal={GPU})")
