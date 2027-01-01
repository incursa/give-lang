# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the public application linker and reader with real libraries and pinned bodies."""
from pathlib import Path
from tempfile import TemporaryDirectory
import hashlib
import json
import subprocess

ROOT = Path(__file__).resolve().parents[1]
LIBRARY = ROOT / "Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "RecordRunner/bin/Release/net10.0/RecordRunner.dll"


def cli(tool, *args, data=b"", reject=False):
    p = subprocess.run(["dotnet", tool, *args], input=data, capture_output=True, timeout=45)
    if reject:
        if p.returncode != 1 or p.stdout or not p.stderr:
            raise AssertionError((args, p.returncode, p.stdout[:100], p.stderr))
        return p.stderr.decode()
    if p.returncode or p.stderr:
        raise AssertionError((args, p.returncode, p.stderr))
    return json.loads(p.stdout)


def check(condition):
    if not condition:
        raise AssertionError("Unexpected composition result")


with TemporaryDirectory(prefix="give application ") as directory:
    folder = Path(directory)
    path = folder / "application.json"
    source = ROOT / "DecimalPipeline/Application.json"
    doc = cli(LIBRARY, "compose", source)
    check(doc["schema"] == "give.composition.v1" and len(doc["parts"]) == 4)
    path.write_text(json.dumps(doc))
    check(cli(RUNNER, "--run-entry", path, "Api.Total", "-", data=b"1.345") == "1.445")
    check(cli(RUNNER, "--run-entry", path, "Api.Normalize", "-", data=b"1.345") == "1.345")
    check(set(cli(RUNNER, "--inspect-entry", path, "Api.Normalize")["parts"]) ==
          {"Money.Parse", "Money.Format"})
    check("Money.Parse" in cli(RUNNER, "--run-entry", path, "Api.Total", "-", data=b"x", reject=True))
    cli(RUNNER, "--inspect-entry", path, "Api.Missing", reject=True)

    parts = []
    for part in doc["parts"]:
        raw = json.dumps(part["plan"]).encode()
        file = folder / (part["name"] + ".json")
        file.write_bytes(raw)
        parts.append(dict(name=part["name"], plan=file.name, sha256=hashlib.sha256(raw).hexdigest()))
    routes = [dict(name=f"Api.Route{i}", calls=["Money.Parse", "Money.Format"]) for i in range(100)]

    def compose(bodies, entries, reject=True):
        path.write_text(json.dumps(dict(schema="give.application.v1", parts=bodies, entries=entries)))
        return cli(LIBRARY, "compose", path, reject=reject)

    shared = compose(parts, routes, False)
    check(len(shared["entries"]) == 100 and len(shared["parts"]) == 4)
    path.write_text(json.dumps(shared))
    check(cli(RUNNER, "--run-entry", path, "Api.Route99", "-", data=b"1.345") == "1.345")
    compose(parts + parts[:1], routes)
    compose(parts, routes + routes[:1])
    compose(parts, routes + [dict(name="Api.Invalid", calls=["Money.Parse", "Money.Parse"])])
    compose([None], routes)
    compose([dict(parts[0], source="ignored.gv")], routes)
    # Pin checking also covers a supplied body outside the selected entry.
    file = folder / next(p["plan"] for p in parts if p["name"] == "Money.Fee")
    file.write_bytes(file.read_bytes() + b" ")
    check("pin" in compose(parts, routes).lower())

print("PASS application CLI, 100 routes, shared precompiled parts and rejection controls")
