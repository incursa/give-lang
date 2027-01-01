# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the exact saved nominal temperature graphs, without executing main.

Build Library in Release first, then run
python3 -IB Experiments/LanguageChecks/thermal_range.py [--library PATH]
The range argument applies only to these exact retained computation graphs.
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "examples/learn/Temperature"
I32_MIN, I32_MAX = -(1 << 31), (1 << 31) - 1
I64_MIN, I64_MAX = -(1 << 63), (1 << 63) - 1


def invoke(library, *args):
    done = subprocess.run(["dotnet", str(library), *map(str, args)], cwd=ROOT,
                          input=b"", capture_output=True, timeout=30, check=False)
    if done.returncode or done.stderr:
        raise AssertionError((args, done.returncode, done.stderr.decode(errors="replace")))
    return done.stdout


def plan(package, entry):
    assert package.keys() == {"schema", "exports", "bodies"}
    assert package["schema"] == "give.entries.v3" and package["exports"] == [entry]
    found = {}
    for body in package["bodies"]:
        assert body.keys() == {"schema", "exports"} and body["schema"] == "monad.computation.v1"
        assert len(body["exports"]) == 1
        item = body["exports"][0]
        assert item.keys() == {"name", "plan"} and item["name"] not in found
        part = item["plan"]
        assert part.keys() == {"steps", "result", "roots"}
        assert part["roots"] == [part["result"]] == [len(part["steps"])]
        for index, step in enumerate(part["steps"], 1):
            a = step["activity"]
            assert step.keys() == {"activity", "previous"}
            assert a.keys() == {"id", "form", "name", "type", "inputs", "guards",
                                "after", "effect", "resource", "literal"}
            assert step["previous"] is None and a["id"] == index
            assert a["effect"] == "pure" and a["resource"] is None
            assert a["guards"] == a["after"] == []
        found[item["name"]] = [s["activity"] for s in part["steps"]]
    return found


def matches(activities, spec):
    assert len(activities) == len(spec)
    for actual, (form, name, kind, inputs, literal) in zip(activities, spec):
        assert (actual["form"], actual["name"], actual["type"], actual["inputs"],
                actual["literal"]) == (form, name, kind, inputs, literal), actual


def constant(bodies, name, value):
    matches(bodies["ThermalUnits." + name], [
        ("constant", "Const", "int", [], 0),
        ("constant", "Const", "int", [], value),
        ("apply", "Const64", "long", [1, 2], None),
    ])


def recognize(package, mode):
    entry = mode + "NominalClient.main"
    record = "record.Celsius" + mode + "Tenths.amount.int@unit.ThermalUnits"
    function = "ThermalUnits." + mode + "FahrenheitTenths"
    bodies = plan(package, entry)
    expected = {entry, function, "ThermalUnits.Nine", "ThermalUnits.Five"}
    if mode == "Reading":
        expected.add("ThermalUnits.FahrenheitZero")
    assert bodies.keys() == expected, bodies.keys()
    matches(bodies[entry], [
        ("argument", "Parameter", "int", [], 0),
        ("apply", "Record", record, [1], None),
        ("apply", "call." + function, "int", [2], None),
    ])
    constant(bodies, "Nine", 9)
    constant(bodies, "Five", 5)
    prefix = [
        ("argument", "Parameter", record, [], 0),
        ("apply", "call.ThermalUnits.Nine", "long", [], None),
        ("apply", "Field.0", "int", [1], None),
        ("apply", "Widen", "long", [3], None),
        ("apply", "Mul", "long", [2, 4], None),
    ]
    if mode == "Reading":
        constant(bodies, "FahrenheitZero", 1600)
        prefix += [
            ("apply", "call.ThermalUnits.FahrenheitZero", "long", [], None),
            ("apply", "Add", "long", [5, 6], None),
        ]
    top = len(prefix)
    prefix += [
        ("apply", "call.ThermalUnits.Five", "long", [], None),
        ("apply", "Div", "long", [top, top + 1], None),
        ("apply", "Narrow", "int", [top + 2], None),
    ]
    matches(bodies[function], prefix)
    return (9, 1600 if mode == "Reading" else 0, 5)


def quotient(numerator, divisor):
    return (abs(numerator) // divisor) * (1 if numerator >= 0 else -1)


def domain(multiplier, offset, divisor):
    assert multiplier > 0 and divisor > 0
    # Each step before Narrow is monotone. Both extrema must fit at
    # the multiplication itself as well as after adding the offset.
    for n in (I32_MIN, I32_MAX):
        product = multiplier * n
        assert I64_MIN <= product <= I64_MAX
        assert I64_MIN <= product + offset <= I64_MAX

    # Truncation toward zero permits strictly more than (MIN - 1) * d
    # and strictly less than (MAX + 1) * d. Convert both ends to inclusive
    # integer bounds and use ceil(a / b) = -floor(-a / b) at the low end.
    low_num = divisor * (I32_MIN - 1) + 1
    high_num = divisor * (I32_MAX + 1) - 1
    low = max(I32_MIN, -((offset - low_num) // multiplier))
    high = min(I32_MAX, (high_num - offset) // multiplier)
    return low, high


def verify_cases(mode, values):
    multiplier, offset, divisor = values
    low, high = domain(*values)
    cases = json.loads((FIXTURES / (mode + ".gv.tests.json")).read_text())
    assert cases["schema"] == "give.tests.v1"

    def outcome(n):
        q = quotient(multiplier * n + offset, divisor)
        return {"value": str(q)} if I32_MIN <= q <= I32_MAX else {"failure": "Overflow"}

    for case in cases["cases"]:
        n = int(case["input"])
        assert I32_MIN <= n <= I32_MAX and outcome(n) == {k: v for k, v in case.items() if k != "input"}
    for n in (low - 1, low, high, high + 1):
        assert ("value" in outcome(n)) == (low <= n <= high)
    assert (int(cases["cases"][0]["input"]), int(cases["cases"][1]["input"]),
            int(cases["cases"][-2]["input"]), int(cases["cases"][-1]["input"])) == (
            low - 1, low, high, high + 1)
    return low, high


def evaluate(package, entry, number):
    """Small independent checked oracle for the mutation probe's supported ops."""
    bodies = plan(package, entry)

    def run(name, argument=None):
        slots = {}
        for a in bodies[name]:
            op = a["name"]
            args = [slots[i] for i in a["inputs"]]
            if op == "Parameter": value = argument
            elif op == "Const": value = a["literal"]
            elif op == "Const64": value = args[0] * (1 << 32) + args[1]
            elif op == "Record": value = args[0]
            elif op == "Field.0": value = args[0]
            elif op == "Widen": value = args[0]
            elif op == "Mul": value = args[0] * args[1]
            elif op == "Add": value = args[0] + args[1]
            elif op == "Div": value = quotient(args[0], args[1])
            elif op == "Narrow":
                assert I32_MIN <= args[0] <= I32_MAX
                value = args[0]
            elif op.startswith("call."): value = run(op[5:], args[0] if args else None)
            else: raise AssertionError("unsupported oracle operation " + op)
            if a["type"] == "long":
                assert I64_MIN <= value <= I64_MAX
            slots[a["id"]] = value
        return slots[len(slots)]

    return run(entry, number)


def main():
    if not __debug__:
        raise RuntimeError("Run without -O to enable graph and range checks")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", type=Path,
                        default=ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll")
    args = parser.parse_args()
    library = args.library.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="thermal-range-") as scratch:
        module = Path(scratch) / "ThermalUnits.module.json"
        module.write_bytes(invoke(library, "pack", "ThermalUnits", FIXTURES / "ThermalUnits.gv"))
        pin = hashlib.sha256(module.read_bytes()).hexdigest()
        assert pin == "0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9"
        results = {}
        original = (FIXTURES / "ThermalUnits.gv").read_text()
        changed = original.replace("Nine = 9L", "Nine = 10L")
        assert changed != original
        edit = Path(scratch) / "ThermalUnits.gv"
        edit.write_text(changed)
        edit.with_suffix(".gv.json").write_bytes((FIXTURES / "ThermalUnits.gv.json").read_bytes())
        for mode in ("Reading", "Difference"):
            caller = FIXTURES / (mode + ".gv")
            entry = mode + "NominalClient.main"
            source = invoke(library, "package", "--entry", entry,
                            FIXTURES / "ThermalUnits.gv", caller)
            sealed = invoke(library, "package", "--entry", entry,
                            "--module", module, pin, caller)
            assert source == sealed, mode + " source/pin mismatch"
            values = recognize(json.loads(source), mode)
            results[mode] = verify_cases(mode, values)
            altered = invoke(library, "package", "--entry", entry, edit, caller)
            try:
                recognize(json.loads(altered), mode)
            except AssertionError:
                pass
            else:
                raise AssertionError("accepted changed multiplier")
        assert results == {"Reading": (-1193046649, 1193046293),
                           "Difference": (-1193046471, 1193046471)}
        moved = original.replace(
            "var numerator = Nine * Widen(reading.amount) + FahrenheitZero;\n    return Narrow(numerator / Five);",
            "var numerator = Nine * Widen(reading.amount);\n    return Narrow(numerator / Five + FahrenheitZero / Five);")
        assert moved != original
        edit.write_text(moved)
        altered = json.loads(invoke(library, "package", "--entry", "ReadingNominalClient.main",
                                    edit, FIXTURES / "Reading.gv"))
        try:
            recognize(altered, "Reading")
        except AssertionError:
            pass
        else:
            raise AssertionError("accepted offset moved after division")
        baseline = json.loads(invoke(library, "package", "--entry", "ReadingNominalClient.main",
                                     FIXTURES / "ThermalUnits.gv", FIXTURES / "Reading.gv"))
        assert evaluate(baseline, "ReadingNominalClient.main", -1) == 318
        assert evaluate(altered, "ReadingNominalClient.main", -1) == 319
        bad_pin = ("0" if pin[0] != "0" else "1") + pin[1:]
        rejected = subprocess.run(["dotnet", str(library), "package", "--entry",
                                   "ReadingNominalClient.main", "--module", str(module), bad_pin,
                                   str(FIXTURES / "Reading.gv")], cwd=ROOT, input=b"",
                                  capture_output=True, timeout=30)
        assert rejected.returncode != 0 and not rejected.stdout
    print(json.dumps({"reading": results["Reading"], "difference": results["Difference"],
                      "offsetMutation": [318, 319], "sourcePin": "identical", "shape": "exact"}))


if __name__ == "__main__":
    main()
