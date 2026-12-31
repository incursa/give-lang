"""Exclusive elapsed capture, separate sealing, and deployment-free offline replay."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
from statistics import mean, median, stdev
import subprocess
import sys

from lab import (BUILDS, CELLS, ORDER, ROOT, SCHEMA, answer, digest, encode, freeze, guard,
                 require, run, sha, verify, write)


def distribution(points):
    s = sorted(points)
    mid = median(points)
    cv = stdev(points) / mean(points)
    span = (s[-1] - s[0]) / mid
    return dict(raw=points, minimum=s[0], maximum=s[-1], median=mid, cv=cv, span=span,
                noisy=cv > .10 or span > .25)


def observe(row, key):
    require(row["key"] == list(key) and row["code"] == 0 and not row["error"], key)
    require(datetime.fromisoformat(row["utc"]).utcoffset() == timezone.utc.utcoffset(None), "UTC")
    counters, reply = map(json.loads, row["output"].splitlines())
    require(reply == answer(key), ("work drift", key))
    require(set(counters) == {"Frequency", "IsHighResolution", "first", "warm", "steady", "deltas"},
            "counter fields")
    frequency, first = counters["Frequency"], counters["first"]
    warm, steady, ticks = counters["warm"], counters["steady"], counters["deltas"]
    require(counters["IsHighResolution"] is True and len(warm) == 3 and len(steady) == 9 and
            len(ticks) == 512 and all(type(t) is int and t >= 0 for t in ticks) and max(ticks) > 0 and
            all(type(t) is int and t > 0 for t in [frequency, first, *warm, *steady]), "clock data")
    quantum = min(t for t in ticks if t)
    ns = 1e9 / frequency
    samples = distribution([t * ns / reply["count"] for t in steady])
    return dict(frequency=frequency, sampled_quantum_ns=quantum * ns, zeros=ticks.count(0),
                limited=median(steady) < 10 * quantum, first_ns=first * ns,
                warm_ns=[t * ns / reply["count"] for t in warm], samples=samples)


def summarize(rows):
    observations = {key: observe(row, key) for key, row in zip(ORDER, rows, strict=True)}
    require(len({x["frequency"] for x in observations.values()}) == 1, "frequency drift")
    report = {}
    for cell in CELLS:
        series = {}
        reasons = []
        for build in BUILDS:
            obs = [observations[i, *cell, build] for i in range(1, 13)]
            stats = distribution([o["samples"]["median"] for o in obs])
            for name, test in (("batch_noise", lambda x: x["samples"]["noisy"]),
                               ("resolution", lambda x: x["limited"])):
                stats[name] = [i for i, o in enumerate(obs, 1) if test(o)]
                if stats[name]:
                    reasons.append(build + " " + name)
            if stats["noisy"]:
                reasons.append(build + " process noise")
            series[build] = dict(stats, launches=obs)
        a, b = (series[k] for k in BUILDS)
        pairs = [y / x for x, y in zip(a["raw"], b["raw"], strict=True)]
        p = distribution(pairs)
        low, high = sorted(pairs)[2], sorted(pairs)[9]
        odd, even = median(pairs[::2]), median(pairs[1::2])
        p.update(low=low, high=high, odd=odd, even=even,
                 order_split=(odd - 1) * (even - 1) < 0, possible_slowdown=high > 1.10,
                 repeated_slowdown=odd > 1.10 and even > 1.10)
        if p["noisy"]:
            reasons.append("paired noise")
        if abs(odd / even - 1) > .10:
            reasons.append("order movement")
        overlap = a["maximum"] >= b["minimum"] and b["maximum"] >= a["minimum"]
        if abs(p["median"] - 1) > .10 and overlap:
            reasons.append("overlap at threshold")
        report["/".join(map(str, cell))] = dict(series=series, ratio=p, reasons=reasons,
            status="rerun" if reasons else "investigate" if p["repeated_slowdown"] else "descriptive")
    return report


def snapshot():
    output = subprocess.check_output(["top", "-l", "2", "-s", "1", "-n", "0"], text=True)
    lines = [s for s in output.splitlines() if s.startswith(("Load Avg:", "CPU usage:"))]
    require(len(lines) == 4, "host snapshot")
    return lines


def collect(a):
    for path, env in ((a.lock, "GIVE_LAB_LOCK"), (a.hold, "GIVE_LAB_HOLD")):
        require(path.is_absolute() and path.is_file() and str(path) == os.environ.get(env)
                and not path.resolve().is_relative_to(ROOT), env)
    require(a.lab.is_absolute() and a.destination.is_absolute() and not a.lock.samefile(a.hold), "paths")
    dest = a.destination
    reservation = a.hold.read_bytes()
    require(reservation.strip() and sha(reservation) == a.reservation_sha256, "reservation")
    manifest = json.loads((a.lab / "manifest.json").read_bytes())
    verify(manifest, a.pin)

    def intact():
        require(a.hold.read_bytes() == reservation, "changed reservation")

    def verify_lab():
        intact()
        require(digest(a.lab / "manifest.json") == a.pin and
                freeze(a.lab, json.loads((a.lab / "checks.json").read_bytes())) == manifest,
                "changed lab")

    dest.mkdir()
    write(dest / "manifest.json", encode(manifest))
    with a.lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
        try:
            verify_lab()
            freq = None
            for i, key in enumerate(ORDER):
                block = key[0]
                intact()
                if i % 32 == 0:
                    write(dest / f"before-{block}.json", encode(snapshot()))
                intact()
                row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
                try:
                    process = run(a.lab, key, "measure")
                    row.update(code=process.returncode, output=process.stdout, error=process.stderr)
                except BaseException as exc:
                    row.update(code=None, output=str(getattr(exc, "stdout", "")),
                               error=repr(exc), stderr=str(getattr(exc, "stderr", "")))
                    raise
                finally:
                    write(dest / f"row-{i:04}.json", encode(row))
                current = observe(row, key)["frequency"]
                require(freq is None or current == freq, "frequency change")
                freq = current
                if i % 32 == 31:
                    write(dest / f"after-{block}.json", encode(snapshot()))
                    print("BLOCK", block, flush=True)
            verify_lab()
        finally:
            fcntl.flock(stream, fcntl.LOCK_UN)
            print("RELEASED", flush=True)


def replay(bundle, pin):
    require(bundle["schema"] == SCHEMA, "schema")
    verify(bundle["manifest"], pin)
    require(len(bundle["load"]) == 12 and all(set(x) == {"before", "after"} and
            all(len(v) == 4 for v in x.values()) for x in bundle["load"]), "snapshots")
    return summarize(bundle["rows"])


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    sub = ap.add_subparsers(dest="action", required=True)
    for name, paths in (("collect", ["lab", "destination", "lock", "hold"]),
                        ("seal", ["destination"]), ("replay", ["archive"])):
        cmd = sub.add_parser(name)
        for key in paths:
            cmd.add_argument("--" + key, required=True, type=Path)
        cmd.add_argument("--pin", required=True)
        if name == "collect":
            cmd.add_argument("--reservation-sha256", required=True)
        elif name == "replay":
            cmd.add_argument("--sha256", required=True)
    a = ap.parse_args()
    if a.action == "collect":
        collect(a)
        return
    guard()
    if a.action == "seal":
        dest = a.destination
        load = lambda p: json.loads(p.read_bytes())
        bundle = dict(schema=SCHEMA, manifest=load(dest / "manifest.json"),
                      rows=[load(p) for p in sorted(dest.glob("row-*.json"))],
                      load=[{k: load(dest / f"{k}-{b}.json") for k in ("before", "after")} for b in range(1, 13)])
        summary = replay(bundle, a.pin)
        guard()
        write(dest / "evidence.json.gz", gzip.compress(encode(bundle), mtime=0))
        guard()
        write(dest / "summary.json", encode(summary))
        print(digest(dest / "evidence.json.gz"), digest(dest / "summary.json"))
    else:
        require(digest(a.archive) == a.sha256, "archive pin")
        sys.stdout.buffer.write(encode(replay(json.loads(gzip.decompress(a.archive.read_bytes())), a.pin)))


if __name__ == "__main__":
    main()
