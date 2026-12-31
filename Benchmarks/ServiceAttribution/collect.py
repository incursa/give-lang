"""Pin and check by default. Capture only under an exclusive lab grant. Replay needs no binaries."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
import subprocess

from contrast import ARMS, BLOCKS, CELLS, HERE, observe, schedule, summarize, require, run
from controls import IDS, INPUT, HOLD, header
from study import expected
from lab import cpu, capture

ROOT = HERE.parents[1]
SEQ = "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3"
DLLS = {"Quoting.dll": "2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697",
        "Monad.Runtime.dll": "f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16"}


def sources():
    files = [HERE / name for name in ("Protocol.md", "build.sh", "Attribution.csproj", "Checks.cs",
                                      "Matched.cs", "contrast.py", "collect.py")]
    files += [ROOT / p for p in ("Experiments/Runtime/CallbackTrace.cs", "Benchmarks/MatchedNext/run.py",
              "Benchmarks/MatchedNext/Service/Quote.msf", "Benchmarks/MatchedNext/Service/Driver.cs",
              "Benchmarks/ServiceLatency/Program.cs", "Benchmarks/ServiceLatency/controls.py",
              "Benchmarks/ServiceLatency/study.py", "Benchmarks/ServiceLatency/lab.py", "Benchmarks/MatchedMore/model.py")]
    return {str(p.relative_to(ROOT)): run.digest(p) for p in files}


def pins(work, patch):
    folder = work / "attribution"
    quote = run.load(work / "pins.json")
    require(quote["host"] == capture.host() and quote["controls"] == run.CONTROLS, "host")
    require(quote["source"]["revision"] == "b100aebbecf4087dd3efb3c330590678d808e6d5"
            and run.digest(patch) == SEQ, "revision")
    require(run.digest(work / "Quote/inspect.json") == quote["inspection"] and
            quote["route"]["strategy"] == "async-sequence" and quote["route"]["reason"] == "sequential-int32",
            "sequence route")
    require((work / INPUT).read_bytes() == IDS, "input")
    files = {str(p.relative_to(folder)): run.digest(p) for rt in run.RUNTIMES
             for p in sorted((folder / rt).iterdir()) if p.is_file() and p.suffix != ".pdb"}
    for name, sha in DLLS.items():
        require(files[f"jit/{name}"] == sha == run.digest(work / "Quote/lib" / name)
                == quote["binaries"][f"Quote/lib/{name}"], name)
    require(all(files[f"{rt}/Attribution"] for rt in run.RUNTIMES), "missing image")
    return dict(quote=quote, patch=SEQ, sources=sources(), files=files, input=run.sha(IDS),
                generated={p.name: run.digest(p) for p in sorted(folder.glob("*.cs"))},
                order=run.sha(run.encode(list(schedule()))))


def launch(work, rt, *args):
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(run.CONTROLS, TMPDIR=str(work / "temp") + "/")
    return subprocess.run([work / "attribution" / rt / "Attribution", *args], text=True,
                          capture_output=True, cwd=work, env=env, timeout=45)


def checks(work):
    controls = {}
    for rt in run.RUNTIMES:
        require(not HOLD.exists(), "HOLD")
        proc = launch(work, rt, "controls")
        lines = proc.stdout.splitlines()
        require(not proc.stderr and proc.returncode == 0 and len(set(lines)) == len(lines) == 87
                and all(line.startswith("PASS ") for line in lines), proc.stderr[:500])
        controls[rt] = lines
    require(controls["jit"] == controls["aot"], "callback mismatch")
    traces = {}
    for mode, rt in CELLS:
        work_result, trace = expected(mode)
        for arm in ARMS:
            require(not HOLD.exists(), "HOLD")
            proc = launch(work, rt, "check", arm, work / INPUT, mode)
            require(not proc.stderr and proc.returncode == 0 and
                    proc.stdout.splitlines() == [header(rt), work_result, trace, run.sha(IDS)], (arm, rt, mode))
            traces[f"{arm}/{rt}/{mode}"] = dict(result=work_result, trace=run.sha(trace.encode()))
    return dict(controls=controls, traces=traces)


def execute(args, work):
    hold, lock, dest = args.hold, args.lock, args.approved_output
    require(hold and hold.is_file() and lock and lock.is_file() and lock.is_absolute()
            and not lock.resolve().is_relative_to(ROOT), "exclusive reservation")
    frozen = run.load(args.pins)
    dest.mkdir()
    run.write(dest / "pins.json", frozen)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and frozen["pins"] == pins(work, args.patch), "preflight drift")
        for i, key in enumerate(schedule()):
            block, mode, rt, _, arm = key
            require(hold.is_file(), "lost reservation")
            if i % 12 == 0:
                run.write(dest / f"before-{block}.json", cpu())
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            try:
                proc = launch(work, rt, "measure", arm, work / INPUT, mode)
                row.update(code=proc.returncode, output=proc.stdout, error=proc.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            observe(row, key)
            if i % 12 == 11:
                run.write(dest / f"after-{block}.json", cpu())
        require(frozen["pins"] == pins(work, args.patch), "capture drift")
    print("RELEASED", flush=True)
    bundle = dict(**frozen, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
                  cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                       for b in range(1, BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    print(run.digest(path), flush=True)
    run.write(dest / "summary.json", replay(path, run.digest(path)))


def replay(path, sha):
    require(run.digest(path) == sha, "bundle pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    p = raw["pins"]
    require(p["sources"] == sources() and p["patch"] == SEQ and p["input"] == run.sha(IDS)
            and p["order"] == run.sha(run.encode(list(schedule()))), "source drift")
    require(all(p["files"][f"jit/{name}"] == digest for name, digest in DLLS.items()), "artifacts")
    require(raw["controls"]["jit"] == raw["controls"]["aot"] and len(raw["controls"]["jit"]) == 87, "controls")
    for mode, rt in CELLS:
        result, trace = expected(mode)
        for arm in ARMS:
            require(raw["traces"][f"{arm}/{rt}/{mode}"] == dict(result=result, trace=run.sha(trace.encode())),
                    "work mismatch")
    require(len(raw["cpu"]) == BLOCKS and all(b["before"] and b["after"] for b in raw["cpu"]), "load")
    stamps = [datetime.fromisoformat(row["utc"]) for row in raw["rows"]]
    require(stamps == sorted(set(stamps)), "launch order")
    return summarize(raw["rows"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("work", "patch", "pins", "hold", "lock", "approved-output", "replay"):
        parser.add_argument("--" + name, type=Path)
    parser.add_argument("--sha256")
    args = parser.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.work and args.patch and args.pins, "pass --work, --patch and --pins")
    work = args.work.resolve()
    if args.approved_output:
        execute(args, work)
    else:
        fixed = pins(work, args.patch)
        evidence = checks(work)
        require(fixed == pins(work, args.patch), "drift during preflight")
        run.write(args.pins, dict(pins=fixed, **evidence))
        print("PASS controls 174, traces 12, planned launches", len(list(schedule())), run.digest(args.pins))


if __name__ == "__main__":
    main()
