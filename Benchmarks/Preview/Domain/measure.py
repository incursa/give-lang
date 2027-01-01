"""Matched period kernels and production CSV processes. Requires the offline .NET lab cache."""
from datetime import datetime, timezone
from hashlib import sha256
from pathlib import Path
from time import perf_counter_ns
import argparse
import json
import os
import random
import select
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE.parent))
from resources import observe, require

LIMIT = 3155378975999999999
COUNT = 2048
GIVE = ROOT / "give"
SOURCE = ROOT / "examples/periods"
HOST = ROOT / "Experiments/NumericHost"
ENV = os.environ | dict(LC_ALL="C", DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0")
RUNTIME = "10.0.16"
WASM = "GiveNumeric.wasm"
DLL = "GiveNumeric.dll"


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def rows(name):
    require(name in ("valid", "mixed"), "Unknown domain data")
    rng = random.Random(481712)
    edges = [(2, 12, 5, 14), (0, LIMIT, 0, LIMIT), (LIMIT, LIMIT, LIMIT, LIMIT),
             (0, 1, 1, 3), (0, 0, 1, 10), (0, 100, 3, 4)]
    bad = [(-1, 0, 0, 1), (0, LIMIT + 1, 1, 2), (5, 3, 1, 5), (0, 1, 40, 12),
           (0, 1, -(2**63), 0), (0, 1, 0, 2**63 - 1)]
    for i in range(COUNT):
        if i < len(edges):
            a, b, c, d = edges[i]
        else:
            a, b = sorted([rng.randrange(0, LIMIT + 1), rng.randrange(0, LIMIT + 1)])
            c, d = sorted([rng.randrange(0, LIMIT + 1), rng.randrange(0, LIMIT + 1)])
        # Keep the rest of the random stream identical across cases.
        if name == "mixed" and i % 16 == 15:
            a, b, c, d = bad[(i // 16) % len(bad)]
        if not (0 <= a <= b <= LIMIT and 0 <= c <= d <= LIMIT):
            status, ticks = 4, 0
        else:
            status, ticks = 0, max(0, min(b, d) - max(a, c))
        yield a, b, c, d, status, ticks


def csv(data):
    return "".join(",".join(map(str, row)) + "\n" for row in data).encode()


def tool(*args):
    return subprocess.check_output(args, cwd=ROOT, timeout=180)


def publish(project, out, kernel=None, native=False, artifacts=None):
    options = ["--artifacts-path", artifacts or out.parent / (out.name + "-build"), "--self-contained", "true",
               "--source", os.environ["GIVE_NUGET_SOURCE"], "--use-current-runtime",
               "-p:NuGetAudit=false", "-p:RuntimeFrameworkVersion=" + RUNTIME, "-p:PublishAot=" + str(native).lower()]
    if kernel:
        options += ["-p:KernelDir=" + str(kernel)]
    subprocess.run(["dotnet", "publish", project, "-c", "Release", "-m:2", "-v:q", "-o", out, *options],
                   cwd=ROOT, check=True, timeout=300)


def deployed(directory):
    for p in sorted(directory.rglob("*")):
        if p.is_file() and p.suffix not in {".pdb", ".dbg"} and not any(
                d.endswith(".dSYM") for d in p.relative_to(directory).parts):
            yield p


def identities(folder):
    files = [folder / name for name in ("native", "period.json", "time.json")]
    for directory in [*commands(folder), "loop-plan", "loop-jit", "loop-aot", "loop-cs-jit", "loop-cs-aot"]:
        files.extend(deployed(folder / directory))
    return sha256(json.dumps([(str(p.relative_to(folder)), digest(p)) for p in files]).encode()).hexdigest()


def build(folder):
    require(os.environ.get("GIVE_RUNTIME_VERSION") == RUNTIME, "Set GIVE_RUNTIME_VERSION=10.0.16")
    require(Path(os.environ["GIVE_NUGET_SOURCE"]).is_dir() and Path(os.environ["NUGET_PACKAGES"]).is_dir(),
            "Expected the offline deployment environment")
    wasm_ld = os.environ.get("WASM_LD") or shutil.which("wasm-ld")
    require(wasm_ld, "Set WASM_LD to the wasm-ld executable")
    folder.mkdir(parents=True)
    module, plan = folder / "time.json", folder / "period.json"
    module.write_bytes(tool(GIVE, "pack", "Incursa.Time", SOURCE / "Instants.gv", SOURCE / "Periods.gv"))
    plan.write_bytes(tool(GIVE, "link", module, digest(module), SOURCE / "Intersection.gv"))
    kernel, handwritten = folder / "kernel", folder / "handwritten"
    tool(GIVE, "build-plan", plan, kernel)
    api = json.loads((kernel / "api.json").read_bytes())
    require(api["planSha256"] == digest(plan) and api["assemblySha256"] == digest(kernel / DLL)
            and api["wasmSha256"] == digest(kernel / WASM) and api["leaves"] == ["long"] * 4, "ABI or pin mismatch")
    tool("dotnet", "build", HERE / "Handwritten", "-c", "Release", "-o", handwritten, "-m:2", "-v:q")
    tool("clang", "-std=gnu17", "-O3", "-Wall", "-Werror", HERE / "reference.c", "-o", folder / "native")
    tool("clang", "--target=wasm32", "-O3", "-mmultivalue", "-Xclang", "-target-abi", "-Xclang",
         "experimental-mv", "-ffreestanding", "-c", HERE / "reference.c", "-o", folder / "reference.o")
    tool(wasm_ld, "--no-entry", "--export=run", "--strip-all", folder / "reference.o", "-o", handwritten / WASM)
    for mode in ("jit", "aot", "wasm"):
        tool(GIVE, "publish", plan, mode, folder / mode)
        require(api == json.loads((folder / mode / "api.json").read_bytes()), "Changed deployed kernel metadata")
    require(digest(folder / "jit" / DLL) == api["assemblySha256"] and digest(folder / "wasm" / WASM) == api["wasmSha256"],
            "Changed deployed kernel")
    for prefix, directory in [("", kernel), ("cs-", handwritten)]:
        for mode in ("jit", "aot"):
            publish(HERE / "Measure", folder / ("loop-" + prefix + mode), directory, mode == "aot")
            if prefix:
                publish(HOST, folder / (prefix + mode), directory, mode == "aot")
        require(digest(folder / (prefix + "jit") / DLL) == digest(directory / DLL) ==
                digest(folder / ("loop-" + prefix + "jit") / DLL), "Mismatched input assembly")
    publish(HERE / "Measure", folder / "loop-plan")
    publish(HOST, folder / "checked")
    (folder / "c-wasm").mkdir()
    shutil.copyfile(HOST / "run.cjs", folder / "c-wasm/run.cjs")
    shutil.copyfile(handwritten / WASM, folder / "c-wasm" / WASM)
    require(digest(folder / "c-wasm/run.cjs") == digest(folder / "wasm/run.cjs"), "Different Wasm hosts")
    for case in ("valid", "mixed"):
        (folder / (case + ".csv")).write_bytes(csv(rows(case)))
    facts = dict(runtime=RUNTIME, sdk=tool("dotnet", "--version").decode().strip(),
                 node=tool("node", "--version").decode().strip(),
                 clang=tool("clang", "--version").decode().splitlines()[0],
                 linker=tool(wasm_ld, "--version").decode().strip(),
                 module=digest(module), api=api, deployment=identities(folder), controlDll=digest(handwritten / DLL),
                 controlWasm=digest(handwritten / WASM),
                 slots=len(json.loads(plan.read_bytes())["body"]["exports"][0]["plan"]["steps"]))
    (folder / "build.json").write_text(json.dumps(facts, indent=2))
    print("PASS built numeric and comparison deployments", api["planSha256"], flush=True)


def kernels(folder):
    for engine in ("jit", "cs-jit", "aot", "cs-aot"):
        yield engine, [folder / ("loop-" + engine) / "Measure"], [], 4096
    for engine in ("proof", "checked"):
        yield engine, [folder / "loop-plan/Measure"], [folder / "period.json", engine], 2
    yield "native", [folder / "native"], [], 4096
    for engine in ("wasm", "c-wasm"):
        yield engine, ["node", HERE / "measure.cjs", folder / engine / WASM], [], 512


def kernel_pass(folder, case, smoke):
    data = list(rows(case))
    path = folder / (case + ".csv")
    require(csv(data) == path.read_bytes(), "Changed fixture")
    trials = 2 if smoke else 9
    output = {}
    arms = list(kernels(folder))
    random.Random(1226 if case == "valid" else 3120).shuffle(arms)
    for name, cmd, extra, rounds in arms:
        if smoke:
            rounds = min(rounds, 4)
        with observe() as resources:
            result = subprocess.check_output([*cmd, path, str(rounds), str(trials), *extra], env=ENV, timeout=300)
        version, *values = result.decode().splitlines()
        if name not in ("native", "wasm", "c-wasm"):
            require(version == f"{RUNTIME},{'aot' not in name},1", (name, version))
        require(len(values) == trials + 3, "Wrong sample count")
        checksum = (sum(r[-1] for r in data) * rounds) % 2**64
        errors = sum(r[-2] for r in data) * rounds
        measured = []
        for i, row in enumerate(values, -3):
            index, elapsed, frequency, allocated, statuses, total = map(int, row.split(","))
            require(index == i and elapsed > 0 and frequency > 0 and (statuses, total) == (errors, checksum),
                    (case, name, i, row, errors, checksum))
            if i >= 0:
                measured.append(dict(ns=elapsed * 1e9 / frequency, allocation=None if allocated < 0 else allocated))
        output[name] = dict(version=version, queries=rounds * COUNT, statusSum=errors, checksum=str(checksum),
                            samples=measured, **resources[0])
    return dict(input=digest(path), rows=COUNT, failures=sum(r[-2] != 0 for r in data), engines=output)


def commands(folder):
    return {name: (["node", folder / name / "run.cjs"] if "wasm" in name else
                   [folder / name / "GiveApp"] + ([folder / "period.json"] if name == "checked" else []))
            for name in ("checked", "jit", "cs-jit", "aot", "cs-aot", "wasm", "c-wasm")}


def launch(cmd, source, expected):
    source.seek(0)
    with observe() as resources:
        start = perf_counter_ns()
        with subprocess.Popen(cmd, stdin=source, stdout=subprocess.PIPE, stderr=subprocess.PIPE, bufsize=0,
                              env=ENV) as child:
            try:
                require(select.select([child.stdout], [], [], 15)[0], "Timeout awaiting first result")
                first = child.stdout.readline()
                arrived = perf_counter_ns()
                rest, log = child.communicate(timeout=30)
                end = perf_counter_ns()
                require(child.returncode == 0 and first + rest == expected and not log,
                        (cmd, child.returncode, first, len(rest), log[:256]))
            finally:
                if child.returncode is None:
                    child.kill()
    return dict(firstMs=(arrived - start) / 1e6, processMs=(end - start) / 1e6, **resources[0])


def processes(folder, limit, trials):
    data = list(rows("mixed"))[:limit]
    expected = csv(row[4:] for row in data)
    rng = random.Random(8912)
    programs = commands(folder)
    names = list(programs)
    samples = {name: [] for name in names}
    with tempfile.TemporaryFile(dir=folder) as source:
        source.write(csv(row[:4] for row in data))
        for i in range(-1, trials):
            rng.shuffle(names)
            for name in names:
                sample = launch(programs[name], source, expected)
                if i >= 0:
                    samples[name].append(sample)
    return dict(input=sha256(csv(row[:4] for row in data)).hexdigest(), expected=sha256(expected).hexdigest(),
                rows=limit, engines=samples)


def measure(folder, output, smoke):
    require(not output.exists(), "Choose a new evidence file")
    result = dict(smoke=smoke, started=datetime.now(timezone.utc).isoformat(),
                  build=json.loads((folder / "build.json").read_bytes()))
    require(result["build"]["deployment"] == identities(folder), "A deployment changed after the build")
    result["installedBytes"] = {
        name: sum(p.stat().st_size for p in deployed(folder / name)) +
              ((folder / "period.json").stat().st_size if name == "checked" else 0)
        for name in commands(folder)}
    result["compute"] = {case: kernel_pass(folder, case, smoke) for case in ("valid", "mixed")}
    print("PASS validated period kernels and status totals", flush=True)
    result["startup"] = processes(folder, 1, 2 if smoke else 100)
    result["batch"] = processes(folder, COUNT, 2 if smoke else 9)
    result["finished"] = datetime.now(timezone.utc).isoformat()
    output.write_text(json.dumps(result, allow_nan=False, separators=(",", ":")))
    print("PASS CSV process, peak RSS and first result", output, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("work", type=Path)
    parser.add_argument("--build", action="store_true")
    parser.add_argument("--out", type=Path)
    parser.add_argument("--smoke", action="store_true")
    args = parser.parse_args()
    if args.build:
        build(args.work.resolve())
    if args.out:
        measure(args.work.resolve(), args.out, args.smoke)
    if not args.out and not args.build:
        parser.error("Supply --build, --out FILE, or both.")
