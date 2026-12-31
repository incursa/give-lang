"""Run existing CPU, stream, stage and Ninja controls on a trusted local git archive."""
import argparse
from datetime import datetime, timezone
from hashlib import sha256
import importlib.util
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import tarfile

from capture import revision
from resources import require


def verify(folder, archive):
    with tarfile.open(archive) as tar:
        for entry in tar:
            if entry.isfile():
                source = folder / entry.name
                require(source.is_file() and source.read_bytes() == tar.extractfile(entry).read(),
                        "Source changed at " + entry.name)


def pairs(folder, rust):
    # The original script asks Git for its containing checkout. Call the
    # original compiler and trial functions with the same seed and blocks,
    # and identify this archive directly instead of finding a parent .git.
    path = folder / "Benchmarks/compare.py"
    spec = importlib.util.spec_from_file_location("pairs", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    versions, files = module.compile_controls(rust)
    arms = [("csharp", "direct", 1), ("csharp", "fused", 1), ("csharp", "parallel", 2),
            ("cil", "serial", 1), ("cil", "auto", 1), ("cil", "auto", 2)]
    if rust:
        arms.extend(("rust", mode, w) for mode, w in
                    [("seq", 1), ("fused", 1), ("rayon", 1), ("rayon", 2), ("dispatch", 2)])
    rng = random.Random(1919)
    samples = []
    for batch in range(5):
        rng.shuffle(arms)
        for engine, mode, workers in arms:
            run = module.measure(engine, mode, workers, 11)
            samples.append(dict(engine=engine, mode=mode, workers=workers, batch=batch, **run))
    return dict(versions=versions, files=files, rounds=module.ROUNDS, checksum=module.ANSWER, samples=samples,
                runner=sha256(path.read_bytes()).hexdigest(), rust=rust)


def capture(archive, root, ninja, rust):
    rev = revision(archive)
    folder = root / "sources"
    folder.mkdir(parents=True)
    subprocess.run(["tar", "-xf", archive], cwd=folder, check=True)
    verify(folder, archive)
    environment = os.environ | dict(NINJA=str(ninja))
    py = sys.executable

    def run(*command, env=environment):
        return subprocess.check_output(command, cwd=folder, env=env, timeout=900)

    def keep(name, data):
        (root / name).write_bytes(data)
        return sha256(data).hexdigest()

    pins = {}
    started = datetime.now(timezone.utc).isoformat()
    cpu = pairs(folder, rust)
    pins["cpu.json"] = keep("cpu.json", json.dumps(cpu, separators=(",", ":"), allow_nan=False).encode())
    print("PASS CPU", rev, len(cpu["samples"]), "batches of 11", flush=True)

    lines = run(py, "-B", "Benchmarks/Jq/run.py", "--check", "--repeat", "9").decode().splitlines()
    require(lines[-1].startswith("PASS "), lines[-1])
    evidence = folder / lines[-1].split()[-1]
    pins["jq.json"] = keep("jq.json", evidence.read_bytes())
    print("PASS jq and Give stream process controls", flush=True)
    work = folder / "tmp/probe-build"
    run("dotnet", "build", "Benchmarks/StageProbe", "-c", "Release", "-m:2", "--artifacts-path", work)
    dll = work / "bin/StageProbe/release/StageProbe.dll"
    stage_env = environment | dict(DOTNET_PROCESSOR_COUNT="1")
    for i in (1, 2):
        name = f"stage{i}.json"
        pins[name] = keep(name, run("dotnet", dll, evidence.parent, env=stage_env))
        run(py, "-B", "Benchmarks/StageProbe/check.py", dll, evidence.parent, root / name, env=stage_env)
    print("PASS two independent six-pair stage probes and mutation checks", flush=True)

    for driver, test, target in [("run.py", "test_ninja.py", "ninja.json"),
                                 ("multi.py", "test_multi.py", "multi.json")]:
        run(py, "-B", "Benchmarks/Ninja/" + test)
        lines = run(py, "-B", "Benchmarks/Ninja/" + driver, "--ninja", ninja, "--repeat", "9").decode().splitlines()
        require(lines[-1].startswith("PASS "), lines[-1])
        pins[target] = keep(target, (folder / lines[-1].split()[-1]).read_bytes())
        print("PASS", target, "nine histories per worker limit", flush=True)
    verify(folder, archive)
    meta = dict(revision=rev, archive=sha256(archive.read_bytes()).hexdigest(), started=started, files=pins,
                finished=datetime.now(timezone.utc).isoformat())
    (root / "meta.json").write_text(json.dumps(meta, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--ninja", type=Path, required=True)
    parser.add_argument("--with-rust", action="store_true")
    args = parser.parse_args()
    capture(args.archive.resolve(), args.out.resolve(), args.ninja.resolve(), args.with_rust)
