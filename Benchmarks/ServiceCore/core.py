"""Prepare, collect only on a dedicated reservation, or replay the integrated closed-read comparison."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "ServiceClosed"))
import campaign as base
from campaign import BLOCKS, IDS, LIBS, ORDER, capture, checks, cpu, files, launch, observe, require, run, summarize

PRIOR = "7b11d56dfcc5ff501236761dafe45dcf4b163d71fbd5d5263ed6b895c632290e"
PATCHES = {
    "seq": "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3",
    "trace07": "6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0",
    "guard11": "d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d",
    "tier20": "a7bf3da31ae478c184e121bbfd7bbaae21cb7c99b410e50856e77c8abba2d1aa",
    "closedproviders": "3638dc32ec2f2daa2724ce839f06c0799d7b5bf29d2d5a3e2dd1720f2e342ecf",
    "closedseq": "ccc5351cec71fbe6108b96585fa77d7ee1659d4cc701a693174624201ea47b5b",
    "core21": "e4b75a9ca6e8ff79fceafcef0cbb2a200ef1ef045d4589d15a04b4a854aa89c9",
}
IMAGES = {
    "original": base.IMAGES["original"],
    "companion": ("ed09203497552f0f67d6bb87749b261abb3a14561634e691c01ba7aa8dcebbcf",
                  "62acc8dc3f309eb89cb4eb87bd931673edf9cc1de3c7481a1a481a31c80e10cf"),
}


def common():
    pins = base.common()
    pins["patches"] = [list(p) for p in PATCHES.items()]
    pins["reference"] = PRIOR
    for name in ("core.py", "Protocol.md", "Inspection/Read.csproj", "Inspection/Program.cs", "retained.txt"):
        pins["sources"]["Benchmarks/ServiceCore/" + name] = run.digest(HERE / name)
    return pins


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
    path = base.HERE / "slot16.json.gz"
    require(run.digest(path) == PRIOR, "reference pin")
    reference = json.loads(gzip.decompress(path.read_bytes()))
    prior = reference["pins"]
    base.verify(prior)
    require(reference["checks"] == checks(), "oracle drift")
    require(prior["generated"] == fixed["generated"], "generated driver drift")
    require(prior["images"]["original"] == fixed["images"]["original"], "original image drift")
    require((HERE / "retained.txt").read_text().splitlines()[0] == IMAGES["companion"][0], "inspection")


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
