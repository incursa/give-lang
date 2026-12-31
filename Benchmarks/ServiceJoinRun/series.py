"""Freeze a checked manifest, collect by separate reservation, or replay offline."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
import platform
from statistics import median
import subprocess
import sys

from admit import (ARMS, BUILDS, CASES, CTRL, HERE, ORDER, PROOFS, ROOT, RT, cold, digest,
                   encode, files, guard, launch, require, sha, target, validate, write)
sys.path.insert(0, str(HERE.parent / "ServiceVariants"))
from compare import contrast, stats

SCHEDULE = tuple(cold.schedule())
CHECKS = "13b426a24f871c7fd00ae2141c3c439ffb4adefe7be2fd5a2ec8bb8dca2db05e"
SCHEMA = "give.balance.join25.v1"


def sources():
    paths = [HERE / name for name in ("Program.cs", "JoinRun.csproj", "admit.py", "build.py",
                                      "series.py", "Protocol.md", "test_series.py")]
    paths += [HERE.parent / name for name in (
        "ServiceJoinCases/Protocol.md", "ServiceJoinCases/preflight.py", "ServiceJoinCases/Program.cs",
        "ServiceLatency/Program.cs", "ServiceVariants/compare.py", "ServiceBalance/Checks.cs",
        "ServiceBalance/Matched.cs", "MatchedMore/Driver.cs", "MatchedMore/Flows.msproj.json",
        "MatchedMore/Flows.msf", "ScoreCapture/packages.json")]
    paths.append(ROOT / "Experiments/Runtime/CallbackTrace.cs")
    return {str(p.relative_to(ROOT)): digest(p) for p in paths}


def verify_pins(manifest, pin):
    require(sha(encode(manifest)) == pin and manifest["schema"] == SCHEMA, "manifest")
    require(manifest["sources"] == sources(), "source drift")
    require(sha(encode(manifest["proofs"])) == PROOFS and sha(encode(manifest["admission"])) == CHECKS,
            "proof or admission drift")
    require(len(SCHEDULE) == 864 and manifest["schedule"] == ORDER == sha(encode(SCHEDULE)), "schedule")
    require(manifest["proofs"]["controls"] == CTRL, "controls")
    validate(manifest["admission"]["checks"])


def native_inputs(out):
    # Verify the three specific assembly inputs the native compiler was given.
    # Restrict reads to our prepared paths, without following response-file paths.
    info = {}
    for build, directory in zip(BUILDS, ("src", "trial"), strict=True):
        obj = out / ("build-aot-" + build) / "obj/JoinRun/release_osx-arm64"
        caller = obj / "JoinRun.dll"
        rules = out.parent / directory / "tmp/prod27/flows"
        response = obj / "native/JoinRun.ilc.rsp"
        args = response.read_text().splitlines()
        require(args[0] == str(caller), "native caller")
        entry = {"caller": digest(caller), "response": digest(response)}
        for name, pin in (("MatchedFlows.dll", cold.FLOW), ("Monad.Runtime.dll", cold.RUNTIME[build])):
            refs = [s for s in args if s.endswith("/" + name)]
            require(refs == ["-r:" + str(rules / name)] and digest(rules / name) == pin, name)
            entry[name] = pin
        # Only these two pinned PE images. Compare their code region ahead of CLR metadata.
        data = caller.read_bytes()
        require(data[392:397] == b".text" and int.from_bytes(data[412:416], "little") == 512 and
                data.index(b"BSJB") == 12612, "caller layout")
        entry["pre_metadata_text"] = sha(data[512:12612])
        info[build] = entry
    require(info["stage27"]["pre_metadata_text"] == info["join03"]["pre_metadata_text"],
            "native caller IL differs")
    return info


def freeze(out):
    def info(*cmd):
        return subprocess.check_output(cmd, text=True).strip()
    proofs = json.loads((out / "proofs.json").read_bytes())
    host = dict(cpu=info("sysctl", "-n", "machdep.cpu.brand_string"), arch=platform.machine(),
                os=info("sw_vers", "-productVersion"), build=info("sw_vers", "-buildVersion"),
                sdk=info("dotnet", "--version"), runtime="10.0.16")
    require(host == proofs["host"], "host")
    require(digest(out / "checks.json") == CHECKS, "cold pin")
    admission = json.loads((out / "checks.json").read_bytes())
    require(files(out) == admission["files"], "deployment drift")
    manifest = dict(schema=SCHEMA, sources=sources(), admission=admission, proofs=proofs,
                    schedule=ORDER, native=native_inputs(out), python=platform.python_version())
    verify_pins(manifest, sha(encode(manifest)))
    return manifest


def observe(row, key):
    _, mode, rt, _, _ = key
    require(row["key"] == list(key) and row["code"] == 0 and not row["error"], key)
    lines = row["output"].splitlines()
    t = target(mode, rt)
    require(len(lines) == 23 and lines[:2] == t[:2] and lines[-1] == t[-1], ("work", key))
    frequency, cpu_frequency, first = map(int, lines[2].split("|"))
    require(frequency > 0 and cpu_frequency == 1000000 and first > 0, "clocks")
    batches = []
    for line in lines[3:19]:
        elapsed, user, system, alloc = map(int, line.split("|"))
        require(elapsed > 0 and min(user, system, alloc) >= 0, "counter")
        batches.append([elapsed, user + system, alloc])
    wall, cpu, allocated = map(list, zip(*batches))
    scale = 1e9 / frequency
    result = dict(first_ns=first * scale / 2048, ns=median(wall) * scale / 8192,
                  throughput=frequency * 131072 / sum(wall), cpu_limited=sum(cpu) < 100,
                  cpu_ns=sum(cpu) * 1000 / 131072, managed_bytes=sum(allocated) / 131072,
                  user_system_s_per_s=sum(cpu) * frequency / (1e6 * sum(wall)))
    empty = None
    for i, name in ((20, "empty"), (19, "elapsed"), (21, "pending")):
        if i == 21 and mode in ("cached", "fresh"):
            require(lines[i] == "none", "spurious pending")
            continue
        values = list(map(int, lines[i].split(",")))
        require(len(values) == 2048 and min(values) >= 0, name)
        result[name + "_ns"] = median(values) * scale
        if i == 20:
            empty = median(values)
        else:
            result[name + "_limited"] = empty == 0 or median(values) < 10 * empty or min(values) == 0
    return result


def summarize(rows):
    obs = {key: observe(row, key) for key, row in zip(SCHEDULE, rows, strict=True)}
    report = {}
    for mode in CASES:
        for rt in RT:
            arms = {(build, arm): [obs[b, mode, rt, build, arm] for b in range(1, 13)]
                    for build in BUILDS for arm in ARMS}
            summary = {}
            for (build, arm), records in arms.items():
                summary[build + "/" + arm] = {k: ([i for i, r in enumerate(records, 1) if r[k]]
                    if k.endswith("_limited") else stats([r[k] for r in records])) for k in records[0]}
            delta = {arm: contrast(arms["join03", arm], arms["stage27", arm]) for arm in ARMS}
            comparisons = {build + "/" + arm: contrast(arms[build, "give"], arms[build, arm])
                           for build in BUILDS for arm in ("matched", "direct")}
            report[mode + "/" + rt] = dict(absolute=summary, builds=delta, give_over=comparisons,
                control_drift=any(delta[arm]["ratio"]["flag"] for arm in ("matched", "direct")))
    return report


def snapshot():
    text = subprocess.check_output(["top", "-l", "2", "-s", "1", "-n", "0"], text=True)
    return [s for s in text.splitlines() if s.startswith(("Load Avg:", "CPU usage:"))]


def collect(a):
    lock, hold = a.lock, a.hold
    for path, key in ((lock, "GIVE_LAB_LOCK"), (hold, "GIVE_LAB_HOLD")):
        require(path.is_absolute() and path.is_file() and str(path) == os.environ.get(key)
                and not path.resolve().is_relative_to(ROOT), key)
    reservation = hold.read_bytes()
    require(not lock.samefile(hold) and reservation.strip() and sha(reservation) == a.reservation_sha256,
            "reservation")
    require(digest(a.lab / "manifest.json") == a.pin, "approved manifest")
    frozen = json.loads((a.lab / "manifest.json").read_bytes())
    verify_pins(frozen, a.pin)
    dest = a.destination
    dest.mkdir()
    (dest / "manifest.json").write_bytes(encode(frozen))
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        try:
            require(hold.read_bytes() == reservation and freeze(a.lab) == frozen, "initial drift")
            for i, key in enumerate(SCHEDULE):
                b, mode, rt, build, arm = key
                require(hold.read_bytes() == reservation, "reservation drift")
                if i % 72 == 0:
                    (dest / f"before-{b}.json").write_bytes(encode(snapshot()))
                require(hold.read_bytes() == reservation, "reservation drift")
                row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
                try:
                    p = launch(a.lab, build, rt, "measure", arm, mode, a.lab / "ids.bin")
                    row.update(output=p.stdout, code=p.returncode, error=p.stderr)
                except BaseException as exc:
                    row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                               stderr=str(getattr(exc, "stderr", "")))
                    raise
                finally:
                    (dest / f"row-{i:04}.json").write_bytes(encode(row))
                observe(row, key)
                if i % 72 == 71:
                    (dest / f"after-{b}.json").write_bytes(encode(snapshot()))
                    print("BLOCK", b, flush=True)
            require(hold.read_bytes() == reservation and freeze(a.lab) == frozen, "terminal drift")
        finally:
            fcntl.flock(stream, fcntl.LOCK_UN)
            print("RELEASED", flush=True)


def replay(bundle, pin):
    require(bundle["schema"] == SCHEMA, "schema")
    verify_pins(bundle["manifest"], pin)
    require(len(bundle["load"]) == 12 and all(set(x) == {"before", "after"} and
            all(len(lines) == 4 for lines in x.values()) for x in bundle["load"]), "load snapshots")
    require(all(datetime.fromisoformat(r["utc"]).utcoffset() == timezone.utc.utcoffset(None)
                for r in bundle["rows"]), "UTC")
    return summarize(bundle["rows"])


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    sub = ap.add_subparsers(dest="action", required=True)
    for name, arguments in (("freeze", ["lab"]), ("collect", ["lab", "destination", "lock", "hold"]),
                            ("seal", ["destination"]), ("replay", ["archive"])):
        cmd = sub.add_parser(name)
        for arg in arguments:
            cmd.add_argument("--" + arg, required=True, type=Path)
        if name != "freeze":
            cmd.add_argument("--pin", required=True)
        if name == "collect":
            cmd.add_argument("--reservation-sha256", required=True)
        if name == "replay":
            cmd.add_argument("--sha256", required=True)
    a = ap.parse_args()
    if a.action != "collect":
        guard()
    if a.action == "freeze":
        write(a.lab / "manifest.json", encode(freeze(a.lab.resolve())))
        print(digest(a.lab / "manifest.json"))
    elif a.action == "collect":
        require(a.lab.is_absolute() and a.destination.is_absolute(), "absolute paths")
        collect(a)
    elif a.action == "seal":
        d = a.destination
        load = lambda p: json.loads(p.read_bytes())
        bundle = dict(schema=SCHEMA, manifest=load(d / "manifest.json"),
                      load=[{k: load(d / f"{k}-{b}.json") for k in ("before", "after")} for b in range(1, 13)],
                      rows=[load(p) for p in sorted(d.glob("row-*.json"))])
        report = replay(bundle, a.pin)
        write(d / "evidence.json.gz", gzip.compress(encode(bundle), mtime=0))
        write(d / "summary.json", encode(report))
        print(digest(d / "evidence.json.gz"), digest(d / "summary.json"))
    else:
        require(digest(a.archive) == a.sha256, "archive")
        sys.stdout.buffer.write(encode(replay(json.loads(gzip.decompress(a.archive.read_bytes())), a.pin)))


if __name__ == "__main__":
    main()
