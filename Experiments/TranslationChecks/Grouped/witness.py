# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independently check the actual signed row bounds emitted by ArrayChecks."""
from collections import Counter
from copy import deepcopy

import z3 as smt

MIN, MAX = -(1 << 31), (1 << 31) - 1
SALE = ["branch.region", "branch.code", "quantity", "price.code", "price.cents"]
SUMMARY = ["volume.sales", "volume.items", "charges.cents", "charges.largest"]


class Incorrect(ValueError):
    pass


def require(condition, message):
    if not condition:
        raise Incorrect(message)


def between(x, a, b):
    return smt.And(a <= x, x <= b)


def verify(report):
    # Assume a *new* row of signed int values, subject only to the recorded
    # ranges. A proof may be reused for other rows within those ranges.
    assumptions, facts = [], []
    names = report["Columns"]
    require(0 < len(names) <= 32 and len(set(names)) == len(names), "column names")
    columns = [smt.BitVec(f"field{i}", 32) for i in range(len(names))]
    rows = report["Inputs"]
    require(all(len(row) == len(columns) and all(MIN <= n <= MAX for n in row)
                for row in rows), "input shape")
    for item in report["Ranges"]:
        index, lo, hi = item["Field"], item["Minimum"], item["Maximum"]
        require(0 <= index < len(columns) and MIN <= lo <= hi <= MAX, "input interval")
        assumptions.append(between(columns[index], lo, hi))
        require(all(lo <= row[index] <= hi for row in rows), "row outside assumed range")

    values = {}
    for term in report["Terms"]:
        op = term["Op"]
        args = [values[i] for i in term["Args"]]
        if op == "Load":
            require(not args and 0 <= term["Number"] < len(columns), "field ordinal")
            value = columns[term["Number"]]
        elif op == "Const":
            require(not args and MIN <= term["Number"] <= MAX, "constant")
            value = smt.BitVecVal(term["Number"], 32)
        else:
            x, y = args
            if op in ("Mul", "Add"):
                # Re-evaluate the mathematical result before narrowing.
                left, right = smt.SignExt(32, x), smt.SignExt(32, y)
                wide = left*right if op == "Mul" else left+right
                facts.append(between(wide, MIN, MAX))
                value = smt.Extract(31, 0, wide)
            elif op in ("Div", "Mod"):
                facts.append(y > 0)
                value = x / y if op == "Div" else smt.SRem(x, y)
            else:
                value = {"BitAnd": x & y, "BitOr": x | y, "BitXor": x ^ y}[op]
        require(term["Id"] not in values, "ambiguous term")
        values[term["Id"]] = value

    key = values[report["Key"]]
    if names == SALE:
        # Independent one-row specification of Receipts.Group. Arithmetic
        # safety alone would allow a branch code selected from the price.
        require(report["Results"] == SUMMARY and report["Groups"] == 16, "receipt layout")
        fields = report["Fields"]
        require([f["Operation"] for f in fields] == ["sum", "sum", "sum", "max"], "receipt merges")
        cost = columns[2] * columns[4]
        facts.append(key == columns[1])
        for field, expected in zip(fields, (1, columns[2], cost, cost)):
            facts.append(values[field["Value"]] == expected)
    require(0 <= report["MaximumKey"] < report["Groups"], "destination outside table")
    facts.append(between(key, 0, report["MaximumKey"]))
    width = report["MaximumRowsPerKey"]
    require(0 <= width <= report["MaximumRows"] and len(rows) <= report["MaximumRows"], "row cap")
    for field in report["Fields"]:
        op = field["Operation"]
        lo, hi = field["ContributionMinimum"], field["ContributionMaximum"]
        require(MIN <= lo <= 0 <= hi <= MAX, "missing zero")
        facts.append(between(values[field["Value"]], lo, hi))
        require(op in ("min", "max", "sum"), "unknown merge")
        multiplier = width if op == "sum" else 1
        require(MIN <= field["Minimum"] <= lo * multiplier and
                hi * multiplier <= field["Maximum"] <= MAX, "partial result exceeds bounds")

    solver = smt.Solver()
    solver.set(timeout=10000)
    solver.add(*assumptions)
    if solver.check() != smt.sat:
        raise AssertionError("Row domain is empty or undecided")
    solver.add(smt.Not(smt.And(*facts)))
    result = solver.check()
    if result == smt.unknown:
        raise AssertionError(f"Undecided: {solver.reason_unknown()}")
    if result == smt.sat:
        raise Incorrect(f"counterexample: {solver.model()}")

    # The proof bound applies per destination. Check its extra hypothesis
    # against every supplied row, including destinations selected by a mask.
    if len(rows) > width:
        counts = Counter()
        for row in rows:
            substitutions = [(symbol, smt.BitVecVal(n, 32)) for symbol, n in zip(columns, row)]
            destination = smt.simplify(smt.substitute(key, *substitutions)).as_long()
            counts[destination] += 1
        require(max(counts.values()) <= width, "unproved key frequency")


def run(reports):
    ops, merges = set(), set()
    for report in reports:
        verify(report)
        ops.update(term["Op"] for term in report["Terms"])
        merges.update(field["Operation"] for field in report["Fields"])
    require(ops == {"Load", "Const", "Mul", "Add", "Div", "Mod", "BitAnd", "BitOr", "BitXor"}
            and merges == {"sum", "min", "max"}, "missing expression or merge")

    def reject(case, reason):
        try:
            verify(case)
        except Incorrect as error:
            if reason in str(error):
                return
            raise
        raise AssertionError(f"Accepted invalid evidence, expected {reason}")

    grouped = next(p for p in reports if len(p["Inputs"]) == 512)
    crowded = deepcopy(grouped)
    crowded["Inputs"][173][0] += 1
    reject(crowded, "key frequency")
    too_many = deepcopy(grouped)
    too_many["MaximumRowsPerKey"] += 1
    reject(too_many, "partial result")
    # Tighter bounds look attractive to the planner but exclude legal rows.
    small = next(p for p in reports if len(p["Inputs"]) == 3 and
                 p["Fields"][2]["ContributionMinimum"] < 0)
    too_tight = deepcopy(small)
    too_tight["Fields"][2]["ContributionMinimum"] = 0
    reject(too_tight, "counterexample")
    wrong_key = deepcopy(grouped)
    wrong_key["MaximumKey"] -= 1
    reject(wrong_key, "counterexample")
    same = next(p for p in reports if p["Columns"] == SALE and len(p["Inputs"]) == 2 and
                all(row[1] == row[3] for row in p["Inputs"]) and p["MaximumRowsPerKey"] == 2)
    swapped = deepcopy(same)
    next(t for t in swapped["Terms"] if t["Id"] == swapped["Key"])["Number"] = 3
    next(r for r in swapped["Ranges"] if r["Field"] == 1)["Field"] = 3
    reject(swapped, "counterexample")
    reordered = deepcopy(same)
    reordered["Results"][2:] = reversed(reordered["Results"][2:])
    reject(reordered, "receipt layout")
    print(f"PASS {len(reports)} admitted row proofs, {len(ops)} expression forms, "
          f"{len(merges)} merges, 6 rejected mutations")
