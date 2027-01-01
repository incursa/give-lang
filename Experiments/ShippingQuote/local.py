# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check quote values, identity and withdrawal using the kit's real local host."""
import argparse
from base64 import b64encode
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll"
CATALOG = json.loads((ROOT / "Editor/client/localRequests.json").read_bytes())
HOST, = (item for item in CATALOG if item["entry"] == "Counter.Quote")
TICKET = "9007199254740993"


def require(condition, note):
    if not condition:
        raise AssertionError(note)


def execute(request, commands, refused=False):
    response = subprocess.run(["dotnet", DLL, "--editor"], capture_output=True, timeout=20,
                              input=(json.dumps(request) + "\n" + commands).encode())
    if refused:
        require(response.returncode == 1 and not response.stdout, response.stdout)
        return []
    require(response.returncode == 0 and not response.stderr, response.stderr)
    rows = list(map(json.loads, response.stdout.splitlines()))
    for row in rows:
        require(row["entry"] == "Counter.Quote" and row["run"] == request["run"]
                and row["requestId"] == request["requestId"] and row["scenario"] == request["scenario"], row)
    return rows


def check(folder, version, price):
    inputs = {name: (folder / name).read_bytes() for name in (*HOST["files"], *version["pins"])}
    hashes = {name: sha256(data).hexdigest() for name, data in inputs.items()}
    require(hashes == {**HOST["files"], **version["pins"]}, folder)
    require(sha256((folder / "application.json").read_bytes()).hexdigest() == version["package"], folder)
    files = {name: b64encode(data).decode() for name, data in inputs.items()}
    outputs = {"standard": f"Available, {price} cents", "available": "Available, price skipped",
               "overflow": None, "local": "Available, 0 cents", "free": "Available, 0 cents", "missing": "Unavailable"}
    require(outputs.keys() == HOST["scenarios"].keys(), HOST["scenarios"])
    cases = [(key, False) for key in outputs] + [("standard", True)]
    for scenario, canceled in cases:
        calls = 0 if scenario == "local" else 1
        ticket = str(2**63 - 1) if canceled else TICKET
        request = dict(run=str(uuid4()), requestId=ticket, scenario=scenario, files=files)
        actions = "cancel\ndrain\n" if canceled else "release\n" if calls else ""
        ready, *views = execute(request, "start\n" + actions + "close\n")
        require(ready["package"] == version["package"] and ready["host"] == HOST["host"]
                and ready["operations"] == ["host.Counter.Rate"] and ready["canPublish"] is False, ready)
        site, = ready["sites"]
        source = inputs["Counter.gv"].decode()
        require(site["method"] == ready["entry"] and site["slot"] == 26 and site["file"] == "Counter.gv"
                and source[site["start"]:site["start"] + site["length"]] == "Rate(zone)", site)
        expected = None if canceled else outputs[scenario]
        final = "canceled" if canceled else "failed" if expected is None else "completed"
        stages = (["held"] if calls else []) + (["draining"] if canceled else []) + [final]
        require([row["stage"] for row in views] == stages, views)
        previous = []
        for row in views:
            require(row["events"][:len(previous)] == previous and not row["truncated"], row)
            require(row["writes"] == 0 and row["publication"] is None and row["calls"] == calls, row)
            require(row["finished"] == (row is views[-1]), row)
            require(row["result"] == (expected if row["finished"] else None), row)
            previous = row["events"]
        phases = [e["phase"] for e in previous]
        require(phases.count("pending") == calls and phases[-1] == final, phases)
        if canceled:
            require(phases.index("cancel-requested") < phases.index("settled"), phases)

    seed = dict(run=str(uuid4()), requestId=TICKET, scenario="standard", files=files)
    wrong = [dict(seed, requestId=value) for value in (9007199254740993, "0", "17 ", "+17", "017", str(2**63))]
    wrong += [dict(seed, scenario="submit"), dict(seed, canPublish=True), dict(seed, entry="Fulfillment.Api.Submit"),
              dict(seed, files={}), dict(seed, run="abc")]
    for name, data in inputs.items():
        wrong.append(dict(seed, files={**files, name: b64encode(data + b" ").decode()}))
    for request in wrong:
        execute(request, "start\nrelease\n", refused=True)
    return len(cases), len(wrong)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--plans", type=Path, required=True, help="Output of check.py")
    plans = parser.parse_args().plans
    rows = [check(plans / name, version, price)
            for name, version, price in zip(("initial", "edited"), HOST["versions"], (34, 51), strict=True)]
    print(f"PASS {sum(r[0] for r in rows)} local quotes, {sum(r[1] for r in rows)} refused requests, zero writes")
