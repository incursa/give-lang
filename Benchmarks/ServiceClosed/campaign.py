"""Prepare, collect only on a dedicated reservation, or replay a closed-read comparison."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
import subprocess

from closed import ARMS, BLOCKS, CELLS, HERE, IDS, ORDER, controls, header, observe, oracle, require, run, summarize, verify_order
from controls import HOLD
from lab import capture, cpu

PATCHES = {
    "seq": "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3",
    "trace07": "6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0",
    "closedproviders": "3638dc32ec2f2daa2724ce839f06c0799d7b5bf29d2d5a3e2dd1720f2e342ecf",
    "closedseq": "ccc5351cec71fbe6108b96585fa77d7ee1659d4cc701a693174624201ea47b5b",
}
IMAGES = {
    "original": ("2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697",
                 "f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16"),
    "companion": ("0903fd8657ca2ca18b5a1c7446d79355fb07f3381a4ca728399e5459d5a33519",
                  "819fda2e6e94f7545aee90724a3b9e8d49bc8606fdbaaca0aad3c9842388771a"),
}
LIBS = ("Quoting.dll", "Monad.Runtime.dll")
REVISION = "a989ea8be2d53627a4ac3f937565207552820cebf2a20a5cad1bee38659ded57"


def common():
    verify_order()
    sources = [HERE / name for name in ("Protocol.md", "Closed.csproj", "Closed.cs", "Checks.cs",
                                          "build.sh", "campaign.py", "closed.py")]
    sources += [HERE.parent / name for name in (
        "ServiceLatency/Program.cs", "ServiceLatency/study.py", "ServiceLatency/controls.py",
        "ServiceLatency/lab.py", "ServiceAttribution/Matched.cs", "ServiceAttribution/contrast.py",
        "ServiceVariants/compare.py", "MatchedNext/Service/Quote.msf", "MatchedNext/Service/Quote.msproj.json",
        "MatchedNext/run.py", "ServiceFollowup/capture.py", "../Experiments/Runtime/CallbackTrace.cs")]
    return dict(sources={str(p.resolve().relative_to(HERE.parents[1])): run.digest(p) for p in sources},
                base="b100aebbecf4087dd3efb3c330590678d808e6d5", patches=[list(item) for item in PATCHES.items()],
                revision=REVISION, env=run.CONTROLS, input=run.sha(IDS), order=run.sha(run.encode(ORDER)))


def files(folder):
    return {p.name: run.digest(p) for p in sorted(folder.iterdir()) if p.is_file() and p.suffix != ".pdb"}


def freeze(work):
    require((work / "ids.bin").read_bytes() == IDS, "ids")
    for name, digest in PATCHES.items():
        require(run.digest(work.parent / (name+".patch")) == digest, name)
    compiler = work / "check/bin/ProviderContractChecks/release"
    for suffix in ("msf", "msproj.json"):
        name = "Quote." + suffix
        require(run.digest(compiler / "Rules" / name) == run.digest(HERE.parent / "MatchedNext/Service" / name), name)
    require(run.digest(compiler / "Monad.Runtime.dll") == IMAGES["companion"][1], "emitter runtime")
    for lib, digest in zip(LIBS, IMAGES["companion"], strict=True):
        require(run.digest(work / "lib" / lib) == digest, lib)
    return dict(common=common(), host=capture.host(), compiler=files(compiler), generated=files(work / "sources"),
                images={k: {rt: files(work / k / rt) for rt in run.RUNTIMES} for k in IMAGES})


def verify(fixed):
    require(fixed["common"] == common(), "harness or schedule drift")
    for image, pair in IMAGES.items():
        bins = fixed["images"][image]
        require(tuple(bins["jit"][name] for name in LIBS) == pair, image)
        require(all(bins[rt]["Closed"] for rt in run.RUNTIMES), "missing driver")
    require(fixed["compiler"]["Monad.Runtime.dll"] == IMAGES["companion"][1], "compiler runtime")
    h = fixed["host"]
    require((h["cpu"], h["arch"], h["sdk"], h["runtime"]) ==
            ("Apple M4 Pro", "arm64", "10.0.302", "10.0.16"), "host")


def launch(work, rt, arm, phase, mode=""):
    image = "original" if arm == "seq" else "companion"
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(run.CONTROLS, TMPDIR=str(work / "temp") + "/")
    return subprocess.run([work / image / rt / "Closed", phase, arm, work / "ids.bin", mode],
                          cwd=work, env=env, text=True, capture_output=True, timeout=45)


def checks(work=None):
    def check(rt, arm, phase, expected, mode=""):
        if work is None:
            return
        require(not HOLD.exists(), "HOLD")
        p = launch(work, rt, arm, phase, mode)
        require(p.returncode == 0 and not p.stderr and p.stdout.splitlines() == expected,
                (rt, arm, phase, mode, p.stderr[:300]))

    records, traces = {}, {}
    for arm in ARMS:
        for rt in run.RUNTIMES:
            expected = controls(arm)
            check(rt, arm, "controls", expected)
            records[rt+"/"+arm] = expected
        for mode, rt in CELLS:
            result, trace, potential = oracle(mode)
            check(rt, arm, "check", [header(rt), result, trace, run.sha(IDS)], mode)
            traces["/".join((mode, rt, arm))] = dict(result=result, trace=run.sha(trace.encode()),
                                                      potential_rate=potential)
    return dict(controls=records, traces=traces)


def replay(path, digest):
    require(run.digest(path) == digest, "bundle pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    verify(raw["pins"])
    require(raw["checks"] == checks(), "admission drift")
    stamps = [datetime.fromisoformat(row["utc"]) for row in raw["rows"]]
    require(stamps == sorted(set(stamps)) and len(raw["cpu"]) == BLOCKS and
            all(s["before"] and s["after"] for s in raw["cpu"]), "order or host snapshot")
    return summarize(raw["rows"])


def collect(args, work):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    require(hold and hold.is_file() and lock and lock.is_absolute() and lock.is_file()
            and not lock.resolve().is_relative_to(HERE.parents[1]), "exclusive reservation")
    require(run.digest(args.pins) == args.manifest_sha256, "preflight pin")
    frozen = run.load(args.pins)
    verify(frozen["pins"])
    require(frozen["checks"] == checks(), "checked preflight")
    dest.mkdir()
    run.write(dest / "pins.json", frozen)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and freeze(work) == frozen["pins"], "preflight drift")
        for i, key in enumerate(ORDER):
            block, mode, rt, arm = key
            require(hold.is_file(), "lost reservation")
            if i % 36 == 0:
                run.write(dest / f"before-{block}.json", cpu())
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            try:
                p = launch(work, rt, arm, "measure", mode)
                row.update(code=p.returncode, output=p.stdout, error=p.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            observe(row, key)
            if i % 36 == 35:
                run.write(dest / f"after-{block}.json", cpu())
        require(freeze(work) == frozen["pins"], "drift")
    print("RELEASED", flush=True)
    bundle = dict(**frozen, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
                  cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                       for b in range(1, BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    digest = run.digest(path)
    print(digest, flush=True)
    run.write(dest / "summary.json", replay(path, digest))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for arg in ("work", "pins", "approved-output", "lock", "hold", "replay"):
        p.add_argument("--" + arg, type=Path)
    p.add_argument("--sha256")
    p.add_argument("--manifest-sha256")
    args = p.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.work and args.pins, "missing paths")
    work = args.work.resolve()
    if args.approved_output:
        collect(args, work)
        return
    require(not args.pins.exists(), "fresh manifest required")
    fixed = freeze(work)
    verify(fixed)
    evidence = checks(work)
    require(freeze(work) == fixed, "control drift")
    run.write(args.pins, dict(pins=fixed, checks=evidence))
    print("PASS", sum(map(len, evidence["controls"].values())), "controls,", len(evidence["traces"]),
          "full traces, planned launches", len(ORDER), run.digest(args.pins))


if __name__ == "__main__":
    main()
