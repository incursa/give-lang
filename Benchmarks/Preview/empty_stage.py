"""Retest the full empty stage with paired processes and long timed batches."""
import argparse
from datetime import datetime, timezone
import gzip
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess

from evidence import ORDER, digest, parse, require

HERE = Path(__file__).resolve().parent
PROGRAM = HERE / "EmptyStage.cs"
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <OutputType>Exe</OutputType>
  <ImplicitUsings>enable</ImplicitUsings>
  <Nullable>enable</Nullable>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  <NuGetAudit>false</NuGetAudit>
</PropertyGroup>
<ItemGroup>
  <Reference Include="input/*.dll" />
</ItemGroup>
</Project>"""


def now():
    return datetime.now(timezone.utc).isoformat()


def original(folder, name):
    return parse(gzip.decompress((folder / name / "stage1.json.gz").read_bytes()))


def prepare(evidence, source, folder, name):
    pins = original(evidence, name)
    work = source / "extras/sources/tmp"
    binary = work / "probe-build/bin/StageProbe/release"
    inputs = folder / "input"
    inputs.mkdir(parents=True)
    for file, pin in pins["binaries"].items():
        require(digest((binary / file).read_bytes()) == pin, "Different input assembly")
        if file != "StageProbe.dll":
            shutil.copyfile(binary / file, inputs / file)
    plans = list(work.glob("jq-*/full.json"))
    require(len(plans) == 1 and digest(plans[0].read_bytes()) == pins["cases"][0]["planSha256"], "Changed plan")
    shutil.copyfile(PROGRAM, folder / PROGRAM.name)
    (folder / "Empty.csproj").write_text(PROJECT)
    subprocess.run(["dotnet", "build", "-c", "Release", "-m:1", "-v:q", "-nr:false"], cwd=folder, check=True)
    return ["dotnet", folder / "bin/Release/net10.0/Empty.dll", plans[0]]


def order():
    for i in range(9):
        for arm in (ORDER if i % 2 == 0 else reversed(ORDER)):
            yield i, arm


def check(doc, evidence):
    require(doc["schema"] == "give.preview.empty.v1" and doc["source"] == digest(PROGRAM.read_bytes()),
            "Unrecognized empty-stage check")
    controls = {name: original(evidence, name) for name in ORDER}
    times = {name: [] for name in ORDER}
    images, allocations = set(), set()
    for (index, name), item in zip(order(), doc["launches"], strict=True):
        run = controls[name]
        require((index, name) == (item["trial"], item["arm"]) and item["runtime"] == run["runtime"]
                and item["count"] == 65536 and item["frequency"] == run["frequency"]
                and item["plan"] == run["cases"][0]["planSha256"], "Changed stage caller")
        images.add(item["image"])
        values = []
        for i, block in zip(range(-4, 9), item["batches"], strict=True):
            require(block["index"] == i and block["elapsed"] > 0 and block["allocated"] > 0, "Missing batch")
            if i >= 0:
                values.append(block["elapsed"] * 1e9 / item["frequency"] / item["count"])
                allocations.add(block["allocated"] / item["count"])
        times[name].append(median(values))
    require(len(images) == 1 and len(allocations) == 1, "Different emitted image or per-call allocation")
    return {k: round(median(v), 3) for k, v in times.items()} | dict(bytes=allocations.pop(), image=images.pop())


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("evidence", type=Path)
    cli.add_argument("scratch", type=Path)
    for arm in ORDER:
        cli.add_argument("--" + arm, type=Path, required=True)
    args = cli.parse_args()
    args.scratch.mkdir(parents=True)
    commands = {k: prepare(args.evidence, getattr(args, k.replace("-", "_")), args.scratch / k, k) for k in ORDER}
    capture = dict(schema="give.preview.empty.v1", source=digest(PROGRAM.read_bytes()), started=now(), launches=[])
    for i, k in order():
        raw = subprocess.check_output(commands[k], timeout=60, env=os.environ | {"DOTNET_PROCESSOR_COUNT": "1"})
        capture["launches"].append(dict(arm=k, trial=i, **parse(raw)))
    capture["finished"] = now()
    path = args.evidence / "empty-stage.json.gz"
    with path.open("xb") as out:
        out.write(gzip.compress(json.dumps(capture, allow_nan=False).encode(), mtime=0))
    print(check(capture, args.evidence))
