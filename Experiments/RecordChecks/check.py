# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Test Give and source-free pipelines against a separate arithmetic oracle."""
import importlib.util
import json
from pathlib import Path
import random
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("map_wire", root / "Experiments/MapChecks/check.py")
wire = importlib.util.module_from_spec(spec)
spec.loader.exec_module(wire)


def run(*cmd, reject=False, data=None):
    p = subprocess.run(cmd, cwd=root, capture_output=True, input=data, timeout=90)
    if p.returncode != int(reject) or (reject and (p.stdout or not p.stderr)):
        raise RuntimeError(f"{cmd} exited {p.returncode}: {p.stderr[:600]!r} {p.stdout[:200]!r}")
    return p.stdout


def operation(name, failure):
    return dict(name=name, input="bytes", output="int", effect="pure", ownership="borrowed-call",
                failure=failure, cancellation="between-calls")


def standalone():
    # No Give source or compiler output. Check both accepted and out-of-range bins.
    return dict(schema="monad.pipeline.v1", reduction="histogram", bins=3, filter=None,
                range=dict(schema="monad.ranges.v1", order="input", reset="Lines.NextBlock",
                           cut="Lines.NextLine", minimum=1),
                reset=operation("Lines.NextBlock", "total"), cut=operation("Lines.NextLine", "total"),
                decode=operation("Numbers.Int32", "abort"),
                map=wire.document("int", "int", [
                    wire.step(1, "argument", "Parameter", "int", literal=0),
                    wire.step(2, "constant", "Const", "int", literal=1),
                    wire.step(3, "apply", "Add", "int", [1, 2])]))


def check(work):
    for name in ("PipelineChecks", "RecordRunner"):
        run("dotnet", "build", f"Experiments/{name}", "-c", "Release", "-m:2", "-v:q")
    def dll(name, assembly=None):
        return root / f"Experiments/{name}/bin/Release/net10.0/{assembly or name}.dll"
    tool = dll("Library", "Monad.Library")
    runner = dll("RecordRunner")
    if any((runner.parent / f"Monad.{name}.dll").exists() for name in ("Library", "Compiler", "Simulation")):
        raise RuntimeError("Compiler or simulator dependency shipped with runner")
    log = work / "log.json"
    total = work / "total.json"
    independent = work / "independent.json"
    independent.write_text(json.dumps(standalone()))
    example = Path("Benchmarks/LogScan")
    log.write_bytes(run("dotnet", tool, "project-plan", example / "LogScan.gv.json"))
    total.write_bytes(run("dotnet", tool, "project-plan", "examples/records/Total.gv.json"))
    if log.read_bytes() != run("dotnet", tool, "pipeline-plan", example / "Status.msproj.json",
                               example / "records.json"):
        raise RuntimeError("LogScan changed its plan")
    if log.read_bytes() != run("dotnet", tool, "project-plan", example / "LogScan.gv"):
        raise RuntimeError("Direct source invocation changed the graph")
    # Legacy manifests still select the profile and must name the supplied file.
    old = work / "Legacy.give"
    old.write_bytes((root / example / "LogScan.gv").read_bytes())
    meta = work / "Legacy.give.json"
    project = dict(schema="give.project.v1", profile="records", source=old.name)
    meta.write_text(json.dumps(project))
    if log.read_bytes() != run("dotnet", tool, "project-plan", meta):
        raise RuntimeError("Legacy source changed the graph")
    meta.write_text(json.dumps(project | {"source": "Other.gv"}))
    run("dotnet", tool, "project-plan", old, reject=True)
    # Older library manifests may adopt .gv one file at a time.
    manifest = json.loads((root / example / "Status.msproj.json").read_text())
    (work / "Status.gv").write_bytes((root / example / "Status.msf").read_bytes())
    renamed = work / "Status.msproj.json"
    renamed.write_text(json.dumps(manifest | {"sources": ["Status.gv"]}))
    if log.read_bytes() != run("dotnet", tool, "pipeline-plan", renamed, example / "records.json"):
        raise RuntimeError("Source extension changed the graph")
    source = work / "input"
    node = ["node", "Experiments/PipelineJS/run.cjs"]

    def compare(plan, data, expected):
        source.write_bytes(data)
        results = [run(*node, plan, source), run(*node, "--wasm", plan, source),
                   run("dotnet", runner, plan, source, "1"),
                   run("dotnet", runner, plan, "-", "4", data=data)]
        if any(json.loads(r) != list(map(str, expected)) for r in results):
            raise RuntimeError(f"{plan}: expected {expected}, received {results}")
        # Includes the interpreter and CIL over a single snapshot and 257-byte waves.
        out = run("dotnet", dll("PipelineChecks"), "--lines", plan, source)
        if json.loads(out) != expected:
            raise RuntimeError(f"{plan}: CIL or interpreter mismatch")

    compare(log, b"", [0, 0, 0])
    compare(log, b"100\r\n399 \xff\n400\n499\n500\n599\r", [2, 2, 2])
    compare(log, b"200 sample\n404 x\n503\n" * 55000, [55000] * 3)
    compare(independent, b"-1\n0\r\n1\n1", [1, 1, 2])
    rng = random.Random(2600)
    numbers = [-2147483648, 0, 1073741824, 2147483647] + [rng.randrange(-2**31, 2**31) for _ in range(2048)]
    compare(total, b"1\n1073741823\n", [2147483648])
    source.write_bytes(b"1073741824\n")
    for command in (node, node + ["--wasm"], ["dotnet", runner]):
        run(*command, total, source, reject=True)
    # The same source retains wrapping semantics under a v1 project.
    old.write_bytes((root / "examples/records/Total.gv").read_bytes())
    meta.write_text(json.dumps(project))
    total.write_bytes(run("dotnet", tool, "project-plan", meta))
    expected = sum((2*n + 2**31) % 2**32 - 2**31 for n in numbers if n > 0)
    compare(total, "\r\n".join(map(str, numbers)).encode(), [expected])
    compare(total, b"1073741824\n" * 100001, [-2147483648 * 100001])

    # Re-run the jq divergence with explicit arithmetic. Rejection of the
    # overflowing value must happen before the later predicate can hide it.
    project = work / "Arithmetic.gv"
    project.with_suffix(".gv.json").write_text(json.dumps(
        dict(schema="give.project.v1", profile="records", source=project.name)))
    program = (root / "Benchmarks/Jq/Case.gv").read_text()
    checked = work / "arithmetic.json"
    project.write_text(program.replace("Map(kept", "CheckedMap(kept")
                       .replace("Filter(shifted", "CheckedFilter(shifted"))
    checked.write_bytes(run("dotnet", tool, "project-plan", project))
    doc = json.loads(checked.read_bytes())
    if doc["schema"] != "monad.pipeline.v3" or [s["arithmetic"] for s in doc["stages"]] != [
            "wrap-i32", "checked-i32", "checked-i32", "wrap-i32"]:
        raise RuntimeError("Wrong arithmetic mode")
    compare(checked, b"-1\n0\n1\n2\n500000", [-21])
    source.write_bytes(b"1073741824\n")
    for command in (node, node + ["--wasm"], ["dotnet", runner]):
        run(*command, checked, source, reject=True)
    checked.write_text(json.dumps(doc | {"take": 1}))
    compare(checked, b"1\n1073741824\n", [-7])

    # The stream limit counts survivors, including across blocks and filtered gaps.
    chain = work / "chain.json"
    query = root / "Benchmarks/Jq/Case.gv"
    chain.write_bytes(run("dotnet", tool, "project-plan", query))
    compare(chain, b"1073741824\n", [2147483635])
    compare(chain, b"-1\n0\n1\n2\n500000", [-21])
    doc = json.loads(chain.read_bytes())
    if [s["kind"] for s in doc["stages"]] != ["filter", "map", "filter", "map"]:
        raise RuntimeError("Unexpected stage composition")
    chain.write_text(json.dumps(doc | {"take": 2}))
    compare(chain, b"0\n" + b"-1\n" * 6000 + b"1\ninvalid", [-20])
    chain.write_text(json.dumps(doc | {"take": 0}))
    compare(chain, b"not a number", [0])

    # Construct a repeated map graph with no source compiler, then vary the limit.
    histogram = standalone()
    stage = dict(kind="map", body=histogram.pop("map"))
    del histogram["filter"]
    histogram.update(schema="monad.pipeline.v2", stages=[stage, stage], take=3)
    chain.write_text(json.dumps(histogram))
    compare(chain, b"-2\n-1\n0\n9", [1, 1, 1])
    for plan, bad in [(total, b"1\n-0"), (total, b"2147483648"), (log, b"200\n099"), (independent, b"2")]:
        source.write_bytes(bad)
        run("dotnet", runner, plan, source, reject=True)
        run(*node, plan, source, reject=True)
    source.write_bytes(b"200 " + b"x" * ((1 << 20) - 5) + b"\n404\nbad")
    for command in (node, ["dotnet", runner]):
        rejected = subprocess.run([*command, log, source], cwd=root, capture_output=True, timeout=30)
        if rejected.returncode != 1 or rejected.stdout or b"At byte 1048580:" not in rejected.stderr:
            raise RuntimeError(f"Wrong absolute decoder offset: {rejected.stderr!r}")
    mutated = standalone()
    mutated["reset"]["name"] = mutated["range"]["reset"] = "Lines.Unknown"
    independent.write_text(json.dumps(mutated))
    for command in (node, ["dotnet", runner]):
        run(*command, independent, source, reject=True)
    # A second use of the same framing contract. The short suffix is dormant.
    packets = work / "packets.json"
    packets.write_bytes(run("dotnet", tool, "project-plan", "examples/segments/Telemetry.gv"))
    source.write_bytes(bytes([0, 1, 2, 3, 5, 5, 5, 5, 0, 0, 0, 0, 255, 0, 0, 0, 1]))
    for command in (node, node + ["--wasm"], ["dotnet", runner]):
        if json.loads(run(*command, packets, source)) != [["1", "20"], ["3", "255"]]:
            raise RuntimeError(f"{command} lost a segment ordinal")
    # Only streaming publication may expose a completed prefix after failure.
    packets.write_bytes(run("dotnet", tool, "project-plan", "examples/segments/Packets.gv"))
    sample = bytes([3,0,0,0,9,4,5, 4,0,0,0,8,2,5,0, 255])
    source.write_bytes(sample)
    for command in (node, node + ["--wasm"], ["dotnet", runner]):
        if json.loads(run(*command, packets, source)) != [["0", "9"], ["1", "7"]]:
            raise RuntimeError(f"{command} changed packet demand")
    run("dotnet", runner, packets, "-", data=sample[:8], reject=True)
    for data, code, rows in [(sample, 0, [["0","9"], ["1","7"]]), (sample[:8], 1, [["0","9"]])]:
        p = subprocess.run(["dotnet", runner, "--stream", packets, "-"], input=data, capture_output=True, timeout=30)
        if p.returncode != code or [json.loads(line) for line in p.stdout.splitlines()] != rows or bool(p.stderr) != bool(code):
            raise RuntimeError(f"Incorrect prefix publication {p}")
    print("PASS 16 cross-engine cases, 8 negative controls, prefix publication, source-free plan and legacy plan identity")
    subprocess.run([sys.executable, "-B", "Experiments/RecordChecks/segments.py", tool, runner],
                   cwd=root, check=True, timeout=120)
    subprocess.run([sys.executable, "-B", "Experiments/RecordChecks/collection_cases.py", tool, runner],
                   cwd=root, check=True, timeout=120)
    subprocess.run([sys.executable, "-B", "Experiments/RecordChecks/adversary.py", tool],
                   cwd=root, check=True, timeout=90)


if __name__ == "__main__":
    (root / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=root / "tmp", prefix="Give records ") as folder:
        check(Path(folder))
