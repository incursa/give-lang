"""Capture a fixed four-block comparison against the sealed matched lab."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

import paired as p
import campaign as c
from challenge import probes
from fixtures import csv

ROOT = c.ROOT
LAB = ROOT / "tmp/matched-delta"
ENV = c.ENV | dict(DOTNET_PROCESSOR_COUNT="1", TMPDIR=str(LAB)+"/", DOTNET_CLI_HOME=str(LAB/"home"))
OPTS = ("-c", "Release", "-m:1", "-nr:false", "-v:q", "--source", c.OUT/"feed",
        "-p:NuGetAudit=false", "-p:EnableSourceControlManagerQueries=false", "-p:UseSharedCompilation=false")


def build(args):
    subprocess.run(args, check=True, env=ENV, cwd=ROOT, timeout=240)


def verify_baseline():
    c.need(c.identity() == p.baseline(), "The original deployment has changed")
    c.need(c.sha(p.HERE/"Protocol.md") == p.PROTOCOL, "changed protocol")


def publish(directory):
    build(["dotnet", "publish", c.HERE/"Host", *OPTS,
           "--artifacts-path", directory/"build", "-o", directory/"aot",
           "-r", "osx-arm64", "--self-contained", "true", "-p:RuntimeFrameworkVersion=10.0.16",
           "-p:KernelDir="+str(directory/"kernel"), "-p:PublishAot=true",
           "-p:DebugType=None", "-p:DebugSymbols=false"])
    il = directory/"build/bin/Measure/release_osx-arm64"
    c.need(c.sha(il/"GiveNumeric.dll") == c.sha(directory/"kernel/GiveNumeric.dll"), "AOT kernel mismatch")


def proof(compiler, family, path):
    info = json.loads(subprocess.check_output(["dotnet", compiler, "project-analyze",
                      c.HERE/"Give"/(family+".gv.json")], cwd=ROOT, env=ENV))
    c.save(path/"proof.json", info)


def prepare():
    verify_baseline()
    LAB.mkdir(exist_ok=True, parents=True)
    old = LAB/"old"
    old.mkdir()
    for f in c.FAMILIES:
        origin, path = c.OUT/f, old/f
        shutil.copytree(origin/"kernel", path/"kernel")
        shutil.copyfile(origin/"plan.json", path/"plan.json")
        (path/"challenge.csv").write_bytes(csv(probes(f)))
        proof(c.LIBRARY, f, path)
        publish(path)
        print("Prepared", f, flush=True)


def checkout(path, ref):
    rev = subprocess.check_output(["git","rev-parse","--verify",ref+"^{commit}"], cwd=ROOT, text=True).strip()
    src = path/"source"
    src.mkdir()
    with subprocess.Popen(["git","archive",rev,"Contracts.cs","Format.cs","Frontend.cs","Compiler",
                           "Experiments/Library","Experiments/MapExecution","Experiments/Computation","Experiments/Runtime"],
                          stdout=subprocess.PIPE, cwd=ROOT) as proc:
        subprocess.run(["tar","-xf","-","-C",src], stdin=proc.stdout, check=True)
        c.need(proc.wait() == 0, "archive failure")
    build(["dotnet","build",src/"Experiments/Library",*OPTS,"--artifacts-path",path/"compiler"])
    return rev, path/"compiler/bin/Library/release/Monad.Library.dll"


def identity(base, rev):
    verify_baseline()
    pins = dict(base=c.REVISION, candidate=rev, protocol=p.PROTOCOL, controls=c.CONTROLS,
                environment={k:v for k,v in p.baseline().items() if k!="files"}, domains={}, challenges={},
                scripts={x.name:c.sha(x) for x in (p.HERE/"paired.py",p.HERE/"capture.py")})
    for f in c.FAMILIES:
        data = pins["domains"][f] = {}
        pins["challenges"][f] = c.sha(LAB/"old"/f/"challenge.csv")
        for role, path in (("old",LAB/"old"/f),("new",base/f)):
            host = c.OUT/f if role=="old" else path
            d = data[role] = {name:c.sha(path/name) for name in
                              ("plan.json","kernel/GiveNumeric.dll","kernel/GiveNumeric.wasm","aot/Measure")}
            for part in ("Measure","Measure.dll","libclrjit.dylib","libcoreclr.dylib","GiveNumeric.dll"):
                d["jit/"+part] = c.sha(host/"jit"/part)
            il = path/"build/bin/Measure/release_osx-arm64"
            d["aot-host"] = c.sha(il/"Measure.dll")
            d["aot-input"] = c.sha(il/"GiveNumeric.dll")
            api = c.read(path/"kernel/api.json")
            for key, name in (("assemblySha256","kernel/GiveNumeric.dll"),("wasmSha256","kernel/GiveNumeric.wasm"),
                              ("planSha256","plan.json")):
                c.need(api.pop(key) == d[name], "inconsistent artifact hash")
            d["api"] = api
            checks = c.read(path/"proof.json")["checks"]
            d["checks"] = len(checks)
            d["proven"] = sum(r["proven"] for r in checks)
            d["sizes"] = {k:(path/"kernel"/("GiveNumeric."+k)).stat().st_size for k in ("dll","wasm")}
        for part in ("native","control.wasm","cs-aot/Measure","cs-jit/GiveNumeric.dll"):
            data["old"][part] = c.sha(c.OUT/f/part)
    p.verify_pins(pins)
    return pins


def candidate(base, ref):
    verify_baseline()
    base.mkdir()
    rev, compiler = checkout(base, ref)
    for f in c.FAMILIES:
        path = base/f
        path.mkdir()
        plan = path/"plan.json"
        project = c.HERE/"Give"/(f+".gv.json")
        plan.write_bytes(subprocess.check_output(["dotnet",compiler,"project-plan",project],env=ENV))
        c.need(plan.read_bytes() == (c.OUT/f/"plan.json").read_bytes(), "changed plan "+f)
        proof(compiler, f, path)
        build(["dotnet",compiler,"build-pipeline",plan,path/"kernel"])
        shutil.copytree(c.OUT/f/"jit",path/"jit")
        shutil.copyfile(path/"kernel/GiveNumeric.dll",path/"jit/GiveNumeric.dll")
        publish(path)
        print("Built", f, flush=True)
    pins = identity(base,rev)
    c.save(base/"pins.json",pins)
    return pins


def launch(base, pins, f, case, pair, label, preflight=False):
    paths = p.invocation(f,case,pair,label,preflight)
    argv = [s.replace("@candidate",str(base)) for s in paths]
    start = time.monotonic_ns()
    proc = subprocess.run(argv,cwd=ROOT,env=ENV | c.CONTROLS,timeout=120,capture_output=True,text=True)
    row = dict(family=f,case=case,pair=pair,label=label,arm=pair if label in p.ROLES else label,
               argv=paths,code=proc.returncode,stdout=proc.stdout,stderr=proc.stderr,
               process_ns=time.monotonic_ns()-start)
    try:
        p.lines(row,pins["environment"],preflight)
    except Exception:
        c.save(base/"failure.json",row)
        raise
    return row


def preflight(base, pins):
    rows = [launch(base,pins,f,case,arm,role,True) for f in c.FAMILIES for case in (*c.CASES,"challenge")
            for arm in p.REFS for role in p.ROLES]
    c.save(base/"checks.json",rows)
    print("PASS",len(rows),"preflight launches",flush=True)
    return rows


def measure(base):
    pins = c.read(base/"pins.json")
    raw = dict(schema="give.numeric.paired.v1",pins=pins,blocks=[],loads=[])
    print("Waiting for timing lock",flush=True)
    with c.LOCK.open() as lock:
        fcntl.flock(lock,fcntl.LOCK_EX)
        c.need(pins == identity(base,pins["candidate"]), "deployment drift")
        (base/"raw").mkdir()
        raw["preflight"] = preflight(base,pins)
        for i in range(4):
            start = datetime.now(timezone.utc).isoformat()
            load = os.getloadavg()
            rows = [launch(base,pins,*item) for item in p.order(i)]
            raw["loads"].append(dict(start=start,end=datetime.now(timezone.utc).isoformat(),
                                     before=load,after=os.getloadavg()))
            raw["blocks"].append(rows)
            c.save(base/f"raw/{i}.json",rows)
            print("PASS block",i+1,len(rows),"launches",flush=True)
        c.need(pins == identity(base,pins["candidate"]), "deployment changed during run")
    summary = p.summarize(raw)
    with (base/"evidence.json.gz").open("xb") as file:
        file.write(gzip.compress(p.original.encode(raw), mtime=0))
    c.save(base/"summary.json",summary)
    print("PASS",summary["evidence"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("step",choices=("prepare","build","measure"))
    parser.add_argument("revision",nargs="?")
    args = parser.parse_args()
    if args.step == "prepare":
        prepare()
        return
    if not args.revision:
        parser.error("supply the candidate revision")
    ref = subprocess.check_output(["git","rev-parse","--verify",args.revision+"^{commit}"],cwd=ROOT,text=True).strip()
    base = LAB/ref
    if args.step == "build":
        preflight(base,candidate(base,ref))
    else:
        c.need(c.read(base/"pins.json")["candidate"] == ref,"wrong revision")
        measure(base)


if __name__ == "__main__":
    main()
