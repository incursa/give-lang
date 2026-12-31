"""Replay checked process launches in an already verified local capture.

This pass is separate from the original clocks. In each single-threaded
CPython worker wait4 supplies the same pid/status as waitpid, plus the one
child's peak RSS and CPU. Nothing is injected into the measured executable.
"""
from contextlib import contextmanager
from datetime import datetime, timezone
import argparse
import hashlib
import json
import os
from pathlib import Path
import random
import subprocess
import sys
from time import perf_counter_ns
from types import SimpleNamespace
from unittest.mock import patch

SUITES = ("Queens", "Pipelines", "Parsec", "ScoreMore", "Ripgrep", "Rollup")
HERE = Path(__file__).resolve()
TMP = Path("tmp")
LABS = Path("Benchmarks")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


@contextmanager
def observe(count=1):
    samples = []

    def collect(pid, flags):
        actual, status, usage = os.wait4(pid, flags)
        if actual > 0:
            samples.append(dict(cpuMs=1000 * (usage.ru_utime + usage.ru_stime),
                                peakBytes=usage.ru_maxrss * (1 if sys.platform == "darwin" else 1024)))
        return actual, status

    with patch.object(os, "waitpid", collect):
        yield samples
    require(len(samples) == count and all(r["peakBytes"] > 0 and r["cpuMs"] > 0 for r in samples),
            f"Expected {count} complete wait4 records, got {len(samples)}")


def load(path):
    return json.loads(Path(path).read_bytes())


def queens():
    sys.path.insert(0, str(LABS / "ScoreCapture"))
    import queens as q
    require(q.files() == load(q.OUT / "queens.json")["files"], "Changed Queen deployment")
    for key in q.order():
        n, block, mode, workers = key
        with observe() as usage:
            sample = (q.q.native(n, q.DEPTH, workers if mode == "bots-omp" else 0, False)
                      if mode.startswith("bots-") else q.managed(n, mode, workers))
        q.validate(dict(size=n, block=block, mode=mode, workers=workers, **sample), key)
        yield "queens", f"N{n}", workers, mode, block, dict(**usage[0], ms=sample["B_process_ns"] / 1e6)


def pipelines():
    sys.path.insert(0, str(LABS / "ScoreCapture"))
    import pipelines as p
    import score
    doc = load(TMP / "pipelines.json")
    score.pipeline_rows(doc)
    cases = {r["case"] if r["family"] == "jq" else "frames":
             (p.WORK / ("dense.jsonl" if r["family"] == "jq" else "frames.gray"),
              "jq" if r["family"] == "jq" else "ffmpeg", r["work"]) for r in doc["rows"]}
    for key in p.order(cases):
        case, block, engine = key
        argv = p.commands(case, *cases[case][:2])[engine]
        with observe() as usage:
            start = perf_counter_ns()
            proc = subprocess.run(argv, check=True, env=os.environ | p.CONTROLS, timeout=120, capture_output=True)
            ns = perf_counter_ns() - start
        require(not proc.stderr, "Pipeline diagnostics")
        p.validate(dict(case=case, block=block, engine=engine, argv=argv, ns=ns, stdout=proc.stdout.decode()), key, cases)
        family, label = ("frames", "gray8") if case == "frames" else ("jq", case)
        yield family, label, 1, engine, block, dict(**usage[0], ms=ns / 1e6)


def parsec():
    sys.path.insert(0, str(LABS / "DedupReference"))
    import compare_roi as roi
    host = (TMP / "runtime-10.0.16").resolve()
    os.environ.update(DOTNET_ROOT=str(host), PATH=str(host) + os.pathsep + os.environ["PATH"])
    os.environ.pop("DOTNET_PROCESSOR_COUNT", None)
    old = load(TMP / "survey/matched.out")
    manifest, _, artifacts = roi.provenance(old["variants"])
    require(artifacts == old["artifacts"], "Changed encoder deployment")
    args = SimpleNamespace(repeat=9, variants=old["variants"])
    rng = random.Random(old["seed"])
    for source in old["runs"]:
        name, cuts = source["case"], source["cuts"]
        # Exclude the initial uninstrumented oracle from this resource series.
        with observe(1 + len(source["rows"])) as usage:
            report = roi.case_run(name, cuts, manifest, args, rng)
        rows = report.pop("rows")
        require(report == {k: v for k, v in source.items() if k != "rows"}, "Changed encoder work")
        for sample, prior, used in zip(rows, source["rows"], usage[1:], strict=True):
            for field in ("block", "variant", "workers", "argv", "output_sha256", "decisions_sha256", "chunks", "literals"):
                require(sample[field] == prior[field], f"Encoder mismatch in {field}")
            yield "parsec", name, sample["workers"], sample["variant"], sample["block"], dict(
                **used, ms=sample["process_ns"] / 1e6, regionMs=sample["wall_ns"] / 1e6, regionCpuMs=sample["cpu_ns"] / 1e6)


def more():
    sys.path.insert(0, str(LABS / "ScoreMore"))
    import capture
    lab = capture.lab
    for spec, validate in capture.matrix(False):
        source = load(lab.WORK / (spec["case"] + ".json"))
        lab.replay(source, spec, validate)
        for block, arm in lab.order(spec["seed"]):
            with observe() as usage:
                result = lab.launch(spec["commands"][arm])
            validate(arm, result)
            yield spec["family"], spec["case"], 1, arm, block, dict(**usage[0], ms=result["ns"] / 1e6)


def ripgrep():
    sys.path.insert(0, str(LABS / "Ripgrep"))
    import run
    cases = {name: run.tree(name) for name in run.CASES}
    raw = load(run.RAW)
    run.REVISION = raw["revision"]
    run.summarize(raw, cases)
    run.check_work(cases)
    for block, case, engine in run.order():
        if engine not in run.ENGINES[:3]:
            continue
        folder, paths, _ = cases[case]
        with observe() as usage:
            result, ns = run.launch(run.command(engine, folder))
        run.validate(result, paths)
        yield "ripgrep-exists", case, 1, engine, block, dict(**usage[0], ms=ns / 1e6)


def rollup():
    sys.path.insert(0, str(LABS / "Rollup"))
    import run
    cases = run.fixtures(verify=True)
    run.summarize(load(run.RAW), cases)
    for case, block, engine in run.schedule():
        with observe() as usage:
            start = perf_counter_ns()
            result = run.output([*run.COMMANDS[engine], *cases[case]["paths"]])
            ns = perf_counter_ns() - start
        require(result == cases[case]["stdout"].encode(), "Rollup mismatch")
        yield "duckdb-rollup", case, 1, engine, block, dict(**usage[0], ms=ns / 1e6)


def worker(name):
    impl = dict(Queens=queens, Pipelines=pipelines, Parsec=parsec, ScoreMore=more, Ripgrep=ripgrep, Rollup=rollup)
    groups = {}
    for family, case, workers, engine, block, measurement in impl[name]():
        series = groups.setdefault((family, case, workers, engine), [])
        require(block == len(series) - 1, "Changed sample order")
        series.append(measurement)
    require(groups and all(len(series) == 10 for series in groups.values()), "Incomplete resource pass")
    return [dict(family=f, case=c, workers=w, engine=e, samples=s[1:]) for (f, c, w, e), s in groups.items()]


def capture(args):
    roots = {s: args.root / s for s in SUITES[3:]}
    score = args.score or (args.root / "ScoreCapture")
    roots.update({s: score for s in SUITES[:3]})
    sources = [score / "tmp/scorecard.json", *(roots[s] / "tmp/more.json" for s in SUITES[3:])]
    revisions = {load(p)["revision"] for p in sources}
    require(len(revisions) == 1, "Captures must have a common revision")
    require(args.out and not args.out.exists(), "Provide a fresh --out")
    data = dict(revision=revisions.pop(), started=datetime.now(timezone.utc).isoformat(),
                inputs=[hashlib.sha256(p.read_bytes()).hexdigest() for p in sources], rows=[])
    for suite in SUITES:
        root = roots[suite].resolve()
        python = sys.executable if suite != "Rollup" else root / "tmp/venv/bin/python"
        samples = json.loads(subprocess.check_output([python, "-B", HERE, "--worker", suite], cwd=root, timeout=900))
        print("PASS", suite, len(samples), "resource series", flush=True)
        data["rows"].extend(samples)
    require(len(data["rows"]) == 80, "Expected the complete process matrix.")
    data["finished"] = datetime.now(timezone.utc).isoformat()
    with args.out.open("x") as f:
        json.dump(data, f, separators=(",", ":"), allow_nan=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path)
    parser.add_argument("--score", type=Path, help="Override ScoreCapture directory for a split capture.")
    parser.add_argument("--out", type=Path)
    parser.add_argument("--worker", choices=SUITES, help=argparse.SUPPRESS)
    options = parser.parse_args()
    if options.worker:
        print(json.dumps(worker(options.worker), allow_nan=False))
    else:
        capture(options)
