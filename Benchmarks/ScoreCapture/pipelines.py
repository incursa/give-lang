"""Single-worker whole-process blackframe and dense integer pipelines."""
import importlib.util
import json
import os
import platform
import random
import shutil
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path

from metrics import stats
from queens import HERE, ROOT, TMP, OUT, VERSION, q, require, write

WORK = OUT / "pipelines"
CASES = ("frames", "full", "take10")
CONTROLS = dict(DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0", LC_ALL="C")


def load(name):
    spec = importlib.util.spec_from_file_location(name, HERE.parent / name / "run.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


frames, jq = load("Discovery"), load("Jq")


def build():
    WORK.mkdir(parents=True, exist_ok=True)
    compiler = q.BUILD / "bin/Library/release"
    jq.prepare(WORK, compiler, False)
    tool = ["dotnet", compiler / "Monad.Library.dll"]
    (WORK / "frames.json").write_bytes(subprocess.check_output(
        [*tool, "project-plan", "Benchmarks/Discovery/Frames.gv"]))
    for case in CASES:
        subprocess.run([*tool, "compile-plan", "--target", "cil", WORK / (case + ".json"), WORK / case], check=True)
    subprocess.run(["sh", HERE / "Pipeline/build.sh"], check=True)


def fixtures():
    gray = WORK / "frames.gray"
    dense = WORK / "dense.jsonl"
    inputs = frames.generate()
    expected = frames.oracle(inputs, 32, 98)
    require(len(inputs) == 64 and len(expected) == 42, "wrong frame corpus")
    gray.write_bytes(b"".join(inputs))
    dense.write_bytes(b"".join(f"{x}\n".encode() for x in jq.generate(262144, 90)))
    data = dense.read_bytes()
    cases = dict(frames=(gray, "ffmpeg", dict(width=160, height=90, frames=64, threshold=32, amount=98,
                                              reported=42, suppressed=22, pairs=[list(p) for p in expected])))
    for mode in jq.MODES:
        work = jq.oracle(data, mode)
        cases[mode] = (dense, "jq", dict(rows=262144, target_percent=90, **work))
    return cases


def commands(case, path, native):
    cmd = (frames.commands(None, path, 32, 98)["ffmpeg"] if case == "frames"
           else jq.commands(WORK, None, path, case)["jq"])
    commands = {native: list(map(str, cmd))}
    for engine in ("jit", "aot"):
        commands[engine] = [str(WORK / f"{case}-{engine}/Process"), str(path)]
    return commands


def pins():
    files = [*sorted((HERE / "Pipeline").glob("*")), HERE / "pipelines.py", HERE / "metrics.py",
             frames.HERE / "run.py", frames.HERE / "Frames.gv", frames.HERE / "Frames.gv.json",
             ROOT / jq.CASE / "Case.jq", ROOT / jq.CASE / "Case.gv", ROOT / jq.CASE / "Case.gv.json",
             ROOT / jq.CASE / "run.py", WORK / "Case.gv", WORK / "Case.gv.json",
             WORK / "frames.gray", WORK / "dense.jsonl"]
    bcl = WORK / "bcl/bin/RecordBcl/release/RecordBcl.dll"
    files.append(bcl)
    for case in CASES:
        api = WORK / case / "api.json"
        manifest = json.loads(api.read_bytes())
        plan = WORK / (case + ".json")
        require(q.digest(plan) == manifest["planSha256"], "plan pin mismatch")
        files += [api, plan]
        dll = "SegmentPipeline.dll" if case == "frames" else "RecordPipeline.dll"
        for file, digest in [(WORK / case / dll, manifest["assemblySha256"]),
                             (WORK / case / "Monad.Runtime.dll", manifest["runtimeSha256"]), (bcl, q.digest(bcl))]:
            copies = [file, WORK / f"{case}-jit" / file.name,
                      WORK / f"build-{case}-aot/bin/Process/release_osx-arm64" / file.name]
            require(all(q.digest(f) == digest for f in copies), f"generated assembly mismatch in {case}")
            files.extend(copies)
        files.extend(WORK / f"{case}-{suffix}" for suffix in
                     ("jit/Process", "jit/Process.dll", "jit/libcoreclr.dylib", "aot/Process"))
    result = {str(f.relative_to(ROOT)): q.digest(f) for f in files}
    for tool in ("ffmpeg", "jq"):
        exe = Path(shutil.which(tool))
        result[str(exe)] = q.digest(exe)
    return result


def order(cases):
    rng = random.Random(3401)
    for case, (_, native, _) in cases.items():
        for block in range(-1, 9):
            engines = [native, "jit", "aot"]
            rng.shuffle(engines)
            for engine in engines:
                yield case, block, engine


def validate(row, key, cases):
    case, block, engine = key
    path, native, work = cases[case]
    require((row["case"], row["block"], row["engine"]) == key, "wrong pipeline order")
    require(row["argv"] == commands(case, path, native)[engine], "pipeline command")
    require(type(row["ns"]) is int and row["ns"] > 0, "bad process clock")
    if case == "frames":
        pairs = frames.records("ffmpeg" if engine == "ffmpeg" else "ms_host", row["stdout"])
        require([list(p) for p in pairs] == work["pairs"], "frame pair mismatch")
    else:
        require(row["stdout"].strip() == str(work["sum"]), "sum mismatch")


def summarize(report, cases):
    require(report["files"] == pins() and report["controls"] == CONTROLS, "pipeline pins")
    for row, key in zip(report["launches"], order(cases), strict=True):
        validate(row, key, cases)
    rows = []
    for case, (path, native, work) in cases.items():
        for engine in (native, "jit", "aot"):
            if engine != native:
                require(report["runtime"][case][engine] == f"{VERSION} 1 {engine == 'jit'}", "runtime mismatch")
            values = [r["ns"]/1e6 for r in report["launches"]
                      if r["case"] == case and r["engine"] == engine and r["block"] >= 0]
            rows.append(dict(family="frames" if native == "ffmpeg" else "jq",
                             case="gray8" if case == "frames" else case, engine=engine, workers=1,
                             input_sha256=q.digest(path), work=work, process_ms=stats(values)))
    return rows


def capture():
    cases = fixtures()
    env = os.environ | CONTROLS
    report = dict(schema="give.score.process.v1", files=pins(), controls=CONTROLS, runtime={},
                  host=platform.platform(), ffmpeg=frames.execute("ffmpeg", "-version").splitlines()[0],
                  jq=frames.execute("jq", "--version").strip(), launches=[], seed=3401,
                  start=datetime.now(timezone.utc).isoformat(), load_start=os.getloadavg())
    for case, (path, native, _) in cases.items():
        report["runtime"][case] = {}
        for engine in ("jit", "aot"):
            exe = commands(case, path, native)[engine][0]
            version = subprocess.check_output([exe, "--runtime"], env=env, text=True).strip()
            require(version == f"{VERSION} 1 {engine == 'jit'}", "unexpected runtime")
            report["runtime"][case][engine] = version
    for key in order(cases):
        case, block, engine = key
        path, native, _ = cases[case]
        argv = commands(case, path, native)[engine]
        start = time.perf_counter_ns()
        proc = subprocess.run(argv, check=True, env=env, timeout=120, capture_output=True)
        elapsed = time.perf_counter_ns() - start
        require(not proc.stderr, f"unexpected diagnostic {proc.stderr[:200]}")
        row = dict(case=case, block=block, engine=engine, argv=argv, ns=elapsed, stdout=proc.stdout.decode())
        validate(row, key, cases)
        report["launches"].append(row)
    report.update(load_end=os.getloadavg(), end=datetime.now(timezone.utc).isoformat())
    report["rows"] = summarize(report, cases)
    write(TMP / "pipelines.json", report)
    for r in report["rows"]:
        print(r["case"], r["engine"], r["process_ms"]["median"], r["process_ms"]["variable"])


if __name__ == "__main__":
    os.chdir(ROOT)
    build()
    capture()
