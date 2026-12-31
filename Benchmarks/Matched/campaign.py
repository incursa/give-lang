"""Build the pinned release in scratch, check every answer, then acquire balanced raw samples."""
import argparse
import datetime
import fcntl
import hashlib
import json
import os
import platform
import random
import shutil
import subprocess
import sys
import tarfile
import time
from collections import Counter
from pathlib import Path

from fixtures import FAMILIES, CASES, COUNT, labels, csv

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "tmp/matched"
RAW = OUT / "raw"
SRC = OUT / "src"
LOCK = ROOT / "tmp/give-preview/measure.lock"
REVISION = "82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d"
ARCHIVE = ROOT / "tmp/give-preview/release-82371e0/source.tar"
ARCHIVE_SHA = "c13f78f8887424134f3d43ba58c48286f169180a244253fe083a49432de49f60"
PROTOCOL_SHA = "aa443a5b8bff61567dd1253138ffa3de022a7da71e5dedec1552bceaf0b65b01"
LINKER = ROOT / "tmp/rust19/rustup/toolchains/1.90.0-aarch64-apple-darwin/lib/rustlib/aarch64-apple-darwin/bin/gcc-ld/wasm-ld"
LIBRARY = OUT / "build/bin/Library/release/Monad.Library.dll"
ARMS = ("jit","cs-jit","aot","cs-aot","native","wasm","c-wasm","proof","checked")
CONTROLS = dict(LC_ALL="C", DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0")
ENV = os.environ | dict(TMPDIR=str(OUT)+"/", DOTNET_CLI_HOME=str(OUT/"home"), DOTNET_NOLOGO="true",
    DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", NuGetAudit="false",
    PYTHONDONTWRITEBYTECODE="1", NUGET_PACKAGES=str(OUT/"packages"), DOTNET_PROCESSOR_COUNT="2",
    MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false", WASM_LD=str(LINKER))
TRIALS = 9
SEED = 40919


def need(ok, message):
    if not ok:
        raise ValueError(message)


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def read(p):
    return json.loads(p.read_bytes())


def save(p, obj):
    p.parent.mkdir(exist_ok=True, parents=True)
    part = p.with_suffix(".part")
    part.write_text(json.dumps(obj, indent=2, allow_nan=False)+"\n")
    part.replace(p)


def build():
    need(not (OUT/"pins.json").exists() and not SRC.exists(), "use fresh tmp/matched")
    need(sha(ARCHIVE) == ARCHIVE_SHA, "unexpected archive")
    OUT.mkdir(exist_ok=True)
    (OUT/"feed").mkdir(exist_ok=True)
    with tarfile.open(ARCHIVE) as tar:
        need(tar.pax_headers["comment"] == REVISION, "archive revision")
        tar.extractall(SRC, filter="data")
    shutil.copytree(Path(os.environ.get("MATCHED_CACHE", ROOT/"tmp/r34-31/tmp/native-aot-packages")), OUT/"packages")
    cache_pins = read(SRC/"Benchmarks/ScoreCapture/packages.json")
    need({p.name:sha(p) for p in (OUT/"packages").glob("*/10.0.16/*.nupkg")} == cache_pins, "pack mismatch")

    def run(*args, stdout=None):
        subprocess.run(args, check=True, cwd=ROOT, env=ENV, stdout=stdout, timeout=300)

    run("dotnet", "build", SRC/"Experiments/Library", "-c", "Release", "-m:2", "--artifacts-path",
        OUT/"build", "-v:q", "--source", OUT/"feed")
    run("sh", HERE/"publish.sh", "controls")
    for family in FAMILIES:
        location = OUT/family
        location.mkdir()
        with (location/"plan.json").open("wb") as file:
            run("dotnet", LIBRARY, "project-plan", HERE/"Give"/(family+".gv.json"), stdout=file)
        run("dotnet", LIBRARY, "build-pipeline", location/"plan.json", location/"kernel")
        run("sh", HERE/"publish.sh", family)
        run("sh", HERE/"native.sh", family)
        for name in CASES:
            (location/(name+".csv")).write_bytes(csv(labels(family, name)))
        (location/"first.csv").write_bytes(csv(labels(family, "valid")[:1]))


def identity():
    need(sha(ARCHIVE) == ARCHIVE_SHA and sha(HERE/"Protocol.md") == PROTOCOL_SHA, "changed protocol or release")
    files = [HERE/n for n in ("campaign.py","fixtures.py","publish.sh","native.sh","Protocol.md")]
    for sub in ("Give","Host","Reference"):
        files.extend(p for p in (HERE/sub).iterdir() if p.is_file())
    files.extend([LIBRARY, *LIBRARY.parent.glob("Monad.*.dll"), OUT/"control/Measure",
                  *sorted((OUT/"control").glob("Monad.*.dll")), OUT/"control/Measure.dll"])
    for family in FAMILIES:
        d = OUT/family
        api = read(d/"kernel/api.json")
        for key, name in [("assemblySha256","kernel/GiveNumeric.dll"),("wasmSha256","kernel/GiveNumeric.wasm"),
                          ("planSha256","plan.json")]:
            need(sha(d/name) == api[key], f"{family} {key}")
        need(api["leaves"] == ["long"]*4 and api["output"] == "long", "ABI mismatch")
        files.extend(d/f for f in ("plan.json","kernel/api.json","kernel/GiveNumeric.dll","kernel/GiveNumeric.wasm",
                                    "native","control.wasm","reference/GiveNumeric.dll","first.csv","valid.csv","mixed.csv"))
        for case in CASES:
            need((d/(case+".csv")).read_bytes() == csv(labels(family,case)), "fixture changed")
        need((d/"first.csv").read_bytes() == csv(labels(family,"valid")[:1]), "startup fixture")
        for prefix, source in (("", "kernel"), ("cs-", "reference")):
            jit = d/(prefix+"jit")
            il = d/("build-"+prefix+"aot")/"bin/Measure/release_osx-arm64"
            need(sha(d/source/"GiveNumeric.dll") == sha(jit/"GiveNumeric.dll") == sha(il/"GiveNumeric.dll"),
                 "JIT/AOT input mismatch")
            files.extend([d/(prefix+"aot")/"Measure", il/"GiveNumeric.dll", il/"Measure.dll", jit/"Measure",
                          jit/"Measure.dll", jit/"GiveNumeric.dll", jit/"libclrjit.dylib", jit/"libcoreclr.dylib",
                          jit/"Measure.runtimeconfig.json"])
    def command(*args):
        return subprocess.check_output(args, text=True, env=ENV, cwd=ROOT).strip().splitlines()[0]
    return dict(revision=REVISION, archive=ARCHIVE_SHA, version="10.0.16", sdk=command("dotnet","--version"),
                os=platform.platform(), cpu=command("sysctl","-n","machdep.cpu.brand_string"), cpus=os.cpu_count(),
                clang=command("clang","--version"), node=command("node","--version"),
                node_sha=sha(Path(shutil.which("node"))), linker_sha=sha(LINKER), controls=CONTROLS,
                files={str(f.relative_to(ROOT)):sha(f) for f in sorted(files)})


def work(family, case):
    rows = labels(family, "valid" if case == "first" else case)
    if case == "first":
        rows = rows[:1]
    return dict(rows=len(rows), statuses=dict(sorted(Counter(str(r[-2]) for r in rows).items())),
                failures=sum(r[-2] != 0 for r in rows), status_sum=sum(r[-2] for r in rows),
                payload_sum=sum(r[-1] for r in rows) % 2**64, first=list(rows[0][-2:]),
                input_sha256=hashlib.sha256(csv(rows)).hexdigest())


def passes(arm):
    return 128 if arm in ("wasm","c-wasm") else 1 if arm in ("proof","checked") else 1024


def command(family, case, arm, verify):
    d = OUT/family
    extra = []
    if arm in ("wasm","c-wasm"):
        args = ["node", HERE/"Host/measure.cjs", d/("control.wasm" if arm=="c-wasm" else "kernel/GiveNumeric.wasm")]
    elif arm in ("proof","checked"):
        args = [OUT/"control/Measure"]
        extra = [d/"plan.json",arm]
    elif arm == "native":
        args = [d/"native"]
    else:
        args = [d/arm/"Measure"]
    p = 0 if case=="first" else passes(arm)
    trials = 0 if verify or case=="first" else TRIALS
    return list(map(str, [*args, d/(case+".csv"), p, trials, *extra]))


def validate(result, family, case, arm, pins, verify=False):
    need(result["argv"] == command(family,case,arm,verify), "wrong launch")
    need(result["code"] == 0 and not result["stderr"], "process failure "+result["stderr"][:400])
    want = work(family,case)
    lines = result["stdout"].splitlines()
    if case == "first":
        need(lines == [",".join(map(str,want["first"]))], "first output")
        return []
    if arm in ("wasm","c-wasm"):
        expected = pins["node"]
    elif arm == "native":
        expected = "native"
    else:
        expected = f"10.0.16,{'aot' not in arm},1"
    need(lines and lines.pop(0) == expected, "runtime mismatch")
    if arm in ("proof","checked"):
        marker, checks, proven = lines.pop(0).split(",")
        need(marker == "checks" and 0 <= int(proven) <= int(checks), "proof control")
    need(len(lines) == (0 if verify else TRIALS+3), "batch count")
    values = []
    p = passes(arm)
    for trial, line in enumerate(lines,-3):
        i,elapsed,freq,allocated,statuses,failures,total = map(int,line.split(","))
        need(i == trial and elapsed > 0 and freq > 0 and allocated >= -1, "clock or order")
        need((statuses,failures,total) == (want["status_sum"]*p,want["failures"]*p,
                  want["payload_sum"]*p % 2**64), "wrong batch work")
        if trial >= 0:
            values.append(elapsed * 1e9 / freq / (p * COUNT))
    return values


def order(family, repeat, verify=False):
    tasks = [(case,arm) for case in (*CASES,"first") for arm in ARMS]
    if not verify:
        random.Random(SEED + FAMILIES.index(family)).shuffle(tasks)
        if repeat=="B":
            tasks.reverse()
    return tasks


def acquire(family, repeat, pins, verify=False):
    path = RAW/family/(repeat+".json")
    need(not path.exists() and not path.with_suffix(".part").exists(), "refusing to overwrite "+str(path))
    doc = dict(family=family,repeat=repeat,sha256=sha(OUT/"pins.json"),start=datetime.datetime.now(
        datetime.timezone.utc).isoformat(),load_start=os.getloadavg(),launches=[],failures=[])
    for case, arm in order(family,repeat,verify):
        argv = command(family,case,arm,verify)
        row = dict(case=case,arm=arm,argv=argv)
        doc["launches"].append(row)
        try:
            env = ENV | CONTROLS
            before = time.perf_counter_ns()
            child = subprocess.run(argv,cwd=ROOT,env=env,capture_output=True,timeout=120)
            elapsed = time.perf_counter_ns()-before
            row.update(code=child.returncode,stdout=child.stdout.decode(),stderr=child.stderr.decode())
            if not verify:
                row["process_ns"] = elapsed
            validate(row,family,case,arm,pins,verify)
        except Exception as e:
            doc["failures"].append(dict(case=case,arm=arm,reason=str(e)))
    doc.update(load_end=os.getloadavg(),end=datetime.datetime.now(datetime.timezone.utc).isoformat())
    save(path,doc)
    print(family,repeat,len(doc["launches"]),"launches",doc["failures"],flush=True)
    return doc


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("phase", choices=["build","check","measure"])
    args = cli.parse_args()
    os.chdir(ROOT)
    if args.phase=="build":
        return build()
    pins = identity()
    if args.phase=="check":
        need(not (OUT/"pins.json").exists(), "already sealed")
        save(OUT/"pins.json",pins)
        for family in FAMILIES:
            acquire(family,"check",pins,True)
    else:
        need(read(OUT/"pins.json")==pins, "identity changed")
        for family in FAMILIES:
            check = read(RAW/family/"check.json")
            if check["failures"]:
                print("Excluded", family, check["failures"], flush=True)
                continue
            for repeat in ("A","B"):
                if (RAW/family/(repeat+".json")).exists():
                    continue
                print("Waiting for shared lock",family,repeat,flush=True)
                with LOCK.open("r") as lock:
                    fcntl.flock(lock,fcntl.LOCK_EX)
                    acquire(family,repeat,pins)
        need(identity()==pins, "identity changed during capture")


if __name__ == "__main__":
    main()
