# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Offline v22 acceptance for a monthly billing calculation."""
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
CALENDAR = HERE.parent / "CalendarShift"
CLIENT = HERE / "Client.gv"
ROUTE = "Subscriptions.main"
GREGORIAN = "7fa3ee3d93c50b5de79d6a7a2efcdc7c5197c3110b8a7353c411187d6ffef9fa"
ORACLE = "695739de869912d3616870f999d9517b771ccf8e4a7f5d79071a6dd5c2346260"
CASES = "74fac00f1a78da73c6e25b26e4c79437bcc2282884cb970d7658a28adeef5061"


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def dotnet(*args, cwd=ROOT, data=b"", reject=None):
    hold = os.environ.get("GIVE_CHECK_HOLD")
    if hold and Path(hold).exists():
        raise SystemExit("Build and test hold active")
    proc = subprocess.run(["dotnet", *args], input=data, capture_output=True, cwd=cwd,
                          env={**os.environ, "DOTNET_PROCESSOR_COUNT": "2"})
    if reject is None and proc.returncode == 0:
        return proc.stdout
    if reject and proc.returncode == 1 and not proc.stdout and reject in proc.stderr.decode():
        return
    raise RuntimeError((args, reject, proc.returncode, proc.stderr.decode(), proc.stdout[:1500]))


def build(project, work, assembly=None):
    dotnet("build", project, "-c", "Release", "-m:2", "-nr:false", "--artifacts-path", work,
           f"-p:RestoreSources={work / 'empty'}", "-p:NuGetAudit=false")
    return work / "bin" / project.stem / "release" / ((assembly or project.stem) + ".dll")


def digest(file):
    return sha256(file.read_bytes()).hexdigest()


def imports(files):
    return [arg for file in files for arg in ("--module", file, digest(file))]


def pack(compiler, folder, leaf):
    files = []
    declarations = [("Incursa.Gregorian", leaf), ("Billing.Cycles", HERE / "Cycles.gv"),
                    ("Billing.Statements", HERE / "Statements.gv")]
    for name, source in declarations:
        wire = dotnet(compiler, "pack", *imports(files), name, source)
        doc = json.loads(wire)
        require(doc["name"] == name, name)
        if files:
            direct = dict(name=declarations[len(files) - 1][0], sha256=digest(files[-1]))
            require(doc["schema"] == "give.module.v22" and doc["dependencies"] == [direct],
                    (name, "expected only the direct import", direct))
        file = folder / (name + ".json")
        file.write_bytes(wire)
        files.append(file)
    return files


def targets(compiler, files, client):
    *dependencies, root = files
    return [
        [compiler, "link", *imports(dependencies), root, digest(root), client],
        [compiler, "package", "--entry", ROUTE, *imports(reversed(files)), client],
    ]


def compile_app(compiler, checker, files, leaf):
    sources = [leaf, HERE / "Cycles.gv", HERE / "Statements.gv", CLIENT]
    direct = dotnet(checker, "source", *sources)
    retained = dotnet(compiler, "package", "--entry", ROUTE, *sources)
    scalar, package = (dotnet(*command) for command in targets(compiler, files, CLIENT))
    require(scalar == direct and json.loads(scalar)["schema"].startswith("give.scalar."),
            "Source and packed scalar plans differ or scalar fallback was used")
    require(package == retained and json.loads(package)["exports"] == [ROUTE],
            "Source and packed entries differ or unexpected exports")
    return {"scalar": scalar, "package": package}


def refusals(compiler, work, original, changed):
    leaf, cycles, statements = original
    new_leaf, new_cycles, _ = changed
    for files, error in [
        ([cycles, statements], "Missing pinned module 'Incursa.Gregorian'"),
        ([new_leaf, cycles, statements], "Stale pin for module 'Incursa.Gregorian'"),
        ([new_leaf, new_cycles, statements], "Stale pin for module 'Billing.Cycles'"),
    ]:
        for command in targets(compiler, files, CLIENT):
            dotnet(*command, reject=error)
    for command in targets(compiler, original, CLIENT):
        command[command.index(digest(leaf))] = "0" * 64
        dotnet(*command, reject="incorrect SHA-256 pin")
    dotnet(compiler, "package", "--entry", "Incursa.Gregorian.Shift", *imports(original), CLIENT,
           reject="inaccessible application entry")

    # Supplying the whole chain does not re-export either ancestor. Even an
    # explicit Gregorian import cannot expose its private helper.
    probe = work / "Client.gv"
    shutil.copyfile(CLIENT.with_suffix(".gv.json"), probe.with_suffix(".gv.json"))
    for expression, direct, hidden in [
        ("LastCoveredTick(opened)", False, "LastCoveredTick"),
        ("Shift(opened, 1)", False, "Shift"),
        ("FirstDay(0)", True, "FirstDay"),
        ("Shift(opened, 1)", True, None),
    ]:
        source = CLIENT.read_text().replace("GraceEnd(opened)", expression)
        if direct:
            source = source.replace("import Billing.Statements;", "import Billing.Statements;\nimport Incursa.Gregorian;")
        probe.write_text(source)
        for command in targets(compiler, original, probe):
            dotnet(*command, reject=f"Unknown data operation or helper '{hidden}'" if hidden else None)
    print("PASS missing, incorrect and stale pins, entry selection, transitive and private visibility")


def replay(service, label, models, cases):
    frames = bytearray()
    answers = []
    for i, case in enumerate(cases):
        frame = dict(id=str(i), entry=ROUTE, args=[case["opened"]])
        frames.extend(json.dumps(frame).encode() + b"\n")
        answers.append(dict(id=str(i), value=case["value"], failure=case["failure"], calls=[], publication=None))
    for kind, wire in models.items():
        (service / "app.json").write_bytes(wire)
        args = ["--scalar", ROUTE] if kind == "scalar" else []
        for mode in (["--checked"], []):
            output = dotnet("RequestHost.dll", "--serve", "app.json", *args, *mode, cwd=service, data=frames)
            for case, expected, line in zip(cases, answers, output.splitlines(), strict=True):
                reply = json.loads(line)
                require(reply == expected, (label, kind, mode, case, expected, reply))
        print("PASS", label, kind, len(cases), "checked and prepared", sha256(wire).hexdigest())


def check(work):
    (work / "empty").mkdir()
    leaf = CALENDAR / "Gregorian.gv"
    require(digest(leaf) == GREGORIAN and digest(CALENDAR / "Oracle.cs") == ORACLE, "Calendar input changed")
    compiler = build(ROOT / "Experiments/Library/Library.csproj", work, "Monad.Library")
    checker = build(HERE / "BillingCheck.csproj", work)
    host = build(ROOT / "Experiments/RequestHost/RequestHost.csproj", work)
    rows = dotnet(checker, "cases")
    require(sha256(rows).hexdigest() == CASES, "C# reference output changed")
    cases = [json.loads(row) for row in rows.splitlines()]

    original = pack(compiler, work, leaf)
    before = compile_app(compiler, checker, original, leaf)
    folder = work / "revision"
    folder.mkdir()
    changed_leaf = folder / leaf.name
    # A deliberate test policy rejects target months before March 0001.
    source = leaf.read_text()
    require(source.count("return index;") == 1, "Expected the private CheckMonth body")
    changed_leaf.write_text(source.replace("return index;", "return Require(index >= 2, index);"))
    shutil.copyfile(leaf.with_suffix(".gv.json"), changed_leaf.with_suffix(".gv.json"))
    changed = pack(compiler, folder, changed_leaf)
    for old, new in zip(original, changed, strict=True):
        a, b = json.loads(old.read_bytes()), json.loads(new.read_bytes())
        require(digest(old) != digest(new) and a["exports"] == b["exports"], old.name)
        if old != original[0]:
            require(a["sources"] == b["sources"], "A dependent source changed")
    refusals(compiler, work, original, changed)
    after = compile_app(compiler, checker, changed, changed_leaf)

    service = work / "service"
    service.mkdir()
    for file in host.parent.iterdir():
        if file.suffix in (".dll", ".json", ".txt"):
            shutil.copyfile(file, service / file.name)
    shutil.rmtree(work / "bin")
    for artifact in [*original, *changed]:
        artifact.unlink()
    # The only valid January 0001 inputs in the pinned corpus are 0 and 1.
    revised = [dict(row, value=None, failure="Contract") if row["opened"] in ("0", "1") else row for row in cases]
    replay(service, "rebuilt", after, revised)
    replay(service, "original", before, cases)


if __name__ == "__main__":
    with TemporaryDirectory(dir=HERE) as directory:
        check(Path(directory))
