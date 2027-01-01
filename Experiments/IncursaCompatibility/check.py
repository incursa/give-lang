# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build a path service and replay an independently pinned Unix corpus offline."""
from argparse import ArgumentParser
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
ORACLE = "1ba71b21b617f569298778e0c19a607b20fce6265157def6817a5d950132868e"
CORPUS = "413e40271458fc1fd78f643ea31bb14c31742f17e5508fe2210de176418d3c23"
ROUTES = ["Built", "Choose", "Describe", "FoldPaths", "Join"]


def run(*args, cwd=ROOT, data=b"", reject=None):
    hold = os.environ.get("GIVE_CHECK_HOLD")
    if hold and Path(hold).exists():
        raise SystemExit("Build and test hold active")
    result = subprocess.run(["dotnet", *args], cwd=cwd, input=data, capture_output=True,
                            env={**os.environ, "DOTNET_PROCESSOR_COUNT": "2"})
    if reject is not None:
        if result.returncode == 1 and not result.stdout and reject in result.stderr:
            return
    elif result.returncode == 0:
        return result.stdout
    raise RuntimeError((args, result.returncode, result.stderr.decode(), result.stdout[:2000]))


def build(project, name, work):
    project, = project.glob("*.csproj")
    run("build", project, "-c", "Release", "-m:2", "-nr:false", "--artifacts-path", work,
        f"-p:RestoreSources={work / 'offline'}", "-p:NuGetAudit=false")
    return work / "bin" / project.stem / "release" / (name + ".dll")


def compile_package(work, library, source):
    sources = [ROOT / "Experiments/TypesBcl/Characters" / f for f in ("Characters.gv", "Search.gv")]
    app = [source, HERE / "Caller.gv"]
    select = []
    for name in ROUTES:
        select.extend(["--record-entry" if name in ("Describe", "Join") else "--entry", "Catalog." + name])
    wire = run(library, "package", *select, *sources, *app)
    if sorted(json.loads(wire)["exports"]) != ["Catalog." + name for name in ROUTES]:
        raise AssertionError("Unexpected exports")
    # pack requires an adjacent manifest. Keep the checkout inputs unchanged.
    copies = []
    for source in sources:
        copy = work / source.name
        shutil.copyfile(source, copy)
        copy.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=copy.name)))
        copies.append(copy)
    module = work / "characters.json"
    module.write_bytes(run(library, "pack", "Give.Characters", *copies))
    pin = sha256(module.read_bytes()).hexdigest()
    command = [library, "package", *select, "--module", module]
    if wire != run(*command, pin, *app):
        raise AssertionError("Character source and pinned import differ")
    run(*command, "0" * 64, *app, reject=b"SHA-256")
    print("PASS source and pinned dependency agree, wrong pin refused, package", sha256(wire).hexdigest())
    return wire


def replay(service, cases, mode, limit=None):
    args = ["RequestHost.dll", "--serve", "paths.json", *mode]
    if limit is not None:
        args.extend(["--iteration-limit", str(limit)])
    data = b"".join(json.dumps(c["request"]).encode() + b"\n" for c in cases)
    replies = run(*args, cwd=service, data=data).splitlines()
    for case, line in zip(cases, replies, strict=True):
        reply = json.loads(line)
        expected = dict(id=case["request"]["id"], value=case["value"],
                        failure=case.get("failure"), calls=[], publication=None)
        if expected["failure"]:
            reply.pop("detail", None)
        if json.dumps(reply, sort_keys=True) != json.dumps(expected, sort_keys=True):
            raise AssertionError((mode, case, reply))


def range_cases():
    cases = []
    for value in ("", "🎸", "a🎸e\u0301", "🦊/🎵.音", "\0.\U0010ffff"):
        size = len(value)
        positions = [-(2**31), *range(-1, size + 2), 2**31 - 1]
        for a in positions:
            for b in positions:
                for route, low, high in (("Cut", a, b), ("TrimEnd", a, size - b),
                                         ("Tail", size - a, size - b)):
                    valid = 0 <= low <= high <= size
                    request = dict(id=str(len(cases)), entry="Samples." + route, args=[value, str(a), str(b)])
                    cases.append(dict(request=request, value=value[low:high] if valid else None,
                                      failure=None if valid else "Bounds"))
        for take in (False, True):
            request = dict(id=str(len(cases)), entry="Samples.Choose", args=[take, value, "-1", "0"])
            cases.append(dict(request=request, value=None if take else value, failure="Bounds" if take else None))
    return cases


def check(work, compare):
    (work / "offline").mkdir()
    if sha256((HERE / "Oracle.cs").read_bytes()).hexdigest() != ORACLE:
        raise AssertionError("Oracle source changed")
    corpus = run(build(HERE, "Oracle", work))
    if sha256(corpus).hexdigest() != CORPUS:
        raise AssertionError("Corpus differs from the original Incursa.Types run")
    cases = [json.loads(line) for line in corpus.splitlines()]
    library = build(ROOT / "Experiments/Library", "Monad.Library", work)
    variants = {"original": compile_package(work, library, HERE / "VirtualPath.gv")}
    if compare:
        variants["ranges"] = compile_package(work, library, HERE / "Ranges/VirtualPath.gv")
        probes = run(library, "package", HERE / "Ranges/Checks.gv")
    host = build(ROOT / "Experiments/RequestHost", "RequestHost", work)
    service = work / "service"
    service.mkdir()
    for file in host.parent.iterdir():
        if file.suffix in (".dll", ".json", ".txt"):
            shutil.copyfile(file, service / file.name)
    # The loaded host has no compiler, source files, oracle, or module.
    shutil.rmtree(work / "bin")
    limits = [
        dict(request=dict(id="built", entry="Catalog.Built", args=[]), value="assets/2026"),
        dict(request=dict(id="skip", entry="Catalog.Choose", args=[False, "x"]), value="assets/2026"),
        dict(request=dict(id="live", entry="Catalog.Choose", args=[True, "x"]),
             value=None, failure="IterationLimit"),
        dict(request=dict(id="again", entry="Catalog.Built", args=[]), value="assets/2026"),
    ]
    for name, wire in variants.items():
        (service / "paths.json").write_bytes(wire)
        for mode in (["--checked"], []):
            replay(service, cases, mode)
            replay(service, limits, mode, limit=0)
            print("PASS", name, len(cases), "pinned requests and four zero-visit controls",
                  "checked" if mode else "prepared")
    if compare:
        (service / "paths.json").write_bytes(probes)
        controls = range_cases()
        for mode in (["--checked"], []):
            replay(service, controls, mode)
        print("PASS", len(controls), "scalar range controls in each mode")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--compare", action="store_true", help="also run the scalar range translation")
    options = parser.parse_args()
    with TemporaryDirectory(dir=ROOT) as directory:
        check(Path(directory), options.compare)
