# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Black-box regression against compiled Dialogue, then offline mutations."""
import json
import subprocess
import sys
from pathlib import Path

work, api, dll = map(Path, sys.argv[1:])
plan, trace = work / "plan.json", work / "trace.json"
cli = [sys.executable, Path(__file__).with_name("inspect_trace.py"), plan, api, trace]


def require(ok, reason):
    if not ok:
        sys.exit(reason)


def capture(answers, code):
    proc = subprocess.run(["dotnet", dll, "--trace"], input=answers, capture_output=True, text=True, timeout=15)
    require(proc.returncode == code, "Dialogue exit mismatch")
    return json.loads(proc.stderr)


def run(data, reason=None):
    trace.write_text(json.dumps(data), encoding="utf-8")
    proc = subprocess.run(cli, capture_output=True, text=True, timeout=15)
    require("HiddenName" not in proc.stdout + proc.stderr, "leaked callback data")
    if reason:
        require(proc.returncode == 1 and reason in proc.stderr and not proc.stdout, "missed " + reason)
    else:
        require(proc.returncode == 0, proc.stderr)
    return proc.stdout


good = capture("HiddenName\nBath\n", 0)
rows = run(good)
require(all(s in rows for s in ("ordered terminal", "independent read", "Conversation.msf:4:", "observed=6/6")),
        "missing joined callback")
print(rows, end="")
eof = run(capture("", 2))
require("status=eof" in eof and "failed=" in eof and eof.count("not observed") == 3, "wrong EOF evidence")

# Older v1 APIs have neither roots nor access. Verify the same trace using
# the original file shape, preserving the real compiler output on disk.
old = json.loads(api.read_text(encoding="utf-8"))
for export in old["exports"]:
    export.pop("roots", None)
    export.pop("access", None)
legacy = work / "legacy.json"
legacy.write_text(json.dumps(old), encoding="utf-8")
cli[3] = legacy
require(run(good) == rows, "legacy v1 output drift")
cli[3] = api

events = good["events"]
first = next(i for i, e in enumerate(events) if e["import"] == "WriteLine" and e["phase"] == "ok")
read = next(i for i, e in enumerate(events) if e["import"] == "ReadLine" and e["phase"] == "start")
swapped = events.copy()
swapped[first], swapped[read] = swapped[read], swapped[first]
run(dict(good, events=swapped), "bad sequence")
run(dict(good, events=[dict(e, sequence=i) for i, e in enumerate(swapped, 1)]), "successful predecessor")
run(dict(good, events=events[:-1]), "unfinished callback")
for field, value, reason in [("slot", True, "unknown callback"), ("import", "HiddenName", "unknown callback"),
                             ("value", "HiddenName", "invalid event fields"), ("phase", "lost", "invalid completion")]:
    run(dict(good, events=[{**events[0], field: value}, *events[1:]]), reason)
damaged = json.loads(plan.read_text(encoding="utf-8"))
next(s for s in damaged["exports"][0]["plan"]["steps"] if s["previous"])["previous"] = None
plan.write_text(json.dumps(damaged), encoding="utf-8")
run(good, "plan/API mismatch")
print("PASS real success and EOF, legacy v1, damaged sequence, resource order and malformed inputs")
