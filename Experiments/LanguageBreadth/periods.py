# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check one immutable update in a linked CLI, retained service, model and JavaScript."""
import hashlib
from itertools import product
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
GIVE = ROOT / "give"
TIME = ROOT / "examples/periods"
MOVE = TIME / "Move.gv"
AGENDA = TIME / "Agenda.gv"
MAX = 3155378975999999999
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def run(*args, data=b"", failure=None):
    result = subprocess.run(args, cwd=ROOT, input=data, capture_output=True, timeout=120)
    if failure is None:
        require(result.returncode == 0, (args, result.stderr))
    else:
        require(result.returncode == 1 and failure in result.stderr and not result.stdout,
                (args, result.returncode, result.stderr))
    return result.stdout


def change(a, b, c):
    # Independent arithmetic, no Give helper or CLR integer overflow.
    end = c + b - a
    if not 0 <= a <= b <= MAX or not 0 <= c <= end <= MAX:
        return None
    overlap = max(0, min(b, end) - max(a, c))
    fields = dict(oldStart=a, oldEnd=b, newStart=c, newEnd=end, shared=overlap)
    return dict(type="Change", fields={name: str(value) for name, value in fields.items()})


def case(a, b, c):
    request = dict(type="Request", fields=dict(start=str(a), end=str(b), newStart=str(c)))
    return dict(input=request, expected=change(a, b, c))


def cli(folder, module, pin):
    # Window has exactly the same public result and imported type on both paths.
    window = TIME / "Window.gv"
    published = folder / "window.json"
    published.write_bytes(run(GIVE, "link", module, pin, window))
    period = json.loads(run(GIVE, "run-plan", published, "-", data=b"25"))
    require(period == dict(type="Period", fields=dict(
        start=dict(type="Instant", fields=dict(ticks="25")),
        end=dict(type="Instant", fields=dict(ticks="125")))), period)
    run(GIVE, "package", "--module", module, pin, window,
        failure=b"Window.gv(4,8): error GV4011: Public signatures cannot expose private or foreign type 'Period'.")

    plan = folder / "change.json"
    plan.write_bytes(run(GIVE, "link", module, pin, MOVE))
    two = folder / "Two.gv"
    original = MOVE.read_text()
    single = "return FromTicks(start, start + length);"
    require(original.count(single) == 1, "Missing update")
    two.write_text(original.replace(single, "var first = Period(Instant(start), original.end);\n"
                                           "    return FromTicks(first.start.ticks, start + length);"))
    (folder / "Two.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=two.name)))
    plan2 = folder / "intermediate.json"
    plan2.write_bytes(run("dotnet", LIB, "link", module, pin, two))

    for a, b, c in ((2, 5, 8), (2, 5, 4), (2, 5, 5), (2, 5, 0), (3, 3, 10), (0, MAX, 0),
                    (0, 1, MAX - 1), (0, 1, MAX), (0, 0, MAX), (2, 5, -1), (5, 2, 8),
                    (-1, 0, 0), (MAX, MAX + 1, 0), (2, 5, 2**63 - 1)):
        vector = case(a, b, c)
        for app, expected in ((plan, vector["expected"]), (plan2, vector["expected"] if c <= b else None)):
            data = json.dumps(vector["input"]).encode()
            result = run("dotnet", RUNNER, app, "-", data=data, failure=None if expected else b"requirement failed")
            if expected:
                require(json.loads(result) == expected, (a, b, c, result))
    return plan, plan2, two


def service(folder, module, pin, two):
    def package(*sources, failure=None):
        return run("dotnet", LIB, "package", "--module", module, pin, *sources, failure=failure)

    original = folder / "agenda.json"
    original.write_bytes(run(GIVE, "package", "--module", module, pin, MOVE, AGENDA))
    direct = run("dotnet", LIB, "package", TIME / "Instants.gv", MOVE, AGENDA, TIME / "Periods.gv")
    require(direct == original.read_bytes() == package(AGENDA, MOVE), "File order or binding changed the package")
    doc = json.loads(direct)
    require(doc["exports"] == ["Planner.Finish", "Planner.Shared"], "Unexpected host-visible API")
    require(doc["schema"] == "give.entries.v3", doc["schema"])
    for name in doc["exports"]:
        view = json.loads(run("dotnet", LIB, "inspect-route", original, name))
        require("Planner.Move" in view["dependencies"] and not view["requirements"], view)
        if name == "Planner.Finish":
            calls = [s for s in view["steps"] if s["name"] == "call.Planner.Move"]
            require(len(calls) == 1 and len(calls[0]["guards"]) == 1, calls)
        else:
            require("Planner.main" in view["dependencies"], view)
    # Non-builtin public types can flow between namespaces inside the package.
    # A private helper is visible only within its own namespace.
    caller = folder / "Caller.gv"
    source = """namespace Outside;
import Planner;
import Incursa.Time;
public long Inspect(long n) { return main(Request(2, 5, n)).newEnd; }
"""
    caller.write_text(source)
    public = folder / "public.json"
    public.write_bytes(package(MOVE, caller))
    caller.write_text(source.replace("main(Request(2, 5, n)).newEnd", "Move(FromTicks(2, 5), n).end.ticks"))
    package(MOVE, caller, failure=b"MS5106: Unknown data operation or helper 'Move'")
    caller.write_text(MOVE.read_text().replace("public record Change", "record Change"))
    package(caller, AGENDA, failure=b"GV4011: Public signatures cannot expose private or foreign type 'Change'")
    caller.write_text(AGENDA.read_text().replace("Move(original, newStart)", "Move(original, accept)"))
    package(MOVE, caller, failure=b"MS5108: Argument 2 of 'Move' expects long, got bool")
    run("dotnet", LIB, "package", "--module", module, "0" * 64, MOVE, AGENDA, failure=b"pin")

    listing, packed, restored = (folder / name for name in ("agenda.gasm", "agenda.gmb", "restored.json"))
    for source, target in ((original, listing), (listing, packed), (packed, restored)):
        run(GIVE, "model", "owned", source, target)
    require(restored.read_bytes() == direct.rstrip(b"\r\n"), "Restored service changed")
    intermediate = folder / "two.json"
    intermediate.write_bytes(package(two, AGENDA))
    return original, restored, intermediate, public


def requests(triples, intermediate=False):
    frames = [json.loads(line) for line in (TIME / "move.jsonl").read_text().splitlines()]
    for a, b, c in triples:
        args = list(map(str, (a, b, c)))
        for name, extra in (("Finish", [True]), ("Finish", [False]), ("Shared", [])):
            frames.append(dict(id=str(len(frames)), entry="Planner." + name, args=args + extra))

    expected = {}
    for item in frames:
        a, b, c = map(int, item["args"][:3])
        candidate = change(a, b, c)
        value = None
        if item["entry"] == "Planner.Finish" and item["args"][3] is False:
            if 0 <= a <= b <= MAX:
                value = str(b)
        elif candidate and not (intermediate and c > b):
            key = "newEnd" if item["entry"] == "Planner.Finish" else "shared"
            value = candidate["fields"][key]
        expected[item["id"]] = (value, None if value is not None else "Contract")
    for name, args in (("main", []), ("Move", []), ("Finish", ["2", "5", str(2**63), False])):
        key = "invalid-" + name
        frames.append(dict(id=key, entry="Planner." + name, args=args))
        expected[key] = (None, "InvalidRequest")
    return frames, expected


def replay(app, frames, expected, checked):
    data = b"".join(json.dumps(frame).encode() + b"\n" for frame in frames)
    raw = run("dotnet", HOST, "--serve", app, "--workers", "4", *(["--checked"] if checked else []), data=data)
    replies = [json.loads(line) for line in raw.splitlines()]
    require(len(replies) == len(expected) and {r["id"] for r in replies} == set(expected), "Missing or duplicate reply")
    for reply in replies:
        key = reply["id"]
        value, failure = expected[key]
        require(reply == dict(id=key, value=value, failure=failure, calls=[], publication=None),
                (app.name, key, value, failure, reply, checked))


def check(folder):
    module = folder / "time.json"
    module.write_bytes(run(GIVE, "pack", "Incursa.Time", TIME / "Instants.gv", TIME / "Periods.gv"))
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    require(pin == "704b19c4f8ab23ae25c839fa4b5ca59ca8a8345679780215f5be07182d340548", "Review the time module pin")
    plan, plan2, two = cli(folder, module, pin)
    original, restored, intermediate, public = service(folder, module, pin, two)
    # Include impossible dates whose arithmetic could overflow. Construction
    # checks the proposed first instant before demanding its calculated end.
    ticks = [-2**63, -1, 0, 1, 2, 4, 5, 8, MAX - 1, MAX, MAX + 1, 2**63 - 1]
    triples = list(product(ticks, repeat=3))
    vectors = folder / "vectors.json"
    vectors.write_text(json.dumps([case(*t) for t in triples]))
    print(run("node", Path(__file__).with_suffix(".cjs"), plan, plan2, vectors).decode().strip())
    sample = run(GIVE, "serve", original, "--checked", data=(TIME / "move.jsonl").read_bytes())
    require(len(sample.splitlines()) == 7, "Fresh host did not run the example")
    full = requests(triples)
    changed = requests(triples, True)
    for checked in (True, False):
        for app in (original, restored):
            replay(app, *full, checked)
        replay(intermediate, *changed, checked)
        replay(public, [dict(id="other", entry="Outside.Inspect", args=["8"])], {"other": ("11", None)}, checked)
    print(f"PASS simultaneous Period update, original values, {len(full[0])} service requests per form and mode, "
          "link and package visibility, unchanged module and independent model")


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="Move meeting ") as directory:
        check(Path(directory))
