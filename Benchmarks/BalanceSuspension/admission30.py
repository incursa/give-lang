"""Balance admission only. No timing, reservation or native compilation."""
import gzip
import json
import platform
import subprocess
import sys
from pathlib import Path

from deploy import (HERE, SIDES, FIXED, ORDER, RUNTIME, INSPECTION, prior, plan,
                    sha, digest, encode, guard, write, verify, require, rules, previous)
import admit as old

CALLER = "ce2f47ae0233e5a70779a7d10205f1f798c6de81b1116beac655d5431cd04a9f"
NATIVE = {
    "base36": "cd23ef8f575a99f647544d443daa47cbdc4ce1c60b9b3fa2d29544d1431e8460",
    "async03": "c0ae1ececdecab44930b03943c5b91d427fa8f466793990101165e58880bd71f",
}
ARCHIVE36 = "6cf12589406f6a65ccae9f6c2400196d772ddcbc7bb2acd7e4c3c3d2bb188295"


def host():
    def read(*args):
        guard()
        return subprocess.check_output(args, text=True).strip()
    return dict(cpu=read("sysctl", "-n", "machdep.cpu.brand_string"), arch=platform.machine(),
                os=read("sw_vers", "-productVersion"), build=read("sw_vers", "-buildVersion"),
                sdk=read("dotnet", "--version"), runtime="10.0.16")


def files(out):
    fixed = {p: digest(out / p) for p in (*FIXED, "schedule.json")}
    dep, links = {}, {}
    for side in SIDES:
        dep[side] = {}
        for rt in plan.RUNTIMES:
            directory = out / side / rt
            dep[side][rt] = {str(p.relative_to(directory)): digest(p)
                             for p in directory.rglob("*") if p.is_file()}
        obj = out / ("build-aot-" + side) / "obj/JoinRun/release_osx-arm64"
        caller = obj / "JoinRun.dll"
        rsp = obj / "native/JoinRun.ilc.rsp"
        args = rsp.read_text().splitlines()
        require(args[0] == str(caller), "linker input")
        link = {"caller": digest(caller), "response": digest(rsp)}
        for name in ("MatchedFlows.dll", "Monad.Runtime.dll"):
            dll = rules(out.parent, side) / "flows" / name
            require([s for s in args if s.endswith("/" + name)] == ["-r:" + str(dll)], name)
            link[name] = digest(dll)
        links[side] = link
    return dict(inputs=fixed, deployment=dep, linker=links)


def validate_files(data, legacy):
    ref = legacy["admission"]["files"]
    require(data["inputs"] == {**{k: ref["input"][k] for k in FIXED}, "schedule.json": ORDER}, "controls")
    old_jit = ref["deployments"]["join03"]["jit"].copy()
    old_jit.pop("JoinRun.pdb")
    for side in SIDES:
        dep = data["deployment"][side]
        require(dep["jit"] == {**old_jit, "JoinRun.dll": CALLER, "Monad.Runtime.dll": RUNTIME[side]},
                "JIT deployment")
        require(dep["aot"]["JoinRun"] == NATIVE[side], "native image")
        link = data["linker"][side]
        require(link["caller"] == CALLER and link["MatchedFlows.dll"] == prior.FLOW and
                link["Monad.Runtime.dll"] == RUNTIME[side], "linker inputs")


def verbs():
    yield ("controls",)
    for mode in prior.CASES:
        for arm in prior.ARMS:
            for phase in ("check", "untraced"):
                yield phase, arm, mode, "ids.bin"


def check_one(row, rt, args, reference):
    require(row["args"] == list(args) and row["code"] == 0 and row["error"] == "", "cold process")
    actual = row["output"].splitlines()
    if args == ("controls",):
        require(len(actual) == 121 and actual == reference["controls"], "policy checks")
    else:
        phase, arm, mode, _ = args
        expected = old.target(mode, rt)
        target = expected if phase == "check" else [expected[0], expected[1], expected[4]]
        prior.verify(actual, target, (rt, arm, mode, phase))
        pinned = reference["cases"][mode + "/" + arm]
        if phase == "check":
            require(sha(encode(actual)) == pinned["output"], "recorded trace")
        else:
            require(actual == pinned["plain"], "recorded work")


def validate(data):
    # Archive-only path. No lookup of the production runtime or private build tree.
    legacy = previous()
    require(data["schema"] == "give.balance.cold30.v1" and data["tar"] == ARCHIVE36 and
            data["patch"] == plan.PATCH and data["runtimeSources"] == plan.SOURCE and
            data["inspection"] == INSPECTION and data["prior"] == plan.ARCHIVE, "source pins")
    require(data["host"] == legacy["proofs"]["host"] and data["controls"] == old.CTRL and
            data["feed"] == legacy["proofs"]["feed"], "machine or package drift")
    validate_files(data["files"], legacy)
    require(sha(encode(data["schedule"])) == ORDER == sha(encode(plan.project())), "order")
    require(set(data["checks"]) == {b + "/" + r for b in SIDES for r in plan.RUNTIMES}, "deployments")
    for key, rows in data["checks"].items():
        rt = key.split("/")[1]
        ref = legacy["admission"]["checks"]["join03/" + rt]
        for args, row in zip(verbs(), rows, strict=True):
            check_one(row, rt, args, ref)


def run(out):
    guard()
    require(out == prior.ROOT.parent / "locked", "private deployment")
    verify(out.parent)
    legacy = previous()
    before = files(out)
    validate_files(before, legacy)
    machine = host()
    require(machine == legacy["proofs"]["host"], "host")
    checks = {}
    dest = out / "cold"
    guard()
    dest.mkdir()
    for side in SIDES:
        for rt in plan.RUNTIMES:
            key = side + "/" + rt
            rows = checks[key] = []
            for i, args in enumerate(verbs()):
                guard()
                cmd = args if args == ("controls",) else (*args[:-1], out / "ids.bin")
                p = old.launch(out, side, rt, *cmd)
                row = dict(args=list(args), code=p.returncode, output=p.stdout, error=p.stderr)
                write(dest / f"{side}-{rt}-{i:02}.json", encode(row))
                check_one(row, rt, args, legacy["admission"]["checks"]["join03/" + rt])
                rows.append(row)
            print("PASS", key, len(rows), "processes", flush=True)
    guard()
    require(files(out) == before, "deployment changed")
    data = dict(schema="give.balance.cold30.v1", tar=ARCHIVE36, patch=plan.PATCH, runtimeSources=plan.SOURCE,
                prior=plan.ARCHIVE, inspection=INSPECTION, files=before, schedule=plan.project(), checks=checks,
                controls=old.CTRL, host=machine, feed=legacy["proofs"]["feed"])
    validate(data)
    write(out / "cold30.json.gz", gzip.compress(encode(data), mtime=0))
    print("cold archive", digest(out / "cold30.json.gz"), "payload", sha(encode(data)))


if __name__ == "__main__":
    run(Path(sys.argv[1]).resolve())
