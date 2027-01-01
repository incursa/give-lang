# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run a real calendar client through the CLI, independent JS and retained service."""
import hashlib
import json
from pathlib import Path
from subprocess import run as execute
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
GIVE = ROOT / "give"
HERE = ROOT / "examples/reminders"
TIME = ROOT / "examples/periods"
LIBRARY = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
MAX_TICK = 3155378975999999999
LONG = 2**63 - 1
PIN = "704b19c4f8ab23ae25c839fa4b5ca59ca8a8345679780215f5be07182d340548"


def require(condition, detail):
    if not condition:
        raise AssertionError(detail)


def run(*args, data=b"", reject=None):
    result = execute(args, input=data, capture_output=True, cwd=ROOT, timeout=120)
    if reject:
        require(result.returncode and not result.stdout and reject in result.stderr,
                (args, reject, result.stderr[:1200]))
    else:
        require(result.returncode == 0, (args, result.stderr[:1200]))
    return result.stdout


def delays():
    # Construct valid inputs and independent tick counts. The handwritten
    # cases cover absence, mixed signs, duplicate lines and malformed text.
    for raw in ("", "  \t \r\n ", "\n\r\n\n"):
        yield raw, False, 0, 0
    for raw, ticks in (("PT0S", 0), ("PT1S", 10_000_000), ("P1D", 864_000_000_000),
                       (" PT1S \nPT1S\n", 10_000_000), ("PT1S\rPT1S", 10_000_000),
                       ("pt0.001s", 10_000), ("PT-1S", -10_000_000), ("PT-0.5S", -5_000_000),
                       ("PT1H-60M", 0), ("P-1DT25H", 36_000_000_000),
                       ("PT922337203685.477S", 9_223_372_036_854_770_000)):
        yield raw, True, 0, ticks
    for raw in ("P", "P1M", "PT", "PT1Q", "💡", "PT1S\nPT2S", "pt1s\nPT1S",
                "PT.1S", "PT1.1234S", "P1Y", "PT1M1M", "P" + "0"*128 + "D"):
        yield raw, True, 4, 0
    for raw in ("P999999999W", "PT922337203685.478S", "P" + "9"*100 + "D"):
        yield raw, True, 1, 0
    for minutes in (-34, -1, 0, 1, 20, 120):
        for milli in (0, 1, 10, 125, 900, 999):
            raw = f"PT{minutes}M1.{milli:03}S"
            ticks = ((minutes*60 + 1)*1000 + milli)*10_000
            yield raw, True, 0, ticks
            yield f"\t{raw}\n\n {raw} \r\n", True, 0, ticks


def parser(folder, cases):
    app = folder / "parts.json"
    app.write_bytes(run(GIVE, "compose", HERE / "Parts.json"))
    entry = "Reminders.ReadDelay"
    raw = json.loads(app.read_bytes())["parts"][0]["plan"]["body"]["exports"]
    functions = {f["name"]: [s["activity"] for s in f["plan"]["steps"]] for f in raw}
    main = functions["main"]
    by_name = {s["name"]: s for s in main}
    option, payload = [s for s in main if s["name"] == "OptionalValue"]
    supplied = option["inputs"][0]
    require(functions["DurationStep"] and option["type"] == "text" and payload["type"] == "long" and
            by_name["RecordError"]["guards"] == by_name["FoldBytes.DurationStep"]["guards"] ==
            payload["guards"] == [supplied] and payload["inputs"][0] > by_name["RecordError"]["id"],
            (option, payload, by_name["RecordError"]))
    for i, (text, supplied, error, ticks) in enumerate(cases):
        if i >= 30 and i % 12 != 0:
            continue
        command = [GIVE, "run-entry"] if i == 0 else ["dotnet", RUNNER, "--run-entry"]
        got = json.loads(run(*command, app, entry, "-", data=text.encode()))
        require(got == dict(type="Delay", fields=dict(supplied=supplied, error=str(error), ticks=str(ticks))),
                (text, got))
    values = [(raw, supplied, code, str(ticks)) for raw, supplied, code, ticks in cases]
    print(run("node", Path(__file__).with_suffix(".cjs"), app, data=json.dumps(values).encode()).decode().strip())
    return app


def status(supplied, code, ticks):
    if not supplied:
        return "off"
    if code:
        return f"error {code}"
    return "past" if ticks < 0 else "ready"


def requests(cases):
    for raw, supplied, code, ticks in cases:
        summary = status(supplied, code, ticks)
        yield "Preview", [raw], "cancel", "unused", summary, None, []
        yield "Schedule", [raw], "deny", "unused", "denied", None, ["Admit"]
        yield "Schedule", [raw], "cancel", "unused", None, "Cancelled", ["Admit"]
        if summary != "ready":
            yield "Schedule", [raw], "allow", "unused", summary, None, ["Admit"]
            continue
        for header in (None, "bad", str(LONG+1), "-1", "0", "25", "10000", str(MAX_TICK-10_000),
                       str(MAX_TICK), str(MAX_TICK+1), str(LONG)):
            if header in (None, "bad", str(LONG+1)):
                reason = "InvalidValue"
            elif not 0 <= int(header) <= MAX_TICK:
                reason = "Contract"
            else:
                due = int(header) + ticks
                reason = "Overflow" if due > LONG else "Contract" if due > MAX_TICK else None
            calls = ["Admit", "Header"]
            if reason:
                yield "Schedule", [raw], "allow", header, None, reason, calls
            else:
                yield "Schedule", [raw], "allow", header, "scheduled", None, calls + ["Publish"]
    # Invalid framing fails before admission, even for a denied request.
    for name, args, policy in (("Schedule", [5], "deny"), ("Preview", [], "allow"), ("ReadDelay", ["P1D"], "allow"),
                               ("Schedule", ["P1D"], "sometimes"), ("Schedule", [False], "cancel")):
        yield name, args, policy, "5", None, "InvalidRequest", []


def check_requests(plan, cases, late=False):
    delays_by_input = {text: ticks for text, _, _, ticks in cases}
    frames, expected = [], {}
    for name, args, policy, header, value, failure, calls in requests(cases):
        key = str(len(frames))
        frame = dict(id=key, entry="Calendar.Api." + name, args=args, policy=policy)
        if header is not None:
            frame["header"] = header
        frames.append(json.dumps(frame))
        publication = None
        if "Publish" in calls:
            if late:
                value, failure = None, "DivisionByZero"
            else:
                publication = str(int(header) + delays_by_input[args[0]])
        expected[key] = (value, failure, calls, publication)
    data = ("\n".join(frames) + "\n").encode()
    for mode in (["--checked"], []):
        for workers in (1, 4):
            output = run("dotnet", HOST, "--serve", plan, "--calendar", "--workers", str(workers), *mode, data=data)
            seen, commits = set(), set()
            for reply in map(json.loads, output.splitlines()):
                key = reply["id"]
                require(key in expected and key not in seen, reply)
                if workers == 1:
                    require(key == str(len(seen)), reply)
                seen.add(key)
                value, failure, calls, published = expected[key]
                receipt = reply["publication"]
                require((reply["value"], reply["failure"], reply["calls"]) == (value, failure, calls),
                        (mode, frames[int(key)], expected[key], reply))
                if published is None:
                    require(receipt is None, reply)
                else:
                    require(receipt and receipt["value"] == published and receipt["sequence"] not in commits, reply)
                    commits.add(receipt["sequence"])
            require(seen == set(expected) and commits == set(range(1, len(commits)+1)), (mode, workers))
    print(f"PASS {plan.name} · {len(expected)} requests per mode and worker count, {len(commits)} publications")


def service(folder, app, cases):
    module = folder / "time.json"
    module.write_bytes(run(GIVE, "pack", "Incursa.Time", TIME / "Instants.gv", TIME / "Periods.gv"))
    require(hashlib.sha256(module.read_bytes()).hexdigest() == PIN, "Period pin changed")
    service = folder / "schedule.json"
    source = HERE / "Schedule.gv"
    inputs = ["--library", app, "--module", module, PIN]
    service.write_bytes(run(GIVE, "package", *inputs, source))
    package = ["dotnet", LIBRARY, "package"]
    direct = run(*package, "--library", app, source, TIME / "Periods.gv", TIME / "Instants.gv")
    require(direct == service.read_bytes(), "source and sealed time library differ")
    run(*package, "--library", app, "--module", module, "0"*64, source, reject=b"pin")
    run(*package, "--module", module, PIN, source, reject=b"Reminders")
    info = json.loads(run(GIVE, "inspect-route", service, "Calendar.Api.Schedule"))
    steps = {s["name"].split(".")[-1]: s for s in info["steps"]}
    read, write = steps["Header"], steps["Publish"]
    require(len(info["scalarCalls"]) == 1 and info["scalarCalls"][0]["entry"] == "Reminders.ReadDelay" and
            len(steps["ReadDelay"]["guards"]) == 1 and read["guards"] == write["guards"] and
            len(read["guards"]) == 2 and write["previous"] == steps["Admit"]["slot"] and
            write["slot"] in info["completion"] and write["slot"] != info["result"],
            (info["scalarCalls"], read, write))
    # Same sources with a write acknowledged before the result fails.
    # The host discards the staged value in both modes.
    late = folder / "Late.gv"
    late.write_text(source.read_text().replace('"scheduled"', 'FormatInt(1 / Narrow(acknowledgement))'))
    broken = folder / "late.json"
    broken.write_bytes(run(*package, *inputs, late))
    app.unlink()
    module.unlink()
    saved = (HERE / "requests.jsonl").read_bytes()
    samples = list(map(json.loads, run(GIVE, "serve", service, "--calendar", data=saved).splitlines()))
    require([s["value"] or s["failure"] for s in samples] == [
        "ready", "off", "scheduled", "scheduled", "error 4", "past", "error 1", "InvalidValue", "Contract",
        "denied", "Cancelled"], samples)
    require([s["publication"]["value"] for s in samples if s["publication"]] == ["25", "10000025"], samples)
    run("dotnet", HOST, "--serve", service, data=saved.splitlines(keepends=True)[0], reject=b"host.Calendar.Api.Admit")
    check_requests(service, cases)
    check_requests(broken, cases, late=True)


def edits(folder):
    project = folder / "application.json"
    source = folder / "ReadDelay.gv"
    lib = folder / "Calendar.gv"
    lib.write_bytes((ROOT / "Experiments/TypesBcl/Calendar.gv").read_bytes())
    for path in (source, lib):
        path.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=path.name)))
    project.write_text((HERE / "Parts.json").read_text().replace("../../Experiments/TypesBcl/", ""))
    original = (HERE / "ReadDelay.gv").read_text()
    changed = original.replace("Distinct(entries)", "entries")
    require(original != changed, "duplicate edit")
    source.write_text(changed)
    edited = folder / "changed.json"
    edited.write_bytes(run("dotnet", LIBRARY, "compose", project))
    reply = run("dotnet", RUNNER, "--run-entry", edited, "Reminders.ReadDelay", "-", data=b"PT1S\nPT1S")
    require(json.loads(reply)["fields"] == dict(supplied=True,error="4",ticks="0"), reply)
    for before, after, reason in (("ParseDelay, NoReminder", "ParseDelay, Rejected", b"GV2013"),
                                  ("Accepted, Rejected", "Accepted, NoReminder", b"GV2013")):
        source.write_text(original.replace(before, after))
        run("dotnet", LIBRARY, "compose", project, reject=reason)
    source.write_text(original)
    manifest = project.read_text()
    for text, reason in ((manifest.replace('"parts"', '"ignored"'), b"'ignored'"),
                         (manifest.replace("{", '{"schema":"other",', 1), b"'schema'"),
                         (manifest.replace('"source":"ReadDelay.gv"', '"source":"/ReadDelay.gv"'), b"relative project")):
        project.write_text(text)
        run("dotnet", LIBRARY, "compose", project, reject=reason)


def main():
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="reminders.", dir=scratch) as path:
        folder = Path(path)
        cases = list(delays())
        app = parser(folder, cases)
        service(folder, app, cases)
        edits(folder)
    print("PASS absent, zero, repeated, rejected, ordered, failed after staging and cancelled reminders")


if __name__ == "__main__":
    main()
