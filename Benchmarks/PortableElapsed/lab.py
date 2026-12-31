"""Verify the original allocation lab and admit cold deployments. No clocks or locks."""
from itertools import product
import gzip
import json
import os
from pathlib import Path
import platform
import random
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "PortableTransfer"))
import audit
from audit import CASES, digest, guard, require, sha

EVIDENCE = "3170792f9a2a97a3f825ec8654471e534610c96a87970f7640a7efe7d6380833"
CONTROLS = {"DOTNET_PROCESSOR_COUNT": "1", "DOTNET_TieredCompilation": "0"}
BUILDS = ("stage27", "phase29")
CELLS = tuple(product(CASES, (17, 512), ("prepared", "checked")))
DLLS = {"Monad.MapExecution.dll", "Monad.Computation.dll"}
SCHEMA = "give.portable.elapsed.v1"


def encode(obj):
    return (json.dumps(obj, sort_keys=True, separators=(",", ":")) + "\n").encode()


def schedule():
    rng = random.Random(3126)
    for block in range(1, 13, 2):
        pairs = [(*c, b) for c in rng.sample(CELLS, len(CELLS)) for b in BUILDS]
        for key in pairs:
            yield (block, *key)
        for key in reversed(pairs):
            yield (block + 1, *key)


ORDER = tuple(schedule())


def write(path, data):
    with path.open("xb") as f:
        f.write(data)


def original():
    archive = audit.HERE / "slot26.json.gz"
    require(digest(archive) == EVIDENCE, "allocation archive")
    data = json.loads(gzip.decompress(archive.read_bytes()))
    audit.stats(data)
    return data


def host():
    def read(*args):
        return subprocess.check_output(args, text=True).strip()
    return dict(cpu=read("sysctl", "-n", "machdep.cpu.brand_string"),
                arch=platform.machine(), os=read("sw_vers", "-productVersion"),
                build=read("sw_vers", "-buildVersion"), sdk=read("dotnet", "--version"),
                python=platform.python_version())


def inputs(lab, data):
    w = lab.parent
    require(audit.inputs(w) == data["feed"], "allocation input drift")
    for k in audit.SIDES:
        for module in (*DLLS, "Monad.Runtime.dll"):
            require(digest(w / ("bin-" + k) / module) == data["artifacts"][k][module], module)
    actual = host()
    require(all(actual[k] == data["host"][k] for k in ("cpu", "arch", "os", "sdk")), "host drift")
    return actual


def command(key, phase):
    _, route, n, mode, build = key
    return [build + "/Elapsed", phase, mode, route, str(n), "plans/" + route + ".json"]


def run(lab, key, phase):
    # Keep the child environment independent of developer shells and build variables.
    env = dict(CONTROLS, TMPDIR=str(lab / "temp") + "/", PATH="/usr/bin:/bin", LANG="C")
    return subprocess.run(command(key, phase), cwd=lab, capture_output=True, text=True, env=env, timeout=45)


def answer(key):
    _, route, n, mode, _ = key
    count = 8 if n == 17 else 1
    return dict(route=route, n=n, mode=mode, plan=CASES[route], count=count, expected=audit.answer(route, n),
                calls=1 + 12 * count, runtime="10.0.16", jit=True, processors=1)


def check_row(row, key):
    require(row["key"] == list(key) and row["code"] == 0 and row["error"] == "", key)
    eligible, work = row["output"].splitlines()
    _, route, _, _, build = key
    require(int(eligible) == int(route == "Growth.Size" or
            (route == "Growth.Newest" and build == "phase29")), "eligibility")
    require(json.loads(work) == answer(key), "preflight work")


def source_pins():
    names = ["prepare.sh", "Program.cs", "Elapsed.csproj", "lab.py", "series.py", "Protocol.md", "test_series.py"]
    return {name: digest(HERE / name) for name in names}


def verify(manifest, pin):
    require(sha(encode(manifest)) == pin and manifest["schema"] == SCHEMA, "manifest")
    data = original()
    require(manifest["sources"] == source_pins() and manifest["allocation"] == EVIDENCE, "source drift")
    require(manifest["plans"] == CASES and manifest["controls"] == CONTROLS, "policy")
    require(manifest["order"] == sha(encode(ORDER)) and
            manifest["commands"] == [command(k, "measure") for k in ORDER], "schedule")
    a, b = [manifest["deployments"][k] for k in BUILDS]
    require(a.keys() == b.keys() and {k for k in a if a[k] != b[k]} == DLLS, "driver bytes")
    for deployment, k in zip((a, b), audit.SIDES, strict=True):
        prior = data["artifacts"][k]
        for name in ("Elapsed", "Elapsed.runtimeconfig.json", "Elapsed.deps.json", "Elapsed.dll"):
            require(name in deployment, name)
        for name in (*DLLS, "Monad.Runtime.dll", "libcoreclr.dylib", "libclrjit.dylib"):
            require(deployment[name] == prior[name], name)
        for name, value in deployment.items():
            if not name.startswith("Elapsed"):
                require(prior[name] == value, name)
    for row, key in zip(manifest["checks"]["rows"], ORDER[:32], strict=True):
        check_row(row, key)


def freeze(lab, checks):
    data = original()
    execution = inputs(lab, data)
    plans = {name: digest(lab / "plans" / (name + ".json")) for name in CASES}
    deployments = {}
    for k in BUILDS:
        root = lab / k
        deployments[k] = {str(p.relative_to(root)): digest(p) for p in root.rglob("*") if p.is_file()}
    actual = {k + "/" + name: pin for k, d in deployments.items() for name, pin in d.items()}
    actual.update({"plans/" + name + ".json": pin for name, pin in plans.items()})
    require(actual == checks["artifacts"], "changed since checks")
    manifest = dict(schema=SCHEMA, allocation=EVIDENCE, host=execution, sources=source_pins(),
                    controls=CONTROLS, deployments=deployments, plans=plans, checks=checks,
                    commands=[command(k, "measure") for k in ORDER], order=sha(encode(ORDER)))
    verify(manifest, sha(encode(manifest)))
    return manifest


def admit(lab, data):
    guard()
    (lab / "plans").mkdir()
    guard()
    (lab / "temp").mkdir()
    for name, plan in data["plans"].items():
        guard()
        write(lab / "plans" / (name + ".json"), plan.encode())
    def stamps():
        return {str(p.relative_to(lab)): digest(p) for folder in (*BUILDS, "plans")
                for p in (lab / folder).rglob("*") if p.is_file()}
    before = stamps()
    checks = []
    for key in ORDER[:32]:
        guard()
        p = run(lab, key, "check")
        row = dict(key=list(key), code=p.returncode, output=p.stdout, error=p.stderr)
        checks.append(row)
        if p.returncode or p.stderr:
            print(row, file=sys.stderr)
        check_row(row, key)
    guard()
    require(before == stamps(), "changed during check")
    write(lab / "checks.json", encode(dict(artifacts=before, rows=checks)))
    print("PASS", len(checks), "untimed launch checks", digest(lab / "checks.json"))


def main():
    guard()
    action, path = sys.argv[1:]
    lab = Path(path).resolve()
    data = original()
    inputs(lab, data)
    if action == "inputs":
        return
    if action == "admit":
        admit(lab, data)
        return
    require(action in ("freeze", "verify"), action)
    guard()
    manifest = freeze(lab, json.loads((lab / "checks.json").read_bytes()))
    if action == "freeze":
        guard()
        write(lab / "manifest.json", encode(manifest))
    require(encode(manifest) == (lab / "manifest.json").read_bytes(), "manifest mismatch")
    print("PASS", digest(lab / "manifest.json"), manifest["order"])


if __name__ == "__main__":
    main()
