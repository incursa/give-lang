#!/usr/bin/env python3
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the evaluated model/compiler/runtime dependencies and a deployed C# host."""

import json
from pathlib import Path
import subprocess
import tempfile


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
MODEL = HERE / "Monad.Computation.csproj"
RUNNER = HERE.parent / "PlanRunner/PlanRunner.csproj"
COMPILER = ROOT / "Compiler/Monad.Compiler.csproj"
RUNTIME = HERE.parent / "Runtime/Monad.Runtime.csproj"
SHARED_SOURCES = {
    COMPILER: {ROOT / name for name in ("Contracts.cs", "Frontend.cs", "Format.cs")},
    RUNTIME: {HERE.parent / "RecordRunner/UnixOutput.cs"},
}


def dotnet(*args, cwd=ROOT):
    result = subprocess.run(["dotnet", *args], cwd=cwd, capture_output=True,
                            text=True, timeout=120)
    if result.returncode:
        raise RuntimeError(f"dotnet {args} failed\n{result.stdout}\n{result.stderr}")
    return result.stdout


def require(condition, message):
    if not condition:
        raise ValueError(message)


def project(path, dependencies, output="Library"):
    # Inspect evaluated items, including imported props and linked source files.
    report = json.loads(dotnet(
        "msbuild", path, "-nologo", "-p:Configuration=Release",
        "-getProperty:OutputType,TargetFramework",
        "-getItem:ProjectReference,Reference,FrameworkReference,PackageReference,Compile"))
    props, items = report["Properties"], report["Items"]
    require(props["OutputType"] == output and props["TargetFramework"] == "net10.0",
            f"{path.name} must be a .NET 10 {output}")
    actual = {Path(p["FullPath"]).resolve() for p in items["ProjectReference"]}
    require(actual == dependencies, f"{path.name} project dependencies {actual}, expected {dependencies}")
    for kind in ("Reference", "PackageReference"):
        require(not items[kind], f"{path.name} has unexpected {kind} items")
    frameworks = {p["Identity"] for p in items["FrameworkReference"]}
    require(frameworks == {"Microsoft.NETCore.App"}, f"{path.name} frameworks {frameworks}")
    sources = {Path(item["FullPath"]).resolve() for item in items["Compile"]}
    external = {source for source in sources if path.parent not in source.parents}
    expected = SHARED_SOURCES.get(path, set())
    require(external == expected, f"{path.name} external sources {external}, expected {expected}")


def deployment(work):
    # Exercise the actual MSBuild integration without reusing an existing compiler.
    feed, host = work / "feed", work / "published"
    feed.mkdir()
    dotnet("publish", HERE.parent / "Preview/Stock/Stock.csproj", "-c", "Release",
           "-m:1", "--artifacts-path", work / "build", "-p:UseAppHost=false",
           f"-p:RestoreSources={feed}", "--no-self-contained", "-o", host)
    expected = {"Stock", "StockRules", "Monad.Runtime"}
    dlls = {p.relative_to(host).as_posix() for p in host.rglob("*.dll")}
    require(dlls == {f"{name}.dll" for name in expected}, f"Unexpected published DLL set {dlls}")
    deps = json.loads((host / "Stock.deps.json").read_text(encoding="utf-8"))
    libraries = {name.split("/")[0] for name in deps["libraries"]}
    require(libraries == expected, f"Unexpected runtime dependency set {libraries}")
    stream = work / "published stream"
    dotnet("publish", ROOT / "Benchmarks/StreamPilot/StreamPilot.csproj", "-c", "Release",
           "-m:1", "--artifacts-path", work / "stream-build", "-p:UseAppHost=false",
           f"-p:RestoreSources={feed}", "--no-self-contained", "-o", stream)
    actual = {p.relative_to(stream).as_posix() for p in stream.rglob("*.dll")}
    require(actual == {"StreamPilot.dll", "LatencyRules.dll", "Monad.Runtime.dll"},
            f"Unexpected stream dependency set {actual}")
    require((host / "Monad.Runtime.dll").read_bytes() == (stream / "Monad.Runtime.dll").read_bytes(),
            "Runtime assembly differs across --artifacts-path directories")
    moved_stream = stream.rename(work / "relocated stream")
    require("PASS byte parity for 4097 packets" in dotnet("StreamPilot.dll", "--test", cwd=moved_stream),
            "Relocated stream pilot failed")
    # Move the host away from the project and exercise real deferred and serial calls.
    moved = host.rename(work / "relocated host")
    reports = [json.loads(line) for line in dotnet("Stock.dll", "--json", cwd=moved).splitlines()]
    require([r["available"] for r in reports] == [8, 13, 8], "Unexpected stock results")


if __name__ == "__main__":
    project(MODEL, set())
    project(COMPILER, {MODEL, HERE.parent / "MapExecution/Monad.MapExecution.csproj"})
    project(RUNNER, {MODEL}, "Exe")
    project(HERE.parent / "MapExecution/Monad.MapExecution.csproj", {MODEL, RUNTIME})
    project(RUNTIME, set())
    project(HERE.parent / "StreamExecution/Monad.StreamExecution.csproj", {MODEL, RUNTIME})
    print("PASS independent model and runtime, compiler can use the checked executor, independent interpreter uses only the model, map and stream bindings use only the model and runtime")
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch) as directory:
        deployment(Path(directory))
    print("PASS relocated Stock and stream hosts, generated rules and runtime only")
