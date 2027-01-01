# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify imported generic fields in concrete records and arrays of those records."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, ROOT, execute, require
from readings import replay
from picks import LABELS_PIN

RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"


def cases(linked):
    names = {4: "袋", 7: ""}
    for bin_id, observed, units in [(4, 4, 2), (7, 4, 6), (9, 9, 0), (6, 9, 5)]:
        for version in (0, 1, -1, 2):
            fields = dict(bin=str(bin_id), observed=str(observed), units=str(units), version=str(version))
            entry = "Desk.main" if linked else "Desk.View"
            args = [dict(type="Request", fields=fields)] if linked else list(fields.values())
            if version not in (0, 1):
                yield entry, args, 0, None, "Bounds"
                continue
            quantities = {4: 8, 7: 0}
            if version:
                quantities[observed] = units
            # The two snapshots scan 2 + 3 quantities. Only a stock hit demands
            # the label columns, which scan the two names for each snapshot.
            if bin_id not in quantities:
                yield entry, args, 5, f"#{bin_id} missing", None
            else:
                name = f"[{names[bin_id]}]" if bin_id in names else "unlabelled"
                yield entry, args, 9, f"#{bin_id} {name} x{quantities[bin_id]}", None


def check(folder):
    def stage(name, data=None):
        path = folder / name
        path.write_bytes((HERE / name).read_bytes() if data is None else data)
        (folder / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return path

    def pack(name, source, *deps):
        data = execute(LIB, "pack", *deps, name, source)
        module = folder / (name + ".module")
        module.write_bytes(data)
        return ["--module", module, sha256(data).hexdigest()]

    # Original parser failure, independent of imported names and storage privacy.
    local = stage("Original.gv", b"""namespace Warehouse;
private record Box<T>{ T value; }
private record Row{ Box<int> data; }
private Row[] Seed(){return Append(Row[](), Row(Box<int>(8)));}
public int Rows(){return Count(Seed());}
""")
    package = folder / "Rows.package"
    package.write_bytes(execute(LIB, "package", "--entry", "Warehouse.Rows", local))
    replies = replay(package, [("Warehouse.Rows", [], 0, "1", None)])

    # A private Box application stays file-local, even through the array return.
    owner, caller = local.read_bytes().split(b"public int Rows")
    seed = stage("Seed.gv", owner)
    rows = stage("Rows.gv", b"namespace Warehouse;\npublic int Rows" + caller)
    execute(LIB, "pack", "Warehouse", seed, rows, reject="GV2084")
    execute(LIB, "package", "--entry", "Warehouse.Rows", seed, rows, reject="GV2084")

    labels, audit, desk = map(stage, ("LabelBatch.gv", "StockHistory.gv", "StockClient.gv"))
    lib = pack("Labels", labels)
    require(lib[2] == LABELS_PIN, "Labels module changed")
    wrapper = pack("Audit", audit, *lib)
    entry = ["--entry", "Desk.View"]
    source = execute(LIB, "package", *entry, labels, audit, desk)
    pinned = execute(LIB, "package", *lib, *entry, audit, desk)
    sealed = execute(LIB, "package", *wrapper, *lib, *entry, desk)
    require(source == pinned == sealed, "stock history differed across deployment forms")
    package = folder / "Desk.package"
    package.write_bytes(sealed)
    replies += replay(package, cases(False))

    # Imported applications can move between files in the same namespace.
    header, inspect = audit.read_bytes().split(b"public string Inspect")
    types = stage("Types.gv", header)
    use = stage("Inspect.gv", b"namespace Audit;\nimport Labels;\npublic string Inspect" + inspect)
    split = execute(LIB, "pack", *lib, "Audit", types, use)
    module = folder / "Split.module"
    module.write_bytes(split)
    partner = [module, sha256(split).hexdigest()]
    require(execute(LIB, "package", "--module", *partner, *lib, *entry, desk) == sealed,
            "splitting Inspect changed package bytes")
    linked = folder / "Desk.plan"
    plan = execute(LIB, "link", *lib, *wrapper[1:], desk)
    require(plan == execute(LIB, "link", *lib, *partner, desk), "splitting Inspect changed linked bytes")
    linked.write_bytes(plan)

    # A wrapper may carry a Batch, but cannot read or construct its private columns.
    original = audit.read_text(encoding="utf-8")
    for field, replacement, code in [
        ("Snapshot(bin,", "Snapshot(Count(book.amounts.values),", "GV2090"),
        ("FromColumns(keys, amounts)", "Batch<int>(true, keys, amounts)", "GV2090"),
        ("Latest(book.amounts, bin, 0)", 'Lookup<string>(true, "")', "MS5108"),
    ]:
        require(original.count(field) == 1, field)
        audit.write_text(original.replace(field, replacement), encoding="utf-8")
        execute(LIB, "package", *entry, labels, audit, desk, reject=code)
        execute(LIB, "pack", *lib, "Audit", audit, reject=code)

    require(json.loads(plan)["schema"] == "give.transform.v2", "expected linked record transform")
    # A transform uses the record CLI. Visit budgets are verified on the package.
    for _, (request,), _, value, failure in cases(True):
        payload = json.dumps(request).encode()
        if failure:
            outcome = execute(RUNNER, "--transform-outcome", linked, "-", data=payload)
            require(json.loads(outcome) == dict(failure=failure), (request, outcome))
        else:
            actual = execute(RUNNER, linked, "-", data=payload)
            require(json.loads(actual) == value, (request, actual, value))
        replies += 1
    print("PASS stock history", replies, "replies, eight binding rejections, Audit", wrapper[2])


if __name__ == "__main__":
    with TemporaryDirectory() as folder:
        check(Path(folder))
