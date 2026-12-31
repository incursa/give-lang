#!/usr/bin/env python3
"""Build once per target and compare fresh invocations of a file-only .NET consumer."""
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import resource
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SHIPPING = ROOT / "Experiments/Interop/Shipping"
# Fixed unsigned pair results independently calculated by the Rust benchmark track.
PAIRS = {0: 1111111110, 1: 2963372350, 1000: 1877378168, 100000: 3642777247,
         1000000: 3879947503, 8000000: 2918781402}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def environment(work):
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "dotnet"), TMPDIR=str(work),
               NUGET_PACKAGES=str(work.parent / "native-aot-packages"), NUGET_HTTP_CACHE_PATH=str(work / "http"),
               NUGET_SCRATCH=str(work.parent / "native-aot-scratch"), NUGET_PLUGINS_CACHE_PATH=str(work / "plugins"),
               DOTNET_CLI_UI_LANGUAGE="en-US",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_PROCESSOR_COUNT="2",
               DOTNET_TieredCompilation="0", DOTNET_gcServer="0")
    return env


def build(work, env, args):
    def command(*cmd):
        print("Building", cmd[2] if cmd[1] in ("build", "publish") else cmd[3], file=sys.stderr)
        result = subprocess.run(cmd, env=env, cwd=ROOT, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True, timeout=600)
        with (work / "build.log").open("a") as log:
            log.write(result.stdout)
        if result.returncode:
            raise RuntimeError(result.stdout[-4000:])

    def sdk(*cmd):
        return subprocess.check_output(["dotnet", *cmd], env=env, cwd=ROOT, text=True).strip()

    rid = next(line.split()[-1] for line in sdk("--info").splitlines() if line.strip().startswith("RID:"))
    # A snapshot-local package cache and a single source avoid inheriting private feeds.
    config = work / "NuGet.Config"
    config.write_text('<configuration><packageSources><clear/><add key="public" '
                      'value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>')
    common = ["-c", "Release", "-m:1", "-nr:false", "-p:UseSharedCompilation=false",
              f"-p:RestoreConfigFile={config}"]
    cli = args.library_cli
    if cli is None:
        cli = work / "compiler/Monad.Library.dll"
        command("dotnet", "build", "Experiments/Library/Library.csproj", *common,
                "--artifacts-path", work / "tool-build", "-o", cli.parent)
    cli = cli.resolve()
    lib = work / "lib"
    lib.mkdir()
    for name, project in [("Kernels", HERE / "Kernel.msproj.json"), ("Shipping", SHIPPING / "Shipping.msproj.json")]:
        out = work / name
        command("dotnet", cli, "build", project, out)
        meta = json.loads((out / "api.json").read_bytes())
        for dll, key in [(name, "assemblySha256"), ("Monad.Runtime", "runtimeSha256")]:
            source = out / (dll + ".dll")
            target = lib / source.name
            require(sha(source) == meta[key].lower(), "incorrect assembly digest")
            if target.exists():
                require(sha(source) == sha(target), "runtime versions disagree")
            else:
                shutil.copyfile(source, target)
    exports = json.loads((work / "Kernels/api.json").read_bytes())["exports"]
    cpu = next(e for e in exports if e["name"] == "Pair").get("cpu")
    adaptive = cpu is not None and cpu["strategy"] == "adaptive-pair"
    options = [f"-p:LibraryDir={lib}", f"-p:Adaptive={str(adaptive).lower()}",
               "-r", rid, "--self-contained", "true", f"-p:RuntimeFrameworkVersion={args.runtime_version}"]
    project = HERE / "NativeBench.csproj"
    command("dotnet", "publish", project, *common, *options, "--artifacts-path", work / "jit-build",
            "-o", work / "jit")
    target = ["-p:PublishAot=true", "-p:IlcSingleThreaded=true"]
    command("dotnet", "publish", project, *common, *options, "--artifacts-path", work / "aot-build",
            "-o", work / "published", *target)
    # Execute in isolation. No adjacent generated or runtime DLL, compiler or PDB.
    native = work / "aot/NativeBench"
    native.parent.mkdir()
    shutil.copy2(work / "published/NativeBench", native)
    require(not any("warning IL" in line for line in (work / "build.log").read_text().splitlines()),
            "trimming or Native AOT warning in build.log")
    jit = work / "jit"
    files = [native, jit / "NativeBench", jit / "NativeBench.dll", *sorted(jit.glob("*.json")),
             jit / "Shipping.dll", jit / "Kernels.dll", jit / "Monad.Runtime.dll"]
    require({p.name for p in jit.glob("Monad*.dll")} == {"Monad.Runtime.dll"}, "unexpected DLL dependencies")
    deps = json.loads((jit / "NativeBench.deps.json").read_bytes())
    info = dict(rid=rid, sdk=sdk("--version"), compiler_sha256=sha(cli), runtime=args.runtime_version,
                compiler_dependencies={p.name: sha(p) for p in sorted(cli.parent.glob("Monad.*.dll"))},
                native_flags=target, cpu=cpu, adaptive=adaptive,
                jit_libraries=sorted(deps["libraries"]),
                native_format=subprocess.check_output(["file", "-b", native], text=True).strip(),
                jit_bytes=sum(p.stat().st_size for p in jit.rglob("*") if p.is_file() and p.suffix != ".pdb"),
                files={str(p.relative_to(work)): dict(bytes=p.stat().st_size, sha256=sha(p)) for p in files})
    return info


def fixture(path):
    # Independent oracle for the exact synthetic TSV workload, including route order.
    lines, receipts = [], []
    retail = reused = 0
    for i in range(4096):
        units = i % 24 + 1
        rate = 10 + i % 7
        reuse = int(i % 5 == 0)
        labels = [f" Hub {i % 97} ", " München ", "", "東京", "München", "  ", "Zürich"]
        saved = f"Saved {i % 11}"
        raw = "pending" if units < 10 else str(rate)
        lines.append(f"{units}\t{raw}\t{reuse}\t{saved}\t{'|'.join(labels)}\n")
        price = units * (12 if units < 10 else rate + 1)
        route = saved if reuse else "\n".join(dict.fromkeys(s.strip() for s in labels if s.strip()))
        receipts.append(f"{price}\t{(units + 5) // 6}\t{route}\n")
        retail += units < 10
        reused += reuse
    path.write_bytes("".join(lines).encode())
    return dict(orders=len(lines), retail=retail, reused=reused,
                sha256=hashlib.sha256("".join(receipts).encode()).hexdigest().upper())


def invoke(work, env, runtime, args):
    before = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.perf_counter_ns()
    raw = subprocess.check_output(["./NativeBench", *map(str, args)], cwd=work / runtime,
                                  env=env, timeout=120)
    wall = time.perf_counter_ns() - start
    after = resource.getrusage(resource.RUSAGE_CHILDREN)
    cpu = after.ru_utime + after.ru_stime - before.ru_utime - before.ru_stime
    return json.loads(raw), dict(wall_ns=wall, cpu_ns=round(cpu * 1e9))


def run(work, env, args):
    info = build(work, env, args)
    orders = work / "orders.tsv"
    expected = fixture(orders)
    checks, probes, rows = {}, {}, []
    for runtime in ("jit", "aot"):
        checks[runtime], _ = invoke(work, env, runtime, ["check"])
        require(checks[runtime] == dict(ok=True, runtime=args.runtime_version, dynamicCode=(runtime == "jit"),
                                       skippedCalls=0, sharedCalls=1, pairCalls=2), "failed execution check")
        if info["adaptive"]:
            probes[runtime] = []
            for size, workers in [(0, 2), (8000000, 1), (8000000, 2)]:
                probe, _ = invoke(work, env, runtime, ["probe", size, workers])
                require(probe["pair"] == PAIRS[size] and 1 <= probe["threads"] <= workers,
                        "scheduler probe mismatch")
                if workers == 1:
                    require(probe["overlap_ns"] == 0, "overlap with single worker")
                probes[runtime].append(probe)
        for rounds, pair in PAIRS.items():
            reps = max(2, min(250000, 4000000 // max(1, rounds)))
            paths = [("direct", 1), ("export", 1)]
            if info["adaptive"]:
                paths.append(("export", 2))
            for implementation, workers in paths:
                rows.append(dict(track="A", runtime=runtime, variant=implementation,
                    args=["pair", implementation, rounds, reps, workers], samples=[],
                    expected=dict(rounds=rounds, pair=pair, reps=reps, workers=workers,
                                  checksum=(pair * reps) & 0xffffffff)))
        rows.append(dict(track="B", runtime=runtime, variant="shipping",
                         args=["ship", "../orders.tsv"], samples=[], expected=expected))
    count = 1 if args.check else args.repeat
    for iteration in range(count):
        # Alternate which runtime runs first. Every launch must pass the oracle.
        for row in rows if iteration % 2 == 0 else reversed(rows):
            actual, sample = invoke(work, env, row["runtime"], row["args"])
            metrics = actual.pop("metrics", {})
            require(actual == row["expected"], f"{row['args']} returned {actual}")
            if row["track"] == "A":
                require(metrics["elapsed_ns"] > 0 and metrics["allocated_bytes"] >= 0, "invalid kernel sample")
                sample.update(metrics)
            row["samples"].append(sample)
    for row in rows:
        key = "elapsed_ns" if row["track"] == "A" else "wall_ns"
        divisor = row["expected"].get("reps", 1)
        row["median_ns"] = statistics.median(s[key] for s in row["samples"]) / divisor
    sources = [*HERE.glob("*.cs"), *HERE.glob("*.csproj"), *HERE.glob("*.msf"), *HERE.glob("*.json"),
               HERE / "run.py", *SHIPPING.glob("*.msf"), *SHIPPING.glob("*.json")]
    return dict(schema="monadsharp.nativeaot.v1", source=args.source, exploratory=True, check_only=args.check,
                utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                build=info, os=platform.system(), release=platform.release(), arch=platform.machine(),
                protocol=dict(A="warm ns per pair, median of process batch means",
                              B="whole process wall ns per 4096 synthetic orders",
                              seeds=[123456789, 987654321], warmup="1 + max(2,min(reps,4096))",
                              iteration_order="forward then reverse, alternating"),
                env={k: env[k] for k in ("DOTNET_PROCESSOR_COUNT", "DOTNET_TieredCompilation", "DOTNET_gcServer")},
                sources={str(p.relative_to(ROOT)): sha(p) for p in sources},
                orders_sha256=sha(orders), checks=checks, probes=probes, repeat=count, cases=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--check", action="store_true", help="validate each case once")
    parser.add_argument("--repeat", type=int, default=5)
    parser.add_argument("--source", default="local", help="revision or snapshot label for the report")
    parser.add_argument("--runtime-version", default="10.0.16", help="same .NET 10 servicing release for both targets")
    parser.add_argument("--library-cli", type=Path, help="use a prebuilt Monad.Library.dll")
    args = parser.parse_args()
    require(sys.platform in ("darwin", "linux"), "requires macOS or Linux")
    require(args.repeat > 0, "repeat must be positive")
    require(re.fullmatch(r"10\.0\.\d+", args.runtime_version), "expected a .NET 10 runtime version")
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="native-aot-", dir=scratch))
    print("Scratch", work, file=sys.stderr)
    report = run(work, environment(work), args)
    result = work / "evidence.json"
    result.write_text(json.dumps(report, indent=2, allow_nan=False) + "\n")
    print(result)


if __name__ == "__main__":
    main()
