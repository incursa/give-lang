"""Prepare the production callers without entering the measurement path."""
import argparse
from pathlib import Path
import json
import os
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "ServiceJoinCases"))
import preflight as cold
from preflight import BUILDS, digest, encode, guard, require, write

ORDER = "e6c6578c107696d4b0369d4b09182168804da96069710156c0122929a41d03f0"
PROOF = "b74f3b3388c1df5314eded6a772ce814e652436a1f9f6a5d6942454a454d8f9d"
VERIFY = "e790b8bbb56e54dc7385376144fa5b2a389ce6c5c93daf1eabad60d464bbdada"


def inputs(a):
    manifest = cold.original(a.archive)
    require(digest(a.previous / "preflight.json") ==
            "061ae947c02cb60f7a8feea3ffe615b832cd1218a1bd8078e9dcdb39daaad7e1", "cold admission")
    require(digest(a.previous / "schedule.json") == ORDER, "previous schedule")
    require(digest(a.proof) == PROOF and digest(a.verify / "SHA256SUMS") == VERIFY, "proof pins")
    proofs = {}
    for line in (a.verify / "SHA256SUMS").read_text().splitlines():
        pin, path = line.split("  ")
        require(digest(a.verify / path) == pin, path)
        proofs[path] = pin
    for name, n in [("results.txt", 184), ("more.txt", 1728)]:
        data = (a.verify / "out/tree" / name).read_bytes()
        require(len(data.splitlines()) == n and data == (a.verify / "out/candidate" / name).read_bytes(), name)
    for build, root, name in zip(BUILDS, (a.stage, a.trial), ("tree", "candidate"), strict=True):
        cold.admission(build, root)
        for dll in ("MatchedFlows.dll", "Monad.Runtime.dll"):
            require(digest(root / "flows" / dll) == proofs[f"out/{name}/flows/{dll}"], dll)
    feed = {p.name: digest(p) for p in a.feed.glob("*.nupkg")}
    require(feed == json.loads((HERE.parent / "ScoreCapture/packages.json").read_bytes()), "feed")
    guard()
    a.out.mkdir()
    cold.inputs(a.out, manifest)
    require(digest(a.out / "schedule.json") == ORDER, "schedule")
    source = HERE.parent / "ServiceLatency/Program.cs"
    require(digest(source) == "14bfadc3129d99d759f54c03514487b0edff7dc87a17829751679c49a60bdabe",
            "batch source")
    text = source.read_text()
    shared = text[text.index("record struct Work"):text.index("    private delegate Task<int> Triple")]
    counters = text[text.index("    // Darwin arm64"):]
    end = "Console.WriteLine(string.Join(',', empty));"
    require(counters.count(end) == 1, "diagnostic anchor")
    counters = counters.replace(end, end + "\n        PendingDiagnostic(expected);")
    write(a.out / "Counters.cs", ("using System.Diagnostics;\nusing System.Runtime.InteropServices;\n"
                                  + shared + counters).encode())
    write(a.out / "proofs.json", encode(dict(feed=feed, stage=PROOF, verify=VERIFY, entries=proofs,
          cold=digest(a.previous / "preflight.json"), archive=digest(a.archive), host=manifest["pins"]["host"],
          controls=manifest["pins"]["shared"]["controls"])))
    return manifest


def deploy(a, build, rt, rules):
    dest = a.out / build / rt
    guard()
    subprocess.run(["dotnet", "publish", HERE / "JoinRun.csproj", "-c", "Release", "-m:2",
                    "-nr:false", "-v:q", "--source", a.feed, "-p:NuGetAudit=false",
                    "-p:EnableSourceControlManagerQueries=false", "-p:UseSharedCompilation=false",
                    "--artifacts-path", a.out / ("build-" + rt + "-" + build), "-o", dest,
                    f"-p:Controls={a.out}", f"-p:Rules={rules / 'flows'}", "-r", "osx-arm64",
                    "--self-contained", "true", "-p:RuntimeFrameworkVersion=10.0.16",
                    "-p:PublishAot=" + ("true" if rt == "aot" else "false")], check=True,
                   env=dict(os.environ, DOTNET_PROCESSOR_COUNT="2"))
    print("BUILT", build, rt, digest(dest / "JoinRun"), flush=True)


def main():
    ap = argparse.ArgumentParser()
    for key in ("archive", "previous", "proof", "verify", "feed", "stage", "trial", "out"):
        ap.add_argument("--" + key, type=lambda s: Path(s).resolve(), required=True)
    a = ap.parse_args()
    guard()
    manifest = inputs(a)
    deploy(a, "stage27", "jit", a.stage)
    guard()
    shutil.copytree(a.out / "stage27/jit", a.out / "join03/jit")
    guard()
    shutil.copyfile(a.trial / "flows/Monad.Runtime.dll", a.out / "join03/jit/Monad.Runtime.dll")
    old = manifest["pins"]["ordinary"]["final"]["drivers"]["balance"]["files"]["jit"]
    for name, pin in old.items():
        if name.startswith("Balance"):
            continue
        require(digest(a.out / "stage27/jit" / name) == pin, name)
    for build, root in zip(BUILDS, (a.stage, a.trial), strict=True):
        deploy(a, build, "aot", root)


if __name__ == "__main__":
    main()
