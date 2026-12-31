"""Slot 19 only. Keep the pinned Slot 11 admission and replay code immutable."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
from pathlib import Path

import campaign as base
from campaign import HERE, ORDER, require, run

DESC = "e413c1470a80b01fd2abb293cd21df3d3b90c5f4eb252f1e96b9e5cd2bb3214e"
IMAGES = {"jit/MatchedFlows.dll": "5b8bf683036e10965013c116d3f7495f1f8e2404c2df1cad4ccbd7408f514c75",
          "jit/Monad.Runtime.dll": "0e8f40f4baec9967c44f0f1d9409c4807b777344153b798daadae9453f642bb4"}
ARCHIVE = "77d81dd8a4ba2fcf1cf6230af2d01d54d4bf09e8261172b2a2eb97038b8602d5"


def verify(fixed, checks):
    path = HERE / "slot11.json.gz"
    require(run.digest(path) == ARCHIVE, "Slot 11 archive")
    previous = json.loads(gzip.decompress(path.read_bytes()))
    anchor = base.verify(previous["pins"])
    require(fixed["patches"] == [base.SEQ, base.PAIR, DESC], "overlay order")
    require(fixed["common"] == anchor["common"], "driver or order")
    require(fixed["extension"] == extension(), "Slot 19 protocol")
    require(fixed["builds"]["baseline"] == anchor["builds"]["baseline"], "baseline")
    pair = anchor["builds"]["candidate"]
    candidate = fixed["builds"]["candidate"]
    for name in ("host", "source", "plan", "route", "inspection", "generated"):
        require(candidate[name] == pair[name], name)
    for name, digest in IMAGES.items():
        require(candidate["files"][name] == digest, "descriptor " + name)
    for name in ("jit/Balance.deps.json", "jit/Balance.runtimeconfig.json"):
        require(candidate["files"][name] == pair["files"][name], name)
    for name in ("jit/MatchedFlows.dll", "jit/Monad.Runtime.dll", "aot/Balance"):
        require(candidate["files"][name] != pair["files"][name], "unchanged " + name)
    base.validate(checks)
    require(checks == previous["checks"], "Slot 11 controls")


def extension():
    return {name: run.digest(HERE / name) for name in ("descriptor.py", "Descriptor.md")}


def freeze(args, roots):
    patches = [run.digest(p) for p in (args.common, args.patch, args.descriptor)]
    require(patches == [base.SEQ, base.PAIR, DESC], "overlay order")
    return dict(common=base.common(), extension=extension(), patches=patches,
                builds={k: base.build(w) for k, w in roots.items()})


def replay(path, digest):
    require(run.digest(path) == digest, "bundle pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    verify(raw["pins"], raw["checks"])
    stamps = [datetime.fromisoformat(row["utc"]) for row in raw["rows"]]
    require(stamps == sorted(set(stamps)) and len(raw["cpu"]) == base.BLOCKS and
            all(s["before"] and s["after"] for s in raw["cpu"]), "order or host snapshot")
    return base.summarize(raw["rows"])


def collect(args, roots):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    require(hold and hold.is_file() and lock and lock.is_absolute() and lock.is_file()
            and not lock.resolve().is_relative_to(base.ROOT), "exclusive reservation")
    require(run.digest(args.pins) == args.manifest_sha256, "preflight pin")
    frozen = run.load(args.pins)
    verify(frozen["pins"], frozen["checks"])
    dest.mkdir()
    run.write(dest / "pins.json", frozen)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and freeze(args, roots) == frozen["pins"], "preflight drift")
        for i, key in enumerate(ORDER):
            block, mode, rt, version, arm = key
            require(hold.is_file(), "lost reservation")
            if i % 24 == 0:
                run.write(dest / f"before-{block}.json", base.cpu())
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            work = roots[version]
            try:
                p = base.launch(work, rt, "measure", arm, work / base.INPUT, mode)
                row.update(code=p.returncode, output=p.stdout, error=p.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            base.observe(row, key)
            if i % 24 == 23:
                run.write(dest / f"after-{block}.json", base.cpu())
        require(freeze(args, roots) == frozen["pins"], "drift")
    print("RELEASED", flush=True)
    bundle = dict(**frozen, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
                  cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                       for b in range(1, base.BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    digest = run.digest(path)
    print(digest, flush=True)
    run.write(dest / "summary.json", replay(path, digest))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for arg in ("baseline", "candidate", "common", "patch", "descriptor", "pins",
                "approved-output", "lock", "hold", "replay"):
        p.add_argument("--" + arg, type=Path)
    p.add_argument("--sha256")
    p.add_argument("--manifest-sha256")
    args = p.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.baseline and args.candidate and args.common and args.patch and args.descriptor
            and args.pins, "missing paths")
    roots = dict(baseline=args.baseline.resolve(), candidate=args.candidate.resolve())
    if args.approved_output:
        collect(args, roots)
        return
    require(not args.pins.exists(), "fresh manifest required")
    fixed = freeze(args, roots)
    checks = {k: base.checks(w) for k, w in roots.items()}
    verify(fixed, checks)
    require(freeze(args, roots) == fixed, "control drift")
    run.write(args.pins, dict(pins=fixed, checks=checks))
    print("PASS 480 controls, 24 full traces, planned launches", len(ORDER), run.digest(args.pins))


if __name__ == "__main__":
    main()
