# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library and RequestHost in Release. Use --baseline only with the .36 compiler."""
import argparse
from collections import defaultdict
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, HOST, LIB, execute, require

SERIES = HERE.parent / "ArrayExamples/Series.gv"
SERIES_PIN = "d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335"


def routes():
    tickets = [("dock", 17), ("🎸", 54), ("dock", 0), ("", 8), ("dock", 17), ("🎸", 9)]
    for empty in (True, False):
        source = [] if empty else tickets
        for key in ("dock", "", "🎸", "Dock", "dock\0", "west"):
            matches = [number for route, number in source if route == key]
            result = "".join(f"[{number}]" for number in matches)
            yield dict(key=key, empty=empty), len(source) + len(matches), result, None


def picks():
    # Independent per-ticket view of the three batches. Keep duplicate names.
    tickets = [(4, "oak", 0), (4, "🎸", 3), (7, "ash", 5), (4, "oak", 7), (4, "elm", 2)]
    for bay in (4, 7, 0, -2147483648):
        matches = [row for row in tickets if row[0] == bay]
        for limit in (-1, 0, 1, 2, 3, 4, 2147483647):
            for total in (False, True):
                fields = dict(bay=str(bay), capacity=str(limit), total=total)
                if limit < 0:
                    yield fields, 0, None, "Contract"
                    continue
                selected = matches[:limit]
                visits = len(tickets) + len(matches) + len(selected)
                result = (str(sum(item[2] for item in selected)) if total else
                          "".join(f"[{item[1]}]" for item in selected))
                yield fields, visits, result, None


def exercise(plan, namespace, cases, scalar):
    entry = namespace + (".main" if scalar else ".Read")
    flags = ["--scalar", entry] if scalar else []
    batches = defaultdict(list)
    for fields, visits, value, failure in cases():
        args = [dict(type="Query", fields=fields)] if scalar else list(fields.values())
        batches[visits].append((args, value, failure))
        if visits:
            batches[visits - 1].append((args, None, "IterationLimit"))

    for limit, batch in sorted(batches.items()):
        requests = [dict(id=str(i), entry=entry, args=row[0]) for i, row in enumerate(batch)]
        payload = b"".join((json.dumps(r) + "\n").encode() for r in requests)
        for mode in (["--checked"], ["--workers", "2"]):
            pending = {str(i): dict(id=str(i), value=value, failure=failure, calls=[], publication=None)
                       for i, (_, value, failure) in enumerate(batch)}
            data = execute(HOST, "--serve", plan, *flags, *mode, "--iteration-limit", str(limit), data=payload)
            for line in data.splitlines():
                actual = json.loads(line)
                key = actual["id"]
                wanted = pending.pop(key)
                if wanted["failure"] == "IterationLimit":
                    require(actual.pop("detail", ""), actual)
                require(actual == wanted, (plan.name, mode, limit, requests[int(key)], wanted, actual))
            require(not pending, ("missing replies", plan.name, pending))
    return 2 * sum(map(len, batches.values()))


def check(folder, baseline):
    def save(name, data):
        file = folder / name
        file.write_bytes(data)
        return file

    def source(file):
        save(file.name + ".json", json.dumps(dict(schema="give.project.v3", source=file.name)).encode())
        return save(file.name, file.read_bytes())

    def pack(name, files, *imports):
        data = execute(LIB, "pack", *imports, name, *files)
        return ["--module", save(name + ".module", data), sha256(data).hexdigest()]

    series = source(SERIES)
    deps = pack("Collections", [series])
    require(deps[2] == SERIES_PIN, ("Series pin changed", deps[2]))

    def compare(name, files, query, namespace, cases):
        wrapper = pack(name, files, *deps)
        entry = ["--entry", namespace + ".Read"]
        direct = execute(LIB, "package", *entry, series, *files, query)
        sealed = execute(LIB, "package", *deps, *wrapper, *entry, query)
        require(direct == sealed, (name, "source and pinned packages differ"))
        linked = execute(LIB, "link", *deps, *wrapper[1:], query)
        count = exercise(save(name + ".package", sealed), namespace, cases, False)
        count += exercise(save(name + ".scalar", linked), namespace, cases, True)
        print("PASS", name, count, "exact and one-short replies", wrapper[2], flush=True)

    compare("Dispatch", [source(HERE / "RouteFilter.gv")], source(HERE / "RouteQuery.gv"), "Routes", routes)
    helpers = source(HERE / "SelectBatch.gv")
    app = source(HERE / "Picking.gv")
    if baseline:
        execute(LIB, "pack", *deps, "Picking", helpers, app, reject="GV2082")
        print("PASS original guarded foreach refusal GV2082")
        # Isolate statement syntax. Keep the guard, generic calls, payloads,
        # input order and oracle identical for the .36 expression control.
        code = helpers.read_text(encoding="utf-8")
        for guard in ("key == requested", "Count(kept.values) < limit"):
            statement = f"if ({guard}) {{\n            kept = Push<T>(kept, item);\n        }}"
            choice = f"kept = if ({guard}) {{ Push<T>(kept, item) }} else {{ kept }};"
            require(code.count(statement) == 1, ("guarded assignment changed", guard))
            code = code.replace(statement, choice)
        helpers.write_text(code, encoding="utf-8")
    compare("Picking", [helpers, app], source(HERE / "PickQuery.gv"), "Scanner", picks)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--baseline", action="store_true")
    args = parser.parse_args()
    with TemporaryDirectory() as tmp:
        check(Path(tmp), args.baseline)
