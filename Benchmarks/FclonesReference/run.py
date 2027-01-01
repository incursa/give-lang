"""Run generated fixtures only. macOS/Linux, Python 3.10+."""
import argparse
import datetime
import json
import os
import platform
import re
import statistics
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from build import HERE, WORK, REVISION, ARCHIVE, sha
from fixtures import generate, SCALES
from oracle import check, digest, inspect, work_model


def hardware():
    if sys.platform == "darwin":
        def sysctl(key):
            return subprocess.check_output(["sysctl", "-n", key], text=True).strip()
        return dict(model=sysctl("machdep.cpu.brand_string"),
                    physical_cpus=int(sysctl("hw.physicalcpu")),
                    ram_bytes=int(sysctl("hw.memsize")))
    cpu = Path("/proc/cpuinfo").read_text()
    model = re.search(r"^model name\s*:\s*(.*)$", cpu, re.M)
    return dict(model=model[1] if model else platform.machine(),
                ram_bytes=os.sysconf("SC_PHYS_PAGES") * os.sysconf("SC_PAGE_SIZE"))


def command(root, variant, width):
    binary = WORK / "target/release"
    if variant in ("probe", "A-sha256"):
        mode = "probe" if variant == "probe" else "time"
        return [str(binary / "discovery"), mode, str(width), str(root)]
    if variant not in ("B-sha256", "B-metro"):
        raise ValueError(variant)
    flags = ["--hash-fn", "sha256"] if variant == "B-sha256" else []
    return [str(binary / "fclones"), "group", "--format", "json", "--no-ignore",
            "--min", "1", "--max-prefix-size", "4096", "--max-suffix-size", "4096",
            *flags, "--threads", f"default:{width},{width}", "--threads", f"main:{width}",
            "--", str(root)]


def invoke(cmd):
    # Capture without blocking on pipe capacity. wait4 gives per-process peak RSS.
    with tempfile.TemporaryFile(dir=WORK) as out, tempfile.TemporaryFile(dir=WORK) as err:
        start = time.perf_counter_ns()
        with subprocess.Popen(cmd, stdout=out, stderr=err, stdin=subprocess.DEVNULL) as proc:
            _, status, usage = os.wait4(proc.pid, 0)
            elapsed = time.perf_counter_ns() - start
            proc.returncode = os.waitstatus_to_exitcode(status)
        err.seek(0)
        log = err.read().decode()
        if proc.returncode or re.search(r"\b(warn|error):", log, re.I):
            raise RuntimeError(f"Unclean run, exit {proc.returncode}\n{log}")
        out.seek(0)
        output = out.read()
    metrics = dict(process_ns=elapsed, user_s=usage.ru_utime, system_s=usage.ru_stime,
                   peak_rss_bytes=usage.ru_maxrss * (1 if sys.platform == "darwin" else 1024),
                   stdout_bytes=len(output), stderr_bytes=len(log.encode()))
    return json.loads(output), log, metrics


def probe_counts(log):
    return json.loads(re.search(r"^PROBE (.+)$", log, re.M)[1])


def stages(log):
    counts = {key: int(value) for value, key in re.findall(
        r"Found (\d+) \([^)]+\) candidates after grouping by (\w+)$", log, re.M)}
    if set(counts) != {"size", "paths", "prefix", "suffix"}:
        raise ValueError("Incomplete upstream stage log")
    counts["selected"] = int(re.search(r"Found (\d+) \([^)]+\) files matching selection criteria$", log, re.M)[1])
    return counts


def dataset(folder, scale, repeat):
    root = folder / scale
    generate(root, scale)
    groups, manifest = inspect(root)
    report, log, _ = invoke(command(root, "probe", 1))
    check(root, report, groups, manifest, True)
    probe = probe_counts(log)
    model = work_model(manifest, probe["suffix_threshold"], SCALES[scale])
    for field in ("prefix_hashes", "suffix_hashes", "full_hash_bytes"):
        if probe[field] != model[field]:
            raise ValueError(f"Unexpected {field}: {probe[field]} vs {model[field]}")
    if not 0 < probe["scan_start_ns"] < probe["log_elapsed_ns"][0][1]:
        raise ValueError("Expected initialization before traversal")
    stage_counts = stages(log)
    # Upstream reports redundant paths after each stage. For each of these
    # datasets, there are 11 non-singleton sizes and one cross-block hot group.
    blocks = SCALES[scale]
    size_count = model["prefix_hashes"] - 11
    prefix_count = 12 * blocks - 1
    expected = dict(selected=model["selected_files"], size=size_count, paths=size_count,
                    prefix=prefix_count, suffix=prefix_count - model["suffix_hashes"] // 8)
    if stage_counts != expected:
        raise ValueError(f"Unexpected selection or pruning: {stage_counts} vs {expected}")
    result = dict(scale=scale, files=len(manifest), input_bytes=sum(row[1] for row in manifest),
                  manifest_sha256=digest(manifest), groups_sha256=digest(groups),
                  stats=report["header"]["stats"], probe=probe, model=model,
                  upstream_stage_counts=stage_counts, variants=[])
    plans = [(v, w) for v in ("A-sha256", "B-sha256", "B-metro") for w in (1, 2)]
    for variant, width in plans:
        cmd = command(root, variant, width)
        result["variants"].append(dict(variant=variant, pool_width=width,
                                       argv=[Path(cmd[0]).name, *cmd[1:-1], "<fixture>"],
                                       samples=[]))
    # One checked warmup per cell. Alternate order between repetitions.
    metro = None
    for i in range(repeat + 1):
        for cell in result["variants"][::1 if i % 2 == 0 else -1]:
            variant = cell["variant"]
            cmd = command(root, variant, cell["pool_width"])
            report, log, metrics = invoke(cmd)
            check(root, report, groups, manifest, variant != "B-metro")
            if variant == "B-metro":
                hashes = sorted((g["file_hash"], sorted(g["files"])) for g in report["groups"])
                if metro is None:
                    metro = hashes
                if hashes != metro or any(not re.fullmatch("[0-9a-f]{32}", h) for h, _ in hashes):
                    raise ValueError("Inconsistent MetroHash128 report")
            if stages(log) != stage_counts:
                raise ValueError(f"Inconsistent stage counts for {variant}")
            metrics["cpu_s"] = metrics["user_s"] + metrics["system_s"]
            metrics["wall_ns"] = (int(re.search(r"^DISCOVERY_NS (\d+)$", log, re.M)[1])
                                  if variant == "A-sha256" else metrics["process_ns"])
            if i:
                cell["samples"].append(metrics)
    for cell in result["variants"]:
        times = [s["wall_ns"] for s in cell["samples"]]
        median = statistics.median(times)
        cell["summary"] = dict(min_ns=min(times), median_ns=median, max_ns=max(times),
                               input_files_per_second=len(manifest) * 1e9 / median)
        print(scale, cell["variant"], cell["pool_width"], f"{median / 1e6:.3f} ms", flush=True)
    if inspect(root) != (groups, manifest):
        raise ValueError("Fixture changed")
    result["all_checks_passed"] = True
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scale", choices=[*SCALES, "all"], default="small")
    parser.add_argument("--repeat", type=int, default=5)
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("repeat must be positive")
    build = json.loads((WORK / "build.json").read_text())
    if (build["revision"] != REVISION or build["archive_sha256"] != ARCHIVE
            or build["driver_sha256"] != sha(HERE / "discovery.rs")
            or any(sha(WORK / "target/release" / name) != build["binaries"][name]
                   for name in ("fclones", "discovery"))):
        raise ValueError("Build provenance changed. Rebuild first.")
    folder = Path(tempfile.mkdtemp(dir=WORK, prefix="run-"))
    evidence = dict(started_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                    build=build, system=platform.system(), release=platform.release(),
                    arch=platform.machine(), logical_cpus=os.cpu_count(), hardware=hardware(),
                    python=platform.python_version(), cache="warm, no fclones hash cache",
                    scope="A group_files wall only; B process; CPU/RSS always whole child",
                    status="exploratory, uncontrolled contention", warmups=1, repeat=args.repeat,
                    attribution="Rust fclones/Rayon; local Rust timing driver A; Python harness",
                    hash_providers={"sha256": "RustCrypto sha2 0.10.8, no asm feature",
                                    "metro": "metrohash 1.0.6 MetroHash128"},
                    script_sha256={p.name: sha(p) for p in HERE.glob("*.py")}, datasets=[])
    for scale in (SCALES if args.scale == "all" else [args.scale]):
        evidence["datasets"].append(dataset(folder, scale, args.repeat))
    path = folder / "evidence.json"
    path.write_text(json.dumps(evidence, indent=2) + "\n")
    print(path)


if __name__ == "__main__":
    main()
