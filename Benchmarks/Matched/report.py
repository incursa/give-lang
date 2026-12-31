"""Audit raw measurements against the frozen campaign and recompute every aggregate."""
import argparse
import gzip
import hashlib
import json
import math
from datetime import datetime
from pathlib import Path
from statistics import median, stdev, mean

import campaign as c
from campaign import OUT, RAW, HERE, ROOT, FAMILIES, CASES, ARMS, need, read, save, sha
from fixtures import COUNT, csv, labels

TARGETS = {"jit": ("jit","cs-jit",1.10), "aot": ("aot","cs-aot",1.10),
           "native": ("aot","native",1.25), "wasm": ("wasm","c-wasm",1.20)}
NOTES = {"jit":"Identical managed loop and array ABI, self-contained JIT, tiering off.",
         "aot":"Identical managed loop and array ABI, separately linked Native AOT binaries.",
         "native":"Give Native AOT versus Clang -O3 C. Array ABI versus native arguments. No direct LLVM claim.",
         "wasm":"Same Node host, one multivalue Wasm call per query. Host BigInt marshaling is included."}
REPEATS = ("A", "B")
PINS = OUT/"pins.json"
SUMMARY = OUT/"summary.json"
BUNDLE = OUT/"evidence.json.gz"
ARCHIVED_BUNDLE = HERE/"evidence/evidence.json.gz"
ARCHIVED_SHA256 = "1591e6970b457af4e4f638f84477d1156dcafb6d32aaca6fd00bdc24bdeaa60c"
EVIDENCE_SHA256 = "efc014e81e030b94702db0bf4ed2e6de64c5446b1c1ba52296e45a983e59f56e"


def encode(obj):
    return json.dumps(obj, sort_keys=True, allow_nan=False, separators=(",",":")).encode()


def collect(partial=False):
    pins = read(PINS)
    need(c.identity() == pins, "source, host or executable drift")
    captures = {}
    for family in FAMILIES:
        for repeat in ("check", *REPEATS):
            path = RAW/family/(repeat+".json")
            if not path.exists() and partial:
                continue
            if not path.exists() and repeat != "check" and captures[family+"/check"]["failures"]:
                continue
            doc = read(path)
            need(doc["sha256"] == sha(PINS), "different campaign identity")
            # Retain relative arguments so replay does not expose absolute paths.
            for row in doc["launches"]:
                row["argv"] = [x.removeprefix(str(ROOT)+"/") for x in row["argv"]]
            captures[family+"/"+repeat] = doc
    return dict(schema="give.matched.raw.v1",pins=pins,captures=captures)


def stats(series):
    need(len(series)==9 and all(math.isfinite(x) and x>0 for x in series),"invalid observations")
    m = median(series)
    cv = stdev(series)/mean(series)
    return dict(median=m,min=min(series),max=max(series),cv=cv,
                variable=cv>.10 or max(series)-min(series)>.25*m)


def verified_launch(row, family, case, arm, pins, verify):
    need((row["case"],row["arm"])==(case,arm), "arm, case or order mismatch")
    argv = c.command(family,case,arm,verify)
    need(row["argv"]==[Path(x).relative_to(ROOT).as_posix() if Path(x).is_absolute() else x for x in argv],"changed arguments")
    if not verify:
        need(type(row["process_ns"]) is int and row["process_ns"]>0,"invalid process clock")
    samples = c.validate(row | dict(argv=argv), family, case, arm, pins, verify)
    if verify or case=="first":
        return samples
    # Recheck actual elapsed ticks and per-batch call accounting without using normalized times.
    raw = [list(map(int,line.split(","))) for line in row["stdout"].splitlines()[-12:]]
    need(all(r[2] == 10**9 for r in raw), "unexpected lab timer frequency")
    need(all(r[3] == -1 if arm in ("native","wasm","c-wasm") else r[3] >= 0 for r in raw),
         "allocation marker")
    need(sum(r[1] for r in raw) <= row["process_ns"],"kernel outside process clock")
    return samples


def family_vote(rows, limit):
    need(len(rows)==2 and [row["case"] for row in rows]==list(CASES),"both cases required")
    runs = {}
    for rep in REPEATS:
        ratio = median(row["runs"][rep]["ratio"] for row in rows)
        runs[rep] = dict(ratio=ratio,passed=ratio<=limit)
    ratio = median(row["ratio"] for row in rows)
    return dict(runs=runs,ratio=ratio,passed=ratio<=limit,
                disagreement=runs["A"]["passed"] != runs["B"]["passed"],
                variable=any(row["variable"] for row in rows))


def pair(give, ref, limit):
    a,b = stats(give),stats(ref)
    ratio = a["median"]/b["median"]
    return dict(give_ns=give,ref_ns=ref,give_stats=a,ref_stats=b,ratio=ratio,passed=ratio<=limit,
                variable=a["variable"] or b["variable"])


def summarize(bundle, partial=False):
    pins, raw = bundle["pins"],bundle["captures"]
    need(bundle["schema"]=="give.matched.raw.v1" and pins["revision"]==c.REVISION
         and pins["archive"]==c.ARCHIVE_SHA and pins["controls"]==c.CONTROLS
         and pins["version"]=="10.0.16","campaign metadata")
    need(pins["files"]["Benchmarks/Matched/Protocol.md"] == c.PROTOCOL_SHA, "protocol identity")
    for path in [HERE/"Protocol.md", HERE/"campaign.py", HERE/"fixtures.py"]:
        need(sha(path)==pins["files"][path.relative_to(ROOT).as_posix()], "changed protocol or generator")
    expected_pin = hashlib.sha256((json.dumps(pins,indent=2,allow_nan=False)+"\n").encode()).hexdigest()
    allowed = {f+"/"+rep for f in FAMILIES for rep in ("check", *REPEATS)}
    need(set(raw)<=allowed,"unexpected family or run")
    result = dict(schema="give.matched.v1",revision=c.REVISION,protocol_sha256=c.PROTOCOL_SHA,
                  evidence_sha256=hashlib.sha256(encode(bundle)).hexdigest(),
                  machine={k:pins[k] for k in ("cpu","cpus","os","version","sdk","node","clang")},
                  provisional=True,claim=False,clock="Steady",unit="ns/query",workers=1,
                  rows=[],families=[],failures=[],pending=[],process=[],controls=[],coverage={})
    intervals = []
    for family in FAMILIES:
        values, startup, proof, reasons = {}, {}, {}, []
        for case in (*CASES,"first"):
            work = c.work(family,case)
            need(pins["files"][f"tmp/matched/{family}/{case}.csv"]==work["input_sha256"],"changed input")
        for repeat in ("check",*REPEATS):
            key = family+"/"+repeat
            if key not in raw:
                if not reasons:
                    need(partial, "missing capture "+key)
                    result["pending"].append(key)
                continue
            doc = raw[key]
            check = repeat=="check"
            need(doc["family"]==family and doc["repeat"]==repeat and doc["sha256"]==expected_pin,"wrong capture identity")
            t0,t1 = (datetime.fromisoformat(doc[t]) for t in ("start","end"))
            need(t1>t0 and len(doc["load_start"])==len(doc["load_end"])==3,"host metadata")
            intervals.append((t0,t1))
            failed = {(x["case"],x["arm"]):x["reason"] for x in doc["failures"]}
            if failed:
                result["failures"].append(dict(family=family,repeat=repeat,failures=doc["failures"]))
                reasons.append("launch or validation failure in "+repeat)
            for row,(case,arm) in zip(doc["launches"],c.order(family,repeat,check),strict=True):
                need((row["case"],row["arm"])==(case,arm),"unbalanced order")
                if (case,arm) in failed:
                    continue
                samples = verified_launch(row,family,case,arm,pins,check)
                if case!="first" and arm in ("proof","checked"):
                    decision = list(map(int,row["stdout"].splitlines()[1].split(",")[1:]))
                    need(proof.setdefault(family,decision)==decision, "inconsistent proof counts")
                if not check:
                    if case=="first":
                        startup[arm,repeat] = row["process_ns"]/1e6
                    else:
                        values[case,arm,repeat] = samples
        if reasons or any(x.startswith(family+"/") for x in result["pending"]):
            for target in TARGETS:
                result["families"].append(dict(family=family,target=target,validated=False,provisional=True,
                                               excluded=reasons or ["pending"]))
            continue
        for arm in ARMS:
            result["process"].append(dict(family=family,engine=arm,clock="Fresh one-query process",
                                          ms={rep:startup[arm,rep] for rep in REPEATS},eligible=False,
                                          input_sha256=c.work(family,"first")["input_sha256"]))
        for case in CASES:
            result["controls"].append(dict(family=family,case=case,checks=proof[family][0],proven=proof[family][1],
                eligible=False, queries_per_sample=COUNT,
                runs={rep:{a:values[case,a,rep] for a in ("proof","checked")} for rep in REPEATS}))
        for target,(give,reference,limit) in TARGETS.items():
            rows = []
            for case in CASES:
                runs = {rep:pair(values[case,give,rep],values[case,reference,rep],limit) for rep in REPEATS}
                ratio = median(run["ratio"] for run in runs.values())
                shift = runs["B"]["ratio"]/runs["A"]["ratio"] - 1
                queries = COUNT*c.passes(give)
                row = dict(family=family,case=case,target=target,give=give,reference=reference,threshold=limit,
                           runs=runs,ratio=ratio,passed=ratio<=limit,validated=True,provisional=True,
                           queries_per_sample=queries,work=c.work(family,case),notes=NOTES[target],
                           variable=any(r["variable"] for r in runs.values()) or abs(shift)>.10,
                           ratio_shift=shift,investigate=target=="native" and all(r["ratio"]>2 for r in runs.values()))
                if target=="wasm":
                    row["wasm_per_sample"] = dict(calls=queries,directional_crossings=2*queries,
                        argument_bytes=32*queries,result_bytes=12*queries,linear_memory_bytes=0,imports=0)
                rows.append(row)
            result["rows"].extend(rows)
            result["families"].append(dict(family=family,target=target,threshold=limit,validated=True,
                                           provisional=True,**family_vote(rows,limit)))
    intervals.sort()
    need(all(end<=start for (_,end),(start,_) in zip(intervals,intervals[1:])),"overlapping captures")
    for target in TARGETS:
        votes = [f for f in result["families"] if f["target"]==target and f["validated"]]
        result["coverage"][target] = dict(validated=len(votes),declared=len(FAMILIES),
            within=sum(x["passed"] for x in votes),repeat_disagreements=sum(x["disagreement"] for x in votes))
    result["complete"] = not result["pending"]
    return result


def archive_summary():
    """Recompute all rows from the checked-in evidence. Requires no scratch files."""
    need(sha(ARCHIVED_BUNDLE)==ARCHIVED_SHA256, "archived gzip digest")
    bundle = json.loads(gzip.decompress(ARCHIVED_BUNDLE.read_bytes()))
    for name, digest in bundle["pins"]["files"].items():
        if name.startswith("Benchmarks/Matched/"):
            need(sha(ROOT/name)==digest, "changed campaign source " + name)
    data = summarize(bundle)
    need(data["evidence_sha256"]==EVIDENCE_SHA256, "archived evidence identity")
    return data


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("action",choices=("partial","seal","verify","replay","archived"))
    cli.add_argument("--output",type=Path,help="optional new summary file for archived replay")
    args = cli.parse_args()
    if args.action=="archived":
        summary = archive_summary()
        if args.output:
            with args.output.open("x",encoding="utf-8") as output:
                output.write(json.dumps(summary,indent=2,allow_nan=False)+"\n")
        print(summary["coverage"],summary["evidence_sha256"])
        return
    if args.output:
        cli.error("--output is only for archived replay")
    if args.action=="replay":
        bundle = json.loads(gzip.decompress(BUNDLE.read_bytes()))
    else:
        bundle = collect(args.action=="partial")
    summary = summarize(bundle,args.action=="partial")
    if args.action=="partial":
        save(OUT/"partial.json",summary)
    elif args.action=="seal":
        need(not BUNDLE.exists() and not SUMMARY.exists(),"evidence exists")
        BUNDLE.write_bytes(gzip.compress(json.dumps(bundle,allow_nan=False).encode(),mtime=0))
        save(SUMMARY,summary)
    else:
        need(read(SUMMARY)==summary,"changed summary")
        need(json.loads(gzip.decompress(BUNDLE.read_bytes()))==bundle,"raw bundle mismatch")
    print(summary["coverage"],"pending",len(summary["pending"]),"failures",summary["failures"])


if __name__ == "__main__":
    main()
