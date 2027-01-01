# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross-check the mixed data CLI and real Wasm with independent Python outcomes."""

import argparse
import json
import re
from pathlib import Path
import subprocess
import tempfile

from fixtures import SEED, programs, units

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DATA = ROOT / "Experiments" / "Data"
TEXT = ROOT / "Experiments" / "Text"
CLI = ["dotnet", DATA / "bin" / "Release" / "net10.0" / "Monad.Data.dll"]
OLD = ["dotnet", TEXT / "bin" / "Release" / "net10.0" / "Monad.Text.dll"]
TERMINAL = {"ok", "failed", "blocked", "skipped", "canceled"}


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def run(args, data=b"", status=0):
    proc = subprocess.run(args, input=data, capture_output=True, timeout=60)
    require(proc.returncode == status, f"{args} exited {proc.returncode}, expected {status}. "
            f"stderr={proc.stderr[:500]!r}, stdout={proc.stdout[:300]!r}")
    if status == 1:
        require(not proc.stdout and proc.stderr.strip(), "Invalid input requires diagnostics and no output")
    return proc.stdout


def check_start(node, state, values):
    for predicate in node["guards"]:
        guard = abs(predicate)
        require(state.get(guard) == "ok" and (values[guard] != 0) == (predicate > 0),
                f"Started {node['id']} under unresolved or inactive guard {predicate}")
    for prior in node["after"]:
        require(state.get(prior) in ("ok", "skipped"), f"Started {node['id']} before success of {prior}")
    inputs = node["inputs"]
    if node["op"] == "Select":
        condition, yes, no = inputs
        require(state.get(condition) == "ok", "Selected before the predicate")
        inputs = [yes if values[condition] else no]
    require(all(state.get(i) == "ok" for i in inputs), f"Missing value at {node['id']}")


def clipped(text):
    if units(text) <= 100:
        return text
    prefix = text[:99]
    while units(prefix) > 99:
        prefix = prefix[:-1]
    return prefix + "…"


def check_report(graph, case, report):
    # Outcome and failure site come from the fixture. The compiled graph is
    # consulted only to check the internal consistency of the observed trace.
    require(report["success"] is (case.failure is None), "Wrong success status")
    require(report.get("result") == case.result,
            f"Expected {str(case.result)[:100]!r}, got {str(report.get('result'))[:100]!r}")
    nodes = {node["id"]: node for node in graph["nodes"]}
    result = graph["result"]
    events = report["events"]
    require(events[0]["kind"] == "input" and events[0]["id"] == 0 and events[0]["live"] == 1,
            "Expected one live input")
    require(events[0]["preview"] == clipped(case.text), "Wrong input preview")
    require(events[-1]["kind"] == "drain" and events[-1]["id"] == result and events[-1]["live"] == 0,
            "Expected final drain with zero live values")
    require(report["peakLive"] == max(e["live"] for e in events), "Incorrect peak live count")
    state, values, failures = {0: "ok"}, {}, []
    published, stops = False, set()
    for i, event in enumerate(events):
        kind, slot = event["kind"], event["id"]
        require(event["index"] == i and 0 <= event["live"] <= len(nodes) + 1, f"Bad event {i}")
        preview = event.get("preview")
        if preview is not None:
            require(units(preview) <= 100, f"Oversized preview {i}")
        if i == 0 or i == len(events) - 1:
            continue
        if kind == "publish":
            require(not published and slot == result and state.get(slot) == "ok" and event["live"] == 1,
                    "Invalid publication")
            require(case.result is not None and preview == clipped(case.result), "Wrong publication preview")
            published = True
            continue
        node = nodes[slot]
        if kind == "start":
            require(slot not in state, f"Repeated start at {slot}")
            if node["op"] == "ReadText" and not node["guards"] and not node["after"]:
                require(i == 1, "Ready supplier was not admitted before pure work")
            check_start(node, state, values)
            state[slot] = "started"
        elif kind == "cancel-request":
            require(node["op"] == "ReadText" and state.get(slot) == "started" and slot not in stops,
                    f"Unexpected cancellation request at {slot}")
            if case.result is not None:
                require(published, "Stop request before available result was published")
            stops.add(slot)
        else:
            require(kind in TERMINAL, f"Unknown transition {kind}")
            if kind in ("blocked", "skipped"):
                require(slot not in state, f"{kind} after start at {slot}")
            else:
                require(state.get(slot) == "started", f"{kind} without one start at {slot}")
            if kind == "ok":
                if node["kind"] == "int":
                    values[slot] = int(preview)
                    require(str(values[slot]) == preview, "Noncanonical integer preview")
                elif node["kind"] in ("bytes", "lines"):
                    require(re.fullmatch(r"[0-9]+ " + node["kind"], preview), "Exposed buffer contents")
            if kind == "failed":
                require(event.get("error"), "Missing failure reason")
                if case.result is not None:
                    require(published, "Expected publication before observing late failure")
                failures.append(node["op"])
            if kind == "canceled":
                require(slot in stops, "Cancellation without a request")
            state[slot] = kind
    require(all(state.get(i) in TERMINAL for i in nodes), "Drained with unfinished nodes")
    require(published == (case.result is not None), "Wrong publication count")
    require(failures == ([] if case.failure is None else [case.failure]), f"Wrong failures {failures}")
    reads = [state[i] for i, node in nodes.items() if node["op"] == "ReadText"]
    require(reads == ([] if case.read is None else [case.read]), f"Wrong provider settlement {reads}")
    require(len(stops) == int(case.read == "canceled"), "Unexpected provider cancellation")


def options(case):
    return {"rate": case.rate, "delay": case.delay, "fail": case.fail}


def run_cli(program, path, graph):
    for i, case in enumerate(program.cases):
        data = case.text.encode()
        args = [*CLI, "run", path, "--demand", "prefetch", "--rate", case.rate, "--delay", str(case.delay)]
        if case.fail:
            args.append("--fail")
        try:
            report = json.loads(run([*args, "--json"], data, 2 if case.failure else 0))
            check_report(graph, case, report)
            if program.legacy:
                require(run([*OLD, "run", path], data) == case.result.encode(), "Text host regression")
            if i == 0 and not case.failure:
                require(run(args, data) == case.result.encode(), "Wrong raw output")
        except (AssertionError, ValueError, KeyError, TypeError) as exc:
            raise AssertionError(f"{program.name} CLI case {i} input={case.text[:60]!r}: {exc}") from exc


def run_wasm(program, out, graph):
    payload = [{"text": case.text, "options": options(case)} for case in program.cases]
    raw = run(["node", HERE / "wasm.cjs", out], json.dumps(payload).encode())
    reports = json.loads(raw)
    require(len(reports) == len(payload), "Missing Wasm reports")
    for i, (case, report) in enumerate(zip(program.cases, reports)):
        try:
            check_report(graph, case, report)
        except (AssertionError, ValueError, KeyError, TypeError) as exc:
            raise AssertionError(f"{program.name} Wasm case {i} input={case.text[:60]!r}: {exc}") from exc


def reject_programs(root):
    invalid = [
        "text main(text s){var n=Count(s);var t=FormatInt(n);return t;}",
        "text main(text s){var x=FormatInt(s);return x;}",
        "text main(text s){var y=s+1;return s;}",
        "text main(text s){var n=Length(s);return n;}",
        "text main(text s){if(s){return s;}else{return s;}}",
        "text main(text s){var n=Length(s);if(n){return n;}else{return s;}}",
        "text main(text s){var x=ReadText(output.rate);return x;}",
        "text main(text s){var x=ReadText(s);return x;}",
        "text main(text s){var n=2147483648;var t=FormatInt(n);return t;}",
        "text main(text s){return s;} int Bad(int n){var y=Bad(n);return y;}",
        "text main(text s){return s;} text Bad(text n){var y=Length(n);return y;}",
        "text main(text s){var x0=Trim(s);" + "".join(
            f"var x{i}=Trim(x{i-1});" for i in range(1, 257)) + "return x256;}",
    ]
    for i, source in enumerate(invalid):
        path = root / f"bad-{i}.msf"
        path.write_text(source, encoding="utf-8")
        run([*CLI, "check", path], status=1)
    return len(invalid)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--no-build", action="store_true", help="Use the existing Release builds of Data and Text.")
    if not parser.parse_args().no_build:
        subprocess.run(["dotnet", "build", DATA / "Data.csproj", "-c", "Release", "-m:1"], check=True, timeout=180)
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    modules = cases = failures = legacy = 0
    with tempfile.TemporaryDirectory(dir=scratch, prefix="data-checks-") as directory:
        root = Path(directory)
        for program in programs():
            path = root / (program.name + ".msf")
            path.write_bytes(program.source.encode())
            out = root / program.name
            run([*CLI, "build", path, out])
            app = json.loads((out / "app.json").read_bytes())
            require(app["source"] == program.source, f"Wrong source in {program.name}")
            run_cli(program, path, app["graph"])
            run_wasm(program, out, app["graph"])
            modules += 1
            cases += len(program.cases)
            failures += sum(case.failure is not None for case in program.cases)
            legacy += len(program.cases) if program.legacy else 0
        invalid = reject_programs(root)
        for malformed in (b"\xc0\x80", b"\xed\xa0\x80", b"\xf0\x9f"):
            run([*CLI, "run", root / "identity.msf"], malformed, status=1)
    print(f"PASS seed={SEED} programs={modules} CLI+Wasm cases={cases} "
          f"runtime failures={failures} legacy comparisons={legacy} invalid programs={invalid} invalid streams=3")


if __name__ == "__main__":
    main()
