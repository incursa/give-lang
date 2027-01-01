# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""One explicitly named scalar plan per process, including full owned records."""
import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from preview import GIVE, HOST, MAX_TICK, ROOT, SOURCES, require, run

LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
NAME = "Lookup.Read"


def record(name, **fields):
    return dict(type=name, fields=fields)


def compile_plan(folder, name, source):
    path = folder / (name + ".gv")
    path.write_text("namespace Sample;\n" + source)
    project = folder / (name + ".gv.json")
    project.write_text(json.dumps(dict(schema="give.project.v3", source=path.name)))
    target = folder / (name + ".json")
    target.write_bytes(run("dotnet", LIB, "project-plan", project))
    return target


def frame(i, *args, entry=NAME):
    return json.dumps(dict(id=str(i), entry=entry, args=args), separators=(",", ":")).encode()


def replies(plan, rows, *options, cli=False):
    data = b"\n".join(rows)  # Deliberately end the last frame at EOF.
    command = [GIVE, "serve"] if cli else ["dotnet", HOST, "--serve"]
    out = run(*command, plan, "--scalar", NAME, *options, data=data)
    answers = [json.loads(line) for line in out.splitlines()]
    require(len(answers) == len(rows), (len(rows), answers[:3]))
    for a in answers:
        require(a["calls"] == [] and a["publication"] is None, a)
    return answers


def check(answer, value=None, failure=None):
    require(answer["value"] == value and answer["failure"] == failure, (answer, value, failure))


def linked(folder):
    module = folder / "time.json"
    module.write_bytes(run("dotnet", LIB, "pack", "Incursa.Time", SOURCES / "Periods.gv", SOURCES / "Instants.gv"))
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    plan = folder / "window.json"
    plan.write_bytes(run("dotnet", LIB, "link", module, pin, SOURCES / "Window.gv"))
    run("dotnet", LIB, "link", module, "0" * 64, SOURCES / "Window.gv", rejection=b"pin")
    run("dotnet", HOST, "--serve", plan, rejection=b"entry package")
    for args, message in [
        ([], b"Qualified.Name"), (["Wrong"], b"Qualified.Name"), (["Bad..Name"], b"Qualified.Name"),
        ([NAME, "--calendar"], b"providers"), ([NAME, "--proof-slots", "0"], b"proof"),
        ([NAME, "--call-limit", "1"], b"call"), ([NAME, "--result-bytes", "0"], b"--result-bytes")
    ]:
        run("dotnet", HOST, "--serve", plan, "--scalar", *args, data=frame(0, "5"), rejection=message)

    def instant(n):
        return record("Instant", ticks=str(n))

    values = [-1, MAX_TICK, MAX_TICK - 100, 0] + list(range(258))
    for mode in [[], ["--checked"]]:
        answers = replies(plan, [frame(i, str(n)) for i, n in enumerate(values)], "--workers", "4", *mode,
                          cli=not mode)
        require(sorted(int(a["id"]) for a in answers) == list(range(len(values))), "response id mismatch")
        for answer in answers:
            n = values[int(answer["id"])]
            if 0 <= n <= MAX_TICK - 100:
                check(answer, record("Period", start=instant(n), end=instant(n + 100)))
            else:
                check(answer, failure="Contract")
    rows = [frame(0, "0", entry="Incursa.Time.FromTicks"), frame(1), frame(2, "0", "1")]
    rows += [frame(i + 3, n) for i, n in enumerate([None, 2, False, "1\u0000", "1.5", str(2**63), "1 "])]
    for answer in replies(plan, rows):
        check(answer, failure="InvalidRequest")
    for bad in [b"x" * 257, b"\xff", b"null", b'{"entry":"Lookup.Read"}']:
        first, second = replies(plan, [bad, frame(2, "7")], "--frame-bytes", "256")
        check(first, failure="InvalidRequest")
        check(second, record("Period", start=instant(7), end=instant(107)))


def transport(folder):
    plan = compile_plan(folder, "Identity", """
        public record Parsed { bool ok; long value; string encoded; bytes payload; lines labels; int sign; }
        public Parsed main(Parsed item) { return item; }
    """)
    item = record("Parsed", ok=True, value=str(-(2**63)), encoded="A\n😀", payload="AP8=",
                  labels=["one", "two\r\n", ""], sign="-1")
    valid = frame(0, item)
    require(json.loads(run("dotnet", RUNNER, plan, "-", data=json.dumps(item).encode())) == item, "CLI")
    wrong = [dict(item, type="Other"), dict(item, fields={}), dict(item, extra=True)]
    wrong += [record("Parsed", **{**item["fields"], key: value}) for key, value in
              [("value", 4), ("sign", str(2**31)), ("payload", "?!"), ("labels", ["one", None]),
               ("ok", "1"), ("ok", None), ("encoded", False), ("extra", 1)]]
    invalid = [frame(i + 1, value) for i, value in enumerate(wrong)]
    invalid += [valid.replace(b'"ok":true', b'"ok":false,"ok":true'),
                valid.replace(b'"id":"0"', b'"id":"1","id":"0"')]
    for mode in [[], ["--checked"]]:
        answers = replies(plan, [*invalid, valid], *mode)
        for answer in answers[:-1]:
            check(answer, failure="InvalidRequest")
        check(answers[-1], item)
        require(list(answers[-1]["value"]["fields"]) == list(item["fields"]), "field order")

    plan = compile_plan(folder, "Lookup", """
        public record Label { bool ok; long value; string encoded; }
        public Label main(string input) { return Label(true, Widen(-1), input); }
    """)
    value = record("Label", ok=True, value="-1", encoded="A\n")
    limit = len(json.dumps(value, separators=(",", ":")).encode())
    for mode in [[], ["--checked"]]:
        big, exact = replies(plan, [frame(0, "x" * 100000), frame(1, "A\n")],
                             "--result-bytes", str(limit), *mode)
        check(big, failure="ResultLimit")
        check(exact, value)
        small, = replies(plan, [frame(0, "A\n")], "--result-bytes", str(limit - 1), *mode)
        check(small, failure="ResultLimit")


def demand(folder):
    deep = "".join(f"public record R{i}{{" + ("lines" if i == 0 else f"R{i-1}") + " x;}" for i in range(32))
    data = ["first", "last"]
    for i in range(32):
        data = record(f"R{i}", x=data)
    plan = compile_plan(folder, "Deep", deep + "public R31 main(R31 a){return a;}")
    check(replies(plan, [frame(1, data)])[0], data)
    plan = compile_plan(folder, "Nullary", "public record Box{int n;} public Box main(){return Box(2);}")
    good, bad = replies(plan, [frame(1), frame(2, None)])
    check(good, record("Box", n="2"))
    check(bad, failure="InvalidRequest")
    plan = compile_plan(folder, "Full", """
        public record Row { int first; int last; }
        public Row main(int n) { return Row(n + 1, 6 / n); }
    """)
    loop = folder / "savings.json"
    loop.write_bytes(run("dotnet", LIB, "project-plan", ROOT / "examples/learn/Savings.gv.json"))
    for mode in [[], ["--checked"]]:
        zero, high, ok = replies(plan, [frame(1, "0"), frame(2, str(2**31 - 1)), frame(3, "2")], *mode)
        check(zero, failure="DivisionByZero")
        check(high, failure="Overflow")
        check(ok, record("Row", first="3", last="3"))
        high, ok = replies(loop, [frame(1, "2"), frame(2, "1")], "--iteration-limit", "1", *mode)
        check(high, failure="IterationLimit")
        check(ok, "5")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give owned records ") as name:
        linked(Path(name))
        transport(Path(name))
        demand(Path(name))
    print("PASS scalar routes, linked nested results, exact inputs, complete demand, limits and recovery")
