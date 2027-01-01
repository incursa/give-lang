# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Black-box Give block contract. Observe an old checkout or require a passing slice."""
import argparse
from dataclasses import dataclass
from itertools import product
import json
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
INPUTS = (-1, 0, 1, 3)
SLICES = ("control", "scope", "assign", "loop", "exit", "compose", "effects")
DIAGNOSTIC = re.compile(r"\((\d+),(\d+)\): error ((?:GV|MS)\d+):")


@dataclass(frozen=True)
class Case:
    group: str
    name: str
    body: str
    # One expected integer per input, or the identifier that must receive a diagnostic.
    expected: tuple | str
    helper: str = ""


def cases():
    yield Case("control", "regions", """
        serial a { var x = n; }
        par b { var y = x; }
        return y;
    """, INPUTS)
    yield Case("control", "nested-else", """
        if (n < 0) { return -1; }
        else { if (n == 0) { return 5; } else { return 12 / n; } }
    """, (-1, 5, 12, 4))
    yield Case("control", "saved-binding", """
        var s = 4;
        var before = s;
        for (var i = 0; i < n; i++) { s = s + 2; }
        return before * 10 + s;
    """, (44, 44, 46, 50))
    yield Case("control", "sibling-leak", """
        if (n == 0) { var hidden = n; return hidden; }
        else { return hidden; }
    """, "hidden")
    yield Case("control", "unused-invalid", "var ignored = unknown; return n;", "unknown")
    yield Case("control", "duplicate", "var x = n; var x = 3; return n;", "x")
    yield Case("scope", "empty", "{} { {} } return n;", INPUTS)
    yield Case("scope", "local-return", """
        var x = n;
        { var y = x + 2; { var z = y + 1; return z; } }
    """, (2, 3, 4, 6))
    yield Case("scope", "sibling-names", """
        if (n < 0) { var x = 3; return x; }
        else { var x = 4; return x; }
    """, (3, 4, 4, 4))
    yield Case("scope", "sibling-blocks", """
        { var unused = 1 / 0; }
        { var unused = n; return unused; }
    """, INPUTS)
    yield Case("scope", "escape", "{ var local = 2; } return local;", "local")
    yield Case("scope", "use-too-early", "{ var x = later; var later = n; return x; }", "later")
    yield Case("scope", "hiding", "var x = 0; { var x = n; } return n;", "x")
    yield Case("scope", "dead-branch", """
        if (true) { return n; } else { { return missing; } }
    """, "missing")
    yield Case("assign", "alias", """
        var x = n;
        var before = x;
        { var delta = 4; x = x + delta; }
        return before * 10 + x;
    """, (-7, 4, 15, 37))
    yield Case("assign", "overwritten", "var x = 1 / 0; { x = n; } return x;", INPUTS)
    yield Case("assign", "branch-join", """
        var x = 8;
        if (n != 0) { x = 12 / n; }
        return x + 1;
    """, (-11, 9, 13, 5))
    yield Case("assign", "dormant-sibling", """
        var selected = 0;
        var spare = 0;
        if (n < 0) { selected = n; } else { selected = n + 1; spare = 1 / 0; }
        return selected;
    """, (-1, 1, 2, 4))
    yield Case("assign", "mixed-types", """
        var yes = false;
        var label = "no";
        if (n > 0) { yes = true; label = "yes"; }
        return if (yes) { Length(label) } else { 0 - Length(label) };
    """, (-2, -2, 3, 3))
    yield Case("assign", "unknown-write", "{ absent = n; } return n;", "absent")
    yield Case("loop", "two-locals", """
        var a = 0;
        var b = 1;
        for (var i = 0; i < n; i++) {
            var previous = a;
            a = b;
            b = previous + b;
        }
        return a * 10 + b;
    """, (1, 1, 11, 23))
    yield Case("loop", "inner-helper", """
        var s = 0;
        for (var i = 0; i < n; i++) { s = s + Row(i + 1); }
        return s;
    """, (0, 0, 1, 6), """
        int Row(int width) {
            var row = 0;
            for (var j = 0; j < width; j++) { row = row + 1; }
            return row;
        }
    """)
    yield Case("loop", "inner-direct", """
        var s = 0;
        for (var i = 0; i < n; i++) {
            for (var j = 0; j < i + 1; j++) { s = s + 1; }
        }
        return s;
    """, (0, 0, 1, 6))
    yield Case("loop", "loop-local-reset", """
        var s = 0;
        for (var i = 0; i < n; i++) {
            var row = 0;
            foreach (var byteValue in Utf8("AB")) { row = row + byteValue; }
            s = s + row;
        }
        return s;
    """, (0, 0, 131, 393))
    yield Case("loop", "index-escape", """
        var s = 0;
        for (var i = 0; i < n; i++) { s = s + 1; }
        return i;
    """, "i")
    yield Case("exit", "guard-return", """
        if (n == 0) { { return 100; } }
        return 12 / n;
    """, (-12, 100, 12, 4))
    yield Case("exit", "nearest", """
        var s = 0;
        for (var i = 0; i < n; i++) {
            for (var j = 0; j < 5; j++) {
                s = s + 1;
                if (j == 0) { { continue; } }
                if (j == 2) { { break; } }
                s = s + 10;
            }
            s = s + 100;
        }
        return s;
    """, (0, 0, 113, 339))
    yield Case("exit", "return-through-loops", """
        for (var i = 0; i < n; i++) {
            foreach (var item in Utf8("AB")) {
                if (item == 66) { return item + i; }
            }
        }
        return 12 / (n - 1);
    """, (-6, -12, 66, 66))
    for keyword in ("break", "continue"):
        yield Case("exit", keyword + "-outside", "{ " + keyword + "; } return n;", keyword)

    # Each wrapper invokes its body a known number of times. Substitute any
    # pair around the same update. Ignore neither the zero nor the second visit.
    wrappers = {
        "block": ("{ @ }", 1),
        "then": ("if (n >= 0) { @ }", lambda n: int(n >= 0)),
        "else": ("if (n >= 0) { } else { @ }", lambda n: int(n < 0)),
        "for": ("for (var indexN = 0; indexN < n; indexN++) { @ }", lambda n: max(0, n)),
        "each": ('foreach (var itemN in Utf8("ab")) { @ }', 2),
    }
    for outer, inner in product(wrappers, repeat=2):
        body = "var amount = n + 2; s = s + amount;"
        expected = [n + 2 for n in INPUTS]
        for depth, name in enumerate((inner, outer)):
            source, visits = wrappers[name]
            body = source.replace("N", str(depth)).replace("@", body)
            expected = [value * (visits(n) if callable(visits) else visits)
                        for value, n in zip(expected, INPUTS)]
        yield Case("compose", outer + "-" + inner, "var s = 0; " + body + " return s;", tuple(expected))

    yield Case("effects", "console-control", """
        if (n == 0) { Console.WriteLine("zero"); return 0; }
        else { Console.WriteLine(FormatInt(n)); return 0; }
    """, ("-1\n", "zero\n", "1\n", "3\n"))
    yield Case("effects", "guarded-output", """
        Console.WriteLine("start");
        { if (n == 0) { Console.WriteLine("zero"); return 0; } }
        Console.WriteLine(FormatInt(12 / n));
        return 0;
    """, ("start\n-12\n", "start\nzero\n", "start\n12\n", "start\n4\n"))
    yield Case("effects", "inner-write", """
        for (var i = 0; i < n; i++) {
            foreach (var item in Utf8("AB")) {
                Console.WriteLine(FormatInt(item + i));
                { break; }
            }
        }
        return 0;
    """, tuple("".join(f"{ord('A') + i}\n" for i in range(n)) for n in INPUTS))


def command(*args, data=b""):
    return subprocess.run(args, cwd=ROOT, input=data, capture_output=True, timeout=60)


def dll(project):
    name = "Monad.Library" if project == "Library" else project
    return ROOT / "Experiments" / project / "bin/Release/net10.0" / (name + ".dll")


def invoke(project, *args, data=b""):
    result = command("dotnet", dll(project), *args, data=data)
    if result.returncode or result.stderr:
        raise RuntimeError((project, args, result.returncode, result.stderr[:800]))
    return result.stdout


def standalone(path, console):
    values = []
    for n in INPUTS:
        raw = invoke("RecordRunner", path, "-", data=str(n).encode())
        values.append(raw.decode() if console else int(json.loads(raw)))
    return tuple(values)


def retained(path):
    data = "".join(json.dumps(dict(entry="Blocks.main", args=[str(n)], id=str(n))) + "\n" for n in INPUTS)
    for options in (["--checked"], []):
        rows = invoke("RequestHost", "--serve", path, "--workers", "2", *options, data=data.encode())
        values = {}
        for line in rows.splitlines():
            row = json.loads(line)
            if row["id"] in values or row["failure"] or row["calls"] or row["publication"] is not None:
                raise ValueError(row)
            values[row["id"]] = int(row["value"])
        if set(values) != set(map(str, INPUTS)):
            raise ValueError(values)
        yield tuple(values[str(n)] for n in INPUTS)


def check(case, folder, mode):
    console = case.group == "effects"
    imports = "import Give.Console;" if console else ""
    source = f"namespace Blocks;\n{imports}\npublic int main(int n) {{\n{case.body}\n}}\n{case.helper}\n"
    unit = folder / "Blocks.gv"
    unit.write_text(source, encoding="utf-8")
    result = command("dotnet", dll("Library"), mode, unit)
    negative = isinstance(case.expected, str)
    if result.returncode:
        match = DIAGNOSTIC.search(result.stderr.decode())
        if not match or result.returncode != 1 or result.stdout:
            raise RuntimeError((case.name, result.returncode, result.stderr[:400]))
        line, column, error = match.groups()
        if negative:
            # Syntax recovery at an opening brace cannot count as correct rejection.
            token = case.expected
            start = list(re.finditer(r"\b" + re.escape(token) + r"\b", source))
            marker = start[0 if case.name == "use-too-early" else -1].start()
            expected = source.count("\n", 0, marker) + 1, marker - source.rfind("\n", 0, marker)
            if expected == (int(line), int(column)):
                return None
        return f"{error} at {line},{column}"
    if negative:
        raise AssertionError((case.name, mode, "accepted invalid program"))
    plan = folder / "plan.json"
    plan.write_bytes(result.stdout)
    results = retained(plan) if mode == "package" else [standalone(plan, console)]
    for actual in results:
        if case.expected != actual:
            raise AssertionError((case.name, mode, actual, case.expected))
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--observe", action="store_true", help="Report unsupported forms without failing.")
    parser.add_argument("--only", choices=SLICES, action="append", help="Select a group. Repeat to combine.")
    args = parser.parse_args()
    for project in ("Library", "RecordRunner", "RequestHost"):
        subprocess.run(["dotnet", "build", ROOT / "Experiments" / project, "-c", "Release",
                        "-m:2", "-nr:false", "-v:q", "-p:NuGetAudit=false"], check=True, cwd=ROOT)
    gaps = []
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        (folder / "Blocks.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source="Blocks.gv")))
        for group in args.only or SLICES:
            group_cases = [case for case in cases() if case.group == group]
            passed = 0
            for case in group_cases:
                modes = ["project-plan"] if group == "effects" else ["project-plan", "package"]
                reasons = {mode: check(case, folder, mode) for mode in modes}
                misses = [f"{mode}: {reason}" for mode, reason in reasons.items() if reason]
                if misses:
                    gaps.append(case.name)
                    print("  OPEN", case.name, *misses)
                else:
                    passed += 1
            print(f"{group} {passed}/{len(group_cases)}")
    if gaps and not args.observe:
        raise SystemExit(f"{len(gaps)} open cases")
    print(f"{len(gaps)} open cases")


if __name__ == "__main__":
    main()
