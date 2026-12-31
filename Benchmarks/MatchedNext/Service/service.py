"""Reuse the bounded streams launch protocol with an independent service oracle."""
import argparse
import fcntl
import gzip
import json
from pathlib import Path
import struct
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import run
from fixtures import Case

PIN = "e7241cd26c576904bca2e94e958477ba570017242236a034c529e8c5059586a6"


def cases():
    for name in ("rare", "dense", "gate", "read", "zero", "publish", "cancel", "denied", "suspended"):
        timed = name in ("rare", "dense")
        data = b"".join(struct.pack("<i", i+1) for i in range(2048 if timed else 5))
        yield Case("Quote", name, int(timed), data)


def oracle(case):
    status = "ok"
    requests = gates = reads = publishes = commits = replies = 0
    digest = 14695981039346656037
    trace = []

    def event(marker, value):
        nonlocal digest
        trace.append(marker + str(value))
        for part in (ord(marker), value % 2**32):
            digest = (digest ^ part) * 1099511628211 % 2**64

    for (n,) in struct.iter_unpack("<i", case.data):
        requests += 1
        if case.name == "cancel":
            status = "cancelled"
            break
        fault = case.name if n == 3 else None
        gates += 1
        event("G", n)
        if fault == "gate":
            status = "gate"
            break
        allowed = {"rare": n % 16 == 0, "dense": n % 16 != 0, "denied": n != 3}.get(case.name, True)
        event("g", int(allowed))
        receipt = -1
        if allowed:
            reads += 1
            event("R", n)
            if fault == "read":
                status = "read"
                break
            factor = 0 if fault == "zero" else n % 19 + 10
            event("r", factor)
            if not factor:
                status = "division by zero"
                break
            amount = 12000 // factor + n
            publishes += 1
            event("P", amount)
            if fault == "publish":
                status = "publish"
                break
            commits += 1
            receipt = amount + 7
            event("p", receipt)
        replies += 1
        event("O", receipt)
    fields = (status, requests, gates, reads, publishes, commits, replies, digest)
    return "|".join(map(str, fields)), ",".join(trace)


def harness():
    fixed = {s: run.digest(HERE / s) for s in ("Protocol.md", "Quote.msf", "Quote.msproj.json",
                                                "Driver.cs", "Driver.csproj", "compile.sh", "service.py")}
    fixed.update({"../" + s: run.digest(HERE.parent / s) for s in ("run.py", "fixtures.py")})
    return fixed


def fixtures(inputs):
    return {c.file: dict(queries=c.queries, sha=c.sha, oracle=run.sha(run.encode(v))) for c, v in inputs.items()}


def pins(parent, work, inputs, source, archive):
    streams = run.load(parent / "pins.json")
    run.require(streams["source"] == source, "unexpected parent")
    # Recheck the source, host and exact compiler closure against the parent campaign.
    parent_inputs = {c: run.oracle(c) for c in run.cases()}
    run.require(streams == run.identity(parent, archive, parent_inputs), "parent drift")
    for case in inputs:
        run.require(run.digest(work / "inputs" / case.file) == case.sha, "input drift")
    binaries = {str(p.relative_to(work)): run.digest(p) for p in sorted((work / "Quote").glob("*/*"))
                if p.is_file() and p.suffix != ".pdb"}
    api = run.load(work / "Quote/lib/api.json")
    run.require(api["assemblySha256"].lower() == binaries["Quote/lib/Quoting.dll"], "assembly")
    run.require(api["runtimeSha256"].lower() == binaries["Quote/lib/Monad.Runtime.dll"], "runtime")
    return dict(source=source, host=streams["host"], parent_sha256=run.sha(run.encode(streams)),
                controls=run.CONTROLS, harness=harness(), fixtures=fixtures(inputs), binaries=binaries)


def main(args):
    source = run.origin(args.archive)
    key = source["revision"][:7]
    parent = run.OUT / key
    work = run.OUT / "service" / key
    run.require(run.digest(HERE / "Protocol.md") == PIN, "protocol changed")
    if args.action == "build":
        work.mkdir(parents=True)
        with (work / "publish.log").open("xb") as log:
            subprocess.run(["sh", HERE / "compile.sh", work, parent / "build/bin/Library/release/Monad.Library.dll"],
                           check=True, stdout=log, stderr=subprocess.STDOUT)
        return
    inputs = {c: oracle(c) for c in cases()}
    if args.action == "check":
        (work / "inputs").mkdir()
        for case in inputs:
            (work / "inputs" / case.file).write_bytes(case.data)
        run.write(work / "pins.json", pins(parent, work, inputs, source, args.archive))
        run.collect(work, "check", inputs)
        return
    fixed = run.load(work / "pins.json")
    run.require(fixed == pins(parent, work, inputs, source, args.archive), "changed pins")
    run.validate(run.read_rows(work, "check"), "check", inputs)
    if args.action == "measure":
        print("waiting for", run.LOCK, flush=True)
        run.LOCK.parent.mkdir(parents=True, exist_ok=True)
        with run.LOCK.open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            for phase in "AB":
                run.collect(work, phase, inputs)
        run.require(fixed == pins(parent, work, inputs, source, args.archive), "changed during measurement")
    raw = dict(pins=fixed)
    for phase in ("check", "A", "B"):
        raw[phase] = run.read_rows(work, phase)
        run.validate(raw[phase], phase, inputs)
    archive = work / "evidence.json.gz"
    if args.action == "measure":
        with archive.open("xb") as output:
            output.write(gzip.compress(run.encode(raw), mtime=0))
    run.require(gzip.decompress(archive.read_bytes()) == run.encode(raw), "evidence changed")
    print("PASS", key, run.sha(run.encode(raw)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=["build", "check", "measure", "verify"])
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    main(args)
