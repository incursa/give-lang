"""Recheck empty reductions and the external jq process on retained release inputs."""
import argparse
import gzip
from importlib.util import module_from_spec, spec_from_file_location
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess

import empty_stage
from evidence import HERE, ORDER, clock, digest, load, parse, require

HOST = HERE / "ReleaseStages.cs"
JQ_DRIVER = HERE.parent / "Jq/run.py"
MODES = ("full", "take10")
CASES = [(m, e) for m in MODES for e in ("interpreter", "cil")]
ROWS = "rows-262144-1.jsonl"


def identity():
    return dict(host=digest(HOST.read_bytes()), project=digest(empty_stage.PROJECT.encode()),
                jqDriver=digest(JQ_DRIVER.read_bytes()), driver=digest(Path(__file__).read_bytes()))


def pins(run):
    s, q = run["stage1"], run["jq"]
    row, = [r for r in q["cases"] if (r["rows"], r["target_percent"], r["mode"]) == (262144, 1, "take10")]
    empty = {r["mode"]: r for r in s["cases"] if r["rows"] == 0}
    require(set(empty) == set(MODES) and s["workers"] == 1 and q["sources"]["run.py"] == identity()["jqDriver"]
            and row["logical"] == dict(sum=9196310, rows_needed=954, after_first_filter=477,
                                      reduced=10, undemanded_rows=261190), "Different reference work")
    return dict(revision=run.revision, stage=run.hashes["stage1"], jq=run.hashes["jq"], binaries=s["binaries"],
                plans={m: empty[m]["planSha256"] for m in MODES}, runtime=s["runtime"], frequency=s["frequency"],
                executable=q["jq_sha256"], version=q["jq"], query=q["sources"]["Case.jq"], input=row["sha256"],
                result=row["logical"]["sum"])


def prepare(folder, root, pin):
    src = root / "extras/sources"
    original = src / "tmp/probe-build/bin/StageProbe/release"
    inputs = folder / "input"
    inputs.mkdir(parents=True)
    for filename, sha in pin["binaries"].items():
        data = (original / filename).read_bytes()
        require(digest(data) == sha, "Changed probe dependency")
        if filename != "StageProbe.dll":
            (inputs / filename).write_bytes(data)
    plans, = (src / "tmp").glob("jq-*/full.json")
    directory = plans.parent
    for mode, sha in pin["plans"].items():
        require(digest((directory / (mode + ".json")).read_bytes()) == sha, "Changed plan")
    shutil.copyfile(HOST, folder / HOST.name)
    (folder / "Stages.csproj").write_text(empty_stage.PROJECT)
    subprocess.run(["dotnet", "build", "-c", "Release", "-m:1", "-v:q", "-nr:false"], cwd=folder, check=True)
    cmd = ["dotnet", folder / "bin/Release/net10.0/Stages.dll", directory]
    query = src / "Benchmarks/Jq"
    data = directory / ROWS
    require(digest(Path(shutil.which("jq")).read_bytes()) == pin["executable"]
            and subprocess.check_output(["jq", "--version"]).decode().strip() == pin["version"]
            and digest((query / "Case.jq").read_bytes()) == pin["query"] and digest(data.read_bytes()) == pin["input"]
            and digest((query / "run.py").read_bytes()) == identity()["jqDriver"], "Changed jq probe")
    # Reuse the checked-in process boundary and oracle against each original directory.
    spec = spec_from_file_location("jq_driver", JQ_DRIVER)
    driver = module_from_spec(spec)
    spec.loader.exec_module(driver)
    driver.ROOT = src
    expected = driver.oracle(data.read_bytes(), "take10")
    require(expected["sum"] == pin["result"] and expected["rows_needed"] == 954, "Incorrect prefix")
    jq = driver.commands(directory, None, data.relative_to(src), "take10")["jq"]
    return cmd, lambda: driver.measure("jq", jq, pin["result"])


def jq_order():
    for i in range(-1, 33):
        for name in (ORDER if i % 2 == 0 else reversed(ORDER)):
            yield i, name


def acquire(evidence, roots, scratch, output):
    runs, _ = load(evidence)
    controls = {name: pins(run) for name, run in runs.items()}
    scratch.mkdir(parents=True)
    work = {k: prepare(scratch / k, roots[k], controls[k]) for k in ORDER}
    doc = dict(schema="give.preview.release-repeat.v1", sources=identity(), controls=controls,
               started=empty_stage.now(), stages=[], processes=[])
    for i, k in empty_stage.order():
        raw = subprocess.check_output([*work[k][0], str(i)], timeout=60,
                                      env=os.environ | {"DOTNET_PROCESSOR_COUNT": "1"})
        doc["stages"].append(dict(trial=i, name=k, **parse(raw)))
    for i, k in jq_order():
        doc["processes"].append(dict(trial=i, name=k, **work[k][1]()))
    doc["finished"] = empty_stage.now()
    with output.open("xb") as out:
        out.write(gzip.compress(json.dumps(doc, allow_nan=False).encode(), mtime=0))
    return check(doc, runs)


def check(doc, runs):
    controls = {name: pins(run) for name, run in runs.items()}
    require(doc["schema"] == "give.preview.release-repeat.v1" and doc["sources"] == identity()
            and doc["controls"] == controls and runs[ORDER[-1]].end < clock(doc["started"]) < clock(doc["finished"]),
            "Wrong capture or caller")
    images = {m: set() for m in MODES}
    results = {"-".join(c): {k: [] for k in ORDER} for c in CASES}
    process = {field: {k: [] for k in ORDER} for field in ("wall_ns", "cpu_ns")}
    allocated = {e: set() for _, e in CASES}
    for (i, k), run in zip(empty_stage.order(), doc["stages"], strict=True):
        pin = controls[k]
        require((run["trial"], run["name"], run["count"], run["runtime"], run["frequency"]) ==
                (i, k, 65536, pin["runtime"], pin["frequency"]), "Changed execution")
        for m, p in zip(MODES, run["plans"], strict=True):
            require(p["mode"] == m and p["plan"] == pin["plans"][m]
                    and len(bytes.fromhex(p["image"])) == 32, "Changed plan")
            images[m].add(p["image"])
        samples = {c: [] for c in CASES}
        sequence = ((n, m, e) for n in range(-4, 9)
                    for m, e in (reversed(CASES) if (n + i) % 2 else CASES))
        for (n, m, e), b in zip(sequence, run["batches"], strict=True):
            require((b["index"], b["mode"], b["engine"]) == (n, m, e)
                    and all(type(b[f]) == int and b[f] > 0 for f in ("elapsed", "allocated")), "Invalid batch")
            if n >= 0:
                samples[m, e].append(b["elapsed"] * 1e9 / run["frequency"] / run["count"])
                allocated[e].add(b["allocated"] / run["count"])
        for case, times in samples.items():
            results["-".join(case)][k].append(median(times))
    require(all(len(v) == 1 for v in images.values()) and images["full"] != images["take10"],
            "Different generated code or missing prefix")
    require(allocated == {"cil": {464}, "interpreter": {504}}, "Changed allocation per reduction")
    for (i, k), sample in zip(jq_order(), doc["processes"], strict=True):
        require((sample["trial"], sample["name"], sample["arm"], sample["output"]) ==
                (i, k, "jq", str(controls[k]["result"])) and sample["cpu_ns"] == sample["user_ns"] + sample["system_ns"]
                and all(type(sample[f]) == int and sample[f] >= 0 for f in ("wall_ns", "cpu_ns", "user_ns", "system_ns"))
                and min(sample["wall_ns"], sample["cpu_ns"]) > 0, "Wrong jq sample")
        if i >= 0:
            for field in process:
                process[field][k].append(sample[field])
    return dict(emptyNs={k: summarize(v) for k, v in results.items()},
                jqNs={k: summarize(v) for k, v in process.items()},
                images={m: next(iter(v)) for m, v in images.items()},
                bytes={e: next(iter(v)) for e, v in allocated.items()})


def summarize(arms):
    values = {k: median(v) for k, v in arms.items()}
    ratios = [values["preview-" + suffix] / values["baseline-" + suffix] for suffix in ("a", "b")]
    return dict(medians=values, ratios=ratios)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--evidence", type=Path, default=HERE / "release-evidence")
    cli.add_argument("--capture", type=Path, help="Directory containing the original r-baseline-a etc. working copies")
    cli.add_argument("--scratch", type=Path)
    cli.add_argument("--file", type=Path)
    args = cli.parse_args()
    if args.capture:
        if not args.scratch or not args.file or args.file.exists():
            cli.error("A capture needs a new --scratch directory and a new --file")
        result = acquire(args.evidence, {k: args.capture / ("r-" + k) for k in ORDER}, args.scratch, args.file)
    else:
        path = args.file or args.evidence / "repeat.json.gz"
        result = check(parse(gzip.decompress(path.read_bytes())), load(args.evidence)[0])
    print(json.dumps(result, indent=2))
