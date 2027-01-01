# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify generic keyed rows using the Release Library and RequestHost."""
from collections import defaultdict
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, HOST, LIB, execute, require


def labels(scalar):
    changes = [(8, "north"), (0, "yard"), (8, "south"), (-7, "🎸"), (0, "")]
    for empty in (False, True):
        rows = [] if empty else changes
        latest = dict(rows)
        for number in (-2147483648, -7, -1, 0, 1, 2, 3, 4, 5, 8, 2147483647):
            for history in (False, True):
                fallback = f"missing {number} 🎸"
                query = dict(number=str(number), history=history, empty=empty, fallback=fallback)
                if history:
                    key, value = rows[number] if 0 <= number < len(rows) else (number, fallback)
                    expected = f"{key}={value}"
                else:
                    expected = latest.get(number, fallback)
                if scalar:
                    yield "Bays.main", [dict(type="Query", fields=query)], expected, 0 if history else len(rows)
                else:
                    yield "Bays.Read", list(query.values()), expected, 0 if history else len(rows)


def retained():
    yield from labels(False)
    for changed, stock in ((8, -2147483648), (-7, 2147483647), (5, 0), (2147483647, -1)):
        latest = dict([(8, 5), (-7, 0), (changed, stock)])
        for number in (-7, 0, 5, 8, 2147483647):
            args = [str(number), str(changed), str(stock), "-2"]
            yield "Bays.Quantity", args, str(latest.get(number, -2)), 3
    for more_keys in (False, True):
        for history in (False, True):
            yield "Bays.Uneven", [more_keys, history, "-10"], "-10", 0


def exercise(plan, cases, *flags):
    groups = defaultdict(list)
    for entry, args, value, visits in cases:
        groups[visits].append((entry, args, value, None))
        if visits:
            groups[visits - 1].append((entry, args, None, "IterationLimit"))
    for budget, cases in sorted(groups.items()):
        requests = [dict(id=str(i), entry=entry, args=args) for i, (entry, args, _, _) in enumerate(cases)]
        data = b"".join((json.dumps(r) + "\n").encode() for r in requests)
        for mode in (["--checked"], ["--workers", "2"]):
            pending = {str(i): dict(id=str(i), value=value, failure=failure, calls=[], publication=None)
                       for i, (_, _, value, failure) in enumerate(cases)}
            output = execute(HOST, "--serve", plan, *flags, *mode, "--iteration-limit", str(budget), data=data)
            for line in output.splitlines():
                actual = json.loads(line)
                key = actual["id"]
                expected = pending.pop(key)
                if expected["failure"]:
                    require(actual.pop("detail", ""), actual)
                require(actual == expected, (plan.name, mode, budget, requests[int(key)], expected, actual))
            require(not pending, ("missing replies", pending))
    return 2 * sum(map(len, groups.values()))


def check(folder):
    def save(name, data):
        path = folder / name
        path.write_bytes(data)
        return path

    def source(name):
        save(name + ".json", json.dumps(dict(schema="give.project.v3", source=name)).encode())
        return save(name, (HERE / name).read_bytes())

    library = source("KeyedRows.gv")
    client = source("BayLabels.gv")
    packed = execute(LIB, "pack", "Keyed", library)
    require(json.loads(packed)["schema"] == "give.module.v29", "expected a fixed-field module")
    module = save("Keyed.module", packed)
    pin = sha256(packed).hexdigest()
    entries = ["--entry", "Bays.Read", "--entry", "Bays.Quantity", "--entry", "Bays.Uneven"]
    direct = execute(LIB, "package", *entries, library, client)
    sealed = execute(LIB, "package", "--module", module, pin, *entries, client)
    require(direct == sealed, "source and pinned packages differ")
    linked = execute(LIB, "link", module, pin, client)
    count = exercise(save("Bays.package", sealed), retained())
    count += exercise(save("Bays.scalar", linked), labels(True), "--scalar", "Bays.main")

    # Even if an int specialization would happen to work, reject invalid open bodies.
    for body in ("public T Wrong<T>(Entry<T> item) { return item.key; }",
                 "public int Wrong<T>(Rows<T> rows) { return rows.values[0]; }"):
        library.write_bytes((HERE / library.name).read_bytes() + (body + "\n").encode())
        execute(LIB, "pack", "Keyed", library, reject="GV2082")
    print("PASS Keyed", count, "replies, source/pin parity, two open type errors", pin)


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
