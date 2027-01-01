# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check one gated CIL trace and offline controls against compiler-produced plans."""
import json
import subprocess
import sys
from copy import deepcopy
from pathlib import Path

work, api_path, dll = map(Path, sys.argv[1:])
inspector = Path(__file__).with_name("inspect_trace.py")


def load(path):
    return json.loads(path.read_text(encoding="utf-8"))


def check(ok, message):
    if not ok:
        sys.exit(message)


def inspect(plan, api, trace, reason=None, export="AdvanceBoth"):
    command = [sys.executable, inspector]
    for name, obj in (("testplan", plan), ("testapi", api), ("testtrace", trace)):
        file = work / (name + ".json")
        file.write_text(json.dumps(obj), encoding="utf-8")
        command.append(file)
    proc = subprocess.run([*command, export], capture_output=True, text=True, timeout=10)
    if reason:
        check(proc.returncode == 1 and reason in proc.stderr and not proc.stdout,
              f"expected {reason}, got {proc.stdout} {proc.stderr}")
    else:
        check(proc.returncode == 0, proc.stderr)
    return proc.stdout


def events(order, export="AdvanceBoth", status="ok"):
    rows = []
    for slot, name, phase in order:
        rows.append(dict(sequence=len(rows) + 1, export=export, slot=slot, phase=phase, **{"import": name}))
    return dict(status=status, events=rows)


def pair(slot, name):
    return [(slot, name, "start"), (slot, name, "ok")]


plan = load(work / "cursors.json")
api = load(api_path)
proc = subprocess.run(["dotnet", dll, "--trace"], capture_output=True, text=True, timeout=20)
check(proc.returncode == 0 and proc.stdout.strip() == "left=4 right=8", "unexpected generated result")
trace = json.loads(proc.stderr)
rows = inspect(plan, api, trace)
check("groups=left,right predecessors=5,6" in rows and "observed=3/3" in rows, "missing joined access")
check([e["phase"] for e in trace["events"]] == ["start", "start", "ok", "ok", "start", "ok"],
      "expected overlapping moves and a later snapshot")
print(rows, end="")

# Both schedules are legal. Starting the snapshot before either predecessor
# settles is illegal, even if the other one has succeeded.
left, right, joint = pair(5, "AdvanceLeft"), pair(6, "AdvanceRight"), pair(7, "Snapshot")
for first, second in ((left, right), (right, left)):
    inspect(plan, api, events(first + second + joint))
    inspect(plan, api, events(first + [second[0], joint[0], second[1], joint[1]]), "successful predecessor")
    inspect(plan, api, events(first + joint), "successful predecessor")
inspect(plan, api, events(left + right), "missing successful root")
inspect(plan, api, events(left + [right[0], (6, "AdvanceRight", "failed")], status="failed"))
inspect(plan, api, events(left + [right[0], (6, "AdvanceRight", "failed")] + joint, status="failed"),
        "successful predecessor")

for target, key, value, reason in [
        ("plan", "roots", [5, 6, 7], "wrong plan roots"),
        ("step", "predecessors", [5], "plan/API mismatch"),
        ("step", "previous", 6, "plan/API mismatch"),
        ("api", "roots", [6], "wrong API roots"),
        ("api", "access", [], "wrong API access"),
        ("access", "predecessors", [6], "wrong API access"),
        ("access", "resource", "different", "wrong API access"),
        ("access", "groups", ["right"], "wrong API access"),
        ("contract", "groups", ["left", "left"], "invalid groups"),
        ("contract", "groups", ["right"], "plan/API mismatch")]:
    damaged_plan, damaged_api = deepcopy(plan), deepcopy(api)
    p = damaged_plan["exports"][0]["plan"]
    a = damaged_api["exports"][0]
    sections = dict(plan=p, step=p["steps"][-1], api=a, access=a["access"][-1], contract=a["clrImports"][-1])
    sections[target][key] = value
    inspect(damaged_plan, damaged_api, trace, reason)
inspect(dict(plan, schema="monad.computation.v1"), api, trace, "wrong schema")
inspect(plan, dict(api, schema="monadsharp.library.v1"), trace, "wrong schema")
inspect(dict(plan, schema="monad.computation.v1"), dict(api, schema="monadsharp.library.v1"), trace, "wrong schema for groups")

# The guarded snapshot may have been skipped. Slot 10 still owes successful
# settlement to both slots 6 and 7 across that missing joint occurrence.
plan, api = load(work / "guarded.json"), load(work / "guarded/api.json")
a, b, end = pair(6, "AdvanceLeft"), pair(7, "AdvanceRight"), pair(10, "AdvanceLeft")
rows = inspect(plan, api, events(a + b + end, "Continue"), export="Continue")
check("observed=3/4" in rows and "not observed" in rows, "expected missing guarded callback")
for first, second in ((a, b), (b, a)):
    inspect(plan, api, events(first + end + second, "Continue"), "successful predecessor", "Continue")
    inspect(plan, api, events(first + end, "Continue"), "successful predecessor", "Continue")
print("PASS real overlapping v2 trace, independent schedules, guarded joins, roots and access controls")
