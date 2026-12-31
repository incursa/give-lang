"""Freeze untimed controls, or collect on a separately granted, predeclared host reservation."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path
import platform
import subprocess

from evidence import BLOCKS, ORDER, SCHEMA, digest, encode, observe, review
from oracle import require

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TARGETS = ("jit", "aot")


def reservation(lock, hold):
    for path, name in ((lock, "GIVE_LAB_LOCK"), (hold, "GIVE_LAB_HOLD")):
        require(path is not None and path.is_absolute() and str(path) == os.environ.get(name) and path.is_file()
                and not path.resolve().is_relative_to(ROOT), name)
    require(not lock.samefile(hold) and hold.read_bytes().strip(), "dedicated external reservation")


def save(path, obj):
    with path.open("xb") as f:
        f.write(encode(obj))


def environment(out):
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0", TMPDIR=str(out / "temp") + "/")
    return env


def artifacts(args):
    def sha(path):
        return digest(path.read_bytes())

    require(sha(args.integrated) == args.reference, "integrated SHA")
    prior = json.loads(args.integrated.read_bytes())["pins"]
    host = prior["host"]
    for key, command in (("cpu", ["sysctl", "-n", "machdep.cpu.brand_string"]),
                         ("os", ["sw_vers", "-productVersion"]), ("build", ["sw_vers", "-buildVersion"]),
                         ("sdk", ["dotnet", "--version"])):
        require(host[key] == subprocess.check_output(command, text=True).strip(), key)
    require(host["arch"] == platform.machine() and host["runtime"] == "10.0.16", "deployment")
    old = prior["ordinary"]["final"]["drivers"]["balance"]
    for f in ("ControlTrace.cs", "Direct.cs"):
        require(sha(args.lab / "balance" / f) == old["generated"][f], f)
    for f in ("Monad.Runtime.dll", "MatchedFlows.dll"):
        require(sha(args.lab / "extra/lib" / f) == sha(args.out / "jit" / f) == old["files"]["jit"][f], f)
    for f in ("Checks.cs", "Matched.cs"):
        path = HERE.parent / "ServiceBalance" / f
        require(sha(path) == prior["shared"]["files"][str(path.relative_to(ROOT))], f)
    return dict(reference=args.reference, host=host, order=digest(encode(ORDER)),
                source={p.name: sha(p) for p in HERE.iterdir() if p.is_file()},
                generated=old["generated"], controls=prior["shared"]["controls"],
                deployments={rt: {p.name: sha(p) for p in (args.out / rt).iterdir()
                                  if p.is_file() and p.suffix != ".pdb"} for rt in TARGETS})


def snapshot():
    text = subprocess.check_output(["top", "-l", "2", "-s", "1", "-n", "0"], text=True)
    lines = [line for line in text.splitlines() if line.startswith(("Load Avg:", "CPU usage:"))]
    require(lines, "load snapshot")
    return lines


def utc():
    return datetime.now(timezone.utc).isoformat()


def collect(args):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    reservation(lock, hold)
    grant = hold.read_bytes()
    payload = args.pins.read_bytes()
    require(digest(payload) == args.manifest_sha256, "preflight SHA")
    manifest = json.loads(payload)
    require(set(manifest["checks"]) == set(TARGETS), "missing preflight")
    dest.mkdir()
    save(dest / "pins.json", manifest)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        try:
            require(hold.read_bytes() == grant and artifacts(args) == manifest["artifacts"], "build drift")
            for i, key in enumerate(ORDER):
                block, mode, rt, arm = key
                if i % 12 == 0:
                    save(dest / f"before-{block}.json", snapshot())
                require(hold.read_bytes() == grant, "reservation lost")
                row = dict(key=list(key), start=utc())
                try:
                    p = subprocess.run([args.out / rt / "ServiceLoad", "measure", mode, arm, ROOT, lock, hold],
                                       cwd=args.out, env=environment(args.out), text=True,
                                       capture_output=True, timeout=45)
                    row.update(code=p.returncode, stdout=p.stdout, stderr=p.stderr)
                except BaseException as exc:
                    row.update(code=None, stdout=str(getattr(exc, "stdout", "")), stderr=repr(exc))
                    raise
                finally:
                    row["end"] = utc()
                    save(dest / f"row-{i:03}.json", row)
                observe(row, key)
                if i % 12 == 11:
                    save(dest / f"after-{block}.json", snapshot())
            require(hold.read_bytes() == grant and artifacts(args) == manifest["artifacts"], "postflight")
        finally:
            fcntl.flock(stream, fcntl.LOCK_UN)
            print("RELEASED", flush=True)
    samples = [{k: json.loads((dest / f"{k}-{i}.json").read_bytes()) for k in ("before", "after")}
               for i in range(1, BLOCKS+1)]
    raw = dest / "load.jsonl.gz"
    with gzip.GzipFile(filename=str(raw), mode="xb", mtime=0) as stream:
        stream.write(encode(dict(schema=SCHEMA, manifest=manifest, host=samples)))
        for file in sorted(dest.glob("row-*.json")):
            stream.write(file.read_bytes())
    print(digest(raw.read_bytes()), flush=True)
    with gzip.open(raw) as stream:
        save(dest / "summary.json", review((json.loads(line) for line in stream), args.manifest_sha256))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("lab", "out", "integrated", "pins"):
        parser.add_argument("--"+key, type=Path, required=True)
    parser.add_argument("--reference", required=True)
    for key in ("approved-output", "lock", "hold"):
        parser.add_argument("--"+key, type=Path)
    parser.add_argument("--manifest-sha256")
    args = parser.parse_args()
    args.out = args.out.resolve()
    if args.approved_output:
        collect(args)
        return
    hold = Path(os.environ["GIVE_LAB_HOLD"])
    require(hold.is_absolute() and not hold.exists() and not args.pins.exists(), "fresh preflight")
    frozen = artifacts(args)
    reports = {}
    for rt in TARGETS:
        require(not hold.exists(), "HOLD")
        reports[rt] = json.loads(subprocess.check_output(
            ["python3", "-B", HERE / "check.py", args.out, rt, args.integrated, args.reference], text=True))
    require(not hold.exists() and frozen == artifacts(args), "artifacts changed")
    save(args.pins, dict(artifacts=frozen, checks=reports, order=frozen["order"]))
    print("PASS", digest(args.pins.read_bytes()))


if __name__ == "__main__":
    main()
