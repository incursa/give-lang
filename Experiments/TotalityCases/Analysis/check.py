# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Differential checks for the standalone division study. Run from a checkout."""
from itertools import combinations, product
import json
from math import prod
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
EXP = HERE.parents[1]
STUDY = HERE / "bin/Release/net10.0/DivisionStudy.dll"
HOST = EXP / "RequestHost/bin/Release/net10.0/RequestHost.dll"
LIB = EXP / "Library/bin/Release/net10.0/Monad.Library.dll"
MIN, MAX = -(1 << 31), (1 << 31) - 1
INT = [MIN, MAX]
ALL = [[INT, INT]]
NONZERO = [[INT, [MIN, -1]], [INT, [1, MAX]]]
EXACT = [[INT, [MIN, -2]], [[MIN + 1, MAX], [-1, -1]], [INT, [1, MAX]]]


def require(condition, context):
    if not condition:
        raise AssertionError(context)


def batch(cmd, requests):
    data = "".join(json.dumps(r) + "\n" for r in requests).encode()
    rows = subprocess.check_output(["dotnet", *cmd], input=data, timeout=120).splitlines()
    require(len(rows) == len(requests), (cmd, len(rows), len(requests)))
    return [json.loads(row) for row in rows]


def contains(box, args):
    return len(box) == len(args) and all(a <= n <= b for (a, b), n in zip(box, args))


def cover(domain, leaves):
    # Independently check exact coverage without relying on the split order.
    def size(box):
        return prod(b - a + 1 for a, b in box)

    for leaf in leaves:
        source = leaf["source"]
        require(0 <= source < len(domain), leaf)
        box = leaf["inputs"]
        require(len(box) == len(domain[source]) and all(
            lo <= a <= b <= hi for (a, b), (lo, hi) in zip(box, domain[source])), leaf)
    for source, initial in enumerate(domain):
        boxes = [v["inputs"] for v in leaves if v["source"] == source]
        require(sum(map(size, boxes)) == size(initial), (initial, boxes))
        for left, right in combinations(boxes, 2):
            require(any(b < x or y < a for (a, b), (x, y) in zip(left, right)), (left, right))


def analyze(path, queries):
    answers = []
    for query, row in zip(queries, batch([STUDY, path], queries)):
        result = row["answer"]
        if result["status"] != "unknown":
            require((query["entry"], query["domain"]) == (row["entry"], row["domain"]), row)
        if result["status"] == "proved":
            cover(query["domain"], result["cover"])
        if result["status"] == "witness":
            require(any(contains(box, result["args"]) for box in query["domain"]), row)
        answers.append(result)
    return answers


def targeted(path, tests):
    queries = [dict(entry=name, domain=domain, budget=budget[0] if budget else 50000)
               for name, domain, _, *budget in tests]
    results = analyze(path, queries)
    for query, (_, _, expected, *_), answer in zip(queries, tests, results):
        actual = answer.get("failure", answer["status"])
        require(actual == expected, (query, answer))
    return results


def grid(path, routes):
    values = [MIN, *range(-3, 4), MAX]
    points = [(entry, [*prefix, x, y]) for entry, prefix in routes for x, y in product(values, repeat=2)]
    rows = batch([HOST, "--serve", path, "--checked"], [
        dict(id=str(i), entry=entry, args=[v if type(v) is bool else str(v) for v in args])
        for i, (entry, args) in enumerate(points)])
    results = analyze(path, [dict(entry=e, domain=[[[int(v), int(v)] for v in args]])
                             for e, args in points])
    for i, ((entry, args), row, answer) in enumerate(zip(points, rows, results)):
        require(row["id"] == str(i) and not row["calls"] and row["publication"] is None, row)
        if row["failure"]:
            require(answer["status"] == "witness" and answer["failure"] == row["failure"]
                    and answer["args"] == args, (entry, args, row, answer))
        else:
            n = int(row["value"])
            require(answer["status"] == "proved" and answer["cover"][0]["output"] == [n, n],
                    (entry, args, row, answer))
    # Now ask once per entire domain. Check each successful point against
    # the corresponding output enclosure, and locate each witness in the grid.
    broad = analyze(path, [dict(entry=e, domain=[[[int(v), int(v)] for v in prefix] + [INT, INT]])
                           for e, prefix in routes])
    for (entry, prefix), answer in zip(routes, broad):
        samples = [(args, row) for (e, args), row in zip(points, rows)
                   if e == entry and args[:len(prefix)] == prefix]
        if answer["status"] == "proved":
            for args, row in samples:
                leaf, = [v for v in answer["cover"] if contains(v["inputs"], args)]
                lo, hi = leaf["output"]
                require(not row["failure"] and lo <= int(row["value"]) <= hi, (entry, args, leaf, row))
        else:
            require(answer["status"] == "witness" and any(
                args == answer["args"] and row["failure"] == answer["failure"]
                for args, row in samples), (entry, answer))
    return len(points)


def check(folder):
    def package(source):
        path = folder / source.with_suffix(".json").name
        path.write_bytes(subprocess.check_output(["dotnet", LIB, "package", source], timeout=60))
        return path

    previous = package(HERE.parent / "Division.gv")
    ratios = package(HERE / "Ratios.gv")
    savings = package(EXP.parent / "examples/learn/Savings.gv")
    visits = package(HERE.parent / "Visits.gv")
    checked = targeted(previous, [
        ("Division.Raw", ALL, "DivisionByZero"),
        ("Division.Raw", EXACT, "proved"),
        ("Division.Exact", ALL, "Contract"),
        ("Division.Exact", EXACT, "proved"),
        ("Division.Nonzero", NONZERO, "Overflow"),
        ("Division.OrZero", ALL, "proved"),
        ("Division.Demand", [[[0, 0], INT, INT]], "proved"),
        ("Division.Demand", [[[1, 1], INT, INT]], "DivisionByZero"),
        ("Division.Raw", EXACT + [[[MIN, MIN], [-1, -1]]], "Overflow"),
        ("Division.Raw", ALL, "unknown", 7),
        ("Division.Raw", [[[0, 0], [0, 0]]], "unknown", 7),
        ("Division.Raw", [], "unknown"),
        ("Division.Raw", ALL + [[[0, 0], [3, 1]]], "unknown"),
        ("Division.Demand", [[[0, 2], INT, INT]], "unknown"),
    ])
    require(checked[4]["args"] == [MIN, -1], checked[4])
    require(checked[6]["cover"][0]["checks"] == [], checked[6])
    require("analysis budget" in checked[9]["reason"] and "replay budget" in checked[10]["reason"], checked)
    results = targeted(ratios, [
        ("Ratios.Local", ALL, "proved"),
        ("Ratios.Almost", ALL, "Overflow"),
        ("Ratios.Forward", ALL, "Contract"),
        ("Ratios.Forward", EXACT, "proved"),
        ("Ratios.Ignore", ALL, "proved"),
        ("Ratios.Positive", ALL, "proved"),
        ("Ratios.Offset", ALL, "Overflow"),
        ("Ratios.Unsupported", [[INT]], "unknown"),
        ("Ratios.Quotient", ALL, "unknown"),
    ])
    require(results[1]["args"] == [MIN, -1], results[1])
    require("Ratios.Quotient" in results[2]["site"], results[2])
    require(results[4]["cover"][0]["checks"] == [], results[4])
    targeted(savings, [("Savings.main", [[INT]], "unknown")])
    targeted(visits, [("Calendar.Api.Book", [[[0, 1], INT]], "unknown")])
    total = grid(previous, [("Division." + n, []) for n in ("Raw", "Exact", "Nonzero", "OrZero")]
                 + [("Division.Demand", [flag]) for flag in (False, True)])
    total += grid(ratios, [("Ratios." + n, []) for n in
                           ("Local", "Almost", "Forward", "Ignore", "Positive", "Offset")])
    print(f"PASS {len(checked) + len(results) + 2} targeted, 12 full integer domains and {total} checked points")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        work = Path(tmp)
        feed = work / "offline"
        feed.mkdir()
        for project in (EXP / "Library", EXP / "RequestHost", HERE):
            subprocess.run(["dotnet", "build", project, "-c", "Release", "-v:q", "-m:2",
                            "-nr:false", "--source", feed, "-p:NuGetAudit=false"],
                           check=True, timeout=180)
        check(work)
