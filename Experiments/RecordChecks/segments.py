# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Black-box Give segment checks using only temporary files and Python's standard library.

Run python3 -B Experiments/RecordChecks/segments.py LIBRARY_DLL RECORDRUNNER_DLL.
Rejections must exit 1 with a diagnostic and no stdout, even after a valid prefix.
The oracle computes directly over bytes, independently of the generated graph.
Both project-plan and RecordRunner are invoked as separate .NET processes.
All fixtures are generated, with at most 1 MiB + 1 bytes of segment input.
These checks exercise the CLI interpreter only, without generated CIL or JS.
"""

from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
import tempfile


PROJECT = {"schema": "give.project.v1", "profile": "segments", "source": "Case.gv"}
SOURCE = """indexed main(bytes input) {
    var packets = Segments(input, 3);
    var totals = SumBytes(packets);
    return Indexed(totals);
}
"""
COUNT = """indexed main(bytes input) {
    var packets = Segments(input, 3);
    var counts = CountWhere(packets, High);
    var keep = Filter(counts, AtLeastTwo);
    var values = Map(keep, Twice);
    var first = Take(values, 2);
    return Indexed(first);
}
int High(int x) { if (x < 128) { return 0; } else { return -2; } }
int AtLeastTwo(int x) { if (x < 2) { return 0; } else { return -1; } }
int Twice(int x) { return x * 2; }
"""
OVERFLOW = """indexed main(bytes input) {
    var packets = Segments(input, 2);
    var totals = SumBytes(packets);
    var values = CheckedMap(totals, Push);
    return Indexed(values);
}
int Push(int x) { return x + 2147483647; }
"""
MIB = 1 << 20


def encode(value):
    return value if isinstance(value, bytes) else json.dumps(value, separators=(",", ":")).encode()


def wrap_i32(value):
    return (value + (1 << 31)) % (1 << 32) - (1 << 31)


def oracle(data, width, predicate=None, stages=(), take=None):
    pairs = []
    for offset in range(0, len(data), width):
        if len(pairs) == take:
            break
        chunk = data[offset:offset + width]
        if len(chunk) != width:
            raise ValueError("incomplete demanded segment")
        value = sum(chunk) if predicate is None else sum(predicate(b) != 0 for b in chunk)
        for kind, function in stages:
            result = function(value)
            if kind == "map":
                value = result
            elif not result:
                break
        else:
            pairs.append([str(offset // width), str(value)])
    return pairs


def check(library, runner, base):
    source = base / "Case.gv"
    project = base / "Case.gv.json"
    document = base / "segments.json"
    binary = base / "bytes.bin"
    counts = {"compiler": 0, "execution": 0, "rejected": 0}

    def invoke(label, command, reject, stdin=b""):
        p = subprocess.run(["dotnet", *command], input=stdin, capture_output=True, timeout=15)
        if reject:
            if p.returncode == 1 and p.stderr.strip() and not p.stdout:
                counts["rejected"] += 1
                return
        elif p.returncode == 0 and not p.stderr:
            return p.stdout
        raise AssertionError(f"{label}: exit={p.returncode}, stdout={p.stdout[:120]!r}, stderr={p.stderr[:300]!r}")

    def compile_plan(label, text=SOURCE, manifest=PROJECT, reject=False, direct=False):
        counts["compiler"] += 1
        source.write_bytes(text.encode() if isinstance(text, str) else text)
        project.write_bytes(encode(manifest))
        raw = invoke(label, [library, "project-plan", source if direct else project], reject)
        if not reject:
            return json.loads(raw)

    def execute(label, plan, data=b"", expected=None, pipe=False):
        counts["execution"] += 1
        document.write_bytes(encode(plan))
        if not pipe:
            binary.write_bytes(data)
        raw = invoke(label, [runner, document, "-" if pipe else binary], expected is None,
                     data if pipe else b"")
        if expected is not None and json.loads(raw) != expected:
            raise AssertionError(f"{label}: expected {str(expected)[:150]}, got {raw[:150]!r}")

    total = compile_plan("sum", direct=True)
    if total != {"schema": "give.segments.v1", "contract": "Give.Segments.Fixed.v1",
                 "ownership": "borrowed-call", "tail": "reject-demanded", "width": 3,
                 "reduction": "sumBytes", "predicate": None, "stages": [], "take": None,
                 "output": "indexed"}:
        raise AssertionError(f"Unexpected sum plan {total}")
    counted = compile_plan("count", COUNT)
    if counted["reduction"] != "countWhere" or counted["take"] != 2:
        raise AssertionError("Lost CountWhere or Take")
    data = bytes([0, 1, 127, 128, 255, 1, 0, 0, 0, 255, 128, 200, 99])
    stages = [("filter", lambda n: -1 if n >= 2 else 0), ("map", lambda n: n * 2)]
    for take in (0, 1, 2):
        text = COUNT.replace("Take(values, 2)", f"Take(values, {take})")
        plan = counted if take == 2 else compile_plan(f"source Take {take}", text)
        expected = oracle(data, 3, lambda b: b >= 128, stages, take)
        execute(f"take {take}", plan, data, expected, pipe=True)
    wrapped_predicate = compile_plan("wrapped predicate", COUNT.replace("return -2;", "return x * 1073741824;"))
    high = bytes([128, 130, 255, 128, 128, 128, 131, 131, 131])
    execute("predicate uses wrap", wrapped_predicate, high,
            oracle(high, 3, lambda b: wrap_i32(b << 30) if b >= 128 else 0, stages, 2))
    execute("tail after two survivors", dict(counted, take=3), data)
    execute("tail after filters", dict(counted, take=1), data[:3] + b"x")
    execute("empty", total, b"", [])
    execute("maximum take", dict(total, take=(1 << 31) - 1), b"abc", [["0", "294"]])
    execute("unsigned", total, data[:-1], oracle(data[:-1], 3))
    execute("short first", total, b"x")
    execute("short after output", total, b"abcdefg")
    execute("limit before tail", dict(total, take=1), b"abcx", oracle(b"abcx", 3, take=1))
    execute("max width", dict(total, width=MIB), b"\xff" * MIB, [["0", str(MIB * 255)]])
    execute("output cap", dict(total, width=1), bytes(MIB + 1))

    checked = compile_plan("checked", OVERFLOW)
    values = b"\x00\x00\xff\x01"
    execute("checked overflow", checked, values)
    execute("zero hides overflow", dict(checked, take=0), b"\xff\xffx", [])
    execute("take hides overflow", dict(checked, take=1), values, [["0", "2147483647"]])
    wrapped = compile_plan("wrapping", OVERFLOW.replace("CheckedMap", "Map"))
    execute("signed wrap", wrapped, values,
            oracle(values, 2, stages=[("map", lambda x: wrap_i32(x + 2147483647))]))

    # Checked stages after a false filter are dormant. A surviving item
    # with the same overflow must still abort without printing its prefix.
    filtered = OVERFLOW.replace("var values = CheckedMap(totals, Push);",
                                "var kept = Filter(totals, Zero); var values = CheckedMap(kept, Push);")
    filtered += "int Zero(int x) { if (x) { return 0; } else { return 1; } }"
    execute("false filter hides overflow", compile_plan("guarded map", filtered), values, [["0", "2147483647"]])
    checked_filter = compile_plan("checked filter", OVERFLOW.replace("CheckedMap", "CheckedFilter"))
    execute("checked filter failure", checked_filter, values)
    execute("checked filter keeps input", checked_filter, b"\0\0", [["0", "0"]])

    def chain(n):
        body = "var v0 = SumBytes(packets);\n"
        for i in range(1, n + 1):
            op = "Map" if i < n else "Filter"
            body += f"var v{i} = {op}(v{i-1}, Identity);\n"
        return (SOURCE.split("var totals")[0] + body + f"return Indexed(v{n}); }}\n"
                "int Identity(int n) { return n; }")

    last = compile_plan("32 stages", chain(32))
    execute("stage 32 filter", last, b"\0\0\0\1\2\3", [["1", "6"]])
    compile_plan("33 stages", chain(33), reject=True)

    for old, new in [
        ("input, 3", "input, 0"), ("input, 3", "input, 1048577"), ("input, 3", "input, -1"),
        ("input, 3", "input, input"), ("bytes input", "int input"), ("indexed main", "int main"),
        ("SumBytes(packets)", "CountWhere(packets, Unknown)"), ("SumBytes(packets)", "Map(packets, Missing)"),
        ("SumBytes(packets)", "SumBytes(input)"), ("SumBytes(packets)", "SumBytes(packets, 1)"),
        ("Indexed(totals)", "Indexed(packets)"), ("return Indexed", "var alias = SumBytes(totals); return Indexed"),
    ]:
        compile_plan(new, SOURCE.replace(old, new), reject=True)
    compile_plan("after Take", COUNT.replace("return Indexed(first)", "var more = Map(first, Twice); return Indexed(more)"), reject=True)
    compile_plan("negative Take", COUNT.replace("values, 2", "values, -1"), reject=True)
    compile_plan("bad predicate arity", COUNT.replace("High(int x)", "High(int x, int y)"), reject=True)
    compile_plan("reserved name", SOURCE + "int Indexed(int x) { return x; }", reject=True)
    compile_plan("invalid source encoding", b"\xff", reject=True)
    for field, value in [("schema", "give.project.v99"), ("profile", "segment"), ("unknown", True),
                         ("source", "Case.txt"), ("source", None), ("source", "nested/Case.gv")]:
        compile_plan(f"manifest {field}", manifest={**PROJECT, field: value}, reject=True)
    compile_plan("duplicate manifest key", manifest=b'{"profile":"segments",' + encode(PROJECT)[1:], reject=True)
    compile_plan("wrong adjacent source", manifest=dict(PROJECT, source="Other.gv"), direct=True, reject=True)
    compile_plan("oversize manifest", manifest=encode(PROJECT).ljust(16385), reject=True)

    # Malformed plans must be rejected even with no demand for input.
    stopped = dict(counted, take=0)
    for field in total:
        execute(f"missing {field}", {k: v for k, v in stopped.items() if k != field})
    for field, value in [
        ("schema", "give.segments.v99"), ("schema", "give.segments.v2"), ("contract", "Other"), ("ownership", "owned"),
        ("tail", "drop"), ("width", 0), ("width", MIB + 1), ("width", True), ("width", 1.5),
        ("reduction", "sumBytes"), ("predicate", None), ("stages", None), ("stages", [None]),
        ("stages", last["stages"] * 2), ("take", -1), ("take", 1 << 31), ("take", "1"),
        ("output", "values"), ("extra", 0),
    ]:
        execute(f"invalid {field}={str(value)[:20]}", {**stopped, field: value})
    for key, value in [("kind", "reduce"), ("arithmetic", "wrap"), ("body", None), ("extra", 42)]:
        mutant = deepcopy(stopped)
        mutant["stages"][0][key] = value
        execute(f"stage {key}", mutant)
    for rule in ("predicate", "stage"):
        # A well-formed unary host binding is a map, but cannot appear in
        # a segment plan. Keep the item structurally valid to isolate closure.
        capability = deepcopy(stopped)
        body = capability["predicate"] if rule == "predicate" else capability["stages"][0]["body"]
        graph = body["item"]["exports"][0]["plan"]
        graph["steps"] = graph["steps"][:2]
        graph["steps"][1]["activity"].update(form="apply", name="Host.Read", inputs=[1], literal=None)
        graph.update(result=2, roots=[2])
        execute(f"open {rule}", capability)
        for mutation in ("order", "type", "roots", "effect", "cycle", "missing", "extra"):
            mutant = deepcopy(stopped)
            body = mutant["predicate"] if rule == "predicate" else mutant["stages"][0]["body"]
            graph = body["item"]["exports"][0]["plan"]
            activity = graph["steps"][2]["activity"]
            if mutation == "order":
                body["order"] = "any"
            elif mutation == "type":
                body["input"] = "bytes"
            elif mutation == "roots":
                graph["roots"] = [1]
            elif mutation == "effect":
                activity["effect"] = "read"
            elif mutation == "cycle":
                activity["inputs"] = [1, 3]
            elif mutation == "missing":
                del activity["effect"]
            else:
                activity["extra"] = 1
            execute(f"{rule} {mutation}", mutant)
    execute("sum with predicate", dict(total, predicate=counted["predicate"]))
    execute("missing stage arithmetic", dict(stopped, stages=[{"kind": "map", "body": counted["predicate"]}]))
    execute("duplicate width", b'{"width":3,' + encode(total)[1:])
    execute("nested duplicate", encode(stopped).replace(b'"effect":', b'"effect":"pure","effect":', 1))
    execute("invalid JSON", b'{"schema":')
    execute("wrong root", b"[]")
    execute("exact document size", encode(total).ljust(3 * MIB), b"", [])
    execute("oversize document", encode(total).ljust(3 * MIB + 1))
    return counts


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("usage: segments.py LIBRARY_DLL RECORDRUNNER_DLL")
    with tempfile.TemporaryDirectory(prefix="give-segments-") as folder:
        print(json.dumps(check(sys.argv[1], sys.argv[2], Path(folder))))
