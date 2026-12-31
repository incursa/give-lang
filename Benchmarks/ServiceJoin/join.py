"""Slot 22 admission, exclusive collection and offline replay."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
from itertools import permutations
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "ServiceBalance"))
import descriptor as prior
import campaign as base
from campaign import ARMS, BLOCKS, CASES, PAIRS, contrast, observe, require, run, stats

JOIN = "2f84716f961aa0779d3f2d4612a85ab5d338b4cda9fedc385e848cd07c51ecd2"
RUNTIME = "b8e356e1984c3172d4ee1e8f9e6018119ffa70034a630d9fbb9f0ff219dcf268"
ARCHIVE = "6803bcc8f531d9bb5f449158230b3ce73019576835b6f633e6f549bbfb745329"
BUILDS = ("baseline", "descriptor", "candidate")
COMPARISONS = (("candidate", "baseline"), ("candidate", "descriptor"), ("descriptor", "baseline"))


def schedule():
    for block, mode, rt, build, arm in base.ORDER:
        if build != "baseline" or arm != ARMS[0]:
            continue
        pair = (block - 1) // 2
        step = 1 if block % 2 else -1
        order = list(base.BUILDS)
        order.insert(pair % 3, "descriptor")
        for version in order[::step]:
            for name in list(permutations(ARMS))[pair][::step]:
                yield block, mode, rt, version, name


ORDER = tuple(schedule())


def extension():
    require(len(ORDER) == len(set(ORDER)) == 432, "schedule")
    require(tuple(k for k in ORDER if k[3] != "descriptor") == base.ORDER, "primary order")
    for i in range(0, len(ORDER), 72):
        require([k[1:] for k in ORDER[i:i+36]] == [k[1:] for k in ORDER[i+36:i+72][::-1]], "reversal")
    for mode, rt in CASES:
        groups = [tuple(r for b, m, t, r, a in ORDER if (m, t, b, a) == (mode, rt, i, "give"))
                  for i in range(1, BLOCKS + 1)]
        require(all(groups.count(g) == 2 for g in permutations(BUILDS)), "build balance")
    return dict(order=run.sha(run.encode(ORDER)), archive=ARCHIVE,
                files={n: run.digest(HERE / n) for n in ("join.py", "Protocol.md", "retained.txt",
                                                         "Inspection/Read.csproj", "Inspection/Program.cs")})


def verify(fixed, checks):
    path = base.HERE / "slot19.json.gz"
    require(run.digest(path) == ARCHIVE, "Slot 19 archive")
    previous = json.loads(gzip.decompress(path.read_bytes()))
    prior.verify(previous["pins"], previous["checks"])
    require(fixed["patches"] == [base.SEQ, base.PAIR, prior.DESC, JOIN], "patches")
    require(fixed["common"] == previous["pins"]["common"] and fixed["extension"] == extension(), "protocol")
    before, desc, after = [fixed["builds"][k] for k in BUILDS]
    require(before == previous["pins"]["builds"]["baseline"], "seq")
    require(desc == previous["pins"]["builds"]["candidate"], "desc18")
    for key in ("host", "source", "plan", "route", "inspection", "generated"):
        require(after[key] == desc[key], key)
    require(desc["files"].keys() == after["files"].keys(), "deployment closure")
    changed = {k for k, v in after["files"].items() if v != desc["files"][k]}
    require(changed == {"jit/Monad.Runtime.dll", "jit/Balance.dll", "aot/Balance"}, "changed files")
    require(after["files"]["jit/Monad.Runtime.dll"] == RUNTIME == after["compiler"]["Monad.Runtime.dll"],
            "runtime")
    require(set(checks) == set(BUILDS) and all(c == previous["checks"]["baseline"] for c in checks.values()),
            "admission drift")


def freeze(args, roots):
    patches = [run.digest(p) for p in (args.common, args.patch, args.descriptor, args.join)]
    require(patches == [base.SEQ, base.PAIR, prior.DESC, JOIN], "overlay order")
    return dict(common=base.common(), extension=extension(), patches=patches,
                builds={k: base.build(w) for k, w in roots.items()})


def summarize(rows):
    observations = {key: observe(row, key) for key, row in zip(ORDER, rows, strict=True)}
    results = []
    for mode, rt in CASES:
        obs = {(r, a): [observations[i, mode, rt, r, a] for i in range(1, BLOCKS + 1)]
               for r in BUILDS for a in ARMS}
        arms = {r + "-" + a: {k: stats([x[k] for x in records]) for k in records[0] if not k.endswith("_limited")}
                for (r, a), records in obs.items()}
        builds = {}
        for left, right in COMPARISONS:
            first = [next(k[3] for k in ORDER if k[:3] == (i, mode, rt) and k[3] in (left, right))
                     for i in range(1, BLOCKS + 1)]
            require(first.count(left) == first.count(right) == 6, "order groups")
            for arm in ARMS:
                diff = contrast(obs[left, arm], obs[right, arm])
                diff["first"] = first
                builds[left + "/" + right + "/" + arm] = diff
        residuals = {a + "-" + b: {r: contrast(obs[r, a], obs[r, b]) for r in BUILDS} for a, b in PAIRS}
        results.append(dict(mode=mode, runtime=rt, arms=arms, builds=builds, residuals=residuals))
    return results


def replay(path, digest):
    require(run.digest(path) == digest, "bundle pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    verify(raw["pins"], raw["checks"])
    stamps = [datetime.fromisoformat(row["utc"]) for row in raw["rows"]]
    require(stamps == sorted(set(stamps)) and len(raw["cpu"]) == base.BLOCKS and
            all(s["before"] and s["after"] for s in raw["cpu"]), "order or host snapshot")
    return summarize(raw["rows"])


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
            if i % 36 == 0:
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
            if i % 36 == 35:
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
    for arg in ("baseline", "candidate", "common", "patch", "descriptor", "join", "middle", "pins",
                "approved-output", "lock", "hold", "replay"):
        p.add_argument("--" + arg, type=Path)
    p.add_argument("--sha256")
    p.add_argument("--manifest-sha256")
    args = p.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.baseline and args.candidate and args.common and args.patch and args.descriptor
            and args.pins and args.middle and args.join, "missing paths")
    roots = dict(baseline=args.baseline.resolve(), descriptor=args.middle.resolve(), candidate=args.candidate.resolve())
    if args.approved_output:
        collect(args, roots)
        return
    require(not args.pins.exists(), "fresh manifest required")
    fixed = freeze(args, roots)
    checks = {k: base.checks(w) for k, w in roots.items()}
    verify(fixed, checks)
    require(freeze(args, roots) == fixed, "control drift")
    run.write(args.pins, dict(pins=fixed, checks=checks))
    print("PASS 720 controls, 36 full traces, planned launches", len(ORDER), run.digest(args.pins))


if __name__ == "__main__":
    main()
