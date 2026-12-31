"""Verify caller controls and measure separately from the five-family campaign."""
import argparse
from collections import Counter
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
import random
import re
from statistics import median
import subprocess
import sys
import time

from build import ARMS, DOMAINS, HERE, OUT, c, hosts
import challenge
import report

PIN = OUT/"pins.json"
SUMMARY = OUT/"summary.json"
BUNDLE = OUT/"evidence.json.gz"
REPS = ("A","B")
CHECK = ("valid","mixed","boundary")
COMPARISONS = (("aot","native"),("aot","cs-aot"),("jagged","native"),("array","jagged"),
               ("host-array","array"),("host-values","jagged"),("aot","host-array"),("aot","host-values"))


def code(name, arm):
    if arm in ("native","cs-aot","aot"):
        path = c.OUT/name/arm
    else:
        path = OUT/name/arm
    return path if arm in ("native","array","jagged") else path/"Measure"


def dataset(name, case):
    return challenge.OUT/(name+".csv") if case=="boundary" else c.OUT/name/(case+".csv")


def command(name,case,arm,check):
    return [str(code(name,arm)), str(dataset(name,case)), "1024", "0" if check else "9"]


def relative(args):
    return [Path(x).relative_to(c.ROOT).as_posix() if Path(x).is_absolute() else x for x in args]


def order(name,rep):
    rows = [(case,arm) for case in (CHECK if rep=="check" else c.CASES) for arm in ARMS]
    if rep!="check":
        random.Random(621203+DOMAINS.index(name)).shuffle(rows)
        if rep=="B":
            rows.reverse()
    return rows


def check_call(exe, entry):
    symbols = exe.parent/"Measure.dSYM/Contents/Resources/DWARF/Measure"
    nm = subprocess.check_output(["nm",symbols],text=True)
    addr = int(re.search(r"^([0-9a-f]+) \w _"+entry+r"$",nm,re.M)[1],16)
    main = int(re.search(r"^([0-9a-f]+) \w _Measure_Program___Main__$",nm,re.M)[1],16)
    dis = subprocess.check_output(["xcrun","llvm-objdump","-d",f"--start-address={main}",
                                   f"--stop-address={main+16384}",exe],text=True)
    calls = re.findall(r"^([a-f0-9]+):.*\bbl\s+0x"+f"{addr:x}"+r"\b",dis,re.M)
    c.need(calls,"missing direct call "+entry)
    return dict(target=entry,calls=calls,symbol_sha256=c.sha(symbols))


def pins():
    primary = c.read(c.OUT/"pins.json")
    c.need(c.identity()==primary,"changed primary inputs")
    c.need(c.read(c.OUT/"summary.json")["evidence_sha256"]==report.EVIDENCE_SHA256,"wrong parent")
    files = [f for f in HERE.iterdir() if f.suffix in (".py",".md",".cs",".csproj",".c")]
    files += [c.HERE/"challenge.py"]
    for arm,source in hosts().items():
        path = OUT/(arm+".c")
        c.need(path.read_text()==source,"changed diagnostic caller")
    links = {}
    for name in DOMAINS:
        files.append(OUT/name/"bridge.o")
        for case in CHECK:
            data = challenge.probes(name) if case=="boundary" else c.labels(name,case)
            path = dataset(name,case)
            c.need(path.read_bytes()==c.csv(data),"changed bridge corpus")
            files.append(path)
        for arm in ARMS:
            binary = code(name,arm)
            files.append(binary)
            if arm.startswith("host-"):
                links[name+"/"+arm] = check_call(binary,"run" if arm=="host-values" else "run_array")
    return dict(primary=report.EVIDENCE_SHA256, links=links, env=c.CONTROLS,
                files={p.relative_to(c.ROOT).as_posix():c.sha(p) for p in sorted(files)})


def validate(row,name,case,arm,check):
    c.need(row["argv"]==relative(command(name,case,arm,check)), "bridge arguments")
    c.need(row["case"]==case and row["arm"]==arm and row["code"]==0 and not row["stderr"],"invalid launch")
    managed = arm not in ("native","array","jagged")
    lines = row["stdout"].splitlines()
    c.need(lines.pop(0)==("10.0.16,False,1" if managed else "native"),"bridge deployment")
    if check:
        c.need(not lines,"unexpected preflight samples")
        return []
    c.need(len(lines)==12,"bridge sample count")
    work = c.work(name,case)
    expected = (1024*work["status_sum"],1024*work["failures"],1024*work["payload_sum"]%2**64)
    raw = []
    for trial,line in enumerate(lines,-3):
        i,elapsed,hz,allocated,sts,failed,total = map(int,line.split(","))
        c.need(trial==i and elapsed>0 and hz==10**9 and allocated==(0 if managed else -1),"unexpected timer or allocation")
        c.need((sts,failed,total)==expected,"bridge work mismatch")
        raw.append(elapsed)
    c.need(sum(raw)<=row["process_ns"],"invalid process envelope")
    return [v/(1024*c.COUNT) for v in raw[3:]]


def acquire(name,rep):
    target = OUT/name/(rep+".json")
    c.need(not target.exists(),"existing diagnostic "+str(target))
    check = rep=="check"
    doc = dict(name=name,repeat=rep,start=datetime.now(timezone.utc).isoformat(),
               load_start=os.getloadavg(),launches=[],failures=[])
    env = c.ENV|c.CONTROLS
    for case,arm in order(name,rep):
        cmd = command(name,case,arm,check)
        row = dict(case=case,arm=arm,argv=relative(cmd))
        doc["launches"].append(row)
        try:
            start = time.perf_counter_ns()
            process = subprocess.run(cmd,cwd=c.ROOT,env=env,capture_output=True,timeout=120)
            elapsed = time.perf_counter_ns()-start
            row.update(code=process.returncode,stdout=process.stdout.decode(),stderr=process.stderr.decode())
            if not check:
                row["process_ns"] = elapsed
            validate(row,name,case,arm,check)
        except Exception as error:
            doc["failures"].append(dict(arm=arm,case=case,reason=str(error)))
    doc.update(end=datetime.now(timezone.utc).isoformat(),load_end=os.getloadavg())
    c.save(target,doc)
    print(name,rep,len(doc["launches"]),doc["failures"],flush=True)
    c.need(not doc["failures"],"failed diagnostic")


def bundle():
    identity = c.read(PIN)
    c.need(pins()==identity,"changed diagnostic artifacts")
    return dict(pins=identity,reports=[c.read(OUT/n/(rep+".json")) for n in DOMAINS for rep in ("check",*REPS)])


def summarize(raw):
    c.need(raw["pins"]["primary"]==report.EVIDENCE_SHA256 and raw["pins"]["env"]==c.CONTROLS,"wrong campaign")
    for path, digest in raw["pins"]["files"].items():
        if path.startswith("Benchmarks/Matched/"):
            c.need(c.sha(c.ROOT/path)==digest,"changed diagnostic source")
    samples,intervals = {},[]
    for doc,(name,rep) in zip(raw["reports"],((n,k) for n in DOMAINS for k in ("check",*REPS)),strict=True):
        c.need((doc["name"],doc["repeat"])==(name,rep) and not doc["failures"],"report identity")
        intervals.append((doc["start"],doc["end"]))
        for row,(case,arm) in zip(doc["launches"],order(name,rep),strict=True):
            series = validate(row,name,case,arm,rep=="check")
            if series:
                samples[name,case,rep,arm]=series
    intervals.sort()
    c.need(all(b<=x for (_,b),(x,_) in zip(intervals,intervals[1:])),"overlapping processes")
    rows = []
    for name in DOMAINS:
        for case in c.CASES:
            runs = {}
            for rep in REPS:
                times = {a:report.stats(samples[name,case,rep,a]) for a in ARMS}
                ratios = {x+"/"+y:times[x]["median"]/times[y]["median"] for x,y in COMPARISONS}
                runs[rep] = dict(ns_per_query=times,ratios=ratios)
            ratios = {k:median(runs[rep]["ratios"][k] for rep in REPS) for k in runs["A"]["ratios"]}
            variable = [a for a in ARMS if any(v["ns_per_query"][a]["variable"] for v in runs.values())]
            shifts = [k for k in ratios if abs(runs["B"]["ratios"][k]/runs["A"]["ratios"][k]-1)>.10]
            rows.append(dict(family=name,case=case,runs=runs,ratios=ratios,variable=variable,ratio_shifts=shifts))
    return dict(schema="give.matched.bridge.v1",eligible=False,primary=report.EVIDENCE_SHA256,rows=rows,
                hash=report.hashlib.sha256(report.encode(raw)).hexdigest())


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("action",choices=("check","measure","verify","replay"))
    action = cli.parse_args().action
    if action=="check":
        c.need(not PIN.exists(),"preflight already sealed")
        c.save(PIN,pins())
        for name in DOMAINS:
            acquire(name,"check")
    elif action=="measure":
        c.need(pins()==c.read(PIN),"changed diagnostic")
        for name in DOMAINS:
            c.need(not c.read(OUT/name/"check.json")["failures"],"check failed")
        print("Waiting on shared lock",flush=True)
        with c.LOCK.open("r") as lock:
            fcntl.flock(lock,fcntl.LOCK_EX)
            for name in DOMAINS:
                for rep in REPS:
                    acquire(name,rep)
        data = bundle()
        summary = summarize(data)
        BUNDLE.write_bytes(gzip.compress(json.dumps(data,allow_nan=False).encode(),mtime=0))
        c.save(SUMMARY,summary)
    else:
        data = json.loads(gzip.decompress(BUNDLE.read_bytes()))
        if action=="verify":
            c.need(bundle()==data,"raw bridge record changed")
        c.need(summarize(data)==c.read(SUMMARY),"changed diagnostic summary")
        print("PASS",action)


if __name__=="__main__":
    main()
