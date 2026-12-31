"""Untimed cold deployment admission. Check full traces and also the exact untraced loop."""
from functools import lru_cache
import json
import os
from pathlib import Path
import platform
import subprocess
import sys

from build import HERE, ORDER, ROOT, cold, digest, encode, guard, require, write
from preflight import ARMS, BUILDS, CASES, IDS, RUNTIME, sha

RT = ("jit", "aot")
CTRL = {"DOTNET_PROCESSOR_COUNT": "1", "DOTNET_TieredCompilation": "0"}
PROOFS = "844de51538a94deb6a25ea56eb23bd33dc907d1b9210859b3790a61745257d73"


def header(rt):
    require(rt in RT, rt)
    return "10.0.16|" + str(rt == "jit") + "|1"


def launch(out, build, rt, *args):
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(CTRL, TMPDIR=str(out / "temp") + "/")
    return subprocess.run([out / build / rt / "JoinRun", *args], cwd=out, env=env, timeout=45,
                          text=True, capture_output=True)


def checked(out, build, rt, *args):
    require(args[0] in ("controls", "check", "untraced"), "cold only")
    guard()
    proc = launch(out, build, rt, *args)
    require(proc.returncode == 0 and not proc.stderr, (build, rt, args, proc.stderr[:400]))
    return proc.stdout.splitlines()


@lru_cache(None)
def target(mode, rt):
    return [header(rt), *cold.expected(mode)[1:]]


def files(out):
    guard_files = {p: digest(out / p) for p in ("proofs.json", "ids.bin", "schedule.json", "Direct.cs",
                                                "ControlTrace.cs", "Counters.cs")}
    require(guard_files["proofs.json"] == PROOFS and guard_files["ids.bin"] == sha(IDS)
            and guard_files["schedule.json"] == ORDER == sha(encode(list(cold.schedule()))), "inputs")
    deployment = {}
    for build in BUILDS:
        deployment[build] = {}
        for rt in RT:
            root = out / build / rt
            deployment[build][rt] = {str(p.relative_to(root)): digest(p)
                                     for p in root.rglob("*") if p.is_file()}
            require("JoinRun" in deployment[build][rt], "missing executable")
        jit = deployment[build]["jit"]
        require(jit["MatchedFlows.dll"] == cold.FLOW and jit["Monad.Runtime.dll"] == RUNTIME[build],
                "production DLL")
    require(deployment["stage27"]["jit"] == {**deployment["join03"]["jit"],
            "Monad.Runtime.dll": RUNTIME["stage27"]}, "caller drift")
    require(deployment["stage27"]["aot"]["JoinRun"] != deployment["join03"]["aot"]["JoinRun"],
            "identical native images")
    return dict(input=guard_files, deployments=deployment)


def check(out, manifest):
    prior = manifest["checks"]["ordinary"]["final"]["balance"]["controls"]
    require(manifest["pins"]["shared"]["controls"] == CTRL, "process policy")
    result = {}
    for build in BUILDS:
        for rt in RT:
            key = build + "/" + rt
            lines = checked(out, build, rt, "controls")
            cold.verify(lines, [header(rt), *prior[rt]], key)
            records = {}
            for mode in CASES:
                for arm in ARMS:
                    args = (arm, mode, out / "ids.bin")
                    trace = checked(out, build, rt, "check", *args)
                    plain = checked(out, build, rt, "untraced", *args)
                    expected = target(mode, rt)
                    cold.verify(trace, expected, (key, mode, arm))
                    cold.verify(plain, [expected[0], expected[1], expected[4]], (key, mode, arm))
                    records[mode + "/" + arm] = dict(work=trace[1], trace=sha(trace[2].encode()),
                        counts=trace[3], plain=plain, output=sha(encode(trace)))
            result[key] = dict(controls=lines, cases=records)
            print("PASS", key, len(lines) - 1, "controls,", len(records), "traces and plain", flush=True)
    return result


def validate(checks):
    require(set(checks) == {b + "/" + r for b in BUILDS for r in RT}, "deployment set")
    for key, group in checks.items():
        rt = key.split("/")[1]
        require(len(group["controls"]) == 121 and group["controls"][0] == header(rt)
                and group["controls"][1:] == checks["stage27/jit"]["controls"][1:], key)
        reference = {}
        for mode in CASES:
            t = target(mode, rt)
            for arm in ARMS:
                reference[mode + "/" + arm] = dict(work=t[1], trace=sha(t[2].encode()), counts=t[3],
                                                   plain=[t[0], t[1], t[4]], output=sha(encode(t)))
        require(group["cases"] == reference, key)


def main():
    guard()
    out = Path(sys.argv[1]).resolve()
    manifest = cold.original(Path(sys.argv[2]))
    fixed = files(out)
    prior = manifest["pins"]["ordinary"]["final"]["drivers"]["balance"]["files"]["jit"]
    for name, pin in prior.items():
        if not name.startswith("Balance"):
            require(fixed["deployments"]["stage27"]["jit"][name] == pin, name)
    guard()
    (out / "temp").mkdir(exist_ok=True)
    results = check(out, manifest)
    validate(results)
    require(files(out) == fixed, "artifact drift")
    write(out / "checks.json", encode(dict(files=fixed, checks=results)))
    print("CHECKED", digest(out / "checks.json"))


if __name__ == "__main__":
    main()
