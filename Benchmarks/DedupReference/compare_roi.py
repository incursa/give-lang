"""Compare preloaded Dedup encoders at the PARSEC hooks. Verify every output afterwards."""
import argparse
import json
import os
from pathlib import Path
import platform
import random
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

sys.dont_write_bytecode = True
from run import PIN, SERIAL, PTHREADS, WORK, require, sha, verify

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DLL = ROOT / "tmp/dedup/bin/Dedup.dll"
AOT = ROOT / "tmp/dedup-aot/Dedup"
DEFAULT = ("native", "cil-window", "cil-owned", "cil-adaptive", "cil-cooperative", "cs-window")
VARIANTS = (*DEFAULT, "aot-indexed", "cil-indexed", "aot-partitioned", "cil-partitioned", "cs-partitioned", "cil-rolling", "cs-cooperative", "aot-window", "aot-owned", "aot-cooperative")


def digest(path):
    return sha(path.read_bytes())


def provenance(variants):
    regular = json.loads((WORK / "build.json").read_bytes())
    hooks = json.loads((WORK / "roi-build.json").read_bytes())
    require(regular["revision"] == hooks["revision"] == PIN, "Stale native revision")
    require(digest(HERE / "roi.py") == hooks["build_script_sha256"], "Stale ROI builder")
    require(regular["package_tree"] == hooks["package_tree"], "Package mismatch")
    files = [DLL, DLL.with_name("Monad.Runtime.dll"), DLL.with_name("DedupRules.dll"),
             HERE / "compare_roi.py", HERE / "roi.py", HERE / "run.py"]
    if any(v.startswith("aot-") for v in variants):
        aot = json.loads(AOT.with_name("build.json").read_bytes())
        require(digest(AOT) == aot["native_sha256"], "Stale AOT host")
        for name in ("DedupRules.dll", "Monad.Runtime.dll"):
            require(digest(DLL.with_name(name)) == aot["dlls"][name], "Mismatched AOT input")
        require({f.name: digest(f) for f in (HERE.parent / "Dedup").glob("*.cs")} == aot["host"],
                "AOT and JIT host sources differ")
        files.append(AOT)
    for kind in ("pthreads", "serial"):
        for manifest, name in ((regular, kind), (hooks, kind + "-roi")):
            binary = WORK / "bin" / name
            require(digest(binary) == manifest["binary_sha256"][name], "Unexpected " + name)
            files.append(binary)
    for name in ("clock.c", "hooks.h"):
        file = HERE / "roi_hooks" / name
        require(digest(file) == hooks["adapter_sha256"][name], "Stale hook adapter")
        files.append(file)
    return regular, hooks, {p.name: digest(p) for p in files}


def command(variant, cuts):
    workers = 1 if cuts == "serial" else 8
    if variant == "native":
        return [str(WORK / "bin" / (cuts + "-roi")), "-c", "-p", "-t",
                "1" if workers == 1 else "2", "-i", "in.dat", "-o", "out.ddp"]
    engine, schedule = variant.split("-")
    host = [str(AOT)] if engine == "aot" else ["dotnet", str(DLL)]
    return [*host, "roi", "--input", "in.dat", "--output", "out.ddp",
            "--mode", "cs" if engine == "cs" else "cil", "--cuts", cuts,
            "--workers", str(workers), "--window", "64", "--schedule", schedule]


def read_details(proc, variant, cuts, expected):
    if variant == "native":
        messages = [line for line in proc.stderr.splitlines() if line.startswith(b"MONAD_ROI ")]
        require(len(messages) == 1, "Missing or repeated native timer")
        details = json.loads(messages[0][len(b"MONAD_ROI "):])
    else:
        details = json.loads(proc.stdout)
        engine, schedule = variant.split("-")
        fields = dict(track="roi", mode="cs" if engine == "cs" else "cil", schedule=schedule,
                      cuts=cuts, workers=1 if cuts == "serial" else 8, window=64,
                      input_bytes=expected["input_bytes"], output_bytes=expected["output_bytes"],
                      chunks=expected["chunks"], unique=expected["literals"],
                      duplicates=expected["duplicates"], compressions=expected["literals"])
        for k, value in fields.items():
            require(type(details[k]) is type(value) and details[k] == value, "Wrong " + k)
        require(1 <= details["peak_workers"] <= fields["workers"], "Invalid lane count")
        if schedule not in ("window", "indexed", "partitioned"):
            require(details["inline_kernels"] + details["dispatched_kernels"] ==
                    fields["chunks"] + fields["unique"], "Missing kernels")
    require(type(details["wall_ns"]) is int and details["wall_ns"] > 0 and
            type(details["cpu_ns"]) is int and details["cpu_ns"] >= 0, "Invalid timer")
    return details


def case_run(name, cuts, manifest, args, rng):
    """Uninstrumented encoder is the byte oracle. The Python decoder is independent."""
    workers = 1 if cuts == "serial" else 8
    data = (WORK / "inputs" / (name + ".dat")).read_bytes()
    require(sha(data) == manifest["inputs"][name]["sha256"], "Fixture changed")
    expected_decisions = (SERIAL if workers == 1 else PTHREADS)[name]
    rows = []
    # Keep argv relative and short for the native application's fixed path fields.
    with tempfile.TemporaryDirectory(dir=WORK) as folder:
        cwd = Path(folder)
        input_file, output = cwd / "in.dat", cwd / "out.ddp"
        input_file.write_bytes(data)
        native = command("native", cuts)
        subprocess.run([WORK / "bin" / cuts, *native[1:]], cwd=cwd, timeout=90,
                       check=True, stdout=subprocess.DEVNULL)
        golden = output.read_bytes()
        output.unlink()
        expected = verify(data, golden)
        require(expected["codec"] == "zlib" and expected["decisions_sha256"] == expected_decisions,
                "Unexpected native cutting policy or codec")
        for block in range(-1, args.repeat):
            order = list(args.variants)
            rng.shuffle(order)
            for variant in order:
                argv = command(variant, cuts)
                start = time.perf_counter_ns()
                proc = subprocess.run(argv, cwd=cwd, timeout=90, capture_output=True)
                process_ns = time.perf_counter_ns() - start
                require(proc.returncode == 0, f"{variant} failed: {proc.stderr[-400:]!r}")
                details = read_details(proc, variant, cuts, expected)
                require(process_ns >= details["wall_ns"], "Region longer than enclosing process")
                encoded = output.read_bytes()
                output.unlink()
                require(encoded == golden and input_file.read_bytes() == data, "Archive or input drift")
                actual = verify(data, encoded)
                require(actual == expected, "Decoded work changed")
                rows.append(dict(block=block, variant=variant, workers=workers, argv=argv,
                                 process_ns=process_ns, wall_ns=details["wall_ns"], cpu_ns=details["cpu_ns"],
                                 output_sha256=actual["output_sha256"], decisions_sha256=actual["decisions_sha256"],
                                 chunks=actual["chunks"], literals=actual["literals"], details=details))
    return dict(case=name, cuts=cuts, rows=rows, **expected)


def summarize(report):
    for run in report["runs"]:
        for variant in report["variants"]:
            rows = [r for r in run["rows"] if r["variant"] == variant and r["block"] >= 0]
            def ms(key):
                return statistics.median(r[key] for r in rows) / 1e6
            print(f"{run['case']:8} {run['cuts']:8} {variant:16} ROI {ms('wall_ns'):8.3f} ms "
                  f"CPU {ms('cpu_ns'):8.3f} ms process {ms('process_ns'):8.3f} ms", file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repeat", type=int, default=5)
    parser.add_argument("--cases", nargs="+", choices=SERIAL, default=["simdev", "unique", "mixed", "zeros"])
    parser.add_argument("--cuts", nargs="+", choices=["serial","pthreads"], default=["serial","pthreads"])
    parser.add_argument("--variants", nargs="+", choices=VARIANTS, default=list(DEFAULT))
    parser.add_argument("--aot", action="store_true", help="also use the local Native AOT executable")
    args = parser.parse_args()
    if args.aot:
        args.variants.extend(["aot-window", "aot-cooperative"])
    if (args.repeat < 1 or not {"native", "cil-window"}.issubset(args.variants) or
            any(len(v) != len(set(v)) for v in [args.cases, args.cuts, args.variants])):
        parser.error("Use positive repeats, unique settings and include native and cil-window.")
    manifest, hooks, artifacts = provenance(args.variants)
    environment = dict(os=platform.platform(), machine=platform.machine(), logical_cpus=os.cpu_count(),
                       load_start=os.getloadavg(), zlib=manifest["zlib_runtime"], compiler=hooks["compiler"],
                       dotnet=shutil.which("dotnet"), sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                       runtimes=[line.split()[1] for line in subprocess.check_output(
                           ["dotnet", "--list-runtimes"], text=True).splitlines() if line.startswith("Microsoft.NETCore.App ")],
                       processor_override=os.getenv("DOTNET_PROCESSOR_COUNT"))
    report = dict(schema="monad.dedup-roi.v1", reference=PIN, track="B", seed=22, repeat=args.repeat,
                  warmup_blocks=1, variants=args.variants, cases=args.cases, cuts=args.cuts,
                  environment=environment, artifacts=artifacts, native_build=hooks,
                  verification="every archive byte-matched to uninstrumented native and decoded outside ROI",
                  timing="fresh processes; preloaded input; output creation through close; -t 2 uses eight stage threads",
                  runs=[])
    if AOT.name in artifacts:
        report["aot_build"] = json.loads(AOT.with_name("build.json").read_bytes())
    rng = random.Random(report["seed"])
    for name in args.cases:
        for cuts in args.cuts:
            report["runs"].append(case_run(name, cuts, manifest, args, rng))
    environment["load_end"] = os.getloadavg()
    require(provenance(args.variants)[2] == artifacts, "Build changed during run")
    summarize(report)
    print(json.dumps(report, indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
