"""Verify and compare the two ordered Period measurements after checked lowering."""
import argparse
import gzip
import json
from pathlib import Path
import platform
import subprocess
import tarfile

import audit
import metrics
import report
from capture import revision
from Domain import measure
from evidence import HERE, ORDER, clock, digest, fields, parse, require

REVISIONS = {
    "baseline": "82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d",
    "preview": "a31816c69d1979dd9f97f5bef69b7f4a972c8f0a",
    "combined": "b43f9c77455ed04cdb80e77116e45f7b960ef5ac"
}
DRIVERS = ("Domain/measure.py", "Domain/measure.cjs", "resources.py", "Domain/Measure/Program.cs",
           "Domain/Measure/Measure.csproj", "Domain/Handwritten/Numeric.cs",
           "Domain/Handwritten/Handwritten.csproj", "Domain/reference.c")


def sources():
    return {name: digest((HERE / name).read_bytes()) for name in (*DRIVERS, "period_pair.sh")}


def collect(work):
    files = {}
    for name, expected in REVISIONS.items():
        path = work / (name + ".tar")
        require(revision(path) == expected, "Wrong source revision")
        with tarfile.open(path) as archive:
            for member in archive:
                if member.isfile():
                    f = work / name / member.name
                    require(f.read_bytes() == archive.extractfile(member).read(), "Source changed during build")
        for item in DRIVERS:
            require((work / name / "Benchmarks/Preview" / item).read_bytes() == (HERE / item).read_bytes(),
                    "Changed measurement driver")
        files[name] = digest(path.read_bytes())
    samples = {arm: parse((work / (arm + ".json")).read_bytes()) for arm in ORDER}
    for name in ("baseline", "preview"):
        binary = work / (name + "-bin")
        build = samples[name + "-a"]["build"]
        require(measure.identities(binary) == build["deployment"], "Changed deployment")
        for folder, flag in ((binary / "kernel", "api"), (binary / "handwritten", "control")):
            for file, key in ((measure.DLL, "assemblySha256"), (measure.WASM, "wasmSha256")):
                expected = build["api"][key] if flag == "api" else build["controlDll" if file == measure.DLL else "controlWasm"]
                require(measure.digest(folder / file) == expected, "Changed emitted file")
        require(measure.digest(binary / "period.json") == build["api"]["planSha256"]
                and measure.digest(binary / "time.json") == build["module"], "Changed plan or library")
    host = dict(system=platform.system(), macos=platform.mac_ver()[0], arch=platform.machine(),
                cpu=subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"]).decode().strip())
    return dict(schema="give.preview.period-pair.v1", revisions=REVISIONS, sources=sources(), archives=files,
                host=host, runs=samples, lowering=parse((work / "lowering.json").read_bytes()),
                combined={name: measure.digest(work / "combined-kernel" / name)
                          for name in (measure.DLL, measure.WASM, "api.json")})


def check(doc):
    require(doc["schema"] == "give.preview.period-pair.v1" and doc["sources"] == sources()
            and doc["revisions"] == REVISIONS and doc["archives"].keys() == REVISIONS.keys()
            and all(len(bytes.fromhex(v)) == 32 for v in doc["archives"].values())
            and all(doc["host"][k] for k in ("system", "arch", "cpu")), "Wrong Period capture")
    runs = doc["runs"]
    require(tuple(runs) == ORDER, "Wrong measurements or order")
    reference = parse(gzip.decompress((HERE / "release-evidence/preview-a/domain.json.gz").read_bytes()))["build"]
    tables = {}
    last = None
    for name, run in runs.items():
        start, end = clock(run["started"]), clock(run["finished"])
        require(run["smoke"] is False and (not last or last <= start) and start < end, "Invalid phase")
        last = end
        audit.domain(run)
        table = metrics.Table()
        metrics.domain(table, run)
        tables[name] = table.rows
        build = run["build"]
        keys = ("runtime", "sdk", "node", "clang", "linker", "module", "controlWasm", "slots")
        require(fields(build, *keys) == fields(reference, *keys), "Changed Period work")
        kind = name.split("-")[0]
        require(build == runs[kind + "-a"]["build"] and
                run["installedBytes"] == runs[kind + "-a"]["installedBytes"], "Changed deployment within a pair")
        previous = reference["api"]
        if kind == "baseline":
            require(build["api"] == previous, "Changed original Period artifacts")
        else:
            keys = [k for k in previous if k not in ("assemblySha256", "wasmSha256")]
            require(fields(build["api"], *keys) == fields(previous, *keys)
                    and build["controlDll"] == runs["baseline-a"]["build"]["controlDll"],
                    "Mismatched ABI, plan or C# control")
    lowering, combined = doc["lowering"], doc["combined"]
    api = runs["preview-a"]["build"]["api"]
    require(lowering["api"] == api and lowering["strategy"] == "checked-numeric"
            and lowering["targets"] == ["cil", "wasm"] and combined[measure.DLL] == api["assemblySha256"]
            and combined[measure.WASM] == api["wasmSha256"]
            and combined["api.json"] == digest(json.dumps(api, separators=(",", ":")).encode()),
            "Different targets from the combined compiler")
    require(all(t.keys() == tables["baseline-a"].keys() for t in tables.values()), "Incomplete comparison")
    rows = report.compare_rows(tables)
    return dict(revisions=REVISIONS, host=doc["host"], rows=rows, families=report.targets(rows),
                targets=report.results(rows), lowering=lowering,
                builds={k: runs[k + "-a"]["build"] for k in ("baseline", "preview")})


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--collect", type=Path, help="Use the original deployment directory, after all four runs")
    cli.add_argument("--file", type=Path)
    args = cli.parse_args()
    if args.collect:
        if not args.file:
            cli.error("Choose a new --file to save the observations")
        data = collect(args.collect)
        result = check(data)
        with args.file.open("xb") as f:
            f.write(gzip.compress(json.dumps(data, allow_nan=False, separators=(",", ":")).encode(), mtime=0))
    else:
        path = args.file or HERE / "release-evidence/period.json.gz"
        result = check(parse(gzip.decompress(path.read_bytes())))
    print(json.dumps(result, allow_nan=False, indent=2))
