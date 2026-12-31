#!/usr/bin/env python3
"""Run one checked benchmark variant in fresh processes on Linux or macOS."""
import argparse
import datetime
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import re
import shlex
import shutil
import signal
import statistics
import subprocess
import sys
import tempfile
import time


SCHEMA = "monadsharp.benchmark.v1"
THREAD_ENV = ("DOTNET_PROCESSOR_COUNT", "OMP_NUM_THREADS", "RAYON_NUM_THREADS")
ENV = THREAD_ENV + ("DOTNET_TieredCompilation", "DOTNET_TieredPGO", "DOTNET_gcServer",
                    "COMPlus_TieredCompilation", "COMPlus_gcServer", "OMP_DYNAMIC",
                    "OMP_THREAD_LIMIT", "GOMAXPROCS", "LANG", "LC_ALL", "TZ")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def encode(value):
    return json.dumps(value, sort_keys=True, allow_nan=False, separators=(",", ":")).encode()


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_hash(path):
    with open(path, "rb") as stream:
        return file_hash_stream(stream)


def file_hash_stream(stream):
    h = hashlib.sha256()
    while block := stream.read(1024 * 1024):
        h.update(block)
    return h.hexdigest()


def json_object(data):
    def unique(pairs):
        obj = dict(pairs)
        require(len(obj) == len(pairs), "duplicate JSON key")
        return obj

    obj = json.loads(data, object_pairs_hook=unique)
    require(isinstance(obj, dict), "expected a JSON object")
    encode(obj)  # Reject NaN and infinity, including overflow.
    return obj


def parse():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    for key in ("name", "variant", "source", "input", "out"):
        parser.add_argument("--" + key, required=True)
    parser.add_argument("--track", choices=("A", "B"), required=True)
    expected = parser.add_mutually_exclusive_group(required=True)
    expected.add_argument("--expect-sha256", type=str.lower)
    expected.add_argument("--expect-text")
    expected.add_argument("--expect-json")
    parser.add_argument("--expect-file", help="check a generated file instead of stdout")
    parser.add_argument("--metrics-key", help="object of numeric counters in JSON stdout")
    parser.add_argument("--meta", type=Path, help="provenance JSON file")
    parser.add_argument("--version-cmd", action="append", default=[])
    parser.add_argument("--input-file", action="append", default=[])
    parser.add_argument("--artifact", action="append", default=[],
                        help="identify a script or library that can change between revisions")
    parser.add_argument("--workers", type=int)
    parser.add_argument("--units", type=int)
    parser.add_argument("--unit")
    parser.add_argument("--warmup", type=int, default=1)
    parser.add_argument("--repeat", type=int, default=5)
    parser.add_argument("--timeout", type=float, default=300, help="seconds per launch")
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--baseline-sha256", type=str.lower)
    parser.add_argument("--max-regression-pct", type=float, default=10)
    parser.add_argument("command", nargs=argparse.REMAINDER)
    a = parser.parse_args()
    require(a.command[:1] == ["--"] and len(a.command) > 1, "supply -- COMMAND ARG...")
    a.command = a.command[1:]
    require(all(x.strip() for x in (a.name, a.variant, a.source, a.input)), "blank label")
    require(a.warmup >= 0 and a.repeat > 0, "invalid sample count")
    require(math.isfinite(a.timeout) and a.timeout > 0, "invalid timeout")
    require(math.isfinite(a.max_regression_pct) and a.max_regression_pct >= 0, "invalid threshold")
    require(a.workers is None or a.workers > 0, "workers must be positive")
    require((a.units is None and a.unit is None) or (a.units and a.units > 0 and a.unit),
            "pair --units POSITIVE_INT with --unit NAME")
    if a.baseline_sha256 is not None:
        require(a.baseline and re.fullmatch("[0-9a-f]{64}", a.baseline_sha256),
                "--baseline-sha256 requires a baseline and valid SHA-256")
    if a.expect_file is not None:
        require(a.expect_file and a.expect_sha256, "--expect-file requires --expect-sha256")
    if a.expect_sha256 is not None:
        require(re.fullmatch("[0-9a-f]{64}", a.expect_sha256), "invalid SHA-256")
    if a.expect_json is not None:
        a.expect_json = json_object(a.expect_json)
        require(a.expect_json, "empty JSON expectation")
    if a.metrics_key is not None:
        require(a.metrics_key and a.expect_json, "--metrics-key requires --expect-json")
    require(sys.platform in ("darwin", "linux"), "requires Linux or macOS wait4")
    return a


def environment(a, env):
    info = dict(os=sys.platform, release=platform.release(), arch=platform.machine(),
                python=platform.python_version(), logical_cpus=os.cpu_count(),
                variables={k: env[k] for k in ENV if k in env}, versions=[])
    if sys.platform == "darwin":
        cpu = subprocess.check_output(["/usr/sbin/sysctl", "-n", "machdep.cpu.brand_string"],
                                      text=True).strip()
        info.update(cpu=cpu, macos=platform.mac_ver()[0])
    else:
        if Path("/proc/cpuinfo").exists():
            for line in Path("/proc/cpuinfo").read_text().splitlines():
                if line.startswith("model name"):
                    info["cpu"] = line.partition(":")[2].strip()
                    break
        if hasattr(os, "sched_getaffinity"):
            info["affinity"] = sorted(os.sched_getaffinity(0))
    for spec in a.version_cmd:
        cmd = shlex.split(spec)
        require(cmd, "empty version command")
        result = subprocess.run(cmd, env=env, stdin=subprocess.DEVNULL,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                timeout=30, text=True, check=True)
        require(result.stdout.strip(), "version command produced no output")
        info["versions"].append(dict(command=cmd, output=result.stdout.strip()))
    return info


def measure(a, env, stdout, stderr):
    def timeout(*_):
        raise TimeoutError("command timed out")

    start = time.perf_counter_ns()
    # Reap exactly this PID. Popen.wait() would discard the per-child rusage.
    with subprocess.Popen(a.command, env=env, stdin=subprocess.DEVNULL, stdout=stdout,
                          stderr=stderr, start_new_session=True) as p:
        old = signal.signal(signal.SIGALRM, timeout)
        try:
            signal.setitimer(signal.ITIMER_REAL, a.timeout)
            _, status, r = os.wait4(p.pid, 0)
            end = time.perf_counter_ns()
            p.returncode = os.waitstatus_to_exitcode(status)
        except BaseException:
            if p.returncode is None:
                try:
                    os.killpg(p.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
            raise
        finally:
            signal.setitimer(signal.ITIMER_REAL, 0)
            signal.signal(signal.SIGALRM, old)
    wall = (end - start) / 1e9
    sample = dict(exit_code=p.returncode, wall_s=wall, wall_ns=end - start,
                  user_s=r.ru_utime, system_s=r.ru_stime, cpu_s=r.ru_utime + r.ru_stime,
                  minor_faults=r.ru_minflt, major_faults=r.ru_majflt,
                  voluntary_switches=r.ru_nvcsw, involuntary_switches=r.ru_nivcsw)
    if r.ru_maxrss > 0:
        sample["peak_rss_bytes"] = r.ru_maxrss * (1 if sys.platform == "darwin" else 1024)
    if a.units:
        sample["units_per_s"] = a.units / wall
    return sample


def fingerprint(path):
    try:
        s = path.lstat()
    except FileNotFoundError:
        return None
    require(path.is_file() and not path.is_symlink(), "expected regular output file")
    return s.st_dev, s.st_ino, s.st_mtime_ns, s.st_size


def trial(a, env, sample, scratch):
    output = Path(a.expect_file) if a.expect_file else None
    before = fingerprint(output) if output else None
    with tempfile.TemporaryFile(dir=scratch) as stdout, tempfile.TemporaryFile(dir=scratch) as stderr:
        sample.update(measure(a, env, stdout, stderr))
        for name, stream in (("stdout", stdout), ("stderr", stderr)):
            sample[name + "_bytes"] = os.fstat(stream.fileno()).st_size
            stream.seek(0)
            sample[name + "_sha256"] = file_hash_stream(stream)
        require(sample["exit_code"] == 0, f"command exited {sample['exit_code']}")
        if a.expect_sha256:
            actual = sample["stdout_sha256"]
            if output:
                after = fingerprint(output)
                require(after and before != after, "missing or stale output file")
                actual = sample["file_sha256"] = file_hash(output)
            require(actual == a.expect_sha256, "SHA-256 mismatch")
        else:
            stdout.seek(0)
            text = stdout.read().decode("utf-8").strip()
            if a.expect_text is not None:
                require(text == a.expect_text, "stdout mismatch")
            else:
                obj = json_object(text)
                actual = {k: obj[k] for k in a.expect_json if k in obj}
                require(encode(actual) == encode(a.expect_json), "JSON mismatch")
                sample["checked"] = actual
                if a.metrics_key:
                    counters = obj.get(a.metrics_key)
                    require(isinstance(counters, dict) and counters and
                            all(type(v) in (int, float) and v >= 0 for v in counters.values()),
                            "expected nonnegative numeric counters")
                    sample["counters"] = counters
    sample["correct"] = True


def distribution(values):
    ordered = sorted(values)
    return dict(min=ordered[0], median=statistics.median(ordered), mean=statistics.mean(ordered),
                p95=ordered[math.ceil(.95 * len(ordered)) - 1], max=ordered[-1],
                stdev=statistics.stdev(ordered) if len(ordered) > 1 else None)


def summary(samples):
    measured = [s for s in samples if s["phase"] == "measure"]
    return {k: distribution([s[k] for s in measured])
            for k in ("wall_s", "cpu_s", "peak_rss_bytes", "units_per_s")
            if all(k in s for s in measured)}


def baseline(a, protocol):
    raw = a.baseline.read_bytes()
    sha = digest(raw)
    if a.baseline_sha256 is not None:
        require(sha == a.baseline_sha256, "baseline file digest mismatch")
    doc = json_object(raw)
    seal = doc.pop("sha256", None)
    require(seal == digest(encode(doc)), "baseline evidence digest mismatch")
    require(digest(encode(doc["meta"])) == protocol["meta_sha256"], "metadata mismatch")
    require(doc["schema"] == SCHEMA and doc["status"] == "ok", "invalid baseline status/schema")
    require(set(doc["artifacts"]) == set(a.artifact), "artifact paths changed")
    old = doc["protocol"]
    different = sorted(k for k in protocol.keys() | old.keys()
                       if k not in protocol or k not in old or encode(protocol[k]) != encode(old[k]))
    require(not different, "incompatible baseline: " + ", ".join(different))
    samples = doc["samples"]
    require(len(samples) == a.warmup + a.repeat, "invalid baseline sample count")
    for i, sample in enumerate(samples):
        phase, index = ("warmup", i) if i < a.warmup else ("measure", i - a.warmup)
        require((sample["phase"], sample["index"]) == (phase, index) and
                sample["correct"] is True and sample["exit_code"] == 0 and
                sample["wall_ns"] > 0 and sample["wall_s"] == sample["wall_ns"] / 1e9,
                "invalid baseline sample")
        if a.expect_json:
            require(encode(sample["checked"]) == encode(a.expect_json), "baseline JSON mismatch")
        if a.expect_sha256:
            key = "file_sha256" if a.expect_file else "stdout_sha256"
            require(sample[key] == a.expect_sha256, "baseline digest mismatch")
    require(summary(samples) == doc["summary"], "invalid baseline summary")
    return dict(file_sha256=sha, source=doc["source"], max_regression_pct=a.max_regression_pct,
                median_wall_s=doc["summary"]["wall_s"]["median"])


def run(a):
    env = os.environ.copy()
    if a.workers:
        env.update({k: str(a.workers) for k in THREAD_ENV})
    binary = shutil.which(a.command[0])
    require(binary, "command not found")
    out = Path(a.out)
    paths = [out, a.expect_file, binary, a.baseline, a.meta, *a.input_file, *a.artifact, __file__]
    for i, target in enumerate(paths[:2]):
        if target:
            require(all(Path(target).resolve() != Path(p).resolve() for p in paths[i + 1:] if p),
                    "output collides with another path")
    scratch = Path("tmp")
    scratch.mkdir(exist_ok=True)
    out.parent.mkdir(parents=True, exist_ok=True)
    protocol = {key: getattr(a, key) for key in (
        "name", "track", "variant", "input", "command", "workers", "warmup", "repeat",
        "timeout", "units", "unit", "expect_json", "expect_text", "expect_sha256",
        "expect_file", "metrics_key")}
    meta = json_object(a.meta.read_bytes()) if a.meta else {}
    protocol.update(harness_sha256=file_hash(__file__), environment=environment(a, env),
                    meta_sha256=digest(encode(meta)),
                    inputs={f: file_hash(f) for f in a.input_file})
    report = dict(schema=SCHEMA, protocol=protocol, source=a.source, argv=sys.argv[1:],
                  started_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                  executable_sha256=file_hash(binary), samples=[], status="failed",
                  meta=meta, artifacts={f: file_hash(f) for f in a.artifact})
    if a.baseline:
        report["baseline"] = baseline(a, protocol)
    try:
        for phase, count in (("warmup", a.warmup), ("measure", a.repeat)):
            for i in range(count):
                sample = dict(phase=phase, index=i, correct=False)
                report["samples"].append(sample)
                trial(a, env, sample, scratch)
        for f, sha in (protocol["inputs"] | report["artifacts"]).items():
            require(file_hash(f) == sha, "input or artifact changed during run")
        require(file_hash(binary) == report["executable_sha256"], "executable changed during run")
        report["summary"] = summary(report["samples"])
        report["status"] = "ok"
        if a.baseline:
            ref = report["baseline"]
            change = 100 * (report["summary"]["wall_s"]["median"] / ref["median_wall_s"] - 1)
            ref["change_pct"] = change
            if change > a.max_regression_pct and not math.isclose(
                    change, a.max_regression_pct, rel_tol=1e-12, abs_tol=1e-12):
                report["status"] = "regression"
    except (ValueError, OSError, subprocess.SubprocessError) as e:
        report["error"] = str(e)
    report["sha256"] = digest(encode(report))
    with tempfile.NamedTemporaryFile(mode="w", dir=out.parent, delete=False) as f:
        json.dump(report, f, indent=2, sort_keys=True, allow_nan=False)
        f.write("\n")
    os.replace(f.name, out)
    print(f"{report['status']} {out}", report.get("error", ""))
    return int(report["status"] != "ok")


if __name__ == "__main__":
    try:
        sys.exit(run(parse()))
    except (OSError, ValueError, KeyError, TypeError, AttributeError, OverflowError,
            subprocess.SubprocessError) as error:
        print(f"harness: {error}", file=sys.stderr)
        sys.exit(2)
