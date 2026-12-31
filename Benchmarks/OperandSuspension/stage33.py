"""Slot 33 preparation. Publishing and cold workloads require separate explicit grants."""
import argparse
import gzip
import json
import os
from pathlib import Path
import platform
import shutil
from types import SimpleNamespace

import plan33 as p
from plan33 import HERE, a, digest, encode, guard, old, require, sha
import deploy
from preflight import write

MANAGED = "d7609eb371905056292c0449e71b8c68e607b6e7715c6b6dac38e82158fe4c4b"
RESPONSE = "51697cabb5d02b849df539a22d7a0182f0aac2b5af6f8e215445cb5681516b56"
REFERENCES = "6193d42560d03bbdfb3886cc1ed692f2f723560792dde727e43d2e14939305c7"
SIDES = {"base38b": "source", "balance39c": "candidate"}
BASE, NEW = SIDES
ROOT = HERE.parents[2]
LAB = ROOT/"locked"


def read(path):
    return json.loads(path.read_bytes())


def managed():
    path = HERE/"managed.json"
    require(digest(path) == MANAGED, "managed receipt")
    return read(path)


def rules(root, side):
    return root/SIDES[side]/"tmp/prod27"


def verify_managed(root):
    guard()
    m = managed()
    p.sources(root/"source", root/"candidate", root/"balance39c.patch")
    pins = p.proposal()
    pins["observedFiles"] = {v: p.inspect(rules(root, v)) for v in SIDES}
    require(sha(encode(pins)) == MANAGED, "managed output drift")
    for pattern in ("feed/*.nupkg", "packages/*/10.0.16/*.nupkg"):
        require({x.name: digest(x) for x in root.glob(pattern)} == m["feed"], "feed")
    require(a.host() == m["host"] and platform.python_version() == "3.14.2", "machine")
    return m


def jit_reference(side, m):
    jit = old.read()["manifest"]["files"]["deployment"]["async03"]["jit"]
    return {**jit, "Monad.Runtime.dll": m["observedFiles"][side]["runtime"]}


def files(folder):
    return {str(path.relative_to(folder)): digest(path) for path in folder.rglob("*") if path.is_file()}


def linker(out, side):
    obj = out/("build-aot-"+side)/"obj/JoinRun/release_osx-arm64"
    flows = rules(out.parent, side)/"flows"
    packages = out.parent/"packages"
    rsp = obj/"native/JoinRun.ilc.rsp"
    text = rsp.read_text().replace(str(obj), "@obj").replace(str(flows), "@flows").replace(str(packages), "@pkgs")
    require(sha(text.encode()) == RESPONSE, "ILC flags or references")
    refs = {v[9:]: digest(packages/v[9:]) for v in text.splitlines() if v.startswith("-r:@pkgs/")}
    require(len(refs) == 175 and sha(encode(refs)) == REFERENCES, "ILC references")
    return dict(caller=digest(obj/"JoinRun.dll"), response=digest(rsp), normalized=RESPONSE,
                references=sha(encode(refs)), service=digest(flows/"MatchedFlows.dll"),
                runtime=digest(flows/"Monad.Runtime.dll"))


def artifacts(out):
    return dict(inputs={k: digest(out/k) for k in (*a.FIXED, "schedule.json")},
                deployments={v: {rt: files(out/v/rt) for rt in p.plan.RUNTIMES} for v in SIDES},
                links={v: linker(out, v) for v in SIDES})


def validate_artifacts(data, m):
    require(data["inputs"] == {**m["fixed"], "schedule.json": p.ORDER}, "fixed inputs")
    images = []
    for side in SIDES:
        dep, link = data["deployments"][side], data["links"][side]
        require(dep["jit"] == jit_reference(side, m), "changed JIT deployment")
        require(link["caller"] == m["caller"] and link["service"] == m["service"]
                and link["normalized"] == RESPONSE and link["runtime"] == m["observedFiles"][side]["runtime"],
                "linked inputs")
        require("JoinRun.dSYM/Contents/Resources/DWARF/JoinRun" in dep["aot"], "native symbols")
        images.append(dep["aot"]["JoinRun"])
    require(len(set(images)) == 2 and data["links"][BASE]["references"] ==
            data["links"][NEW]["references"] == REFERENCES, "native arms")


def tool_pins():
    paths = [HERE/x for x in ("Protocol.md", "Build.md", "plan33.py", "stage33.py", "slot33.py", "replay33.py")]
    paths += [old.HERE/x for x in ("admission30.py", "deploy.py", "replay30.py", "plan.py", "cold30.py")]
    return {str(x.relative_to(HERE.parent)): digest(x) for x in paths}


def freeze(out):
    guard()
    m = verify_managed(out.parent)
    data = artifacts(out)
    validate_artifacts(data, m)
    return dict(schema="give.operands.deployment.v1", managed=MANAGED, order=p.ORDER,
                tools=tool_pins(), files=data)


def publish():
    guard()
    require(os.environ.get("GIVE_OPERAND_BUILD") == MANAGED, "build grant")
    m = verify_managed(ROOT)
    require(HERE.parents[1] == ROOT/"source" and not LAB.exists(), "fresh lab")
    for k, path in (("NUGET_PACKAGES", ROOT/"packages"), ("RestoreSources", ROOT/"feed"),
                    ("DOTNET_CLI_HOME", ROOT/"home"), ("TMPDIR", ROOT/"temp")):
        require(Path(os.environ[k]).resolve() == path, k)
    deploy.prepare(LAB)
    guard()
    (LAB/"schedule.json").rename(LAB/"slot30-order.json")
    write(LAB/"schedule.json", encode(m["schedule"]))
    args = SimpleNamespace(out=LAB, feed=ROOT/"feed")
    os.environ.update(DebugType="none", DebugSymbols="false")
    guard()
    deploy.build.deploy(args, BASE, "jit", rules(ROOT, BASE))
    guard()
    shutil.copytree(LAB/BASE/"jit", LAB/NEW/"jit")
    guard()
    shutil.copyfile(rules(ROOT, NEW)/"flows/Monad.Runtime.dll", LAB/NEW/"jit/Monad.Runtime.dll")
    for side in SIDES:
        guard()
        require(files(LAB/side/"jit") == jit_reference(side, m), "JIT")
        deploy.build.deploy(args, side, "aot", rules(ROOT, side))
    receipt = freeze(LAB)
    write(LAB/"deployment.json", encode(receipt))
    print("deployment", sha(encode(receipt)))


def check_rows(checks, outputs):
    ref = a.previous()["admission"]["checks"]
    require(set(checks) == {v+"/"+rt for v in SIDES for rt in p.plan.RUNTIMES}, "cold matrix")
    used = set()
    for group, rows in checks.items():
        _, rt = group.split("/")
        for row, args in zip(rows, a.verbs(), strict=True):
            key = row["stdout"]
            require(sha(outputs[key].encode()) == key, "stdout")
            a.check_one(dict(row, output=outputs[key]), rt, args, ref["join03/"+rt])
            used.add(key)
    require(used == outputs.keys(), "unclaimed output")


def cold(pin):
    guard()
    require(os.environ.get("GIVE_OPERAND_COLD") == pin and digest(LAB/"deployment.json") == pin,
            "cold grant")
    receipt = freeze(LAB)
    require(sha(encode(receipt)) == pin, "deployment changed")
    dest = LAB/"cold"
    guard()
    dest.mkdir()
    inputs = LAB/"ids.bin"
    records, outputs = {}, {}
    ref = a.previous()["admission"]["checks"]
    for side in SIDES:
        for rt in p.plan.RUNTIMES:
            rows = records[side+"/"+rt] = []
            for index, args in enumerate(a.verbs()):
                cmd = args if args == ("controls",) else (*args[:-1], inputs)
                guard()
                try:
                    proc = a.old.launch(LAB, side, rt, *cmd)
                    row = dict(args=list(args), code=proc.returncode, output=proc.stdout, error=proc.stderr)
                except BaseException as exc:
                    row = dict(args=list(args), code=None, output=str(getattr(exc, "stdout", "")),
                               error=repr(exc), stderr=str(getattr(exc, "stderr", "")))
                    raise
                finally:
                    write(dest/f"{side}-{rt}-{index:02}.json", encode(row))
                a.check_one(row, rt, args, ref["join03/"+rt])
                text = row.pop("output")
                key = row["stdout"] = sha(text.encode())
                outputs[key] = text
                rows.append(row)
            print("passed", side, rt, len(rows), flush=True)
    check_rows(records, outputs)
    require(freeze(LAB) == receipt, "terminal drift")
    bundle = encode(dict(checks=records, outputs=outputs, deployment=pin))
    path = LAB/"cold33.json.gz"
    write(path, gzip.compress(bundle, mtime=0))
    manifest = dict(schema="give.operands.slot33.v1", deployment=receipt, cold=sha(bundle), archive=digest(path))
    write(LAB/"manifest.json", encode(manifest))
    print("archive", digest(path), "manifest", sha(encode(manifest)))


def replay(path, m, pin):
    require(sha(encode(m)) == pin and m["schema"] == "give.operands.slot33.v1"
            and digest(path) == m["archive"], "manifest or archive")
    dep = m["deployment"]
    require(dep["managed"] == MANAGED and dep["tools"] == tool_pins() and dep["order"] == p.ORDER,
            "pins")
    validate_artifacts(dep["files"], managed())
    data = gzip.decompress(path.read_bytes())
    require(sha(data) == m["cold"], "cold payload")
    obj = json.loads(data)
    require(obj["deployment"] == sha(encode(dep)), "deployment identity")
    check_rows(obj["checks"], obj["outputs"])


if __name__ == "__main__":
    guard()
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True)
    commands.add_parser("managed")
    commands.add_parser("publish")
    commands.add_parser("cold").add_argument("pin")
    check = commands.add_parser("verify")
    check.add_argument("folder", type=Path)
    check.add_argument("pin")
    args = parser.parse_args()
    if args.mode == "managed":
        print("managed", sha(encode(verify_managed(ROOT))))
    elif args.mode == "publish":
        publish()
    elif args.mode == "cold":
        cold(args.pin)
    else:
        replay(args.folder/"cold33.json.gz", read(args.folder/"manifest.json"), args.pin)
        print("verified", args.pin)
