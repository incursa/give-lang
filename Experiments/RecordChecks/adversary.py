# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise Give record projects through the public compiler CLI using generated local files.

Run with python3 -B Experiments/RecordChecks/adversary.py LIBRARY_DLL.
A rejection must report the expected diagnostic, exit 1 and produce no plan.
"""

import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

PROJECT = {"schema": "give.project.v1", "profile": "records", "source": "Case.gv"}
BODY = """long main(lines input) {
    var rows = Decode(input, Numbers.Int32);
    var out = Map(rows, F);
    return Sum(out);
}
"""
HELPER = "int F(int n) { return n * 2 + 1; }"
SUM = BODY + HELPER
HIST = SUM.replace("long main", "counts main").replace("Sum(out)", "Histogram(out, 3)")


def check(dll, folder):
    path = folder / "Case.gv.json"
    source = folder / PROJECT["source"]
    runs = 0

    def run(label, text=SUM, manifest=PROJECT, command="project-plan", error=None):
        nonlocal runs
        runs += 1
        source.write_bytes(text if isinstance(text, bytes) else text.encode())
        path.write_bytes(manifest if isinstance(manifest, bytes) else json.dumps(manifest).encode())
        result = subprocess.run(["dotnet", dll, command, path], capture_output=True, encoding="utf-8", timeout=8)
        if error is not None:
            if result.returncode == 1 and not result.stdout and re.search(error, result.stderr):
                return
        elif result.returncode == 0 and not result.stderr:
            return result.stdout.strip() if command == "project-check" else json.loads(result.stdout)
        raise AssertionError(f"{label} expected {error or 'success'}, exit {result.returncode}, "
                             f"stderr {result.stderr[:400]!r}, stdout {result.stdout[:120]!r}")

    # Check graph shape and helper precedence without using a renderer or running the pipeline.
    total = run("sum", "\ufeff" + SUM.replace("\n", "\r\n"))
    assert total["schema"] == "monad.pipeline.v1" and total["reduction"] == "sum"
    assert total["bins"] == 1 and total["filter"] is None
    assert total["decode"]["name"] == "Numbers.Int32" and total["range"]["order"] == "input"
    item = total["map"]["item"]["exports"][0]["plan"]
    assert item["result"] == 5 and item["roots"] == [5]
    activities = [step["activity"] for step in item["steps"]]
    assert [a["literal"] for a in activities] == [0, 2, None, 1, None]
    assert all(a["type"] == "int" and a["effect"] == "pure" for a in activities)
    assert [(a["name"], a["inputs"]) for a in activities] == [
        ("Parameter", []), ("Const", []), ("Mul", [1, 2]), ("Const", []), ("Add", [3, 4])]
    named = (HIST.replace("Numbers.Int32", "Http.Status")
             .replace("var out = Map(rows", "var width = 65536; var keep = Filter(rows, F); var out = Map(keep")
             .replace("out, 3", "out, width"))
    hist = run("shared helper", named)
    assert hist["reduction"] == "histogram" and hist["bins"] == 65536
    assert hist["decode"]["name"] == "Http.Status" and hist["filter"] and hist["filter"] == hist["map"]
    assert run("literal width", HIST)["bins"] == 3
    assert run("minimum width", HIST.replace("out, 3", "out, 1"))["bins"] == 1
    assert run("check", command="project-check") == "PASS records"

    # Substitute every occurrence when testing shadowing so the data path stays intact.
    for old, new in [("input", "Numbers"), ("input", "Map"), ("rows", "Decode"),
                     ("out", "Sum"), ("out", "F")]:
        run("shadow " + new, SUM.replace(old, new), error="GV1001")

    for old, new in [
        ("lines input", "bytes input"), ("long main", "serial long main"),
        ("long main", "counts main"), ("var out", "var rows"),
        ("Numbers.Int32", "Numbers.Other"), ("Numbers.Int32", "Int32"),
        ("Decode(input, Numbers.Int32)", "Map(input, F)"), ("Map(rows", "Map(input"),
        ("Map(rows, F)", "Map(rows, F(1))"), ("Map(rows, F)", "Map(rows, F.port)"),
        ("Map(rows, F)", "Map(rows, F, F)"), ("Map(rows, F)", "Map(rows + 1, F)"),
        ("var out", "var more = Decode(rows, Http.Status); var out"),
        ("return Sum(out);", "var x = Take(out, -1); return Sum(x);"),
        ("return Sum(out);", "var x = Take(out, 2147483648); return Sum(x);"),
        ("return Sum(out);", "var x = Take(out, 2); var y = Map(x, F); return Sum(y);"),
        ("return Sum(out);", "var x = Take(out, 1); var y = Take(x, 2); return Sum(y);"),
        ("Map(rows, F)", "Filter(rows, F)"), ("Sum(out)", "Sum(rows)"),
        ("Sum(out)", "Sum(out, 1)"), ("var rows", "var width = 2; var rows")
    ]:
        run(new, SUM.replace(old, new), error="GV1001")
    for count in (0, 1, 2147483647):
        prefix = SUM.replace("return Sum(out)", f"var prefix = Take(out, {count}); return Sum(prefix)")
        limited = run("take", prefix)
        assert limited["schema"] == "monad.pipeline.v2" and limited["take"] == count
    for count in (32, 33):
        chain = "var a0 = Map(rows, F);"
        chain += "".join(f"var a{i} = Filter(a{i-1}, F);" for i in range(1, count))
        chain = SUM.replace("var out = Map(rows, F);", chain).replace("Sum(out)", f"Sum(a{count-1})")
        result = run("stage bound", chain, error="GV1001" if count > 32 else None)
        if count == 32:
            assert len(result["stages"]) == 32 and result["take"] is None
    for width in ["0", "65537", "-1", "1 + 1", "rows", "2147483648"]:
        run("width " + width, HIST.replace("out, 3", "out, " + width), error="GV1001")

    # Long expressions parse normally. The record helper still has to fit one plan.
    def additions(count):
        return BODY + "int F(int x){ return x" + "+1" * count + "; }"

    long_plan = run("long helper", additions(127))["map"]["item"]["exports"][0]["plan"]
    assert len(long_plan["steps"]) == long_plan["result"] == 255
    run("oversized helper", additions(257),
        error=r"^Case\.gv\(6,280\): error MS5111: Data expansion exceeds 256 nodes\.")
    for helper, code in [
        ("int F(){ return 1; }", "GV1001"),
        ("text F(text n){ return n; }", "GV1001"),
        ("int F(int x){ return F(x); }", "MS5110"),
        ("int F(int x){ return 2147483648; }", "MS5116"),
        ("int F(int x){ return FormatInt(x); }", "MS5109"),
        ("int F(int x){ return Bad(x); }", "MS5106"),
        ("int F(int x){ return G(x); } int G(text t){ return 0; }", "MS5108"),
        ("int F(int x){ return G(); } int G(int t){ return t; }", "MS5107"),
        ("int F(int x){ return x + ; }", "MS2"),
        (HELPER + " int Bad(){ return missing; }", "MS5105"),
        (HELPER + " int Map(int x){ return x; }", "GV1001"),
        (HELPER + " int Http(int x){ return x; }", "GV1001"),
        (HELPER + " text Hidden(){ return ReadText(input.secret); }", "MS5200"),
        (HELPER + HELPER, "MS5103"),
        (HELPER + BODY, "GV1001")
    ]:
        run(helper, BODY + helper, error=code)
    # The helper starts at column 34 in UTF-16, after an astral character.
    missing = BODY.replace("Map(rows, F)", "Map(rows, /* 🧪 */ Unknown)").replace("\n", "\r\n")
    run("missing stage", missing, error=r"^Case\.gv\(3,34\): error GV1001: .*Unknown")
    run("missing main", HELPER, error="GV1001")
    run("untyped parameter", SUM.replace("lines input", "input"), error="MS2")
    run("stage is not a call", SUM.replace("Map(rows, F)", "rows"), error="GV1001")
    run("missing semicolon", SUM.replace("Sum(out);", "Sum(out)"), error="MS2")
    run("oversized source", SUM.encode().ljust(1_048_576 + 1), error="MS5299")
    run("wrong explicit profile", manifest=dict(PROJECT, profile="data"), command="project-check", error="MS51")
    text = "text main(text source){return source;}"
    profile = dict(PROJECT, profile="text")
    assert run("text profile", text, profile, "project-check") == "PASS text"
    run("text cannot emit pipeline", text, profile, error="MS5299")
    run("bad source encoding", b"//\xff", error="MS5299")
    for invalid in [
        dict(PROJECT, schema="give.project.v99"), dict(PROJECT, extra=True), dict(PROJECT, profile="auto"),
        dict(PROJECT, source=None), dict(PROJECT, source="./Case.gv"),
        {"schema": PROJECT["schema"], "source": PROJECT["source"]},
        b'{"profile":"records",' + json.dumps(PROJECT).encode()[1:], json.dumps(PROJECT).encode().ljust(16385)
    ]:
        run(str(invalid)[:100], manifest=invalid, error="MS5299")
    print(f"PASS {runs} Give records compiler adversarial checks")


if __name__ == "__main__":
    if len(sys.argv) != 2 or not __debug__:
        sys.exit("Expected LIBRARY_DLL and enabled assertions")
    scratch = Path(__file__).resolve().parents[2] / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch) as temporary:
        check(Path(sys.argv[1]).resolve(), Path(temporary))
