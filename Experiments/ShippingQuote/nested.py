# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare nested Give estimates with a second model producer and a demand oracle."""
from itertools import product
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
CLI = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = HERE.parent / "SuspensionChecks/bin/Release/net10.0/SuspensionChecks.dll"
MAX = 2**31 - 1
QUANTITIES = [-2**31, -1, 0, 1, 2, MAX // 29, MAX]
RATES = ["regular", "negative", "left", "right", "dual", "large", "large-left",
         "left-format", "right-format"]
WHOLE = "Carrier.Compare"
ENTRIES = [WHOLE, "Desk.Service", "Desk.Standard", "Desk.Extra", "Desk.Shared",
           "Desk.Total", "Desk.Fallback", "Desk.Audited"]


def check(value, detail):
    if not value:
        raise AssertionError(detail)


def narrow(value):
    return value if -2**31 <= value <= MAX else "OverflowException"


def cost(provider, replies, n):
    side = "left" if provider == 17 else "right"
    if replies in ("dual", side):
        return "Carrier" + str(provider)
    if replies == side + "-format":
        return "InvalidDataException"
    if replies in ("large", "large-" + side):
        return narrow(MAX * n)
    rate = -1 if replies == "negative" and provider == 17 else provider if provider == 17 else 29
    return narrow(n * rate)


def expected(root, kind, n, capacity, reverse):
    # Derive demand from the source contract, independent of either plan's
    # physical order. Service and Audited return 17 on different obligations.
    if kind == "pre":
        return "Canceled", [], 0, []
    if root == "Desk.Service":
        return "17", [], 0, []
    if root == "Desk.Extra":
        order = [18, 17]
    elif root in (WHOLE, "Desk.Total", "Desk.Audited"):
        order = [17, 18]
    else:
        order = [17]
    initial = min(capacity, len(order))
    if kind.startswith("stop-"):
        order = order[:initial]
        answer = "Canceled"
    else:
        left, right = (cost(zone, kind, n) for zone in (17, 18))
        if root == "Desk.Fallback" and isinstance(left, int) and left < 0:
            order.append(18)
        demanded = [left if zone == 17 else right for zone in order]
        error = next((item for item in demanded if isinstance(item, str)), None)
        if error:
            answer = error
        elif root == WHOLE:
            answer = f"17={left};18={right}"
        elif root == "Desk.Standard":
            answer = left
        elif root == "Desk.Total":
            answer = narrow(left + right)
        elif root == "Desk.Shared":
            answer = narrow(2 * left)
        elif root == "Desk.Fallback":
            answer = left if left >= 0 else right
        elif root == "Desk.Audited":
            answer = 17
        elif root == "Desk.Extra":
            answer = narrow(right - left)
        else:
            raise KeyError(root)
    released = order[::-1] if reverse and initial == 2 else order
    return str(answer), order, initial, released


def grade(payload, negative):
    expected_cases = set()
    for origin, name, strict in product(("manual", "ordinary"), ENTRIES, (False, True)):
        for mode, kind, n in product(("ready", "sync"), RATES, QUANTITIES):
            expected_cases.add((origin, name, strict, mode, kind, n, None, None))
        for kind, capacity, reverse in product(RATES + ["stop-reply", "stop-dual", "pre"], (1, 2), (False, True)):
            expected_cases.add((origin, name, strict, "held", kind, 2, capacity, reverse))
    total, wrong, held = len(expected_cases), set(), 0
    variants = {"Desk.Audited", "Desk.Extra", WHOLE, "Desk.Shared"}
    for line in payload.splitlines():
        row = json.loads(line)
        key = tuple(row.get(k) for k in ("origin", "root", "strict", "mode", "kind", "n", "capacity", "reverse"))
        expected_cases.remove(key)
        origin, name, _, mode, kind, n, capacity, reverse = key
        value, calls, initial, released = expected(name, kind, n, capacity or 2, reverse)
        target = dict(outcome=value, hits=calls)
        if mode == "held":
            held += 1
            slots = {17: 5, 18: 4} if origin == "manual" else {17: 3, 18: 8}
            target.update(initial=initial, released=released, slots=[slots[z] for z in calls])
            failed = value in ("OverflowException", "InvalidDataException", "Carrier17", "Carrier18")
            terminal = "canceled" if value == "Canceled" else "failed" if failed else "completed"
            phases = row["phases"]
            target.update(pending=len(calls), terminal=terminal, stop=int(value == "Canceled"))
            row.update(pending=phases.count("pending"), terminal=phases[-1], stop=phases.count("cancel-requested"))
        for field, answer in target.items():
            if row[field] != answer:
                check(negative and origin == "manual" and name in variants, (key, field, answer, row[field]))
                if field == "outcome":
                    wrong.add(name)
    check(not expected_cases, list(expected_cases)[:2])
    if negative:
        check(wrong == variants, wrong)
        print("PASS four legal model changes rejected by the outcome oracle")
    else:
        print(f"PASS {total} nested shipping schedules including {held} held or canceled, both producers")


def main():
    files = [HERE / "Nested" / name for name in ("Carrier.gv", "Desk.gv")]
    entries = ["--record-entry", WHOLE]
    for name in ENTRIES[1:]:
        entries += ["--entry", name]

    def compile_source(*flags):
        return subprocess.check_output(["dotnet", CLI, "package", *flags, *entries, *files], timeout=30)

    with TemporaryDirectory() as directory:
        package = Path(directory) / "nested.json"
        package.write_bytes(compile_source())
        check(package.read_bytes() == compile_source("--specialize"), "changed specialized model")
        for negative in (False, True):
            command = ["dotnet", RUNNER, "--shipping", package]
            if negative:
                command.append("--negative")
            grade(subprocess.check_output(command, timeout=90), negative)


if __name__ == "__main__":
    main()
