"""Prepare, collect under an explicit grant, or replay a Directory series."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
from itertools import permutations
import json
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "ServiceVariants"))
from compare import ARMS, BLOCKS, BUILDS, CELLS, PAIRS, contrast, observe, original, run, stats
from controls import HOLD, IDS, INPUT, header
from lab import capture, cpu
from run import require
from study import expected

SEQ = "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3"
DIRECT = [SEQ,
          "6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0",
          "d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d",
          "734785cdeeb710d12eced57ec3c34795293352806e796d58f413bad10cd3ac92"]
PLAN = "b7bd5882dd14ef85e35eada2d9b9617978307a3feaeaced67e8282a5b2b8d5b2"
CASES = tuple(k for k in CELLS if k[0].startswith("directory-"))


def schedule():
    orders = list(permutations(ARMS))
    for block, mode, rt, build, arm in original():
        if (mode, rt) not in CASES or build != "baseline" or arm != "give":
            continue
        step = 1 if block % 2 else -1
        for revision in BUILDS[::step]:
            for name in orders[(block - 1) // 2][::step]:
                yield block, mode, rt, revision, name


ORDER = tuple(schedule())


def common():
    paths = [HERE / name for name in ("Protocol.md", "build.sh", "Matched.cs", "Checks.cs", "Directory.csproj",
                                      "campaign.py")]
    paths += [HERE.parent / name for name in (
        "ServiceVariants/compare.py", "ServiceAttribution/Matched.cs", "ServiceAttribution/contrast.py", "ServiceLatency/lab.py",
        "ServiceLatency/Program.cs", "ServiceLatency/controls.py", "ServiceLatency/study.py",
        "MatchedMore/Driver.cs", "MatchedMore/Flows.msf", "MatchedMore/Flows.msproj.json",
        "MatchedMore/model.py", "MatchedNext/run.py", "MatchedNext/fixtures.py")]
    paths.append(ROOT / "Experiments/Runtime/CallbackTrace.cs")
    return dict(files={str(p.relative_to(ROOT)): run.digest(p) for p in paths},
                env=run.CONTROLS, input=run.sha(IDS), order=run.sha(run.encode(ORDER)))


def build(work):
    parent = run.load(work / "pins.json")
    require(parent["host"] == capture.host() and parent["controls"] == run.CONTROLS, "host")
    require((work / INPUT).read_bytes() == IDS, "input")
    compiler = {p.name: run.digest(p) for p in (work / "build/bin/Library/release").glob("*.dll")}
    require(compiler == parent["compiler"], "compiler closure")
    extra = work / "extra"
    info = run.load(extra / "inspect.json")
    route, = [e["cil"] for e in info["exports"] if e["name"] == "Directory"]
    api = run.load(extra / "lib/api.json")
    folder = work / "directory"
    files = {str(p.relative_to(folder)): run.digest(p) for rt in run.RUNTIMES
             for p in sorted((folder / rt).iterdir()) if p.is_file() and p.suffix != ".pdb"}
    for name, key in (("MatchedFlows.dll", "assemblySha256"), ("Monad.Runtime.dll", "runtimeSha256")):
        require(files["jit/" + name] == api[key].lower() == run.digest(extra / "lib" / name), name)
    require(all(files[rt + "/Directory"] for rt in run.RUNTIMES), "missing executable")
    require(files["jit/Monad.Runtime.dll"] == compiler["Monad.Runtime.dll"], "runtime")
    return dict(host=parent["host"], source=parent["source"], compiler=compiler, route=route,
                plan=info["planSha256"], inspection=run.digest(extra / "inspect.json"),
                generated={p.name: run.digest(p) for p in sorted(folder.glob("*.cs"))}, files=files)


def verify(fixed):
    require(fixed["common"] == common(), "shared pins")
    patches = fixed["patches"]
    require(patches == DIRECT, "direct17 production patches")
    require(len(ORDER) == len(set(ORDER)) == 288, "schedule")
    for i in range(0, 288, 48):
        require([k[1:] for k in ORDER[i:i+24]] == [k[1:] for k in ORDER[i+24:i+48][::-1]], "reversal")
    path = HERE.parent / "ServiceLatency/slot04.json.gz"
    require(run.digest(path) == "51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e", "prior SHA")
    prior = json.loads(gzip.decompress(path.read_bytes()))["pins"]["builds"]["candidate"]
    before, after = [fixed["builds"][name] for name in BUILDS]
    for key in ("source", "host", "compiler"):
        require(before[key] == prior["quoteBuild"][key], "previous " + key)
    for key in ("source", "host", "generated"):
        require(before[key] == after[key], "different " + key)
    for name in ("MatchedFlows.dll", "Monad.Runtime.dll"):
        require(before["files"]["jit/" + name] == prior["files"]["latency/jit/" + name], "prior " + name)
    require(before["files"]["jit/Monad.Runtime.dll"] != after["files"]["jit/Monad.Runtime.dll"]
            or before["files"]["jit/MatchedFlows.dll"] != after["files"]["jit/MatchedFlows.dll"],
            "identical runtime and service")
    for side in (before, after):
        route = side["route"]
        require(side["plan"] == PLAN and route["strategy"] == "async-sequence" and
                route["reason"] == "sequential-int32", "route")
        info = route["async"]
        require((info["callbackSites"], info["joinSites"], info["guardedSlots"]) == (3, 0, 0), "scope")
    return fixed


def freeze(args, roots):
    patches = [run.digest(p) for p in (args.common, *args.patch)]
    return verify(dict(common=common(), patches=patches, builds={k: build(w) for k, w in roots.items()}))


def launch(work, runtime, *args):
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(run.CONTROLS, TMPDIR=str(work / "temp") + "/")
    return subprocess.run([work / "directory" / runtime / "Directory", *args], text=True,
                          cwd=work, env=env, capture_output=True, timeout=45)


def checks(work):
    controls, traces = {}, {}
    for rt in run.RUNTIMES:
        require(not HOLD.exists(), "HOLD")
        p = launch(work, rt, "controls")
        require(p.returncode == 0 and not p.stderr, p.stderr[:500])
        controls[rt] = p.stdout.splitlines()
    for mode, rt in CASES:
        result, trace = expected(mode)
        for arm in ARMS:
            require(not HOLD.exists(), "HOLD")
            p = launch(work, rt, "check", arm, work / INPUT, mode)
            require(not p.stderr and p.returncode == 0 and
                    p.stdout.splitlines() == [header(rt), result, trace, run.sha(IDS)], (mode, rt, arm))
            traces[f"{mode}/{rt}/{arm}"] = dict(result=result, trace=run.sha(trace.encode()))
    return dict(controls=controls, traces=traces)


def validate(evidence):
    require(evidence["baseline"] == evidence["candidate"], "control drift")
    report = evidence["baseline"]
    lines = report["controls"]["jit"]
    require(report["controls"]["aot"] == lines and len(set(lines)) == len(lines) == 168
            and all(line.startswith("PASS ") for line in lines), "admissions")
    for mode, rt in CASES:
        result, trace = expected(mode)
        for arm in ARMS:
            require(report["traces"][f"{mode}/{rt}/{arm}"] == dict(result=result, trace=run.sha(trace.encode())),
                    "oracle drift")


def summarize(rows):
    observations = {key: observe(row, key) for key, row in zip(ORDER, rows, strict=True)}
    results = []
    for mode, rt in CASES:
        obs = {(r, a): [observations[i, mode, rt, r, a] for i in range(1, BLOCKS + 1)]
               for r in BUILDS for a in ARMS}
        arms = {r + "-" + a: {k: stats([x[k] for x in records]) for k in records[0] if not k.endswith("_limited")}
                for (r, a), records in obs.items()}
        builds = {arm: contrast(obs["candidate", arm], obs["baseline", arm]) for arm in ARMS}
        residuals = {a + "-" + b: {r: contrast(obs[r, a], obs[r, b]) for r in BUILDS} for a, b in PAIRS}
        results.append(dict(mode=mode, runtime=rt, arms=arms, builds=builds, residuals=residuals))
    return results


def collect(args, roots):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    require(hold and hold.is_file() and lock and lock.is_absolute() and lock.is_file()
            and not lock.resolve().is_relative_to(ROOT), "exclusive reservation")
    require(run.digest(args.pins) == args.manifest_sha256, "preflight pin")
    frozen = run.load(args.pins)
    validate(frozen["checks"])
    dest.mkdir()
    run.write(dest / "pins.json", frozen)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and freeze(args, roots) == frozen["pins"], "preflight drift")
        for i, key in enumerate(ORDER):
            block, mode, rt, version, arm = key
            require(hold.is_file(), "lost reservation")
            if i % 24 == 0:
                run.write(dest / f"before-{block}.json", cpu())
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            work = roots[version]
            try:
                p = launch(work, rt, "measure", arm, work / INPUT, mode)
                row.update(code=p.returncode, output=p.stdout, error=p.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            observe(row, key)
            if i % 24 == 23:
                run.write(dest / f"after-{block}.json", cpu())
        require(freeze(args, roots) == frozen["pins"], "drift")
    print("RELEASED", flush=True)
    bundle = dict(**frozen, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
                  cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                       for b in range(1, BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    print(run.digest(path), flush=True)
    run.write(dest / "summary.json", replay(path, run.digest(path)))


def replay(path, digest):
    require(run.digest(path) == digest, "bundle pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    verify(raw["pins"])
    validate(raw["checks"])
    stamps = [datetime.fromisoformat(r["utc"]) for r in raw["rows"]]
    require(stamps == sorted(set(stamps)) and len(raw["cpu"]) == BLOCKS and
            all(s["before"] and s["after"] for s in raw["cpu"]), "order or host snapshot")
    return summarize(raw["rows"])


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for arg in ("baseline", "candidate", "common", "pins", "approved-output", "lock", "hold", "replay"):
        p.add_argument("--" + arg, type=Path)
    p.add_argument("--patch", action="append", type=Path)
    p.add_argument("--sha256")
    p.add_argument("--manifest-sha256")
    args = p.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.baseline and args.candidate and args.common and args.patch and args.pins, "missing paths")
    roots = dict(baseline=args.baseline.resolve(), candidate=args.candidate.resolve())
    if args.approved_output:
        collect(args, roots)
    else:
        fixed = freeze(args, roots)
        evidence = {k: checks(w) for k, w in roots.items()}
        validate(evidence)
        require(freeze(args, roots) == fixed, "control drift")
        run.write(args.pins, dict(pins=fixed, checks=evidence))
        print("PASS 672 controls, 24 full traces, planned launches", len(ORDER), run.digest(args.pins))


if __name__ == "__main__":
    main()
