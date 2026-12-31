"""Measure the four-entry calendar over the production JSONL service."""
from collections import Counter
from datetime import datetime, timezone
import argparse
import gzip
from hashlib import sha256
import json
import os
from pathlib import Path
import random
import select
import subprocess
import sys
from time import perf_counter_ns

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from Domain.measure import GIVE, LIMIT, ROOT, RUNTIME, SOURCE, deployed, digest, publish, tool
from resources import observe, require

ENGINES = ("control", "checked", "proof")
WORKERS = (1, 4, 8)
RATE = 1000
WARMUP = 1024
BULK = 8192
PACED = 2048


def identities(folder):
    files = [folder / "time.json", folder / "service.json"]
    for directory in ("control", "give"):
        files.extend(deployed(folder / directory))
    return sha256(json.dumps([(str(p.relative_to(folder)), digest(p)) for p in files]).encode()).hexdigest()


def build(folder):
    require(os.environ.get("GIVE_RUNTIME_VERSION") == RUNTIME, "Set GIVE_RUNTIME_VERSION=10.0.16")
    folder.mkdir(parents=True)
    module, package = folder / "time.json", folder / "service.json"
    module.write_bytes(tool(GIVE, "pack", "Incursa.Time", SOURCE / "Instants.gv", SOURCE / "Periods.gv"))
    package.write_bytes(tool(GIVE, "package", "--module", module, digest(module),
                             SOURCE / "Calendar.gv", SOURCE / "Booking.gv"))
    # Share reference builds as well as sources. A separate artifacts path
    # embeds a different PDB name in the same library on each side.
    publish(ROOT / "Experiments/RequestHost", folder / "give", artifacts=folder / "shared")
    publish(HERE, folder / "control", artifacts=folder / "shared")
    def dependencies(directory, main):
        return {p.name: digest(p) for p in deployed(folder / directory) if not p.name.startswith(main)}
    production = dependencies("give", "RequestHost")
    require({"Monad.MapExecution.dll", "Monad.Computation.dll", "System.Private.CoreLib.dll"} <= production.keys()
            and production == dependencies("control", "CalendarControl"), "Service dependencies differ")
    facts = dict(runtime=RUNTIME, sdk=tool("dotnet", "--version").decode().strip(),
                 module=digest(module), package=digest(package), deployment=identities(folder),
                 service=digest(ROOT / "Experiments/RequestHost/EntryService.cs"))
    (folder / "build.json").write_text(json.dumps(facts, indent=2))
    print("PASS pinned library and service", facts["package"], flush=True)


def requests(count, start=0):
    """One deterministic mix. The optional provider would fault if requested."""
    require(count % 16 == 0, "Need complete blocks of requests")
    frames, answers, counts = [], {}, Counter(Header=0)
    rng = random.Random(90201 + start)
    for index in range(count):
        j = index % 16
        entry = ("Book" if j < 10 else "Overlap" if j < 12 else "Duration" if j < 14 else "Contains")
        policy = "deny" if j == 7 else "cancel" if j == 8 else "allow"
        a, b = sorted([rng.randrange(LIMIT + 1), rng.randrange(LIMIT + 1)])
        c, d = sorted([rng.randrange(LIMIT + 1), rng.randrange(LIMIT + 1)])
        if j == 0:
            c = b
            d = LIMIT
        if j in (7, 8, 9):
            # Denial and cancellation must bypass invalid arguments.
            a = -1
        if j == 11:
            c, d = LIMIT, 0
        if j == 13:
            b = LIMIT + 1
        if j == 15:
            c = b
        args = [a, b] if entry == "Duration" else [a, b, c] if entry == "Contains" else [a, b, c, d]
        key = str(start + index)
        query = dict(id=key, entry="Calendar.Api." + entry, args=list(map(str, args)), policy=policy,
                     header="unused")
        frames.append((json.dumps(query, separators=(",", ":")) + "\n").encode())
        calls = ["Admit"] if entry == "Book" else []
        failure, value = None, None
        if policy == "deny":
            value = "-1"
        elif policy == "cancel":
            failure = "Cancelled"
        elif not (0 <= a <= b <= LIMIT) or (entry in ("Book", "Overlap") and not (0 <= c <= d <= LIMIT)):
            failure = "Contract"
        elif entry == "Duration":
            value = str(b - a)
        elif entry == "Contains":
            value = a <= c < b
        else:
            value = str(max(0, min(b, d) - max(a, c)))
            if entry == "Book":
                calls.append("Publish")
        counts.update([entry, failure or "success", *calls])
        answers[key] = dict(id=key, failure=failure, value=value, calls=calls, publication=None)
    return frames, answers, dict(counts)


def verify(case, chunks, prior):
    frames, expected, counts = case
    arrivals = {}
    sequences = set()
    pending = b""
    for timestamp, block in chunks:
        *lines, pending = (pending + block).split(b"\n")
        for line in lines:
            result = json.loads(line)
            key = result["id"]
            require(key in expected and key not in arrivals, ("Uncorrelated response", key))
            arrivals[key] = timestamp
            wanted = expected[key]
            if "Publish" in wanted["calls"]:
                publication = result["publication"]
                seq = publication["sequence"]
                require(type(seq) is int and seq not in sequences, "Invalid or repeated publication sequence")
                sequences.add(seq)
                wanted = wanted | dict(publication=dict(sequence=seq, value=wanted["value"]))
            require(type(result["value"]) is type(wanted["value"]) and result == wanted,
                    ("Value, failure, demand or publication mismatch", wanted, result))
    require(not pending and len(arrivals) == len(frames), "Missing or partial responses")
    require(sequences == set(range(prior + 1, prior + counts["Publish"] + 1)), "Publication gap")
    return [arrivals[key] for key in expected]


def exchange(child, frames, rate):
    # Do not wait for one response before scheduling the next. Read complete
    # frames off the pipe in bulk. Parse and verify after the timed region.
    fd = child.stdin.fileno()
    output = child.stdout.fileno()
    os.set_blocking(fd, False)
    payload = memoryview(b"".join(frames))
    step = 1_000_000_000 // rate if rate else 0
    sent, chunks = [], []
    offset, received = 0, 0
    start = perf_counter_ns()
    while received < len(frames):
        now = perf_counter_ns()
        require(now - start < 60_000_000_000, "Service timed out")
        left = offset < len(payload)
        wait = start + step * len(sent) - now if left else 0
        ready = left and wait <= 0
        timeout = wait / 1e9 if wait > 0 else 1.0
        reads, writes, _ = select.select([output], [fd] if ready else [], [], timeout)
        if reads:
            data = os.read(output, 65536)
            arrived = perf_counter_ns()
            if not data:
                raise ValueError(("Premature EOF", child.poll(), received))
            chunks.append((arrived, data))
            received += data.count(b"\n")
        if writes:
            # Individual paced frames are below PIPE_BUF. No partial writes.
            part = frames[len(sent)] if rate else payload[offset:offset+65536]
            before = perf_counter_ns()
            try:
                n = os.write(fd, part)
            except BlockingIOError:
                continue
            if rate:
                require(n == len(part), "Partial paced frame")
                sent.append(before)
            offset += n
    require(received == len(frames) and offset == len(payload), "Wrong number of replies")
    return start, sent, chunks


def sample(folder, engine, workers, warmup, case, rate):
    command = [folder / ("control/CalendarControl" if engine == "control" else "give/RequestHost"),
               "--serve", folder / "service.json", "--calendar", "--workers", str(workers)]
    if engine == "checked":
        command.append("--checked")
    environment = os.environ | dict(LC_ALL="C", DOTNET_TieredCompilation="0", DOTNET_PROCESSOR_COUNT=str(workers))
    with observe() as usage:
        launched = perf_counter_ns()
        with subprocess.Popen(command, env=environment, stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0) as child:
            try:
                _, _, first = exchange(child, warmup[0], 0)
                start, sent, chunks = exchange(child, case[0], rate)
                child.stdin.close()
                require(child.wait(timeout=15) == 0 and not child.stdout.read(), "Bad exit or trailing output")
                finished = perf_counter_ns()
            finally:
                if child.returncode is None:
                    child.kill()
    verify(warmup, first, 0)
    arrivals = verify(case, chunks, warmup[2]["Publish"])
    result = dict(ms=(max(arrivals) - start) / 1e6, processMs=(finished - launched) / 1e6, **usage[0])
    if rate:
        expected = [start + i * (1_000_000_000 // rate) for i in range(len(arrivals))]
        require(len(sent) == len(expected) and all(a >= s >= p for a, s, p in zip(arrivals, sent, expected)),
                "Early send or uncorrelated timestamp")
        result["scheduleLagNs"] = [s - p for s, p in zip(sent, expected)]
        result["latencyNs"] = [a - p for a, p in zip(arrivals, expected)]
    return result


def describe(case):
    return dict(input=sha256(b"".join(case[0])).hexdigest(), counts=case[2], requests=len(case[0]))


CASES = ("duration", "contains", "overlap", "approved", "denied", "contract", "cancelled")


def profile(folder):
    order = list(ENGINES)
    random.Random(1290).shuffle(order)
    rows = []
    for engine in order:
        output = subprocess.check_output([folder / "control/CalendarControl", "--profile",
                                          folder / "service.json", engine], timeout=120,
                                         env=os.environ | dict(DOTNET_TieredCompilation="0", DOTNET_PROCESSOR_COUNT="1"))
        samples = [json.loads(line) for line in output.splitlines()]
        require([(r["name"], r["trial"]) for r in samples] == [(name, i) for name in CASES for i in range(9)]
                and all(r["engine"] == engine and r["bytes"] > 0 and r["ns"] > 0 and
                        r["count"] == (256 if r["name"] in ("cancelled", "contract") else 4096)
                        for r in samples), "Unexpected entry profile")
        rows.extend(samples)
    return rows


def measure(folder, path, smoke):
    require(not path.exists(), "Choose a new output file")
    built = json.loads((folder / "build.json").read_bytes())
    require(built["deployment"] == identities(folder), "Service deployment changed")
    warmup = requests(64 if smoke else WARMUP)
    result = dict(smoke=smoke, started=datetime.now(timezone.utc).isoformat(), build=built, warmup=describe(warmup))
    order = [(engine, w) for engine in ENGINES for w in WORKERS]
    rng = random.Random(8191)
    for phase, count, rate, trials in [("bulk", BULK, 0, 9), ("paced", PACED, RATE, 3)]:
        case = requests(64 if smoke else count, len(warmup[0]))
        result[phase] = describe(case) | dict(rate=rate, samples=[])
        for trial in range(0 if smoke or rate else -1, 1 if smoke else trials):
            rng.shuffle(order)
            for engine, workers in order:
                row = sample(folder, engine, workers, warmup, case, rate)
                if trial >= 0:
                    result[phase]["samples"].append(dict(engine=engine, workers=workers, trial=trial, **row))
        print("PASS", phase, describe(case), len(result[phase]["samples"]), "observed runs", flush=True)
    if not smoke:
        result["direct"] = profile(folder)
        print("PASS entry timing and allocation", len(result["direct"]), "samples", flush=True)
    result["finished"] = datetime.now(timezone.utc).isoformat()
    path.write_bytes(gzip.compress(json.dumps(result, separators=(",", ":"), allow_nan=False).encode(), mtime=0))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("work", type=Path)
    parser.add_argument("--build", action="store_true")
    parser.add_argument("--out", type=Path)
    parser.add_argument("--smoke", action="store_true")
    args = parser.parse_args()
    if args.build:
        build(args.work.resolve())
    if args.out:
        measure(args.work.resolve(), args.out, args.smoke)
