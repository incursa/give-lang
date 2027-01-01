# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent source-free producer and deployment probe."""
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile

root = Path(__file__).resolve().parents[2]
out = root / "tmp" / "pipeline-checks"
out.mkdir(parents=True, exist_ok=True)
spec = importlib.util.spec_from_file_location("map_wire", root / "Experiments/MapChecks/check.py")
wire = importlib.util.module_from_spec(spec)
spec.loader.exec_module(wire)


def op(name, failure):
    return dict(name=name, input="bytes", output="int", effect="pure", ownership="borrowed-call",
                failure=failure, cancellation="between-calls")


def binary(name, rhs):
    return wire.document("int", "int", [
        wire.step(1, "argument", "Parameter", "int", literal=0),
        wire.step(2, "constant", "Const", "int", literal=rhs),
        wire.step(3, "apply", name, "int", [1, 2])])


plan = {"schema": "monad.pipeline.v1",
        "range": {"schema": "monad.ranges.v1", "order": "input", "reset": "Bytes.Block",
                  "cut": "Bytes.One", "minimum": 1},
        "reset": op("Bytes.Block", "total"), "cut": op("Bytes.One", "total"),
        "decode": op("Bytes.Value", "abort"), "filter": binary("Less", 128),
        "map": binary("Add", 2147483647), "reduction": "sum", "bins": 1}
document = out / "sum.json"
document.write_text(json.dumps(plan, indent=2))
subprocess.run(["dotnet", "build", "Experiments/PipelineChecks", "-c", "Release", "-m:2",
                "--artifacts-path", out / "build", "-v:q"], cwd=root, check=True, timeout=120)
host = ["dotnet", out / "build/bin/PipelineChecks/release/PipelineChecks.dll"]
subprocess.run([*host, document], check=True, timeout=90)

with (out / "numeric.jsonl").open("wb") as output:
    subprocess.run([*host, "--numeric"], stdout=output, cwd=root, check=True, timeout=90)
subprocess.run(["node", "Experiments/PipelineChecks/numeric.cjs", out / "numeric.jsonl"], cwd=root, check=True, timeout=60)

here = Path(__file__).resolve().parent
compiler = ["dotnet", out / "build/bin/Library/release/Monad.Library.dll"]


# A separate Roslyn build catches metadata/signature errors that reflection
# alone can miss. Applications reference only the generated DLLs.
def typed_client(work, project, plan_path, schema, expected, *, reader=None, source=None):
    kernel = work / project
    writer = schema.startswith("give.writer-cil.")
    command, dll = ("build-writer", "GiveWriter.dll") if writer else ("build-record", "GiveRecords.dll")
    subprocess.run([*compiler, command, plan_path, kernel], check=True, timeout=30)
    api = json.loads((kernel / "api.json").read_bytes())
    steps = json.loads(plan_path.read_bytes())["body"]["exports"][0]["plan"]["steps"]
    if ({p.name for p in kernel.iterdir()} != {dll, "api.json"} or
            api["schema"] != schema or
            api["input"] != steps[0]["activity"]["type"] or
            api["planSha256"] != hashlib.sha256(plan_path.read_bytes()).hexdigest() or
            api["assemblySha256"] != hashlib.sha256((kernel / dll).read_bytes()).hexdigest()):
        raise RuntimeError(f"Unexpected {project} deployment")
    if writer:
        maximum = 256 if schema == "give.writer-cil.v1" else 1048576
        if (api["maxBytes"], api["insufficientCapacity"], api["output"]) != (maximum, 6, "bytes"):
            raise RuntimeError("Unexpected writer contract")
        if schema == "give.writer-cil.v2" and (
                api["payloadField"], api["maxGeneratedBytes"], api["overlap"]) != ("payload", 256, 7):
            raise RuntimeError("Unexpected payload contract")
        refs = [f"-p:WriterDir={kernel}"]
        if reader is not None:
            refs.append(f"-p:ReaderDir={reader}")
    else:
        refs = [f"-p:KernelDir={kernel}"]
    subprocess.run(["dotnet", "build", source or root / "Experiments" / project, "-c", "Release",
                    *refs, "--artifacts-path", work / "build", "-m:1", "-nr:false", "-v:q"],
                   check=True, timeout=120)
    client = work / "build/bin" / project / "release" / f"{project}.dll"
    output = subprocess.check_output(["dotnet", client], text=True, timeout=30).splitlines()
    if output != expected:
        raise RuntimeError(f"Unexpected {project} result: {output}")
    print(f"PASS standalone typed {project}")
    return kernel


def compact_client(work):
    # Supply adjacent project manifests in scratch. The library sources
    # remain byte-identical to the BCL shipped in the checkout.
    binary = root / "Experiments/TypesBcl/Binary"
    writer = root / "Experiments/PayloadWriter"
    for path in [binary / "VarInt.gv", binary / "Frames.gv", binary / "CompactMessage.gv", writer / "Write.gv"]:
        (work / path.name).write_bytes(path.read_bytes())
        (work / (path.name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=path.name)))

    def save(file, *args):
        data = subprocess.check_output([*compiler, *args], cwd=work, timeout=30)
        (work / file).write_bytes(data)
        return hashlib.sha256(data).hexdigest()

    pin = save("binary.json", "pack", "Give.Binary", "VarInt.gv", "Frames.gv")
    library = ["--module", "binary.json", pin]
    client = save("sample.json", "pack", *library, "Samples", "CompactMessage.gv")
    save("compact.json", "link", *library, "sample.json", client, "Write.gv")
    typed_client(work, "Compact", work / "compact.json", "give.writer-cil.v2", [
        "AC02024869",
        "Wrote 65549 bytes for identifier 18446744073709551615.",
    ], source=writer / "Compact")


with tempfile.TemporaryDirectory(dir=out, prefix="Typed clients ") as scratch:
    work = Path(scratch)
    periods = root / "examples/periods"
    module, move = work / "time.json", work / "move.json"
    module.write_bytes(subprocess.check_output(
        [*compiler, "pack", "Incursa.Time", periods / "Instants.gv", periods / "Periods.gv"], timeout=30))
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    move.write_bytes(subprocess.check_output(
        [*compiler, "link", module, pin, periods / "Move.gv"], timeout=30))
    typed_client(work, "RecordConsumer", move, "give.record-cil.v1", ["Change(2, 5, 8, 11, 0)"])
    fares = work / "fares.json"
    fares.write_bytes(subprocess.check_output(
        [*compiler, "project-plan", root / "Experiments/FareConsumer/Fares.gv"], timeout=30))
    typed_client(work, "FareConsumer", fares, "give.record-cil.v1", [
        "2 segments, 17 miles, 204 cents",
        "1 segment, 7 miles, 21 cents",
    ])
    sensor = work / "sensor.json"
    sensor.write_bytes(subprocess.check_output(
        [*compiler, "project-plan", root / "Experiments/SensorConsumer/Sensor.gv"], timeout=30))
    reader = typed_client(work, "SensorConsumer", sensor, "give.record-cil.v2", [
        "Channel 5, value 65076, quality 240, consumed 4",
        "Channel 2, value 7, quality absent, consumed 3",
        "Truncated reading, status 3",
    ])
    encoder = work / "encoder.json"
    encoder.write_bytes(subprocess.check_output(
        [*compiler, "project-plan", root / "Experiments/SensorWriter/Encode.gv"], timeout=30))
    typed_client(work, "SensorWriter", encoder, "give.writer-cil.v1", [
        "8534FEF0020700",
        "Read back 65076 and 7",
        "Short buffer and invalid readings left storage unchanged. Retry succeeded.",
    ], reader=reader)
    telemetry = work / "telemetry.json"
    telemetry.write_bytes(subprocess.check_output(
        [*compiler, "project-plan", root / "Experiments/PayloadWriter/Telemetry.gv"], timeout=30))
    typed_client(work, "PayloadWriter", telemetry, "give.writer-cil.v2", [
        "05024869",
        "Wrote 65540 bytes including 65536 payload bytes.",
    ])
    compact_client(work)
    refused = work / "wrong"
    result = subprocess.run([*compiler, "build-writer", sensor, refused], capture_output=True, timeout=30)
    if result.returncode != 1 or b"GV3010" not in result.stderr or refused.exists():
        raise RuntimeError("Reader plan incorrectly accepted as a writer")

recipe = here / "recipe.json"
command = [*compiler, "pipeline-plan", here / "Bytes.msproj.json"]
compiled = out / "compiled.json"
compiled.write_bytes(subprocess.check_output([*command, recipe], timeout=30))
subprocess.run([*host, compiled], check=True, timeout=90)

with tempfile.TemporaryDirectory(dir=out) as scratch:
    bad = Path(scratch) / "bad.json"
    for field, value in (("filter", "Unknown"), ("map", "Missing"), ("bins", 0), ("extra", 1)):
        bad.write_text(json.dumps(json.loads(recipe.read_text()) | {field: value}))
        result = subprocess.run([*command, bad], capture_output=True, timeout=30)
        if result.returncode != 1 or result.stdout or b"MS5299" not in result.stderr:
            raise RuntimeError(f"Incorrect handling of {field}")
    destination = Path(scratch) / "publish"
    subprocess.run([*compiler, "compile-plan", "--target", "cil", compiled, destination], check=True, timeout=30)
    if {p.name for p in destination.iterdir()} != {"RecordPipeline.dll", "Monad.Runtime.dll", "api.json"}:
        raise RuntimeError("Unexpected pipeline deployment")
print("PASS source-free and bound recipes, four recipe rejections and compiler-free deployment")
