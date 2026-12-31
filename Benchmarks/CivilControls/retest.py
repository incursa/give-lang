"""Recheck the Civil gap on the matched executable and the existing caller variants."""
import argparse
import gzip
import json
from pathlib import Path
import random
from statistics import median
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/"Matched"/"Bridge"))
import diagnose as d
from diagnose import c
from campaign import need

NAME = "civil"
CANDIDATE = "b43f9c77455ed04cdb80e77116e45f7b960ef5ac"
PREFIX = f"tmp/matched-delta/{CANDIDATE}/civil/aot/Measure"
RATIOS = (*d.COMPARISONS, ("cs-aot","native"), ("cs-aot","host-array"))


def read(path):
    return json.loads(gzip.decompress(path.read_bytes()))


def inputs():
    old = read(c.HERE/"evidence/bridge.json.gz")
    delta = read(HERE.parent/"MatchedDelta/evidence.json.gz")
    need(delta["pins"]["candidate"] == CANDIDATE and delta["pins"]["controls"] == old["pins"]["env"]
         == c.CONTROLS, "compiler or environment drift")
    files = {k:v for k,v in old["pins"]["files"].items() if "civil" in k and "/aot/" not in k}
    files[PREFIX] = delta["pins"]["domains"][NAME]["new"]["aot/Measure"]
    return files


def order(i):
    if i < 0:
        return d.order(NAME,"check")
    items = [(case,arm) for case in c.CASES for arm in d.ARMS]
    random.Random(73193+i//2).shuffle(items)
    return items[::-1] if i%2 else items


def command(case,arm,check):
    args = d.relative(d.command(NAME,case,arm,check))
    if arm == "aot":
        args[0] = PREFIX
    return args


def verify(row,case,arm,check):
    need(row["argv"] == command(case,arm,check), "wrong executable")
    # Apply the old work and timing checks after independently validating the new path.
    return d.validate(dict(row,argv=d.relative(d.command(NAME,case,arm,check))),NAME,case,arm,check)


def summarize(raw):
    need(raw["files"] == inputs() and raw["protocol"] == c.sha(HERE/"Protocol.md"), "changed inputs")
    series = {}
    for block,rows in zip(range(-1,8),raw["launches"],strict=True):
        for row,(case,arm) in zip(rows,order(block),strict=True):
            samples = verify(row,case,arm,block < 0)
            if block >= 0:
                series[case,arm,block] = d.report.stats(samples)
    result = {}
    for case in c.CASES:
        def med(arm,i):
            return series[case,arm,i]["median"]
        ns = {arm:median(med(arm,i) for i in range(8)) for arm in d.ARMS}
        variable = {arm:sum(series[case,arm,i]["variable"] for i in range(8)) for arm in d.ARMS}
        ratios = {}
        for a,b in RATIOS:
            reps = [median(med(a,j)/med(b,j) for j in (i,i+1)) for i in range(0,8,2)]
            ratios[a+"/"+b] = dict(median=median(reps),repeats=reps)
        result[case] = dict(ns=ns,variable=variable,ratios=ratios)
    return result


def capture(path):
    import fcntl
    raw = dict(files=inputs(),protocol=c.sha(HERE/"Protocol.md"),launches=[])
    def check():
        for filename,digest in raw["files"].items():
            need(c.sha(c.ROOT/filename) == digest, "changed "+filename)
    with c.LOCK.open() as lock, path.open("xb") as output:
        print("waiting for timing lock",flush=True)
        fcntl.flock(lock,fcntl.LOCK_EX)
        check()
        for block in range(-1,8):
            rows = []
            for case,arm in order(block):
                args = command(case,arm,block<0)
                start = time.monotonic_ns()
                p = subprocess.run(args,cwd=c.ROOT,env=c.ENV|c.CONTROLS,capture_output=True,text=True,timeout=90)
                rows.append(dict(case=case,arm=arm,argv=args,code=p.returncode,stdout=p.stdout,stderr=p.stderr,
                                 process_ns=time.monotonic_ns()-start))
            raw["launches"].append(rows)
            try:
                for row in rows:
                    verify(row,row["case"],row["arm"],block<0)
            except Exception:
                output.write(gzip.compress(d.report.encode(raw),mtime=0))
                raise
            print("PASS block",block,len(rows),flush=True)
        check()
        output.write(gzip.compress(d.report.encode(raw),mtime=0))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--capture",type=Path)
    parser.add_argument("--full",action="store_true")
    args = parser.parse_args()
    if args.capture:
        capture(args.capture)
    result = summarize(read(args.capture or HERE/"evidence.json.gz"))
    if args.full:
        print(json.dumps(result,indent=2))
    else:
        for case,values in result.items():
            print(case,"ns",{k:round(v,3) for k,v in values["ns"].items()})
            print("variable",values["variable"])
            for pair,r in values["ratios"].items():
                print(pair,round(r["median"],3),[round(x,3) for x in r["repeats"]])
