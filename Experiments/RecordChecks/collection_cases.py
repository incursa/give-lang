# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run python3 -B Experiments/RecordChecks/collection_cases.py LIBRARY_DLL RUNNER_DLL.

Black-box v2 collection tests. Compile temporary projects, then send generated
bytes to RecordRunner. Expected values come from the fixtures, never the plan.
Each expected rejection requires exit 1, a diagnostic and empty stdout.
Only the CLI interpreter is exercised here, without CIL or JavaScript emission.
"""

import sys


def main():
    import json
    from pathlib import Path
    import struct
    import subprocess
    import tempfile

    if len(sys.argv) != 3:
        raise SystemExit("usage: collection_cases.py LIBRARY_DLL RUNNER_DLL")
    library, runner = sys.argv[1:]
    totals = {"compiled": 0, "compileRejections": 0, "evaluated": 0, "runnerRejections": 0}

    def invoke(name, command, data, reject, key):
        result = subprocess.run(["dotnet", *command], input=data, capture_output=True, timeout=30)
        if (result.returncode != int(reject) or bool(result.stderr) != reject
                or bool(result.stdout) == reject):
            raise AssertionError(f"{name}: exit {result.returncode}, stdout {result.stdout[:180]!r}, "
                                 f"stderr {result.stderr[:240]!r}")
        totals[key] += 1
        if not reject:
            return json.loads(result.stdout)

    def compile_case(expr, kind="indexed", *, locals_="", reject=False, profile=None):
        param = "bytes" if kind == "indexed" else "lines"
        profile = profile or ("segments" if param == "bytes" else "records")
        source.write_text(f"{kind} main({param} input) {{ {locals_} return {expr}; }}\n" + helpers,
                          encoding="utf-8")
        project.write_text(json.dumps(dict(schema="give.project.v2", profile=profile, source=source.name)),
                           encoding="utf-8")
        return invoke(expr, [library, "project-plan", project], b"", reject,
                      "compileRejections" if reject else "compiled")

    def check(name, plan, data, expected=None):
        wire.write_text(plan if isinstance(plan, str) else json.dumps(plan), encoding="utf-8")
        actual = invoke(name, [runner, wire, "-"], data, expected is None,
                        "runnerRejections" if expected is None else "evaluated")
        if actual != expected:
            raise AssertionError(f"{name}: expected {expected!r}, got {actual!r}")

    def packet(payload):
        return struct.pack("<I", len(payload)) + payload

    helpers = """
int Scale(int x) { return x * 1073741824; }
int Twice(int x) { var doubled = x + x; return doubled; }
int Reciprocal(int x) { return 1 / x; }
int Nonzero(int x) { return x; }
int Bad(int x) { return (x + 2147483647) - 2147483647; }
"""
    numbers = "Decode(input, Numbers.Int32)"
    with tempfile.TemporaryDirectory() as directory:
        source = Path(directory) / "Case.gv"
        project = source.with_suffix(".gv.json")
        wire = source.with_name("wire.json")

        # Multiplication wraps 4 to zero and 3 to a negative nonzero value.
        # The first row is valid so failures also test atomic stdout.
        for op, wrapped, pairs in (
            ("Map", ["0"], [["0", "1073741824"], ["1", "0"], ["2", "-1073741824"]]),
            ("Filter", ["4"], [["0", "1"], ["2", "3"]]),
        ):
            for prefix in ("", "Wrapping"):
                pipeline = f"{prefix}{op}({numbers}, Scale)"
                plan = compile_case(f"Sum(Widen({pipeline}))", "long")
                check("records " + prefix + op, plan, b"1\n4\n3\n", wrapped if prefix else None)
                plan = compile_case(f"Indexed({prefix}{op}(SumBytes(Segments(input, 1)), Scale))")
                check("segments " + prefix + op, plan, bytes([1, 4, 3]), pairs if prefix else None)
                if not prefix:
                    check("safe " + op, plan, bytes([1]), pairs[:1])

        for prefix in ("", "Wrapping"):
            plan = compile_case(f"Indexed({prefix}CountWhere(Segments(input, Twice((1 + 1))), Scale))")
            check(prefix + "CountWhere", plan, bytes([0, 1, 1, 0, 1, 4, 3, 4]),
                  [["0", "2"], ["1", "2"]] if prefix else None)
            check(prefix + "CountWhere safe", plan, bytes([0, 1, 1, 0]), [["0", "2"]])

        plan = compile_case(f"Sum(WrappingMap({numbers}, Reciprocal))", "long")
        check("wrapping still rejects division by zero", plan, b"1\n0\n")
        plan = compile_case(f"Sum(Widen(Take(Map({numbers}, Scale), Twice(n))))", "long",
                            locals_="var n = 1;")
        check("wide sum and dormant overflow", plan, b"1\n1\n4\n", ["2147483648"])
        plan = compile_case(f"Histogram({numbers}, Twice(n) + 1)", "counts", locals_="var n = (2 - 1);")
        check("computed bins", plan, b"0\n2\n2\n", ["1", "0", "2"])
        plan = compile_case(f"Sum(Map(WrappingFilter({numbers}, Scale), Scale))", "long")
        check("filtered overflow", plan, b"4\n1\n", ["1073741824"])
        check("checked after wrapping", plan, b"4\n3\n")
        stages = plan["stages"]
        check("invalid records arithmetic", dict(plan, stages=[stages[0], dict(stages[1], arithmetic="wrap")]),
              b"1\n")

        example = Path(__file__).resolve().parents[2] / "examples/segments/Packets.gv"
        plan = invoke("Packets.gv", [library, "project-plan", example], b"", False, "compiled")
        check("shipped packet example", plan, packet(b"x\xff\x01") + packet(b"x\x02\x03") + b"!",
              [["0", "256"], ["1", "5"]])

        plan = compile_case("Indexed(Widen(Take(Filter(SumBytes(Slice(Packets(input, Twice(8)), "
                            "n, Twice(n))), Nonzero), n)))", locals_="var n = 1;")
        data = packet(b"x\x00\x00") + packet(b"x\xff\x01y") + b"\xff"
        check("slice, original index and hidden tail", plan, data, [["1", "256"]])
        check("demanded short slice", plan, packet(b"xy"))
        check("still waiting after filter", plan, packet(bytes(3)) + b"\xff")
        lengths = compile_case("Indexed(Lengths(Packets(input, 256)))")
        check("unsigned LE32", lengths, packet(b"") + packet(bytes(256)), [["0", "0"], ["1", "256"]])
        for tail in (b"\x01", b"\x00\x00", b"\xff" * 3, b"\xff" * 4, packet(b"12")[:-1], packet(bytes(257))):
            check(f"bad packet {tail[:4]!r}", lengths, packet(b"x") + tail)
        plan = compile_case("Indexed(Lengths(Slice(Segments(input, 3), 3, 0)))")
        check("empty slice at end", plan, b"xyz", [["0", "0"]])
        check("demanded fixed tail", plan, b"xyz!")

        # Demand can suppress invalid data, never invalid plan structure.
        empty = compile_case("Indexed(Take(Map(CountWhere(Packets(input, 8), Scale), Scale), 0))")
        check("no header demanded", empty, b"\xff", [])
        for key, value in (
            ("predicateArithmetic", None), ("predicateArithmetic", "checked"),
            ("predicate", None), ("reduction", "lengths"), ("take", True),
            ("slice", {"offset": 7, "length": 2}), ("slice", {"offset": 1, "length": -1}),
            ("slice", {"offset": 2147483647, "length": 1}),
            ("stages", [dict(empty["stages"][0], arithmetic="unchecked-i32")]),
            ("contract", "Give.Segments.Packets.v2"), ("extra", 1),
        ):
            check(f"malformed {key} {value!s}"[:70], dict(empty, **{key: value}), b"")
        check("duplicate key", '{"width":8,' + json.dumps(empty)[1:], b"")
        check("extraneous arithmetic", dict(lengths, predicateArithmetic="checked-i32"), b"")

        items = "Lengths(Segments(input, 2))"
        for bad in ("Bad(1)", "1 / 0", "input", "Twice(1,2)", "0 - 1"):
            compile_case(f"Indexed(Take({items}, {bad}))", reject=True)
        for bad in ("Lengths(Packets(input, 0))", "Lengths(Segments(input, Bad(1)))",
                    "Lengths(Slice(Segments(input, 2), 1, 2))",
                    f"Map(Widen({items}), Twice)", f"Map(Take({items}, 1), Twice)"):
            compile_case(f"Indexed({bad})", reject=True)
        compile_case(f"Histogram(Widen({numbers}), 2)", "counts", reject=True)
        compile_case(f"Indexed({items})", profile="records", reject=True)
    print(json.dumps(dict(totals, passed=sum(totals.values())), sort_keys=True))


if __name__ == "__main__":
    main()
