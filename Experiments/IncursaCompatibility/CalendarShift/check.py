# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the calendar compatibility checks with only this Give checkout and .NET 10."""
from argparse import ArgumentParser
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
ORACLE = "695739de869912d3616870f999d9517b771ccf8e4a7f5d79071a6dd5c2346260"
CORPUS = "d3c3cb1019dddf41386743fc4e94a36c84d228c0f3ce6d54c153d920fa5d021a"


def dotnet(*args, cwd=ROOT, data=b"", reject=False):
    hold = os.environ.get("GIVE_CHECK_HOLD")
    if hold and Path(hold).exists():
        raise SystemExit("Build and test hold active")
    result = subprocess.run(["dotnet", *args], cwd=cwd, input=data, capture_output=True,
                            env={**os.environ, "DOTNET_PROCESSOR_COUNT": "2"})
    if reject:
        if result.returncode == 1 and b"SHA-256" in result.stderr and not result.stdout:
            return
    elif result.returncode == 0:
        return result.stdout
    raise RuntimeError((args, result.returncode, result.stderr.decode(), result.stdout[:2000]))


def build(project, work, assembly=None):
    dotnet("build", project, "-c", "Release", "-m:2", "-nr:false", "--artifacts-path", work,
           f"-p:RestoreSources={work / 'offline'}", "-p:NuGetAudit=false")
    return work / "bin" / project.stem / "release" / ((assembly or project.stem) + ".dll")


def package(work, compiler, caller):
    entries = ["Schedule.Apply", "Schedule.Built", "Schedule.Choose", "Schedule.Window"]
    command = [compiler, "package"]
    for entry in entries:
        command.extend(["--record-entry" if entry == "Schedule.Window" else "--entry", entry])
    sources = [HERE / "Gregorian.gv", HERE / "Units.gv"]
    wire = dotnet(*command, *sources, caller)
    if sorted(json.loads(wire)["exports"]) != entries:
        raise AssertionError("Unexpected application exports")

    modules = []
    for source in sources:
        module = work / (source.stem + ".json")
        payload = dotnet(compiler, "pack", "Incursa." + source.stem, source)
        module.write_bytes(payload)
        modules.extend(["--module", module, sha256(payload).hexdigest()])
    if wire != dotnet(*command, *modules, caller):
        raise AssertionError("Different executable bytes after module import")
    for i in range(2, len(modules), 3):
        bad = modules.copy()
        bad[i] = "0" * 64
        dotnet(*command, *bad, caller, reject=True)
    print("PASS source and two pinned modules agree, both wrong pins refused, package", sha256(wire).hexdigest())
    return wire


def replay(folder, cases, flags):
    frames = b"".join(json.dumps(row["request"]).encode() + b"\n" for row in cases)
    output = dotnet("RequestHost.dll", "--serve", "calendar.json", *flags, cwd=folder, data=frames)
    for case, line in zip(cases, output.splitlines(), strict=True):
        reply = json.loads(line)
        expected = dict(id=case["request"]["id"], value=case["value"], failure=case["failure"],
                        calls=[], publication=None)
        if expected["failure"]:
            reply.pop("detail", None)
        if reply != expected:
            raise AssertionError((flags, case, reply))


def loop_probe(work, compiler):
    # Exercise the minimized cross-namespace case with direct and pinned imports.
    unit = work / "A.gv"
    shutil.copyfile(HERE / "Probes/A.gv", unit)
    unit.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=unit.name)))
    caller = HERE / "Probes/B.gv"
    command = [compiler, "package", "--entry", "B.Roll"]
    direct = dotnet(*command, unit, caller)
    module = work / "A.json"
    module.write_bytes(dotnet(compiler, "pack", "A", unit))
    pin = sha256(module.read_bytes()).hexdigest()
    if direct != dotnet(*command, "--module", module, pin, caller):
        raise AssertionError("Different nested loop package after module import")
    return direct


def check(work, compare):
    (work / "offline").mkdir()
    if sha256((HERE / "Oracle.cs").read_bytes()).hexdigest() != ORACLE:
        raise AssertionError("C# oracle changed")
    rows = dotnet(build(HERE / "CalendarOracle.csproj", work))
    if sha256(rows).hexdigest() != CORPUS:
        raise AssertionError("Expected the pinned Incursa.Types reference corpus")
    cases = [json.loads(row) for row in rows.splitlines()]
    failures = sum(row["failure"] == "Contract" for row in cases)
    compiler = build(ROOT / "Experiments/Library/Library.csproj", work, "Monad.Library")
    variants = {"original": package(work, compiler, HERE / "Schedule.gv")}
    if compare:
        variants["nested"] = package(work, compiler, HERE / "Nested/Schedule.gv")
        probe = loop_probe(work, compiler)
    host = build(ROOT / "Experiments/RequestHost/RequestHost.csproj", work)
    service = work / "service"
    service.mkdir()
    for file in host.parent.iterdir():
        if file.suffix in (".dll", ".json", ".txt"):
            shutil.copyfile(file, service / file.name)
    shutil.rmtree(work / "bin")
    # Replay a known dormant path and the same calendar operation with a live input.
    built = cases[0]
    skip = next(row for row in cases if row["request"]["args"] == [False, "-1", "1024"])
    active = next(row for row in cases if row["request"]["args"] == [True, "0", "1024"])
    limited = [built, skip, dict(active, value=None, failure="IterationLimit")]
    for name, wire in variants.items():
        (service / "calendar.json").write_bytes(wire)
        for flags in (["--checked"], []):
            replay(service, cases, flags)
            replay(service, limited, [*flags, "--iteration-limit", "0"])
            print(f"PASS {name} {len(cases)} requests including {failures} contract failures and 3 extra quota controls",
                  "checked" if flags else "prepared")
    if compare:
        (service / "calendar.json").write_bytes(probe)
        controls = []
        for n in (-(2**31), -4, 0, 7, 2**31 - 5, 2**31 - 4, 2**31 - 1):
            request = dict(id=str(n), entry="B.Roll", args=[str(n)])
            overflow = n + 4 >= 2**31
            controls.append(dict(request=request, value=None if overflow else str(n + 4),
                                 failure="Overflow" if overflow else None))
        for flags in (["--checked"], []):
            replay(service, controls, flags)
            replay(service, [controls[3]], [*flags, "--iteration-limit", "6"])
            replay(service, [dict(controls[3], value=None, failure="IterationLimit")],
                   [*flags, "--iteration-limit", "5"])
        print("PASS seven nested loop probes and two quota controls in each mode")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--compare", action="store_true", help="also run the single-state nested loop")
    options = parser.parse_args()
    with TemporaryDirectory(dir=ROOT) as folder:
        check(Path(folder), options.compare)
