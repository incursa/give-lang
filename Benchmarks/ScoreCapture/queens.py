"""Fresh, verified direct generated traversal versus BOTS. Run from an isolated archive."""
import json
import os
import platform
import random
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TMP = ROOT / "tmp"
OUT = TMP / "score"
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE.parent / "Queens"))
import compare as q

VERSION = "10.0.16"
SIZES = (12, 10)
DEPTH = 3
REPEAT = 9
SEED = 34
CELLS = [("bots-serial", 1)] + [(mode, w) for mode in ("bots-omp", "jit", "aot") for w in (1, 2)]
require = q.require


def write(path, data):
    path.write_text(json.dumps(data, indent=2, allow_nan=False) + "\n")


def files():
    inputs = [HERE / name for name in ("Program.cs", "SearchHost.csproj", "publish.sh", "queens.py")]
    inputs += [q.HERE / "compare.py", q.HERE / "Queens.csproj", *sorted((q.HERE / "Rules").glob("*"))]
    inputs += [q.bots.HERE / name for name in ("probe.c", "run.py", "audit.py")]
    inputs += [OUT / "build.json", q.bots.OUT / f"{q.bots.PIN}.tar.gz", *sorted(q.bots.OUT.glob("nqueens-*"))]
    inputs += [OUT / name for name in ("aot/SearchHost", "jit/SearchHost", "jit/SearchHost.dll",
                                      "jit/libcoreclr.dylib", "jit/libclrjit.dylib")]
    meta = q.BUILD / "obj/Queens/release/MonadSharp/Queens.csproj"
    inputs += [meta / name for name in ("search.json", "search/api.json", "compiled/api.json")]
    for dll in ("QueensRules.dll", "Monad.Runtime.dll", "PrefixSearch.dll"):
        copies = [directory / dll for directory in
                  (q.APP, OUT / "lib", OUT / "jit", OUT / "build-aot/bin/SearchHost/release_osx-arm64")]
        require(len(set(map(q.digest, copies))) == 1, "generated input mismatch " + dll)
        inputs.extend(copies)
    return {str(f.relative_to(ROOT)): q.digest(f) for f in inputs}


def order():
    rng = random.Random(SEED)
    for n in SIZES:
        for block in range(-1, REPEAT):
            cells = CELLS.copy()
            rng.shuffle(cells)
            for mode, workers in cells:
                yield n, block, mode, workers


def expected(n):
    values = q.expected(n, DEPTH, "direct")
    return {k: values[k] for k in ("solutions", "candidates", "pairs", "rejected", "frontier")}


def managed(n, mode, workers):
    args = [f"tmp/score/{mode}/SearchHost", str(n), str(DEPTH), str(workers)]
    env = dict(DOTNET_PROCESSOR_COUNT=str(workers), DOTNET_TieredCompilation="0")
    raw, times = q.invoke(args, os.environ | env)
    out = json.loads(raw)
    return dict(command=args, env=env, output=out, **times, A_ms=out["ticks"] * 1000 / out["frequency"])


def validate(row, key):
    n, block, mode, w = key
    require((row["size"], row["block"], row["mode"], row["workers"]) == key, "wrong order or cell")
    if mode.startswith("bots-"):
        case = q.bots.Case("nqueens", n, DEPTH if mode == "bots-omp" else 0, w if mode == "bots-omp" else 0)
        args = case.command(False)
        args[0] = "tmp/bots/" + args[0]
        controls = case.env(False)
        ms = case.parse(row["row"]) / 1000
    else:
        out = row["output"]
        fields = expected(n) | dict(runtime=VERSION, dynamicCode=mode == "jit", size=n,
                                    cutoff=DEPTH, workers=w, processors=w)
        for k, v in fields.items():
            require(out[k] == v and type(out[k]) is type(v), f"{k} mismatch for {key}")
        require(1 <= out["mapThreads"] <= w, "invalid participant count")
        require(out["frequency"] > 0 and out["ticks"] > 0, "invalid search timer")
        ms = out["ticks"] * 1000 / out["frequency"]
        args = [f"tmp/score/{mode}/SearchHost", str(n), str(DEPTH), str(w)]
        controls = dict(DOTNET_PROCESSOR_COUNT=str(w), DOTNET_TieredCompilation="0")
    require(row["command"] == args and row["env"] == controls, "unexpected invocation")
    require(row["A_ms"] == ms and 0 < ms <= row["B_process_ns"] / 1e6, "inconsistent timers")


def capture():
    build = json.loads((OUT / "build.json").read_text())
    require(build["sha256"] == q.bots.SHA, "wrong BOTS source")
    report = dict(schema="give.queens.direct.v1", runtime=VERSION, seed=SEED, repeat=REPEAT,
                  cutoff=DEPTH, start=datetime.now(timezone.utc).isoformat(),
                  host=platform.platform(), cpus=os.cpu_count(), load_start=os.getloadavg(),
                  cpu=subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip(),
                  sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                  clang=subprocess.check_output(["clang", "--version"], text=True).splitlines()[0],
                  files=files(), oracle={}, probes=[], rows=[])
    for n in SIZES:
        report["oracle"][str(n)] = expected(n)
        for threads in (0, 1, 2):
            report["probes"].append(dict(size=n, threads=threads, **q.native(n, DEPTH, threads, True)))
    for key in order():
        n, block, mode, w = key
        if mode.startswith("bots-"):
            sample = q.native(n, DEPTH, w if mode == "bots-omp" else 0, False)
        else:
            sample = managed(n, mode, w)
        row = dict(size=n, block=block, mode=mode, workers=w, **sample)
        validate(row, key)
        report["rows"].append(row)
    report.update(load_end=os.getloadavg(), end=datetime.now(timezone.utc).isoformat())
    require(files() == report["files"], "artifacts changed during capture")
    write(OUT / "queens.json", report)


def build():
    OUT.mkdir(parents=True, exist_ok=True)
    archive = q.bots.OUT / f"{q.bots.PIN}.tar.gz"
    require(q.digest(archive) == q.bots.SHA, "missing or invalid cached BOTS source")
    write(OUT / "build.json", q.build())
    subprocess.run(["sh", HERE / "publish.sh"], check=True, cwd=ROOT)
    check = json.loads(subprocess.check_output(["dotnet", q.DLL, "--check"], text=True))
    require(check == dict(attacks=1584, decisions=624), "failed Queens rules sweep")


if __name__ == "__main__":
    os.chdir(ROOT)
    build()
    capture()
